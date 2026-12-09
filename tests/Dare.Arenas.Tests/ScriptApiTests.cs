using Dare.Arenas.Core.Scripting;
using MoonSharp.Interpreter;

namespace Dare.Arenas.Tests;

public class ScriptApiTests
{
    private sealed class NoData : IScriptDataStore
    {
        public string? Load(string arena, long? person) => null;
        public void Save(string arena, long? person, string? name, string json) { }
        public IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n) => [];
        public IReadOnlyList<long> Persons(string arena) => [];
    }

    private readonly FakeScriptHost _host = new();
    private DateTime _now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private static ScriptPilot P(string name, int id = 3, short team = 1) => new(id, name, 1, team, 100, 200, 5, 0, 3, 2, 42);

    private ArenaScript Loaded(string source)
    {
        var s = new ArenaScript("#test", _host, new NoData(), () => _now, () => 0);
        _host.Script = s;
        Assert.Null(s.Load(source));
        return s;
    }

    private static int Count(IEnumerable<string> lines, string contains) => lines.Count(l => l.Contains(contains));

    [Fact]
    public void Announce_and_message_reach_the_host()
    {
        _host.Pilots.Add(P("Ann"));
        var s = Loaded("on('x', function(e) announce('hi') message(e.pilot, 'you') message('all') message(2, 'team') end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann"))));
        Assert.Equal(["Announce hi", "MessageTo 3 you", "Message all", "MessageTeam 2 team"], _host.Calls);
    }

    [Fact]
    public void Messages_are_rate_limited()
    {
        var s = Loaded("on('x', function() for i = 1, 15 do announce('n' .. i) end end)");
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(10, Count(_host.Calls, "Announce"));
        Assert.Equal(1, Count(s.Log, "10 a second"));

        s.Raise(GameEvent.Of("x"));   // same second: still over, no second log line
        Assert.Equal(10, Count(_host.Calls, "Announce"));
        Assert.Equal(1, Count(s.Log, "10 a second"));

        _now = _now.AddSeconds(1);    // a new second: 10 more, one more line
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(20, Count(_host.Calls, "Announce"));
        Assert.Equal(2, Count(s.Log, "10 a second"));
    }

    [Fact]
    public void Hud_updates_are_rate_limited()
    {
        var s = Loaded("on('x', function() for i = 1, 30 do text('a', 'n' .. i) end timer('t'):start(5) timer('t'):stop() end)");
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(20, Count(_host.Calls, "Text"));
        Assert.Equal(0, Count(_host.Calls, "Timer"));
        Assert.Equal(1, Count(s.Log, "20 a second"));

        _now = _now.AddSeconds(1);
        _host.Calls.Clear();
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(20, Count(_host.Calls, "Text"));
        Assert.Equal(2, Count(s.Log, "20 a second"));
    }

    [Fact]
    public void Timer_starts_count_toward_the_hud_limit_but_the_timer_still_runs()
    {
        var s = Loaded("on('x', function() for i = 1, 25 do timer('t'):start(3) end end) on('timer.ended:t', function() log('ended') end)");
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(20, Count(_host.Calls, "TimerShow"));
        _now = _now.AddSeconds(4);
        s.Tick();
        Assert.EndsWith(" ended", s.Log[^1]);
    }

    [Fact]
    public void Pay_is_limited_to_10_calls_a_second()
    {
        var s = Loaded("on('x', function() for i = 1, 15 do pay(1, 5) end end)");
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(10, Count(_host.Calls, "PayTeam"));
        Assert.Equal(1, Count(s.Log, "10 a second"));
        _now = _now.AddSeconds(1);
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(20, Count(_host.Calls, "PayTeam"));
    }

    [Fact]
    public void Pay_is_limited_to_100000_points_a_minute()
    {
        _host.Pilots.Add(P("Ann"));
        var s = Loaded("on('x', function(e) pay(1, 60000) end) on('y', function(e) pay(e.pilot, 40000) end)");
        s.Raise(GameEvent.Of("x"));
        _now = _now.AddSeconds(5);
        s.Raise(GameEvent.Of("x"));   // 120,000 in a minute: refused
        Assert.Equal(["PayTeam 1 60000"], _host.Calls);
        Assert.Contains(s.Log, l => l.Contains("100000 points a minute"));
        s.Raise(GameEvent.Of("y", ("pilot", P("Ann"))));   // 100,000 exactly: allowed
        Assert.Equal("PayPilot 3 40000", _host.Calls[^1]);
        _now = _now.AddSeconds(56);   // the first payment is over a minute old
        s.Raise(GameEvent.Of("x"));
        Assert.Equal("PayTeam 1 60000", _host.Calls[^1]);
        Assert.Equal(3, _host.Calls.Count);
    }

    [Fact]
    public void Public_arenas_send_at_most_3_messages_a_second()
    {
        var s = Loaded("on('x', function() for i = 1, 15 do announce('n' .. i) end end)");
        s.Limits = ScriptLimits.Public;
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(3, Count(_host.Calls, "Announce"));
        Assert.Equal(1, Count(s.Log, "3 a second"));
        _now = _now.AddSeconds(1);
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(6, Count(_host.Calls, "Announce"));
    }

    [Fact]
    public void Public_arenas_pay_at_most_25000_points_a_minute()
    {
        var s = Loaded("on('x', function(e) pay(1, 10000) end)");
        s.Limits = ScriptLimits.Public;
        s.Raise(GameEvent.Of("x"));
        s.Raise(GameEvent.Of("x"));
        _now = _now.AddSeconds(1);
        s.Raise(GameEvent.Of("x"));   // 30,000 in a minute: refused
        Assert.Equal(2, Count(_host.Calls, "PayTeam"));
        Assert.Contains(s.Log, l => l.Contains("25000 points a minute"));
        _now = _now.AddSeconds(60);
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(3, Count(_host.Calls, "PayTeam"));
    }

    [Fact]
    public void Drafts_and_private_arenas_keep_the_old_limits()
    {
        Assert.Equal(ScriptLimits.Default, new ArenaScript("#t", _host, new NoData(), () => _now).Limits);
        Assert.Equal((10, 100_000), (ScriptLimits.Default.MessagesPerSecond, ScriptLimits.Default.PayPerMinute));
        Assert.Equal((3, 25_000), (ScriptLimits.Public.MessagesPerSecond, ScriptLimits.Public.PayPerMinute));
        Assert.Equal(ScriptLimits.Public, ScriptLimits.For(ArenaKind.Public));
        Assert.Equal(ScriptLimits.Default, ScriptLimits.For(ArenaKind.Private));
        Assert.Equal(ScriptLimits.Default, ScriptLimits.For(ArenaKind.Draft));
    }

    [Fact]
    public void Rate_limit_counts_announce_message_and_banner_together()
    {
        _host.Pilots.Add(P("Ann"));
        var s = Loaded("on('x', function(e) for i = 1, 4 do announce('a') message(e.pilot, 'b') banner('c') end end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann"))));
        Assert.Equal(10, _host.Calls.Count);
    }

    [Fact]
    public void Long_text_is_cut()
    {
        _host.Pilots.Add(P("Ann"));
        var s = Loaded("""
            on('x', function(e)
              banner(('x'):rep(100)) message(('m'):rep(300)) text('t', ('y'):rep(100)) timer('b'):start(5, ('z'):rep(100))
              announce(('a'):rep(300)) score(1, 1, ('w'):rep(300)) win(1, ('v'):rep(300))
            end)
            """);
        s.Raise(GameEvent.Of("x"));
        Assert.Equal($"Banner all {new string('x', 48)} FFFFFFFF", _host.Calls[0]);
        Assert.Equal($"Message {new string('m', 200)}", _host.Calls[1]);
        Assert.Equal($"Text 64 {new string('y', 48)} all", _host.Calls[2]);
        Assert.Equal($"TimerShow 65 {new string('z', 48)} 5", _host.Calls[3]);
        Assert.Equal($"Announce {new string('a', 200)}", _host.Calls[4]);
        Assert.Equal($"Score 1 1 {new string('w', 200)}", _host.Calls[5]);
        Assert.Equal($"Win 1 {new string('v', 200)}", _host.Calls[6]);
    }

    [Fact]
    public void Banner_takes_a_colour_and_a_pilot()
    {
        _host.Pilots.Add(P("Ann"));
        var s = Loaded("on('x', function(e) banner('a', 0xFF0000FF) banner(e.pilot, 'b') banner(e.pilot, 'c', 255) end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann"))));
        Assert.Equal(["Banner all a FF0000FF", "Banner 3 b FFFFFFFF", "Banner 3 c 000000FF"], _host.Calls);
    }

    [Fact]
    public void Gone_pilot_is_ignored()
    {
        var s = Loaded("on('x', function(e) message(e.pilot, 'x') banner(e.pilot, 'x') text('t', 'x', e.pilot) pay(e.pilot, 5) end)");
        var before = s.Log.Count;
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann"))));   // the host no longer has pilot 3
        Assert.Empty(_host.Calls);
        Assert.Equal(before, s.Log.Count);
    }

    [Fact]
    public void Gone_pilot_does_not_use_the_rate_limit()
    {
        _host.Pilots.Add(P("Bo", 4));
        var s = Loaded("on('x', function(e) for i = 1, 20 do message(e.pilot, 'x') end message(e.other, 'ok') end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann")), ("other", P("Bo", 4))));
        Assert.Equal(["MessageTo 4 ok"], _host.Calls);
    }

    [Fact]
    public void Timer_raises_ended()
    {
        var s = Loaded("""
            timer('bonus'):start(3)
            on('timer.ended:bonus', function(e) log('ended', e.timer) end)
            """);
        Assert.Equal(["TimerShow 64 bonus 3"], _host.Calls);
        _now = _now.AddSeconds(2);
        s.Tick();
        Assert.DoesNotContain(s.Log, l => l.Contains("ended"));
        _now = _now.AddSeconds(1);
        s.Tick();
        Assert.EndsWith(" ended bonus", s.Log[^1]);
        Assert.Equal(["TimerShow 64 bonus 3", "TimerClear 64"], _host.Calls);
        _now = _now.AddSeconds(10);
        s.Tick();   // once only
        Assert.Equal(1, Count(s.Log, "ended"));
    }

    [Fact]
    public void Timer_stop_and_restart()
    {
        var s = Loaded("""
            local t = timer('a')
            t:start(5, 'Label')
            on('go', function() t:stop() end)
            on('again', function() t:restart() end)
            on('timer.ended:a', function() log('ended') end)
            """);
        _now = _now.AddSeconds(3);
        s.Raise(GameEvent.Of("go"));
        Assert.Equal(["TimerShow 64 Label 5", "TimerClear 64"], _host.Calls);
        _now = _now.AddSeconds(10);
        s.Tick();
        Assert.Equal(0, Count(s.Log, "ended"));   // stopped: no event

        s.Raise(GameEvent.Of("again"));           // starts over with 5 s and the same label
        Assert.Equal("TimerShow 64 Label 5", _host.Calls[^1]);
        _now = _now.AddSeconds(5);
        s.Tick();
        Assert.Equal(1, Count(s.Log, "ended"));
    }

    [Fact]
    public void Timer_may_start_itself_again_when_it_ends()
    {
        var s = Loaded("""
            timer('loop'):start(2)
            on('timer.ended:loop', function() log('tick') timer('loop'):start(2) end)
            """);
        for (var i = 0; i < 3; i++) { _now = _now.AddSeconds(2); s.Tick(); }
        Assert.Equal(3, Count(s.Log, "tick"));
    }

    [Theory]
    [InlineData("timer('a'):start(0)")] [InlineData("timer('a'):start(86401)")] [InlineData("timer('a'):start('x')")]
    [InlineData("timer(5)")] [InlineData("timer('a'):restart()")] [InlineData("timer('a'):start(1/0)")]
    public void Bad_timer_calls_are_script_errors(string code)
    {
        var s = new ArenaScript("#test", _host, new NoData(), () => _now, () => 0);
        var error = s.Load(code);
        Assert.StartsWith("game.lua line 1: ", error);
        Assert.Empty(_host.Calls);
    }

    [Fact]
    public void Timer_label_defaults_to_the_name_and_seconds_range_ends_are_ok()
    {
        Loaded("timer('one'):start(1) timer('day'):start(86400, 'D')");
        Assert.Equal(["TimerShow 64 one 1", "TimerShow 65 D 86400"], _host.Calls);
    }

    [Fact]
    public void Hud_names_keep_their_ids()
    {
        var s = Loaded("""
            on('x', function()
              text('a', '1') text('b', '2') text('a', nil) text('a', '3')
              timer('c'):start(9)
            end)
            """);
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(["Text 64 1 all", "Text 65 2 all", "Text 64 <clear> all", "Text 64 3 all", "TimerShow 66 c 9"], _host.Calls);
    }

    [Fact]
    public void Text_can_target_one_pilot()
    {
        _host.Pilots.Add(P("Ann"));
        var s = Loaded("on('x', function(e) text('a', 'hello', e.pilot) text('a', nil, e.pilot) end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann"))));
        Assert.Equal(["Text 64 hello 3", "Text 64 <clear> 3"], _host.Calls);
    }

    [Fact]
    public void Clearing_a_name_never_used_does_nothing()
    {
        var s = Loaded("on('x', function() text('never', nil) end)");
        s.Raise(GameEvent.Of("x"));
        Assert.Empty(_host.Calls);
    }

    [Fact]
    public void Hud_names_run_out_after_64()
    {
        var s = Loaded("on('x', function() for i = 1, 70 do text('n' .. i, 'v') end end) on('y', function() text('n64', 'w') end)");
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(20, _host.Calls.Count);   // only 20 drawn this second, but all 64 names got their ids
        Assert.Contains("too many HUD lines", s.Log[^1]);
        _now = _now.AddSeconds(1);
        s.Raise(GameEvent.Of("y"));
        Assert.Equal("Text 127 w all", _host.Calls[^1]);
    }

    [Fact]
    public void Text_and_timer_with_one_name_are_two_lines()
    {
        Loaded("text('a', 'x') timer('a'):start(5)");
        Assert.Equal(["Text 64 x all", "TimerShow 65 a 5"], _host.Calls);
    }

    [Fact]
    public void Score_win_end_round_pay_pass_through()
    {
        _host.Pilots.Add(P("Ann"));
        var s = Loaded("""
            on('x', function(e)
              score(1, 2, 'held the hill') score(1, 3) win(1, 'Blue!') win(nil, 'Draw') pay(0, 50) pay(e.pilot, 7) end_round()
            end)
            on('round.ended', function() log('over') end)
            """);
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann"))));
        Assert.Equal(["Score 1 2 held the hill", "Score 1 3 ", "Win 1 Blue!", "Win none Draw", "PayTeam 0 50", "PayPilot 3 7", "EndRound"], _host.Calls);
        Assert.EndsWith(" over", s.Log[^1]);
    }

    [Theory]
    [InlineData("pay(0, 0)")] [InlineData("pay(0, 100001)")] [InlineData("pay(10000, 5)")] [InlineData("pay(-1, 5)")]
    [InlineData("pay('a', 5)")] [InlineData("pay({}, 5)")] [InlineData("pay(1)")] [InlineData("pay(0, 0/0)")]
    [InlineData("score(10000, 1)")] [InlineData("score(1, 'x')")] [InlineData("score(1, 1000001)")]
    [InlineData("win('x', 'y')")] [InlineData("win(1)")] [InlineData("win(20000, 'y')")]
    [InlineData("announce()")] [InlineData("announce({})")] [InlineData("message()")] [InlineData("message({}, 'x')")]
    [InlineData("banner('a', 'red')")] [InlineData("banner('a', -1)")] [InlineData("text(5, 'x')")] [InlineData("text('a', {})")]
    [InlineData("team_score('x')")] [InlineData("setting(1)")] [InlineData("pilot_named()")]
    public void Bad_arguments_are_script_errors_and_nothing_reaches_the_host(string code)
    {
        var s = new ArenaScript("#test", _host, new NoData(), () => _now, () => 0);
        Assert.StartsWith("game.lua line 1: ", s.Load(code));
        Assert.Empty(_host.Calls);
    }

    [Fact]
    public void Bad_arguments_can_be_caught_with_pcall()
    {
        var s = Loaded("local ok, err = pcall(pay, 0, 0) log(ok, err)");
        Assert.Contains(" false ", s.Log[^1]);
        Assert.Empty(_host.Calls);
    }

    [Fact]
    public void Reads_are_snapshots()
    {
        _host.Pilots.Add(P("Ann", 1));
        _host.Pilots.Add(P("Bo", 2));
        var s = Loaded("""
            on('x', function()
              local a = players()
              local before = #a
              local ok = pcall(function() a[1].x = 99 end)
              local b = players()
              log(before, #a, #b, b[1].name, b[1].x, ok)
            end)
            """);
        s.Raise(GameEvent.Of("x"));
        Assert.EndsWith(" 2 2 2 Ann 100 false", s.Log[^1]);

        _host.Pilots.RemoveAt(0);   // a later call sees the new roster
        s.Raise(GameEvent.Of("x"));
        Assert.EndsWith(" 1 1 1 Bo 100 false", s.Log[^1]);
    }

    [Fact]
    public void Reads_return_pilots_teams_labels_and_settings()
    {
        _host.Pilots.Add(P("Ann", 1));
        _host.Pilots.Add(P("Bo", 2, 2));
        _host.Score1 = 10;
        _host.LabelList.AddRange(["hill", "base"]);
        _host.Settings[("GameMode", "Lives")] = "5";
        var s = Loaded("""
            on('x', function()
              local bo = pilot_named('bo')
              log(bo.id, bo.team, pilot_named('nobody'))
              log(team_score(2), team_score(0))
              local l = labels()
              log(#l, l[1], l[2])
              log(setting('GameMode', 'Lives'), setting('GameMode', 'Nope'))
              message(bo, 'hi')
            end)
            """);
        s.Raise(GameEvent.Of("x"));
        Assert.EndsWith(" 2 2 nil", s.Log[^4]);
        Assert.EndsWith(" 12 10", s.Log[^3]);
        Assert.EndsWith(" 2 hill base", s.Log[^2]);
        Assert.EndsWith(" 5 nil", s.Log[^1]);
        Assert.Equal(["MessageTo 2 hi"], _host.Calls);
    }

    [Fact]
    public void Events_inside_handlers_are_queued()
    {
        var s = Loaded("""
            on('go', function() log('a start') end_round() log('a end') end)
            on('round.ended', function() log('ended') end)
            """);
        s.Raise(GameEvent.Of("go"));
        var order = s.Log.Select(l => l[9..]).ToArray();
        Assert.Equal(["a start", "a end", "ended"], order);
    }

    [Fact]
    public void Queue_overflow_is_dropped_with_one_line()
    {
        var s = Loaded("""
            local n = 0
            on('go', function() for i = 1, 20 do end_round() end end)
            on('round.ended', function() n = n + 1 log('ended', n) end)
            """);
        s.Raise(GameEvent.Of("go"));
        Assert.Equal(20, Count(_host.Calls, "EndRound"));
        Assert.Equal(16, Count(s.Log, " ended "));
        Assert.EndsWith(" ended 16", s.Log.Last(l => l.Contains(" ended ")));
        Assert.Equal(1, Count(s.Log, "events dropped"));
    }

    [Fact]
    public void A_host_that_throws_is_logged_and_the_script_goes_on()
    {
        var s = Loaded("on('x', function() announce('a') log('after') end) on('y', function() log('y ran') end)");
        _host.Throw = new InvalidOperationException("boom");
        s.Raise(GameEvent.Of("x"));
        Assert.True(s.On);
        Assert.Contains(s.Log, l => l.Contains("Announce failed (InvalidOperationException)"));
        Assert.Contains(s.Log, l => l.EndsWith(" after"));   // the handler carried on past the failed call
        _host.Throw = null;
        s.Raise(GameEvent.Of("y"));
        Assert.EndsWith(" y ran", s.Log[^1]);
    }

    [Fact]
    public void A_host_read_that_throws_is_logged_too()
    {
        var host = new ThrowingReads();
        var s = new ArenaScript("#test", host, new NoData(), () => _now, () => 0);
        Assert.Null(s.Load("on('x', function() local p = players() log(#p, setting('a', 'b'), team_score(1), #labels(), pilot_named('x')) end)"));
        s.Raise(GameEvent.Of("x"));
        Assert.True(s.On);
        Assert.EndsWith(" 0 nil 0 0 nil", s.Log[^1]);
        Assert.Contains(s.Log, l => l.Contains("Players failed"));
    }

    private sealed class ThrowingReads : IScriptHost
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
        public IReadOnlyList<ScriptPilot> Players() => throw new InvalidOperationException();
        public ScriptPilot? Pilot(int id) => throw new InvalidOperationException();
        public int TeamScore(short team) => throw new InvalidOperationException();
        public IReadOnlyList<string> Labels() => throw new InvalidOperationException();
        public void MoveObject(short id, int x, int y, double seconds) => throw new InvalidOperationException();
        public void Warp(int pilotId, int x, int y) => throw new InvalidOperationException();
        public IReadOnlyList<ScriptPoint> Points(string name) => throw new InvalidOperationException();
        public string? Setting(string section, string key) => throw new InvalidOperationException();
    }

    [Fact]
    public void Unload_clears_the_script_hud()
    {
        var s = Loaded("text('a', 'x') timer('t'):start(30)");
        _host.Calls.Clear();
        s.Unload();
        Assert.Equal(["Text 64 <clear> all", "TimerClear 65"], _host.Calls.OrderBy(c => c).ToArray());
    }

    [Fact]
    public void Reload_clears_old_hud_the_new_script_does_not_own()
    {
        var s = Loaded("text('a', 'x') text('b', 'y') timer('t'):start(30) timer('u'):start(30)");
        _host.Calls.Clear();
        Assert.Null(s.Load("text('a', 'new')"));   // owns text id 64 only
        Assert.Equal(["Text 64 new all", "Text 65 <clear> all", "TimerClear 66", "TimerClear 67"], _host.Calls.OrderBy(c => c.StartsWith("Text 64") ? 0 : 1).ThenBy(c => c).ToArray());
        Assert.DoesNotContain("Text 64 <clear> all", _host.Calls);
        _now = _now.AddSeconds(60);
        s.Tick();
        Assert.DoesNotContain(s.Log, l => l.Contains("ended"));   // the old timers are gone, no stray events
    }

    [Fact]
    public void Failed_load_draws_nothing()
    {
        var s = Loaded("text('a', 'x')");
        _host.Calls.Clear();
        var error = s.Load("text('p', 'q') text('a', 'mine') timer('y'):start(5) error('no')");
        Assert.StartsWith("game.lua line 1:", error);
        Assert.Empty(_host.Calls);   // what a failed top level drew is never shown, so the running script's lines stay as they were
        Assert.Equal(new Dictionary<byte, string> { [64] = "x" }, _host.Texts);
        Assert.Empty(_host.Timers);
        Assert.True(s.On);
    }

    [Fact]
    public void Reload_moves_a_new_name_off_an_id_the_old_script_used()
    {
        var s = Loaded("text('a', 'x')");   // text at 64
        _host.Calls.Clear();
        Assert.Null(s.Load("timer('t'):start(9)"));   // a new name: 65, and the old line at 64 goes
        Assert.Equal(["Text 64 <clear> all", "TimerShow 65 t 9"], _host.Calls);
    }

    [Fact]
    public void Reload_keeps_each_name_on_its_id()
    {
        var s = Loaded("text('a', 'x') text('b', 'y')");
        _host.Calls.Clear();
        Assert.Null(s.Load("text('b', 'z') text('c', 'w')"));   // b keeps 65; c avoids 64 while the old script's line is there
        Assert.Equal(["Text 64 <clear> all", "Text 65 z all", "Text 66 w all"], _host.Calls);
        Assert.Equal(new Dictionary<byte, string> { [65] = "z", [66] = "w" }, _host.Texts);
    }

    [Fact]
    public void Reload_with_other_names_leaves_nothing_stale_in_either_store()
    {
        var s = Loaded("text('a', 'x') timer('b'):start(30)");   // text 64, timer 65
        Assert.Null(s.Load("timer('c'):start(9) text('d', 'y')"));
        Assert.Equal(["y"], _host.Texts.Values);
        Assert.Equal(["c"], _host.Timers.Values);
        Assert.Empty(_host.Texts.Keys.Intersect(_host.Timers.Keys));
        s.Unload();
        Assert.Empty(_host.Texts);
        Assert.Empty(_host.Timers);
    }

    [Fact]
    public void Reload_that_must_reuse_an_id_for_another_kind_clears_the_old_kind_first()
    {
        // 64 names in the old script: the new one has no free id, so its timer takes 64 from the old text line.
        var s = Loaded("on('x', function(e) for i = e.a, e.a + 15 do text('n' .. i, 'x') end end)");
        for (var a = 1; a <= 64; a += 16)
        {
            s.Raise(GameEvent.Of("x", ("a", a)));
            _now = _now.AddSeconds(1);   // HUD actions are limited per second
        }
        Assert.Equal(64, _host.Texts.Count);
        Assert.Null(s.Load("timer('t'):start(9)"));
        Assert.Equal(new Dictionary<byte, string> { [64] = "t" }, _host.Timers);
        Assert.Empty(_host.Texts);
        var clear = _host.Calls.IndexOf("Text 64 <clear> all");
        Assert.True(clear >= 0 && clear < _host.Calls.IndexOf("TimerShow 64 t 9"));
    }

    [Fact]
    public void Actions_do_nothing_after_the_host_unloads_the_script_mid_handler()
    {
        var s = Loaded("on('x', function() end_round() text('a', 'late') timer('t'):start(5) announce('late') end)");
        _host.OnEndRound = s.Unload;
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(["EndRound"], _host.Calls);
    }

    [Fact]
    public void Reference_lists_every_global()
    {
        var standard = new HashSet<string>();
        var budget = new ScriptBudget();
        foreach (var p in ScriptSandbox.Create(budget).Globals.Pairs)
            if (p.Value.Type is DataType.Function or DataType.ClrFunction) standard.Add(p.Key.String);

        var s = Loaded("""
            local names = {}
            for k, v in pairs(_G) do if type(v) == 'function' then names[#names + 1] = k end end
            table.sort(names)
            for _, n in ipairs(names) do log(n) end
            """);
        var globals = s.Log.Select(l => l[9..]).Where(n => !standard.Contains(n)).Order().ToArray();
        var reference = ScriptApi.Reference.Select(r => r.Name).Order().ToArray();
        Assert.Equal(globals, reference);
        Assert.Equal(reference.Length, reference.Distinct().Count());
        Assert.All(ScriptApi.Reference, r => Assert.False(string.IsNullOrWhiteSpace(r.Doc)));
        Assert.Contains("announce", reference);
        Assert.Contains("every", reference);
    }
}
