using System.Text;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;
using SS.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// Running arena scripts (S1): arenas/<arena>/game.lua in a draft arena (#name) or a private arena, run by the Lua engine in
// Core/Scripting. A private arena has one copy of saved data (no draft/live split).
// Public arenas (ADR 6, P1): only a published copy runs, pinned by the hash ?publish recorded, while its switch is on, staff
// haven't locked it, the zone's PublicScripts switch is on and the arena is in no ranked playlist (ScriptRules.Decide); the
// tighter public limits apply (ScriptLimits.Public). Stopping a script never touches its saved data.
// Specs: docs/superpowers/specs/2026-11-28-arena-scripting-design.md, 2026-12-04-public-scripts-design.md.
//  - Lifecycle: Create and ConfChanged call ScriptSync (the file is read, the script loaded, or the running one kept when
//    game.lua is the same); Destroy calls ScriptStop. ReloadScript (owner API) and SetScriptOn (commands) queue the same.
//  - Threads: EVERYTHING that touches an ArenaScript runs on the main loop: Raise (DeliverScriptEvent, queued by ScriptEvent),
//    Tick (the 250 ms timer), Load/Unload (arena actions, queued reloads), the host calls the script makes.
//  - _scriptArenas (HasScript) holds exactly the arenas whose script is running; events are only captured for those.
//  - The ledger: a running script gets a RulesState even with GameMode:Rule None and no WinScore (ApplyRules), so score()
//    and team_score() work; it shows no score line and never wins on its own. It goes when the script stops.
//  - HUD: text lines and timers use the rules' own stores (_hudTexts, _hudPlayerTexts, _hudBuiltIn), so a client that says
//    hello later gets them in SendHudState. Script ids are 64-127.
public sealed partial class ArenaOwnership
{
    internal const string ScriptFile = DraftRules.ScriptFile;
    private const byte FirstScriptHudId = 64;

    private sealed class ScriptRun(ArenaScript script, ArenaScriptHost host)
    {
        public ArenaScript Script { get; } = script;
        public ArenaScriptHost Host { get; } = host;
        /// <summary>The game.lua text last given to Load (loaded or not).</summary>
        public string? Source;
        /// <summary>Why the last read or Load failed (null when it loaded).</summary>
        public string? LoadError;
        public int LabelLoads;
        /// <summary>The file (length, last write) whose read failure was already reported.</summary>
        public string? ReportedUnreadable;
        /// <summary>The public run rule's block (and file hash) already told to the owner, so each reason is said once.</summary>
        public string? ReportedBlock;
    }

    private readonly Dictionary<Arena, ScriptRun> _scripts = new();
    private readonly ScriptZoneLoad _scriptZoneLoad = new();
    /// <summary>?script on / reload and the web switch: one full load per arena every 2 s at most.</summary>
    internal ScriptReloadLimiter ScriptReloads { get; } = new(() => DateTime.UtcNow);

    private void StartScripting() => _mainloopTimer.SetTimer(TickScripts, 250, 250, null);

    private void StopScripting()
    {
        _mainloopTimer.ClearTimer(TickScripts, null);
        foreach (var arena in _scripts.Keys.ToList()) ScriptStop(arena, reapply: false, forget: true);
    }

    // ---- lifecycle ----------------------------------------------------------------------------------------

