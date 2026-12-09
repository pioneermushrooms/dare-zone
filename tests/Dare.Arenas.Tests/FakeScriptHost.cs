using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Tests;

/// <summary>Records host calls as "Name args" strings. EndRound raises "round.ended" back into the script, as the real host does.</summary>
internal sealed class FakeScriptHost : IScriptHost
{
    public List<string> Calls { get; } = [];
    public List<ScriptPilot> Pilots { get; } = [];
    public ArenaScript? Script { get; set; }
    public Action? OnEndRound { get; set; }
    public Exception? Throw { get; set; }
    public int Score1 { get; set; }
    public List<string> LabelList { get; } = [];
    public Dictionary<string, List<ScriptPoint>> PointLists { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Where each map object was last sent, and how long its glide is.</summary>
    public Dictionary<short, (int X, int Y, double Seconds)> Objects { get; } = [];
    public Dictionary<(string, string), string> Settings { get; } = [];
    /// <summary>Like the real host, arena-wide text lines and timers are kept in two separate stores (resent to late joiners).</summary>
    public Dictionary<byte, string> Texts { get; } = [];
    public Dictionary<byte, string> Timers { get; } = [];

    private void Rec(string call)
    {
        Calls.Add(call);
        if (Throw != null) throw Throw;
    }

    public void Announce(string text) => Rec($"Announce {text}");
    public void Message(string text) => Rec($"Message {text}");
    public void MessageTeam(short team, string text) => Rec($"MessageTeam {team} {text}");
    public void MessageTo(int pilotId, string text) => Rec($"MessageTo {pilotId} {text}");
    public void Banner(int? pilotId, string text, uint rgba) => Rec($"Banner {pilotId?.ToString() ?? "all"} {text} {rgba:X8}");
    public void Text(byte hudId, string? line, int? pilotId)
    {
        Rec($"Text {hudId} {line ?? "<clear>"} {pilotId?.ToString() ?? "all"}");
        if (pilotId != null) return;
        if (line == null) Texts.Remove(hudId);
        else Texts[hudId] = line;
    }
    public void TimerShow(byte hudId, string label, int seconds)
    {
        Rec($"TimerShow {hudId} {label} {seconds}");
        Timers[hudId] = label;
    }
    public void TimerClear(byte hudId)
    {
        Rec($"TimerClear {hudId}");
        Timers.Remove(hudId);
    }
    public void Score(short team, int n, string why) => Rec($"Score {team} {n} {why}");
    public void Win(short? team, string text) => Rec($"Win {team?.ToString() ?? "none"} {text}");
    public void EndRound()
    {
        Rec("EndRound");
        OnEndRound?.Invoke();
        Script?.Raise(GameEvent.Of("round.ended"));
    }
    public void PayTeam(short team, int points) => Rec($"PayTeam {team} {points}");
    public void PayPilot(int pilotId, int points) => Rec($"PayPilot {pilotId} {points}");
    public IReadOnlyList<ScriptPilot> Players() => Pilots.ToArray();
    public ScriptPilot? Pilot(int id) => Pilots.FirstOrDefault(p => p.Id == id);
    public int TeamScore(short team) => Score1 + team;
    public IReadOnlyList<string> Labels() => LabelList.ToArray();
    public string? Setting(string section, string key) => Settings.GetValueOrDefault((section, key));
    public void MoveObject(short id, int x, int y, double seconds) { Objects[id] = (x, y, seconds); Rec($"MoveObject {id} {x} {y} {seconds}"); }
    public void Warp(int pilotId, int x, int y)
    {
        Rec($"Warp {pilotId} {x} {y}");
        var i = Pilots.FindIndex(p => p.Id == pilotId);
        if (i >= 0) Pilots[i] = Pilots[i] with { X = x, Y = y };
    }
    public IReadOnlyList<ScriptPoint> Points(string name) => PointLists.TryGetValue(name, out var l) ? l.ToArray() : [];
}
