namespace Dare.Arenas.Core;

/// <summary>
/// The tutorial's hint lines for the Dare client: an arena message to that one player, which a client that sent
/// <c>?tutorialclient</c> recognises by <see cref="Prefix"/> and hides from chat. Mentor text keeps its
/// <c>{action}</c> placeholders (the client puts in the player's own keys). Other clients never get these.
/// </summary>
public static class TutorialHint
{
    public const string Prefix = "~tut~ ";

    /// <summary>A mentor line: <c>~tut~ say &lt;step&gt;/&lt;of&gt; &lt;text&gt;</c>.</summary>
    public static string Say(int step, int of, string text) => $"{Prefix}say {step}/{of} {text}";

    /// <summary>A HUD part is taught now (the Dare client may light it up): <c>~tut~ reveal radar|energy|statbox|items|chat</c>.</summary>
    public static string Reveal(HudPart part) => $"{Prefix}reveal {part.ToString().ToLowerInvariant()}";

    /// <summary>Show the Skip / Leave buttons prominently (the start, and after a minute stuck on a step).</summary>
    public static string PromptSkip() => Prefix + "prompt skip";

    /// <summary>Offer the tutorial to a newcomer who entered another arena first.</summary>
    public static string PromptTry() => Prefix + "prompt try";

    /// <summary>The objective tracker: <c>~tut~ objective &lt;text&gt;</c>, placeholders kept; <c>~tut~ objective</c> (no text) clears it.</summary>
    public static string Objective(string? text) => string.IsNullOrEmpty(text) ? Prefix + "objective" : $"{Prefix}objective {text}";

    /// <summary>The waypoint: <c>~tut~ waypoint &lt;tileX&gt; &lt;tileY&gt;</c>, or <c>~tut~ waypoint none</c>.</summary>
    public static string Waypoint(TileSpot? at) => at is { } t ? $"{Prefix}waypoint {t.X} {t.Y}" : Prefix + "waypoint none";

    /// <summary>Point at a HUD part: <c>~tut~ point radar|energy|statbox|items|chat</c>.</summary>
    public static string Point(HudPart part) => $"{Prefix}point {part.ToString().ToLowerInvariant()}";

    /// <summary>A countdown to leaving: <c>~tut~ countdown &lt;seconds&gt;</c>.</summary>
    public static string Countdown(int seconds) => $"{Prefix}countdown {seconds}";

    /// <summary>A hint client's capability value: it sent <c>?tutorialclient offline</c>, so it can run the offline training.</summary>
    public const byte CapOffline = 1;

    /// <summary>Whether <c>?tutorialclient</c>'s parameters announce offline training (the token <c>offline</c>).</summary>
    public static bool ClientCanTrainOffline(ReadOnlySpan<char> parameters) =>
        parameters.Trim().Equals("offline", StringComparison.OrdinalIgnoreCase);

    /// <summary>The page should run the offline training instead of a zone run (<c>?tutorial</c> from a capable browser client).</summary>
    public static string Offline() => Prefix + "offline";

    /// <summary>The tutorial is over; <c>list</c> when nobody is on, so the client opens the arena list.</summary>
    public static string End(bool showArenaList) => Prefix + (showArenaList ? "end list" : "end none");
}

/// <summary>The tutorial LVZ's object ids (tools/tutorial-lvz/build.js). All are server controlled: they start hidden.</summary>
public static class TutorialLvz
{
    public const short MentorBox = 4100;
    public const short Portrait = 4101;
    public const short PortraitTalking = 4102;
    public const short SkipPopup = 4110;
    public const short TryPopup = 4111;
    public const short Beacon = 4200;
    /// <summary>The spot the beacon (<see cref="Beacon"/>) stands on: it shows only while a step's waypoint is this spot.</summary>
    public const string BeaconSpot = "beacon";
    private const short LineBase = 5000;
    private const short MarkerBase = 4210, ArrowBase = 4300, PointerBase = 4320, CountdownBase = 4400, ObjectiveBase = 6000;
    public const int Markers = 10, Arrows = 16, MaxCountdown = 10;

    /// <summary>Whether the beacon shows during a step: only while the step's waypoint is the beacon (the fly step).</summary>
    public static bool BeaconShown(TutorialStep step) => step.Waypoint == BeaconSpot;

