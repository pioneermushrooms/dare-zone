namespace Dare.Arenas.Core;

/// <summary>Something the player (or the clock) did that the tutorial may care about.</summary>
public abstract record TutorialEvent;
/// <summary>The player's ship rotation, 0-39.</summary>
public sealed record Rotated(int Rotation) : TutorialEvent;
public sealed record Moved(int TileX, int TileY) : TutorialEvent;
public sealed record Fired(string Weapon) : TutorialEvent;
/// <summary>
/// The player killed a bot of this cast role (target|swarm|teammate). <paramref name="Bot"/> is the bot's index in the
/// run's cast, so a bot killed twice counts once for KillAll; -1 when unknown (each such kill counts).
/// </summary>
public sealed record Killed(string Role, int Bot = -1) : TutorialEvent;
public sealed record EnteredSafe : TutorialEvent;
public sealed record PickedGreen : TutorialEvent;
public sealed record SaidPublic : TutorialEvent;
public sealed record ChangedShip(int Ship) : TutorialEvent;
/// <summary>The player has the flag: picked up, or found carried as a step starts (the zone asks).</summary>
public sealed record GotFlag : TutorialEvent;
/// <summary>The player no longer carries the flag (dropped it, died with it).</summary>
public sealed record LostFlag : TutorialEvent;
/// <summary>The flag lies on the map at this tile (dropped, or spawned): it isn't carried.</summary>
public sealed record FlagOnMap(TileSpot At) : TutorialEvent;
public sealed record ScoredGoal : TutorialEvent;
public sealed record Died : TutorialEvent;
/// <summary>The player's energy from a position packet, and their maximum energy (0 when unknown).</summary>
public sealed record EnergyRead(int Energy, int Max) : TutorialEvent;
public sealed record Skip : TutorialEvent;
public sealed record Tick : TutorialEvent;

/// <summary>What the zone should do as a result of an event. The zone applies these; the machine never touches the server.</summary>
public abstract record TutorialEffect;
public sealed record Say(TutorialLine Line, int Step, int Of) : TutorialEffect;
public sealed record RevealPart(HudPart Part) : TutorialEffect;
public sealed record Grant(string Prize) : TutorialEffect;
public sealed record EngineOff : TutorialEffect;
/// <summary>
/// The engines run: the zone stops renewing the timed Engine Shutdown, which then runs out by itself (no ship reset,
/// no warp).
/// </summary>
public sealed record EngineOn : TutorialEffect;
/// <summary>
/// Take <paramref name="Count"/> of a prize away again (a negative prize): the fight is over, and its prizes don't carry
/// on. Only counted items (<see cref="TutorialRun.Revocable"/>, the Repel): a negative Super or Shield gives them in the
/// Dare client, so those run out on their own (arena.conf SuperTime, ShieldsTime).
/// </summary>
public sealed record Revoke(string Prize, int Count) : TutorialEffect;
/// <summary>Warp the player to a tile (the step's <see cref="TutorialStep.WarpPlayer"/>).</summary>
public sealed record Warp(TileSpot To) : TutorialEffect;
/// <summary>The full set of bots that should exist now; the zone diffs it against what is running.</summary>
public sealed record SetCast(IReadOnlyList<CastLine> Cast) : TutorialEffect;
/// <summary>The objective tracker's text (null clears it) and its LVZ objective index (<see cref="TutorialLvz.ObjectiveIndex"/>).</summary>
public sealed record ShowObjective(string? Text, int? Index) : TutorialEffect;
/// <summary>The waypoint: a spot of the script's <see cref="TutorialScript.Spots"/> and its tile, or null for none.</summary>
public sealed record SetWaypoint(string? Spot, TileSpot? At) : TutorialEffect;
/// <summary>An arrow points at a HUD part for a moment.</summary>
public sealed record PointAt(HudPart Part) : TutorialEffect;
/// <summary>A cast bot of <see cref="BotLine.Role"/> says <see cref="BotLine.Text"/> in public chat.</summary>
public sealed record BotSays(BotLine Line) : TutorialEffect;
/// <summary>A countdown starts; the zone moves the player on when it reaches 0.</summary>
public sealed record Countdown(int Seconds) : TutorialEffect;
public sealed record ShowSkipPrompt : TutorialEffect;
public sealed record Finished : TutorialEffect;

