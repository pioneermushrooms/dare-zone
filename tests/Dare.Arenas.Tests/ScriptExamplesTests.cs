using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Tests;

/// <summary>The example scripts the Script tab offers: each must load and its handlers run without a Lua error.</summary>
public class ScriptExamplesTests
{
    private static readonly string[] Short = ["streak-bonus.lua", "kill-credits.lua", "season-ladder.lua", "last-team-standing.lua", "capture-bonus.lua"];
    /// <summary>Whole game modes (more than a short example): same rules, but up to 200 lines.</summary>
    private static readonly string[] Templates = ["escort.lua"];

    public static IEnumerable<object[]> Files() => Short.Concat(Templates).Select(f => new object[] { f });

    private sealed class MemData : IScriptDataStore
    {
        public Dictionary<(string, long?), string> Rows { get; } = [];
        public string? Load(string arena, long? person) => Rows.GetValueOrDefault((arena, person));
        public void Save(string arena, long? person, string? name, string json) => Rows[(arena, person)] = json;
        public List<(string, double)> TopRows { get; set; } = [("Ann", 3), ("Bo", 2)];
        public IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n) => TopRows.Take(n).ToList();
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
        var script = new ArenaScript("#test", host, new MemData(), () => now, () => 0);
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
    }

    // ---- what each example does, exactly ----

    private static (ArenaScript Script, FakeScriptHost Host, MemData Data, Func<DateTime> Clock, Action<TimeSpan> Advance) Make(string file, params ScriptPilot[] pilots)
    {
        var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        var host = new FakeScriptHost();
        host.Pilots.AddRange(pilots);
        var data = new MemData();
        var script = new ArenaScript("#test", host, data, () => now, () => 0);
        host.Script = script;
        Assert.Null(script.Load(File.ReadAllText(Path(file))));
        return (script, host, data, () => now, d => now += d);
    }

    private static void Kill(ArenaScript s, ScriptPilot killer, ScriptPilot killed) =>
        s.Raise(GameEvent.Of("pilot.killed", ("killer", killer), ("killed", killed), ("bounty", 10), ("flags", 0)));

    [Fact]
    public void Streak_bonus_pays_on_the_3rd_6th_9th_kill_and_starts_again_after_a_death()
    {
        ScriptPilot ann = P("Ann", 1), bo = P("Bo", 2, 1);
        var (s, host, _, _, _) = Make("streak-bonus.lua", ann, bo);
        for (var i = 1; i <= 9; i++)
        {
            Kill(s, ann, bo);
            Assert.Equal(i / 3, host.Calls.Count(c => c == "PayPilot 1 100"));
        }
        Assert.Contains(host.Calls, c => c.StartsWith("Announce Ann has 3 kills in a row"));
        Assert.Contains(host.Calls, c => c.StartsWith("Announce Ann has 9 kills in a row"));
        Kill(s, bo, ann); // Ann dies: her streak is gone
        Kill(s, ann, bo);
        Kill(s, ann, bo);
        Assert.Equal(3, host.Calls.Count(c => c == "PayPilot 1 100"));
        Kill(s, ann, bo);
        Assert.Equal(4, host.Calls.Count(c => c == "PayPilot 1 100"));
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("PayPilot 2")); // Bo never got 3 in a row
    }

    [Fact]
    public void Kill_credits_rise_per_kill_and_are_saved_but_not_for_self_or_team_kills()
    {
        ScriptPilot ann = P("Ann", 1), bo = P("Bo", 2, 1), cy = P("Cy", 3);
        var (s, host, _, _, _) = Make("kill-credits.lua", ann, bo, cy);
        Kill(s, ann, bo);
        Kill(s, ann, bo);
        Kill(s, ann, bo);
        Assert.Contains(host.Calls, c => c == "MessageTo 1 Kill! +11 credits (you have 11)");
        Assert.Contains(host.Calls, c => c == "MessageTo 1 Kill! +11 credits (you have 22)");
        Assert.Contains(host.Calls, c => c == "MessageTo 1 Kill! +11 credits (you have 33)");
        var before = host.Calls.Count;
        Kill(s, ann, ann); // self-kill
        Kill(s, ann, cy);  // team kill (same team)
        Assert.Equal(before, host.Calls.Count);
        s.Tick();
        Assert.Contains(host.Calls, c => c.Contains("(you have 33)"));
        Assert.DoesNotContain(host.Calls, c => c.Contains("(you have 44)"));
    }

    [Fact]
    public void Capture_bonus_pays_100_then_150_and_starts_again_with_the_round()
    {
        ScriptPilot ann = P("Ann", 1);
        var (s, host, _, _, _) = Make("capture-bonus.lua", ann);
        void Capture() => s.Raise(GameEvent.Of("flag.captured", ("pilot", ann), ("team", (short)0), ("flags", (IReadOnlyList<ScriptPilot>)[]), ("label", "base")));
        Capture();
        Capture();
        Capture();
        Assert.Equal(["PayTeam 0 100", "PayTeam 0 150", "PayTeam 0 200"], host.Calls.Where(c => c.StartsWith("PayTeam")).ToArray());
        s.Raise(GameEvent.Of("round.started", ("round", 600)));
        Capture();
        Assert.Equal("PayTeam 0 100", host.Calls.Last(c => c.StartsWith("PayTeam")));
    }

    private static string? Line(string call)
    {
        // "Text <id> <line> all" -> the line
        var rest = call["Text ".Length..];
        rest = rest[(rest.IndexOf(' ') + 1)..];
        return rest.EndsWith(" all") ? rest[..^4] : rest;
    }

    [Fact]
    public void Season_ladder_shows_the_top_rows_in_order_each_within_the_line_limit()
    {
        ScriptPilot ann = P("Ann", 1), bo = P("Bo", 2, 1);
        var (s, host, data, _, advance) = Make("season-ladder.lua", ann, bo);
        data.TopRows = Enumerable.Range(1, 10).Select(i => ($"Pilot-with-a-really-long-name-number-{i}", (double)(100 - i))).ToList();
        advance(TimeSpan.FromSeconds(61));
        s.Tick();
        var texts = host.Calls.Where(c => c.StartsWith("Text ")).Select(c => Line(c)!).ToList();
        Assert.NotEmpty(texts);
        Assert.All(texts, t => Assert.True(t.Length <= ScriptApi.MaxShort, $"{t.Length} chars: {t}"));
        var shown = host.Texts.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();
        Assert.Equal(11, shown.Count); // a title and ten rows
        Assert.Contains("Season 1", shown[0]);
        for (var i = 1; i <= 10; i++) Assert.StartsWith($"{i}. Pilot-with", shown[i]);
        // fewer pilots next time: the rows that are no longer needed come off the screen
        data.TopRows = [("Ann", 3)];
        advance(TimeSpan.FromSeconds(61));
        s.Tick();
        Assert.Equal(2, host.Texts.Count);
    }

    [Fact]
    public void Season_ladder_counts_wins_and_a_new_season_zeroes_them()
    {
        ScriptPilot ann = P("Ann", 1), bo = P("Bo", 2, 1);
        var (s, host, data, _, advance) = Make("season-ladder.lua", ann, bo);
        s.Raise(GameEvent.Of("round.won", ("team", (short)0), ("score", "x")));
        s.Raise(GameEvent.Of("round.won", ("team", (short)0), ("score", "x")));
        advance(TimeSpan.FromSeconds(61));
        s.Tick(); // flushes saved data
        Assert.Equal(2, Wins(data, 1001));
        Assert.Equal(0, Wins(data, 1002));
        data.Rows[("#test", 1003)] = "{\"wins\":7}"; // someone who isn't here
        advance(TimeSpan.FromDays(8));
        s.Tick();
        advance(TimeSpan.FromSeconds(10));
        s.Tick();
        Assert.Equal(0, Wins(data, 1001));
        Assert.Equal(0, Wins(data, 1003));
        using var arena = System.Text.Json.JsonDocument.Parse(data.Rows[("#test", null)]);
        Assert.Equal(2, arena.RootElement.GetProperty("season").GetInt32());
        Assert.Contains(host.Calls, c => c.StartsWith("Announce A new season begins: season 2"));
    }

    private static int Wins(MemData d, long person)
    {
        if (!d.Rows.TryGetValue(("#test", person), out var json)) return 0;
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("wins", out var w) ? w.GetInt32() : 0;
    }

    [Fact]
    public void Last_team_standing_counts_teams_left_without_spectators_and_pays_the_winners()
    {
        ScriptPilot ann = P("Ann", 1), bo = P("Bo", 2, 1), cy = P("Cy", 3, 2);
        var spec = P("Dee", 4, 5) with { Ship = 8 }; // a spectator (ship 8) is on no team
        var (s, host, _, _, _) = Make("last-team-standing.lua", ann, bo, cy, spec);
        s.Raise(GameEvent.Of("team.out", ("team", (short)0)));
        Assert.Contains(host.Calls, c => c == "Announce Red is out! 2 teams left");
        host.Pilots.Remove(ann); // Red's pilots are out of their ships now
        s.Raise(GameEvent.Of("team.out", ("team", (short)1)));
        Assert.Contains(host.Calls, c => c == "Announce Blue is out! 1 team left");
        s.Raise(GameEvent.Of("round.won", ("team", (short)2), ("score", "x")));
        Assert.Contains("PayTeam 2 200", host.Calls);
        Assert.Contains(host.Calls, c => c.StartsWith("Announce ") && c.Contains("+200"));
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("Win ")); // the engine ends the round, not the script
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Examples_fit_the_limits(string file)
    {
        var text = File.ReadAllText(Path(file));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(text) <= 8 * 1024);
        Assert.StartsWith("--", text);
        Assert.Contains("-- Change:", text);
        var max = Templates.Contains(file) ? 200 : 60;
        Assert.True(text.Split('\n').Length <= max, $"under {max} lines");
    }
}
