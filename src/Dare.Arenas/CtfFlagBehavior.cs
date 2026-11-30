using Dare.Arenas.Core;
using SS.Core;
using SS.Core.ComponentInterfaces;
using SS.Core.Map;

namespace Dare.Arenas;

// Capture the flag (GameMode:Rule Ctf): one flag per team on its flag spot (flag id = team). An enemy picks a flag up;
// a teammate touching their own dropped flag sends it home; a carrier entering their own base captures. Dropped flags
// lie where the carrier was and go home after GameMode:CtfReturnSec. The flag game calls this from its own threads,
// so the state is locked and anything for the HUD or chat is queued onto the mainloop.
// Spec: docs/superpowers/specs/2026-11-29-game-mode-phase4-rules-design.md.
public sealed partial class ArenaOwnership
{
    private sealed class CtfFlagBehavior(ArenaOwnership owner, Arena arena, RulesState state) : ICarryFlagBehavior
    {
        private ICarryFlagGame? Game() => arena.GetInterface<ICarryFlagGame>();

        private T With<T>(Func<ICarryFlagGame, T> f, T none)
        {
            var g = Game();
            if (g is null) return none;
            try { return f(g); } finally { arena.ReleaseInterface(ref g); }
        }

        void ICarryFlagBehavior.StartGame(Arena a) => With(g =>
        {
            lock (state.Lock)
            {
                state.Ctf!.Reset();
                for (var i = g.GetFlagCount(a); i < state.Teams; i++) if (!g.TryAddFlag(a, out _)) break;
                PlaceHome(g, a);
            }
            return 0;
        }, 0);

        void ICarryFlagBehavior.SpawnFlags(Arena a) => With(g => { lock (state.Lock) PlaceHome(g, a); return 0; }, 0);

        /// <summary>Flags at home that aren't on the map yet go on their spots.</summary>
        private void PlaceHome(ICarryFlagGame g, Arena a)
        {
            for (short f = 0; f < g.GetFlagCount(a) && f < state.Teams; f++)
                if (state.Ctf!.State(f) == CtfFlagState.Home && state.FlagSpots.TryGetValue(f, out var spot)
                    && g.TryGetFlagInfo(a, f, out var info) && info.State == FlagState.None)
                    g.TrySetFlagOnMap(a, f, spot, f);
        }

        short ICarryFlagBehavior.GetPlayerKillTransferCount(Arena a, Player killed, Player killer, ReadOnlySpan<short> flagIds) => 0;

        short ICarryFlagBehavior.PlayerKill(Arena a, Player killed, Player killer, ReadOnlySpan<short> flagIds)
        {
            owner.Log(LogLevel.Info, $"{{{a.Name}}} GameMode: CTF: {killed.Name} killed carrying {flagIds.Length} flag(s).");
            Drop(a, flagIds, killed);
            return 0;
        }

        void ICarryFlagBehavior.AdjustFlags(Arena a, ReadOnlySpan<short> flagIds, AdjustFlagReason reason, Player oldCarrier, short oldFreq)
        {
            owner.Log(LogLevel.Info, $"{{{a.Name}}} GameMode: CTF: {oldCarrier.Name} lost {flagIds.Length} flag(s) ({reason}).");
            Drop(a, flagIds, oldCarrier);
        }

