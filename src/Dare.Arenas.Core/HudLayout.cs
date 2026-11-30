using System.Text.Json;

namespace Dare.Arenas.Core;

/// <summary>
/// Where and how our clients show a HUD item: anchor (one of the 12, as <see cref="TimerDef"/>), offset, style
/// (<see cref="DareHud.Style"/>), colour (null = the item's own; <see cref="TeamColour"/> = the colour of the team it's
/// about). <see cref="HasPlace"/>: hud.json gave a place (a banner without one stays where the client puts it).
/// </summary>
public sealed record HudPlace(bool Show, byte Anchor, short Dx, short Dy, byte Style, uint? Rgba, bool TeamColour)
{
    public bool HasPlace { get; init; }
}

public enum HudMapShow { Round, Score, Bases, Timer }

/// <summary>A timer or board at a map spot: what it mirrors (an owner timer by id, the hold of a base label), and where (map pixels, centre).</summary>
public sealed record HudMapObject(byte HudId, string Id, HudMapShow Show, string? TimerId, string? BaseLabel, ushort X, ushort Y, byte Style, uint? Rgba, bool TeamColour);

/// <summary>
/// An arena's hud.json (arenas/&lt;arena&gt;/hud.json, written by /api/gamemode/hud): places and looks of the built-in
/// items (round, flaghold, score, lives, bases, banner), screen hiding of owner timers ("timer:&lt;id&gt;"), and up to
/// <see cref="MaxMap"/> timers and boards on the map. Missing = today's layout.
/// Spec: docs/superpowers/specs/2026-11-30-game-mode-phase5-hud-design.md.
/// </summary>
public sealed class HudLayout
{
    public const int MaxMap = 16, MaxBases = 4;
    public const byte FirstMapId = 128;
    private const int MaxPixel = 1024 * 16 - 1;

    private sealed record Patch(bool? Show, byte? Anchor, short? Dx, short? Dy, byte? Style, uint? Rgba, bool Team);

    private readonly Dictionary<string, Patch> _items;

    public IReadOnlyList<HudMapObject> Map { get; }

    public static HudLayout Default { get; } = new(new Dictionary<string, Patch>(StringComparer.OrdinalIgnoreCase), []);

    private HudLayout(Dictionary<string, Patch> items, IReadOnlyList<HudMapObject> map) { _items = items; Map = map; }

    /// <summary>The item's place: hud.json's fields over <paramref name="builtIn"/>.</summary>
    public HudPlace Place(string key, HudPlace builtIn)
    {
        if (!_items.TryGetValue(key, out var p)) return builtIn;
        return new HudPlace(p.Show ?? builtIn.Show, p.Anchor ?? builtIn.Anchor, p.Dx ?? builtIn.Dx, p.Dy ?? builtIn.Dy,
            p.Style ?? builtIn.Style, p.Team ? null : p.Rgba ?? builtIn.Rgba, p.Team || (p.Rgba is null && builtIn.TeamColour))
        { HasPlace = builtIn.HasPlace || p.Anchor is not null || p.Dx is not null || p.Dy is not null };
    }

    /// <summary>Whether an owner timer shows on the screen (hud.json can hide it there and keep it on the map).</summary>
    public bool ShowsTimer(string timerId) => !_items.TryGetValue("timer:" + timerId, out var p) || p.Show != false;

