namespace Dare.Arenas.Core.Scripting;

public enum ScriptProblem { None, Invalid, Unknown, Public }

/// <summary>
/// The arena a script request means: its name (a draft "#name" or a private arena's name), or why not. ReadOnly: a public arena
/// asked for with forRead, whose script may be read but never saved, switched or wiped there.
/// </summary>
public readonly record struct ScriptTarget(string? Name, ScriptProblem Problem, bool ReadOnly = false);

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
    /// <param name="forRead">A read (the Script tab showing the arena's game.lua): a public arena resolves to itself, ReadOnly,
    /// instead of being refused. Saving, switching and wiping never pass it.</param>
    public static ScriptTarget Resolve(string? raw, Func<string, bool> hasDraft, Func<string, bool> hasArena, Func<string, bool> isPrivate,
        bool forRead = false)
    {
        var pub = ScriptRequests.PublicName(raw);
        if (pub is null) return new(null, ScriptProblem.Invalid);
        var draft = DraftRules.DraftOf(pub);
        var draftOnly = DraftRules.IsDraft(raw!.Trim());
        if (hasDraft(draft)) return new(draft, ScriptProblem.None);
        if (draftOnly || !hasArena(pub)) return new(null, ScriptProblem.Unknown);
        if (isPrivate(pub)) return new(pub, ScriptProblem.None);
        return forRead ? new(pub, ScriptProblem.None, ReadOnly: true) : new(null, ScriptProblem.Public);
    }

    /// <summary>Resolve for one action: only a read may see a public arena (read-only); saving, switching and wiping are refused there.</summary>
    public static ScriptTarget ResolveFor(ScriptAction action, string? raw, Func<string, bool> hasDraft, Func<string, bool> hasArena,
        Func<string, bool> isPrivate) =>
        Resolve(raw, hasDraft, hasArena, isPrivate, forRead: action == ScriptAction.Read);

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
