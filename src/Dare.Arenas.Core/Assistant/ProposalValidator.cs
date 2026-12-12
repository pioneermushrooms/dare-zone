using System.Globalization;

namespace Dare.Arenas.Core.Assistant;

/// <summary>A change as the model proposed it: nothing about it is trusted.</summary>
public sealed record ProposedChange(string Section, string Key, string Value, string Why);

/// <summary>What the model answered: a line to say, and the changes it proposes (none for a question).</summary>
public sealed record Proposal(string Say, IReadOnlyList<ProposedChange> Changes);

/// <summary>A change that passed every check. <see cref="Old"/> is null when the arena has no value for it.</summary>
public sealed record AcceptedChange(string Section, string Key, string? Old, string New, string Why, bool PerShip);

/// <summary>A change that was left out, and why, in words for the owner.</summary>
public sealed record DroppedChange(string Section, string Key, string Value, string Reason);

public sealed record ValidationResult(IReadOnlyList<AcceptedChange> Accepted, IReadOnlyList<DroppedChange> Dropped);

/// <summary>
/// Checks a model's proposal against the catalogue and the arena's current values. The model is never
/// trusted: a key must be in the catalogue (so an owner may change it), the value must have the
/// setting's type and range, and it must differ from the current value. <c>AllShips</c> expands to
/// the eight ship sections.
/// </summary>
public static class ProposalValidator
{
    /// <summary>At most this many changes are accepted from one proposal; the rest are dropped.</summary>
    public const int MaxChanges = 32;

    /// <param name="current">The arena's current value for section:key, or null when it has none.</param>
    public static ValidationResult Validate(
        AssistantCatalogue catalogue,
        Func<string, string, string?> current,
        IReadOnlyList<ProposedChange> changes)
    {
        var accepted = new List<AcceptedChange>();
        var dropped = new List<DroppedChange>();
        var seen = new HashSet<(string, string)>();

        foreach (var change in Expand(changes))
        {
            var section = (change.Section ?? "").Trim();
            var key = (change.Key ?? "").Trim();
            var raw = change.Value ?? "";
            void Drop(string reason) => dropped.Add(new DroppedChange(section, key, raw, reason));

            var entry = catalogue.Find(section, key);
            if (entry is null)
            {
                Drop("not a setting you can change here");
                continue;
            }
            if (!TryNormalize(entry, raw, out var value, out var problem))
            {
                Drop(problem);
                continue;
            }
            if (!seen.Add((entry.Section.ToLowerInvariant(), entry.Key.ToLowerInvariant())))
            {
                Drop("proposed twice");
                continue;
            }
            var old = current(entry.Section, entry.Key);
            if (old is null)
            {
                Drop(AssistantWrites.NoValueReason(entry.Section, entry.Key, value)); // undo could not put it back exactly
                continue;
            }
            if (SameValue(entry, old, value))
            {
                Drop("already set to that");
                continue;
            }
            if (accepted.Count >= MaxChanges)
            {
                Drop($"more than {MaxChanges} changes at once");
                continue;
            }
            var why = (change.Why ?? "").Trim();
            if (why.Length > 60) why = why[..60];
            accepted.Add(new AcceptedChange(entry.Section, entry.Key, old, value, why, entry.PerShip));
        }
        return new ValidationResult(accepted, dropped);
    }

    private static IEnumerable<ProposedChange> Expand(IReadOnlyList<ProposedChange> changes)
    {
        foreach (var c in changes)
        {
            if ((c.Section ?? "").Trim().Equals(AssistantCatalogue.AllShips, StringComparison.OrdinalIgnoreCase))
                foreach (var ship in AssistantCatalogue.Ships) yield return c with { Section = ship };
            else
                yield return c;
        }
    }

    /// <summary>The value as it will be written, or a reason it can't be.</summary>
    public static bool TryNormalize(CatalogueEntry entry, string raw, out string value, out string problem)
    {
        value = "";
        problem = "";
        var t = (raw ?? "").Trim();
        switch (entry.Kind)
        {
            case CatalogueKind.Int:
                if (!long.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
                {
                    problem = "not a whole number";
                    return false;
                }
                if (n < entry.Min || n > entry.Max)
                {
                    problem = $"outside {entry.Min} to {entry.Max}";
                    return false;
                }
                value = n.ToString(CultureInfo.InvariantCulture);
                return true;

            case CatalogueKind.Bool:
                var b = ParseBool(t);
                if (b is null)
                {
                    problem = "not on or off";
                    return false;
                }
                value = b.Value ? "1" : "0";
                return true;

            case CatalogueKind.Enum:
                var choice = entry.Choices.FirstOrDefault(c => c.Equals(t, StringComparison.OrdinalIgnoreCase));
                if (choice is null)
                {
                    problem = entry.Choices.Count == 0 ? "no choices known" : "not one of " + string.Join(", ", entry.Choices);
                    return false;
                }
                value = choice;
                return true;

            default:
                if (!SettingValue.TryValidate(entry.Section, entry.Key, t, out value, out var error))
                {
                    problem = error.TrimEnd('.').ToLowerInvariant();
                    return false;
                }
                return true;
        }
    }

    /// <summary>
    /// Whether the arena's current text means the same as the new value: numbers and on/off compared as
    /// the server reads them, choices without regard to case.
    /// </summary>
    private static bool SameValue(CatalogueEntry entry, string old, string value)
    {
        var o = old.Trim();
        return entry.Kind switch
        {
            CatalogueKind.Int => long.TryParse(o, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
                && n.ToString(CultureInfo.InvariantCulture) == value,
            CatalogueKind.Bool => ParseBool(o) is { } b && (b ? "1" : "0") == value,
            CatalogueKind.Enum => o.Equals(value, StringComparison.OrdinalIgnoreCase),
            _ => o == value,
        };
    }

    /// <summary>On or off, as the server's GetBool reads a value (a number, or yes/no/true/false), plus on/off.</summary>
    public static bool? ParseBool(string t)
    {
        if (long.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) return n != 0;
        return t.ToLowerInvariant() switch
        {
            "y" or "yes" or "true" or "on" => true,
            "n" or "no" or "false" or "off" => false,
            _ => null,
        };
    }
}
