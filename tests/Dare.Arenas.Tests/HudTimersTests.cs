using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// Game-mode timers (GameMode:Timers): started, stopped and restarted by game events, with actions when they end.
public sealed class HudTimersTests
{
    private static readonly DateTime T0 = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    private const string Json = """
        [ { "id": "warmup", "label": "Warm-up", "seconds": 30, "start": ["round.started"], "end": ["banner:GO!", "start:match"] },
          { "id": "match", "label": "Match", "seconds": 600, "anchor": 6, "dy": 20, "stop": ["flag.hold.won"], "end": ["endround", "message:Time!"] },
          { "id": "hold", "label": "Hold", "seconds": 60, "team": 1, "start": ["flag.hold.started"], "stop": ["flag.hold.cancelled"],
            "restart": ["flag.taken"] } ]
        """;

    private static HudTimerSet Set() => new(HudTimers.Parse(Json, out _));

    [Fact]
    public void parses_timers_with_defaults()
    {
        var defs = HudTimers.Parse(Json, out var error);
        Assert.Null(error);
        Assert.Equal(["warmup", "match", "hold"], defs.Select(d => d.Id));
        var w = defs[0];
        Assert.Equal("Warm-up", w.Label); Assert.Equal(30, w.Seconds);
        Assert.Equal(6, w.Anchor); Assert.Equal(1, w.Style); Assert.Null(w.Team); // top centre, large, everyone
        Assert.Equal((short)1, defs[2].Team);
        Assert.Equal((short)20, defs[1].Dy);
    }

    [Fact]
    public void bad_json_gives_no_timers_and_a_reason()
    {
        Assert.Empty(HudTimers.Parse("[{", out var error));
        Assert.NotNull(error);
        Assert.Empty(HudTimers.Parse(null, out var none));
        Assert.Null(none);
        Assert.Empty(HudTimers.Parse("""[{"label":"no id","seconds":5}]""", out var noId));
        Assert.NotNull(noId);
    }

    [Fact]
    public void an_event_starts_a_timer_and_time_left_counts_down()
    {
        var s = Set();
        var c = s.On("round.started", T0);
        Assert.Equal(("warmup", HudChangeKind.Started), (c.Single().Timer.Id, c.Single().Kind));
        Assert.Equal(TimeSpan.FromSeconds(20), s.Running(T0.AddSeconds(10)).Single().Left);
        Assert.Empty(s.On("round.started", T0.AddSeconds(5))); // already running: start does nothing
    }

    [Fact]
    public void ending_runs_its_actions_and_chains_the_next_timer()
    {
        var s = Set();
        s.On("round.started", T0);
        Assert.Empty(s.Tick(T0.AddSeconds(29)));
        var c = s.Tick(T0.AddSeconds(30));
        Assert.Equal(HudChangeKind.Ended, c[0].Kind);
        Assert.Equal(["banner:GO!", "start:match"], c[0].Actions);
        Assert.Contains(c, x => x.Kind == HudChangeKind.Started && x.Timer.Id == "match"); // start:match
        Assert.Equal(["match"], s.Running(T0.AddSeconds(31)).Select(r => r.Timer.Id));
    }

    [Fact]
    public void timer_ended_event_can_chain_too()
    {
        var s = new HudTimerSet(HudTimers.Parse("""
            [ { "id": "a", "seconds": 5, "start": ["round.started"] }, { "id": "b", "seconds": 5, "start": ["timer.ended:a"] } ]
            """, out _));
        s.On("round.started", T0);
        Assert.Contains(s.Tick(T0.AddSeconds(5)), x => x.Kind == HudChangeKind.Started && x.Timer.Id == "b");
    }

    [Fact]
    public void stop_and_restart()
    {
        var s = Set();
        s.On("flag.hold.started", T0);
        var r = s.On("flag.taken", T0.AddSeconds(40)); // restart: full time again
        Assert.Equal(HudChangeKind.Started, r.Single().Kind);
        Assert.Equal(TimeSpan.FromSeconds(60), s.Running(T0.AddSeconds(40)).Single().Left);
        var st = s.On("flag.hold.cancelled", T0.AddSeconds(41));
        Assert.Equal(HudChangeKind.Stopped, st.Single().Kind);
        Assert.Empty(s.Running(T0.AddSeconds(41)));
        Assert.Empty(s.On("flag.hold.cancelled", T0.AddSeconds(42))); // not running: nothing to stop
    }

    [Fact]
    public void hud_ids_are_stable_and_above_the_built_in_ones()
    {
        var s = Set();
        Assert.Equal([(byte)16, (byte)17, (byte)18], s.Defs.Select(s.HudId));
    }

    [Fact]
    public void reset_stops_everything_quietly()
    {
        var s = Set();
        s.On("round.started", T0);
        s.Reset();
        Assert.Empty(s.Running(T0));
        Assert.Empty(s.Tick(T0.AddSeconds(60)));
    }

    [Fact]
    public void Parse_KeepsLookStyles()
    {
        static byte StyleOf(string extra) => HudTimers.Parse($"[{{\"id\":\"a\",\"seconds\":10{extra}}}]", out _)[0].Style;
        Assert.Equal(8, StyleOf(",\"style\":8"));
        Assert.Equal(9, StyleOf(",\"style\":42"));
        Assert.Equal(1, StyleOf(""));
    }
}
