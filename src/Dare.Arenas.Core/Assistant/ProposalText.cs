namespace Dare.Arenas.Core.Assistant;

/// <summary>
/// How the assistant writes changes in chat and in the arena log. Ship settings with the same before
/// and after on several ships are one line ("BombBounceCount 0 -> 2 (all 8 ships)").
/// </summary>
public static class ProposalText
{
    public const int LineChars = 200;
    public const int LinesPerReply = 14;

    private sealed record Group(string Name, string? Old, string New, string? Why, string? Ships);

    private static List<Group> Groups(IEnumerable<(string Section, string Key, string? Old, string New, string? Why)> changes)
    {
        var groups = new List<Group>();
        var shipRows = new List<(string Section, string Key, string? Old, string New, string? Why)>();
        foreach (var c in changes)
        {
            if (AssistantCatalogue.IsShip(c.Section)) shipRows.Add(c);
            else groups.Add(new Group($"{c.Section}:{c.Key}", c.Old, c.New, c.Why, null));
        }
        foreach (var g in shipRows.GroupBy(c => (Key: c.Key.ToLowerInvariant(), Old: Norm(c.Old), New: c.New)))
        {
            var ships = g.Select(c => c.Section).ToList();
            var first = g.First();
            if (ships.Count == 1)
            {
                groups.Add(new Group($"{first.Section}:{first.Key}", first.Old, first.New, first.Why, null));
                continue;
            }
            var which = ships.Count == AssistantCatalogue.Ships.Count
                ? $"all {ships.Count} ships"
                : string.Join(", ", AssistantCatalogue.Ships.Where(s => ships.Contains(s, StringComparer.OrdinalIgnoreCase)));
            groups.Add(new Group(first.Key, first.Old, first.New, first.Why, which));
        }
        return groups;
    }

    private static string Norm(string? v) => (v ?? "").Trim();

    public static string Show(string? value) => value is null ? "(unset)" : value.Length == 0 ? "(off)" : value;

    /// <summary>A proposal's lines: name, before, after, which ships, and why.</summary>
    public static List<string> Lines(IEnumerable<AcceptedChange> changes) =>
        Groups(changes.Select(c => (c.Section, c.Key, c.Old, c.New, (string?)c.Why)))
            .Select(g =>
            {
                var line = $"  {g.Name}  {Show(g.Old)} -> {Show(g.New)}";
                if (g.Ships is not null) line += $"  ({g.Ships})";
                if (!string.IsNullOrWhiteSpace(g.Why)) line += $"  {g.Why}";
                return line;
            })
            .ToList();

    /// <summary>For the arena log: "BombBounceCount 0->2 on 8 ships, Misc:WarpRadiusLimit 1->2", cut to <paramref name="max"/>.</summary>
    public static string Summary(IEnumerable<UndoChange> changes, int max = 160)
    {
        var parts = Groups(changes.Select(c => (c.Section, c.Key, c.Old, c.New, (string?)null)))
            .Select(g => $"{g.Name} {Show(g.Old)}->{Show(g.New)}"
                + (g.Ships is null ? "" : g.Ships.StartsWith("all ", StringComparison.Ordinal) ? $" on {g.Ships[4..]}" : $" on {g.Ships}"))
            .ToList();
        var text = string.Join(", ", parts);
        return text.Length <= max ? text : text[..(max - 3)].TrimEnd(' ', ',') + "...";
    }

    /// <summary>Splits each line to at most <see cref="LineChars"/> characters, at a space where it can.</summary>
    public static List<string> Wrap(IEnumerable<string> lines)
    {
        var result = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            while (line.Length > LineChars)
            {
                var cut = line.LastIndexOf(' ', LineChars);
                if (cut <= LineChars / 2) cut = LineChars;
                result.Add(line[..cut].TrimEnd());
                line = "  " + line[cut..].TrimStart();
            }
            if (line.Length > 0) result.Add(line);
        }
        return result;
    }

    /// <summary>
    /// The lines to send now (at most <see cref="LinesPerReply"/>, the last saying how many are left)
    /// and the rest, for <c>more</c>.
    /// </summary>
    public static (List<string> Now, List<string> Later) Page(IReadOnlyList<string> lines)
    {
        if (lines.Count <= LinesPerReply) return (lines.ToList(), []);
        var now = lines.Take(LinesPerReply - 1).ToList();
        var rest = lines.Skip(LinesPerReply - 1).ToList();
        now.Add($"...and {rest.Count} more lines: reply more");
        return (now, rest);
    }
}
