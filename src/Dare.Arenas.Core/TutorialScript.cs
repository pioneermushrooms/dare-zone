using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dare.Arenas.Core;

public enum HudPart { Radar, Energy, StatBox, Items, Chat }

public enum CheckKind { None, Rotate, Reach, Weapon, Kills, KillAll, SafeZone, Green, PublicChat, ShipChange, Flag, BallGoal, EnergyBelow, FlagHome }

/// <summary>
/// What the server watches for before a step moves on. <see cref="Weapon"/> is bullet|bomb|mine|repel; Reach is in tiles,
/// round X/Y, which the parser fills from <see cref="Spot"/> (JSON <c>"spot": "base"</c>, a name in the script's
/// <c>spots</c>) when the check names one. EnergyBelow: the player's energy under <see cref="Count"/> percent of their
/// maximum, or <see cref="OrAfterSeconds"/> into the step, whichever comes first. FlagHome: reach the spot (as Reach)
/// while carrying the flag; until the flag is carried the step wants it picked up (<see cref="TutorialRun"/>).
/// </summary>
public sealed record TutorialCheck(CheckKind Kind, int X = 0, int Y = 0, int Radius = 0, string? Weapon = null, int Count = 0, int OrAfterSeconds = 0,
    string? Spot = null);

/// <summary>A map tile, 0-1023 each way.</summary>
public readonly record struct TileSpot(int X, int Y);

/// <summary>
/// A bot the step needs. Role target|swarm|teammate, Seat in|spec, Script is oss-bot script lines. <see cref="At"/>, when
/// set, is where the zone warps the bot as it takes its seat (JSON <c>"at": "x y"</c>): bots spawn in the enemy base and
/// can't path round walls.
/// </summary>
public sealed record CastLine(string Role, string Seat, string Script)
{
    public TileSpot? At { get; init; }
}

/// <summary>A line a cast bot says in public chat: as a step starts (JSON <c>"botSay"</c>) or as the player completes it
/// (<c>"botReply"</c>), both <c>{"role": "teammate", "text": "..."}</c>.</summary>
public sealed record BotLine(string Role, string Text);

/// <summary>
/// One mentor line. <see cref="Index"/> is global in file order (steps, then prompts) and is the LVZ
/// object id offset (5000 + Index). <see cref="Id"/> is set only for prompts, a stable name the plugin looks them up by.
/// </summary>
public sealed record TutorialLine(int Index, string Text, string? Id = null);

public sealed record TutorialStep(
    string Id, int Act, IReadOnlyList<TutorialLine> Lines, IReadOnlyList<HudPart> Reveal, IReadOnlyList<string> Grant,
    bool EngineOff, TutorialCheck Check, int PauseSeconds, IReadOnlyList<CastLine> Cast, IReadOnlyList<CastLine> LeanCast)
{
    /// <summary>Where the player is warped as the step starts (JSON <c>"warpPlayer": "x y"</c>), so the step's bots can reach them.</summary>
    public TileSpot? WarpPlayer { get; init; }

    /// <summary>The objective tracker's text while the step runs (JSON <c>"objective"</c>), with <c>{action}</c> placeholders; null for none.</summary>
    public string? Objective { get; init; }

    /// <summary>The spot the waypoint marks while the step runs (JSON <c>"waypoint"</c>, a name in <see cref="TutorialScript.Spots"/>).</summary>
    public string? Waypoint { get; init; }

    /// <summary>The HUD part an arrow points at while the step runs (JSON <c>"point"</c>).</summary>
    public HudPart? Point { get; init; }

    /// <summary>Where the player is warped when they skip the step (JSON <c>"warpOnSkip": "x y"</c>), so the next step finds them where it expects.</summary>
    public TileSpot? WarpOnSkip { get; init; }

    /// <summary>What one of the step's cast bots says as the step starts (JSON <c>"botSay"</c>).</summary>
    public BotLine? BotSay { get; init; }

    /// <summary>
    /// What one of the step's cast bots says when the player completes the step's check (JSON <c>"botReply"</c>, the
    /// same shape as <c>"botSay"</c>): the teammate answering the player's hi. Not said when the step is skipped.
    /// </summary>
    public BotLine? BotReply { get; init; }

    /// <summary>A countdown shown as the step starts, in seconds (JSON <c>"countdownSeconds"</c>); 0 for none.</summary>
    public int CountdownSeconds { get; init; }
}

