using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dare.Arenas.Core.Scripting;

/// <summary>The result of compiling a game.lua before it is saved. <see cref="Line"/> is the 1-based line of the error, when it names one.</summary>
public sealed record ScriptCheckResult(bool Ok, string? Message, int? Line);

/// <summary>
/// The owner script API's pure parts: which arena a request means, whether a source is acceptable, and the compile check.
/// The check runs the script's top-level code in a throwaway ArenaScript with a do-nothing host and an in-memory data store,
/// so nothing it calls (message, text, score, top, ...) can reach the arena, the zone or the saved data.
/// </summary>
public static partial class ScriptRequests
{
    /// <summary>The arena's plain name a request names ("foo" for "#foo" or "foo"). Null when it is empty or not a plausible name.</summary>
    public static string? PublicName(string? arena)
    {
        var name = arena?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        var pub = DraftRules.PublicOf(name);
        if (pub.Length == 0 || pub.Length > 32 || pub.Any(c => c <= ' ' || c is '/' or '\\' or ':' or '.' or '#')) return null;
        return pub;
    }

    /// <summary>The draft name ("#foo") a request's arena names: "#foo" or "foo". Null when it is empty or not a plausible name.</summary>
    public static string? DraftName(string? arena) => PublicName(arena) is { } pub ? DraftRules.DraftOf(pub) : null;

    /// <summary>Why this source can't be saved (empty, over 64 KB, a NUL character), or null when it can.</summary>
    public static string? SourceProblem(string? source)
    {
        if (source is null) return "Send {\"arena\", \"source\"}.";
        if (Encoding.UTF8.GetByteCount(source) > ArenaScript.MaxSourceBytes)
            return $"game.lua is over the {ArenaScript.MaxSourceBytes / 1024} KB limit.";
        if (source.Contains('\0')) return "game.lua can't contain a NUL character.";
        return null;
    }

    /// <summary>The line in "game.lua line N: ...", or null.</summary>
    public static int? ErrorLine(string? message)
    {
        if (message is null) return null;
        var m = LineInMessage().Match(message);
        return m.Success && int.TryParse(m.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    /// <summary>Compiles (and runs the top level of) the source in a sandbox of its own; same engine and limits as the real one.</summary>
    public static ScriptCheckResult Check(string source)
    {
        using var script = new ArenaScript("#check", new NullHost(), new MemoryData(), () => DateTime.UtcNow);
        var error = script.Load(source);
        return error is null ? new ScriptCheckResult(true, null, null) : new ScriptCheckResult(false, error, ErrorLine(error));
    }

    [GeneratedRegex(@"^game\.lua line (\d+):")]
    private static partial Regex LineInMessage();

    private sealed class NullHost : IScriptHost
    {
        public void Announce(string text) { }
        public void Message(string text) { }
        public void MessageTeam(short team, string text) { }
        public void MessageTo(int pilotId, string text) { }
        public void Banner(int? pilotId, string text, uint rgba) { }
        public void Text(byte hudId, string? line, int? pilotId) { }
        public void TimerShow(byte hudId, string label, int seconds) { }
        public void TimerClear(byte hudId) { }
        public void Score(short team, int n, string why) { }
        public void Win(short? team, string text) { }
        public void EndRound() { }
        public void PayTeam(short team, int points) { }
        public void PayPilot(int pilotId, int points) { }
        public IReadOnlyList<ScriptPilot> Players() => [];
        public ScriptPilot? Pilot(int id) => null;
        public int TeamScore(short team) => 0;
        public IReadOnlyList<string> Labels() => [];
        public void MoveObject(short id, int x, int y, double seconds) { }
        public void Warp(int pilotId, int x, int y) { }
        public IReadOnlyList<ScriptPoint> Points(string name) => [];
        public string? Setting(string section, string key) => null;
    }

    private sealed class MemoryData : IScriptDataStore
    {
        private readonly Dictionary<long, string> _rows = [];
        public string? Load(string arena, long? person) => _rows.GetValueOrDefault(person ?? -1);
        public void Save(string arena, long? person, string? name, string json) => _rows[person ?? -1] = json;
        public IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n) => [];
        public IReadOnlyList<long> Persons(string arena) => [];
    }
}
