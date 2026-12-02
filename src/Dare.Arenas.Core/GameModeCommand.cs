namespace Dare.Arenas.Core;

/// <summary>
/// ?gamemode: shows the arena's game mode to anyone; owners and co-mods list their account's modes and switch to one
/// by number or name. The wording and the picking live here (tested); the plugin applies.
/// Spec: docs/superpowers/specs/2026-11-30-game-mode-phase6-templates-design.md.
/// </summary>
public static class GameModeCommand
{
    public enum Verb { Show, List, Switch }

    public sealed record PickResult(PilotGameMode? Mode, string? Message);

    /// <summary>The longest chat line it sends (arena messages are cut near 250).</summary>
    public const int LineMax = 200;

    public static (Verb Verb, string Arg) Parse(ReadOnlySpan<char> parameters)
    {
        var p = parameters.Trim().ToString();
        if (p.Length == 0) return (Verb.Show, "");
        if (p.Equals("list", StringComparison.OrdinalIgnoreCase)) return (Verb.List, "");
        return (Verb.Switch, p);
    }

    /// <summary>A mode by its number in <paramref name="modes"/> (1-based, as ?gamemode list shows them), its exact name
    /// (any case), or a name only one mode starts with.</summary>
    public static PickResult Pick(IReadOnlyList<PilotGameMode> modes, string arg)
    {
        var a = arg.Trim();
        if (int.TryParse(a, out var n))
            return n >= 1 && n <= modes.Count ? new(modes[n - 1], null) : new(null, $"There's no game mode {n}. ?gamemode list shows yours.");
        var exact = modes.FirstOrDefault(m => m.Name.Equals(a, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return new(exact, null);
        var starts = modes.Where(m => m.Name.StartsWith(a, StringComparison.OrdinalIgnoreCase)).ToList();
        if (starts.Count == 1) return new(starts[0], null);
        if (starts.Count > 1)
            return new(null, Cut("Which one? " + string.Join("  ", starts.Select(m => $"{modes.ToList().IndexOf(m) + 1}. {m.Name}"))));
        return new(null, $"You have no game mode called “{Cut(a, 40)}”. ?gamemode list shows yours.");
    }

    /// <summary>What ?gamemode says: the mode's name and maker, then its summary over at most 3 more lines.</summary>
    public static IReadOnlyList<string> ShowLines(GameModeApplied? rec)
    {
        if (rec is null) return ["This arena has no game mode."];
        var lines = new List<string> { Cut($"Game mode: {rec.Name}" + (rec.MadeBy.Length > 0 ? $" (by {rec.MadeBy})" : "")) };
        lines.AddRange(Wrap(rec.Summary, 3));
        return lines;
    }

    /// <summary>What ?gamemode list says: the account's modes, numbered, over as many lines as it takes.</summary>
    public static IReadOnlyList<string> ListLines(IReadOnlyList<PilotGameMode> modes)
    {
        if (modes.Count == 0) return ["You have no game modes yet. Make one on the site: Arena Editor → Game mode."];
        // whole entries per line, two spaces apart
        var lines = new List<string>();
        var line = "Your game modes:";
        for (var i = 0; i < modes.Count; i++)
        {
            var entry = Cut($"{i + 1}. {modes[i].Name}", LineMax - 20);
            if (line.Length + 2 + entry.Length > LineMax) { lines.Add(line); line = entry; }
            else line += (line.EndsWith(':') ? " " : "  ") + entry;
        }
        lines.Add(line);
        return lines;
    }

    private static string Cut(string s, int max = LineMax) => s.Length <= max ? s : s[..(max - 1)] + "…";

    /// <summary>Words into lines of at most <see cref="LineMax"/>; past <paramref name="maxLines"/> the last ends in "…".</summary>
    private static List<string> Wrap(string text, int maxLines)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var w = Cut(word);
            if (line.Length == 0) line = w;
            else if (line.Length + 1 + w.Length <= LineMax) line += " " + w;
            else { lines.Add(line); line = w; }
        }
        if (line.Length > 0) lines.Add(line);
        if (lines.Count <= maxLines) return lines;
        var kept = lines.Take(maxLines).ToList();
        var last = kept[^1];
        kept[^1] = last.Length < LineMax ? last + "…" : last[..(LineMax - 1)] + "…";
        return kept;
    }
}
