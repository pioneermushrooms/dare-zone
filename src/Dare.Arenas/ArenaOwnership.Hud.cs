using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;
using SS.Core;
using SS.Core.ComponentCallbacks;
using SS.Core.ComponentInterfaces;
using SS.Core.Map;
using SS.Packets.Game;

namespace Dare.Arenas;

// Live HUD timers for our clients (oss-client, browser and native). A client says hello on packet type 0x3F
// after entering an arena (DareHud in Core); from then on the zone sends it the arena's timers and banners on
// 0x3F, and it draws them itself. Continuum never says hello, so it never gets one.
//  - Built-in timers: id 1 the round (GameMode:RoundTime), id 2 a flag hold countdown.
//  - The game mode's own timers (HudTimerSet; ids 16+) come from arenas/<arena>/timers.json, written by the
//    owner API (/api/gamemode/timers). Game events start, stop and restart them; end actions run here.
//  - hud.json (HudLayout in Core; /api/gamemode/hud) places and styles the built-ins, hides owner timers from the
//    screen, and puts timers and boards on the map (06, 07; only to clients with CapMap). No hud.json = today's layout.
// Specs: docs/superpowers/specs/2026-11-28-live-hud-timers-design.md, 2026-11-30-game-mode-phase5-hud-design.md.
// Mainloop only, except the packet handler and the layout's file and map reads.
public sealed partial class ArenaOwnership
{
    internal const string TimersFile = "timers.json", HudFile = "hud.json";
    private const byte RoundTimerId = 1, HoldTimerId = 2;
    private const byte TopCentre = 6; // Lvz.REFS / hud.rs screen_refs: below the energy bar, centred
    private const uint Gold = 0xFFD84AFF;

    // Today's places (an arena without hud.json): every built-in at top centre, stacked.
    private static readonly HudPlace RoundPlace = new(true, TopCentre, 0, 0, 0, HudTimers.DefaultRgba, false);
    private static readonly HudPlace FlagHoldPlace = new(true, TopCentre, 0, 18, 1, Gold, false);
    private static readonly HudPlace ScorePlace = new(true, TopCentre, 0, 40, 0, HudTimers.DefaultRgba, false);
    private static readonly HudPlace LivesPlace = new(true, TopCentre, 0, 56, 0, HudTimers.DefaultRgba, false);
    private static readonly HudPlace BasesPlace = new(true, TopCentre, 0, 74, 0, Gold, false);
    private static HudPlace BannerPlace(uint rgba) => new(true, 1, 0, 0, 1, rgba, false);

    /// <summary>A built-in timer: which item it is (hud.json key), its default place, who it's about (team colour), its stack offset, its base.</summary>
    private sealed record HudTimer(string Key, HudPlace Def, string Label, DateTime EndsAt, TimeSpan Total, short? About, short Stack, string? Base);
    private sealed record HudText(string Key, HudPlace Def, string Text, short? About);
    /// <summary>A map object as last sent: timer (Lines null) or board; compared to send only changes.</summary>
    private sealed record MapWant(byte Id, short? Team, string Label, DateTime EndsAt, int TotalMs, ushort X, ushort Y, byte Style, uint Rgba, string? Lines);

    private INetwork? _hudNetwork;
    private readonly Dictionary<Player, ushort> _hudPlayers = new();
    private readonly Dictionary<Arena, Dictionary<byte, HudTimer>> _hudBuiltIn = new();
    private readonly Dictionary<Arena, HudTimerSet> _hudSets = new();
    private readonly Dictionary<Arena, Dictionary<byte, HudText>> _hudTexts = new();
    private readonly Dictionary<Player, Dictionary<byte, HudText>> _hudPlayerTexts = new();
    private readonly Dictionary<Arena, HudLayout> _hudLayouts = new();
    private readonly Dictionary<Arena, int> _hudLayoutLoads = new();
    private readonly Dictionary<Arena, Dictionary<byte, MapWant>> _hudMapSent = new();

    private void StartHud(IComponentBroker broker)
    {
        _hudNetwork = broker.GetInterface<INetwork>();
        _hudNetwork?.AddPacket((C2SPacketType)DareHud.Type, Packet_DareHello);
        PlayerActionCallback.Register(broker, Callback_HudPlayerAction);
        KothStartedCallback.Register(broker, Callback_HudKingStarted);
        BallGoalCallback.Register(broker, Callback_HudGoal);
        _mainloopTimer.SetTimer(TickHud, 1000, 1000, null);
    }

