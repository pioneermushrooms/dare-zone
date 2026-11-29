using System.Collections.Concurrent;
using System.Reflection;
using Dare.Arenas.Core;
using SS.Core;
using SS.Core.ComponentCallbacks;
using SS.Core.ComponentInterfaces;
using SS.Core.Map;
using SS.Packets.Game;

namespace Dare.Arenas;

/// <summary>The names the tutorial's bots fly under; <see cref="FoundationAuth"/> lets them in on a bot pass.</summary>
internal static class TutorialBots
{
    private static readonly ConcurrentDictionary<string, byte> Names = new(StringComparer.OrdinalIgnoreCase);

    internal static void Hold(IEnumerable<string> names)
    {
        foreach (var name in names) Names[name] = 0;
    }

    internal static void Forget(IEnumerable<string> names)
    {
        foreach (var name in names) Names.TryRemove(name, out _);
    }

    internal static bool Holds(string name) => Names.ContainsKey(name);

    internal static void Clear() => Names.Clear();
}

/// <summary>Guest sessions (marked by <see cref="FoundationAuth"/>) and whether the guest's own client says the tutorial was done.</summary>
internal static class TutorialGuests
{
    /// <summary>The guest password a Dare client sends when, on that machine, the player left or finished the tutorial.</summary>
    internal const string DonePassword = "guest:done";

    private static readonly ConcurrentDictionary<Player, bool> Sessions = new();

    internal static void Mark(Player player, bool saysDone) => Sessions[player] = saysDone;

    internal static void Forget(Player player) => Sessions.TryRemove(player, out _);

    internal static bool IsGuest(Player player, out bool saysDone) => Sessions.TryGetValue(player, out saysDone);
}

// The in-game tutorial (docs/superpowers/specs/2026-11-27-ingame-tutorial-design.md). A newcomer's first entry to a
// public arena sends them to their own #trainingN arena, where a TutorialRun (Dare.Arenas.Core) walks them through the
// script; this file turns server callbacks into the run's events and the run's effects into server calls. All the
// tutorial's state is touched on the mainloop only: callbacks from the network threads queue their work there.
public sealed partial class ArenaOwnership
{
    private const string TutorialSection = "Tutorial";
    private const string TutorialOwner = "tutorial";
    private static readonly TimeSpan HintClientWait = TimeSpan.FromSeconds(2);
    /// <summary>Time between two mentor lines: one LVZ line shows at a time, so a step's lines take turns.</summary>
    private static readonly TimeSpan LinePace = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SkipPopupShown = TimeSpan.FromSeconds(10);
    /// <summary>How long a Continuum HUD pointer arrow stays up.</summary>
    private static readonly TimeSpan PointerShown = TimeSpan.FromSeconds(4);
    /// <summary>The spot a player who died respawns at (the only time the zone moves the player after the fight).</summary>
    private const string SafeSpot = "safe";
    /// <summary>A trip not arrived by then has failed (the move to the training arena didn't happen): its slot is freed.</summary>
    private static readonly TimeSpan TripTimeout = TimeSpan.FromSeconds(30);
    // The Engine Shutdown prize is given again on every tick (1 s) while a step has the engines off and the player is
    // alive. The prize is timed (arena.conf Prize:EngineShutdownTime, 3 s), so once the engine-off steps end the engines
    // come back on their own within 3 s, and a respawn isn't left frozen.
    /// <summary>
    /// How often Super is given again during the fight's steps that have it. Its length is random up to arena.conf's
    /// Warbird SuperTime (45 s; the Dare client keeps the later end), so renewing keeps it up until the swarm is down,
    /// and it runs out by itself at most SuperTime after the fight (it can't be taken back: see <see cref="Revoke"/>).
    /// </summary>
    private static readonly TimeSpan SuperRenew = TimeSpan.FromSeconds(8);
    private const string RenewedGrant = "Super";
    /// <summary>
    /// How often a brick goes into the base door while the fight has the engines off, one door row at a time, the two rows
    /// taking turns (<see cref="TutorialDoor.Brick"/>). Bricks last arena.conf's Brick:BrickTime, 5 s: longer than this,
    /// so one row is always up, and shorter than two of these (a row is gone before its next drop: a client ignores a
    /// brick on a brick). The door is open again at most 5 s after the fight ends (or the player respawns).
    /// </summary>
    private static readonly TimeSpan DoorRenew = TimeSpan.FromSeconds(3);
    /// <summary>The swarm's freq: its bricks stop the player (freq 0) and let the swarm through.</summary>
    private const short EnemyFreq = 1;

    /// <summary>One player's tutorial, from arriving in the training arena until it ends.</summary>
    private sealed class TutorialSession
    {
        public required Player Player;
        public required string Name;
        public required string Arena;
        public required TutorialRun Run;
        public required bool Lean;
        public required bool Replay;
        public required string? Origin;
        /// <summary>An account whose tutorial isn't done yet: its progress and outcome are recorded.</summary>
        public required bool Records;
        public required IReadOnlyList<CastLine> WholeCast;
        public required IReadOnlyList<string> BotNames;
        /// <summary>The whole cast as the current step wants it, in <see cref="BotNames"/> order.</summary>
        public required IReadOnlyList<CastLine> CastNow;
        public required DateTimeOffset StartBy;
        public bool Started;
        public bool Finishing;
        /// <summary>The step the run started at, and how many steps ?skip moved on (for the end-of-run log line).</summary>
        public int FirstStep;
        public int Skips;
        public bool EngineOff;
        /// <summary>When Super is given again during the fight (mainloop).</summary>
        public DateTimeOffset SuperRenewAt;
        public bool BeaconOn;
        public short? LineShown;
        /// <summary>The mentor line shown last, for a client that says it shows hints after the run began.</summary>
        public Say? LastSay;
        public readonly Queue<Say> Lines = new();
        public DateTimeOffset NextLineAt;
        public DateTimeOffset? SkipPopupUntil;
        // last position values queued (the position callback's thread only)
        public int LastRotation = -1, LastTileX = -1, LastTileY = -1;
        /// <summary>The screen was sent again on the first position packet (the position callback's thread sets it).</summary>
        public bool ScreenResent;
        /// <summary>When the player entered the tutorial arena, and how many timed re-sends of the screen were made since.</summary>
        public DateTimeOffset EnteredAt;
        public int TimedResends;
        /// <summary>The step's objective (text with placeholders, LVZ index) and waypoint, as last sent (mainloop).</summary>
        public string? ObjectiveText;
        public int? ObjectiveIndex;
        public string? WaypointSpot;
        public TileSpot? WaypointAt;
        /// <summary>Continuum's LVZ objects up now: objective line, map marker, edge arrow, HUD pointer, countdown digit.</summary>
        public short? ObjectiveShown, MarkerShown, ArrowShown, PointerShown, DigitShown;
        public DateTimeOffset? PointerUntil;
        /// <summary>When the end countdown runs out and the player is moved on (null: no countdown).</summary>
        public DateTimeOffset? CountdownEndsAt;
        /// <summary>The end step's countdown, in seconds, waiting for the mentor's lines to finish (null: none waiting).</summary>
        public int? CountdownPending;
        /// <summary>The player's tile, as the mainloop last heard it (-1: not yet).</summary>
        public int TileX = -1, TileY = -1;
        /// <summary>Swarm bots (cast indexes) killed this act: spectating for the rest of <see cref="OutAct"/>.</summary>
        public readonly HashSet<int> OutBots = new();
        public int OutAct = -1;
        /// <summary>The act in which a respawn lifted the engines' shutdown: the act's later steps don't put it back.</summary>
        public int? NoShutdownAct;
        /// <summary>When the next brick goes into the base door (while <see cref="EngineOff"/>), and how many have.</summary>
        public DateTimeOffset DoorRenewAt;
        public int DoorDrops;
        /// <summary>The current step checks the energy: the position callback feeds readings (set on the mainloop).</summary>
        public volatile bool WatchEnergy;
        /// <summary>The last energy reading queued (the position callback's thread only).</summary>
        public int LastEnergy = -1;
        /// <summary>The highest energy read since the last respawn (mainloop).</summary>
        public int MaxEnergySeen;
        /// <summary>Which bots were warped to their spots as they took their seats (mainloop).</summary>
        public readonly TutorialSeats Seats = new();
    }

    /// <summary>A player on the way to a training arena, and how the run there starts.</summary>
    private sealed record TutorialTrip(string Arena, int StartStep, string? Origin, bool Replay, bool Records, DateTimeOffset Sent);

    /// <summary>A player who left a training arena mid-run without ?leave: ?go elsewhere (left) or a disconnect (dropout).</summary>
    private sealed record TutorialExit(string Name, bool Records, string Arena, string Step);

