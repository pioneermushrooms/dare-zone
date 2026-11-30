using Dare.Arenas.Core;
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
// Spec: docs/superpowers/specs/2026-11-28-live-hud-timers-design.md. Mainloop only, except the packet handler.
public sealed partial class ArenaOwnership
{
    internal const string TimersFile = "timers.json";
    private const byte RoundTimerId = 1, HoldTimerId = 2;
    private const byte TopCentre = 6; // Lvz.REFS / hud.rs screen_refs: below the energy bar, centred

    private sealed record HudTimer(string Label, DateTime EndsAt, byte Anchor, short Dy, byte Style, uint Rgba, short? Team);
    private sealed record HudText(string Text, short Dy, byte Style, uint Rgba);

    private INetwork? _hudNetwork;
    private readonly HashSet<Player> _hudPlayers = new();
    private readonly Dictionary<Arena, Dictionary<byte, HudTimer>> _hudBuiltIn = new();
    private readonly Dictionary<Arena, HudTimerSet> _hudSets = new();
    private readonly Dictionary<Arena, Dictionary<byte, HudText>> _hudTexts = new();
    private readonly Dictionary<Player, Dictionary<byte, HudText>> _hudPlayerTexts = new();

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
    }

    // ---- clients ------------------------------------------------------------------------------------

    private void Packet_DareHello(Player player, ReadOnlySpan<byte> data, NetReceiveFlags flags)
    {
        if (!DareHud.TryParseHello(data, out _, out var caps) || (caps & DareHud.CapTimers) == 0) return;
        _mainloop.QueueMainWorkItem(p =>
        {
            if (p.Arena is not { } arena) return; // the client says hello when the zone gives it its id in the arena
            _hudPlayers.Add(p);
            TablesHello(p, caps);
            SendHudState(p, arena);
        }, player);
    }

    private void Callback_HudPlayerAction(Player player, PlayerAction action, Arena? arena)
    {
        if (action is PlayerAction.LeaveArena or PlayerAction.Disconnect) { _hudPlayers.Remove(player); _hudPlayerTexts.Remove(player); }
    }

    /// <summary>Everything live in the arena, for a client that just said hello.</summary>
    private void SendHudState(Player p, Arena arena)
    {
        Send(p, DareHud.ClearAll());
        var now = DateTime.UtcNow;
        if (_hudBuiltIn.TryGetValue(arena, out var built))
            foreach (var (id, t) in built)
                if (t.Team is null || t.Team == p.Freq) Send(p, TimerBytes(id, t.Label, t.EndsAt - now, t.Anchor, 0, t.Dy, t.Style, t.Rgba));
        if (_hudTexts.TryGetValue(arena, out var texts))
            foreach (var (id, t) in texts) Send(p, TextBytes(id, t));
        if (_hudPlayerTexts.TryGetValue(p, out var mine))
            foreach (var (id, t) in mine) Send(p, TextBytes(id, t));
        if (_hudSets.TryGetValue(arena, out var set))
            foreach (var (d, left) in set.Running(now))
                if (d.Team is null || d.Team == p.Freq) Send(p, TimerBytes(set.HudId(d), d.Label, left, d.Anchor, d.Dx, d.Dy, d.Style, d.Rgba));
    }

    private void Send(Player p, byte[] data) => _hudNetwork?.SendToOne(p, data, NetSendFlags.Reliable);

    private void SendHud(Arena arena, byte[] data, short? team = null)
    {
        foreach (var p in _hudPlayers)
            if (p.Arena == arena && (team is null || p.Freq == team)) Send(p, data);
    }

    private static byte[] TimerBytes(byte id, string label, TimeSpan left, byte anchor, short dx, short dy, byte style, uint rgba) =>
        DareHud.TimerSet(id, paused: false, countsUp: false, (uint)Math.Max(0, left.TotalMilliseconds), anchor, dx, dy, style, rgba, label);

    // ---- built-in timers and banners (called from the flag rule, the round clock and King of the Hill) --

    private void ShowBuiltIn(Arena arena, byte id, string label, TimeSpan left, short dy = 0, byte style = 1, uint rgba = HudTimers.DefaultRgba)
    {
        if (!_hudBuiltIn.TryGetValue(arena, out var built)) _hudBuiltIn[arena] = built = new();
        built[id] = new HudTimer(label, DateTime.UtcNow + left, TopCentre, dy, style, rgba, null);
        SendHud(arena, TimerBytes(id, label, left, TopCentre, 0, dy, style, rgba));
    }

    private void ClearBuiltIn(Arena arena, byte id)
    {
        if (_hudBuiltIn.TryGetValue(arena, out var built) && built.Remove(id)) SendHud(arena, DareHud.TimerClear(id));
    }

    private static byte[] TextBytes(byte id, HudText t) => DareHud.Text(id, TopCentre, 0, t.Dy, t.Style, t.Rgba, t.Text);

    /// <summary>A line of text that stays on our clients' screens (the score line, a hold), for the whole arena.</summary>
    private void ShowText(Arena arena, byte id, string text, short dy, byte style = 1, uint rgba = HudTimers.DefaultRgba)
    {
        if (!_hudTexts.TryGetValue(arena, out var texts)) _hudTexts[arena] = texts = new();
        var t = new HudText(text, dy, style, rgba);
        if (texts.TryGetValue(id, out var old) && old == t) return;
        texts[id] = t;
        SendHud(arena, TextBytes(id, t));
    }

    /// <summary>A line of text for one pilot only (their lives); only if they said hello, and resent when they do.</summary>
    private void ShowTextTo(Player p, byte id, string text, short dy, byte style = 0, uint rgba = HudTimers.DefaultRgba)
    {
        if (!_hudPlayerTexts.TryGetValue(p, out var texts)) _hudPlayerTexts[p] = texts = new();
        var t = new HudText(text, dy, style, rgba);
        if (texts.TryGetValue(id, out var old) && old == t) return;
        texts[id] = t;
        if (_hudPlayers.Contains(p)) Send(p, TextBytes(id, t));
    }

    private void ClearText(Arena arena, byte id)
    {
        if (_hudTexts.TryGetValue(arena, out var texts) && texts.Remove(id)) SendHud(arena, DareHud.TimerClear(id));
    }

    private void ClearTextTo(Player p, byte id)
    {
        if (_hudPlayerTexts.TryGetValue(p, out var texts) && texts.Remove(id) && _hudPlayers.Contains(p)) Send(p, DareHud.TimerClear(id));
    }

    private void HudBanner(Arena arena, string text, uint rgba = 0xFFD84AFF, ushort ms = 4000) =>
        SendHud(arena, DareHud.Banner(ms, 1, rgba, text));

    // ---- game events --------------------------------------------------------------------------------

    /// <summary>A game event for the arena's own timers ("round.started", "flag.hold.won", ...).</summary>
    private void HudEvent(Arena arena, string ev)
    {
        if (_hudSets.TryGetValue(arena, out var set)) ApplyHudChanges(arena, set, set.On(ev, DateTime.UtcNow));
    }

    private void Callback_HudKingStarted(Arena arena, IReadOnlySet<Player> crowned) => HudEvent(arena, "king.started");
    private void Callback_HudGoal(Arena arena, Player player, byte ballId, TileCoordinates goal) => HudEvent(arena, "goal.scored");

    private bool TickHud()
    {
        var now = DateTime.UtcNow;
        foreach (var (arena, set) in _hudSets.ToList()) ApplyHudChanges(arena, set, set.Tick(now));
        foreach (var built in _hudBuiltIn.Values) // forget built-ins that ran out (the client already shows zero)
            foreach (var id in built.Where(kv => kv.Value.EndsAt <= now - TimeSpan.FromSeconds(2)).Select(kv => kv.Key).ToList()) built.Remove(id);
        return true;
    }

    private void ApplyHudChanges(Arena arena, HudTimerSet set, IReadOnlyList<HudChange> changes)
    {
        foreach (var c in changes)
        {
            var id = set.HudId(c.Timer);
            switch (c.Kind)
            {
                case HudChangeKind.Started:
                    SendHud(arena, TimerBytes(id, c.Timer.Label, c.Left, c.Timer.Anchor, c.Timer.Dx, c.Timer.Dy, c.Timer.Style, c.Timer.Rgba), c.Timer.Team);
                    break;
                case HudChangeKind.Stopped:
                case HudChangeKind.Ended:
                    SendHud(arena, DareHud.TimerClear(id), c.Timer.Team);
                    if (c.Kind == HudChangeKind.Ended) foreach (var a in c.Actions) RunTimerAction(arena, a);
                    break;
            }
        }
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
    }

    /// <summary>The owner API wrote an arena's timers: reload them if the arena is running.</summary>
    internal void ReloadHudTimers(string arenaName) =>
        _mainloop.QueueMainWorkItem(name => { if (_arenaManager.FindArena(name) is { } a) LoadHudTimers(a); }, arenaName);

    private void ForgetHud(Arena arena)
    {
        _hudBuiltIn.Remove(arena);
        _hudSets.Remove(arena);
        _hudTexts.Remove(arena);
    }
}
