namespace Dare.Arenas.Core.Scripting;

/// <summary>The engine's saved data kept in the arena store (SQLite).</summary>
public sealed class ArenaStoreScriptData(ArenaStore store) : IScriptDataStore
{
    public string? Load(string arena, long? person) => store.ScriptData(arena, person);
    public void Save(string arena, long? person, string? name, string json) => store.SaveScriptData(arena, person, name, json);
    public IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n) => store.TopScriptData(arena, key, n);
    public IReadOnlyList<long> Persons(string arena) => store.ScriptDataPersons(arena);
    public IReadOnlyList<(long Person, string? Name)> People(string arena) => store.ScriptDataPeople(arena);
    public void SaveMany(string arena, IReadOnlyList<(long? Person, string? Name, string Json)> rows) => store.SaveScriptDataMany(arena, rows);
}
