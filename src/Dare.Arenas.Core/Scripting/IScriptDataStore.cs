namespace Dare.Arenas.Core.Scripting;

/// <summary>Saved arena and pilot data for scripts (ArenaStore adapter). person null = the arena's own row.</summary>
public interface IScriptDataStore
{
    string? Load(string arena, long? person);
    void Save(string arena, long? person, string? name, string json);
    IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n);
    IReadOnlyList<long> Persons(string arena);
    /// <summary>The name last saved with the pilot's row, or null.</summary>
    string? PersonName(string arena, long person) => null;
}
