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
    public static (ScriptPublishPlan? Plan, string Message) PrivatePublish(string arena, bool isPrivate, ScriptPublishItem? item)
    {
        if (DraftRules.IsDraft(arena)) return (null, "A draft's script is published with ?publish, with the rest of the draft.");
        if (!isPrivate) return (null, "This arena is public: change the script in its draft, then ?publish.");
        if (item is null) return (null, $"{arena} has no game.lua to publish.");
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
}
