namespace Dare.Arenas.Core.Scripting;

public enum ScriptProblem { None, Invalid, Unknown, Public }

/// <summary>
/// The arena a script request means: its name (a draft "#name" or a private arena's name), or why not. ReadOnly: a public arena
/// asked for with forRead, whose script may be read but never saved, switched or wiped there.
/// </summary>
public readonly record struct ScriptTarget(string? Name, ScriptProblem Problem, bool ReadOnly = false);

/// <summary>Where scripts run (drafts, private arenas, and public arenas only as a published copy), which arena a request means, and when a wipe needs a typed confirmation. Pure.</summary>
public static class ScriptRules
{
    /// <summary>Saving, switching or wiping a public arena's script from the web, or a command that can't act on one: it runs only as published (ADR 6).</summary>
    public const string PublicRefusal = "A public arena's script can't be changed here: it runs only as published. Change it in the arena's draft and ?publish, or make the arena private to edit it.";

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

    /// <summary>Resolve for one action: saving is refused in a public arena (it runs only a published copy); reading, switching and deleting data see it (ReadOnly: no saving).</summary>
    public static ScriptTarget ResolveFor(ScriptAction action, string? raw, Func<string, bool> hasDraft, Func<string, bool> hasArena,
        Func<string, bool> isPrivate) =>
        Resolve(raw, hasDraft, hasArena, isPrivate, forRead: action != ScriptAction.Save);

    /// <summary>
    /// Switching a script on in a public arena (the owner turns it on when it's ready, 2026-12-05): when its file is the published
    /// copy it just switches on; otherwise the owner's On publishes the copy the arena has (the same check as ?publish: it compiles)
    /// and runs it. A co-mod can switch on only a published copy. Pin: record the file's hash first.
    /// </summary>
    public static (bool Pin, string? Problem) PublicSwitchOn(string? role, string? publishedHash, string? text, string? compileError)
    {
        if (text is null) return (false, "The script can't be read.");
        if (publishedHash is not null && string.Equals(publishedHash, ScriptHash.Of(text), StringComparison.OrdinalIgnoreCase)) return (false, null);
        if (role != "owner") return (false, "This copy of the script isn't published: only the arena's owner can switch it on (that publishes it).");
        if (compileError is not null) return (false, "Not switched on: it doesn't compile: " + compileError);
        return (true, null);
    }

    /// <summary>
    /// Whether switching on needs the compile check: only when the owner's On would pin a copy that isn't the published one. An
    /// already-published copy (or a refusal) needs none, so the check (a sandbox and a big-stack parse) runs only for a real pin.
    /// </summary>
    public static bool PublicSwitchNeedsCheck(string? role, string? publishedHash, string? text) =>
        text is not null && role == "owner"
        && !(publishedHash is not null && string.Equals(publishedHash, ScriptHash.Of(text), StringComparison.OrdinalIgnoreCase));

    // ---- public scripts (ADR 6, P1) ----------------------------------------------------------------------------

    /// <summary>The script every arena has had so far: game.lua. More scripts per arena (scripts/&lt;name&gt;.lua) come with ADR 6's multi-script part.</summary>
    public const string DefaultScript = "game";

    /// <summary>The file of a script in the arena's folder: "game" is game.lua, any other name scripts/&lt;name&gt;.lua.</summary>
    public static string FileOf(string script) =>
        string.Equals(script, DefaultScript, StringComparison.OrdinalIgnoreCase) ? DraftRules.ScriptFile : $"scripts/{script}.lua";

    /// <summary>The kind of arena from the store's facts. A "#name" nobody owns is None.</summary>
    public static ArenaKind KindOf(bool isDraft, bool draftKnown, bool isPrivate) =>
        isDraft ? (draftKnown ? ArenaKind.Draft : ArenaKind.None) : isPrivate ? ArenaKind.Private : ArenaKind.Public;