    private void StopHud(IComponentBroker broker)
    {
        _mainloopTimer.ClearTimer(TickHud, null);
        PlayerActionCallback.Unregister(broker, Callback_HudPlayerAction);
        KothStartedCallback.Unregister(broker, Callback_HudKingStarted);
        BallGoalCallback.Unregister(broker, Callback_HudGoal);
        if (_hudNetwork is not null)
        {
            _hudNetwork.RemovePacket((C2SPacketType)DareHud.Type, Packet_DareHello);
            broker.ReleaseInterface(ref _hudNetwork);
        }
        _hudPlayers.Clear(); _hudBuiltIn.Clear(); _hudSets.Clear(); _hudTexts.Clear(); _hudPlayerTexts.Clear();
        _hudLayouts.Clear(); _hudLayoutLoads.Clear(); _hudMapSent.Clear();
    }

    // ---- clients ------------------------------------------------------------------------------------

    private void Packet_DareHello(Player player, ReadOnlySpan<byte> data, NetReceiveFlags flags)
    {
        if (!DareHud.TryParseHello(data, out _, out var caps) || (caps & DareHud.CapTimers) == 0) return;
        _mainloop.QueueMainWorkItem(s =>
        {
            if (s.player.Arena is not { } arena) return; // the client says hello when the zone gives it its id in the arena
            _hudPlayers[s.player] = s.caps;
            TablesHello(s.player, s.caps);
            SendHudState(s.player, arena);
        }, (player, caps));
    }

    private void Callback_HudPlayerAction(Player player, PlayerAction action, Arena? arena)
    {
        if (action is PlayerAction.LeaveArena or PlayerAction.Disconnect) { _hudPlayers.Remove(player); _hudPlayerTexts.Remove(player); _scriptPersons.Remove(player); }
    }

    private bool HudHello(Player p) => _hudPlayers.ContainsKey(p);

    private HudLayout LayoutOf(Arena arena) => _hudLayouts.GetValueOrDefault(arena) ?? HudLayout.Default;

    /// <summary>Everything live in the arena, for a client that just said hello (or after the layout changed).</summary>
    private void SendHudState(Player p, Arena arena)
    {
        Send(p, DareHud.ClearAll());
        var now = DateTime.UtcNow;
        var layout = LayoutOf(arena);
        if (_hudBuiltIn.TryGetValue(arena, out var built))
            foreach (var (id, t) in built)
                if (BuiltInBytes(layout, id, t, now) is { } b) Send(p, b);
        if (_hudTexts.TryGetValue(arena, out var texts))
            foreach (var (id, t) in texts)
                if (TextBytes(layout, id, t) is { } b) Send(p, b);
        if (_hudPlayerTexts.TryGetValue(p, out var mine))
            foreach (var (id, t) in mine)
                if (TextBytes(layout, id, t) is { } b) Send(p, b);
        if (_hudSets.TryGetValue(arena, out var set))
            foreach (var (d, left) in set.Running(now))
                if ((d.Team is null || d.Team == p.Freq) && layout.ShowsTimer(d.Id)) Send(p, OwnerTimerBytes(set, d, left));
        if (_hudPlayers.GetValueOrDefault(p) is var caps && (caps & DareHud.CapMap) != 0 && _hudMapSent.TryGetValue(arena, out var sent))
            foreach (var w in sent.Values)
                if (w.Team is null || w.Team == p.Freq) Send(p, MapBytes(w, now));
    }

    private void Send(Player p, byte[] data) => _hudNetwork?.SendToOne(p, data, NetSendFlags.Reliable);

    private void SendHud(Arena arena, byte[] data, short? team = null, bool mapOnly = false)
    {
        foreach (var (p, caps) in _hudPlayers)
            if (p.Arena == arena && (team is null || p.Freq == team) && (!mapOnly || (caps & DareHud.CapMap) != 0)) Send(p, data);
    }

    private static uint Colour(HudPlace place, short? about) =>
        place.TeamColour ? (about is { } a ? DareHud.TeamRgba(a) : HudTimers.DefaultRgba) : place.Rgba ?? HudTimers.DefaultRgba;

    private static uint TotalMs(TimeSpan t) => (uint)Math.Clamp(t.TotalMilliseconds, 0, uint.MaxValue);

