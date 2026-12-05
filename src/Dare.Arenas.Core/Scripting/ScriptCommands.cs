namespace Dare.Arenas.Core.Scripting;

/// <summary>What ?publicscripts was asked to do.</summary>
public enum PublicScriptsVerb { Show, On, Off, Config, Usage }

/// <summary>
/// The decisions behind the public-script commands (ADR 6), kept here so they are tested; the plugin only reads the store and
/// carries them out: ?publicscripts, ?script publish (a private arena), and which arena a staff ?script off|on &lt;arena&gt; means.
/// </summary>
public static class ScriptCommands
{
    public const string PublicScriptsUsage = "Usage: ?publicscripts [on | off | config]";

    public static PublicScriptsVerb ParsePublicScripts(string? args) => (args ?? "").Trim().ToLowerInvariant() switch
    {
        "" => PublicScriptsVerb.Show,
        "on" => PublicScriptsVerb.On,
        "off" => PublicScriptsVerb.Off,
        "config" => PublicScriptsVerb.Config,
        _ => PublicScriptsVerb.Usage,
    };

    /// <summary>The staff switch a verb sets: (true, on), (true, off), (true, null: back to the config); (false, _) changes nothing.</summary>
    public static (bool Changes, bool? Switch) PublicScriptsChange(PublicScriptsVerb verb) => verb switch
    {
        PublicScriptsVerb.On => (true, true),
        PublicScriptsVerb.Off => (true, false),
        PublicScriptsVerb.Config => (true, null),
        _ => (false, null),
    };

    /// <summary>The ?publicscripts status line: what is in force, the config value and the staff switch.</summary>
    public static string PublicScriptsStatus(bool config, bool? staff) =>
        $"Scripts in public arenas: {(ScriptRules.PublicScriptsOn(config, staff) ? "ON" : "OFF")} (config PublicScripts = {(config ? 1 : 0)}; "
        + (staff is null ? "no staff switch)." : $"staff switched it {(staff.Value ? "on" : "off")}).");

    /// <summary>
    /// ?script publish in <paramref name="arena"/> (a private arena with no draft, tested in place): the plan to apply, or null with why
    /// not. <paramref name="item"/> is the arena's script as a publish sees it (null: no game.lua).
    /// </summary>
    public static (ScriptPublishPlan? Plan, string Message) PrivatePublish(string arena, bool isPrivate, ScriptPublishItem? item,
        string script = ScriptRules.DefaultScript)
    {
        if (DraftRules.IsDraft(arena)) return (null, "A draft's scripts are published with ?publish, with the rest of the draft.");
        if (!isPrivate) return (null, "This arena is public: change the script in its draft, then ?publish.");
        if (item is null) return (null, $"{arena} has no {ScriptRules.FileOf(script)} to publish.");
        if (ScriptRules.PublishProblem(item) is { } why) return (null, $"Script {item.Name} was not published: {why}.");
        var plan = ScriptRules.PlanPublish([item], []);
        return (plan, $"Script {item.Name} published: it keeps running when {arena} is made public. Change it later and it stops in public until you publish again.");
    }

    /// <summary>
    /// The arena a staff ?script off|on &lt;arena&gt; (or ?scriptinfo &lt;arena&gt;) means: "#foo" is the draft; "foo" is the arena itself when it
    /// is an active public arena (where its published script runs); otherwise what owners' requests resolve to (ScriptRules.Resolve:
    /// the draft "#foo" if there is one, else the private arena).
    /// </summary>
    public static ScriptTarget ResolveForStaff(string? raw, Func<string, bool> hasDraft, Func<string, bool> hasArena, Func<string, bool> isPrivate)
    {
        if (raw is not null && !DraftRules.IsDraft(raw.Trim()) && ScriptRequests.PublicName(raw) is { } pub && hasArena(pub) && !isPrivate(pub))
            return new(pub, ScriptProblem.None);
        return ScriptRules.Resolve(raw, hasDraft, hasArena, isPrivate);
    }

    // ---- several scripts per arena (ADR 6) ----------------------------------------------------------------------

    /// <summary>
    /// Who a ?script on|off with words means. No words: the pilot's own arena, every script. One word that is a script of the arena
    /// the pilot stands in (with a role there): that script. A word naming the pilot's own arena: that arena (then an optional
    /// script). Anything else is staff's ?script on|off &lt;arena&gt; [script].
    /// </summary>
    public static (bool Staff, string? Arena, string? Script) OnOffTarget(IReadOnlyList<string> words, IReadOnlyCollection<string>? scriptsHere,
        Func<string, bool> isOwnArena)
    {
        if (words.Count == 0) return (false, null, null);
        if (scriptsHere is not null && words.Count == 1 && scriptsHere.Contains(words[0], StringComparer.OrdinalIgnoreCase))
            return (false, null, words[0].ToLowerInvariant());
        if (isOwnArena(words[0])) return (false, null, words.Count > 1 ? words[1].ToLowerInvariant() : null);
        return (true, words[0], words.Count > 1 ? words[1].ToLowerInvariant() : null);
    }

    /// <summary>
    /// ?script wipe &lt;script&gt; [confirm] in game: the typed "&lt;arena&gt;/&lt;script&gt;" when the data is the only copy or large, else
    /// "yes" (one confirm). Null when it may go ahead.
    /// </summary>
    public static string? WipeInGameProblem(string arena, string script, long bytes, int pilots, string? confirm)
    {
        var typed = (confirm ?? "").Trim();
        var want = ScriptRules.DeleteConfirmText(arena, script);
        if (ScriptRules.DeleteNeedsTyping(arena, bytes, pilots))
            return ScriptRules.DeleteConfirmProblem(arena, script, bytes, pilots, typed) is { } p ? $"{p} (?script wipe {script} {want})" : null;
        if (typed.Equals("yes", StringComparison.OrdinalIgnoreCase) || ScriptRules.DeleteConfirmProblem(arena, script, long.MaxValue, 0, typed) is null)
            return null;
        return $"This deletes the saved data of script {script} in {arena} ({ArenaStore.Kb(bytes)}, {pilots} pilot{(pilots == 1 ? "" : "s")}). Type ?script wipe {script} yes to go on.";
    }

    public const string ScriptUsage =
        "Usage: ?script | on|off [script] | reload [script] | publish [script] | order <scripts...> | wipe <script> <confirm>";
}
