namespace Dare.Arenas.Core.Assistant;

/// <summary>
/// The rule that keeps every assistant change undoable: it never writes a setting that has no value
/// in the arena yet. Putting such a setting back would mean removing it from the arena's own
/// arena.conf so it inherits again, and the vendored config manager can only update or add a key,
/// never remove one (it also keeps the file in memory and saves it on its own timer, so a removal on
/// disk could be overwritten). Writing a default instead would not be an exact restore. So a setting
/// with no value is refused, with how to set it once by hand; after that the assistant can change it.
/// </summary>
public static class AssistantWrites
{
    /// <summary>Why a setting with no value is left out, and how to set it once by hand.</summary>
    public static string NoValueReason(string section, string key, string value) =>
        $"has no value in this arena yet, so I couldn't put it back later. Set it once by hand: ?arenaset {section}:{key} {(value.Length == 0 ? "<value>" : value)}";

    /// <summary>
    /// Reads every setting's current value before anything is written. Null plan and a refusal when any
    /// has no value (nothing may be written then); otherwise each write with the value to put back.
    /// </summary>
    public static (IReadOnlyList<(SettingWrite Write, string Old)>? Plan, string? Refusal) WithOldValues(
        IReadOnlyList<SettingWrite> writes, Func<string, string, string?> current)
    {
        var plan = new List<(SettingWrite, string)>();
        foreach (var w in writes)
        {
            if (current(w.Section, w.Key) is not { } old)
                return (null, $"Nothing changed: {w.Section}:{w.Key} {NoValueReason(w.Section, w.Key, w.Value)}");
            plan.Add((w, old));
        }
        return (plan, null);
    }
}
