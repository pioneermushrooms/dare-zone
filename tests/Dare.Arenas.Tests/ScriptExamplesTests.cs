using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Tests;

/// <summary>The example scripts the Script tab offers: each must load and its handlers run without a Lua error.</summary>
public class ScriptExamplesTests
{
    public static IEnumerable<object[]> Files() =>
        new[] { "streak-bonus.lua", "kill-credits.lua", "season-ladder.lua", "last-team-standing.lua", "capture-bonus.lua" }
            .Select(f => new object[] { f });

    private sealed class MemData : IScriptDataStore
    {
        public Dictionary<(string, long?), string> Rows { get; } = [];
        public string? Load(string arena, long? person) => Rows.GetValueOrDefault((arena, person));
        public void Save(string arena, long? person, string? name, string json) => Rows[(arena, person)] = json;
        public IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n) => [("Ann", 3), ("Bo", 2)];
        public IReadOnlyList<long> Persons(string arena) => Rows.Keys.Where(k => k.Item2 != null).Select(k => k.Item2!.Value).ToList();
    }

    private static string Path(string file) => System.IO.Path.Combine(AppContext.BaseDirectory, "script-examples", file);

    private static ScriptPilot P(string name, int id, short team = 0) => new(id, name, 1, team, 100, 200, 5, 0, 3, 2, 1000 + id) { Authenticated = true };

    [Theory]
    [MemberData(nameof(Files))]
    public void Every_example_loads_and_its_handlers_run(string file)
    {
        var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        var host = new FakeScriptHost();
        var ann = P("Ann", 1);
        var bo = P("Bo", 2, 1);
        host.Pilots.AddRange([ann, bo]);
        var script = new ArenaScript("#test", host, new MemData(), () => now);
        host.Script = script;
        Assert.Null(script.Load(File.ReadAllText(Path(file))));

        script.Raise(GameEvent.Of("round.started", ("round", 600)));
        for (var i = 0; i < 12; i++)
            script.Raise(GameEvent.Of("pilot.killed", ("killer", ann), ("killed", bo), ("bounty", 10), ("flags", 0)));
        script.Raise(GameEvent.Of("pilot.killed", ("killer", bo), ("killed", ann), ("bounty", 10), ("flags", 0)));
        script.Raise(GameEvent.Of("flag.captured", ("pilot", ann), ("team", (short)0), ("flags", (IReadOnlyList<ScriptPilot>)[]), ("label", "base")));
        script.Raise(GameEvent.Of("flag.captured", ("pilot", ann), ("team", (short)0), ("flags", (IReadOnlyList<ScriptPilot>)[]), ("label", "base")));
        script.Raise(GameEvent.Of("team.out", ("team", (short)0)));
        script.Raise(GameEvent.Of("team.out", ("team", (short)1)));
        script.Raise(GameEvent.Of("pilot.out", ("pilot", bo), ("team", (short)1)));
        script.Raise(GameEvent.Of("round.won", ("team", (short)0), ("score", "Red wins")));
        script.Raise(GameEvent.Of("timer.ended:grace", ("timer", "grace")));
        script.Raise(GameEvent.Of("round.ended"));

        now = now.AddSeconds(61);
        script.Tick();
        now = now.AddDays(8);
        script.Tick();
        now = now.AddSeconds(61);
        script.Tick();

        Assert.DoesNotContain(script.Log, l => l.Contains("game.lua line"));
        Assert.True(script.On, script.OffReason);
        Assert.NotEmpty(host.Calls); // the handlers did reach the host (a handler that never ran would leave nothing)
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Examples_fit_the_limits(string file)
    {
        var text = File.ReadAllText(Path(file));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(text) <= 8 * 1024);
        Assert.StartsWith("--", text);
        Assert.Contains("-- Change:", text);
        Assert.True(text.Split('\n').Length <= 60, "under 60 lines");
    }
}
