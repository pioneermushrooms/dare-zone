namespace Dare.Arenas.Core.Scripting;

/// <summary>
/// What a script can do and read in its arena. ArenaScript has already checked and cut every argument (text length, team range,
/// points range, rate limit), so the host only draws and acts. A host exception is caught and logged by ArenaScript, never passed on to the script.
/// </summary>
public interface IScriptHost
{
    void Announce(string text);                 // banner + arena message (RulesAnnounce)
    void Message(string text);
    void MessageTeam(short team, string text);
    void MessageTo(int pilotId, string text);
    void Banner(int? pilotId, string text, uint rgba);
    void Text(byte hudId, string? line, int? pilotId);        // null line clears
    void TimerShow(byte hudId, string label, int seconds);
    void TimerClear(byte hudId);
    void Score(short team, int n, string why);
    void Win(short? team, string text);
    void EndRound();
    void PayTeam(short team, int points);
    void PayPilot(int pilotId, int points);
    IReadOnlyList<ScriptPilot> Players();
    ScriptPilot? Pilot(int id);                 // null when the pilot is not (or no longer) in this arena
    int TeamScore(short team);
    IReadOnlyList<string> Labels();
    string? Setting(string section, string key);
    /// <summary>Moves map object <paramref name="id"/> (the arena's LVZ) to pixel x, y for everyone here, gliding there over <paramref name="seconds"/> (0: at once).</summary>
    void MoveObject(short id, int x, int y, double seconds);
    /// <summary>Warps the pilot to pixel x, y (the host turns pixels into the game's tiles).</summary>
    void Warp(int pilotId, int x, int y);
    /// <summary>The map's point labels of kind <paramref name="name"/> (map editor: "route", "stage", "spawn"...) or with that name, by index then position.</summary>
    IReadOnlyList<ScriptPoint> Points(string name);
}

/// <summary>A point label on the map, in pixels (a tile's middle), with its index and team when it has them.</summary>
public sealed record ScriptPoint(int X, int Y, int? Index, short? Team)
{
    /// <summary>
    /// points(): the labels of that kind or name that have a place (point labels and flag spots), each tile turned into the
    /// pixel at its middle as pilots' positions are, by index then top to bottom, left to right.
    /// </summary>
    public static IReadOnlyList<ScriptPoint> Of(IEnumerable<MapLabel> labels, string kindOrName) => labels
        .Where(l => l.X >= 0 && l.Y >= 0
            && (string.Equals(l.Kind, kindOrName, StringComparison.OrdinalIgnoreCase) || string.Equals(l.Name, kindOrName, StringComparison.OrdinalIgnoreCase)))
        .OrderBy(l => l.Index ?? int.MaxValue).ThenBy(l => l.Y).ThenBy(l => l.X)
        .Select(l => new ScriptPoint(l.X * 16 + 8, l.Y * 16 + 8, l.Index, l.Team)).ToList();
}