    /// <summary>The zone-wide PublicScripts switch: a staff flip made while the zone runs (kept in the store) wins over the config.</summary>
    public static bool PublicScriptsOn(bool config, bool? staff) => staff ?? config;

    /// <summary>
    /// The public run rule: a public arena runs a script only if the zone switch is on, the arena is in no ranked playlist, staff
    /// haven't locked it, its owner's switch is on, it was published, and the file's hash is the one the publish recorded.
    /// </summary>
    public static ScriptBlock PublicRun(PublicRunFacts f)
    {
        if (!f.ZoneOn) return ScriptBlock.ZoneOff;
        if (f.Ranked) return ScriptBlock.Ranked;
        if (f.StaffLock is not null) return ScriptBlock.StaffLocked;
        if (!f.On) return ScriptBlock.SwitchedOff;
        if (f.PublishedHash is null) return ScriptBlock.NotPublished;
        if (!string.Equals(f.PublishedHash, f.FileHash, StringComparison.OrdinalIgnoreCase)) return ScriptBlock.Changed;
        return ScriptBlock.None;
    }

    /// <summary>
    /// Whether a script runs in an arena of this kind. Drafts and private arenas run whatever text their owner saved (only the switch
    /// and the staff lock count there); public arenas apply <see cref="PublicRun"/>. A private arena that goes public therefore keeps
    /// its script only if that exact text was published.
    /// </summary>
    public static RunDecision Decide(ArenaKind kind, PublicRunFacts f)
    {
        var block = kind switch
        {
            ArenaKind.Public => PublicRun(f),
            ArenaKind.Draft or ArenaKind.Private => f.StaffLock is not null ? ScriptBlock.StaffLocked : !f.On ? ScriptBlock.SwitchedOff : ScriptBlock.None,
            _ => ScriptBlock.NotHere,
        };
        return new(block == ScriptBlock.None, block);
    }

    /// <summary>Why the script doesn't run, for its owner (log line and in-game message).</summary>
    public static string BlockText(ScriptBlock block, string script) => block switch
    {
        ScriptBlock.NotHere => "Scripts run in drafts, private arenas and, once published, public arenas.",
        ScriptBlock.ZoneOff => "Scripts in public arenas are switched off zone-wide by staff (PublicScripts).",
        ScriptBlock.Ranked => "This arena is in a ranked playlist: no script runs in a ranked arena, so ratings stay fair.",
        ScriptBlock.StaffLocked => $"Script {script} was switched off by staff.",
        ScriptBlock.SwitchedOff => $"Script {script} is switched off.",
        ScriptBlock.NotPublished => $"Script {script} isn't published, so it doesn't run in this public arena: its owner switches it on to publish it (or ?publish from the draft).",
        ScriptBlock.Changed => $"Script {script} changed since it was published, so it doesn't run in this public arena: its owner switches it on again to publish this copy.",
        _ => $"Script {script} runs.",
    };

    /// <summary>
    /// The Script tab's status for one script, in plain words: why it isn't running (null when it is). Never says scripts run only in
    /// drafts or private arenas: a public arena runs a script its owner switched on (published).
    /// </summary>
    public static string? WhyNotRunning(ArenaKind kind, string script, bool hasFile, bool running, ScriptState state, string? staffLock,
        ScriptBlock publicBlock, string? loadError)
    {
        if (running) return null;
        if (!hasFile) return "Removed: its saved data is kept until it is deleted.";
        if (staffLock is not null) return $"Switched off by staff ({staffLock}): ask them to switch it on.";
        if (kind == ArenaKind.None) return BlockText(ScriptBlock.NotHere, script);
        if (kind == ArenaKind.Public && publicBlock is not (ScriptBlock.None or ScriptBlock.SwitchedOff)) return BlockText(publicBlock, script);
        if (!state.On) return state.OffReason is { Length: > 0 } r ? char.ToUpperInvariant(r[0]) + r[1..] + "." : "Switched off.";
        if (loadError is not null) return "It didn't load: " + loadError;
        return "On: it runs while someone is in the arena.";
    }