    /// <summary>
    /// Brings the arena's script in line with its folder and switch: loads game.lua when it should run (a draft or private arena with
    /// the file and the script on), keeps the running script when the file hasn't changed, stops it when it shouldn't run (no file,
    /// or the arena is public now). Mainloop only.
    /// </summary>
    private void ScriptSync(Arena arena, bool force)
    {
        if (_store is null) return;
        var name = arena.BaseName;
        var path = Path.Combine(ArenasDir, name, ScriptFile);
        if (!File.Exists(path)) { ScriptStop(arena, reapply: true, forget: true); return; }
        var kind = ScriptKindOf(name);
        if (kind == ArenaKind.None) { ScriptStop(arena, reapply: true, forget: false); return; } // forget: false keeps the log for the owner // a plain "#anything" that is nobody's, or an arena that isn't active
        if (kind != ArenaKind.Public && !Store.ScriptStateOf(name).On) { ScriptStop(arena, reapply: true, forget: false); return; }

        if (!_scripts.TryGetValue(arena, out var run))
        {
            var host = new ArenaScriptHost(this, arena);
            var script = new ArenaScript(name, host, new ArenaStoreScriptData(Store), () => DateTime.UtcNow);
            _scripts[arena] = run = new ScriptRun(script, host);
            script.SwitchedOff += reason => ScriptSwitchedOff(arena, reason);
        }

        var source = ReadScript(path, out var readError);
        if (source is null)
        {
            // an old script keeps running; the same bad file is reported once, not at every ConfChanged
            var info = new FileInfo(path);
            var key = $"{(info.Exists ? info.Length : -1)}/{(info.Exists ? info.LastWriteTimeUtc.Ticks : 0)}";
            run.LoadError = readError;
            if (run.ReportedUnreadable != key) { run.ReportedUnreadable = key; ScriptLoadFailed(arena, run, readError!); }
            return;
        }
        if (kind == ArenaKind.Public)
        {
            // the hash is checked at every load (start, recycle, reload, switch on) and every sync: a file changed by hand doesn't run
            var decision = ScriptRules.Decide(kind, PublicRunFactsOf(name, source));
            if (!decision.Runs)
            {
                ScriptStop(arena, reapply: true, forget: false);
                run.Source = null; // load again once the rule lets it run (the same text may be fine then)
                run.LoadError = null;
                ScriptBlocked(arena, run, decision.Block, source);
                return;
            }
            run.ReportedBlock = null;
        }
        run.Script.Limits = ScriptLimits.For(kind); // a private arena that went public keeps running with the public limits
        if (!force && run.Source == source && (run.Script.On || run.LoadError is not null))
        {
            if (run.Script.On) _scriptArenas.TryAdd(arena, 0);
            return; // the same game.lua (running, or it failed and still would): nothing to do
        }

        run.Source = source;
        _scriptArenas.TryAdd(arena, 0); // before Load: its top-level code can score, and events the arena raises meanwhile wait for it
        ReapplyRules(arena);
        var error = run.Script.Load(source);
        run.LoadError = error;
        if (error is not null) { ScriptLoadFailed(arena, run, error); return; }
        Log(LogLevel.Info, $"{{{arena.Name}}} Script: game.lua loaded.");
        LoadScriptLabels(arena, run);
    }

    /// <summary>
    /// The kind of arena for scripts: a draft the store knows, an active private or public arena the store knows, or None (a plain
    /// "#anything", a zone arena nobody owns, or a suspended or archived arena that staff can still load: no script there).
    /// </summary>
    private ArenaKind ScriptKindOf(string baseName)
    {
        var isDraft = DraftRules.IsDraft(baseName);
        if (isDraft) return ScriptRules.KindOf(true, Store.IsLiveDraft(baseName), false);
        if (Store.Get(baseName) is not { Status: ArenaStatus.Active }) return ArenaKind.None;
        return ScriptRules.KindOf(false, false, Store.IsPrivate(baseName));
    }

    /// <summary>The run rule's facts for the arena's script (today one per arena, <see cref="ScriptRules.DefaultScript"/>) with this file text.</summary>
    private PublicRunFacts PublicRunFactsOf(string baseName, string source) => new(
        Store.PublishedScript(baseName, ScriptRules.DefaultScript)?.Sha256,
        ScriptHash.Of(source),
        Store.ScriptStateOf(baseName).On,
        Store.ScriptStaffLock(baseName),
        PublicScriptsOn,
        RankedArenas.IsRanked(baseName, _accounts is { } accounts ? accounts.RankedPlaylist : null, QueueArenas));

    private Dictionary<string, string>? _queueArenas;

