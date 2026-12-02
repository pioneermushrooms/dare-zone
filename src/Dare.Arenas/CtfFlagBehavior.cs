using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;
using SS.Core;
using SS.Core.ComponentInterfaces;
using SS.Core.Map;
using SS.Core.Modules.FlagGame;

namespace Dare.Arenas;

// Capture the flag (GameMode:Rule Ctf): one flag per team on its flag spot (flag id = team). An enemy picks a flag up;
// a teammate touching their own dropped flag sends it home; a carrier entering their own base captures. Dropped flags
// lie where the carrier was and go home after GameMode:CtfReturnSec. The flag game calls this from its own threads,
// so the state is locked and anything for the HUD or chat is queued onto the mainloop.
// Spec: docs/superpowers/specs/2026-11-29-game-mode-phase4-rules-design.md.
public sealed partial class ArenaOwnership
{
    private enum CtfMode { Default, Inert, Active }

    /// <summary>
    /// The arena's flag behaviour, registered once (the first time the arena runs capture the flag) and kept for the arena's
    /// life: SubspaceServer can't unregister an interface the flag game still holds, so this one asks each time what the
    /// arena runs now. Capture the flag with a ready map: our rules. Capture the flag still missing labels: no flags at all.
    /// Anything else: the server's own DefaultCarryFlagBehavior.
    /// </summary>
    private sealed class CtfFlagBehavior(ArenaOwnership owner, Arena arena) : ICarryFlagBehavior
    {
        private ICarryFlagBehavior? _fallback;

        private CtfMode Mode(out RulesState s)
        {
            s = null!;
            if (!owner._rules.TryGetValue(arena, out var st) || st.Config.Rule != GameRule.Ctf) return CtfMode.Default;
            s = st;
            return st.Ctf is not null && st.LabelsLoaded && MissingLabels(st) is null ? CtfMode.Active : CtfMode.Inert;
        }

        /// <summary>The server's default behaviour, for arenas not running capture the flag.</summary>
        private ICarryFlagBehavior? Fallback()
        {
            if (_fallback is not null) return _fallback;
            var g = arena.GetInterface<ICarryFlagGame>();
            if (g is null || owner._rulesMap is null || owner._rulesPrng is null) { if (g is not null) arena.ReleaseInterface(ref g); return null; }
            try { return _fallback = new DefaultCarryFlagBehavior(g, owner._logManager, owner._rulesMap, owner._rulesPrng); }
            finally { arena.ReleaseInterface(ref g); } // the flag game outlives this; the reference count is bookkeeping only
        }

        private T With<T>(Func<ICarryFlagGame, T> f, T none)
        {
            var g = arena.GetInterface<ICarryFlagGame>();
            if (g is null) return none;
            try { return f(g); } finally { arena.ReleaseInterface(ref g); }
        }

        void ICarryFlagBehavior.StartGame(Arena a)
        {
            switch (Mode(out var s))
            {
                case CtfMode.Default: Fallback()?.StartGame(a); return;
                case CtfMode.Inert: return; // no flags until the map has every team's base and flag spot
            }
            With(g =>
            {
                lock (s.Lock)
                {
                    s.Ctf!.Reset();
                    for (var i = g.GetFlagCount(a); i < s.Teams; i++) if (!g.TryAddFlag(a, out _)) break;
                    PlaceHome(g, a, s);
                }
                return 0;
            }, 0);
        }

        void ICarryFlagBehavior.SpawnFlags(Arena a)
        {
            switch (Mode(out var s))
            {
                case CtfMode.Default: Fallback()?.SpawnFlags(a); return;
                case CtfMode.Inert: return;
            }
            With(g => { lock (s.Lock) PlaceHome(g, a, s); return 0; }, 0);
        }

        /// <summary>Flags at home that aren't on the map yet go on their spots.</summary>
        private static void PlaceHome(ICarryFlagGame g, Arena a, RulesState s)
        {
            for (short f = 0; f < g.GetFlagCount(a) && f < s.Teams; f++)
                if (s.Ctf!.State(f) == CtfFlagState.Home && s.FlagSpots.TryGetValue(f, out var spot)
                    && g.TryGetFlagInfo(a, f, out var info) && info.State == FlagState.None)
                    g.TrySetFlagOnMap(a, f, spot, f);
        }

