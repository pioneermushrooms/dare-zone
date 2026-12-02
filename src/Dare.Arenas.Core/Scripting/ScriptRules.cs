namespace Dare.Arenas.Core.Scripting;

public enum ScriptProblem { None, Invalid, Unknown, Public }

/// <summary>The arena a script request means: its name (a draft "#name" or a private arena's name), or why not.</summary>
public readonly record struct ScriptTarget(string? Name, ScriptProblem Problem);

/// <summary>Where scripts run, which arena a request means, and when a wipe needs a typed confirmation. Pure.</summary>
public static class ScriptRules
{
    public const string PublicRefusal = "Scripts run in drafts and private arenas only (make the arena private to test a script).";

    /// <summary>
    /// A script runs in a draft the store knows and in a private arena, never in a public one. (A "#name" arena nobody owns is not a
    /// draft; a private arena has one copy of saved data, with no draft/live split.)
    /// </summary>
    public static bool MayRun(bool isDraft, bool draftKnown, bool isPrivate) => isDraft ? draftKnown : isPrivate;

    /// <summary>
    /// Resolves the arena a request names ("foo" or "#foo"). The predicates say what the caller can see (for the web: what the
    /// player owns or co-mods). "#foo" means the draft only; "foo" means the draft "#foo" if there is one, else the arena "foo" if it
    /// is private. The name returned is built from the validated input: callers take the store's spelling from it before touching files.
    /// </summary>
    public static ScriptTarget Resolve(string? raw, Func<string, bool> hasDraft, Func<string, bool> hasArena, Func<string, bool> isPrivate)
    {
        var pub = ScriptRequests.PublicName(raw);
        if (pub is null) return new(null, ScriptProblem.Invalid);
        var draft = DraftRules.DraftOf(pub);
        var draftOnly = DraftRules.IsDraft(raw!.Trim());
        if (hasDraft(draft)) return new(draft, ScriptProblem.None);
        if (draftOnly || !hasArena(pub)) return new(null, ScriptProblem.Unknown);
        return isPrivate(pub) ? new(pub, ScriptProblem.None) : new(null, ScriptProblem.Public);
    }

    /// <summary>
    /// Wiping a draft's saved data needs nothing more; wiping a private arena's (its real data: there is no other copy) needs the
    /// arena's name typed. Null when it may go ahead.
    /// </summary>
    public static string? WipeConfirmProblem(string target, string? confirm)
    {
        if (DraftRules.IsDraft(target)) return null;
        return string.Equals((confirm ?? "").Trim(), target, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"This deletes the real saved data of {target}. Type {target} to confirm (send {{\"arena\", \"confirm\": \"{target}\"}}).";
    }
}