    /// <summary>A built-in timer's bytes at its place, or null when hud.json hides it.</summary>
    private static byte[]? BuiltInBytes(HudLayout layout, byte id, HudTimer t, DateTime now)
    {
        var at = layout.Place(t.Key, t.Def);
        if (!at.Show) return null;
        return DareHud.TimerSet(id, paused: false, countsUp: false, TotalMs(t.EndsAt - now), at.Anchor, at.Dx, (short)(at.Dy + t.Stack),
            at.Style, Colour(at, t.About), t.Label, TotalMs(t.Total));
    }

    private static byte[]? TextBytes(HudLayout layout, byte id, HudText t)
    {
        var at = layout.Place(t.Key, t.Def);
        return at.Show ? DareHud.Text(id, at.Anchor, at.Dx, at.Dy, at.Style, Colour(at, t.About), t.Text) : null;
    }

    private static byte[] OwnerTimerBytes(HudTimerSet set, TimerDef d, TimeSpan left) =>
        DareHud.TimerSet(set.HudId(d), paused: false, countsUp: false, TotalMs(left), d.Anchor, d.Dx, d.Dy, d.Style, d.Rgba, d.Label, (uint)d.Seconds * 1000);

    // ---- built-in timers and banners (called from the flag rule, the round clock and King of the Hill) --

    /// <summary>A built-in timer (<paramref name="key"/> names it in hud.json); <paramref name="about"/> is the team it's about.</summary>
    private void ShowBuiltIn(Arena arena, byte id, string key, HudPlace def, string label, TimeSpan left, short? about = null, short stack = 0, string? baseName = null)
    {
        if (!_hudBuiltIn.TryGetValue(arena, out var built)) _hudBuiltIn[arena] = built = new();
        var now = DateTime.UtcNow;
        var t = new HudTimer(key, def, label, now + left, left, about, stack, baseName);
        // The same timer again (a script's restart in a loop): nothing to send, and no map sync.
        if (built.TryGetValue(id, out var old) && old with { EndsAt = t.EndsAt } == t && (t.EndsAt - old.EndsAt).Duration() < TimeSpan.FromMilliseconds(250)) return;
        var had = built.ContainsKey(id);
        built[id] = t;
        if (BuiltInBytes(LayoutOf(arena), id, t, now) is { } b) SendHud(arena, b);
        else if (had) SendHud(arena, DareHud.TimerClear(id));
        SyncMapObjects(arena);
    }

    private void ClearBuiltIn(Arena arena, byte id)
    {
        if (_hudBuiltIn.TryGetValue(arena, out var built) && built.Remove(id)) { SendHud(arena, DareHud.TimerClear(id)); SyncMapObjects(arena); }
    }

    /// <summary>A line of text that stays on our clients' screens (the score line), for the whole arena.</summary>
    private void ShowText(Arena arena, byte id, string key, HudPlace def, string text)
    {
        if (!_hudTexts.TryGetValue(arena, out var texts)) _hudTexts[arena] = texts = new();
        var t = new HudText(key, def, text, null);
        if (texts.TryGetValue(id, out var old) && old == t) return;
        texts[id] = t;
        SendHud(arena, TextBytes(LayoutOf(arena), id, t) ?? DareHud.TimerClear(id));
        SyncMapObjects(arena);
    }

    /// <summary>A line of text for one pilot only (their lives); only if they said hello, and resent when they do.</summary>
    private void ShowTextTo(Player p, byte id, string key, HudPlace def, string text)
    {
        if (!_hudPlayerTexts.TryGetValue(p, out var texts)) _hudPlayerTexts[p] = texts = new();
        var t = new HudText(key, def, text, p.Freq);
        if (texts.TryGetValue(id, out var old) && old == t) return;
        texts[id] = t;
        if (HudHello(p) && p.Arena is { } arena) Send(p, TextBytes(LayoutOf(arena), id, t) ?? DareHud.TimerClear(id));
    }

    private void ClearText(Arena arena, byte id)
    {
        if (_hudTexts.TryGetValue(arena, out var texts) && texts.Remove(id)) { SendHud(arena, DareHud.TimerClear(id)); SyncMapObjects(arena); }
    }

    private void ClearTextTo(Player p, byte id)
    {
        if (_hudPlayerTexts.TryGetValue(p, out var texts) && texts.Remove(id) && HudHello(p)) Send(p, DareHud.TimerClear(id));
    }

    private void HudBanner(Arena arena, string text, uint rgba = Gold, ushort ms = 4000, short? about = null)
    {
        if (BannerBytes(arena, text, rgba, ms, about) is { } b) SendHud(arena, b);
    }