    /// <summary>The matchmaking queues' arenas (ArenaBaseName → playlist), read once from TeamVersusMatch.conf: ranked like ranked_arenas.</summary>
    private Dictionary<string, string> QueueArenas
    {
        get
        {
            if (_queueArenas is null)
            {
                try { _queueArenas = MatchmakingStats.ReadArenaPlaylists(_configManager); }
                catch (Exception ex) { Log(LogLevel.Warn, $"Scripts: can't read the matchmaking queues ({ex.Message}); trying again next time."); return []; }
            }
            return _queueArenas;
        }
    }

    /// <summary>The public run rule stopped the script: log it and tell the owner and co-mods in the arena why, once per reason and file.</summary>
    private void ScriptBlocked(Arena arena, ScriptRun run, ScriptBlock block, string source)
    {
        var key = $"{block}/{ScriptHash.Of(source)}";
        if (run.ReportedBlock == key) return;
        run.ReportedBlock = key;
        var text = ScriptRules.BlockText(block, ScriptRules.DefaultScript);
        Log(LogLevel.Info, $"{{{arena.Name}}} Script not run: {text}");
        if (block is not ScriptBlock.SwitchedOff) TellScriptStaff(arena, text); // the owner switched it off themselves: nothing to tell
    }

    // ---- the zone-wide PublicScripts switch -----------------------------------------------------------------------

    /// <summary>Staff's flip of PublicScripts while the zone runs (kept in the store); null: the config decides. Loaded on first use.</summary>
    private bool? _publicScriptsFlip;
    private bool _publicScriptsFlipLoaded;

    /// <summary>[DareArenas] PublicScripts (default 1), unless staff flipped it with ?publicscripts.</summary>
    private bool PublicScriptsConfig => _configManager.GetInt(_configManager.Global, ConfigSection, "PublicScripts", 1) != 0;

    private bool PublicScriptsOn
    {
        get
        {
            if (!_publicScriptsFlipLoaded)
            {
                try { _publicScriptsFlip = Store.PublicScriptsSwitch(); }
                catch (Exception ex) { Log(LogLevel.Error, $"PublicScripts: can't read the staff switch ({ex.Message}); public scripts stay off."); return false; }
                _publicScriptsFlipLoaded = true;
            }
            return ScriptRules.PublicScriptsOn(PublicScriptsConfig, _publicScriptsFlip);
        }
    }

    /// <summary>Staff flipped PublicScripts (null: back to the config). Every public arena's script stops or starts at once. Main loop.</summary>
    private void SetPublicScripts(bool? on, string by)
    {
        Store.SetPublicScriptsSwitch(on, by);
        _publicScriptsFlip = on;
        _publicScriptsFlipLoaded = true;
        Log(LogLevel.Info, $"PublicScripts {(on is null ? "back to the config" : on.Value ? "switched on" : "switched off")} by {by}: public arena scripts are {(PublicScriptsOn ? "on" : "off")}.");
        ResyncAllScripts();
    }

    /// <summary>Brings every running arena's script in line with the rules now (the zone switch changed). Main loop.</summary>
    private void ResyncAllScripts()
    {
        var running = new List<Arena>();
        _arenaManager.Lock();
        try
        {
            foreach (var a in _arenaManager.Arenas)
                if (a.Status == ArenaState.Running) running.Add(a);
        }
        finally { _arenaManager.Unlock(); }
        foreach (var a in running) ScriptSync(a, force: false);
    }