    /// <summary>
    /// Reads hud.json. Labels are the arena's map labels; <paramref name="centreOf"/> gives a label's centre in map pixels
    /// (bases and areas have no point of their own). Anything it can't use is left out and named in <paramref name="problems"/>.
    /// </summary>
    public static HudLayout Parse(string? json, IReadOnlyList<MapLabel> labels, Func<string, (int X, int Y)?> centreOf, out IReadOnlyList<string> problems)
    {
        var bad = new List<string>();
        problems = bad;
        if (string.IsNullOrWhiteSpace(json)) return Default;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { bad.Add("hud.json must be an object."); return Default; }
            var items = new Dictionary<string, Patch>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("items", out var its) && its.ValueKind == JsonValueKind.Object)
                foreach (var it in its.EnumerateObject())
                    if (it.Value.ValueKind == JsonValueKind.Object) items[it.Name] = ReadPatch(it.Name, it.Value);
            var map = new List<HudMapObject>();
            if (root.TryGetProperty("map", out var ms) && ms.ValueKind == JsonValueKind.Array)
            {
                var holdBases = labels.Where(l => l.Kind == "base").Take(MaxBases).Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var n = 0;
                foreach (var m in ms.EnumerateArray())
                {
                    n++;
                    if (map.Count == MaxMap) { bad.Add($"At most {MaxMap} timers and boards on the map; the rest are left out."); break; }
                    if (MapObject(m, n, (byte)(FirstMapId + map.Count), labels, holdBases, centreOf, out var why) is { } o) map.Add(o);
                    else bad.Add(why!);
                }
            }
            return new HudLayout(items, map);
        }
        catch (JsonException ex) { bad.Add($"hud.json isn't valid JSON: {ex.Message}"); return Default; }
    }

    private static Patch ReadPatch(string key, JsonElement e)
    {
        var colour = Str(e, "colour") ?? Str(e, "color");
        var team = string.Equals(colour, "team", StringComparison.OrdinalIgnoreCase);
        return new Patch(
            e.TryGetProperty("show", out var s) && s.ValueKind is JsonValueKind.True or JsonValueKind.False ? s.GetBoolean() : null,
            Int(e, "anchor") is { } a ? (byte)Math.Clamp(a, 0, 11) : null,
            Int(e, "dx") is { } dx ? (short)Math.Clamp(dx, -2048, 2047) : null,
            Int(e, "dy") is { } dy ? (short)Math.Clamp(dy, -2048, 2047) : null,
            Int(e, "style") is { } st ? ItemStyle(key, st) : null,
            colour is null || team ? null : HudTimers.Colour(colour),
            team);
    }

    /// <summary>Styles each kind of item can use: texts Plain or Digital, banners Plain/Pop/Strip, timers 0-9.</summary>
    private static byte ItemStyle(string key, int style) => key.ToLowerInvariant() switch
    {
        "score" or "lives" => (byte)Math.Clamp(style, 0, 3),
        "banner" => style is 0 or 1 or >= 10 and <= 13 ? (byte)style : (byte)1,
        _ => (byte)Math.Clamp(style, 0, 9),
    };

    private static HudMapObject? MapObject(JsonElement m, int n, byte hudId, IReadOnlyList<MapLabel> labels, HashSet<string> holdBases,
        Func<string, (int X, int Y)?> centreOf, out string? why)
    {
        why = null;
        if (m.ValueKind != JsonValueKind.Object) { why = $"Map item {n} isn't an object."; return null; }
        var id = Str(m, "id")?.Trim() is { Length: > 0 } i ? i : $"m{n}";
        var show = Str(m, "show")?.Trim() ?? "";
        HudMapShow kind; string? timer = null;
        if (show.StartsWith("timer:", StringComparison.OrdinalIgnoreCase))
        {
            timer = show[6..].Trim();
            if (timer.Length == 0) { why = $"{id}: which timer?"; return null; }
            kind = HudMapShow.Timer;
        }
        else if (!Enum.TryParse(show, ignoreCase: true, out kind) || kind == HudMapShow.Timer || !Enum.IsDefined(kind)) { why = $"{id}: can't show \"{show}\" on the map."; return null; }

        if (!m.TryGetProperty("at", out var at) || at.ValueKind != JsonValueKind.Object) { why = $"{id}: where on the map?"; return null; }
        int x, y; string? baseLabel = null;
        if (Str(at, "label") is { } name)
        {
            var label = labels.FirstOrDefault(l => l.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (label is null) { why = $"{id}: the map has no label called {name}."; return null; }
            if (kind == HudMapShow.Bases)
            {
                if (label.Kind != "base") { why = $"{id}: {label.Name} isn't a base."; return null; }
                if (!holdBases.Contains(label.Name)) { why = $"{id}: only the first {MaxBases} bases are held; {label.Name} isn't one of them."; return null; }
                baseLabel = label.Name;
            }
            if (label.X >= 0 && label.Y >= 0) (x, y) = (label.X * 16 + 8, label.Y * 16 + 8);
            else if (centreOf(label.Name) is { } c) (x, y) = c;
            else { why = $"{id}: can't find where {label.Name} is."; return null; }
        }
        else if (Int(at, "x") is { } px && Int(at, "y") is { } py)
        {
            if (kind == HudMapShow.Bases) { why = $"{id}: a base hold goes over a base label."; return null; }
            (x, y) = (px, py);
        }
        else { why = $"{id}: where on the map?"; return null; }

        var colour = Str(m, "colour") ?? Str(m, "color");
        var team = string.Equals(colour, "team", StringComparison.OrdinalIgnoreCase);
        var style = Int(m, "style") ?? 0;
        style = kind == HudMapShow.Score ? Math.Clamp(style, 0, 3) : Math.Clamp(style, 0, 9);
        return new HudMapObject(hudId, id, kind, timer, baseLabel, (ushort)Math.Clamp(x, 0, MaxPixel), (ushort)Math.Clamp(y, 0, MaxPixel),
            (byte)style, colour is null || team ? null : HudTimers.Colour(colour), team);
    }

    private static string? Str(JsonElement e, string k) =>
        e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string k) =>
        e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
}