    /// <summary>A banner at the arena's banner place and look (hud.json "banner"), or null when hidden.</summary>
    private byte[]? BannerBytes(Arena arena, string text, uint rgba, ushort ms = 4000, short? about = null)
    {
        var at = LayoutOf(arena).Place("banner", BannerPlace(rgba));
        if (!at.Show) return null;
        return DareHud.Banner(ms, at.Style, Colour(at, about), text, at.HasPlace ? (at.Anchor, at.Dx, at.Dy) : null);
    }

    // ---- timers and boards on the map (hud.json "map") ------------------------------------------------

    /// <summary>What each map object should show now; null when nothing (its item isn't running).</summary>
    private IEnumerable<MapWant> MapWants(Arena arena, DateTime now)
    {
        var layout = LayoutOf(arena);
        if (layout.Map.Count == 0) yield break;
        var built = _hudBuiltIn.GetValueOrDefault(arena);
        _hudSets.TryGetValue(arena, out var set);
        foreach (var o in layout.Map)
        {
            uint Col(short? about) => o.TeamColour ? (about is { } a ? DareHud.TeamRgba(a) : HudTimers.DefaultRgba) : o.Rgba ?? HudTimers.DefaultRgba;
            MapWant Timer(string label, DateTime ends, TimeSpan total, short? about, short? team) =>
                new(o.HudId, team, label, ends, (int)TotalMs(total), o.X, o.Y, o.Style, Col(about), null);
            switch (o.Show)
            {
                case HudMapShow.Round:
                    if (built?.GetValueOrDefault(RoundTimerId) is { } r && r.EndsAt > now) yield return Timer(r.Label, r.EndsAt, r.Total, null, null);
                    break;
                case HudMapShow.Bases:
                    if (built?.Values.FirstOrDefault(t => t.Base is not null && t.Base.Equals(o.BaseLabel, StringComparison.OrdinalIgnoreCase) && t.EndsAt > now) is { } h)
                        yield return Timer(h.About is { } team ? MapLabels.TeamName(team) : h.Label, h.EndsAt, h.Total, h.About, null);
                    break;
                case HudMapShow.Timer:
                    if (set is not null)
                        foreach (var (d, left) in set.Running(now))
                            if (d.Id.Equals(o.TimerId, StringComparison.OrdinalIgnoreCase))
                                yield return Timer(d.Label, now + left, TimeSpan.FromSeconds(d.Seconds), d.Team, d.Team);
                    break;
                case HudMapShow.Score:
                    if (_hudTexts.GetValueOrDefault(arena)?.ContainsKey(ScoreTextId) == true && _rules.TryGetValue(arena, out var s) && s.Score.Scores.Count > 0)
                    {
                        var lines = string.Join("\n", s.Score.Scores.Take(DareHud.MaxBoardLines).Select(kv =>
                            $"{(o.TeamColour || o.Rgba is null ? DareHud.TeamRgba(kv.Key) : o.Rgba.Value):X8}|{MapLabels.TeamName(kv.Key)} {kv.Value}"));
                        var title = s.Config.WinScore > 0 ? $"First to {s.Config.WinScore}" : "Score";
                        yield return new MapWant(o.HudId, null, title, default, 0, o.X, o.Y, o.Style, 0, lines);
                    }
                    break;
            }
        }
    }

    private static byte[] MapBytes(MapWant w, DateTime now)
    {
        if (w.Lines is null)
            return DareHud.MapTimerSet(w.Id, paused: false, countsUp: false, TotalMs(w.EndsAt - now), w.X, w.Y, w.Style, w.Rgba, w.Label, (uint)w.TotalMs);
        var lines = w.Lines.Split('\n').Select(l => { var bar = l.IndexOf('|'); return (Convert.ToUInt32(l[..bar], 16), l[(bar + 1)..]); }).ToList();
        return DareHud.MapBoard(w.Id, w.X, w.Y, w.Style, w.Label, lines);
    }