    /// <summary>The image of one mentor line or prompt.</summary>
    public static short Line(TutorialLine line) => (short)(LineBase + line.Index);

    /// <summary>The waypoint's screen arrow for a direction 0-15 (0 N, then every 22.5 degrees clockwise; <see cref="TutorialWaypoint.ArrowFor"/>): 4300-4315.</summary>
    public static short Arrow(int direction) =>
        direction is >= 0 and < Arrows ? (short)(ArrowBase + direction) : throw new ArgumentOutOfRangeException(nameof(direction));

    public static readonly IReadOnlyList<short> AllArrows = Enumerable.Range(0, Arrows).Select(Arrow).ToList();

    /// <summary>The map marker of the script's <paramref name="spotIndex"/>-th spot, in the order of <c>spots</c> in script.json: 4210-4219.</summary>
    public static short Marker(int spotIndex) =>
        spotIndex is >= 0 and < Markers ? (short)(MarkerBase + spotIndex) : throw new ArgumentOutOfRangeException(nameof(spotIndex));

    /// <summary>Every map marker the script has (one per spot, the first ten).</summary>
    public static IReadOnlyList<short> AllMarkers(TutorialScript script) =>
        Enumerable.Range(0, Math.Min(script.Spots.Count, Markers)).Select(Marker).ToList();

    /// <summary>The map marker of a named spot; null when the script has no such spot or it is past the tenth.</summary>
    public static short? MarkerOf(TutorialScript script, string spot)
    {
        var i = script.Spots.Keys.ToList().IndexOf(spot);
        return i is >= 0 and < Markers ? Marker(i) : null;
    }

    /// <summary>The arrow pointing at a HUD part: 4320 + the part (radar, energy, statbox, items, chat).</summary>
    public static short Pointer(HudPart part) => (short)(PointerBase + (int)part);

    public static readonly IReadOnlyList<short> AllPointers = System.Enum.GetValues<HudPart>().Select(Pointer).ToList();

    /// <summary>The image of objective <paramref name="index"/> (<see cref="ObjectiveIndex"/>): 6000 + index.</summary>
    public static short Objective(int index) =>
        index >= 0 ? (short)(ObjectiveBase + index) : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>
    /// The objective index of a step: its place among the steps that have an objective, in step order (the first such
    /// step is 0); null when the step has none.
    /// </summary>
    public static int? ObjectiveIndex(TutorialScript script, int stepIndex)
    {
        if (stepIndex < 0 || stepIndex >= script.Steps.Count || script.Steps[stepIndex].Objective is null) return null;
        return script.Steps.Take(stepIndex).Count(s => s.Objective is not null);
    }

    /// <summary>A countdown digit 0-10: 4400 + n.</summary>
    public static short CountdownDigit(int n) =>
        n is >= 0 and <= MaxCountdown ? (short)(CountdownBase + n) : throw new ArgumentOutOfRangeException(nameof(n));

    public static readonly IReadOnlyList<short> AllCountdownDigits = Enumerable.Range(0, MaxCountdown + 1).Select(CountdownDigit).ToList();
}

/// <summary>Where the waypoint's screen arrow points.</summary>
public static class TutorialWaypoint
{
    /// <summary>Within this many tiles the waypoint is about on screen: no arrow, the map marker shows it.</summary>
    public const int OnScreenTiles = 20;

    /// <summary>
    /// The direction from the player to the target, 0-15 (0 N, then every 22.5 degrees clockwise; y grows southward), or null when
    /// the target is within <see cref="OnScreenTiles"/> (Euclidean).
    /// </summary>
    public static int? ArrowFor(TileSpot player, TileSpot target)
    {
        double dx = target.X - player.X, dy = target.Y - player.Y;
        if (dx * dx + dy * dy <= OnScreenTiles * OnScreenTiles) return null;
        var degrees = Math.Atan2(dx, -dy) * 180 / Math.PI; // 0 north, clockwise
        var step = 360.0 / TutorialLvz.Arrows;
        return ((int)Math.Round(degrees / step) % TutorialLvz.Arrows + TutorialLvz.Arrows) % TutorialLvz.Arrows;
    }
}
