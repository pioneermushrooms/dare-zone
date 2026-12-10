using System.Text.RegularExpressions;

namespace Dare.Arenas.Core;

/// <summary>A team's base for capture the flag: a Base label ("label") or a region whose name names the team ("region").</summary>
public sealed record CtfBase(string Name, string From, int X, int Y, int W, int H);

/// <summary>A team's flag spot: a Flag spot label ("label") or one of the map's flag tiles ("tile").</summary>
public sealed record CtfSpot(int X, int Y, string From, string? Label);

public sealed record CtfTeam(short Team, CtfBase? Base, CtfSpot? Spot);

/// <summary>Where capture the flag's bases and flag spots are on a map; Flags is the map's flag tile count.</summary>
public sealed record CtfPlan(IReadOnlyList<CtfTeam> Teams, int Flags)
{
    public bool Complete => Teams.All(t => t.Base is not null && t.Spot is not null);
}

/// <summary>
/// Capture the flag on a map: its Game labels, or a classic map's own flags and team regions. Kept in step with
/// ctfLayout in the wizard's gamemode-rules.js (tests/ctf-layout-vectors.json runs through both). A team's base is its
/// Base label, else a region whose name clearly names it (Red Base, Team0, Base A…); its flag spot is its Flag spot
/// label, else a flag spot label with no team or (when there are none) a flag tile, given to the base it lies in or
/// the nearest one. With no bases, two teams split the flags by side (the first side Red's).
/// </summary>
public static partial class CtfLayout
{
    private const int N = 1024;
    private static readonly string[] TeamWords = ["red", "blue", "green", "yellow"];

    [GeneratedRegex(@"(?:^|[^a-z])(?:team|freq|base|side)[\s_-]*([0-9])(?![0-9])")] private static partial Regex Numbered();
    [GeneratedRegex(@"(?:^|[^a-z])(?:team|base|side)[\s_-]*([a-d])(?![a-z0-9])")] private static partial Regex Lettered();
    [GeneratedRegex(@"^(?:red|blue|green|yellow|(?:team|freq|base|side)[\s_-]*[0-9a-d])$")] private static partial Regex Bare();
    [GeneratedRegex("base|flag|home|goal|cap")] private static partial Regex BaseWords();
    [GeneratedRegex("spawn|start|safe|warp")] private static partial Regex NotBaseWords();

    /// <summary>The team a region's name names (Red, Team0, Freq 1, Base A…), or -1. oneBased: numbers count from 1.</summary>
    public static int TeamOfName(string? name, bool oneBased)
    {
        var s = (name ?? "").Trim().ToLowerInvariant();
        for (var t = 0; t < TeamWords.Length; t++)
            if (Regex.IsMatch(s, $"(?:^|[^a-z]){TeamWords[t]}(?:[^a-z]|$)")) return t;
        var m = Numbered().Match(s);
        if (m.Success) return (m.Groups[1].Value[0] - '0') - (oneBased ? 1 : 0);
        m = Lettered().Match(s);
        return m.Success ? m.Groups[1].Value[0] - 'a' : -1;
    }

    /// <summary>Whether a region with this name (and the eLVL base flag) is clearly a team's base, not a spawn or a zone.</summary>
    public static bool BaseLike(string? name, bool isBase)
    {
        var s = (name ?? "").Trim().ToLowerInvariant();
        if (isBase || Bare().IsMatch(s)) return true;
        return BaseWords().IsMatch(s) && !NotBaseWords().IsMatch(s);
    }

