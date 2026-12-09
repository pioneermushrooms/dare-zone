using System.Text;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;
using SS.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// Running arena scripts (S1; several per arena since ADR 6): arenas/<arena>/game.lua (the script "game") and scripts/<name>.lua, up
// to 8, in a draft arena (#name) or a private arena, each its own engine (Core/Scripting/ArenaScriptSet) sharing the arena's limits. A private arena has one copy of saved data (no draft/live split).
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

    /// <summary>One arena's scripts: their engines (in order, sharing the arena's limits and HUD ids) and what the plugin knows of each.</summary>
    private sealed class ScriptRun(ArenaScriptSet set, ArenaScriptHost host)
    {
        public ArenaScriptSet Set { get; } = set;
        public ArenaScriptHost Host { get; } = host;
        public Dictionary<string, OneScript> Each { get; } = new(StringComparer.Ordinal);
        public int LabelLoads;
        /// <summary>The scripts over the limit of 8 already reported.</summary>
        public string? ReportedTooMany;
        public OneScript Of(string name) => Each.TryGetValue(name, out var o) ? o : Each[name] = new OneScript();
    }

    private sealed class OneScript
    {
        /// <summary>The text last given to Load (loaded or not).</summary>
        public string? Source;
        /// <summary>Why the last read or Load failed (null when it loaded).</summary>
        public string? LoadError;
        /// <summary>The file (length, last write) whose read failure was already reported.</summary>
        public string? ReportedUnreadable;
        /// <summary>The public run rule's block (and file hash) already told to the owner, so each reason is said once.</summary>
        public string? ReportedBlock;
    }

    private readonly Dictionary<Arena, ScriptRun> _scripts = new();
    private readonly ScriptZoneLoad _scriptZoneLoad = new();
    /// <summary>?script on / reload and the web switch: one full load per arena every 2 s at most.</summary>
    internal ScriptReloadLimiter ScriptReloads { get; } = new(() => DateTime.UtcNow);

    private void StartScripting()
    {
        _mainloopTimer.SetTimer(TickScripts, 250, 250, null);
        _mainloopTimer.SetTimer(KeepScriptCopies, 60_000, 3_600_000, null);
        StartScriptObjects();
    }

    private void StopScripting()
    {
        _mainloopTimer.ClearTimer(TickScripts, null);
        _mainloopTimer.ClearTimer(KeepScriptCopies, null);
        foreach (var arena in _scripts.Keys.ToList()) ScriptStop(arena, reapply: false, forget: true);
        StopScriptObjects();
    }

    /// <summary>The safety net: once an hour, every script whose data has no copy from the last day gets one (kept 7 days). Off the main loop.</summary>
    private bool KeepScriptCopies()
    {
        if (_store is null) return true;
        _ = Task.Run(() =>
        {
            try
            {
                var made = Store.KeepDailyScriptCopies();
                if (made > 0) Log(LogLevel.Info, $"Scripts: kept {made} daily cop{(made == 1 ? "y" : "ies")} of saved data (7 days).");
            }
            catch (Exception ex) { Log(LogLevel.Error, $"Scripts: daily copies of saved data failed: {ex.Message}"); }
        });
        return true;
    }

    /// <summary>The arena's scripts in running order (the owner's order, then game, then by name), from its folder.</summary>
    private List<string> ScriptNamesOf(string baseName) =>
        ScriptNames.Ordered(ScriptNames.InFolder(Path.Combine(ArenasDir, baseName)), Store.ScriptOrder(baseName)).ToList();

    // ---- lifecycle ----------------------------------------------------------------------------------------

    /// <summary>
    /// Brings the arena's scripts in line with its folder and switches: loads each script that should run (a draft or private arena
    /// with the script on; a public arena by the run rule), keeps one that is running when its file hasn't changed, stops one that
    /// shouldn't run. <paramref name="force"/> reloads (only <paramref name="only"/> when given). Mainloop only.
    /// </summary>
    private void ScriptSync(Arena arena, bool force, string? only = null)
    {
        if (_store is null) return;
        var name = arena.BaseName;
        var names = ScriptNamesOf(name);
        if (names.Count == 0) { ScriptStop(arena, reapply: true, forget: true); return; }
        var kind = ScriptKindOf(name);
        if (kind == ArenaKind.None) { ScriptStop(arena, reapply: true, forget: false); return; } // keeps the logs for the owner

        if (!_scripts.TryGetValue(arena, out var run))
        {
            var host = new ArenaScriptHost(this, arena);
            var set = new ArenaScriptSet(name, host, script => new ArenaStoreScriptData(Store, script), () => DateTime.UtcNow);
            _scripts[arena] = run = new ScriptRun(set, host);
        }
        var running = names.Take(ScriptNames.MaxScripts).ToList();
        if (names.Count > ScriptNames.MaxScripts)
        {
            var extra = string.Join(", ", names.Skip(ScriptNames.MaxScripts));
            if (run.ReportedTooMany != extra)
            {
                run.ReportedTooMany = extra;
                TellScriptStaff(arena, $"Scripts: at most {ScriptNames.MaxScripts} run in an arena; not running {extra}.");
            }
        }
        foreach (var gone in run.Set.Scripts.Select(s => s.Name).Where(n => !running.Contains(n)).ToList())
        {
            run.Set.Remove(gone); // its saved data is flushed and kept
            run.Each.Remove(gone);
        }
        run.Set.Budget.Limits = ScriptLimits.For(kind); // a private arena that went public keeps running with the public limits
        foreach (var script in running)
        {
            if (run.Set.Get(script) is null)
                run.Set.GetOrAdd(script).SwitchedOff += reason => ScriptSwitchedOff(arena, script, reason);
            SyncOne(arena, run, kind, script, force && (only is null || only == script));
        }
        run.Set.SetOrder(running);
        if (!run.Set.AnyOn && _scriptArenas.TryRemove(arena, out _)) ReapplyRules(arena); // the ledger made for the scripts goes
    }

    private void SyncOne(Arena arena, ScriptRun run, ArenaKind kind, string script, bool force)
    {
        var name = arena.BaseName;
        var engine = run.Set.Get(script)!;
        var one = run.Of(script);
        var file = ScriptRules.FileOf(script);
        var path = Path.Combine(ArenasDir, name, file);
        if (kind != ArenaKind.Public && !Store.ScriptStateOf(name, script).On) { run.Set.Stop(engine); return; }

        var source = ReadScript(path, file, out var readError);
        if (source is null)
        {
            // an old copy keeps running; the same bad file is reported once, not at every ConfChanged
            var info = new FileInfo(path);
            var key = $"{(info.Exists ? info.Length : -1)}/{(info.Exists ? info.LastWriteTimeUtc.Ticks : 0)}";
            one.LoadError = readError;
            if (one.ReportedUnreadable != key) { one.ReportedUnreadable = key; ScriptLoadFailed(arena, readError!); }
            return;
        }
        if (kind == ArenaKind.Public)
        {
            // the hash is checked at every load (start, recycle, reload, switch on) and every sync: a file changed by hand doesn't run
            var decision = ScriptRules.Decide(kind, PublicRunFactsOf(name, script, source));
            if (!decision.Runs)
            {
                run.Set.Stop(engine);
                one.Source = null; // load again once the rule lets it run (the same text may be fine then)
                one.LoadError = null;
                ScriptBlocked(arena, one, script, decision.Block, source);
                return;
            }
            one.ReportedBlock = null;
        }
        if (!force && one.Source == source && (engine.On || one.LoadError is not null))
        {
            if (engine.On) _scriptArenas.TryAdd(arena, 0);
            return; // the same text (running, or it failed and still would): nothing to do
        }

        one.Source = source;
        var first = _scriptArenas.TryAdd(arena, 0); // before Load: its top-level code can score, and events raised meanwhile wait for it
        if (first) ReapplyRules(arena);
        var error = engine.Load(source);
        one.LoadError = error;
        if (error is not null) { ScriptLoadFailed(arena, error); return; }
        Log(LogLevel.Info, $"{{{arena.Name}}} Script: {file} loaded.");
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

    /// <summary>The run rule's facts for one script of the arena with this file text.</summary>
    private PublicRunFacts PublicRunFactsOf(string baseName, string script, string source) => new(
        Store.PublishedScript(baseName, script)?.Sha256,
        ScriptHash.Of(source),
        Store.ScriptStateOf(baseName, script).On,
        Store.ScriptStaffLock(baseName, script),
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

    /// <summary>The public run rule stopped a script: log it and tell the owner and co-mods in the arena why, once per reason and file.</summary>
    private void ScriptBlocked(Arena arena, OneScript one, string script, ScriptBlock block, string source)
    {
        var key = $"{block}/{ScriptHash.Of(source)}";
        if (one.ReportedBlock == key) return;
        one.ReportedBlock = key;
        var text = ScriptRules.BlockText(block, script);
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

    /// <summary>A script's text, or null with the reason: over the limit, or can't be read.</summary>
    private static string? ReadScript(string path, string file, out string? error)
    {
        error = null;
        try
        {
            var length = new FileInfo(path).Length;
            if (length > ArenaScript.MaxSourceBytes)
            {
                error = $"{file} is over the {ArenaScript.MaxSourceBytes / 1024} KB limit";
                return null;
            }
            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"{file} can't be read ({ex.GetType().Name})";
            return null;
        }
    }

    private void ScriptLoadFailed(Arena arena, string error)
    {
        Log(LogLevel.Warn, $"{{{arena.Name}}} Script: {error}");
        TellScriptStaff(arena, $"Script: {error}");
        if (_scripts.TryGetValue(arena, out var run) && !run.Set.AnyOn && _scriptArenas.TryRemove(arena, out _))
            ReapplyRules(arena); // the ledger made for the failed script goes
    }

    /// <summary>A script went off by itself (too slow, too much memory, ...): remember it, say so; the arena's ledger goes with its last script.</summary>
    private void ScriptSwitchedOff(Arena arena, string script, string reason)
    {
        try { Store.SetScriptState(arena.BaseName, false, reason, script); }
        catch (Exception ex) { Log(LogLevel.Error, $"{{{arena.Name}}} Script: could not save the off state: {ex.Message}"); }
        Log(LogLevel.Warn, $"{{{arena.Name}}} Script {script} switched off: {reason}");
        TellScriptStaff(arena, $"Script {script} switched off: {reason}. Fix {ScriptRules.FileOf(script)}, then turn it on again (its saved data is kept).");
        if (_scripts.TryGetValue(arena, out var run) && !run.Set.AnyOn && _scriptArenas.TryRemove(arena, out _)) ReapplyRules(arena);
    }

    /// <summary>Unloads every script of the arena (saving their data, clearing their HUD). <paramref name="forget"/> also drops their logs.</summary>
    private void ScriptStop(Arena arena, bool reapply, bool forget)
    {
        var had = _scriptArenas.TryRemove(arena, out _);
        ForgetScriptObjects(arena);
        if (_scripts.TryGetValue(arena, out var run))
        {
            foreach (var s in run.Set.Scripts)
            {
                try { run.Set.Stop(s); }
                catch (Exception ex) { Log(LogLevel.Error, $"{{{arena.Name}}} Script {s.Name}: unloading failed ({ex.GetType().Name}): {ex.Message}"); }
            }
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
        var now = DateTime.UtcNow;
        foreach (var (arena, run) in _scripts.ToList())
        {
            if (!run.Set.AnyOn) continue;
            try { run.Set.Tick(); }
            catch (Exception ex) { Log(LogLevel.Error, $"{{{arena.Name}}} Script: tick failed ({ex.GetType().Name}): {ex.Message}"); }
            if (run.Set.AnyOn) loads.Add((arena.Name, run.Set.Budget.MsLastSecond(now)));
        }
        if (_scriptZoneLoad.Check(now, loads) is { } warning) Log(LogLevel.Warn, warning);
        return true;
    }

    // ---- for the owner API and commands -----------------------------------------------------------------------

    /// <summary>The owner API wrote a script (or asked for a reload): load it again (all of them with null) if the arena is running. Queued.</summary>
    internal void ReloadScript(string arenaName, string? script = null) =>
        _mainloop.QueueMainWorkItem(s => { if (_arenaManager.FindArena(s.arenaName) is { } a && a.Status == ArenaState.Running) ScriptSync(a, force: true, s.script); }, (arenaName, script));

    /// <summary>One script as the owner sees it: whether it runs, its saved switch, its log (and why the last load failed) and its numbers.</summary>
    internal sealed record ScriptView(string Name, string File, bool HasFile, bool Running, ScriptState State, IReadOnlyList<string> Log, ScriptStats? Stats);

    /// <summary>
    /// One script of the arena (game by default). Main loop only (the engine's log isn't thread safe): web callers queue it first.
    /// </summary>
    internal (bool Running, ScriptState State, IReadOnlyList<string> Log, ScriptStats? Stats) ScriptInfo(string arenaName, string script = ScriptRules.DefaultScript)
    {
        var v = ScriptViewOf(arenaName, script);
        return (v.Running, v.State, v.Log, v.Stats);
    }

    private ScriptView ScriptViewOf(string arenaName, string script)
    {
        var arena = _arenaManager.FindArena(arenaName);
        var key = arena?.BaseName ?? arenaName;
        var state = Store.ScriptStateOf(key, script);
        var file = ScriptRules.FileOf(script);
        var hasFile = File.Exists(Path.Combine(ArenasDir, key, file));
        if (arena is null || !_scripts.TryGetValue(arena, out var run) || run.Set.Get(script) is not { } engine)
            return new(script, file, hasFile, false, state, [], null);
        var log = engine.Log.ToList();
        if (run.Each.TryGetValue(script, out var one) && one.LoadError is { } err) log.Add($"load failed: {err}");
        return new(script, file, hasFile, engine.On, state, log, engine.On ? engine.Stats : null);
    }

    /// <summary>Every script of the arena (in order), then any removed script that still has saved data. Main loop only.</summary>
    internal List<ScriptView> ScriptViews(string arenaName)
    {
        var key = _arenaManager.FindArena(arenaName)?.BaseName ?? arenaName;
        var names = ScriptNamesOf(key);
        names.AddRange(Store.ScriptsWithData(key).Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)));
        return names.Select(n => ScriptViewOf(arenaName, n)).ToList();
    }

    /// <summary>
    /// One row of the Script tab's list: the script, whether it runs, its switch, why not, its lock, publish record and data.
    /// <paramref name="Pin"/> (a public arena only): "unpublished" or "changed" when switching on would publish the arena's copy, else null.
    /// </summary>
    internal sealed record ScriptRow(string Name, string File, bool HasFile, bool Running, bool Enabled, bool SwitchOn, string? Why,
        string? StaffLock, bool Published, long DataBytes, int DataPilots, string? Pin = null);

    /// <summary>The Script tab's list for the arena, in order, with removed scripts that still have data. Main loop only.</summary>
    internal List<ScriptRow> ScriptRows(string arenaName)
    {
        var key = _arenaManager.FindArena(arenaName)?.BaseName ?? arenaName;
        var kind = ScriptKindOf(key);
        var rows = new List<ScriptRow>();
        foreach (var v in ScriptViews(arenaName))
        {
            var staffLock = Store.ScriptStaffLock(key, v.Name);
            var block = ScriptBlock.None;
            if (kind == ArenaKind.Public && v.HasFile && ReadScript(Path.Combine(ArenasDir, key, v.File), v.File, out _) is { } source)
                block = ScriptRules.PublicRun(PublicRunFactsOf(key, v.Name, source));
            var loadError = v.Log.LastOrDefault(l => l.StartsWith("load failed: ", StringComparison.Ordinal))?["load failed: ".Length..];
            var size = Store.ScriptDataSizeOf(key, v.Name);
            rows.Add(new(v.Name, v.File, v.HasFile, v.Running, v.State.On, ScriptRules.SwitchShowsOn(kind, v.State, staffLock, block),
                ScriptRules.WhyNotRunning(kind, v.Name, v.HasFile, v.Running, v.State, staffLock, block, loadError),
                staffLock, Store.PublishedScript(key, v.Name) is not null, size.Bytes, size.Pilots,
                block switch { ScriptBlock.NotPublished => "unpublished", ScriptBlock.Changed => "changed", _ => null }));
        }
        return rows;
    }

    /// <summary>
    /// Switches one script (or every script of the arena, with null) on or off (saved); they load or unload on the main loop.
    /// Switching off keeps the saved data. <paramref name="by"/> names who did it.
    /// </summary>
    internal void SetScriptOn(string arenaName, bool on, string by, string? script = ScriptRules.DefaultScript)
    {
        var key = _arenaManager.FindArena(arenaName)?.BaseName ?? arenaName;
        var targets = script is null ? ScriptNamesOf(key) : [script];
        foreach (var t in targets) Store.SetScriptState(key, on, on ? null : $"switched off by {by}", t);
        Log(LogLevel.Info, $"{{{arenaName}}} Script {(script ?? "(all)")} switched {(on ? "on" : "off")} by {by}.");
        _mainloop.QueueMainWorkItem(s =>
        {
            if (_arenaManager.FindArena(s.arenaName) is not { } a) return;
            if (s.on && a.Status != ArenaState.Running) return; // gone or going: nothing to load (a destroyed arena must not get a run)
            ScriptSync(a, force: s.on, s.script);
        }, (arenaName, on, script));
    }

    private void DiscardNow(string arenaName, string script)
    {
        if (_arenaManager.FindArena(arenaName) is { } a && _scripts.TryGetValue(a, out var run) && run.Set.Get(script) is { } s) s.DiscardSavedData();
    }

    /// <summary>
    /// Deletes one script's saved data (kept 7 days for staff to restore). Main loop only: the rows go and the running script forgets
    /// what it had loaded in the same turn, so it can't flush them back.
    /// </summary>
    internal long? DeleteScriptData(string arenaName, string script, string by)
    {
        var key = _arenaManager.FindArena(arenaName)?.BaseName ?? arenaName;
        var id = Store.DeleteScriptData(key, script, by);
        DiscardNow(arenaName, script);
        Log(LogLevel.Info, $"{{{arenaName}}} Script {script}: saved data deleted by {by}" + (id is { } i ? $" (kept as copy {i} for 7 days)." : " (there was none)."));
        return id;
    }

    /// <summary>
    /// Staff restored a kept copy: the running script drops what it had loaded (without saving) and reads the restored data.
    /// Main loop only (?scriptrestore runs there), in the same turn as the restore, so the script can't flush its old data over it.
    /// </summary>
    internal void ScriptDataRestored(string arenaName, string script) => DiscardNow(arenaName, script);

    /// <summary>The map's label names for labels(), read off the main loop.</summary>
    private void LoadScriptLabels(Arena arena, ScriptRun run)
    {
        if (_rulesMap is not { } map) return;
        var load = ++run.LabelLoads;
        _ = Task.Run(async () =>
        {
            IReadOnlyList<string> names = [];
            IReadOnlyList<MapLabel> labels = [];
            try
            {
                if (await map.GetMapFilenameAsync(arena, null) is { } path && File.Exists(path))
                {
                    labels = MapLabels.Read(await File.ReadAllBytesAsync(path));
                    names = labels.Select(l => l.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                }
            }
            catch (Exception ex) { Log(LogLevel.Warn, $"{{{arena.Name}}} Script: can't read the map's labels: {ex.Message}"); }
            _mainloop.QueueMainWorkItem(s =>
            {
                if (s.run.LabelLoads != s.load) return;
                s.run.Host.LabelNames = s.names;
                s.run.Host.LabelPoints = s.labels;
            }, (run, load, names, labels));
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

        /// <summary>The map's labels with their places (point labels and flag spots have one), read with the names.</summary>
        public IReadOnlyList<MapLabel> LabelPoints { get; set; } = [];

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

        public IReadOnlyList<ScriptPoint> Points(string name) => ScriptPoint.Of(LabelPoints, name);

        public void MoveObject(short id, int x, int y, double seconds) => o.ScriptMoveObject(arena, id, x, y, seconds);

        public void Warp(int pilotId, int x, int y)
        {
            if (Find(pilotId) is { } p) o.ScriptWarp(p, x, y);
        }

        public string? Setting(string section, string key) => arena.Cfg is { } cfg ? o._configManager.GetStr(cfg, section, key) : null;

        private Player? Find(int id) => o.PlayersIn(arena, ships: false).FirstOrDefault(p => p.Id == id);

        private ScriptPilot View(Player p) => o.ScriptPilotOf(p) with { PersonId = p.Flags.Authenticated ? o.PersonOf(p, p.Name) : null };

        /// <summary>Script lines stack below the built-in ones (the score, lives and base holds end near y 164), 20 px apart by id.</summary>
        private static HudPlace ScriptPlace(byte id) =>
            new(true, TopCentre, 0, (short)(190 + 20 * Math.Clamp(id - FirstScriptHudId, 0, 40)), 0, HudTimers.DefaultRgba, false);
    }
}
