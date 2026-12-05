namespace Dare.Arenas.Core;

/// <summary>
/// Which playlist an arena is rated in, one rule for match ratings (MatchmakingStats) and for scripts (ADR 6: no script in a
/// ranked arena). Pure: the caller passes the lookups.
/// </summary>
public static class RankedArenas
{
    /// <summary>The arena's base name: trailing digits off ("2v2pub3" → "2v2pub"); a name of only digits stays as it is.</summary>
    public static string BaseName(string arena)
    {
        var trimmed = arena.Trim().TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        return trimmed.Length > 0 ? trimmed : arena.Trim();
    }

    /// <summary>
    /// The playlist: staff's ranked_arenas row for the base name (<paramref name="stored"/>), else the match's game type playlist
    /// (<paramref name="typePlaylist"/>, a queued match), else the queue whose arenas have this base name (<paramref name="arenaQueues"/>).
    /// </summary>
    public static string? Playlist(string arena, Func<string, string?> stored, string? typePlaylist, IReadOnlyDictionary<string, string>? arenaQueues)
    {
        var baseName = BaseName(arena);
        return stored(baseName) ?? typePlaylist ?? (arenaQueues is not null && arenaQueues.TryGetValue(baseName, out var q) ? q : null);
    }

    /// <summary>
    /// For scripts: whether the arena counts as ranked. Fails closed: with no store to ask (<paramref name="stored"/> null) or a store
    /// that throws, it is ranked, so a script never runs where ratings could be unfair.
    /// </summary>
    public static bool IsRanked(string arena, Func<string, string?>? stored, IReadOnlyDictionary<string, string>? arenaQueues)
    {
        if (stored is null) return true;
        try { return Playlist(arena, stored, null, arenaQueues) is not null; }
        catch (Exception) { return true; }
    }
}
