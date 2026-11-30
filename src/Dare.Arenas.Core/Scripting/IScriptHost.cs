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
}
