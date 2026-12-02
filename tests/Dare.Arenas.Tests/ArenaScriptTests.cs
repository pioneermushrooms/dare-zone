using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Tests;

public class ArenaScriptTests
{
    private sealed class FakeData : IScriptDataStore
    {
        public Dictionary<(string, long?), string> Rows { get; } = [];
        public string? Load(string arena, long? person) => Rows.GetValueOrDefault((arena, person));
        public void Save(string arena, long? person, string? name, string json) => Rows[(arena, person)] = json;
        public IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n) => [];
        public IReadOnlyList<long> Persons(string arena) => [];
    }

    private DateTime _now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    // Zero call time by default so a loaded machine cannot trip the per-second time budget; pass callMs or realTime: true to opt in.
    private ArenaScript Make(Func<double>? callMs = null, bool realTime = false) => new("#test", new FakeScriptHost(), new FakeData(), () => _now, realTime ? null : callMs ?? (() => 0));

    private static ScriptPilot P(string name, int id = 1) => new(id, name, 1, 0, 100, 200, 5, 0, 3, 2, 42);

    private static ArenaScript Loaded(ArenaScript s, string source)
    {
        Assert.Null(s.Load(source));
        return s;
    }

    [Fact]
    public void Handler_gets_payload()
    {
        var s = Loaded(Make(), "on('flag.captured', function(e) log(e.pilot.name, e.team) end)");
        s.Raise(GameEvent.Of("flag.captured", ("pilot", P("Ann")), ("team", (short)1)));
        Assert.EndsWith(" Ann 1", s.Log[^1]);
    }

    [Fact]
    public void Pilot_tables_and_lists_have_all_fields()
    {
        var s = Loaded(Make(), """
            on('x', function(e)
              local p = e.pilot
              log(p.id, p.name, p.ship, p.team, p.x, p.y, p.bounty, p.flags, p.kills, p.deaths)
              log(#e.pilots, e.pilots[2].name, #e.teams, e.teams[1], e.none == nil, e.word)
              local n = 0 for k, v in pairs(e) do n = n + 1 end
              local m = 0 for i, v in ipairs(e.pilots) do m = m + 1 end
              log(n, m)
            end)
            """);
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 7)),
            ("pilots", (IReadOnlyList<ScriptPilot>)[P("Bo", 1), P("Cy", 2)]),
            ("teams", (IReadOnlyList<short>)[(short)3, (short)4]), ("none", null), ("word", "hi")));
        Assert.EndsWith(" 7 Ann 1 0 100 200 5 0 3 2", s.Log[^3]);
        Assert.EndsWith(" 2 Cy 2 3 true hi", s.Log[^2]);
        Assert.EndsWith(" 4 2", s.Log[^1]);
    }

    [Fact]
    public void Log_lines_have_the_clock_time()
    {
        var s = Loaded(Make(), "log('hello', 3, true, nil)");
        Assert.Equal("12:00:00 hello 3 true nil", s.Log[^1]);
    }

    [Fact]
    public void Now_is_unix_seconds_from_the_clock()
    {
        var s = Loaded(Make(), "log(now())");
        Assert.EndsWith(" " + new DateTimeOffset(_now).ToUnixTimeSeconds(), s.Log[^1]);
    }

    [Fact]
    public void Compile_error_keeps_old_script()
    {
        var s = Loaded(Make(), "on('a', function() log('good') end)");
        var err = s.Load("on(");
        Assert.NotNull(err);
        Assert.StartsWith("game.lua line 1: ", err);
        s.Raise(GameEvent.Of("a"));
        Assert.EndsWith(" good", s.Log[^1]);
    }

    [Fact]
    public void Runtime_error_in_the_chunk_keeps_old_script()
    {
        var s = Loaded(Make(), "on('a', function() log('good') end)");
        var err = s.Load("on('a', function() log('bad') end)\n\nerror('boom')");
        Assert.NotNull(err);
        Assert.StartsWith("game.lua line 3: ", err);
        Assert.Contains("boom", err);
        s.Raise(GameEvent.Of("a"));
        Assert.EndsWith(" good", s.Log[^1]);
        Assert.Equal(1, s.Stats.Handlers);
    }

    [Fact]
    public void Runtime_error_logs_line_and_continues()
    {
        var s = Loaded(Make(), "on('a', function()\n  log('start')\n  local x = nil + 1\nend)");
        s.Raise(GameEvent.Of("a"));
        Assert.Contains("game.lua line 3: ", s.Log[^1]);
        s.Raise(GameEvent.Of("a"));
        Assert.EndsWith(" start", s.Log[^2]);
        Assert.True(s.On);
    }

    [Fact]
    public void Payload_is_read_only()
    {
        var s = Loaded(Make(), """
            on('a', function(e) e.team = 5 end)
            on('b', function(e) setmetatable(e, nil) end)
            on('c', function(e) local f, t = pairs(e) t.team = 9 end)
            on('d', function(e) log(e.team) end)
            """);
        var ev = GameEvent.Of("a", ("team", (short)1));
        s.Raise(ev);
        Assert.Contains("read-only", s.Log[^1]);
        s.Raise(GameEvent.Of("b", ("team", (short)1)));
        Assert.Contains("game.lua line 2: ", s.Log[^1]);
        s.Raise(GameEvent.Of("c", ("team", (short)1)));
        Assert.Contains("game.lua line 3: ", s.Log[^1]);
        s.Raise(GameEvent.Of("d", ("team", (short)1)));
        Assert.EndsWith(" 1", s.Log[^1]);
        Assert.True(s.On);
    }

    [Fact]
    public void Three_overruns_switch_off()
    {
        var s = Loaded(Make(), "on('a', function() while true do end end) on('b', function() log('b') end)");
        var reasons = new List<string>();
        s.SwitchedOff += reasons.Add;
        s.Raise(GameEvent.Of("a"));
        Assert.Contains(s.Log, l => l.Contains("stopped: too many steps"));
        s.Raise(GameEvent.Of("a"));
        Assert.True(s.On);
        s.Raise(GameEvent.Of("a"));
        Assert.False(s.On);
        Assert.Equal(["used too much time"], reasons);
        Assert.Equal("used too much time", s.OffReason);
        var lines = s.Log.Count;
        s.Raise(GameEvent.Of("b"));
        s.Raise(GameEvent.Of("a"));
        s.Tick();
        Assert.Equal(lines, s.Log.Count);
        Assert.Single(reasons);
    }

    [Fact]
    public void Allocation_stop_counts_as_an_overrun()
    {
        var s = Loaded(Make(), "on('a', function() local t = {} for i = 1, 20 do t[i] = string.rep('x', 1000000) end end)");
        s.Raise(GameEvent.Of("a"));
        Assert.Contains(s.Log, l => l.Contains("stopped: allocated too much memory"));
        Assert.Equal(1, s.Stats.Overruns);
    }

    [Fact]
    public void Overruns_age_out()
    {
        var s = Loaded(Make(), "on('a', function() while true do end end)");
        s.Raise(GameEvent.Of("a"));
        s.Raise(GameEvent.Of("a"));
        Assert.Equal(2, s.Stats.Overruns);
        _now = _now.AddSeconds(61);
        Assert.Equal(0, s.Stats.Overruns);
        s.Raise(GameEvent.Of("a"));
        Assert.True(s.On);
        Assert.Equal(1, s.Stats.Overruns);
    }

    [Fact]
    public void Slow_handlers_add_up()
    {
        // Each call is reported as taking 5 ms: four fit in the 20 ms second, the fifth goes over.
        var s = Loaded(Make(callMs: () => 5), "on('a', function() end)");
        for (var i = 0; i < 3; i++) s.Raise(GameEvent.Of("a"));
        // The load chunk counted too: 4 × 5 ms = 20 ms, not over.
        Assert.Equal(0, s.Stats.Overruns);
        Assert.Equal(20, s.Stats.MsLastSecond);
        s.Raise(GameEvent.Of("a"));
        Assert.Equal(1, s.Stats.Overruns);
        s.Raise(GameEvent.Of("a"));
        s.Raise(GameEvent.Of("a"));
        Assert.Equal(1, s.Stats.Overruns); // one overrun per window
        _now = _now.AddSeconds(1);
        for (var i = 0; i < 4; i++) s.Raise(GameEvent.Of("a"));
        Assert.Equal(1, s.Stats.Overruns);
        Assert.True(s.On);
    }

    [Fact]
    public void Real_time_is_measured()
    {
        var s = Loaded(Make(realTime: true), "on('a', function() local n = 0 for i = 1, 20000 do n = n + i end end)");
        s.Raise(GameEvent.Of("a"));
        Assert.True(s.Stats.MsLastSecond > 0);
    }

    [Fact]
    public void After_and_every()
    {
        var s = Loaded(Make(), "after(2, function() log('after') end) every(1, function() log('every') end)");
        int Count(string w) => s.Log.Count(l => l.EndsWith(" " + w));
        s.Tick();
        Assert.Equal(0, Count("after") + Count("every"));
        _now = _now.AddSeconds(1);
        s.Tick();
        Assert.Equal((0, 1), (Count("after"), Count("every")));
        _now = _now.AddSeconds(0.5);
        s.Tick();
        Assert.Equal((0, 1), (Count("after"), Count("every")));
        _now = _now.AddSeconds(0.5);
        s.Tick();
        Assert.Equal((1, 2), (Count("after"), Count("every")));
        _now = _now.AddSeconds(5);
        s.Tick();
        Assert.Equal((1, 3), (Count("after"), Count("every")));

        var e = Make().Load("every(0.5, function() end)");
        Assert.Contains("at least 1 second", e);
        e = Make().Load("for i = 1, 9 do every(1, function() end) end");
        Assert.Contains("at most 8", e);
    }

    [Fact]
    public void Timer_errors_are_logged()
    {
        var s = Loaded(Make(), "every(1, function()\n  error('tick fail')\nend)");
        _now = _now.AddSeconds(1);
        s.Tick();
        Assert.Contains("game.lua line 2: ", s.Log[^1]);
        Assert.Contains("tick fail", s.Log[^1]);
    }

    [Fact]
    public void Unload_stops_everything()
    {
        var s = Loaded(Make(), "after(1, function() log('ran') end) on('a', function() log('a') end)");
        s.Unload();
        s.Unload();
        _now = _now.AddSeconds(2);
        s.Tick();
        s.Raise(GameEvent.Of("a"));
        Assert.DoesNotContain(s.Log, l => l.EndsWith(" ran") || l.EndsWith(" a"));
        Assert.False(s.On);
        s.Dispose();
    }

    [Fact]
    public void Memory_cap_switches_off()
    {
        // Each call keeps two 600,000-character strings (about 2.4 MB real, about 4.8 MB allocated):
        // under 8 MB per call, but the kept estimate passes 16 MB after a few calls.
        var s = Loaded(Make(), "local t = {} on('a', function() t[#t + 1] = string.rep('x', 600000) t[#t + 1] = string.rep('y', 600000) end)");
        var reasons = new List<string>();
        s.SwitchedOff += reasons.Add;
        for (var i = 0; i < 10 && s.On; i++)
        {
            s.Raise(GameEvent.Of("a"));
            _now = _now.AddSeconds(10);
        }
        Assert.False(s.On);
        Assert.Equal(["uses too much memory"], reasons);
        Assert.True(s.Stats.MemoryEstimate > 16L << 20);
    }

    [Fact]
    public void Memory_is_checked_at_most_every_10_seconds()
    {
        var s = Loaded(Make(), "local t = {} on('a', function() t[#t + 1] = string.rep('x', 600000) t[#t + 1] = string.rep('y', 600000) end)");
        for (var i = 0; i < 4; i++) s.Raise(GameEvent.Of("a"));
        // Only the first allocating call was checked; the rest wait for the 10 s mark.
        Assert.True(s.On);
        _now = _now.AddSeconds(10);
        s.Tick();
        Assert.False(s.On);
        Assert.Equal("uses too much memory", s.OffReason);
    }

    [Fact]
    public void Memory_kept_a_little_at_a_time_still_switches_off()
    {
        // Each call keeps one 150,000-character string (about 600 KB allocated): never over 1 MB in one call,
        // but the kept total passes 16 MB in well under a minute.
        var s = Loaded(Make(() => 0.1), "t = {} every(1, function() t[#t + 1] = string.rep('x', 150000) .. #t end)");
        for (var i = 0; i < 120 && s.On; i++)
        {
            _now = _now.AddSeconds(1);
            s.Tick();
        }
        Assert.False(s.On);
        Assert.Equal("uses too much memory", s.OffReason);
    }

    [Fact]
    public void Memory_kept_in_pilot_data_counts()
    {
        // pilot.data is not reachable from the globals; over 4 KB it can't be saved, so it is never let go either.
        var host = new FakeScriptHost();
        host.Pilots.Add(P("Ann"));
        var s = new ArenaScript("#test", host, new FakeData(), () => _now, () => 0.1);
        Assert.Null(s.Load("on('k', function(e) local d = e.pilot.data d.junk = d.junk or {} d.junk[#d.junk + 1] = string.rep('x', 150000) .. #d.junk end)"));
        for (var i = 0; i < 120 && s.On; i++)
        {
            _now = _now.AddSeconds(1);
            s.Raise(GameEvent.Of("k", ("pilot", P("Ann"))));
            s.Tick();
        }
        Assert.False(s.On);
        Assert.Equal("uses too much memory", s.OffReason);
    }

    [Fact]
    public void Memory_kept_in_a_guest_table_counts()
    {
        var host = new FakeScriptHost();
        var guest = new ScriptPilot(5, "Guest", 1, 0, 0, 0, 0, 0, 0, 0, null);
        host.Pilots.Add(guest);
        var s = new ArenaScript("#test", host, new FakeData(), () => _now, () => 0.1);
        Assert.Null(s.Load("on('k', function(e) local d = e.pilot.data d[#d + 1] = string.rep('x', 150000) .. #d end)"));
        for (var i = 0; i < 120 && s.On; i++)
        {
            _now = _now.AddSeconds(1);
            s.Raise(GameEvent.Of("k", ("pilot", guest)));
            s.Tick();
        }
        Assert.False(s.On);
        Assert.Equal("uses too much memory", s.OffReason);
    }

    [Fact]
    public void Reload_does_not_reset_the_overrun_count()
    {
        const string spin = "on('spin', function() while true do end end)";
        var s = Loaded(Make(() => 0.1), spin);
        s.Raise(GameEvent.Of("spin"));
        s.Raise(GameEvent.Of("spin"));
        Assert.Null(s.Load(spin));   // a reload within the minute keeps the two overruns
        Assert.Equal(2, s.Stats.Overruns);
        s.Raise(GameEvent.Of("spin"));
        Assert.False(s.On);
        Assert.Equal("used too much time", s.OffReason);
    }

    [Fact]
    public void A_top_level_stopped_by_the_budget_counts_as_an_overrun()
    {
        var s = Loaded(Make(() => 0.1), "log('ok')");
        var reasons = new List<string>();
        s.SwitchedOff += reasons.Add;
        Assert.Contains("too many steps", s.Load("while true do end"));
        Assert.Contains("too many steps", s.Load("while true do end"));
        Assert.True(s.On);   // the old script still runs
        Assert.Equal(2, s.Stats.Overruns);
        Assert.Contains("too many steps", s.Load("while true do end"));
        Assert.False(s.On);
        Assert.Equal(["used too much time"], reasons);
    }

    [Fact]
    public void Budget_stopped_loads_switch_off_even_with_nothing_running()
    {
        var s = Make(() => 0.1);
        var reasons = new List<string>();
        s.SwitchedOff += reasons.Add;
        for (var i = 0; i < 3; i++) Assert.NotNull(s.Load("while true do end"));
        Assert.Equal(["used too much time"], reasons);
        Assert.Equal("used too much time", s.OffReason);
    }

    [Fact]
    public void Log_lines_have_no_control_characters()
    {
        var s = Loaded(Make(), "log('a\\nb\\0c\\rd\\te\\27[2J')");
        Assert.EndsWith(" a b c d e [2J", s.Log[^1]);
        Assert.DoesNotContain(s.Log[^1], char.IsControl);
    }

    [Fact]
    public void Script_errors_in_the_log_have_no_control_characters()
    {
        var s = Loaded(Make(), "on('x', function() error('bad\\nline') end)");
        s.Raise(GameEvent.Of("x"));
        Assert.Contains("bad line", s.Log[^1]);
    }

    [Fact]
    public void No_handler_runs_once_the_second_is_over_its_time()
    {
        var s = Loaded(Make(() => 25), "on('x', function() log('ran') end) every(1, function() log('tick') end)");
        _now = _now.AddSeconds(1);   // the load's own 25 ms used up its second
        s.Raise(GameEvent.Of("x"));   // 25 ms: over the 20 ms for this second
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(1, s.Log.Count(l => l.EndsWith(" ran")));
        _now = _now.AddSeconds(1);
        s.Raise(GameEvent.Of("x"));   // a new second
        Assert.Equal(2, s.Log.Count(l => l.EndsWith(" ran")));
        s.Tick();                     // the every timer is due, but this second is already over
        Assert.DoesNotContain(s.Log, l => l.EndsWith(" tick"));
        _now = _now.AddSeconds(1);
        s.Tick();
        Assert.Contains(s.Log, l => l.EndsWith(" tick"));
    }

    [Fact]
    public void A_script_timer_that_ends_while_the_second_is_over_its_time_ends_next_tick()
    {
        var s = Loaded(Make(() => 25), "timer('t'):start(1) on('timer.ended:t', function() log('ended') end) on('x', function() end)");
        _now = _now.AddSeconds(1);
        s.Raise(GameEvent.Of("x"));   // uses this second's time
        s.Tick();
        Assert.DoesNotContain(s.Log, l => l.EndsWith(" ended"));
        _now = _now.AddSeconds(1);
        s.Tick();
        Assert.Contains(s.Log, l => l.EndsWith(" ended"));
    }

    [Fact]
    public void Log_keeps_200_lines()
    {
        var s = Loaded(Make(), "for i = 1, 250 do log('line', i) end");
        Assert.Equal(200, s.Log.Count);
        Assert.EndsWith(" line 51", s.Log[0]);
        Assert.EndsWith(" line 250", s.Log[^1]);
    }

    [Fact]
    public void Script_over_64_KB_is_refused()
    {
        var s = Make();
        var err = s.Load(new string('-', 65537));
        Assert.Contains("64 KB", err);
        Assert.Null(s.Load(new string('-', 65536)));
    }

    [Fact]
    public void Successful_load_replaces_handlers_and_timers()
    {
        var s = Loaded(Make(), "on('a', function() log('one') end) every(1, function() log('tick1') end)");
        Loaded(s, "on('a', function() log('two') end)");
        s.Raise(GameEvent.Of("a"));
        _now = _now.AddSeconds(2);
        s.Tick();
        Assert.DoesNotContain(s.Log, l => l.EndsWith(" one") || l.EndsWith(" tick1"));
        Assert.EndsWith(" two", s.Log[^1]);
        Assert.Equal(1, s.Stats.Handlers);
    }

    // ---- Fix round 1 ----

    [Theory]
    [InlineData("paren")]
    [InlineData("brace")]
    [InlineData("function")]
    [InlineData("do")]
    [InlineData("if")]
    [InlineData("index")]
    public void Deeply_nested_source_is_refused_not_crashed(string kind)
    {
        const int n = 2900;
        var src = kind switch
        {
            "paren" => "local x = " + new string('(', 30000) + "1" + new string(')', 30000),
            "brace" => "local x = " + string.Concat(Enumerable.Repeat("{", 30000)) + string.Concat(Enumerable.Repeat("}", 30000)),
            "function" => "local x = " + string.Concat(Enumerable.Repeat("function() return ", n)) + "1" + string.Concat(Enumerable.Repeat(" end", n)),
            "do" => string.Concat(Enumerable.Repeat("do ", 9000)) + string.Concat(Enumerable.Repeat("end ", 9000)),
            "if" => string.Concat(Enumerable.Repeat("if true then ", 3700)) + string.Concat(Enumerable.Repeat("end ", 3700)),
            "index" => "local x = a" + string.Concat(Enumerable.Repeat("[", 30000)) + "1" + string.Concat(Enumerable.Repeat("]", 30000)),
            _ => throw new ArgumentException(kind),
        };
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(src) <= ArenaScript.MaxSourceBytes);
        var s = Make();
        var err = s.Load(src);
        Assert.NotNull(err);
        Assert.StartsWith("game.lua", err);
    }

    [Theory]
    [InlineData("not")]
    [InlineData("minus")]
    [InlineData("pow")]
    [InlineData("concat")]
    public void Long_operator_chains_do_not_crash_the_parser(string kind)
    {
        // The nesting scan can't see these; the big parse stack must hold them. Either result is fine, a crash is not.
        var src = kind switch
        {
            "not" => "local x = " + string.Concat(Enumerable.Repeat("not ", 16000)) + "1",
            "minus" => "local x = " + string.Concat(Enumerable.Repeat("- ", 30000)) + "1",
            "pow" => "local x = 1" + string.Concat(Enumerable.Repeat("^1", 30000)),
            _ => "local x = 'a'" + string.Concat(Enumerable.Repeat("..'a'", 10000)),
        };
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(src) <= ArenaScript.MaxSourceBytes);
        var err = Make().Load(src);
        Assert.True(err == null || err.StartsWith("game.lua"));
    }

    [Fact]
    public void Reasonable_nesting_still_loads()
    {
        var src = "local x = " + new string('(', 50) + "1" + new string(')', 50) + "\nlocal t = {{{{{{{{{{}}}}}}}}}}";
        Assert.Null(Make().Load(src));
    }

    [Fact]
    public void Load_of_garbage_returns_an_error_string()
    {
        Assert.NotNull(Make().Load("\u0000\u0001 \\x"));
    }

    [Fact]
    public void Many_slow_handlers_stop_after_the_window_is_over()
    {
        var s = Loaded(Make(callMs: () => 25), "local n = 0\n" + string.Concat(Enumerable.Repeat("on('a', function() n = n + 1 log('ran', n) end)\n", 200)));
        _now = _now.AddSeconds(1); // a fresh second: the load chunk's 25 ms is not in it
        s.Raise(GameEvent.Of("a"));
        Assert.Equal(1, s.Log.Count(l => System.Text.RegularExpressions.Regex.IsMatch(l, @" ran \d+$")));
        Assert.Contains(s.Log, l => l.Contains("ran out of time"));
        Assert.Equal(1, s.Stats.Overruns);
    }

    [Fact]
    public void Re_raise_loop_is_capped()
    {
        var s = Make();
        var raises = 0;
        s.SetNativeForTest("again", () => { raises++; s.Raise(GameEvent.Of("a")); });
        Loaded(s, "on('a', function() again() end)");
        s.Raise(GameEvent.Of("a"));
        Assert.InRange(raises, 1, ArenaScript.MaxChained + 1);
        Assert.Contains(s.Log, l => l.Contains("too many chained events"));
        Assert.True(s.On);
        // the queue is empty afterwards: a fresh Raise starts a fresh chain
        raises = 0;
        s.Raise(GameEvent.Of("a"));
        Assert.InRange(raises, 1, ArenaScript.MaxChained + 1);
    }

    [Fact]
    public void Re_raise_loop_stops_when_the_window_is_over()
    {
        var s = Make(callMs: () => 25);
        var raises = 0;
        s.SetNativeForTest("again", () => { raises++; s.Raise(GameEvent.Of("a")); });
        Loaded(s, "on('a', function() again() end)");
        _now = _now.AddSeconds(1);   // the load's own 25 ms used up its second
        s.Raise(GameEvent.Of("a"));
        Assert.Equal(1, raises);
        Assert.Contains(s.Log, l => l.Contains("ran out of time"));
    }

    [Fact]
    public void Slow_timers_stop_after_the_window_is_over()
    {
        var s = Loaded(Make(callMs: () => 25), "n = 0\n" + string.Concat(Enumerable.Repeat("after(1, function() n = n + 1 log('t', n) end)\n", 20)));
        _now = _now.AddSeconds(2);
        s.Tick();
        Assert.Equal(1, s.Log.Count(l => l.Contains(" t ")));
        Assert.Contains(s.Log, l => l.Contains("ran out of time"));
    }

    [Fact]
    public void Unsupported_payload_field_is_logged_and_skipped()
    {
        var s = Loaded(Make(), "on('a', function() log('ran') end) on('b', function() log('b') end)");
        s.Raise(GameEvent.Of("a", ("bad", new object())));
        Assert.DoesNotContain(s.Log, l => l.EndsWith(" ran"));
        Assert.Contains(s.Log, l => l.Contains("can't be given to a script"));
        s.Raise(GameEvent.Of("b"));
        Assert.EndsWith(" b", s.Log[^1]);
        Assert.True(s.On);
    }

    [Fact]
    public void Throwing_SwitchedOff_subscriber_does_not_escape()
    {
        var s = Make();
        s.SwitchedOff += _ => throw new InvalidOperationException("boom");
        Loaded(s, "on('a', function() while true do end end)");
        for (var i = 0; i < 3; i++) s.Raise(GameEvent.Of("a"));
        Assert.False(s.On);
        Assert.Contains(s.Log, l => l.Contains("switch-off listener failed"));
    }

    [Fact]
    public void SwitchedOff_subscriber_may_call_back_in()
    {
        var s = Make();
        string? loadResult = null;
        var raised = false;
        s.SwitchedOff += _ => { s.Raise(GameEvent.Of("a")); loadResult = s.Load("log('x')"); s.Unload(); raised = true; };
        Loaded(s, "on('a', function() while true do end end)");
        for (var i = 0; i < 3; i++) s.Raise(GameEvent.Of("a"));
        Assert.True(raised);
        Assert.NotNull(loadResult);
        Assert.False(s.On);
    }

    [Fact]
    public void Failed_load_clears_queued_events()
    {
        var s = Make();
        s.SetNativeForTest("raiseA", () => s.Raise(GameEvent.Of("a")));
        Loaded(s, "on('a', function() log('ran') end)");
        // The chunk raises an event (queued: a script is running), then fails.
        Assert.NotNull(s.Load("raiseA() error('nope')"));
        s.Raise(GameEvent.Of("none"));
        Assert.DoesNotContain(s.Log, l => l.EndsWith(" ran"));
    }

    [Fact]
    public void Handler_may_register_more_handlers_and_timers()
    {
        var s = Loaded(Make(), """
            on('a', function()
              on('b', function() log('b ran') end)
              every(1, function() log('every') end)
              after(1, function() log('after') end)
            end)
            """);
        s.Raise(GameEvent.Of("a"));
        s.Raise(GameEvent.Of("b"));
        Assert.EndsWith(" b ran", s.Log[^1]);
        _now = _now.AddSeconds(1);
        s.Tick();
        Assert.Contains(s.Log, l => l.EndsWith(" every"));
        Assert.Contains(s.Log, l => l.EndsWith(" after"));
    }

    [Fact]
    public void After_callback_may_register_more_timers()
    {
        var s = Loaded(Make(), "after(1, function() log('one') after(1, function() log('two') end) every(1, function() log('ev') end) end)");
        _now = _now.AddSeconds(1);
        s.Tick();
        Assert.EndsWith(" one", s.Log[^1]);
        _now = _now.AddSeconds(1);
        s.Tick();
        Assert.Contains(s.Log, l => l.EndsWith(" two"));
        Assert.Contains(s.Log, l => l.EndsWith(" ev"));
    }

    [Fact]
    public void Unload_during_a_tick_stops_the_remaining_timers()
    {
        var s = Make();
        s.SetNativeForTest("bye", () => s.Unload());
        Loaded(s, "after(1, function() log('first') bye() end) after(1, function() log('second') end)");
        _now = _now.AddSeconds(2);
        s.Tick();
        Assert.False(s.On);
        Assert.DoesNotContain(s.Log, l => l.EndsWith(" second"));
    }

    [Fact]
    public void Log_copies_only_what_it_keeps()
    {
        var s = Loaded(Make(), "local big = string.rep('x', 1000000) log(big, big, 'tail')");
        var line = s.Log[^1];
        Assert.True(line.Length <= "12:00:00 ".Length + ArenaScript.MaxLogLine);
    }
}