        /// <summary>The carrier's flags lie where they were (home if we don't know where that is).</summary>
        private void Drop(Arena a, ReadOnlySpan<short> flagIds, Player carrier)
        {
            var ids = flagIds.ToArray();
            var tile = new TileCoordinates((short)(carrier.Position.X >> 4), (short)(carrier.Position.Y >> 4));
            var now = DateTime.UtcNow;
            var dropped = new List<short>();
            With(g =>
            {
                lock (state.Lock)
                    foreach (var f in ids)
                    {
                        if (f >= state.Teams) continue;
                        var ok = tile.X > 0 && tile.Y > 0 && g.TrySetFlagOnMap(a, f, tile, -1);
                        owner.Log(LogLevel.Info, $"{{{a.Name}}} GameMode: CTF: flag {f} dropped at ({tile.X},{tile.Y}): {(ok ? "on the map" : "sent home")}.");
                        if (ok) { state.Ctf!.Dropped(f, now); dropped.Add(f); }
                        else SendHome(g, a, f);
                    }
                return 0;
            }, 0);
            if (dropped.Count > 0)
                owner._mainloop.QueueMainWorkItem(s =>
                {
                    owner.HudEvent(s.a, "flag.dropped");
                    owner.RulesAnnounce(s.a, $"{s.name} dropped {string.Join(" and ", s.flags.Select(f => MapLabels.TeamName(f) + "'s flag"))}.", banner: false);
                }, (a, name: carrier.Name ?? "?", flags: dropped));
        }

        /// <summary>Back on its spot (the state's lock is held).</summary>
        internal void SendHome(ICarryFlagGame g, Arena a, short f)
        {
            state.Ctf!.Home(f);
            if (state.FlagSpots.TryGetValue(f, out var spot)) g.TrySetFlagOnMap(a, f, spot, f);
        }

        void ICarryFlagBehavior.TouchFlag(Arena a, Player player, short flagId)
        {
            CtfTouch touch;
            With(g =>
            {
                lock (state.Lock)
                {
                    touch = state.Ctf!.Touch(flagId, player.Freq);
                    owner.Log(LogLevel.Info, $"{{{a.Name}}} GameMode: CTF: {player.Name} (freq {player.Freq}) touched flag {flagId}: {touch}.");
                    // TrySetFlagCarried returns false even when it carries (SubspaceServer v4), so look at the flag after
                    if (touch == CtfTouch.PickUp && !(g.TrySetFlagCarried(a, flagId, player, FlagPickupReason.Pickup) | CarriedBy(g, a, flagId, player)))
                    {
                        state.Ctf.Dropped(flagId, DateTime.UtcNow); // the server refused: it stays where it is
                        touch = CtfTouch.Ignore;
                    }
                    else if (touch == CtfTouch.Return) SendHome(g, a, flagId);
                }
                if (touch != CtfTouch.Ignore)
                    owner._mainloop.QueueMainWorkItem(s =>
                    {
                        var flag = MapLabels.TeamName(s.flagId) + "'s flag";
                        if (s.touch == CtfTouch.PickUp) { owner.HudEvent(s.a, "flag.taken"); owner.RulesAnnounce(s.a, $"{s.name} took {flag}!"); }
                        else { owner.HudEvent(s.a, "flag.returned"); owner.RulesAnnounce(s.a, $"{flag} is home."); }
                    }, (a, flagId, touch, name: player.Name ?? "?"));
                return 0;
            }, 0);
        }

        private static bool CarriedBy(ICarryFlagGame g, Arena a, short flagId, Player p) =>
            g.TryGetFlagInfo(a, flagId, out var info) && info.State == FlagState.Carried && info.Carrier == p;

        /// <summary>The flags <paramref name="p"/> carries.</summary>
        internal List<int> Carried(ICarryFlagGame g, Arena a, Player p)
        {
            var list = new List<int>();
            for (short f = 0; f < g.GetFlagCount(a); f++)
                if (g.TryGetFlagInfo(a, f, out var info) && info.State == FlagState.Carried && info.Carrier == p) list.Add(f);
            return list;
        }
    }

    /// <summary>Our flag behaviour is on only while the rule is capture the flag and the map has every team's base and flag spot.</summary>
    private void UpdateCtfBehavior(Arena arena, RulesState s)
    {
        var want = s.Ctf is not null && MissingLabels(s) is null;
        if (want == s.CtfToken is not null) return;
        if (want) s.CtfToken = arena.RegisterInterface<ICarryFlagBehavior>(new CtfFlagBehavior(this, arena, s));
        else arena.UnregisterInterface(ref s.CtfToken);
        Log(LogLevel.Info, $"{{{arena.Name}}} GameMode: capture the flag {(want ? "on" : "off")}.");
        RefireConfChanged(arena);
    }

    private void Callback_RulesRegion(Player player, MapRegion region, short x, short y, bool entering)
    {
        if (entering && player.Arena is { } arena) _mainloop.QueueMainWorkItem(p => { if (p.Arena is { } a) CheckCapture(a, p); }, player);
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
        foreach (var f in back) { HudEvent(arena, "flag.returned"); RulesAnnounce(arena, $"{MapLabels.TeamName((short)f)}'s flag is home."); }
        foreach (var p in PlayersIn(arena, ships: true)) CheckCapture(arena, p);
    }

    /// <summary>A carrier inside their own team's base captures the enemy flags they carry.</summary>
    private void CheckCapture(Arena arena, Player p)
    {
        if (!_rules.TryGetValue(arena, out var s) || s.Ctf is null || s.CtfToken is null || _rulesMap is not { } map || p.Ship == ShipType.Spec) return;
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
        HudEvent(arena, "flag.captured");
        RulesScore(arena, p.Freq, captured.Count, $"captures {s.Config.WinScore} flags");
    }
}
