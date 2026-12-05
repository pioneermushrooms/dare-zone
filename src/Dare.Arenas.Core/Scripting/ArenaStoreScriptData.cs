namespace Dare.Arenas.Core.Scripting;

/// <summary>One script's saved data kept in the arena store (SQLite): rows keyed by (arena, script, pilot).</summary>
public sealed class ArenaStoreScriptData(ArenaStore store, string script = ScriptRules.DefaultScript) : IScriptDataStore
{
    public string Script => script;
    public string? Load(string arena, long? person) => store.ScriptData(arena, person, script);
    public void Save(string arena, long? person, string? name, string json) => store.SaveScriptData(arena, person, name, json, script);
    public IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n) => store.TopScriptData(arena, key, n, script);
    public IReadOnlyList<long> Persons(string arena) => store.ScriptDataPersons(arena, script);
    public IReadOnlyList<(long Person, string? Name)> People(string arena) => store.ScriptDataPeople(arena, script);
    public void SaveMany(string arena, IReadOnlyList<(long? Person, string? Name, string Json)> rows) => store.SaveScriptDataMany(arena, rows, script);
    public long OtherScriptsBytes(string arena, long? person) => store.OtherScriptsBytes(arena, script, person);
    public bool HasOtherScripts(string arena) => store.HasOtherScriptsData(arena, script);
}