        short ICarryFlagBehavior.GetPlayerKillTransferCount(Arena a, Player killed, Player killer, ReadOnlySpan<short> flagIds) =>
            Mode(out _) == CtfMode.Default ? Fallback()?.GetPlayerKillTransferCount(a, killed, killer, flagIds) ?? 0 : (short)0;

        short ICarryFlagBehavior.PlayerKill(Arena a, Player killed, Player killer, ReadOnlySpan<short> flagIds)
        {
            switch (Mode(out var s))
            {
                case CtfMode.Default: return Fallback()?.PlayerKill(a, killed, killer, flagIds) ?? 0;
                case CtfMode.Inert: return 0;
            }
            owner.Log(LogLevel.Info, $"{{{a.Name}}} GameMode: CTF: {killed.Name} killed carrying {flagIds.Length} flag(s).");
            Drop(a, flagIds, killed, s);
            return 0;
        }

        void ICarryFlagBehavior.AdjustFlags(Arena a, ReadOnlySpan<short> flagIds, AdjustFlagReason reason, Player oldCarrier, short oldFreq)
        {
            switch (Mode(out var s))
            {
                case CtfMode.Default: Fallback()?.AdjustFlags(a, flagIds, reason, oldCarrier, oldFreq); return;
                case CtfMode.Inert: return;
            }
            owner.Log(LogLevel.Info, $"{{{a.Name}}} GameMode: CTF: {oldCarrier.Name} lost {flagIds.Length} flag(s) ({reason}).");
            Drop(a, flagIds, oldCarrier, s);
        }