    /// <summary>Sends our clients the map objects that changed since last time (and clears those that stopped).</summary>
    private void SyncMapObjects(Arena arena)
    {
        var now = DateTime.UtcNow;
        var want = MapWants(arena, now).ToDictionary(w => w.Id);
        if (!_hudMapSent.TryGetValue(arena, out var sent))
        {
            if (want.Count == 0) return;
            _hudMapSent[arena] = sent = new();
        }
        foreach (var (id, old) in sent.ToList())
            if (!want.ContainsKey(id)) { sent.Remove(id); SendHud(arena, DareHud.TimerClear(id), old.Team, mapOnly: true); }
        foreach (var (id, w) in want)
        {
            if (sent.TryGetValue(id, out var old) && old == w) continue;
            if (old is not null && old.Team != w.Team) SendHud(arena, DareHud.TimerClear(id), old.Team, mapOnly: true);
            sent[id] = w;
            SendHud(arena, MapBytes(w, now), w.Team, mapOnly: true);
        }
    }

    // ---- game events --------------------------------------------------------------------------------

    /// <summary>A game event for the arena's own timers ("round.started", "flag.hold.won", ...).</summary>
    private void HudEvent(Arena arena, string ev, params (string Key, object? Value)[] fields)
    {
        if (_hudSets.TryGetValue(arena, out var set)) ApplyHudChanges(arena, set, set.On(ev, DateTime.UtcNow));
        if (HasScript(arena)) ScriptEvent(arena, GameEvent.Of(ev, fields)); // timers match on the name; the script gets the payload too
    }

    private void Callback_HudKingStarted(Arena arena, IReadOnlySet<Player> crowned) => HudEvent(arena, "king.started", ("pilots", Pilots(arena, crowned)));
    private void Callback_HudGoal(Arena arena, Player player, byte ballId, TileCoordinates goal) =>
        HudEvent(arena, "goal.scored", ("pilot", Pilot(arena, player)), ("team", player.Freq), ("ball", (int)ballId));

    private bool TickHud()
    {
        var now = DateTime.UtcNow;
        foreach (var (arena, set) in _hudSets.ToList()) ApplyHudChanges(arena, set, set.Tick(now));
        foreach (var built in _hudBuiltIn.Values) // forget built-ins that ran out (the client already shows zero)
            foreach (var id in built.Where(kv => kv.Value.EndsAt <= now - TimeSpan.FromSeconds(2)).Select(kv => kv.Key).ToList()) built.Remove(id);
        foreach (var arena in _hudMapSent.Keys.ToList()) SyncMapObjects(arena); // map objects whose item ran out
        return true;
    }

    private void ApplyHudChanges(Arena arena, HudTimerSet set, IReadOnlyList<HudChange> changes)
    {
        var layout = LayoutOf(arena);
        foreach (var c in changes)
        {
            var id = set.HudId(c.Timer);
            switch (c.Kind)
            {
                case HudChangeKind.Started:
                    if (layout.ShowsTimer(c.Timer.Id)) SendHud(arena, OwnerTimerBytes(set, c.Timer, c.Left), c.Timer.Team);
                    break;
                case HudChangeKind.Stopped:
                case HudChangeKind.Ended:
                    SendHud(arena, DareHud.TimerClear(id), c.Timer.Team);
                    if (c.Kind == HudChangeKind.Ended) foreach (var a in c.Actions) RunTimerAction(arena, a);
                    break;
            }
        }
        if (changes.Count > 0) SyncMapObjects(arena);
    }

    private void RunTimerAction(Arena arena, string action)
    {
        var i = action.IndexOf(':');
        var (verb, arg) = i < 0 ? (action, "") : (action[..i], action[(i + 1)..].Trim());
        switch (verb.ToLowerInvariant())
        {
            case "message": if (arg.Length > 0) _chat.SendArenaMessage(arena, arg.Length > 200 ? arg[..200] : arg); break;
            case "banner": if (arg.Length > 0) HudBanner(arena, arg); break;
            case "endround": EndRoundNow(arena); break;
            case "start": break; // HudTimerSet already started it
        }
    }

    // ---- the arena's own timers (timers.json) -----------------------------------------------------------

    /// <summary>Reads arenas/&lt;arena&gt;/timers.json (on Create, ConfChanged and after the owner API writes it).</summary>
    private void LoadHudTimers(Arena arena)
    {
        var path = Path.Combine(ArenasDir, arena.BaseName, TimersFile);
        string? json = null;
        try { if (File.Exists(path)) json = File.ReadAllText(path); }
        catch (IOException ex) { Log(LogLevel.Warn, $"{{{arena.Name}}} GameMode: can't read {TimersFile}: {ex.Message}"); }
        var defs = HudTimers.Parse(json, out var error);
        if (error is not null) Log(LogLevel.Warn, $"{{{arena.Name}}} GameMode: {TimersFile}: {error}");
        if (_hudSets.Remove(arena, out var old))
            foreach (var (d, _) in old.Running(DateTime.UtcNow)) SendHud(arena, DareHud.TimerClear(old.HudId(d)), d.Team);
        if (defs.Count > 0) _hudSets[arena] = new HudTimerSet(defs);
        SyncMapObjects(arena);
    }

