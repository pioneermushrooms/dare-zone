using System.Text.RegularExpressions;

namespace Dare.Arenas.Core.Assistant;

/// <summary>
/// Replaces names with <c>[pilot]</c> before a request leaves the server: whole words, case
/// ignored, longest name first. Done here rather than in a provider, so every provider gets it.
/// </summary>
public static class NameScrub
{
    public const string Placeholder = "[pilot]";

    public static string Scrub(string text, IEnumerable<string?> names)
    {
        var list = names
            .Select(n => (n ?? "").Trim())
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(n => n.Length)
            .ToList();
        if (list.Count == 0 || text.Length == 0) return text;
        // "Whole word": no letter, digit or underscore right before or after, so "Nova's" matches and "Novas" doesn't.
        var pattern = @"(?<![\p{L}\p{N}_])(?:" + string.Join("|", list.Select(Regex.Escape)) + @")(?![\p{L}\p{N}_])";
        return Regex.Replace(text, pattern, Placeholder, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }
}