        /// <summary>The carrier's flags lie where they were (home if we don't know where that is).</summary>
        private void Drop(Arena a, ReadOnlySpan<short> flagIds, Player carrier, RulesState s)
        {
            var ids = flagIds.ToArray();
            var tile = new TileCoordinates((short)(carrier.Position.X >> 4), (short)(carrier.Position.Y >> 4));
            var now = DateTime.UtcNow;
            var dropped = new List<short>();
            With(g =>
            {
                lock (s.Lock)
                    foreach (var f in ids)
                    {
                        if (f >= s.Teams) continue;
                        var ok = tile.X > 0 && tile.Y > 0 && g.TrySetFlagOnMap(a, f, tile, -1);
                        owner.Log(LogLevel.Info, $"{{{a.Name}}} GameMode: CTF: flag {f} dropped at ({tile.X},{tile.Y}): {(ok ? "on the map" : "sent home")}.");
                        if (ok) { s.Ctf!.Dropped(f, now); dropped.Add(f); }
                        else SendHome(g, a, f, s);
                    }
                return 0;
            }, 0);
            if (dropped.Count > 0)
                owner._mainloop.QueueMainWorkItem(x =>
                {
                    // the timers hear one flag.dropped; a script hears one per flag
                    owner.HudEvent(x.a, "flag.dropped", ("pilot", owner.Pilot(x.a, x.carrier)), ("flag", (int)x.flags[0]));
                    foreach (var f in x.flags.Skip(1)) owner.ScriptEvent(x.a, GameEvent.Of("flag.dropped", ("pilot", owner.Pilot(x.a, x.carrier)), ("flag", (int)f)));
                    owner.RulesAnnounce(x.a, $"{x.name} dropped {string.Join(" and ", x.flags.Select(f => MapLabels.TeamName(f) + "'s flag"))}.", banner: false);
                }, (a, name: carrier.Name ?? "?", flags: dropped, carrier));
        }

        /// <summary>Back on its spot (the state's lock is held).</summary>
        private static void SendHome(ICarryFlagGame g, Arena a, short f, RulesState s)
        {
            s.Ctf!.Home(f);
            if (s.FlagSpots.TryGetValue(f, out var spot)) g.TrySetFlagOnMap(a, f, spot, f);
        }

        void ICarryFlagBehavior.TouchFlag(Arena a, Player player, short flagId)
        {
            switch (Mode(out var s))
            {
                case CtfMode.Default: Fallback()?.TouchFlag(a, player, flagId); return;
                case CtfMode.Inert: return;
            }
            CtfTouch touch;
            With(g =>
            {
                lock (s.Lock)
                {
                    touch = s.Ctf!.Touch(flagId, player.Freq);
                    owner.Log(LogLevel.Info, $"{{{a.Name}}} GameMode: CTF: {player.Name} (freq {player.Freq}) touched flag {flagId}: {touch}.");
                    // TrySetFlagCarried returns false even when it carries (SubspaceServer v4), so look at the flag after
                    if (touch == CtfTouch.PickUp && !(g.TrySetFlagCarried(a, flagId, player, FlagPickupReason.Pickup) | CarriedBy(g, a, flagId, player)))
                    {
                        s.Ctf.Dropped(flagId, DateTime.UtcNow); // the server refused: it stays where it is
                        touch = CtfTouch.Ignore;
                    }
                    else if (touch == CtfTouch.Return) SendHome(g, a, flagId, s);
                }
                if (touch != CtfTouch.Ignore)
                    owner._mainloop.QueueMainWorkItem(x =>
                    {
                        var flag = MapLabels.TeamName(x.flagId) + "'s flag";
                        if (x.touch == CtfTouch.PickUp) { owner.HudEvent(x.a, "flag.taken", ("pilot", owner.Pilot(x.a, x.player)), ("team", x.player.Freq), ("flag", (int)x.flagId)); owner.RulesAnnounce(x.a, $"{x.name} took {flag}!"); }
                        else { owner.HudEvent(x.a, "flag.returned", ("flag", (int)x.flagId), ("pilot", owner.Pilot(x.a, x.player))); owner.RulesAnnounce(x.a, $"{flag} is home."); }
                    }, (a, flagId, touch, name: player.Name ?? "?", player));
                return 0;
            }, 0);
        }

        private static bool CarriedBy(ICarryFlagGame g, Arena a, short flagId, Player p) =>
            g.TryGetFlagInfo(a, flagId, out var info) && info.State == FlagState.Carried && info.Carrier == p;
    }

    private readonly Dictionary<Arena, InterfaceRegistrationToken<ICarryFlagBehavior>> _ctfTokens = new();
    private IPrng? _rulesPrng;

    /// <summary>
    /// The first time an arena runs capture the flag, our behaviour is registered (and the flag game told to pick it up).
    /// After that, when the arena goes in or out of running it (rule, map labels), the flag game restarts so its flags
    /// come from the right behaviour.
    /// </summary>
    private void UpdateCtfBehavior(Arena arena, RulesState s)
    {
        var active = s.Ctf is not null && s.LabelsLoaded && MissingLabels(s) is null;
        if (s.Config.Rule == GameRule.Ctf && !_ctfTokens.ContainsKey(arena))
        {
            _ctfTokens[arena] = arena.RegisterInterface<ICarryFlagBehavior>(new CtfFlagBehavior(this, arena));
            s.CtfActive = active;
            RefireConfChanged(arena);
        }
        else if (active != s.CtfActive)
        {
            s.CtfActive = active;
            RestartFlagGame(arena);
        }
        else return;
        Log(LogLevel.Info, $"{{{arena.Name}}} GameMode: capture the flag {(active ? "on" : "waiting for its map labels")}.");
    }

    private static void RestartFlagGame(Arena arena)
    {
        var game = arena.GetInterface<ICarryFlagGame>();
        if (game is null) return;
        try { game.ResetGame(arena, -1, 0, true); } finally { arena.ReleaseInterface(ref game); }
    }

    private void ForgetCtfBehavior(Arena arena)
    {
        if (!_ctfTokens.Remove(arena, out var token)) return;
        InterfaceRegistrationToken<ICarryFlagBehavior>? t = token;
        arena.UnregisterInterface(ref t); // refused while the flag game holds it; the arena is going away anyway
    }