/// <summary>
/// The in-game tutorial script (<c>tutorial/script.json</c>): steps, mentor lines, reveals, grants, checks and
/// bot casts. <see cref="Prompts"/> are the lines shown outside the step flow (skip popup, "try the tutorial", ending pointer,
/// death). <see cref="Spots"/> are the map's named places (JSON <c>"spots": {"base": "x y"}</c>) that waypoints and
/// Reach checks name.
/// </summary>
public sealed partial record TutorialScript(
    string MentorName, IReadOnlyDictionary<string, string> ContinuumKeys, IReadOnlyList<TutorialStep> Steps, IReadOnlyList<TutorialLine> Prompts)
{
    private static readonly string[] Weapons = ["bullet", "bomb", "mine", "repel"];
    private static readonly string[] Roles = ["target", "swarm", "teammate"];

    public IReadOnlyDictionary<string, TileSpot> Spots { get; init; } = new Dictionary<string, TileSpot>();

    /// <summary>
    /// The acts' titles (JSON <c>"acts": {"1": "CONTROLS"}</c>), shown over the browser tutorial's step dots. Optional;
    /// each key is an act some step has, each title plain ASCII of at most <see cref="MaxActTitle"/> characters.
    /// </summary>
    public IReadOnlyDictionary<int, string> Acts { get; init; } = new Dictionary<int, string>();

    public const int MaxActTitle = 24;

    /// <summary>
    /// The enemy base's door, as the corners of the tiles the zone bricks over (JSON <c>"doorWall": {"from": "x y",
    /// "to": "x y"}</c>): while the fight has the engines off, enemy-freq bricks fill it so the player can't drift
    /// out. One brick a row, so the two corners share no row or share it all (rows from.Y to to.Y, columns from.X to to.X).
    /// </summary>
    public (TileSpot From, TileSpot To)? DoorWall { get; init; }

    public IEnumerable<TutorialLine> AllLines() => Steps.SelectMany(s => s.Lines).Concat(Prompts);

    /// <summary>Replaces <c>{action}</c> with the Continuum key name; unknown placeholders stay as written.</summary>
    public static string ForContinuum(string text, IReadOnlyDictionary<string, string> keys) =>
        Placeholder().Replace(text, m => keys.TryGetValue(m.Groups[1].Value, out var k) ? k : m.Value);

    public static TutorialScript Parse(string json)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(json).RootElement; }
        catch (JsonException ex) { throw new FormatException($"tutorial script: {ex.Message}", ex); }

        var mentor = Text(root, "mentor", "script");
        var keys = new Dictionary<string, string>();
        if (root.TryGetProperty("continuumKeys", out var k) && k.ValueKind == JsonValueKind.Object)
            foreach (var p in k.EnumerateObject())
                keys[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : throw Bad("continuumKeys", $"'{p.Name}' must be text");

        var spots = new Dictionary<string, TileSpot>();
        if (root.TryGetProperty("spots", out var sp) && sp.ValueKind == JsonValueKind.Object)
            foreach (var p in sp.EnumerateObject())
                spots[string.IsNullOrWhiteSpace(p.Name) ? throw Bad("spots", "empty spot name") : p.Name] = Spot(sp, p.Name, "spots")!.Value;

        (TileSpot, TileSpot)? doorWall = null;
        if (root.TryGetProperty("doorWall", out var dw))
        {
            if (dw.ValueKind != JsonValueKind.Object) throw Bad("doorWall", "must be {\"from\": \"x y\", \"to\": \"x y\"}");
            var from = Spot(dw, "from", "doorWall") ?? throw Bad("doorWall", "needs from");
            var to = Spot(dw, "to", "doorWall") ?? throw Bad("doorWall", "needs to");
            if (to.X < from.X || to.Y < from.Y || to.X - from.X > 30 || to.Y - from.Y > 3)
                throw Bad("doorWall", "to must be right of and below from, at most 31 tiles wide and 4 rows");
            doorWall = (from, to);
        }

        var index = 0;
        var steps = new List<TutorialStep>();
        foreach (var s in Arr(root, "steps", "script"))
        {
            var id = Text(s, "id", "a step");
            if (steps.Any(x => x.Id == id)) throw Bad(id, "duplicate step id");
            var lines = Arr(s, "lines", id).Select(l => new TutorialLine(index++, LineText(l, id))).ToList();
            if (lines.Count == 0) throw Bad(id, "has no lines");
            var reveal = Opt(s, "reveal").Select(e => Enum(e, id, "reveal", out HudPart h) ? h : throw Bad(id, $"unknown reveal '{e}'")).ToList();
            var grant = Opt(s, "grant").Select(e => string.IsNullOrWhiteSpace(e) ? throw Bad(id, "empty grant") : e).ToList();
            var waypoint = s.TryGetProperty("waypoint", out var wp) ? SpotName(wp, spots, id, "waypoint") : null;
            HudPart? point = s.TryGetProperty("point", out var pt)
                ? Enum(pt.ValueKind == JsonValueKind.String ? pt.GetString()! : "", id, "point", out HudPart ph) ? ph : throw Bad(id, $"unknown point '{pt}'")
                : null;
            var countdown = s.TryGetProperty("countdownSeconds", out _) ? Int(s, "countdownSeconds", id) : 0;
            if (countdown < 0) throw Bad(id, "countdownSeconds must be 0 or more");
            steps.Add(new TutorialStep(id, Int(s, "act", id), lines, reveal, grant,
                s.TryGetProperty("engineOff", out var eo) && eo.ValueKind == JsonValueKind.True,
                Check(s, id, spots), s.TryGetProperty("pauseSeconds", out _) ? Int(s, "pauseSeconds", id) : 0,
                Cast(s, "cast", id), Cast(s, "leanCast", id))
            {
                WarpPlayer = Spot(s, "warpPlayer", id),
                Objective = s.TryGetProperty("objective", out var ob) ? LineText(ob, id, "objective") : null,
                Waypoint = waypoint,
                Point = point,
                WarpOnSkip = Spot(s, "warpOnSkip", id),
                BotSay = BotSay(s, id, "botSay"),
                BotReply = BotSay(s, id, "botReply"),
                CountdownSeconds = countdown,
            });
        }

        var prompts = new List<TutorialLine>();
        foreach (var p in root.TryGetProperty("prompts", out var pa) && pa.ValueKind == JsonValueKind.Array ? pa.EnumerateArray() : [])
        {
            var pid = Text(p, "id", "a prompt");
            if (prompts.Any(x => x.Id == pid)) throw Bad(pid, "duplicate prompt id");
            prompts.Add(new TutorialLine(index++, LineText(p.TryGetProperty("text", out var t) ? t : default, pid), pid));
        }
        return new TutorialScript(mentor, keys, steps, prompts) { Spots = spots, Acts = ActTitles(root, steps), DoorWall = doorWall };
    }

    private static Dictionary<int, string> ActTitles(JsonElement root, List<TutorialStep> steps)
    {
        var acts = new Dictionary<int, string>();
        if (!root.TryGetProperty("acts", out var a)) return acts;
        if (a.ValueKind != JsonValueKind.Object) throw Bad("acts", "must be an object of act number to title");
        foreach (var p in a.EnumerateObject())
        {
            if (!int.TryParse(p.Name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var act) ||
                !steps.Any(s => s.Act == act))
                throw Bad("acts", $"'{p.Name}' is not an act of the steps");
            var title = LineText(p.Value, "acts", $"act {act}'s title");
            if (title.Length > MaxActTitle) throw Bad("acts", $"act {act}'s title is longer than {MaxActTitle} characters");
            acts[act] = title;
        }
        return acts;
    }

    private static string SpotName(JsonElement e, IReadOnlyDictionary<string, TileSpot> spots, string id, string what)
    {
        var name = e.ValueKind == JsonValueKind.String ? e.GetString()! : "";
        return spots.ContainsKey(name) ? name : throw Bad(id, $"{what} '{name}' is not a spot");
    }

    private static BotLine? BotSay(JsonElement s, string id, string key)
    {
        if (!s.TryGetProperty(key, out var b)) return null;
        string? Field(string n) => b.ValueKind == JsonValueKind.Object && b.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var (role, text) = (Field("role"), Field("text"));
        if (string.IsNullOrWhiteSpace(role) || string.IsNullOrWhiteSpace(text)) throw Bad(id, $"{key} needs role and text");
        if (!Roles.Contains(role)) throw Bad(id, $"unknown {key} role '{role}'");
        return new BotLine(role, LineText(b.GetProperty("text"), id, $"{key} text"));
    }

    private static TutorialCheck Check(JsonElement s, string id, IReadOnlyDictionary<string, TileSpot> spots)
    {
        if (!s.TryGetProperty("check", out var c) || c.ValueKind != JsonValueKind.Object) throw Bad(id, "missing check");
        var kind = Enum(Text(c, "kind", id), id, "check", out CheckKind ck) ? ck : throw Bad(id, $"unknown check '{Text(c, "kind", id)}'");
        string? weapon = c.TryGetProperty("weapon", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null;
        if (kind == CheckKind.Weapon && !Weapons.Contains(weapon)) throw Bad(id, "weapon check needs weapon bullet|bomb|mine|repel");
        int N(string n) => c.TryGetProperty(n, out _) ? Int(c, n, id) : 0;
        var count = N("count");
        if (kind == CheckKind.Kills && count < 1) throw Bad(id, "kills check needs count");
        if (kind == CheckKind.EnergyBelow && count is < 1 or > 99) throw Bad(id, "energybelow check needs count 1-99 (percent)");
        var (x, y, spot) = (N("x"), N("y"), (string?)null);
        if (c.TryGetProperty("spot", out var sp))
        {
            spot = SpotName(sp, spots, id, $"{kind.ToString().ToLowerInvariant()} spot");
            (x, y) = (spots[spot].X, spots[spot].Y);
        }
        if (kind is CheckKind.Reach or CheckKind.FlagHome && N("radius") < 1) throw Bad(id, $"{kind.ToString().ToLowerInvariant()} check needs radius");
        if (kind == CheckKind.FlagHome && spot is null) throw Bad(id, "flaghome check needs spot");
        return new TutorialCheck(kind, x, y, N("radius"), weapon, count, N("orAfterSeconds"), spot);
    }

    private static List<CastLine> Cast(JsonElement s, string name, string id)
    {
        var list = new List<CastLine>();
        if (!s.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Array) return list;
        foreach (var c in a.EnumerateArray())
        {
            var role = Text(c, "role", id);
            if (!Roles.Contains(role)) throw Bad(id, $"unknown cast role '{role}'");
            var seat = Text(c, "seat", id);
            if (seat is not ("in" or "spec")) throw Bad(id, $"unknown cast seat '{seat}'");
            list.Add(new CastLine(role, seat, Text(c, "script", id)) { At = Spot(c, "at", id) });
        }
        return list;
    }

    // An optional "x y" tile, each 0-1023.
    private static TileSpot? Spot(JsonElement e, string name, string id)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        var parts = v.ValueKind == JsonValueKind.String ? v.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        return parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var x) &&
               int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var y) && x is >= 0 and <= 1023 && y is >= 0 and <= 1023
            ? new TileSpot(x, y)
            : throw Bad(id, $"{name} must be \"x y\", tiles 0-1023");
    }

    private static bool Enum<T>(string name, string id, string what, out T value) where T : struct, System.Enum
    {
        value = default;
        return !int.TryParse(name, out _) && System.Enum.TryParse(name, true, out value) && System.Enum.IsDefined(value);
    }

    private static IEnumerable<string> Opt(JsonElement s, string name) =>
        s.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : "")
            : [];

    private static IEnumerable<JsonElement> Arr(JsonElement e, string name, string where) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray()
            : throw Bad(where, $"missing '{name}' array");

    private static string Text(JsonElement e, string name, string where) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!
            : throw Bad(where, $"missing {name}");

    private static int Int(JsonElement e, string name, string where) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : throw Bad(where, $"{name} must be a number");

    // Chat is single-byte text; a line is one speech bubble.
    private static string LineText(JsonElement l, string where, string what = "line") =>
        l.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(l.GetString()) && l.GetString()!.All(c => c is >= ' ' and <= '~')
            ? l.GetString()!
            : throw Bad(where, $"{what} must be non-empty plain ASCII text");

    private static FormatException Bad(string where, string why) => new($"tutorial script: '{where}' {why}");

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Placeholder();
}
