namespace Dare.Arenas.Core.Scripting;

/// <summary>A pilot as a script sees it. PersonId is for saved data, not shown to the script.</summary>
public sealed record ScriptPilot(int Id, string Name, int Ship, short Team, int X, int Y, int Bounty, int Flags, int Kills, int Deaths, long? PersonId)
{
    /// <summary>Whether the pilot was logged in (password) when the event happened: only they get saved data (a PersonId).</summary>
    public bool Authenticated { get; init; }
}

/// <summary>
/// An event raised to a script. Field values: ScriptPilot, short (team), int, string,
/// IReadOnlyList&lt;ScriptPilot&gt;, IReadOnlyList&lt;short&gt;, or null.
/// </summary>
public sealed record GameEvent(string Name, IReadOnlyList<KeyValuePair<string, object?>> Fields)
{
    /// <summary>A copy with every pilot in the fields (single or in a list) replaced by <paramref name="map"/>'s answer.</summary>
    public GameEvent MapPilots(Func<ScriptPilot, ScriptPilot> map) =>
        this with
        {
            Fields = Fields.Select(f => new KeyValuePair<string, object?>(f.Key, f.Value switch
            {
                ScriptPilot p => map(p),
                IReadOnlyList<ScriptPilot> l => l.Select(map).ToList(),
                var v => v,
            })).ToArray(),
        };

    public static GameEvent Of(string name, params (string Key, object? Value)[] fields) =>
        new(name, fields.Select(f => new KeyValuePair<string, object?>(f.Key, f.Value)).ToArray());
}
