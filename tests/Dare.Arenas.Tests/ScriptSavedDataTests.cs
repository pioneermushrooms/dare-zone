using System.Text.Json;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Tests;

public sealed class ScriptSavedDataTests : IDisposable
{
    private sealed class MemData : IScriptDataStore
    {
        public Dictionary<(string, long?), string> Rows { get; } = [];
        public Dictionary<(string, long?), string?> Names { get; } = [];
        public List<string> Saves { get; } = [];
        public Exception? FailLoad { get; set; }
        public Exception? FailSave { get; set; }
        public Exception? FailTop { get; set; }
        public Exception? FailPeople { get; set; }
        public int Tops { get; set; }
        public int Loads { get; set; }
        public int Batches { get; set; }

        public string? Load(string arena, long? person)
        {
            Loads++;
            if (FailLoad != null) throw FailLoad;
            return Rows.GetValueOrDefault((arena, person));
        }

        public void Save(string arena, long? person, string? name, string json)
        {
            if (FailSave != null) throw FailSave;
            Rows[(arena, person)] = json;
            Names[(arena, person)] = name;
            Saves.Add($"{person?.ToString() ?? "arena"} {json}");
        }

        public IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n)
        {
            Tops++;
            if (FailTop != null) throw FailTop;
            var list = new List<(string, double)>();
            foreach (var ((a, p), json) in Rows)
            {
                if (a != arena || p == null) continue;
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number)
                    list.Add((Names[(a, p)] ?? "?", v.GetDouble()));
            }
            return list.OrderByDescending(x => x.Item2).ThenBy(x => x.Item1).Take(n).ToList();
        }

        public IReadOnlyList<long> Persons(string arena) =>
            Rows.Keys.Where(k => k.Item1 == arena && k.Item2 != null).Select(k => k.Item2!.Value).Order().ToList();

        public IReadOnlyList<(long Person, string? Name)> People(string arena) =>
            FailPeople != null ? throw FailPeople : Persons(arena).Select(p => (p, Names.GetValueOrDefault((arena, (long?)p)))).ToList();

        public void SaveMany(string arena, IReadOnlyList<(long? Person, string? Name, string Json)> rows)
        {
            Batches++;
            if (FailSave != null) throw FailSave;
            foreach (var (person, name, json) in rows) Save(arena, person, name, json);
        }
    }

    private readonly MemData _data = new();
    private readonly FakeScriptHost _host = new();
    private DateTime _now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-arenas-{Guid.NewGuid():N}.db");
    private ArenaStore? _real;

    public void Dispose()
    {
        _real?.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm", _db + "-journal" })
            try { File.Delete(f); } catch { }
    }

    private static ScriptPilot P(string name, int id, long? person) => new(id, name, 1, 0, 100, 200, 5, 0, 3, 2, person);

    private ArenaScript Loaded(string source, IScriptDataStore? data = null, string arena = "#test")
    {
        var s = new ArenaScript(arena, _host, data ?? _data, () => _now, () => 0);
        _host.Script = s;
        Assert.Null(s.Load(source));
        return s;
    }

    private const string AddCredits = "on('x', function(e) e.pilot.data.credits = (e.pilot.data.credits or 0) + 5 end)";

    [Fact]
    public void Pilot_data_survives_reload()
    {
        var s = Loaded(AddCredits);
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        s.Unload();
        Assert.Equal("{\"credits\":5}", _data.Rows[("#test", 7)]);
        Assert.Equal("Ann", _data.Names[("#test", 7)]);

        var again = Loaded("on('x', function(e) log('credits', e.pilot.data.credits) end)");
        again.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        Assert.EndsWith("credits 5", again.Log[^1]);
    }

    [Fact]
    public void Reload_of_a_running_script_carries_data_across()
    {
        var s = Loaded("arena.data.n = 3 on('x', function(e) e.pilot.data.credits = 9 end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        Assert.Null(s.Load("log('n', arena.data.n) on('y', function(e) log('c', e.pilot.data.credits) end)"));
        Assert.EndsWith("n 3", s.Log[^1]);
        s.Raise(GameEvent.Of("y", ("pilot", P("Ann", 1, 7))));
        Assert.EndsWith("c 9", s.Log[^1]);
    }

    [Fact]
    public void Arena_data_is_loaded_at_load_and_saved_on_unload()
    {
        _data.Rows[("#test", null)] = "{\"round\":4}";
        var s = Loaded("arena.data.round = arena.data.round + 1");
        s.Unload();
        s.Unload();
        Assert.Equal(["arena {\"round\":5}"], _data.Saves);
    }

    [Fact]
    public void Same_account_shares_data()
    {
        var s = Loaded("""
            on('x', function(e)
              e.a.data.n = (e.a.data.n or 0) + 1
              e.b.data.n = (e.b.data.n or 0) + 1
              log(e.a.data == e.b.data, players()[1].data == e.a.data, pilot_named('Bo').data.n)
            end)
            """);
        _host.Pilots.Add(P("Ann", 1, 7));
        _host.Pilots.Add(P("Bo", 2, 7));
        s.Raise(GameEvent.Of("x", ("a", P("Ann", 1, 7)), ("b", P("Bo", 2, 7))));
        Assert.EndsWith("true true 2", s.Log[^1]);
    }

    [Fact]
    public void No_account_works_but_is_not_saved()
    {
        var s = Loaded("on('x', function(e) e.pilot.data.credits = (e.pilot.data.credits or 0) + 5 log(e.pilot.data.credits) end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Guest", 1, null))));
        s.Raise(GameEvent.Of("x", ("pilot", P("Guest", 1, null))));
        Assert.EndsWith(" 10", s.Log[^1]);
        s.Unload();
        Assert.Empty(_data.Rows);
    }

    [Fact]
    public void Flush_waits_5_seconds()
    {
        var s = Loaded(AddCredits);
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        _now = _now.AddSeconds(4);
        s.Tick();
        Assert.Empty(_data.Saves);
        _now = _now.AddSeconds(1);
        s.Tick();
        Assert.Single(_data.Saves);
        _now = _now.AddSeconds(5);
        s.Tick();
        _now = _now.AddSeconds(5);
        s.Tick();
        Assert.Single(_data.Saves);
    }

    [Fact]
    public void A_pilot_with_nothing_saved_leaves_no_row()
    {
        var s = Loaded("on('x', function(e) local d = e.pilot.data end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        s.Unload();
        Assert.Empty(_data.Rows);
    }

    [Fact]
    public void Bad_value_keeps_last_save()
    {
        var s = Loaded("on('x', function(e) e.pilot.data.f = function() end end) on('y', function(e) e.pilot.data.n = 1 end)");
        _data.Rows[("#test", 7)] = "{\"n\":0}";
        s.Raise(GameEvent.Of("y", ("pilot", P("Ann", 1, 7))));
        _now = _now.AddSeconds(5);
        s.Tick();
        Assert.Equal("{\"n\":1}", _data.Rows[("#test", 7)]);
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        _now = _now.AddSeconds(5);
        s.Tick();
        _now = _now.AddSeconds(5);
        s.Tick();
        Assert.Equal("{\"n\":1}", _data.Rows[("#test", 7)]);
        Assert.Equal(1, s.Log.Count(l => l.Contains("couldn't save")));
        Assert.Contains(s.Log, l => l.Contains("couldn't save") && l.Contains("Ann") && l.Contains("function"));
    }

    [Fact]
    public void Pilot_cap()
    {
        var s = Loaded("on('x', function(e) e.pilot.data.s = ('x'):rep(5000) end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        s.Unload();
        Assert.Empty(_data.Rows);
        Assert.Contains(s.Log, l => l.Contains("couldn't save") && l.Contains("4 KB"));
    }

    [Fact]
    public void Arena_cap_is_64_KB()
    {
        var s = Loaded("arena.data.s = ('x'):rep(70000)");
        s.Unload();
        Assert.Empty(_data.Rows);
        Assert.Contains(s.Log, l => l.Contains("couldn't save") && l.Contains("64 KB"));
    }

    [Fact]
    public void A_huge_table_is_refused_without_building_all_of_it()
    {
        var s = Loaded("""
            local t = {}
            for i = 1, 80 do t[i] = ('y'):rep(1000) end
            arena.data.list = t
            """);
        s.Unload();
        Assert.Empty(_data.Rows);
        Assert.Contains(s.Log, l => l.Contains("couldn't save") && l.Contains("64 KB"));
    }

    [Fact]
    public void Failed_load_gives_an_empty_table_that_is_never_saved()
    {
        _data.Rows[("#test", 7)] = "{\"credits\":50}";
        _data.FailLoad = new InvalidOperationException("db locked");
        var s = Loaded(AddCredits);
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        s.Unload();
        Assert.Equal("{\"credits\":50}", _data.Rows[("#test", 7)]);
        Assert.Empty(_data.Saves);
        Assert.Contains(s.Log, l => l.Contains("couldn't load") && l.Contains("Ann"));
    }

    [Fact]
    public void Failed_save_is_logged_once_and_retried()
    {
        var s = Loaded(AddCredits);
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        _data.FailSave = new InvalidOperationException("disk full");
        _now = _now.AddSeconds(5);
        s.Tick();
        _now = _now.AddSeconds(5);
        s.Tick();
        Assert.Equal(1, s.Log.Count(l => l.Contains("couldn't save")));
        _data.FailSave = null;
        _now = _now.AddSeconds(5);
        s.Tick();
        Assert.Equal("{\"credits\":5}", _data.Rows[("#test", 7)]);
    }

    [Fact]
    public void Store_errors_never_escape_unload()
    {
        var s = Loaded("arena.data.a = 1");
        _data.FailSave = new InvalidOperationException("boom");
        s.Unload();
        Assert.False(s.On);
    }

    private void ThreeWinners()
    {
        _data.Rows[("#test", 1)] = "{\"wins\":5}";
        _data.Names[("#test", 1)] = "Ann";
        _data.Rows[("#test", 2)] = "{\"wins\":9}";
        _data.Names[("#test", 2)] = "Bo";
        _data.Rows[("#test", 3)] = "{\"wins\":7,\"keep\":1}";
        _data.Names[("#test", 3)] = "Cy";
    }

    [Fact]
    public void Top_and_for_each()
    {
        ThreeWinners();
        var s = Loaded("""
            on('top', function()
              for i, row in ipairs(top('wins', 2)) do log(i, row.name, row.value) end
            end)
            on('season', function() for_each_pilot_data(function(d, name) log('reset', name, d.wins) d.wins = 0 end) end)
            on('again', function() for_each_pilot_data(function() end) end)
            """);
        s.Raise(GameEvent.Of("top"));
        Assert.EndsWith("1 Bo 9", s.Log[^2]);
        Assert.EndsWith("2 Cy 7", s.Log[^1]);

        s.Raise(GameEvent.Of("season"));
        Assert.Equal(["reset Ann 5", "reset Bo 9", "reset Cy 7"], s.Log.Where(l => l.Contains("reset")).Select(l => l[9..]).ToArray());
        Assert.Equal("{\"wins\":0}", _data.Rows[("#test", 1)]);
        Assert.Equal("{\"keep\":1,\"wins\":0}", _data.Rows[("#test", 3)]);
        Assert.Equal("Cy", _data.Names[("#test", 3)]);

        s.Raise(GameEvent.Of("again"));
        Assert.Contains(s.Log, l => l.Contains("once an hour"));
        _now = _now.AddMinutes(61);
        var before = s.Log.Count(l => l.Contains("once an hour"));
        s.Raise(GameEvent.Of("again"));
        Assert.Equal(before, s.Log.Count(l => l.Contains("once an hour")));
    }

    [Fact]
    public void For_each_does_not_leave_an_old_copy_of_a_pilot_it_already_reset()
    {
        // Ann is in the arena but her data isn't loaded: the reset does her first from the store. While it does Bo,
        // fn reads Ann's data through players(), which loads her old row; that copy must not outlive the reset.
        ThreeWinners();
        _host.Pilots.Add(P("Ann", 1, 1));
        var s = Loaded("""
            on('season', function()
              for_each_pilot_data(function(d, name)
                d.wins = 0
                if name == 'Bo' then log('peek', players()[1].data.wins) end
              end)
            end)
            on('win', function(e) e.pilot.data.wins = (e.pilot.data.wins or 0) + 1 end)
            """);
        s.Raise(GameEvent.Of("season"));
        Assert.Equal("{\"wins\":0}", _data.Rows[("#test", 1)]);
        s.Raise(GameEvent.Of("win", ("pilot", P("Ann", 1, 1))));
        _now = _now.AddSeconds(6);
        s.Tick();
        Assert.Equal("{\"wins\":1}", _data.Rows[("#test", 1)]);
    }

    [Fact]
    public void Top_includes_changes_made_this_session()
    {
        ThreeWinners();
        var s = Loaded("on('x', function(e) e.pilot.data.wins = 20 log(top('wins', 1)[1].name) end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 1))));
        Assert.EndsWith("Ann", s.Log[^1]);
    }

    [Fact]
    public void For_each_uses_the_live_table_for_present_pilots()
    {
        ThreeWinners();
        _host.Pilots.Add(P("Annie", 1, 1));
        var s = Loaded("""
            on('x', function(e)
              local mine = e.pilot.data
              for_each_pilot_data(function(d, name) d.wins = 0 if name == 'Annie' then log('same', d == mine) end end)
              log('after', mine.wins)
            end)
            """);
        s.Raise(GameEvent.Of("x", ("pilot", P("Annie", 1, 1))));
        Assert.EndsWith("same true", s.Log[^2]);
        Assert.EndsWith("after 0", s.Log[^1]);
    }

    [Fact]
    public void For_each_has_its_own_budget_and_stops_when_it_runs_out()
    {
        ThreeWinners();
        var s = Loaded("""
            on('big', function() for_each_pilot_data(function(d) for i = 1, 300000 do end d.wins = 0 end) end)
            on('forever', function() for_each_pilot_data(function(d) while true do end end) end)
            on('plain', function() local n = 0 for i = 1, 200000 do n = n + 1 end end)
            """);
        s.Raise(GameEvent.Of("big"));
        Assert.Contains(s.Log, l => l.Contains("too many steps"));
        Assert.Equal("{\"wins\":5}", _data.Rows[("#test", 1)]); // it stopped inside the first person, so none were finished
        Assert.Empty(_data.Saves);
        // the ordinary per-call limit is untouched
        s.Raise(GameEvent.Of("plain"));
        Assert.Contains(s.Log, l => l.Contains("too many steps"));
    }

    [Fact]
    public void For_each_callback_keeping_memory_in_a_global_is_still_switched_off()
    {
        // The stretch lent to for_each_pilot_data is not charged to the call, but what the callback keeps must still reach the memory walk.
        for (long p = 1; p <= 30; p++) { _data.Rows[("#test", p)] = "{}"; _data.Names[("#test", p)] = "p" + p; }
        var s = Loaded("g = {} on('x', function() for_each_pilot_data(function(d) g[#g + 1] = string.rep('y', 330000) end) end) every(1, function() end)");
        s.Raise(GameEvent.Of("x"));
        for (var i = 0; i < 30 && s.On; i++)
        {
            _now = _now.AddSeconds(1);
            s.Tick();
        }
        Assert.False(s.On);
        Assert.Equal("uses too much memory", s.OffReason);
    }

    [Fact]
    public void For_each_error_in_the_callback_keeps_the_pilots_done_so_far()
    {
        ThreeWinners();
        var s = Loaded("on('x', function() for_each_pilot_data(function(d, name) d.wins = 0 if name == 'Bo' then error('stop') end end) end)");
        s.Raise(GameEvent.Of("x"));
        Assert.Contains(s.Log, l => l.Contains("stop"));
        Assert.Equal(["1 {\"wins\":0}"], _data.Saves); // Ann was finished; Bo (where it failed) and Cy were not
    }

    [Fact]
    public void For_each_argument_and_store_errors()
    {
        var s = Loaded("on('a', function() for_each_pilot_data(5) end) on('b', function() top(5, 1) end) on('c', function() top('wins', 51) end) on('d', function() top('a b', 1) end)");
        foreach (var e in new[] { "a", "b", "c", "d" })
            s.Raise(GameEvent.Of(e));
        Assert.Equal(4, s.Log.Count(l => l.Contains("game.lua line")));
    }

    [Fact]
    public void Top_failure_gives_an_empty_list_and_a_log_line()
    {
        _data.FailTop = new InvalidOperationException("locked");
        var s = Loaded("on('x', function() log('n', #top('wins', 3)) end)");
        s.Raise(GameEvent.Of("x"));
        Assert.EndsWith("n 0", s.Log[^1]);
        Assert.Contains(s.Log, l => l.Contains("Top failed"));
    }

    [Fact]
    public void Top_is_limited_to_10_calls_a_second()
    {
        var s = Loaded("on('x', function() for i = 1, 12 do pcall(top, 'wins', 1) end end)");
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(10, _data.Tops);
    }

    [Fact]
    public void Corrupt_saved_json_is_not_overwritten_unless_the_script_writes()
    {
        _data.Rows[("#test", 7)] = "not json";
        var s = Loaded("on('x', function(e) log(next(e.pilot.data) == nil) end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        s.Unload();
        Assert.Equal("not json", _data.Rows[("#test", 7)]);
    }

    [Fact]
    public void Data_is_read_only_at_the_root()
    {
        var s = Loaded("on('x', function(e) local a = pcall(function() e.pilot.data = {} end) local b = pcall(function() arena.data = {} end) log(a, b) end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        Assert.EndsWith("false false", s.Log[^1]);
    }

    [Fact]
    public void Draft_and_live_rows_apart()
    {
        _real = new ArenaStore(_db, () => new DateTimeOffset(_now));
        var s = Loaded(AddCredits, new ArenaStoreScriptData(_real), "#a");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        s.Unload();
        Assert.Null(_real.ScriptData("a", 7));
        Assert.Equal("{\"credits\":5}", _real.ScriptData("#a", 7));
        Assert.Equal([7L], new ArenaStoreScriptData(_real).Persons("#a"));
        Assert.Equal([(7L, (string?)"Ann")], new ArenaStoreScriptData(_real).People("#a"));
    }

    // ---- round 1 fixes ----

    [Fact]
    public void Several_changed_stores_are_written_in_one_batch()
    {
        var s = Loaded("on('x', function(e) e.a.data.n = 1 e.b.data.n = 2 arena.data.m = 3 end)");
        s.Raise(GameEvent.Of("x", ("a", P("Ann", 1, 7)), ("b", P("Bo", 2, 8))));
        s.Unload();
        Assert.Equal(1, _data.Batches);
        Assert.Equal(3, _data.Saves.Count);
    }

    [Fact]
    public void Season_reset_saves_in_one_batch()
    {
        ThreeWinners();
        var s = Loaded("on('x', function() for_each_pilot_data(function(d) d.wins = 0 end) end)");
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(1, _data.Batches);
        Assert.Equal(3, _data.Saves.Count);
    }

    [Fact]
    public void Season_reset_over_a_big_arena_has_no_pilot_limit_and_skips_unchanged_rows()
    {
        for (var i = 1; i <= 2100; i++)
        {
            _data.Rows[("#test", i)] = i % 2 == 0 ? "{\"wins\":1}" : "{\"wins\":0}";
            _data.Names[("#test", i)] = "P" + i;
        }
        var s = Loaded("on('x', function() for_each_pilot_data(function(d) d.wins = 0 end) end)");
        s.Raise(GameEvent.Of("x"));
        Assert.Equal(1050, _data.Saves.Count);
    }

    [Fact]
    public void Pilot_data_is_not_loaded_until_touched()
    {
        var s = Loaded("on('x', function(e) local n = e.pilot.name end) on('y', function(e) log(e.pilot.data.n) end)");
        _host.Pilots.Add(P("Ann", 1, 7));
        var loadsAfterLoad = _data.Loads; // arena row
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        Assert.Equal(loadsAfterLoad, _data.Loads);
        s.Raise(GameEvent.Of("y", ("pilot", P("Ann", 1, 7))));
        Assert.Equal(loadsAfterLoad + 1, _data.Loads);
    }

    [Fact]
    public void A_clean_pilot_who_left_is_dropped_after_the_flush_and_reloads_with_the_same_data()
    {
        var s = Loaded("on('x', function(e) e.pilot.data.n = (e.pilot.data.n or 0) + 1 log(e.pilot.data.n) end)");
        _host.Pilots.Add(P("Ann", 1, 7));
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        _now = _now.AddSeconds(5);
        s.Tick(); // saved; Ann still here, so kept
        var loads = _data.Loads;
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        Assert.Equal(loads, _data.Loads);
        _host.Pilots.Clear();
        _now = _now.AddSeconds(5);
        s.Tick();
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        Assert.Equal(loads + 1, _data.Loads);
        Assert.EndsWith(" 3", s.Log[^1]);
    }

    [Fact]
    public void A_dirty_pilot_who_left_is_kept_until_it_is_saved()
    {
        var s = Loaded("on('x', function(e) e.pilot.data.n = 1 end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        _data.FailSave = new InvalidOperationException("disk full");
        _now = _now.AddSeconds(5);
        s.Tick();
        _data.FailSave = null;
        var loads = _data.Loads;
        _now = _now.AddSeconds(5);
        s.Tick();
        Assert.Equal("{\"n\":1}", _data.Rows[("#test", 7)]);
        Assert.Equal(loads, _data.Loads);
    }

    [Fact]
    public void Discard_after_a_wipe_does_not_bring_the_rows_back()
    {
        var s = Loaded("on('x', function(e) e.pilot.data.n = 1 arena.data.m = 2 end) on('y', function(e) log('n', e.pilot.data.n, arena.data.m) end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        _data.Rows.Clear();
        _data.Names.Clear();
        s.DiscardSavedData();
        _now = _now.AddSeconds(10);
        s.Tick();
        s.Unload();
        Assert.Empty(_data.Rows);
        Assert.Empty(_data.Saves);
    }

    [Fact]
    public void After_a_discard_the_next_touch_is_empty()
    {
        var s = Loaded("on('x', function(e) e.pilot.data.n = 1 arena.data.m = 2 end) on('y', function(e) log('n', e.pilot.data.n, arena.data.m) end)");
        s.Raise(GameEvent.Of("x", ("pilot", P("Ann", 1, 7))));
        _data.Rows.Clear();
        s.DiscardSavedData();
        s.Raise(GameEvent.Of("y", ("pilot", P("Ann", 1, 7))));
        Assert.EndsWith("n nil nil", s.Log[^1]);
    }

    [Fact]
    public void A_lua_error_in_for_each_does_not_use_up_the_hour_but_a_budget_stop_does()
    {
        ThreeWinners();
        var s = Loaded("""
            on('err', function() for_each_pilot_data(function() error('bad') end) end)
            on('ok', function() for_each_pilot_data(function(d) d.wins = 0 end) end)
            on('big', function() for_each_pilot_data(function(d) while true do end end) end)
            """);
        s.Raise(GameEvent.Of("err"));
        s.Raise(GameEvent.Of("ok"));
        Assert.DoesNotContain(s.Log, l => l.Contains("once an hour"));
        _now = _now.AddMinutes(61);
        s.Raise(GameEvent.Of("big"));
        _now = _now.AddSeconds(1);   // 'big' used up this second's time: no handler runs until the next
        s.Raise(GameEvent.Of("ok"));
        Assert.Contains(s.Log, l => l.Contains("once an hour"));
    }

    [Fact]
    public void A_failed_person_list_does_not_use_up_the_hour()
    {
        var s = Loaded("on('x', function() for_each_pilot_data(function() end) end)");
        _data.FailPeople = new InvalidOperationException("locked");
        s.Raise(GameEvent.Of("x"));
        _data.FailPeople = null;
        s.Raise(GameEvent.Of("x"));
        Assert.DoesNotContain(s.Log, l => l.Contains("once an hour"));
    }

    [Fact]
    public void Season_reset_of_2000_pilots_on_the_real_store()
    {
        _real = new ArenaStore(_db, () => new DateTimeOffset(_now));
        var store = new ArenaStoreScriptData(_real);
        var pad = new string('p', 3000);
        var rows = Enumerable.Range(1, 2000).Select(i => ((long?)i, (string?)("Pilot" + i), "{\"wins\":" + i + ",\"pad\":\"" + pad + "\"}")).ToList();
        store.SaveMany("#a", rows);
        var s = Loaded("on('x', function() for_each_pilot_data(function(d, name) d.wins = 0 end) end)", store, "#a");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        s.Raise(GameEvent.Of("x"));
        watch.Stop();
        Console.WriteLine($"season reset of 2000 pilots: {watch.ElapsedMilliseconds} ms");
        Assert.DoesNotContain(s.Log, l => l.Contains("stopped") || l.Contains("game.lua"));
        Assert.StartsWith("{\"pad\":", _real.ScriptData("#a", 1234));
        Assert.Contains("\"wins\":0", _real.ScriptData("#a", 2000));
        // Measured 0.3-0.5 s (2026-12-02); 5 s leaves 10x headroom for a loaded CI runner while still catching a real slowdown.
        Assert.True(watch.ElapsedMilliseconds < 5000, $"took {watch.ElapsedMilliseconds} ms");
    }
}
