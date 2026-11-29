using System.Globalization;
using System.Text.Json;
using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

/// <summary>
/// Runs the shared step vectors (tests/tutorial-vectors, format in its README) against <see cref="TutorialRun"/>. The
/// browser client's Rust port runs the same files (copied by tools/sync-tutorial-vectors.sh), so the two can't drift.
/// </summary>
public class TutorialVectorTests
{
    private static string Dir => Path.Combine(AppContext.BaseDirectory, "tutorial-vectors");

    public static TheoryData<string> Files()
    {
        var data = new TheoryData<string>();
        foreach (var f in Directory.GetFiles(Dir, "*.json").Order(StringComparer.Ordinal)) data.Add(Path.GetFileName(f));
        return data;
    }

    [Fact] public void TheVectorsCoverEveryCheckKind()
    {
        var kinds = new HashSet<CheckKind>();
        foreach (var f in Directory.GetFiles(Dir, "*.json"))
        {
            var v = JsonDocument.Parse(File.ReadAllText(f)).RootElement;
            if (v.TryGetProperty("events", out _)) kinds.UnionWith(ScriptOf(v).Steps.Select(s => s.Check.Kind));
        }
        Assert.Equal(System.Enum.GetValues<CheckKind>().ToHashSet(), kinds);
    }

    [Theory, MemberData(nameof(Files))]
    public void Vector(string file)
    {
        var v = JsonDocument.Parse(File.ReadAllText(Path.Combine(Dir, file))).RootElement;
        if (v.TryGetProperty("rejects", out var rejects))
        {
            foreach (var r in rejects.EnumerateArray())
            {
                var json = r.TryGetProperty("raw", out var raw) ? raw.GetString()! : r.GetProperty("script").GetRawText();
                var why = r.GetProperty("why").GetString();
                var ex = Record.Exception(() => TutorialScript.Parse(json));
                Assert.True(ex is FormatException, $"{file}: '{why}' should be refused, got {ex?.GetType().Name ?? "no error"}");
            }
            foreach (var a in v.GetProperty("accepts").EnumerateArray())
                TutorialScript.Parse(a.GetProperty("script").GetRawText());
            return;
        }

        var script = ScriptOf(v);
        var now = DateTimeOffset.UnixEpoch;
        var lean = v.TryGetProperty("lean", out var l) && l.GetBoolean();
        var startStep = v.TryGetProperty("startStep", out var ss) ? ss.GetInt32() : 0;
        var run = new TutorialRun(script, () => now, lean, startStep);
        Check(file, "start", v.GetProperty("start"), run.Start(), run);
        var i = 0;
        foreach (var e in v.GetProperty("events").EnumerateArray())
        {
            if (e.TryGetProperty("wait", out var w)) now = now.AddMilliseconds(Math.Round(w.GetDouble() * 1000));
            var text = e.GetProperty("event").GetString()!;
            Check(file, $"event {i++} ({text})", e, run.Handle(Event(text)), run);
        }
    }

    private static TutorialScript ScriptOf(JsonElement v)
    {
        var s = v.GetProperty("script");
        return TutorialScript.Parse(s.ValueKind == JsonValueKind.String && s.GetString() == "shipped"
            ? File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tutorial.script.json"))
            : s.GetRawText());
    }

    private static void Check(string file, string at, JsonElement want, IReadOnlyList<TutorialEffect> got, TutorialRun run)
    {
        var expected = want.TryGetProperty("fx", out var fx) ? fx.EnumerateArray().Select(x => x.GetString()!).ToList() : [];
        var described = got.Select(Describe).ToList();
        var shown = expected.Select((x, n) => n < described.Count && !x.Contains(' ') ? described[n].Split(' ')[0] : n < described.Count ? described[n] : "")
            .Concat(described.Skip(expected.Count)).ToList();
        Assert.True(expected.Count == described.Count && expected.SequenceEqual(shown),
            $"{file} {at}: effects\n  want [{string.Join(", ", expected)}]\n  got  [{string.Join(", ", described)}]");
        Assert.True(want.GetProperty("step").GetInt32() == run.StepIndex, $"{file} {at}: step {run.StepIndex}, want {want.GetProperty("step").GetInt32()}");
        if (want.TryGetProperty("done", out var done))
            Assert.True(done.GetBoolean() == run.Done, $"{file} {at}: done {run.Done}");
    }

    private static TutorialEvent Event(string text)
    {
        var p = text.Split(' ');
        int N(int i) => int.Parse(p[i], CultureInfo.InvariantCulture);
        return p[0] switch
        {
            "Rotated" => new Rotated(N(1)),
            "Moved" => new Moved(N(1), N(2)),
            "Fired" => new Fired(p[1]),
            "Killed" => new Killed(p[1], p.Length > 2 ? N(2) : -1),
            "EnteredSafe" => new EnteredSafe(),
            "PickedGreen" => new PickedGreen(),
            "SaidPublic" => new SaidPublic(),
            "ChangedShip" => new ChangedShip(N(1)),
            "GotFlag" => new GotFlag(),
            "LostFlag" => new LostFlag(),
            "FlagOnMap" => new FlagOnMap(new TileSpot(N(1), N(2))),
            "ScoredGoal" => new ScoredGoal(),
            "Died" => new Died(),
            "EnergyRead" => new EnergyRead(N(1), N(2)),
            "Skip" => new Skip(),
            "Tick" => new Tick(),
            _ => throw new ArgumentException($"unknown vector event '{text}'"),
        };
    }

    private static string Describe(TutorialEffect fx) => fx switch
    {
        Say s => $"Say {s.Step}/{s.Of} {s.Line.Index}",
        RevealPart r => $"RevealPart {r.Part}",
        Grant g => $"Grant {g.Prize}",
        EngineOff => "EngineOff",
        EngineOn => "EngineOn",
        Revoke r => $"Revoke {r.Prize} {r.Count}",
        Warp w => $"Warp {w.To.X} {w.To.Y}",
        SetCast c => $"SetCast {c.Cast.Count}",
        ShowObjective o => o.Index is { } n ? $"ShowObjective {n}" : "ShowObjective none",
        SetWaypoint w => w.At is { } t ? $"SetWaypoint {w.Spot ?? "-"} {t.X} {t.Y}" : "SetWaypoint none",
        PointAt p => $"PointAt {p.Part}",
        BotSays b => $"BotSays {b.Line.Role}",
        Countdown c => $"Countdown {c.Seconds}",
        ShowSkipPrompt => "ShowSkipPrompt",
        Finished => "Finished",
        _ => throw new ArgumentException($"undescribed effect {fx}"),
    };
}
