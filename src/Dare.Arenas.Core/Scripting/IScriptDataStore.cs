namespace Dare.Arenas.Core.Scripting;

/// <summary>Saved arena and pilot data for scripts (ArenaStore adapter). person null = the arena's own row.</summary>
public interface IScriptDataStore
{
    string? Load(string arena, long? person);
    void Save(string arena, long? person, string? name, string json);
    IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n);
    IReadOnlyList<long> Persons(string arena);
    /// <summary>Every pilot with saved data and the name saved with it (one query, not one per pilot).</summary>
    IReadOnlyList<(long Person, string? Name)> People(string arena) => Persons(arena).Select(p => (p, (string?)null)).ToList();
    /// <summary>
    /// Bytes the arena's other scripts keep for the arena (person null) or this pilot, for the per-arena caps (256 KB of arena data,
    /// 16 KB per pilot over all scripts). A store with one script per arena keeps nothing else: 0.
    /// </summary>
    long OtherScriptsBytes(string arena, long? person) => 0;
    /// <summary>Whether any other script keeps data in the arena: when none does, the per-arena caps need no per-row query.</summary>
    bool HasOtherScripts(string arena) => false;
    /// <summary>Several rows at once. A real store does it in one transaction; the default saves one by one.</summary>
    void SaveMany(string arena, IReadOnlyList<(long? Person, string? Name, string Json)> rows)
    {
        foreach (var (person, name, json) in rows) Save(arena, person, name, json);
    }
}