/// <summary>
/// One player's walk through a <see cref="TutorialScript"/>. Pure: feed it events, apply the effects it returns.
/// Dying never rewinds a step. Reach checks use Euclidean tile distance. KillAll counts the swarm bots killed over the
/// whole act (a killed swarm bot stays out for the rest of the act), each bot once. A FlagHome step starts with the flag
/// taken for not carried: its waypoint is the flag (the tile of the last <see cref="FlagOnMap"/>, else the
/// <see cref="FlagSpot"/> spot) until a <see cref="GotFlag"/> (the zone sends one at once when the flag is already
/// carried), then the step's own waypoint (home); a <see cref="LostFlag"/> or <see cref="FlagOnMap"/> turns it back to
/// the flag. Skip always moves on.
/// </summary>
/// <param name="placed">
/// The run's bots as placed (<see cref="TutorialCast.WholeCast"/>, cut short when bot names ran out); null when every
/// bot the script wants is there. The kill checks count only bots that were placed: a kill step with none to shoot
/// moves on at the next <see cref="Tick"/>, which the zone sends only once the step's lines have shown.
/// </param>
public sealed class TutorialRun(TutorialScript script, Func<DateTimeOffset> clock, bool lean, int startStep = 0,
    IReadOnlyList<CastLine>? placed = null)
{
    private static readonly TimeSpan SkipPromptEvery = TimeSpan.FromSeconds(60);
    /// <summary>An EnergyBelow step with no timer of its own moves on after this when no energy reading came.</summary>
    public static readonly TimeSpan NoEnergyFallback = TimeSpan.FromSeconds(20);
    private const int FullTurn = 40;
    /// <summary>The spot a FlagHome step points at while the flag isn't carried.</summary>
    public const string FlagSpot = "flag";
    /// <summary>The grants a fight's end takes back with a negative prize: counted items only (see <see cref="Revoke"/>).</summary>
    public static readonly IReadOnlySet<string> Revocable = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Repel" };

    private DateTimeOffset _startedAt;
    private DateTimeOffset _nextPrompt;
    private int _kills;
    private int _swarmKills;
    private readonly HashSet<int> _swarmKilled = new();
    private int _killsAct = -1;
    private bool _energySeen;
    private int? _lastRotation;
    private int _turned;
    private bool _flagHeld;
    /// <summary>Where the flag lies on the map, from the last <see cref="FlagOnMap"/>; null when unknown or carried.</summary>
    private TileSpot? _flagAt;

    public int StepIndex { get; private set; } = startStep;
    public bool Done { get; private set; }

    public int ActOf(int stepIndex) => script.Steps[stepIndex].Act;

    /// <summary>Index of the first step of the act, or -1 when the script has no such act.</summary>
    public static int FirstStepOfAct(TutorialScript s, int act)
    {
        for (var i = 0; i < s.Steps.Count; i++) if (s.Steps[i].Act == act) return i;
        return -1;
    }

    /// <summary>
    /// The prizes the act has given by <paramref name="stepIndex"/>: the grants of that step and the act's steps before
    /// it, in order, less those taken back when an engine-off stretch (the fight) ended. A respawn or ship change loses
    /// them; the zone gives them again. Empty past the end.
    /// </summary>
    public static IReadOnlyList<string> ActGrants(TutorialScript s, int stepIndex)
    {
        if (stepIndex < 0 || stepIndex >= s.Steps.Count) return [];
        var act = s.Steps[stepIndex].Act;
        var from = stepIndex;
        while (from > 0 && s.Steps[from - 1].Act == act) from--;
        var grants = new List<string>();
        for (var i = from; i <= stepIndex; i++)
        {
            if (FightEnds(s, i)) grants.Clear();
            grants.AddRange(s.Steps[i].Grant);
        }
        return grants;
    }

    /// <summary>The step after an engine-off step of its act, with the engines on: the fight is over.</summary>
    private static bool FightEnds(TutorialScript s, int i) =>
        i > 0 && !s.Steps[i].EngineOff && s.Steps[i - 1].EngineOff && s.Steps[i - 1].Act == s.Steps[i].Act;

    public IReadOnlyList<TutorialEffect> Start() => Enter();

    public IReadOnlyList<TutorialEffect> Handle(TutorialEvent e)
    {
        if (Done) return [];
        if (e is Skip)
        {
            // a skipped step can leave the player where the next step doesn't expect them (outside the base)
            var to = script.Steps[StepIndex].WarpOnSkip;
            var next = Advance();
            return to is { } spot ? [new Warp(spot), .. next] : next;
        }

        // every step counts the act's swarm kills, for the act's KillAll
        if (e is Killed { Role: "swarm" } k && (k.Bot < 0 || _swarmKilled.Add(k.Bot))) _swarmKills++;

        var step = script.Steps[StepIndex];
        // where the flag is, in every step (the flag step needs it); a flag on the map is not carried
        if (e is FlagOnMap or GotFlag or LostFlag)
        {
            if (e is FlagOnMap on) _flagAt = on.At;
            if (e is GotFlag) _flagAt = null;
            if (step.Check.Kind == CheckKind.FlagHome)
            {
                var held = e is GotFlag; // LostFlag and FlagOnMap: not carried
                if (held != _flagHeld || e is FlagOnMap)
                {
                    _flagHeld = held;
                    return [FlagHomeWaypoint(step)];
                }
            }
        }
        if (IsDone(step.Check, e))
        {
            // the step's bot answers what the player just did (the teammate's reply to their hi), then the next step
            var next = Advance();
            return step.BotReply is { } reply ? [new BotSays(reply), .. next] : next;
        }

        if (e is Tick && clock() >= _nextPrompt)
        {
            while (clock() >= _nextPrompt) _nextPrompt += SkipPromptEvery;
            return [new ShowSkipPrompt()];
        }
        return [];
    }

    private bool IsDone(TutorialCheck c, TutorialEvent e)
    {
        var elapsed = clock() - _startedAt;
        switch (c.Kind)
        {
            case CheckKind.None:
                return e is Tick && elapsed >= TimeSpan.FromSeconds(script.Steps[StepIndex].PauseSeconds);
            case CheckKind.Rotate:
                if (e is Rotated r) Turn(r.Rotation);
                return _turned >= FullTurn;
            case CheckKind.Reach:
                return e is Moved m && Within(m, c);
            case CheckKind.FlagHome:
                return _flagHeld && e is Moved h && Within(h, c);
            case CheckKind.Weapon:
                return e is Fired f && string.Equals(f.Weapon, c.Weapon, StringComparison.OrdinalIgnoreCase);
            case CheckKind.Kills:
                if (e is Killed) _kills++;
                return _kills >= c.Count
                    || (e is Tick && c.OrAfterSeconds > 0 && elapsed >= TimeSpan.FromSeconds(c.OrAfterSeconds))
                    || (e is Tick && NoneToShoot(_ => true));
            case CheckKind.KillAll:
                var need = SwarmNeeded();
                return need > 0 ? _swarmKills >= need : e is Tick && NoneToShoot(c => c.Role == "swarm");
            case CheckKind.SafeZone: return e is EnteredSafe;
            case CheckKind.Green: return e is PickedGreen;
            case CheckKind.PublicChat: return e is SaidPublic;
            case CheckKind.ShipChange: return e is ChangedShip;
            case CheckKind.Flag: return e is GotFlag;
            case CheckKind.BallGoal: return e is ScoredGoal;
            case CheckKind.EnergyBelow:
                if (e is EnergyRead en)
                {
                    _energySeen = true;
                    return en.Max > 0 && (long)en.Energy * 100 < (long)c.Count * en.Max;
                }
                return e is Tick && (c.OrAfterSeconds > 0
                    ? elapsed >= TimeSpan.FromSeconds(c.OrAfterSeconds)
                    : !_energySeen && elapsed >= NoEnergyFallback);
            default: return false;
        }
    }

    private static bool Within(Moved m, TutorialCheck c) =>
        (long)(m.TileX - c.X) * (m.TileX - c.X) + (long)(m.TileY - c.Y) * (m.TileY - c.Y) <= (long)c.Radius * c.Radius;

    /// <summary>
    /// A FlagHome step's waypoint: home (the step's own) with the flag; else the flag where it lies, as the
    /// <see cref="FlagSpot"/> spot (with its map marker) when it lies there or nothing better is known, or as a bare tile
    /// (the arrow and hint only: no marker stands there).
    /// </summary>
    private SetWaypoint FlagHomeWaypoint(TutorialStep step)
    {
        if (!_flagHeld && _flagAt is { } lies && !(script.Spots.TryGetValue(FlagSpot, out var spawn) && spawn == lies))
            return new SetWaypoint(null, lies);
        var spot = _flagHeld || !script.Spots.ContainsKey(FlagSpot) ? step.Waypoint : FlagSpot;
        return spot is not null && script.Spots.TryGetValue(spot, out var at) ? new SetWaypoint(spot, at) : new SetWaypoint(null, null);
    }

    private int SwarmNeeded()
    {
        var swarm = Flying(placedOnly: true).Count(c => c.Role == "swarm");
        return lean ? Math.Min(1, swarm) : swarm;
    }

    /// <summary>The script has the step fly bots of this kind, but none of them was placed.</summary>
    private bool NoneToShoot(Func<CastLine, bool> kind) =>
        Flying(placedOnly: false).Any(kind) && !Flying(placedOnly: true).Any(kind);

    /// <summary>The current step's bots that are in the game (not spectating): as the script has them, or only those placed.</summary>
    private IEnumerable<CastLine> Flying(bool placedOnly)
    {
        var step = script.Steps[StepIndex];
        var cast = lean ? step.LeanCast : step.Cast;
        var now = placedOnly && placed is not null ? TutorialCast.ForStep(placed, cast, lean) : cast;
        return now.Where(c => c.Seat == "in");
    }

    // Shortest-way turning between consecutive readings (0-39 wraps); the first reading is only a baseline.
    private void Turn(int rotation)
    {
        if (_lastRotation is int last)
            _turned += Math.Abs(((rotation - last + FullTurn / 2) % FullTurn + FullTurn) % FullTurn - FullTurn / 2);
        _lastRotation = rotation;
    }

    private IReadOnlyList<TutorialEffect> Advance()
    {
        StepIndex++;
        return Enter();
    }

    private IReadOnlyList<TutorialEffect> Enter()
    {
        if (StepIndex >= script.Steps.Count)
        {
            Done = true;
            return [new Finished()];
        }
        _startedAt = clock();
        _nextPrompt = _startedAt + SkipPromptEvery;
        _kills = _turned = 0;
        _lastRotation = null;
        _energySeen = false;
        _flagHeld = false;

        var step = script.Steps[StepIndex];
        // swarm kills count over the act: a killed bot stays out, so later steps of the act can't kill it again
        if (step.Act != _killsAct)
        {
            _killsAct = step.Act;
            _swarmKills = 0;
            _swarmKilled.Clear();
        }
        var fx = new List<TutorialEffect>();
        fx.AddRange(step.Reveal.Select(p => new RevealPart(p)));
        fx.AddRange(step.Grant.Select(g => new Grant(g)));
        fx.Add(step.EngineOff ? new EngineOff() : new EngineOn());
        // the fight is over: its prizes go again (the engines' timed shutdown runs out by itself)
        if (FightEnds(script, StepIndex))
            fx.AddRange(ActGrants(script, StepIndex - 1).Where(Revocable.Contains).GroupBy(g => g, StringComparer.OrdinalIgnoreCase)
                .Select(g => new Revoke(g.Key, g.Count())));
        fx.Add(new SetCast(lean ? step.LeanCast : step.Cast));
        if (step.WarpPlayer is { } to) fx.Add(new Warp(to));
        fx.Add(new ShowObjective(step.Objective, TutorialLvz.ObjectiveIndex(script, StepIndex)));
        fx.Add(step.Check.Kind == CheckKind.FlagHome ? FlagHomeWaypoint(step)
            : step.Waypoint is { } spot && script.Spots.TryGetValue(spot, out var at) ? new SetWaypoint(spot, at) : new SetWaypoint(null, null));
        if (step.Point is { } part) fx.Add(new PointAt(part));
        fx.AddRange(step.Lines.Select(l => new Say(l, StepIndex + 1, script.Steps.Count)));
        if (step.BotSay is { } said) fx.Add(new BotSays(said));
        if (step.CountdownSeconds > 0) fx.Add(new Countdown(step.CountdownSeconds));
        return fx;
    }
}