    /// <summary>
    /// An arena was made public or private (or put in or out of a ranked playlist): its script is checked again at once. Made public,
    /// it keeps running only if its exact text was published; otherwise it stops (HUD cleared, saved data flushed and kept, its state
    /// row untouched). A private arena with game.lua and the script on starts. Queued onto the main loop.
    /// </summary>
    internal void ScriptVisibilityChanged(string arenaName) =>
        _mainloop.QueueMainWorkItem(name =>
        {
            var arenas = _scripts.Keys.Where(a => string.Equals(a.BaseName, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (_arenaManager.FindArena(name) is { } found && !arenas.Contains(found)) arenas.Add(found);
            foreach (var a in arenas)
                if (a.Status == ArenaState.Running) ScriptSync(a, force: false);
        }, arenaName);

    /// <summary>game.lua's text, or null with the reason: over the limit, or can't be read.</summary>
    private static string? ReadScript(string path, out string? error)
    {
        error = null;
        try
        {
            var length = new FileInfo(path).Length;
            if (length > ArenaScript.MaxSourceBytes)
            {
                error = $"game.lua is over the {ArenaScript.MaxSourceBytes / 1024} KB limit";
                return null;
            }
            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"game.lua can't be read ({ex.GetType().Name})";
            return null;
        }
    }

    private void ScriptLoadFailed(Arena arena, ScriptRun run, string error)
    {
        run.LoadError = error;
        Log(LogLevel.Warn, $"{{{arena.Name}}} Script: {error}");
        TellScriptStaff(arena, $"Script: {error}");
        if (!run.Script.On)
        {
            _scriptArenas.TryRemove(arena, out _);
            ReapplyRules(arena); // the ledger made for the failed script goes
        }
    }

    /// <summary>The script went off by itself (too slow, too much memory, ...): remember it, say so, take its ledger away.</summary>
    private void ScriptSwitchedOff(Arena arena, string reason)
    {
        _scriptArenas.TryRemove(arena, out _);
        try { Store.SetScriptState(arena.BaseName, false, reason); }
        catch (Exception ex) { Log(LogLevel.Error, $"{{{arena.Name}}} Script: could not save the off state: {ex.Message}"); }
        Log(LogLevel.Warn, $"{{{arena.Name}}} Script switched off: {reason}");
        TellScriptStaff(arena, $"Script switched off: {reason}. Fix game.lua, then turn it on again.");
        ReapplyRules(arena);
    }

    /// <summary>Unloads the script (saving its data, clearing its HUD) and drops it from the arena. <paramref name="forget"/> also drops its log.</summary>
    private void ScriptStop(Arena arena, bool reapply, bool forget)
    {
        var had = _scriptArenas.TryRemove(arena, out _);
        if (_scripts.TryGetValue(arena, out var run))
        {
            try { run.Script.Unload(); }
            catch (Exception ex) { Log(LogLevel.Error, $"{{{arena.Name}}} Script: unloading failed ({ex.GetType().Name}): {ex.Message}"); }
            if (forget) _scripts.Remove(arena);
        }
        if (had && reapply) ReapplyRules(arena);
    }

    private void ReapplyRules(Arena arena)
    {
        if (arena.Cfg is { } cfg) ApplyRules(arena, cfg);
    }

    /// <summary>The arena's owner and co-mods who are in it, as the plugin knows them.</summary>
    private List<Player> ScriptStaffIn(Arena arena) =>
        PlayersIn(arena, ships: false).Where(p => p.Name is not null && p.Flags.Authenticated && Store.RoleIn(arena.BaseName, p.Name) is not null).ToList();

    private void TellScriptStaff(Arena arena, string text)
    {
        text = Latin1(text.Length > 200 ? text[..200] : text);
        foreach (var p in ScriptStaffIn(arena)) _chat.SendMessage(p, text);
    }

    private static string Latin1(string s)
    {
        if (s.All(c => c < 256 && (c >= ' ' || c == '\t'))) return s;
        return new string(s.Select(c => c >= 256 || c < ' ' ? '?' : c).ToArray());
    }

    // ---- the 250 ms tick ----------------------------------------------------------------------------------

    private bool TickScripts()
    {
        var loads = new List<(string, double)>();
        foreach (var (arena, run) in _scripts.ToList())
        {
            if (!run.Script.On) continue;
            try { run.Script.Tick(); }
            catch (Exception ex) { Log(LogLevel.Error, $"{{{arena.Name}}} Script: tick failed ({ex.GetType().Name}): {ex.Message}"); }
            if (run.Script.On) loads.Add((arena.Name, run.Script.Stats.MsLastSecond));
        }
        if (_scriptZoneLoad.Check(DateTime.UtcNow, loads) is { } warning) Log(LogLevel.Warn, warning);
        return true;
    }

    // ---- for the owner API and commands (Task 10) -----------------------------------------------------------

    /// <summary>The owner API wrote game.lua (or asked for a reload): load it again if the arena is running. Queued onto the main loop.</summary>
    internal void ReloadScript(string arenaName) =>
        _mainloop.QueueMainWorkItem(name => { if (_arenaManager.FindArena(name) is { } a && a.Status == ArenaState.Running) ScriptSync(a, force: true); }, arenaName);

    /// <summary>
    /// The arena's script: whether it runs, the saved on/off state, the log (last 200 lines, then why the last load failed) and its numbers.
    /// Main loop only (the engine's log isn't thread safe): web callers queue it first.
    /// </summary>
    internal (bool Running, ScriptState State, IReadOnlyList<string> Log, ScriptStats? Stats) ScriptInfo(string arenaName)
    {
        var arena = _arenaManager.FindArena(arenaName);
        var state = Store.ScriptStateOf(arena?.BaseName ?? arenaName);
        if (arena is null || !_scripts.TryGetValue(arena, out var run)) return (false, state, [], null);
        var log = run.Script.Log.ToList();
        if (run.LoadError is { } err) log.Add($"load failed: {err}");
        return (run.Script.On, state, log, run.Script.On ? run.Script.Stats : null);
    }

    /// <summary>Switches the script on or off (saved); the arena's script loads or unloads on the main loop. <paramref name="by"/> names who did it.</summary>
    internal void SetScriptOn(string arenaName, bool on, string by)
    {
        var key = _arenaManager.FindArena(arenaName)?.BaseName ?? arenaName;
        Store.SetScriptState(key, on, on ? null : $"switched off by {by}");
        Log(LogLevel.Info, $"{{{arenaName}}} Script switched {(on ? "on" : "off")} by {by}.");
        _mainloop.QueueMainWorkItem(s =>
        {
            if (_arenaManager.FindArena(s.arenaName) is not { } a) return;
            if (s.on && a.Status != ArenaState.Running) return; // gone or going: nothing to load (a destroyed arena must not get a run)
            if (s.on) ScriptSync(a, force: true);
            else ScriptStop(a, reapply: true, forget: false);
        }, (arenaName, on));
    }

    /// <summary>After the store's wipe of the arena's saved data: the running script forgets what it had loaded. Queued onto the main loop.</summary>
    internal void DiscardScriptData(string arenaName) =>
        _mainloop.QueueMainWorkItem(DiscardNow, arenaName);

    private void DiscardNow(string arenaName)
    {
        if (_arenaManager.FindArena(arenaName) is { } a && _scripts.TryGetValue(a, out var run)) run.Script.DiscardSavedData();
    }

    /// <summary>
    /// Wipes the arena's saved script data (the owner API). Main loop only: the rows go and the running script forgets what it
    /// had loaded in the same turn, so it can't flush them back.
    /// </summary>
    internal void WipeScriptData(string arenaName)
    {
        var key = _arenaManager.FindArena(arenaName)?.BaseName ?? arenaName;
        Store.DeleteScriptData(key, Dare.Arenas.Core.Scripting.ScriptRules.DefaultScript, "owner");
        DiscardNow(arenaName);
        Log(LogLevel.Info, $"{{{arenaName}}} Script data wiped.");
    }

    /// <summary>The map's label names for labels(), read off the main loop.</summary>
    private void LoadScriptLabels(Arena arena, ScriptRun run)
    {
        if (_rulesMap is not { } map) return;
        var load = ++run.LabelLoads;
        _ = Task.Run(async () =>
        {
            IReadOnlyList<string> names = [];
            try
            {
                if (await map.GetMapFilenameAsync(arena, null) is { } path && File.Exists(path))
                    names = MapLabels.Read(await File.ReadAllBytesAsync(path)).Select(l => l.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex) { Log(LogLevel.Warn, $"{{{arena.Name}}} Script: can't read the map's labels: {ex.Message}"); }
            _mainloop.QueueMainWorkItem(s => { if (s.run.LabelLoads == s.load) s.run.Host.LabelNames = s.names; }, (run, load, names));
        });
    }

    // ---- the host -------------------------------------------------------------------------------------------

    /// <summary>
    /// What a script does in its arena, as plugin calls. The engine has already cut and rate-limited every argument. A pilot
    /// who isn't in THIS arena doesn't exist here: Pilot() and every pilot argument resolve against the arena's own players.
    /// Main loop only.
    /// </summary>
    private sealed class ArenaScriptHost(ArenaOwnership o, Arena arena) : IScriptHost
    {
        /// <summary>The map's label names (read off the main loop when the script loads).</summary>
        public IReadOnlyList<string> LabelNames { get; set; } = [];

        public void Announce(string text) => o.RulesAnnounce(arena, Latin1(text), force: true, bannerText: text);

        public void Message(string text) => o._chat.SendArenaMessage(arena, Latin1(text));

        public void MessageTeam(short team, string text)
        {
            text = Latin1(text);
            foreach (var p in o.PlayersIn(arena, ships: false))
                if (p.Freq == team) o._chat.SendMessage(p, text);
        }

        public void MessageTo(int pilotId, string text)
        {
            if (Find(pilotId) is { } p) o._chat.SendMessage(p, Latin1(text));
        }

        public void Banner(int? pilotId, string text, uint rgba)
        {
            if (pilotId is null) { o.HudBanner(arena, text, rgba); return; }
            if (Find(pilotId.Value) is { } p && o.HudHello(p) && o.BannerBytes(arena, text, rgba) is { } b) o.Send(p, b);
        }

        public void Text(byte hudId, string? line, int? pilotId)
        {
            if (pilotId is { } id)
            {
                if (Find(id) is not { } p) return;
                if (line is null) o.ClearTextTo(p, hudId);
                else o.ShowTextTo(p, hudId, "script", ScriptPlace(hudId), line);
                return;
            }
            if (line is null)
            {
                o.ClearText(arena, hudId); // a name cleared for everyone is cleared for the pilots who had their own line too
                foreach (var p in o.PlayersIn(arena, ships: false)) o.ClearTextTo(p, hudId);
            }
            else o.ShowText(arena, hudId, "script", ScriptPlace(hudId), line);
        }

        public void TimerShow(byte hudId, string label, int seconds) =>
            o.ShowBuiltIn(arena, hudId, "script", ScriptPlace(hudId), label, TimeSpan.FromSeconds(seconds));

        public void TimerClear(byte hudId) => o.ClearBuiltIn(arena, hudId);

        public void Score(short team, int n, string why) => o.RulesScore(arena, team, n, why);

        public void Win(short? team, string text) => o.RulesWin(arena, team, Latin1(text), endRound: true);

        public void EndRound() => o.EndRoundNow(arena);

        public void PayTeam(short team, int points) => o.PayTeam(arena, team, points);

        public void PayPilot(int pilotId, int points)
        {
            if (points <= 0 || Find(pilotId) is not { } p) return;
            o._allPlayerStats?.IncrementStat(p, StatCodes.FlagPoints, null, points);
            o._scoreStats?.SendUpdates(arena, null);
        }

        public IReadOnlyList<ScriptPilot> Players() => o.PlayersIn(arena, ships: false).Select(View).ToList();

        public ScriptPilot? Pilot(int id) => Find(id) is { } p ? View(p) : null;

        public int TeamScore(short team) => o._rules.TryGetValue(arena, out var s) ? s.Score.Scores.GetValueOrDefault(team) : 0;

        public IReadOnlyList<string> Labels() => LabelNames;

        public string? Setting(string section, string key) => arena.Cfg is { } cfg ? o._configManager.GetStr(cfg, section, key) : null;

        private Player? Find(int id) => o.PlayersIn(arena, ships: false).FirstOrDefault(p => p.Id == id);

        private ScriptPilot View(Player p) => o.ScriptPilotOf(p) with { PersonId = p.Flags.Authenticated ? o.PersonOf(p, p.Name) : null };

        /// <summary>Script lines stack below the built-in ones (the score, lives and base holds end near y 164), 20 px apart by id.</summary>
        private static HudPlace ScriptPlace(byte id) =>
            new(true, TopCentre, 0, (short)(190 + 20 * Math.Clamp(id - FirstScriptHudId, 0, 40)), 0, HudTimers.DefaultRgba, false);
    }
}