    /// <summary>Whether the Script tab's switch shows On: switched on, no staff lock, and in a public arena not waiting to be published.</summary>
    public static bool SwitchShowsOn(ArenaKind kind, ScriptState state, string? staffLock, ScriptBlock publicBlock) =>
        state.On && staffLock is null && !(kind == ArenaKind.Public && publicBlock is ScriptBlock.NotPublished or ScriptBlock.Changed);

    /// <summary>Why a draft's script can't be published (null: it can): it must be on, not staff-locked, and pass the Save compile check.</summary>
    public static string? PublishProblem(ScriptPublishItem item)
    {
        if (item.StaffLock is not null) return $"it was switched off by staff ({item.StaffLock})";
        if (!item.On) return "it is switched off in the draft (switch it on and test it there first)";
        if (item.Text is null) return "it can't be read";
        if (item.CompileError is { } error) return "it doesn't compile: " + error;
        return null;
    }

    /// <summary>
    /// What a publish does with the draft's scripts: each one that passes <see cref="PublishProblem"/> is pinned with its hash; one
    /// that fails keeps the live copy (and its record) as it was; a published script no longer in the draft is removed.
    /// <paramref name="livePublished"/> names the live arena's scripts that have a publish record.
    /// </summary>
    public static ScriptPublishPlan PlanPublish(IReadOnlyList<ScriptPublishItem> draftScripts, IReadOnlyCollection<string> livePublished)
    {
        var record = new List<(string, string)>();
        var keep = new List<string>();
        var refused = new List<string>();
        foreach (var item in draftScripts)
        {
            if (PublishProblem(item) is { } why)
            {
                keep.Add(item.File);
                refused.Add($"Script {item.Name} was not published: {why}. The live arena keeps the copy it had.");
            }
            else record.Add((item.Name, ScriptHash.Of(item.Text!)));
        }
        var remove = livePublished.Where(n => !draftScripts.Any(i => string.Equals(i.Name, n, StringComparison.OrdinalIgnoreCase))).ToList();
        return new(record, keep, remove, refused);
    }

    /// <summary>Deleting more than this, or data of more pilots than <see cref="DeleteTypePilots"/>, needs the name typed even in a draft.</summary>
    public const int DeleteTypeBytes = 4 * 1024, DeleteTypePilots = 10;

    /// <summary>What the owner types to delete a script's data: "&lt;arena&gt;/&lt;script&gt;" (the arena's public name, so it is always part of it).</summary>
    public static string DeleteConfirmText(string arena, string script) => $"{DraftRules.PublicOf(arena)}/{script}";

    /// <summary>
    /// Deleting a script's saved data needs "&lt;arena&gt;/&lt;script&gt;" typed when the data is the only copy (a live or private arena)
    /// or large (over 4 KB or more than 10 pilots). A small draft's data needs only a confirm.
    /// </summary>
    public static bool DeleteNeedsTyping(string arena, long bytes, int pilots) =>
        !DraftRules.IsDraft(arena) || bytes > DeleteTypeBytes || pilots > DeleteTypePilots;

    /// <summary>Null when the delete may go ahead, else what to type (and what goes).</summary>
    public static string? DeleteConfirmProblem(string arena, string script, long bytes, int pilots, string? confirm)
    {
        if (!DeleteNeedsTyping(arena, bytes, pilots)) return null;
        var want = DeleteConfirmText(arena, script);
        var typed = (confirm ?? "").Trim();
        if (string.Equals(typed, want, StringComparison.OrdinalIgnoreCase) || string.Equals(typed, "#" + want, StringComparison.OrdinalIgnoreCase)) return null;
        return $"This deletes the saved data of script {script} in {arena} ({ArenaStore.Kb(bytes)}, {pilots} pilot{(pilots == 1 ? "" : "s")}). Type {want} to confirm.";
    }
}
