namespace Dare.Arenas.Core.Assistant;

/// <summary>What kind of value a setting takes, as the server reads it.</summary>
public enum CatalogueKind { Int, Bool, Enum, Text }

/// <summary>
/// One documented arena setting, as the server's config help describes it. For an
/// <see cref="CatalogueKind.Int"/> setting <see cref="Min"/> and <see cref="Max"/> are always set: the
/// help's own range, or the bounds of its storage type when the help gives none.
/// </summary>
public sealed record HelpRecord(
    string Section,
    string Key,
    CatalogueKind Kind,
    long Min,
    long Max,
    string? Default,
    string? Description,
    IReadOnlyList<string>? Choices = null);

/// <summary>A setting an arena owner may change, with its type and range.</summary>
public sealed record CatalogueEntry(
    string Section,
    string Key,
    CatalogueKind Kind,
    long Min,
    long Max,
    string? Default,
    string Description,
    IReadOnlyList<string> Choices,
    bool PerShip);

/// <summary>
/// The settings an owner may change, built from the server's config help: arena-scope settings the
/// owner policy allows, without upload-only keys. Ship settings are documented once under the
/// pseudo-section <c>All</c> and live in one section per ship, so they expand to eight entries, as
/// the server's own ?quickfix does.
/// </summary>
public sealed class AssistantCatalogue
{
    /// <summary>The eight ship sections, in ship order.</summary>
    public static readonly IReadOnlyList<string> Ships =
        ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"];

    /// <summary>The section a proposal may use to mean every ship.</summary>
    public const string AllShips = "AllShips";

    /// <summary>Descriptions are cut to this many characters, to keep the prompt small.</summary>
    public const int DescriptionChars = 100;

    private readonly Dictionary<(string, string), CatalogueEntry> _byKey;

    public IReadOnlyList<CatalogueEntry> Entries { get; }

    private AssistantCatalogue(List<CatalogueEntry> entries)
    {
        Entries = entries;
        _byKey = entries.ToDictionary(e => (e.Section.ToLowerInvariant(), e.Key.ToLowerInvariant()));
    }

    /// <summary>The entry for <paramref name="section"/>:<paramref name="key"/>, case-insensitive, or null.</summary>
    public CatalogueEntry? Find(string section, string key) =>
        _byKey.GetValueOrDefault((section.ToLowerInvariant(), key.ToLowerInvariant()));

    public static bool IsShip(string section) =>
        Ships.Any(s => s.Equals(section, StringComparison.OrdinalIgnoreCase));

    /// <param name="help">Arena-scope help records, in any order; duplicates keep the first.</param>
    /// <param name="isEditable">Whether an owner may change section:key (the owner settings policy).</param>
    /// <param name="isUploadOnly">Keys that change only through uploads (maps, graphics).</param>
    public static AssistantCatalogue Build(
        IEnumerable<HelpRecord> help,
        Func<string, string, bool> isEditable,
        Func<string, string, bool> isUploadOnly)
    {
        var entries = new List<CatalogueEntry>();
        var seen = new HashSet<(string, string)>();

        void Add(HelpRecord r, string section, bool perShip)
        {
            if (!seen.Add((section.ToLowerInvariant(), r.Key.ToLowerInvariant()))) return;
            if (!isEditable(section, r.Key) || isUploadOnly(section, r.Key)) return;
            if (r.Kind == CatalogueKind.Int && r.Min > r.Max) return;
            var description = (r.Description ?? "").Trim();
            if (description.Length > DescriptionChars) description = description[..(DescriptionChars - 3)].TrimEnd() + "...";
            entries.Add(new CatalogueEntry(section, r.Key, r.Kind, r.Min, r.Max, r.Default, description,
                r.Choices ?? [], perShip));
        }

        foreach (var r in help)
        {
            if (r.Section.Equals("All", StringComparison.OrdinalIgnoreCase))
                foreach (var ship in Ships) Add(r, ship, perShip: true);
            else
                Add(r, r.Section, perShip: false);
        }

        entries.Sort((a, b) =>
        {
            var c = string.Compare(a.PerShip ? "~" : a.Section, b.PerShip ? "~" : b.Section, StringComparison.OrdinalIgnoreCase);
            if (c == 0) c = string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
            if (c == 0 && a.PerShip) c = IndexOfShip(a.Section).CompareTo(IndexOfShip(b.Section));
            return c;
        });
        return new AssistantCatalogue(entries);
    }

    internal static int IndexOfShip(string section)
    {
        for (var i = 0; i < Ships.Count; i++)
            if (Ships[i].Equals(section, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}