    private TutorialScript? _tutorialScript;
    private ILvzObjects? _lvz;
    private IBrickManager? _bricks;
    private readonly ConcurrentDictionary<Player, TutorialSession> _tutorials = new();
    private readonly ConcurrentDictionary<Player, byte> _hintClients = new();
    private readonly Dictionary<Player, TutorialTrip> _tutorialTrips = new();
    private readonly Dictionary<Player, TutorialExit> _tutorialExits = new();
    private readonly Dictionary<Player, DateTimeOffset> _tutorialOffers = new();
    private readonly HashSet<Player> _enteredThisLogin = new();

    private void LoadTutorial(IComponentBroker broker)
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("tutorial.script.json")
                ?? throw new FormatException("tutorial.script.json is not embedded");
            using var reader = new StreamReader(stream);
            _tutorialScript = TutorialScript.Parse(reader.ReadToEnd());
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"Tutorial off: {ex.Message}");
            _tutorialScript = null;
            return;
        }
        _lvz = broker.GetInterface<ILvzObjects>();
        if (_lvz is null) Log(LogLevel.Warn, "Tutorial: the LvzObjects module is not loaded; the mentor images won't show.");
        _bricks = broker.GetInterface<IBrickManager>();
        if (_bricks is null) Log(LogLevel.Warn, "Tutorial: the Bricks module is not loaded; the base door stays open in the fight.");

        PlayerPositionPacketCallback.Register(broker, Tutorial_Position);
        KillCallback.Register(broker, Tutorial_Kill);
        SafeZoneCallback.Register(broker, Tutorial_SafeZone);
        GreenCallback.Register(broker, Tutorial_Green);
        ChatMessageCallback.Register(broker, Tutorial_Chat);
        ShipFreqChangeCallback.Register(broker, Tutorial_ShipFreq);
        FlagGainCallback.Register(broker, Tutorial_FlagGain);
        FlagLostCallback.Register(broker, Tutorial_FlagLost);
        FlagOnMapCallback.Register(broker, Tutorial_FlagOnMap);
        BallGoalCallback.Register(broker, Tutorial_BallGoal);
        SpawnCallback.Register(broker, Tutorial_Spawn);
        _mainloopTimer.SetTimer(TickTutorial, 1000, 1000, null);
        LoadTutorialFreqs(broker);
    }

    private void UnloadTutorial(IComponentBroker broker)
    {
        if (_tutorialScript is null) return;
        _mainloopTimer.ClearTimer(TickTutorial, null);
        UnloadTutorialFreqs(broker);
        PlayerPositionPacketCallback.Unregister(broker, Tutorial_Position);
        KillCallback.Unregister(broker, Tutorial_Kill);
        SafeZoneCallback.Unregister(broker, Tutorial_SafeZone);
        GreenCallback.Unregister(broker, Tutorial_Green);
        ChatMessageCallback.Unregister(broker, Tutorial_Chat);
        ShipFreqChangeCallback.Unregister(broker, Tutorial_ShipFreq);
        FlagGainCallback.Unregister(broker, Tutorial_FlagGain);
        FlagLostCallback.Unregister(broker, Tutorial_FlagLost);
        FlagOnMapCallback.Unregister(broker, Tutorial_FlagOnMap);
        BallGoalCallback.Unregister(broker, Tutorial_BallGoal);
        SpawnCallback.Unregister(broker, Tutorial_Spawn);
        if (_lvz is not null) broker.ReleaseInterface(ref _lvz);
        if (_bricks is not null) broker.ReleaseInterface(ref _bricks);
        _tutorials.Clear();
        _hintClients.Clear();
        _tutorialTrips.Clear();
        _tutorialExits.Clear();
        _tutorialOffers.Clear();
        _enteredThisLogin.Clear();
        TutorialBots.Clear();
        _tutorialScript = null;
    }

    [ConfigHelp<bool>(TutorialSection, "Enabled", ConfigScope.Global, Default = true,
        Description = "Whether newcomers are taken into the in-game tutorial (and ?tutorial works).")]
    [ConfigHelp<int>(TutorialSection, "FullCasts", ConfigScope.Global, Default = 10, Min = 0, Max = 100,
        Description = "Tutorials running at once that get the full bot cast; each one beyond gets one bot that plays every part.")]
    [ConfigHelp<int>(TutorialSection, "MaxTutorials", ConfigScope.Global, Default = 30, Min = 0, Max = 200,
        Description = "Most tutorials running at once; beyond it a newcomer is only offered the tutorial.")]
    private (bool Enabled, int FullCasts, int MaxTutorials) TutorialSettings() => (
        _configManager.GetInt(_configManager.Global, TutorialSection, "Enabled", 1) != 0,
        Math.Clamp(_configManager.GetInt(_configManager.Global, TutorialSection, "FullCasts", 10), 0, 100),
        Math.Clamp(_configManager.GetInt(_configManager.Global, TutorialSection, "MaxTutorials", 30), 0, 200));

    private int TutorialsRunning => _tutorials.Count + _tutorialTrips.Count;

    // ---- arriving, leaving ------------------------------------------------------------

    /// <summary>Mainloop (player actions are fired from the core's player processing).</summary>
    private void TutorialPlayerAction(Player player, PlayerAction action, Arena? arena)
    {
        if (action == PlayerAction.EnterArena && arena is not null)
        {
            var first = _enteredThisLogin.Add(player);
            try
            {
                if (_tutorialScript is not null) TutorialEnter(player, arena, first);
            }
            catch (Exception ex)
            {
                Log(LogLevel.Error, $"Tutorial: entry handling failed for {player.Name}: {ex.Message}");
            }
            // every account's first game entry is noted, whatever the tutorial did (or whether it is on): after
            // Decide above, so a new account's missing row was seen first; never again a newcomer after this
            if (player.Name is { } name && TutorialEntry.IsGameLogin(TutorialKindOf(player, out _), player.IsStandard, first))
                _accounts?.NoteGameLogin(name);
            return;
        }
        if (action == PlayerAction.Disconnect) _enteredThisLogin.Remove(player);
        if (_tutorialScript is null) return;
        try
        {
            switch (action)
            {
                case PlayerAction.LeaveArena when arena is not null:
                    // the zone drops a run before moving its player on, so a run still here means ?go elsewhere or a
                    // disconnect; which one shows next (an arena entry, or the disconnect that follows at once)
                    if (_tutorials.TryGetValue(player, out var s) && string.Equals(s.Arena, arena.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        DropRun(s);
                        _tutorialExits[player] = new(s.Name, s.Records, s.Arena, StepLabel(s));
                        // a Dare client closes its mentor box (it shows no arena list: the player chose where to go)
                        if (_hintClients.ContainsKey(player)) _chat.SendMessage(player, TutorialHint.End(false));
                    }
                    break;
                case PlayerAction.Disconnect:
                    _hintClients.TryRemove(player, out _);
                    _tutorialOffers.Remove(player);
                    _tutorialTrips.Remove(player);
                    if (_tutorials.TryGetValue(player, out var run))
                    {
                        DropRun(run);
                        RecordDropout(new(run.Name, run.Records, run.Arena, StepLabel(run)));
                    }
                    else if (_tutorialExits.Remove(player, out var exit))
                        RecordDropout(exit);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"Tutorial: {action} handling failed for {player.Name}: {ex.Message}");
        }
    }

    private void TutorialEnter(Player player, Arena arena, bool first)
    {
        // left a training arena with ?go and arrived somewhere: that's leaving, not dropping out
        if (_tutorialExits.Remove(player, out var exit))
        {
            if (exit.Records) _accounts?.SetTutorialOutcome(exit.Name, "left");
            Log(LogLevel.Info, $"Tutorial: {exit.Arena} [{exit.Name}] ended: left (?go) at step {exit.Step}, to [{arena.Name}].");
        }

        if (TutorialCast.IsTutorialArena(arena.Name))
        {
            if (_tutorialTrips.Remove(player, out var trip) && string.Equals(trip.Arena, arena.Name, StringComparison.OrdinalIgnoreCase))
                BeginTutorial(player, arena, trip);
            else if (!TutorialEntry.MayStayInTraining(TutorialKindOf(player, out _), ownRun: false,
                staff: _capabilityManager.HasCapability(player, AdminCapability)))
            {
                // someone else's tutorial (?go #training1): back to the public arena
                Reply(player, "Training arenas are for the tutorial. Type ?tutorial to play it.");
                _arenaManager.SendToArena(player, "", 0, 0);
            }
            return;
        }
        _tutorialTrips.Remove(player); // sent to a training arena but ended up elsewhere

        // only a login's first entry can start the tutorial (TutorialEntry.Decide): no store query for the rest
        if (!first) return;
        var (enabled, _, max) = TutorialSettings();
        if (!enabled || player.Name is not { } name || !player.IsStandard) return;
        var kind = TutorialKindOf(player, out var guestSaysDone);
        if (kind is null) return;
        var record = kind == EntryKind.Account ? _accounts?.TutorialOf(name) : null;
        var (what, act) = TutorialEntry.Decide(kind.Value, record, guestSaysDone, arena.IsPublic, first,
            TutorialCast.HasCapacity(TutorialsRunning, max));

        switch (what)
        {
            case TutorialStart.Start:
            case TutorialStart.Resume:
                var step = Math.Max(act > 0 ? TutorialRun.FirstStepOfAct(_tutorialScript!, act) : 0, 0);
                if (kind == EntryKind.Account && _accounts is { } accounts)
                {
                    // the run has a step from the start, so a drop-out on the way there is resumed next time, not
                    // taken for an account that was only offered the tutorial (TutorialEntry.Decide)
                    accounts.NoteGameLogin(name);
                    accounts.SetTutorialProgress(name, step + 1, _tutorialScript!.Steps[step].Act);
                }
                SendToTutorial(player, step, arena.Name, replay: false, records: kind == EntryKind.Account);
                break;
            case TutorialStart.Offer:
                // a Dare client says it shows hints right after entering; give it a moment to say so
                _tutorialOffers[player] = DateTimeOffset.UtcNow + HintClientWait;
                break;
        }
    }

    /// <summary>What is entering, for <see cref="TutorialEntry.Decide"/>; null when it is none of them (not logged in through Foundation).</summary>
    private static EntryKind? TutorialKindOf(Player player, out bool guestSaysDone)
    {
        guestSaysDone = false;
        if (IsBot(player)) return EntryKind.Bot;
        if (player.Type == ClientType.Fake) return EntryKind.Fake;
        if (TutorialGuests.IsGuest(player, out guestSaysDone)) return EntryKind.Guest;
        return player.Flags.Authenticated ? EntryKind.Account : null;
    }

    private void SendToTutorial(Player player, int startStep, string? origin, bool replay, bool records)
    {
        var inUse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in _tutorials.Values) inUse.Add(s.Arena);
        foreach (var t in _tutorialTrips.Values) inUse.Add(t.Arena);
        _arenaManager.Lock();
        try
        {
            foreach (var a in _arenaManager.Arenas)
                if (TutorialCast.IsTutorialArena(a.Name)) inUse.Add(a.Name);
        }
        finally { _arenaManager.Unlock(); }

        var arena = TutorialCast.Allocate(inUse);
        _tutorialOffers.Remove(player);
        _tutorialTrips[player] = new(arena, startStep, origin, replay, records, DateTimeOffset.UtcNow);
        Log(LogLevel.Info, $"Tutorial: {player.Name} to [{arena}] at step {startStep + 1}{(replay ? " (replay)" : "")}.");
        _arenaManager.SendToArena(player, arena, 0, 0);
    }

    private void BeginTutorial(Player player, Arena arena, TutorialTrip trip)
    {
        var script = _tutorialScript!;
        var now = DateTimeOffset.UtcNow;
        _game.SetShipAndFreq(player, ShipType.Warbird, 0);

        var (_, fullCasts, _) = TutorialSettings();
        var lean = TutorialCast.Lean(_tutorials.Values.Count(s => !s.Lean), fullCasts);
        var whole = TutorialCast.WholeCast(script.Steps.Select(s => lean ? s.LeanCast : s.Cast), lean);
        var names = TutorialCast.PickNames(whole.Count, Random.Shared.Next, TutorialNameTaken);
        if (names.Count < whole.Count)
        {
            Log(LogLevel.Warn, $"Tutorial: only {names.Count} free bot names for [{arena.Name}] ({whole.Count} wanted).");
            whole = whole.Take(names.Count).ToList();
        }
        TutorialBots.Hold(names);

        var session = new TutorialSession
        {
            Player = player,
            Name = player.Name!,
            Arena = arena.Name,
            // the kill checks follow the bots actually placed (fewer when names ran short; none: those steps move on)
            Run = new TutorialRun(script, () => DateTimeOffset.UtcNow, lean, trip.StartStep, placed: whole),
            Lean = lean,
            Replay = trip.Replay,
            Origin = trip.Origin,
            Records = trip.Records,
            WholeCast = whole,
            BotNames = names,
            CastNow = TutorialCast.ForStep(whole, [], lean), // the whole cast comes in spectating
            StartBy = now + HintClientWait,
            EnteredAt = now,
        };
        _tutorials[player] = session;
        if (_hintClients.ContainsKey(player)) StartRun(session);
    }

    private bool TutorialNameTaken(string name) =>
        _playerData.FindPlayer(name) is not null || TutorialBots.Holds(name) ||
        _accounts?.Find(name) is not null || _accounts?.BotNameTaken(name) == true;

    private void StartRun(TutorialSession s)
    {
        if (s.Started) return;
        s.Started = true;
        s.FirstStep = s.Run.StepIndex;
        Log(LogLevel.Info, $"Tutorial: {s.Arena} [{s.Name}] start: {(s.Lean ? "lean" : "full")} cast ({s.BotNames.Count} bots), " +
            $"{(_hintClients.ContainsKey(s.Player) ? "Dare client (hints)" : "Continuum (LVZ mentor)")}" +
            $"{(s.Replay ? $", replay from [{s.Origin}]" : "")}{(s.Records ? ", recorded" : "")}.");
        // a run started part-way (a resumed act, ?tutorial swarm) shows what the steps before it revealed
        var earlier = _tutorialScript!.Steps.Take(s.Run.StepIndex).SelectMany(st => st.Reveal).Distinct();
        Apply(s, [.. earlier.Select(p => new RevealPart(p)), .. s.Run.Start()]);
        if (!s.Run.Done) ShowSkipPopup(s); // the skip/leave popup shows at the start
        ResendScreen(s);
        RecordProgress(s);
        LogStep(s);
        FlagAlreadyHeld(s);
    }

    /// <summary>The run stops (its bots with it); the player is not moved.</summary>
    private void DropRun(TutorialSession s)
    {
        _tutorials.TryRemove(s.Player, out _);
        TutorialBots.Forget(s.BotNames);
    }

    /// <summary>Finished or ?leave: the screen is cleared, the outcome recorded, and the player sent on.</summary>
    private void EndTutorial(TutorialSession s, string outcome)
    {
        var player = s.Player;
        DropRun(s);
        if (player.Arena is { } here && string.Equals(here.Name, s.Arena, StringComparison.OrdinalIgnoreCase))
        {
            var off = new List<short>
            {
                TutorialLvz.MentorBox, TutorialLvz.Portrait, TutorialLvz.PortraitTalking, TutorialLvz.TryPopup, TutorialLvz.Beacon,
            };
            off.AddRange(SkipPopupObjects());
            off.AddRange(GuidanceShown(s));
            if (s.LineShown is { } line) off.Add(line);
            Toggle(player, off, false);
        }
        if (s.Records)
        {
            _accounts?.SetTutorialProgress(s.Name, s.Run.Done ? _tutorialScript!.Steps.Count : s.Run.StepIndex + 1, CurrentAct(s));
            _accounts?.SetTutorialOutcome(s.Name, outcome);
        }
        var (arena, nobodyOn) = TutorialDestination.Pick(ArenaPilots(player), s.Origin, s.Replay);
        var walked = _tutorialScript!.Steps.Count - s.FirstStep;
        var logged = outcome == "finished" && s.Skips >= walked ? "skip-all" : outcome;
        Log(LogLevel.Info, $"Tutorial: {s.Arena} [{s.Name}] ended: {logged} at step {StepLabel(s)}, " +
            $"{s.Skips} of {walked} step(s) skipped, to [{arena}]{(nobodyOn ? " (nobody on)" : "")}.");

        // the Dare client closes the mentor and, with nobody on, opens the arena list; Continuum gets a line instead
        if (_hintClients.ContainsKey(player)) _chat.SendMessage(player, TutorialHint.End(nobodyOn));
        else if (nobodyOn) _chat.SendMessage(player, NobodyOnLine());
        _arenaManager.SendToArena(player, arena, 0, 0);
    }

    /// <summary>"n/m id" of the run's current step (the last one once the run is done).</summary>
    private string StepLabel(TutorialSession s)
    {
        var steps = _tutorialScript!.Steps;
        var i = Math.Min(s.Run.StepIndex, steps.Count - 1);
        return $"{i + 1}/{steps.Count} {steps[i].Id}";
    }

    private void LogStep(TutorialSession s)
    {
        if (!s.Run.Done) Log(LogLevel.Info, $"Tutorial: {s.Arena} [{s.Name}] step {StepLabel(s)}");
    }

    private int CurrentAct(TutorialSession s) =>
        s.Run.ActOf(Math.Min(s.Run.StepIndex, _tutorialScript!.Steps.Count - 1));

    private void RecordProgress(TutorialSession s)
    {
        if (s.Records && !s.Run.Done) _accounts?.SetTutorialProgress(s.Name, s.Run.StepIndex + 1, CurrentAct(s));
    }

    private void RecordDropout(TutorialExit exit)
    {
        Log(LogLevel.Info, $"Tutorial: {exit.Arena} [{exit.Name}] ended: dropout at step {exit.Step}.");
        if (!exit.Records || _accounts is null) return;
        if (_accounts.AddTutorialDropout(exit.Name) >= TutorialEntry.MaxDropouts)
            _accounts.SetTutorialOutcome(exit.Name, "left");
    }

    /// <summary>Real pilots (no bots, no fake players) per arena a newcomer could be sent to, leaving out <paramref name="self"/>.</summary>
    private List<(string Arena, int RealPilots)> ArenaPilots(Player self)
    {
        var counts = new Dictionary<string, (string BaseName, int Count)>(StringComparer.OrdinalIgnoreCase);
        _playerData.Lock();
        try
        {
            foreach (var p in _playerData.Players)
            {
                if (p == self || p.Status != PlayerState.Playing || p.Arena is not { } a || IsBot(p) || p.Type == ClientType.Fake) continue;
                counts[a.Name] = (a.BaseName, counts.GetValueOrDefault(a.Name).Count + 1);
            }
        }
        finally { _playerData.Unlock(); }
        return counts.Where(kv => !DraftRules.IsDraft(kv.Value.BaseName) && !Store.IsPrivate(kv.Value.BaseName))
            .Select(kv => (kv.Key, kv.Value.Count)).ToList();
    }

    /// <summary>For Continuum, when nobody is on: where the bots fly, or else how to see the arenas.</summary>
    private string NobodyOnLine()
    {
        var botArenas = _hosts
            .Where(h => h.Value.Owner != TutorialOwner && h.Value.Shown.Any(p => p.Seat == BotSeat.In) &&
                !DraftRules.IsDraft(h.Key) && !h.Key.StartsWith('#') && !Store.IsPrivate(h.Key))
            .Select(h => h.Key).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (botArenas.Count > 0)
            return $"Nobody else is flying right now. Bots fly in {string.Join(", ", botArenas)}: type ?go {botArenas[0]} to join them.";
        var pointer = _tutorialScript!.Prompts.FirstOrDefault(p => p.Id == "arena_pointer");
        return pointer is null ? "Type ?arena to see the arenas." : TutorialScript.ForContinuum(pointer.Text, _tutorialScript.ContinuumKeys);
    }

    // ---- the clock ------------------------------------------------------------------------

    private bool TickTutorial()
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var (player, due) in _tutorialOffers.ToArray())
                if (now >= due) SendOffer(player);
            foreach (var (player, trip) in _tutorialTrips.ToArray())
                if (now - trip.Sent > TripTimeout)
                {
                    _tutorialTrips.Remove(player);
                    Log(LogLevel.Warn, $"Tutorial: {player.Name} never arrived in [{trip.Arena}]; its place is freed.");
                }

            foreach (var s in _tutorials.Values.ToArray())
            {
                // the LVZ may still have been downloading at entry: re-assert the screen 3 s and 8 s in
                if (TutorialScreenResend.Due(now - s.EnteredAt, s.TimedResends))
                {
                    s.TimedResends++;
                    ResendScreen(s);
                }
                if (!s.Started)
                {
                    if (now >= s.StartBy) StartRun(s);
                    continue;
                }
                if (s.PointerUntil is { } pointerOff && now >= pointerOff) HidePointer(s);
                RenewTimed(s, now);
                // the end countdown starts once the mentor has finished: the last line shown and its read time over
                if (s.CountdownPending is { } seconds && s.Lines.Count == 0 && now >= s.NextLineAt)
                    StartCountdown(s, seconds, now);
                // the end countdown moves the player on when it runs out, whatever is still to show (or being typed)
                if (s.CountdownEndsAt is { } ends)
                {
                    if (now >= ends)
                    {
                        EndTutorial(s, "finished");
                        continue;
                    }
                    ShowDigit(s, (int)Math.Ceiling((ends - now).TotalSeconds));
                }
                if (s.Finishing)
                {
                    PumpLines(s, now);
                    if (s.Lines.Count == 0 && now >= s.NextLineAt && s.CountdownPending is null && s.CountdownEndsAt is null)
                        EndTutorial(s, "finished");
                    continue;
                }
                PumpLines(s, now);
                // no Tick while the mentor still has lines queued: a step that moves on by itself can't leave before its
                // lines have shown (its pause still counts from the step's start; checks the player meets still move on)
                if (s.Lines.Count == 0) Feed(s, new Tick());
                if (s.SkipPopupUntil is { } until && now >= until) HideSkipPopup(s);
            }
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"Tutorial tick: {ex.Message}");
        }
        return true;
    }

    private void SendOffer(Player player)
    {
        _tutorialOffers.Remove(player);
        if (player.Status != PlayerState.Playing || _tutorialScript is not { } script) return;
        // the try popup is an LVZ object of the training arena, not served here: Continuum gets the chat line
        if (script.Prompts.FirstOrDefault(p => p.Id == "try_tutorial") is { } line)
            _chat.SendMessage(player, TutorialScript.ForContinuum(line.Text, script.ContinuumKeys));
        if (_hintClients.ContainsKey(player)) _chat.SendMessage(player, TutorialHint.PromptTry());
    }

    // ---- events in, effects out -------------------------------------------------------------

    private void Feed(TutorialSession s, TutorialEvent e)
    {
        if (!s.Started || s.Finishing || s.Run.Done || !_tutorials.TryGetValue(s.Player, out var current) || current != s) return;
        var before = s.Run.StepIndex;
        if (e is Skip)
        {
            // a skip drops the lines still queued from the steps before, so the new step's lines start at once (and a
            // paused step isn't held by a backlog); a step completed by playing keeps its queue, so every line is heard
            s.Lines.Clear();
            s.NextLineAt = DateTimeOffset.UtcNow;
            // and the end countdown with them: skipping the end step leaves at once, as it always has
            s.CountdownPending = null;
            s.CountdownEndsAt = null;
        }
        Apply(s, s.Run.Handle(e));
        if (s.Run.StepIndex != before)
        {
            if (e is Skip) s.Skips++;
            // the flag was brought home (or the step skipped): it goes back to its spawn, not carried through act 3
            if (_tutorialScript!.Steps[before].Check.Kind == CheckKind.FlagHome) ReturnFlag(s);
            RecordProgress(s);
            LogStep(s);
            if (s.SkipPopupUntil is not null) HideSkipPopup(s);
            ResendScreen(s);
            FlagAlreadyHeld(s);
        }
    }

    private void Apply(TutorialSession s, IReadOnlyList<TutorialEffect> effects)
    {
        var player = s.Player;
        var hints = _hintClients.ContainsKey(player);
        foreach (var effect in effects)
        {
            switch (effect)
            {
                case Say say:
                    s.Lines.Enqueue(say);
                    break;
                case RevealPart reveal:
                    // the whole HUD shows from the start; Continuum's teaching is the step's pointer arrow
                    if (hints) _chat.SendMessage(player, TutorialHint.Reveal(reveal.Part));
                    break;
                case Grant grant:
                    GiveGrant(player, grant.Prize);
                    Log(LogLevel.Info, $"Tutorial: {s.Arena} [{player.Name}] given {grant.Prize}.");
                    if (string.Equals(grant.Prize, RenewedGrant, StringComparison.OrdinalIgnoreCase)) s.SuperRenewAt = DateTimeOffset.UtcNow + SuperRenew;
                    break;
                case EngineOff:
                    // a respawn this act lifted the shutdown, so the player can fly back to the fight: it stays lifted
                    if (s.NoShutdownAct == CurrentAct(s)) break;
                    if (!s.EngineOff)
                    {
                        s.EngineOff = true;
                        GiveShutdown(s);
                        StopAndShutDoor(s);
                    }
                    break;
                case EngineOn:
                    // the shutdown is timed: no longer renewed, it runs out by itself (no ship reset: nothing moves)
                    s.EngineOff = false;
                    break;
                case Revoke revoke:
                    TakePrize(player, revoke.Prize, revoke.Count);
                    break;
                case SetCast cast:
                    if (s.OutAct != CurrentAct(s))
                    {
                        s.OutBots.Clear();
                        s.OutAct = CurrentAct(s);
                    }
                    s.CastNow = TutorialCast.WithOut(TutorialCast.ForStep(s.WholeCast, cast.Cast, s.Lean), s.OutBots);
                    WarpSeatedBots(s);
                    break;
                case Warp warp:
                    _game.WarpTo(player, (short)warp.To.X, (short)warp.To.Y);
                    // where the player is now, until their next position (the ambush stops them where they are)
                    (s.TileX, s.TileY) = (warp.To.X, warp.To.Y);
                    break;
                case ShowObjective objective:
                    SetObjective(s, objective.Text, objective.Index);
                    break;
                case SetWaypoint waypoint:
                    SetWaypointTo(s, waypoint.Spot, waypoint.At);
                    break;
                case PointAt point:
                    ShowPointer(s, point.Part);
                    break;
                case BotSays botSays:
                    SayAsBot(s, botSays.Line);
                    break;
                case Countdown countdown:
                    // not yet: it starts on the tick after the step's lines have shown and been read (StartCountdown)
                    s.CountdownPending = countdown.Seconds;
                    break;
                case ShowSkipPrompt:
                    ShowSkipPopup(s);
                    break;
                case Finished:
                    s.Finishing = true;
                    break;
            }
        }

        s.WatchEnergy = !s.Run.Done && _tutorialScript!.Steps[s.Run.StepIndex].Check.Kind == CheckKind.EnergyBelow;
        var beacon = !s.Run.Done && TutorialLvz.BeaconShown(_tutorialScript!.Steps[s.Run.StepIndex]);
        if (beacon != s.BeaconOn)
        {
            s.BeaconOn = beacon;
            Toggle(player, [TutorialLvz.Beacon], beacon);
        }
        PumpLines(s, DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// The engines just died (the ambush): the player is stopped dead where they are (a warp to their own tile zeroes
    /// the ship's speed in Continuum and the Dare client; from the doorway, just inside it) and the door is bricked shut,
    /// so momentum can't carry them off the walls and out of the base, away from the swarm.
    /// </summary>
    private void StopAndShutDoor(TutorialSession s)
    {
        if (_tutorialScript!.DoorWall is not { } wall) return;
        if (s.TileX >= 0 && !s.Player.Flags.IsDead)
        {
            var at = TutorialDoor.StopAt(new TileSpot(s.TileX, s.TileY), wall);
            _game.WarpTo(s.Player, (short)at.X, (short)at.Y);
        }
        ShutDoor(s, DateTimeOffset.UtcNow);
    }

    /// <summary>Drops an enemy-freq brick across the base door (the next row; again every <see cref="DoorRenew"/> while the engines are off).</summary>
    private void ShutDoor(TutorialSession s, DateTimeOffset now)
    {
        s.DoorRenewAt = now + DoorRenew;
        if (_bricks is null || _tutorialScript!.DoorWall is not { } wall || s.Player.Arena is not { } arena ||
            !string.Equals(arena.Name, s.Arena, StringComparison.OrdinalIgnoreCase)) return;
        var (from, to) = TutorialDoor.Brick(wall, s.DoorDrops++);
        _bricks.DropBrick(arena, EnemyFreq, (short)from.X, (short)from.Y, (short)to.X, (short)to.Y);
    }

    /// <summary>The timed Engine Shutdown (given again every tick while the step has the engines off).</summary>
    private void GiveShutdown(TutorialSession s) => _game.GivePrize(s.Player, Prize.Shutdown, 1);

    /// <summary>
    /// Each tick, while the player is alive: the Engine Shutdown again while the engines are off, and Super again every
    /// <see cref="SuperRenew"/> during a fight step (engines off in the script) whose act has given it.
    /// </summary>
    private void RenewTimed(TutorialSession s, DateTimeOffset now)
    {
        if (s.Run.Done || s.Player.Flags.IsDead) return;
        if (s.EngineOff) GiveShutdown(s);
        if (s.EngineOff && now >= s.DoorRenewAt) ShutDoor(s, now);
        var script = _tutorialScript!;
        if (now >= s.SuperRenewAt && script.Steps[s.Run.StepIndex].EngineOff &&
            TutorialRun.ActGrants(script, s.Run.StepIndex).Contains(RenewedGrant, StringComparer.OrdinalIgnoreCase))
        {
            GiveGrant(s.Player, RenewedGrant);
            s.SuperRenewAt = now + SuperRenew;
        }
    }

    /// <summary>
    /// Takes a prize away: the server's negative prize, which is the prize type negated with a positive count
    /// (SubspaceServer's ?prize sends "-repel" that way: S2C_PrizeReceive with type -21). Counted items only: a negative
    /// Super or Shield gives it in the Dare client.
    /// </summary>
    private void TakePrize(Player player, string name, int count)
    {
        if (Enum.TryParse<Prize>(name, true, out var prize) && Enum.IsDefined(prize))
            _game.GivePrize(player, (Prize)(-(short)prize), (short)Math.Clamp(count, 1, short.MaxValue));
        else
            Log(LogLevel.Warn, $"Tutorial: unknown prize '{name}' in the script.");
    }

    private void GiveGrant(Player player, string name)
    {
        if (Enum.TryParse<Prize>(name, true, out var prize) && Enum.IsDefined(prize))
            _game.GivePrize(player, prize, 1);
        else
            Log(LogLevel.Warn, $"Tutorial: unknown prize '{name}' in the script.");
    }

    /// <summary>
    /// Sends the screen's state again: the beacon (on only in its step) and, for Continuum, the mentor box with its
    /// current line, the skip popup and the guidance up now, every other map marker and waypoint arrow off. Toggles made
    /// in the arena-entry callback can reach the client before it has the LVZ file; by its first position packet it is
    /// in the game. Toggles are idempotent.
    /// </summary>
    private void ResendScreen(TutorialSession s)
    {
        var toggles = new List<LvzObjectToggle> { new(TutorialLvz.Beacon, s.BeaconOn) };
        if (!_hintClients.ContainsKey(s.Player))
        {
            // only the current step's marker and arrow: none left over from a step before
            foreach (var id in TutorialLvz.AllMarkers(_tutorialScript!).Concat(TutorialLvz.AllArrows))
                if (id != s.MarkerShown && id != s.ArrowShown) toggles.Add(new(id, false));
            if (s.LineShown is { } line)
            {
                toggles.Add(new(TutorialLvz.MentorBox, true));
                toggles.Add(new(TutorialLvz.Portrait, true));
                toggles.Add(new(line, true));
            }
            if (s.SkipPopupUntil is not null) toggles.AddRange(SkipPopupObjects().Select(id => new LvzObjectToggle(id, true)));
            toggles.AddRange(GuidanceShown(s).Select(id => new LvzObjectToggle(id, true)));
        }
        Toggle(s.Player, toggles);
    }

    // ---- objective, waypoint, pointer, countdown, bot lines -----------------------------------

    /// <summary>Continuum's guidance objects up now: objective line, map marker, edge arrow, HUD pointer, countdown digit.</summary>
    private static List<short> GuidanceShown(TutorialSession s)
    {
        var ids = new List<short>();
        foreach (var id in new[] { s.ObjectiveShown, s.MarkerShown, s.ArrowShown, s.PointerShown, s.DigitShown })
            if (id is { } shown) ids.Add(shown);
        return ids;
    }

    /// <summary>Puts <paramref name="id"/> up in place of <paramref name="shown"/> (either may be null); nothing when they're the same.</summary>
    private void Swap(Player player, ref short? shown, short? id)
    {
        if (shown == id) return;
        var toggles = new List<LvzObjectToggle>();
        if (shown is { } old) toggles.Add(new(old, false));
        if (id is { } now) toggles.Add(new(now, true));
        shown = id;
        Toggle(player, toggles);
    }

    private void SetObjective(TutorialSession s, string? text, int? index)
    {
        if (text == s.ObjectiveText && index == s.ObjectiveIndex) return;
        s.ObjectiveText = text;
        s.ObjectiveIndex = index;
        if (_hintClients.ContainsKey(s.Player)) _chat.SendMessage(s.Player, TutorialHint.Objective(text));
        else Swap(s.Player, ref s.ObjectiveShown, index is { } i ? TutorialLvz.Objective(i) : null);
    }

    private void SetWaypointTo(TutorialSession s, string? spot, TileSpot? at)
    {
        if (spot == s.WaypointSpot && at == s.WaypointAt) return;
        s.WaypointSpot = spot;
        s.WaypointAt = at;
        if (_hintClients.ContainsKey(s.Player))
        {
            _chat.SendMessage(s.Player, TutorialHint.Waypoint(at));
            return;
        }
        Swap(s.Player, ref s.MarkerShown, spot is null ? null : TutorialLvz.MarkerOf(_tutorialScript!, spot));
        UpdateArrow(s);
    }

    /// <summary>Continuum's edge arrow toward the waypoint, from the player's last tile; toggled only when its direction changes.</summary>
    private void UpdateArrow(TutorialSession s)
    {
        if (_hintClients.ContainsKey(s.Player)) return;
        short? arrow = null;
        if (s.WaypointAt is { } at && s.TileX >= 0 && TutorialWaypoint.ArrowFor(new TileSpot(s.TileX, s.TileY), at) is { } dir)
            arrow = TutorialLvz.Arrow(dir);
        Swap(s.Player, ref s.ArrowShown, arrow);
    }

    private void ShowPointer(TutorialSession s, HudPart part)
    {
        if (_hintClients.ContainsKey(s.Player))
        {
            _chat.SendMessage(s.Player, TutorialHint.Point(part));
            return;
        }
        Swap(s.Player, ref s.PointerShown, TutorialLvz.Pointer(part));
        s.PointerUntil = DateTimeOffset.UtcNow + PointerShown;
    }

    private void HidePointer(TutorialSession s)
    {
        s.PointerUntil = null;
        Swap(s.Player, ref s.PointerShown, null);
    }

    /// <summary>The end countdown starts now: the LVZ digit, or the hint client's own countdown.</summary>
    private void StartCountdown(TutorialSession s, int seconds, DateTimeOffset now)
    {
        s.CountdownPending = null;
        s.CountdownEndsAt = now + TimeSpan.FromSeconds(seconds);
        if (_hintClients.ContainsKey(s.Player)) _chat.SendMessage(s.Player, TutorialHint.Countdown(seconds));
        else ShowDigit(s, seconds);
        Log(LogLevel.Info, $"Tutorial: {s.Player.Name} heads out in {seconds} s (the mentor has finished).");
    }

    /// <summary>Continuum's countdown digit (capped at the highest digit the LVZ has).</summary>
    private void ShowDigit(TutorialSession s, int seconds)
    {
        if (_hintClients.ContainsKey(s.Player)) return;
        Swap(s.Player, ref s.DigitShown, TutorialLvz.CountdownDigit(Math.Clamp(seconds, 0, TutorialLvz.MaxCountdown)));
    }

    /// <summary>The step's bot line, said in public chat by the first seated bot of its role; skipped (logged) when it has none.</summary>
    private void SayAsBot(TutorialSession s, BotLine line)
    {
        var i = TutorialCast.Speaker(s.CastNow, line.Role);
        if (i < 0 || i >= s.BotNames.Count)
        {
            Log(LogLevel.Warn, $"Tutorial: {s.Arena} step {StepLabel(s)} has a {line.Role} line but no {line.Role} bot in its cast; the line is skipped.");
            return;
        }
        if (_playerData.FindPlayer(s.BotNames[i]) is not { } bot || !IsBot(bot) || bot.Arena is not { } arena ||
            !string.Equals(arena.Name, s.Arena, StringComparison.OrdinalIgnoreCase))
        {
            Log(LogLevel.Warn, $"Tutorial: {s.Arena} step {StepLabel(s)}: the {line.Role} bot {s.BotNames[i]} isn't in the arena; its line is skipped.");
            return;
        }
        SendBotLine(arena, bot, line.Text);
        Log(LogLevel.Info, $"Tutorial: {s.Arena} [{s.Name}] the {line.Role} says \"{line.Text}\".");
    }

    /// <summary>The objective and waypoint again, for a client that shows hints (after a death, or on switching to hints).</summary>
    private void ResendGuidanceHints(TutorialSession s)
    {
        if (!_hintClients.ContainsKey(s.Player)) return;
        if (s.ObjectiveText is not null) _chat.SendMessage(s.Player, TutorialHint.Objective(s.ObjectiveText));
        if (s.WaypointAt is not null) _chat.SendMessage(s.Player, TutorialHint.Waypoint(s.WaypointAt));
    }

    /// <summary>
    /// A flag step that starts with the flag already carried (picked up on entering the base): a Flag step is done at
    /// once, a FlagHome step points home straight away.
    /// </summary>
    private void FlagAlreadyHeld(TutorialSession s)
    {
        if (s.Run.Done || _tutorialScript!.Steps[s.Run.StepIndex].Check.Kind is not (CheckKind.Flag or CheckKind.FlagHome) ||
            s.Player.Arena is not { } arena) return;
        var flags = arena.GetInterface<ICarryFlagGame>();
        if (flags is null) return;
        int held;
        try { held = flags.GetFlagCount(s.Player); }
        finally { arena.ReleaseInterface(ref flags); }
        if (held > 0) Feed(s, new GotFlag());
    }

    /// <summary>
    /// Takes the flag off the player and puts it back at its spawn: the server's flag game reset (what ?flagreset does),
    /// with no winner, so no ship is reset; Flag:AutoStart (on by default) starts the game again at Flag:SpawnX/Y. The
    /// training arena is the player's own, so nobody else's flag moves.
    /// </summary>
    private void ReturnFlag(TutorialSession s)
    {
        if (s.Player.Arena is not { } arena || !string.Equals(arena.Name, s.Arena, StringComparison.OrdinalIgnoreCase)) return;
        var flags = arena.GetInterface<IFlagGame>();
        if (flags is null) return;
        try { flags.ResetGame(arena); }
        finally { arena.ReleaseInterface(ref flags); }
    }

    /// <summary>The player's maximum energy: their ship's InitialEnergy (no energy greens before the fight), or more if read.</summary>
    private int EnergyMax(TutorialSession s, int energy)
    {
        s.MaxEnergySeen = Math.Max(s.MaxEnergySeen, energy);
        var player = s.Player;
        var initial = player.Arena?.Cfg is { } cfg && player.Ship != ShipType.Spec
            ? _configManager.GetInt(cfg, player.Ship.ToString(), "InitialEnergy", 0)
            : 0;
        return Math.Max(initial, s.MaxEnergySeen);
    }

    /// <summary>Shows the next queued mentor line once the one before has had its time.</summary>
    private void PumpLines(TutorialSession s, DateTimeOffset now)
    {
        if (s.Lines.Count == 0 || now < s.NextLineAt) return;
        var script = _tutorialScript!;
        var say = s.Lines.Dequeue();
        var player = s.Player;
        s.NextLineAt = now + LinePace;
        // the chat copy, for everyone, so the line is in the log
        _chat.SendMessage(player, $"{script.MentorName}: {TutorialScript.ForContinuum(say.Line.Text, script.ContinuumKeys)}");
        s.LastSay = say;
        if (_hintClients.ContainsKey(player))
        {
            _chat.SendMessage(player, TutorialHint.Say(say.Step, say.Of, say.Line.Text));
            return;
        }
        var line = TutorialLvz.Line(say.Line);
        var toggles = new List<LvzObjectToggle>
        {
            new(TutorialLvz.MentorBox, true), new(TutorialLvz.Portrait, true), new(line, true),
        };
        if (s.LineShown is { } previous && previous != line) toggles.Add(new(previous, false));
        s.LineShown = line;
        Toggle(player, toggles);
    }

    private void ShowSkipPopup(TutorialSession s)
    {
        var script = _tutorialScript!;
        if (script.Prompts.FirstOrDefault(p => p.Id == "skip_popup") is { } line)
            _chat.SendMessage(s.Player, TutorialScript.ForContinuum(line.Text, script.ContinuumKeys));
        if (_hintClients.ContainsKey(s.Player))
        {
            _chat.SendMessage(s.Player, TutorialHint.PromptSkip());
            return;
        }
        Toggle(s.Player, SkipPopupObjects(), true);
        s.SkipPopupUntil = DateTimeOffset.UtcNow + SkipPopupShown;
    }

    private void HideSkipPopup(TutorialSession s)
    {
        s.SkipPopupUntil = null;
        Toggle(s.Player, SkipPopupObjects(), false);
    }

    /// <summary>The skip popup's objects: its frame, and the words in it (the <c>skip_popup</c> prompt's line image).</summary>
    private List<short> SkipPopupObjects()
    {
        var ids = new List<short> { TutorialLvz.SkipPopup };
        if (_tutorialScript?.Prompts.FirstOrDefault(p => p.Id == "skip_popup") is { } line) ids.Add(TutorialLvz.Line(line));
        return ids;
    }

    /// <summary>
    /// A client that says it shows hints after its run began with the LVZ mentor (its ?tutorialclient came after the
    /// wait): the LVZ mentor and popup are taken down and the current line goes to it as a hint, so it isn't shown twice.
    /// </summary>
    private void SwitchToHints(TutorialSession s)
    {
        var off = new List<short> { TutorialLvz.MentorBox, TutorialLvz.Portrait, TutorialLvz.PortraitTalking };
        off.AddRange(SkipPopupObjects());
        off.AddRange(GuidanceShown(s));
        if (s.LineShown is { } line) off.Add(line);
        Toggle(s.Player, off, false);
        s.LineShown = null;
        s.ObjectiveShown = s.MarkerShown = s.ArrowShown = s.PointerShown = s.DigitShown = null;
        s.PointerUntil = null;
        ResendGuidanceHints(s);
        if (s.CountdownEndsAt is { } ends)
            _chat.SendMessage(s.Player, TutorialHint.Countdown(Math.Max(0, (int)Math.Ceiling((ends - DateTimeOffset.UtcNow).TotalSeconds))));
        if (s.LastSay is { } say) _chat.SendMessage(s.Player, TutorialHint.Say(say.Step, say.Of, say.Line.Text));
        if (s.SkipPopupUntil is not null) _chat.SendMessage(s.Player, TutorialHint.PromptSkip());
        s.SkipPopupUntil = null;
    }

    private void Toggle(Player player, IEnumerable<short> ids, bool on) =>
        Toggle(player, ids.Select(id => new LvzObjectToggle(id, on)).ToList());

    private void Toggle(Player player, List<LvzObjectToggle> toggles)
    {
        if (_lvz is null || toggles.Count == 0) return;
        _lvz.Toggle(player, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(toggles));
    }

    /// <summary>Runs <paramref name="work"/> on the mainloop with the player's run, if they still have that run.</summary>
    private void OnRun(Player player, Action<TutorialSession> work)
    {
        if (!_tutorials.TryGetValue(player, out var s)) return;
        _mainloop.QueueMainWorkItem(state =>
        {
            if (!_tutorials.TryGetValue(state.Session.Player, out var current) || current != state.Session) return;
            try { state.Work(state.Session); }
            catch (Exception ex) { Log(LogLevel.Error, $"Tutorial: event for {state.Session.Name} failed: {ex.Message}"); }
        }, (Session: s, Work: work));
    }

    // ---- server callbacks (any thread) ------------------------------------------------------

    private void Tutorial_Position(Player player, ref readonly C2S_PositionPacket pos, ref readonly ExtraPositionData extra, bool hasExtra)
    {
        if (!_tutorials.TryGetValue(player, out var s)) return;
        if (!s.ScreenResent)
        {
            s.ScreenResent = true;
            OnRun(player, ResendScreen);
        }
        if (!s.Started || player.Ship == ShipType.Spec) return;
        int rotation = pos.Rotation, tileX = pos.X >> 4, tileY = pos.Y >> 4;
        var weapon = pos.Weapon;
        string? fired = weapon.Type switch
        {
            WeaponCodes.Bullet or WeaponCodes.BounceBullet => "bullet",
            WeaponCodes.Bomb or WeaponCodes.ProxBomb => weapon.Alternate ? "mine" : "bomb",
            WeaponCodes.Repel => "repel",
            _ => null,
        };
        var turned = rotation != s.LastRotation;
        var moved = tileX != s.LastTileX || tileY != s.LastTileY;
        // energy only while a step checks it (a dead ship's reading is not the fight's)
        int energy = pos.Energy;
        var energyRead = s.WatchEnergy && !player.Flags.IsDead && energy != s.LastEnergy;
        if (!turned && !moved && fired is null && !energyRead) return;
        s.LastRotation = rotation;
        s.LastTileX = tileX;
        s.LastTileY = tileY;
        if (energyRead) s.LastEnergy = energy;
        OnRun(player, run =>
        {
            if (turned) Feed(run, new Rotated(rotation));
            if (moved)
            {
                (run.TileX, run.TileY) = (tileX, tileY);
                Feed(run, new Moved(tileX, tileY));
            }
            if (fired is not null) Feed(run, new Fired(fired));
            if (energyRead) Feed(run, new EnergyRead(energy, EnergyMax(run, energy)));
            if (moved) UpdateArrow(run);
        });
    }

    private void Tutorial_Kill(Arena arena, Player killer, Player killed, short bounty, short flagCount, short points, Prize green)
    {
        var name = killed.Name;
        if (name is not null && IsBot(killed))
            OnRun(killer, run =>
            {
                var i = BotIndex(run, name);
                if (i < 0 || i >= run.CastNow.Count) return;
                var role = run.CastNow[i].Role;
                // a swarm bot shot down stays down: spectating for the rest of the act, its seat held out of the cast
                if (role == "swarm")
                {
                    if (run.OutAct != CurrentAct(run))
                    {
                        run.OutBots.Clear();
                        run.OutAct = CurrentAct(run);
                    }
                    run.OutBots.Add(i);
                    run.CastNow = TutorialCast.WithOut(run.CastNow, run.OutBots);
                    if (killed.Ship != ShipType.Spec) _game.SetShip(killed, ShipType.Spec);
                    // the host's lineup still seats it: send the new one now, before the host re-seats the bot
                    try { ReconcileBots(); }
                    catch (Exception ex) { Log(LogLevel.Error, $"Tutorial: lineup after a swarm kill in {run.Arena}: {ex.Message}"); }
                }
                Feed(run, new Killed(role, i));
            });
        OnRun(killed, run => Feed(run, new Died()));
    }

    private void Tutorial_SafeZone(Player player, int x, int y, bool entering)
    {
        if (entering) OnRun(player, run => Feed(run, new EnteredSafe()));
    }

    private void Tutorial_Green(Player player, int x, int y, Prize prize) => OnRun(player, run => Feed(run, new PickedGreen()));

    private void Tutorial_Chat(Arena? arena, Player? player, ChatMessageType type, ChatSound sound, Player? toPlayer, short freq, ReadOnlySpan<char> message)
    {
        if (player is not null && type is ChatMessageType.Pub or ChatMessageType.PubMacro)
            OnRun(player, run => Feed(run, new SaidPublic()));
    }

    private void Tutorial_FlagGain(Arena arena, Player player, short flagId, FlagPickupReason reason) =>
        OnRun(player, run => Feed(run, new GotFlag()));

    private void Tutorial_FlagLost(Arena arena, Player player, short flagId, FlagLostReason reason) =>
        OnRun(player, run => Feed(run, new LostFlag()));

    /// <summary>The flag lies on the map (dropped, or spawned): the flag step points at it there.</summary>
    private void Tutorial_FlagOnMap(Arena arena, short flagId, TileCoordinates coordinates, short freq)
    {
        if (coordinates == TileCoordinates.FlagOutsideMapCoordinates || !TutorialCast.IsTutorialArena(arena.Name)) return;
        var at = new TileSpot(coordinates.X, coordinates.Y);
        foreach (var s in _tutorials.Values)
            if (string.Equals(s.Arena, arena.Name, StringComparison.OrdinalIgnoreCase))
                OnRun(s.Player, run => Feed(run, new FlagOnMap(at)));
    }

    private void Tutorial_BallGoal(Arena arena, Player player, byte ballId, TileCoordinates goalCoordinates) =>
        OnRun(player, run => Feed(run, new ScoredGoal()));

    private void Tutorial_ShipFreq(Player player, ShipType newShip, ShipType oldShip, short newFreq, short oldFreq)
    {
        if (IsBot(player))
        {
            BotSeatChanged(player, newShip, oldShip, newFreq != oldFreq);
            return;
        }
        OnRun(player, run =>
        {
            var shipStep = _tutorialScript!.Steps.ToList().FindIndex(st => st.Check.Kind == CheckKind.ShipChange);
            var shipStepReached = shipStep >= 0 && run.Started && run.Run.StepIndex >= shipStep;
            // the tutorial flies a Warbird on freq 0 (the bots' teams assume it); spectating is put back too
            if (newShip == ShipType.Spec || (!shipStepReached && newShip != ShipType.Warbird))
            {
                _game.SetShipAndFreq(player, ShipType.Warbird, 0);
                return;
            }
            if (newFreq != 0) _game.SetFreq(player, 0);
            if (newShip != oldShip && shipStepReached) Feed(run, new ChangedShip((int)newShip));
        });
    }

    /// <summary>
    /// One of a run's bots changed ship or freq: as it takes its seat it is warped to its cast line's spot
    /// (<see cref="TutorialSeats"/> says when), since it spawns round the ring and flies straight at the player.
    /// </summary>
    private void BotSeatChanged(Player bot, ShipType newShip, ShipType oldShip, bool freqChanged)
    {
        if (bot.Name is not { } name) return;
        var now = DateTimeOffset.UtcNow;
        _mainloop.QueueMainWorkItem(_ =>
        {
            foreach (var s in _tutorials.Values)
            {
                var i = BotIndex(s, name);
                if (i < 0 || !string.Equals(bot.Arena?.Name, s.Arena, StringComparison.OrdinalIgnoreCase)) continue;
                var line = i < s.CastNow.Count ? s.CastNow[i] : null;
                if (s.Seats.Changed(i, oldShip == ShipType.Spec, newShip == ShipType.Spec, freqChanged, line, now) is { } to)
                    _game.WarpTo(bot, (short)to.X, (short)to.Y);
                return;
            }
        }, 0);
    }

    /// <summary>A step set the cast: a bot already in its ship that sat down just now, or was never warped, goes to its spot.</summary>
    private void WarpSeatedBots(TutorialSession s)
    {
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < s.BotNames.Count && i < s.CastNow.Count; i++)
        {
            if (_playerData.FindPlayer(s.BotNames[i]) is not { } bot || !IsBot(bot) || bot.Status != PlayerState.Playing ||
                !string.Equals(bot.Arena?.Name, s.Arena, StringComparison.OrdinalIgnoreCase)) continue;
            if (s.Seats.StepStarted(i, bot.Ship != ShipType.Spec, s.CastNow[i], now) is { } to)
                _game.WarpTo(bot, (short)to.X, (short)to.Y);
        }
    }

    private static int BotIndex(TutorialSession s, string name)
    {
        for (var i = 0; i < s.BotNames.Count; i++)
            if (string.Equals(s.BotNames[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private void Tutorial_Spawn(Player player, SpawnCallback.SpawnReason reason)
    {
        // a ship reset is not a respawn, unless it brought a dead player back
        var died = (reason & SpawnCallback.SpawnReason.AfterDeath) != 0;
        if ((reason & SpawnCallback.SpawnReason.ShipReset) != 0 && !died) return;
        if (!died && (reason & (SpawnCallback.SpawnReason.ShipChange | SpawnCallback.SpawnReason.Initial)) == 0) return;
        OnRun(player, run =>
        {
            if (!run.Started || run.Finishing || run.Run.Done) return;
            if (died) Respawned(run);
            else if (run.EngineOff) Reshipped(run);
        });
    }

    /// <summary>
    /// The player died and respawned: they go to the safe zone (the one warp after the fight) with the engines on (the
    /// shutdown stays off for the rest of the act, so they can fly back to the fight), get the act's prizes again (a
    /// respawn loses them), the death line, and the step's objective, waypoint and screen again.
    /// </summary>
    private void Respawned(TutorialSession s)
    {
        var script = _tutorialScript!;
        var player = s.Player;
        s.MaxEnergySeen = 0;
        if (script.Spots.TryGetValue(SafeSpot, out var safe)) _game.WarpTo(player, (short)safe.X, (short)safe.Y);
        if (s.EngineOff)
        {
            s.EngineOff = false;
            s.NoShutdownAct = CurrentAct(s);
        }
        foreach (var grant in TutorialRun.ActGrants(script, s.Run.StepIndex))
            if (!string.Equals(grant, nameof(Prize.Shutdown), StringComparison.OrdinalIgnoreCase)) GiveGrant(player, grant);
        if (script.Prompts.FirstOrDefault(p => p.Id == "death") is { } line)
        {
            s.Lines.Enqueue(new Say(line, s.Run.StepIndex + 1, script.Steps.Count));
            PumpLines(s, DateTimeOffset.UtcNow);
        }
        ResendScreen(s);
        ResendGuidanceHints(s);
    }

    /// <summary>
    /// The player changed ship with the engines off (the zone puts a Warbird back): the new ship has neither the shutdown
    /// nor the act's prizes, so both are given again where the player is (no warp).
    /// </summary>
    private void Reshipped(TutorialSession s)
    {
        GiveShutdown(s);
        foreach (var grant in TutorialRun.ActGrants(_tutorialScript!, s.Run.StepIndex))
            if (!string.Equals(grant, nameof(Prize.Shutdown), StringComparison.OrdinalIgnoreCase)) GiveGrant(s.Player, grant);
    }

    // ---- ReconcileBots ----------------------------------------------------------------------

    /// <summary>Each running tutorial's bots and where its current step wants them (mainloop).</summary>
    private IEnumerable<(string Arena, IReadOnlyList<ArenaBot> Bots, IReadOnlyList<BotPlacement> Placements)> TutorialLineups()
    {
        foreach (var s in _tutorials.Values)
        {
            if (s.BotNames.Count == 0) continue;
            var lineup = TutorialCast.Lineup(s.Arena, s.CastNow, s.BotNames);
            yield return (s.Arena, lineup.Select(l => l.Bot).ToList(), lineup.Select(l => l.Placement).ToList());
        }
    }

    // ---- commands -----------------------------------------------------------------------------

    [CommandHelp(
        Targets = CommandTarget.None,
        Args = "[controls|swarm|objectives]",
        Description = """
            Plays the flight tutorial in a training arena of your own, then brings you back here.
            Give a part to start there: controls (flying and shooting), swarm (radar, items, a fight),
            objectives (safe zone, greens, chat, ships, flag and ball).
            """)]
    private void Command_tutorial(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        var part = parameters.Trim().ToString();
        if (part.Equals("done", StringComparison.OrdinalIgnoreCase)) _mainloop.QueueMainWorkItem(TutorialDoneCommand, player);
        else _mainloop.QueueMainWorkItem(StartTutorialCommand, (player, part));
    }

    /// <summary>
    /// <c>?tutorial done</c>: the player did the tutorial offline in the browser. An account's person is recorded as
    /// done (guests keep that in the browser); a zone run the player is in (or on the way to) ends as ?leave ends it,
    /// without the mentor's lines.
    /// </summary>
    private void TutorialDoneCommand(Player player)
    {
        if (player.Name is not { } name || TutorialKindOf(player, out _) is not { } kind || kind is not (EntryKind.Account or EntryKind.Guest)) return;
        if (kind == EntryKind.Account) _accounts?.MarkTutorialOffline(name);
        _tutorialTrips.Remove(player);
        _tutorialOffers.Remove(player);
        if (_tutorials.TryGetValue(player, out var s)) EndTutorial(s, "offline");
    }

    private void StartTutorialCommand((Player Player, string Part) args)
    {
        var (player, part) = args;
        if (_tutorialScript is not { } script || !TutorialSettings().Enabled)
        {
            Reply(player, "The tutorial is off right now.");
            return;
        }
        if (player.Name is not { } name || !player.IsStandard || TutorialKindOf(player, out _) is not (EntryKind.Account or EntryKind.Guest)) return;
        if (_tutorials.ContainsKey(player) || _tutorialTrips.ContainsKey(player))
        {
            Reply(player, "You're in the tutorial already. ?skip skips a step, ?leave ends it.");
            return;
        }
        // a capable browser client trains offline in the page; the zone's run is for the others (and for a named part)
        if (part.Length == 0 && _hintClients.TryGetValue(player, out var cap) && cap == TutorialHint.CapOffline)
        {
            _chat.SendMessage(player, TutorialHint.Offline());
            return;
        }
        var step = 0;
        if (part.Length > 0)
        {
            step = TutorialEntry.ActNamed(part) is { } act ? TutorialRun.FirstStepOfAct(script, act) : -1;
            if (step < 0)
            {
                Reply(player, "Type ?tutorial for the whole tutorial, or ?tutorial controls, ?tutorial swarm or ?tutorial objectives for one part.");
                return;
            }
        }
        if (!TutorialCast.HasCapacity(TutorialsRunning, TutorialSettings().MaxTutorials))
        {
            Reply(player, "The training arenas are full right now. Try again in a few minutes.");
            return;
        }
        var records = TutorialKindOf(player, out _) == EntryKind.Account && _accounts?.TutorialOf(name) is { Outcome: null };
        SendToTutorial(player, step, player.Arena?.Name, replay: true, records);
    }

    [CommandHelp(Targets = CommandTarget.None, Description = "In the tutorial: skips the current step.")]
    private void Command_skip(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target) =>
        _mainloop.QueueMainWorkItem(p =>
        {
            if (!_tutorials.TryGetValue(p, out var s))
            {
                Reply(p, "You're not in the tutorial. Type ?tutorial to play it.");
                return;
            }
            if (!s.Started) StartRun(s);
            else Feed(s, new Skip());
        }, player);

    [CommandHelp(Targets = CommandTarget.None, Description = "In the tutorial: ends it and takes you on to the game.")]
    private void Command_leave(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target) =>
        _mainloop.QueueMainWorkItem(p =>
        {
            if (!_tutorials.TryGetValue(p, out var s))
            {
                Reply(p, "You're not in the tutorial. Type ?tutorial to play it.");
                return;
            }
            Reply(p, "You left the tutorial. Type ?tutorial any time to see it again.");
            // ?leave during the end countdown is the end coming early
            EndTutorial(s, s.Run.Done || s.Finishing || s.CountdownEndsAt is not null || s.CountdownPending is not null ? "finished" : "left");
        }, player);

    [CommandHelp(Targets = CommandTarget.None, Description = "Sent by the Dare client on entering an arena: it shows the tutorial's mentor itself. Add offline if it can train offline in the page.")]
    private void Command_tutorialclient(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target) =>
        _mainloop.QueueMainWorkItem(args =>
        {
            var (p, offline) = args;
            if (p.Status is not (PlayerState.Playing or PlayerState.LoggedIn)) return;
            var hadHints = _hintClients.ContainsKey(p);
            _hintClients[p] = offline ? TutorialHint.CapOffline : (byte)0;
            if (_tutorials.TryGetValue(p, out var s))
            {
                if (!s.Started) StartRun(s);
                else if (!hadHints) SwitchToHints(s);
            }
            if (_tutorialOffers.ContainsKey(p)) SendOffer(p);
        }, (player, TutorialHint.ClientCanTrainOffline(parameters)));

    [CommandHelp(Targets = CommandTarget.None, Description = "Staff: how many finished or left the tutorial, and where those who left stopped.")]
    private void Command_tutorialstats(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (!_capabilityManager.HasCapability(player, ApproveCapability))
        {
            Reply(player, "Tutorial stats are for zone staff.");
            return;
        }
        if (_accounts is null) return;
        var (finished, left, at) = _accounts.TutorialCounts();
        Reply(player, $"Tutorial: {finished} finished, {left} left, {_accounts.TutorialOfflineCount()} did it offline, {_tutorials.Count} running now.");
        if (at.Count > 0)
            Reply(player, "Tutorial: left at step " + string.Join(", ", at.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}: {kv.Value}")) + ".");
    }
}