    /// <summary>The owner API wrote an arena's timers: reload them if the arena is running.</summary>
    internal void ReloadHudTimers(string arenaName) =>
        _mainloop.QueueMainWorkItem(name => { if (_arenaManager.FindArena(name) is { } a) LoadHudTimers(a); }, arenaName);

    // ---- the arena's HUD layout (hud.json) ---------------------------------------------------------------

    /// <summary>
    /// Reads arenas/&lt;arena&gt;/hud.json and the map's labels off the mainloop (a base's centre means scanning its
    /// region's tiles), then swaps the layout in and resends our clients' HUD. On Create, ConfChanged and after the API writes it.
    /// </summary>
    private void LoadHudLayout(Arena arena)
    {
        var load = _hudLayoutLoads.GetValueOrDefault(arena) + 1;
        _hudLayoutLoads[arena] = load;
        var path = Path.Combine(ArenasDir, arena.BaseName, HudFile);
        var map = _rulesMap;
        _ = Task.Run(async () =>
        {
            HudLayout layout = HudLayout.Default;
            IReadOnlyList<string> problems = [];
            try
            {
                var json = File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
                IReadOnlyList<MapLabel> labels = [];
                if (json is not null && json.Contains("\"label\"") && map is not null && await map.GetMapFilenameAsync(arena, null) is { } lvl && File.Exists(lvl))
                    labels = MapLabels.Read(await File.ReadAllBytesAsync(lvl));
                layout = HudLayout.Parse(json, labels, name => map is null ? null : RegionCentre(map, arena, name), out problems);
            }
            catch (Exception ex) // a file it can't read, or the arena's map cleared meanwhile (FindRegionByName throws then)
            { layout = HudLayout.Default; problems = [$"can't load {HudFile}: {ex.Message}"]; }
            _mainloop.QueueMainWorkItem(s =>
            {
                if (_hudLayoutLoads.GetValueOrDefault(s.arena) != s.load) return; // a newer load is on its way
                foreach (var why in s.problems) Log(LogLevel.Warn, $"{{{s.arena.Name}}} GameMode: {HudFile}: {why}");
                var before = LayoutOf(s.arena);
                if (ReferenceEquals(before, HudLayout.Default) && ReferenceEquals(s.layout, HudLayout.Default)) return;
                if (ReferenceEquals(s.layout, HudLayout.Default)) _hudLayouts.Remove(s.arena); else _hudLayouts[s.arena] = s.layout;
                _hudMapSent.Remove(s.arena);
                var want = MapWants(s.arena, DateTime.UtcNow).ToDictionary(w => w.Id);
                if (want.Count > 0) _hudMapSent[s.arena] = want;
                foreach (var p in _hudPlayers.Keys.ToList())
                    if (p.Arena == s.arena) SendHudState(p, s.arena);
            }, (arena, load, layout, problems));
        });
    }

    /// <summary>A region's centre in map pixels: the mean of its tiles (MapRegion has no bounds), or null.</summary>
    private static (int X, int Y)? RegionCentre(IMapData map, Arena arena, string name)
    {
        if (map.FindRegionByName(arena, name) is not { } region) return null;
        long sx = 0, sy = 0, n = 0;
        for (short y = 0; y < 1024; y++)
            for (short x = 0; x < 1024; x++)
                if (region.ContainsCoordinate(x, y)) { sx += x; sy += y; n++; }
        return n == 0 ? null : ((int)(sx / n) * 16 + 8, (int)(sy / n) * 16 + 8);
    }

    /// <summary>The owner API wrote an arena's hud.json: reload it if the arena is running.</summary>
    internal void ReloadHudLayout(string arenaName) =>
        _mainloop.QueueMainWorkItem(name => { if (_arenaManager.FindArena(name) is { } a) LoadHudLayout(a); }, arenaName);

    private void ForgetHud(Arena arena)
    {
        _hudBuiltIn.Remove(arena);
        _hudSets.Remove(arena);
        _hudTexts.Remove(arena);
        _hudLayouts.Remove(arena);
        _hudLayoutLoads.Remove(arena);
        _hudMapSent.Remove(arena);
    }
}