    private void Callback_RulesRegion(Player player, MapRegion region, short x, short y, bool entering)
    {
        if (player.Arena is { } arena && HasScript(arena) && region.Name is { Length: > 0 } label) // an unlabeled region isn't one of ours
            ScriptEvent(arena, GameEvent.Of(entering ? "label.entered" : "label.left", ("pilot", ScriptPilotOf(player)), ("label", label)));
        if (entering && player.Arena is not null) _mainloop.QueueMainWorkItem(p => { if (p.Arena is { } a) CheckCapture(a, p); }, player);
    }

    private void TickCtf(Arena arena, RulesState s, DateTime now)
    {
        var game = arena.GetInterface<ICarryFlagGame>();
        if (game is null) return;
        List<int> back;
        try
        {
            lock (s.Lock)
            {
                back = [.. s.Ctf!.Tick(now)];
                foreach (var f in back) if (s.FlagSpots.TryGetValue((short)f, out var spot)) game.TrySetFlagOnMap(arena, (short)f, spot, (short)f);
            }
        }
        finally { arena.ReleaseInterface(ref game); }
        foreach (var f in back)
        {
            HudEvent(arena, "flag.returned", ("flag", f), ("pilot", null)); // timed out: no pilot
            RulesAnnounce(arena, $"{MapLabels.TeamName((short)f)}'s flag is home.");
        }
        foreach (var p in PlayersIn(arena, ships: true)) CheckCapture(arena, p);
    }

    /// <summary>A carrier inside their own team's base captures the enemy flags they carry.</summary>
    private void CheckCapture(Arena arena, Player p)
    {
        if (!_rules.TryGetValue(arena, out var s) || s.Ctf is null || !s.CtfActive || _rulesMap is not { } map || p.Ship == ShipType.Spec) return;
        var (tx, ty) = ((short)(p.Position.X >> 4), (short)(p.Position.Y >> 4));
        if (!s.Labels.Any(l => l.Kind == "base" && l.Team == p.Freq && map.FindRegionByName(arena, l.Name)?.ContainsCoordinate(tx, ty) == true)) return;
        var game = arena.GetInterface<ICarryFlagGame>();
        if (game is null) return;
        IReadOnlyList<int> captured;
        try
        {
            lock (s.Lock)
            {
                var carried = new List<int>();
                for (short f = 0; f < game.GetFlagCount(arena); f++)
                    if (game.TryGetFlagInfo(arena, f, out var info) && info.State == FlagState.Carried && info.Carrier == p) carried.Add(f);
                captured = s.Ctf.TryCapture(p.Freq, carried);
                // The flag game can't take a carried flag off its carrier (SubspaceServer v4 has no call for it), so a
                // capture resets it: every flag goes home (StartGame puts them on their spots). With two teams and
                // CtfNeedOwnFlag, the other flag is home already, so this is exactly a capture.
                if (captured.Count > 0) game.ResetGame(arena, -1, 0, true);
            }
        }
        finally { arena.ReleaseInterface(ref game); }
        if (captured.Count == 0) return;
        var team = MapLabels.TeamName(p.Freq);
        PayTeam(arena, p.Freq, s.Config.CaptureReward * captured.Count);
        RulesAnnounce(arena, $"{team} captured {string.Join(" and ", captured.Select(f => MapLabels.TeamName((short)f) + "'s flag"))}! ({p.Name})", force: true);
        if (HasScript(arena)) // the flag list and the base's label are only for the script
            HudEvent(arena, "flag.captured", ("pilot", ScriptPilotOf(p)), ("team", p.Freq), ("flags", captured.Select(f => (short)f).ToList()),
                ("label", s.Labels.FirstOrDefault(l => l.Kind == "base" && l.Team == p.Freq && map.FindRegionByName(arena, l.Name)?.ContainsCoordinate(tx, ty) == true)?.Name));
        else HudEvent(arena, "flag.captured");
        RulesScore(arena, p.Freq, captured.Count, $"captures {s.Config.WinScore} flags");
    }
}