    private static (int X, int Y, int W, int H) Box(IReadOnlySet<int> tiles)
    {
        int x0 = N, y0 = N, x1 = -1, y1 = -1;
        foreach (var v in tiles)
        {
            int x = v % N, y = v / N;
            if (x < x0) x0 = x; if (y < y0) y0 = y; if (x > x1) x1 = x; if (y > y1) y1 = y;
        }
        return x1 < 0 ? (0, 0, 1, 1) : (x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    private static (double X, double Y) Centre(CtfBase b) => (b.X + (b.W - 1) / 2.0, b.Y + (b.H - 1) / 2.0);

    private sealed class Cand(int x, int y, string from, string? label)
    {
        public int X = x, Y = y, Team = -1;
        public string From = from;
        public string? Label = label;
    }

    public static CtfPlan Resolve(int teams, MapContents map)
    {
        var foreign = map.Regions.Where(r => r.Label is null).ToList();
        var numbers = foreign.Select(r => Numbered().Match((r.Name ?? "").ToLowerInvariant())).Where(m => m.Success)
            .Select(m => m.Groups[1].Value[0] - '0').ToList();
        var oneBased = numbers.Count > 0 && !numbers.Contains(0);
        var bases = new CtfBase?[teams];
        var baseTiles = new IReadOnlySet<int>?[teams];
        var spots = new CtfSpot?[teams];
        for (var t = 0; t < teams; t++)
        {
            var labelled = map.Regions.FirstOrDefault(r => r.Label is { Kind: "base" } l && l.Team == t);
            if (labelled is not null)
            {
                var (x, y, w, h) = Box(labelled.Tiles);
                bases[t] = new CtfBase(labelled.Name, "label", x, y, w, h);
            }
            else if (map.Labels.FirstOrDefault(l => l.Kind == "base" && l.Team == t) is { } bare)
                bases[t] = new CtfBase(bare.Name, "label", 0, 0, 1, 1);
            else
            {
                var region = foreign.Where(r => TeamOfName(r.Name, oneBased) == t && BaseLike(r.Name, r.IsBase))
                    .OrderBy(r => r.IsBase ? 0 : 1).FirstOrDefault(); // stable: the first of equals
                if (region is not null)
                {
                    var (x, y, w, h) = Box(region.Tiles);
                    bases[t] = new CtfBase(region.Name, "region", x, y, w, h);
                    baseTiles[t] = region.Tiles;
                }
            }
            if (map.Labels.FirstOrDefault(l => l.Kind == "flagspot" && l.Team == t) is { } spot)
                spots[t] = new CtfSpot(spot.X, spot.Y, "label", spot.Name);
        }

        // The flags no label gives a team: flag spot labels with no team, else the map's flag tiles.
        var loose = map.Labels.Where(l => l.Kind == "flagspot" && !(l.Team is { } lt && lt >= 0 && lt < teams)).ToList();
        var cands = loose.Count > 0
            ? loose.Select(l => new Cand(l.X, l.Y, "label", l.Name)).ToList()
            : map.FlagTiles.Select(f => new Cand(f.X, f.Y, "tile", null)).ToList();
        var withBase = Enumerable.Range(0, teams).Where(t => bases[t] is not null).ToList();
        if (withBase.Count > 0)
            foreach (var c in cands)
            {
                var inside = withBase.Where(t => baseTiles[t] is { } tiles
                    ? tiles.Contains(c.Y * N + c.X)
                    : c.X >= bases[t]!.X && c.X < bases[t]!.X + bases[t]!.W && c.Y >= bases[t]!.Y && c.Y < bases[t]!.Y + bases[t]!.H).ToList();
                if (inside.Count > 0) { c.Team = inside[0]; continue; }
                var bd = double.MaxValue;
                foreach (var t in withBase)
                {
                    var (cx, cy) = Centre(bases[t]!);
                    var d = (c.X - cx) * (c.X - cx) + (c.Y - cy) * (c.Y - cy);
                    if (d < bd) { bd = d; c.Team = t; }
                }
            }
        else if (teams == 2 && cands.Count >= 2)
        {
            var byX = cands.Max(c => c.X) - cands.Min(c => c.X) >= cands.Max(c => c.Y) - cands.Min(c => c.Y);
            var sorted = cands.OrderBy(c => byX ? c.X : c.Y).ThenBy(c => c.X).ThenBy(c => c.Y).ToList();
            for (var i = 0; i < sorted.Count; i++) sorted[i].Team = i < sorted.Count / 2.0 ? 0 : 1;
        }
        for (var t = 0; t < teams; t++)
        {
            if (spots[t] is not null) continue;
            var mine = cands.Where(c => c.Team == t).ToList();
            if (mine.Count == 0) continue;
            if (bases[t] is { } b)
            {
                var (cx, cy) = Centre(b);
                mine = mine.OrderBy(c => (c.X - cx) * (c.X - cx) + (c.Y - cy) * (c.Y - cy)).ToList();
            }
            spots[t] = new CtfSpot(mine[0].X, mine[0].Y, mine[0].From, mine[0].Label);
        }
        return new CtfPlan(Enumerable.Range(0, teams).Select(t => new CtfTeam((short)t, bases[t], spots[t])).ToList(), map.FlagTiles.Count);
    }

    /// <summary>What the server's rules run on: the map's labels plus a base label for each team whose base is one of
    /// the map's own regions (captures find it by name, as a labelled one), and each team's flag spot.</summary>
    public static (IReadOnlyList<MapLabel> Labels, IReadOnlyDictionary<short, (int X, int Y)> Spots) Apply(CtfPlan plan, IReadOnlyList<MapLabel> labels)
    {
        var derived = plan.Teams.Where(o => o.Base is { From: "region" }).Select(o => new MapLabel(o.Base!.Name, "base", o.Team, null, -1, -1));
        var spots = new Dictionary<short, (int, int)>();
        foreach (var o in plan.Teams)
            if (o.Spot is { } spot && spot.X >= 0 && spot.Y >= 0) spots[o.Team] = (spot.X, spot.Y);
        return ([.. labels, .. derived], spots);
    }

    private static string Plural(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    /// <summary>What the map has and what capture the flag still needs, as the wizard says it ("Your map has 2 flags but
    /// no labelled bases. Capture the flag needs a base for Red, a base for Blue."), or null when it has it all.</summary>
    public static string? Missing(CtfPlan plan)
    {
        var missing = new List<string>();
        foreach (var o in plan.Teams)
        {
            var need = new List<string>();
            if (o.Base is null) need.Add("a base");
            if (o.Spot is null) need.Add("a flag spot");
            if (need.Count > 0) missing.Add($"{string.Join(" and ", need)} for {MapLabels.TeamName(o.Team)}");
        }
        if (missing.Count == 0) return null;
        var flags = plan.Flags > 0 ? Plural(plan.Flags, "flag", "flags") : "no flags";
        var named = plan.Teams.Where(o => o.Base is not null).Select(o => $"a base for {MapLabels.TeamName(o.Team)}").ToList();
        var found = named.Count == 0
            ? $"Your map has {flags} {(plan.Flags > 0 ? "but" : "and")} no labelled bases."
            : $"Your map has {flags} and {string.Join(" and ", named)}.";
        return $"{found} Capture the flag needs {string.Join(", ", missing)}.";
    }
}
