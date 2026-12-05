using System.Text.Json;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;
using Microsoft.Data.Sqlite;

namespace Dare.Arenas.Tests;

// ADR 6, P1 (multi-script half): several scripts per arena, each with its own engine, toggle, staff lock and saved data;
// limits shared per arena; deleting data is its own action, with a 7-day safety net and export.
public sealed class MultiScriptTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-multiscript-{Guid.NewGuid():N}.db");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"dare-multiscript-dir-{Guid.NewGuid():N}");
    private DateTimeOffset _now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private ArenaStore? _store;
    private ArenaStore S => _store ??= new ArenaStore(_db, () => _now);
    private DateTime Clock() => _now.UtcDateTime;

    public void Dispose()
    {
        _store?.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm" })
            try { File.Delete(f); } catch { }
        try { Directory.Delete(_dir, true); } catch { }
    }

    // ---- names, files, order --------------------------------------------------------------------------

    [Theory]
    [InlineData("ladder", true)]
    [InlineData("streak-bonus", true)]
    [InlineData("a1", true)]
    [InlineData("", false)]
    [InlineData("Ladder", false)]
    [InlineData("a_b", false)]
    [InlineData("a.b", false)]
    [InlineData("abcdefghijklmnopqrstuvwxy", false)] // 25
    public void script_names_are_lowercase_letters_digits_and_dashes(string name, bool ok) => Assert.Equal(ok, ScriptNames.IsValid(name));

    [Fact]
    public void the_folder_lists_game_lua_as_game_and_valid_scripts()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "scripts"));
        File.WriteAllText(Path.Combine(_dir, "game.lua"), "");
        File.WriteAllText(Path.Combine(_dir, "scripts", "ladder.lua"), "");
        File.WriteAllText(Path.Combine(_dir, "scripts", "Bad.lua"), "");
        File.WriteAllText(Path.Combine(_dir, "scripts", "game.lua"), ""); // "game" is game.lua
        File.WriteAllText(Path.Combine(_dir, "scripts", "notes.txt"), "");
        Assert.Equal(new[] { "game", "ladder" }, ScriptNames.InFolder(_dir).OrderBy(n => n));
        Assert.Equal("scripts/ladder.lua", ScriptRules.FileOf("ladder"));
        Assert.Equal("game.lua", ScriptRules.FileOf("game"));
    }

    [Fact]
    public void order_is_the_owners_then_game_then_by_name()
    {
        Assert.Equal(new[] { "game", "credits", "ladder" }, ScriptNames.Ordered(["ladder", "game", "credits"], []));
        Assert.Equal(new[] { "ladder", "game", "credits" }, ScriptNames.Ordered(["ladder", "game", "credits"], ["ladder", "gone"]));
        var (order, problem) = ScriptNames.Reorder(["game", "credits", "ladder"], ["ladder", "credits"]);
        Assert.Null(problem);
        Assert.Equal(new[] { "ladder", "credits", "game" }, order);
        Assert.NotNull(ScriptNames.Reorder(["game"], ["nope"]).Problem);
        Assert.NotNull(ScriptNames.Reorder(["game"], ["game", "game"]).Problem);
    }

    [Fact]
    public void the_store_keeps_the_order_scripts_were_added()
    {
        S.AddToScriptOrder("#a", "game");
        S.AddToScriptOrder("#a", "ladder");
        S.AddToScriptOrder("#a", "game");
        Assert.Equal(new[] { "game", "ladder" }, S.ScriptOrder("#a"));
        S.SetScriptOrder("#a", ["ladder", "game"]);
        Assert.Equal(new[] { "ladder", "game" }, S.ScriptOrder("#a"));
    }

    // ---- the store: per-script rows and the migration -----------------------------------------------------

    [Fact]
    public void old_rows_become_the_game_scripts_and_the_migration_can_run_again()
    {
        using (var c = new SqliteConnection($"Data Source={_db};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE arena_script_data (arena TEXT NOT NULL COLLATE NOCASE, person_id INTEGER NULL, name TEXT NULL, value TEXT NOT NULL, updated_at TEXT NOT NULL);
                CREATE UNIQUE INDEX ux_arena_script_data ON arena_script_data(arena COLLATE NOCASE, IFNULL(person_id, 0));
                CREATE TABLE arena_script_state (arena TEXT PRIMARY KEY COLLATE NOCASE, enabled INTEGER NOT NULL, off_reason TEXT NULL, changed TEXT NOT NULL);
                CREATE TABLE arena_script_lock (arena TEXT PRIMARY KEY COLLATE NOCASE, by TEXT NOT NULL);
                INSERT INTO arena_script_data VALUES ('race', NULL, NULL, '{"season":3}', '2026-12-01T00:00:00Z');
                INSERT INTO arena_script_data VALUES ('race', 7, 'Ann', '{"wins":2}', '2026-12-01T00:00:00Z');
                INSERT INTO arena_script_state VALUES ('race', 0, 'switched off by Ann', '2026-12-01T00:00:00Z');
                INSERT INTO arena_script_lock VALUES ('race', 'Dare');
                """;
            cmd.ExecuteNonQuery();
        }
        for (var i = 0; i < 2; i++) // safe at every start
        {
            using var s = new ArenaStore(_db, () => _now);
            Assert.Equal("{\"season\":3}", s.ScriptData("race", null, "game"));
            Assert.Equal("{\"wins\":2}", s.ScriptData("race", 7, "game"));
            Assert.Null(s.ScriptData("race", 7, "ladder"));
            Assert.False(s.ScriptStateOf("race", "game").On);
            Assert.Equal("switched off by Ann", s.ScriptStateOf("race", "game").OffReason);
            Assert.True(s.ScriptStateOf("race", "ladder").On);
            Assert.Equal("Dare", s.ScriptStaffLock("race", "game"));
            Assert.Null(s.ScriptStaffLock("race", "ladder"));
            s.SaveScriptData("race", 8, "Bo", "{\"wins\":3}", "game"); // the new unique key works (again on the second start)
            Assert.Single(s.ScriptDataPersons("race", "game"), 8L);
        }
    }

    [Fact]
    public void two_scripts_keep_separate_data_state_and_locks()
    {
        S.SaveScriptData("race", null, null, "{\"a\":1}", "game");
        S.SaveScriptData("race", null, null, "{\"b\":2}", "ladder");
        S.SaveScriptData("race", 7, "Ann", "{\"wins\":1}", "ladder");
        Assert.Equal("{\"a\":1}", S.ScriptData("race", null, "game"));
        Assert.Equal("{\"b\":2}", S.ScriptData("race", null, "ladder"));
        Assert.Null(S.ScriptData("race", 7, "game"));
        Assert.Equal(new long[] { 7 }, S.ScriptDataPersons("race", "ladder"));
        Assert.Empty(S.ScriptDataPersons("race", "game"));
        Assert.Equal(new[] { ("Ann", 1d) }, S.TopScriptData("race", "wins", 5, "ladder"));
        Assert.Empty(S.TopScriptData("race", "wins", 5, "game"));
        Assert.Equal(new[] { "game", "ladder" }, S.ScriptsWithData("race"));
        Assert.Equal(7, S.OtherScriptsBytes("race", "ladder", null)); // game's {"a":1}

        S.SetScriptState("race", false, "switched off by Ann", "ladder");
        Assert.True(S.ScriptStateOf("race", "game").On);
        Assert.False(S.ScriptStateOf("race", "ladder").On);

        S.SetScriptStaffLock("race", "Dare", "ladder");
        Assert.Null(S.ScriptStaffLock("race", "game"));
        S.SetScriptStaffLock("race", "Mod", ArenaStore.AllScripts);
        Assert.Equal("Mod", S.ScriptStaffLock("race", "game"));
        Assert.NotNull(S.ScriptStaffLock("race", "ladder"));
        S.SetScriptStaffLock("race", null, ArenaStore.AllScripts); // lifting "all" lifts every lock
        Assert.Null(S.ScriptStaffLock("race", "ladder"));
    }

    [Fact]
    public void a_draft_that_becomes_its_arena_takes_every_scripts_rows()
    {
        Assert.True(S.CreateDraft("dare", "race", _ => false, () => null).Ok);
        S.SaveScriptData("#race", null, null, "{\"a\":1}", "game");
        S.SaveScriptData("#race", 3, "Bo", "{\"b\":1}", "ladder");
        S.SetScriptState("#race", false, "off", "ladder");
        S.SetScriptStaffLock("#race", "Dare", "ladder");
        S.AddToScriptOrder("#race", "ladder");
        Assert.Equal(new[] { "race" }, S.PromoteDrafts(_ => null));
        Assert.Equal("{\"a\":1}", S.ScriptData("race", null, "game"));
        Assert.Equal("{\"b\":1}", S.ScriptData("race", 3, "ladder"));
        Assert.False(S.ScriptStateOf("race", "ladder").On);
        Assert.Equal("Dare", S.ScriptStaffLock("race", "ladder"));
        Assert.Equal(new[] { "ladder" }, S.ScriptOrder("race"));
        Assert.Empty(S.ScriptsWithData("#race"));
    }

    [Fact]
    public void a_draft_row_the_arena_already_has_is_kept_as_a_copy_before_it_goes()
    {
        Assert.True(S.CreateDraft("dare", "race", _ => false, () => null).Ok);
        S.SaveScriptData("race", 3, "Bo", "{\"live\":1}", "ladder"); // the arena already has Bo's ladder row
        S.SaveScriptData("#race", 3, "Bo", "{\"draft\":1}", "ladder");
        S.SaveScriptData("#race", 4, "Cy", "{\"draft\":2}", "ladder");
        Assert.Equal(new[] { "race" }, S.PromoteDrafts(_ => null));
        Assert.Equal("{\"live\":1}", S.ScriptData("race", 3, "ladder")); // the arena's row wins
        Assert.Equal("{\"draft\":2}", S.ScriptData("race", 4, "ladder")); // the rest moved
        var copy = Assert.Single(S.ScriptDataCopies("race", "ladder"));
        Assert.Equal(ArenaStore.CopyMerged, copy.Kind);
        Assert.Equal(1, copy.Pilots); // only the row that lost
        Assert.True(S.RestoreScriptData(copy.Id, "Dare").Ok);
        Assert.Equal("{\"draft\":1}", S.ScriptData("race", 3, "ladder"));
        Assert.Empty(S.ScriptsWithData("#race"));
    }

    // ---- delete, the safety net, export ----------------------------------------------------------------

    [Fact]
    public void deleting_one_scripts_data_keeps_a_copy_and_leaves_the_others()
    {
        S.SaveScriptData("race", null, null, "{\"a\":1}", "game");
        S.SaveScriptData("race", 7, "Ann", "{\"w\":1}", "ladder");
        S.SaveScriptData("race", 8, "Bo", "{\"w\":2}", "ladder");
        Assert.Equal(new ScriptDataSize(14, 2), S.ScriptDataSizeOf("race", "ladder"));
        var id = S.DeleteScriptData("race", "ladder", "Ann");
        Assert.NotNull(id);
        Assert.Empty(S.ScriptDataPersons("race", "ladder"));
        Assert.Equal("{\"a\":1}", S.ScriptData("race", null, "game"));
        var copy = Assert.Single(S.ScriptDataCopies("race", "ladder"));
        Assert.Equal((ArenaStore.CopyDeleted, "Ann", 2), (copy.Kind, copy.By, copy.Pilots));
        Assert.Null(S.DeleteScriptData("race", "ladder", "Ann")); // nothing left: no empty copy
    }

    [Fact]
    public void staff_restore_a_deleted_copy_and_the_replaced_data_is_kept_too()
    {
        S.SaveScriptData("race", 7, "Ann", "{\"w\":1}", "ladder");
        var id = S.DeleteScriptData("race", "ladder", "Ann")!.Value;
        S.SaveScriptData("race", 9, "Cy", "{\"w\":9}", "ladder"); // the script carried on meanwhile
        var r = S.RestoreScriptData(id, "Dare");
        Assert.True(r.Ok, r.Message);
        Assert.Equal("{\"w\":1}", S.ScriptData("race", 7, "ladder"));
        Assert.Null(S.ScriptData("race", 9, "ladder"));
        Assert.Contains(S.ScriptDataCopies("race", "ladder"), c => c.Kind == ArenaStore.CopyReplaced && c.By == "Dare");
        Assert.False(S.RestoreScriptData(999, "Dare").Ok);
    }

    [Fact]
    public void a_restore_over_the_arenas_cap_is_refused_with_the_sizes()
    {
        var big = "{\"s\":\"" + new string('x', 60 * 1024) + "\"}";
        S.SaveScriptData("race", null, null, big, "ladder");
        var id = S.DeleteScriptData("race", "ladder", "Ann")!.Value;
        foreach (var other in new[] { "a", "b", "c", "d" }) S.SaveScriptData("race", null, null, big, other); // 240 KB elsewhere
        var r = S.RestoreScriptData(id, "Dare");
        Assert.False(r.Ok);
        Assert.Contains("256 KB", r.Message);
        Assert.Contains("KB", r.Message);
        Assert.Null(S.ScriptData("race", null, "ladder")); // nothing cut short or half done
    }

    [Fact]
    public void daily_copies_once_a_day_and_copies_go_after_seven_days()
    {
        S.SaveScriptData("race", null, null, "{\"a\":1}", "game");
        S.SaveScriptData("race", null, null, "{\"b\":1}", "ladder");
        Assert.Equal(2, S.KeepDailyScriptCopies());
        Assert.Equal(0, S.KeepDailyScriptCopies()); // not again within the day
        _now = _now.AddHours(25);
        Assert.Equal(2, S.KeepDailyScriptCopies());
        Assert.Equal(4, S.ScriptDataCopies("race").Count);
        _now = _now.AddDays(6.5); // the first two are now over 7 days old
        Assert.Equal(2, S.ScriptDataCopies("race").Count);
        Assert.True(S.ScriptDataCopies("race").All(c => _now - c.At < ArenaStore.CopyKeep));
    }

    [Fact]
    public void export_is_one_json_with_the_arena_data_and_every_pilots()
    {
        S.SaveScriptData("race", null, null, "{\"season\":3}", "ladder");
        S.SaveScriptData("race", 7, "Ann", "{\"wins\":2}", "ladder");
        S.SaveScriptData("race", 8, "Bo", "{\"x\":1}", "game");
        using var doc = JsonDocument.Parse(S.ExportScriptData("race", "ladder"));
        var root = doc.RootElement;
        Assert.Equal("ladder", root.GetProperty("script").GetString());
        Assert.Equal(3, root.GetProperty("arenaData").GetProperty("season").GetInt32());
        var pilot = Assert.Single(root.GetProperty("pilots").EnumerateArray());
        Assert.Equal(7, pilot.GetProperty("person").GetInt64());
        Assert.Equal("Ann", pilot.GetProperty("name").GetString());
        Assert.Equal(2, pilot.GetProperty("data").GetProperty("wins").GetInt32());
    }

    // ---- engines: own sandbox, data, order, shared limits ------------------------------------------------

    private static ScriptPilot P(string name, int id, long? person = null) => new(id, name, 1, 0, 100, 200, 5, 0, 3, 2, 42) { PersonId = person };

    private ArenaScriptSet Set(FakeScriptHost host, Func<double>? callMs = null) =>
        new("race", host, name => new ArenaStoreScriptData(S, name), Clock, callMs ?? (() => 0));

    [Fact]
    public void each_script_has_its_own_globals_and_events_go_in_order_unchanged()
    {
        var host = new FakeScriptHost();
        using var set = Set(host);
        Assert.Null(set.GetOrAdd("game").Load("""
            x = "game"
            on("ping", function(e) message("game " .. x .. " " .. e.word); pcall(function() e.word = "changed" end) end)
            """));
        Assert.Null(set.GetOrAdd("ladder").Load("""
            on("ping", function(e) message("ladder " .. tostring(x) .. " " .. e.word) end)
            """));
        set.Raise(GameEvent.Of("ping", ("word", "hi")));
        Assert.Equal(new[] { "Message game game hi", "Message ladder nil hi" }, host.Calls);
        host.Calls.Clear();
        set.SetOrder(["ladder", "game"]);
        set.Raise(GameEvent.Of("ping", ("word", "yo")));
        Assert.Equal(new[] { "Message ladder nil yo", "Message game game yo" }, host.Calls);
    }

    [Fact]
    public void two_scripts_cant_read_or_overwrite_each_others_saved_data()
    {
        var host = new FakeScriptHost();
        host.Pilots.Add(P("Ann", 1, 7));
        using (var set = Set(host))
        {
            Assert.Null(set.GetOrAdd("game").Load("arena.data.owner = 'game'; on('k', function(e) e.pilot.data.n = 1 end)"));
            Assert.Null(set.GetOrAdd("ladder").Load("arena.data.owner = 'ladder'; on('k', function(e) e.pilot.data.n = 2 end)"));
            set.Raise(GameEvent.Of("k", ("pilot", P("Ann", 1, 7))));
        } // unload flushes
        Assert.Equal("{\"owner\":\"game\"}", S.ScriptData("race", null, "game"));
        Assert.Equal("{\"owner\":\"ladder\"}", S.ScriptData("race", null, "ladder"));
        Assert.Equal("{\"n\":1}", S.ScriptData("race", 7, "game"));
        Assert.Equal("{\"n\":2}", S.ScriptData("race", 7, "ladder"));
    }

    [Fact]
    public void the_arenas_data_cap_counts_every_script()
    {
        var big = "{\"s\":\"" + new string('x', 60 * 1024) + "\"}";
        foreach (var other in new[] { "a", "b", "c", "d" }) S.SaveScriptData("race", null, null, big, other);
        var host = new FakeScriptHost();
        using var set = Set(host);
        var s = set.GetOrAdd("ladder");
        Assert.Null(s.Load("arena.data.s = string.rep('y', 30000)"));
        s.Unload();
        Assert.Null(S.ScriptData("race", null, "ladder"));
        Assert.Contains(s.Log, l => l.Contains("couldn't save arena data") && l.Contains("256 KB"));
    }

    [Fact]
    public void messages_and_pay_are_one_budget_for_the_whole_arena()
    {
        var host = new FakeScriptHost();
        using var set = Set(host);
        set.Budget.Limits = ScriptLimits.Public; // 3 messages a second, 25,000 points a minute
        Assert.Null(set.GetOrAdd("game").Load("on('go', function() for i = 1, 2 do message('g' .. i) end; pay(1, 20000) end)"));
        Assert.Null(set.GetOrAdd("ladder").Load("on('go', function() for i = 1, 2 do message('l' .. i) end; pay(1, 20000) end)"));
        set.Raise(GameEvent.Of("go"));
        Assert.Equal(3, host.Calls.Count(c => c.StartsWith("Message ")));
        Assert.Single(host.Calls, c => c.StartsWith("PayTeam "));
    }

    [Fact]
    public void hud_ids_never_collide_between_scripts_and_go_back_when_one_stops()
    {
        var host = new FakeScriptHost();
        using var set = Set(host);
        Assert.Null(set.GetOrAdd("game").Load("text('a', 'from game')"));
        Assert.Null(set.GetOrAdd("ladder").Load("text('a', 'from ladder')"));
        Assert.Equal(2, host.Texts.Count);
        Assert.Contains("from game", host.Texts.Values);
        Assert.Contains("from ladder", host.Texts.Values);
        set.Remove("ladder");
        Assert.Equal(new[] { "from game" }, host.Texts.Values);
        Assert.Equal(1, set.Hud.Count);
    }

    [Fact]
    public void an_overrun_of_the_arenas_time_is_charged_to_the_script_that_used_most_and_only_it_goes_off()
    {
        var host = new FakeScriptHost();
        var budget = new ArenaScriptBudget();
        var heavy = new ArenaScript("race", host, new ArenaStoreScriptData(S, "heavy"), Clock, () => 15, budget, "heavy");
        var light = new ArenaScript("race", host, new ArenaStoreScriptData(S, "light"), Clock, () => 6, budget, "light");
        Assert.Null(heavy.Load("on('t', function() end)"));
        Assert.Null(light.Load("on('t', function() end)"));
        for (var i = 0; i < 3; i++)
        {
            _now = _now.AddSeconds(1);
            heavy.Raise(GameEvent.Of("t")); // 15 ms
            light.Raise(GameEvent.Of("t")); // 21 ms: over, but light ran last
        }
        Assert.False(heavy.On);
        Assert.Equal("used too much time", heavy.OffReason);
        Assert.True(light.On);
    }

    [Fact]
    public void over_the_arenas_memory_the_script_keeping_the_most_goes_off_not_the_one_measured()
    {
        var host = new FakeScriptHost();
        var budget = new ArenaScriptBudget();
        var big = new ArenaScript("race", host, new ArenaStoreScriptData(S, "big"), Clock, () => 0, budget, "big");
        var small = new ArenaScript("race", host, new ArenaStoreScriptData(S, "small"), Clock, () => 0, budget, "small");
        Assert.Null(big.Load("x = 1"));
        budget.SetMemory(big, 31L << 20); // stands in for a big script's last measurement
        // one call keeps a 600,000-character string (over 1 MB allocated), so small is measured: the arena goes over 32 MB then
        Assert.Null(small.Load("local t = {} on('a', function() t[#t + 1] = string.rep('x', 600000) end)"));
        small.Raise(GameEvent.Of("a"));
        Assert.True(budget.Memory < 31L << 20 && budget.Memory > 0, $"only small's share is left: {budget.Memory}");
        Assert.False(big.On);
        Assert.Contains("keep more than 32 MB", big.OffReason);
        Assert.True(small.On);
    }

    [Fact]
    public void a_script_that_breaks_its_own_step_budget_goes_off_alone()
    {
        var host = new FakeScriptHost();
        using var set = Set(host);
        Assert.Null(set.GetOrAdd("game").Load("on('t', function() while true do end end)"));
        Assert.Null(set.GetOrAdd("ladder").Load("on('t', function() message('still here') end)"));
        for (var i = 0; i < 3; i++)
        {
            _now = _now.AddSeconds(1);
            set.Raise(GameEvent.Of("t"));
        }
        Assert.False(set.Get("game")!.On);
        Assert.True(set.Get("ladder")!.On);
        Assert.Equal(3, host.Calls.Count(c => c == "Message still here"));
    }

    [Fact]
    public void switching_a_script_off_keeps_its_data_and_on_again_resumes_with_it()
    {
        var host = new FakeScriptHost();
        using var set = Set(host);
        var s = set.GetOrAdd("ladder");
        Assert.Null(s.Load("arena.data.n = (arena.data.n or 0) + 1"));
        set.Stop(s); // any path that stops it: toggle, staff lock, zone switch, ranked, going public, removed by publish
        Assert.Equal("{\"n\":1}", S.ScriptData("race", null, "ladder"));
        Assert.Null(s.Load("arena.data.n = (arena.data.n or 0) + 1"));
        set.Remove("ladder");
        Assert.Equal("{\"n\":2}", S.ScriptData("race", null, "ladder"));
    }

    [Fact]
    public void errors_name_the_scripts_own_file()
    {
        using var set = Set(new FakeScriptHost());
        Assert.StartsWith("scripts/ladder.lua line 1:", set.GetOrAdd("ladder").Load("x = = 1"));
        Assert.StartsWith("game.lua line 1:", set.GetOrAdd("game").Load("x = = 1"));
    }

    // ---- commands and the Script tab's words -------------------------------------------------------------------

    [Fact]
    public void script_on_off_words_mean_a_script_here_your_arena_or_staffs_arena()
    {
        Func<string, bool> mine = a => a == "race";
        Assert.Equal((false, (string?)null, (string?)null), ScriptCommands.OnOffTarget([], ["game"], mine));
        Assert.Equal((false, (string?)null, "ladder"), ScriptCommands.OnOffTarget(["Ladder"], ["game", "ladder"], mine));
        Assert.Equal((false, (string?)null, "ladder"), ScriptCommands.OnOffTarget(["race", "ladder"], ["game", "ladder"], mine));
        Assert.Equal((true, "other", (string?)null), ScriptCommands.OnOffTarget(["other"], ["game"], mine));
        Assert.Equal((true, "other", "ladder"), ScriptCommands.OnOffTarget(["other", "ladder"], null, mine));
        Assert.Equal((true, "ladder", (string?)null), ScriptCommands.OnOffTarget(["ladder"], null, mine)); // no role here: staff form
    }

    [Fact]
    public void wiping_in_game_asks_for_yes_in_a_small_draft_and_the_typed_name_otherwise()
    {
        Assert.Contains("yes", ScriptCommands.WipeInGameProblem("#race", "ladder", 100, 1, null));
        Assert.Null(ScriptCommands.WipeInGameProblem("#race", "ladder", 100, 1, "yes"));
        Assert.Contains("race/ladder", ScriptCommands.WipeInGameProblem("race", "ladder", 100, 1, "yes"));
        Assert.Null(ScriptCommands.WipeInGameProblem("race", "ladder", 100, 1, "race/ladder"));
        Assert.Contains("race/ladder", ScriptCommands.WipeInGameProblem("#race", "ladder", 9000, 1, "yes"));
    }

    [Fact]
    public void private_publish_names_the_scripts_file()
    {
        Assert.Contains("scripts/ladder.lua", ScriptCommands.PrivatePublish("race", true, null, "ladder").Message);
        var item = new ScriptPublishItem("ladder", "scripts/ladder.lua", "x = 1", null, true, null);
        var (plan, _) = ScriptCommands.PrivatePublish("race", true, item, "ladder");
        Assert.Equal("ladder", Assert.Single(plan!.Record).Item1);
    }

    [Fact]
    public void the_status_says_plainly_why_a_script_isnt_running()
    {
        var on = new ScriptState(true, null, null);
        var off = new ScriptState(false, "switched off by Ann", null);
        Assert.Null(ScriptRules.WhyNotRunning(ArenaKind.Public, "game", true, true, on, null, ScriptBlock.None, null));
        Assert.Equal("Switched off by Ann.", ScriptRules.WhyNotRunning(ArenaKind.Public, "game", true, false, off, null, ScriptBlock.SwitchedOff, null));
        Assert.Contains("staff (Dare)", ScriptRules.WhyNotRunning(ArenaKind.Draft, "game", true, false, on, "Dare", ScriptBlock.None, null));
        Assert.Contains("changed since it was published", ScriptRules.WhyNotRunning(ArenaKind.Public, "game", true, false, on, null, ScriptBlock.Changed, null));
        Assert.Contains("PublicScripts", ScriptRules.WhyNotRunning(ArenaKind.Public, "game", true, false, on, null, ScriptBlock.ZoneOff, null));
        Assert.Contains("ranked", ScriptRules.WhyNotRunning(ArenaKind.Public, "game", true, false, on, null, ScriptBlock.Ranked, null));
        Assert.Contains("switches it on to publish", ScriptRules.WhyNotRunning(ArenaKind.Public, "game", true, false, on, null, ScriptBlock.NotPublished, null));
        Assert.Contains("line 3", ScriptRules.WhyNotRunning(ArenaKind.Private, "game", true, false, on, null, ScriptBlock.None, "game.lua line 3: x"));
        Assert.Contains("saved data is kept", ScriptRules.WhyNotRunning(ArenaKind.Private, "old", false, false, on, null, ScriptBlock.None, null));
        Assert.Equal("On: it runs while someone is in the arena.", ScriptRules.WhyNotRunning(ArenaKind.Public, "game", true, false, on, null, ScriptBlock.None, null));
        foreach (var block in Enum.GetValues<ScriptBlock>())
        {
            var why = ScriptRules.WhyNotRunning(ArenaKind.Public, "game", true, false, on, null, block, null) ?? "";
            Assert.DoesNotContain("only in drafts", why);
        }
    }

    [Fact]
    public void the_switch_shows_on_only_when_the_script_would_run_as_far_as_its_owner_can_tell()
    {
        var on = new ScriptState(true, null, null);
        Assert.True(ScriptRules.SwitchShowsOn(ArenaKind.Public, on, null, ScriptBlock.None));
        Assert.True(ScriptRules.SwitchShowsOn(ArenaKind.Public, on, null, ScriptBlock.ZoneOff)); // the owner's switch is on; staff's isn't
        Assert.False(ScriptRules.SwitchShowsOn(ArenaKind.Public, on, null, ScriptBlock.NotPublished)); // On publishes it
        Assert.False(ScriptRules.SwitchShowsOn(ArenaKind.Public, on, null, ScriptBlock.Changed));
        Assert.False(ScriptRules.SwitchShowsOn(ArenaKind.Draft, on, "Dare", ScriptBlock.None));
        Assert.False(ScriptRules.SwitchShowsOn(ArenaKind.Draft, new ScriptState(false, null, null), null, ScriptBlock.None));
    }

    private sealed class CountingData(ArenaStoreScriptData inner) : IScriptDataStore
    {
        public int OtherQueries, HasQueries;
        public string? Load(string arena, long? person) => inner.Load(arena, person);
        public void Save(string arena, long? person, string? name, string json) => inner.Save(arena, person, name, json);
        public IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n) => inner.Top(arena, key, n);
        public IReadOnlyList<long> Persons(string arena) => inner.Persons(arena);
        public void SaveMany(string arena, IReadOnlyList<(long? Person, string? Name, string Json)> rows) => inner.SaveMany(arena, rows);
        public long OtherScriptsBytes(string arena, long? person) { OtherQueries++; return inner.OtherScriptsBytes(arena, person); }
        public bool HasOtherScripts(string arena) { HasQueries++; return inner.HasOtherScripts(arena); }
    }

    [Fact]
    public void the_shared_cap_costs_one_lookup_per_flush_with_one_script_and_uses_an_index_with_more()
    {
        var host = new FakeScriptHost();
        for (var i = 1; i <= 5; i++) host.Pilots.Add(P("p" + i, i, i));
        var data = new CountingData(new ArenaStoreScriptData(S, "game"));
        var s = new ArenaScript("race", host, data, Clock, () => 0, null, "game");
        Assert.Null(s.Load("arena.data.n = 1; on('k', function() for _, p in ipairs(players()) do p.data.n = 1 end end)"));
        s.Raise(GameEvent.Of("k"));
        s.Unload();
        Assert.Equal(1, data.HasQueries);  // one script: asked once for the whole flush (6 rows)
        Assert.Equal(0, data.OtherQueries);
        Assert.Equal("{\"n\":1}", S.ScriptData("race", 5, "game"));

        S.SaveScriptData("race", null, null, "{}", "ladder"); // now another script keeps data: each row is checked
        var s2 = new ArenaScript("race", host, data, Clock, () => 0, null, "game");
        Assert.Null(s2.Load("arena.data.n = 2"));
        s2.Unload();
        Assert.Equal(1, data.OtherQueries);

        using var c = new SqliteConnection($"Data Source={_db};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "EXPLAIN QUERY PLAN SELECT IFNULL(SUM(length(CAST(value AS BLOB))), 0) FROM arena_script_data WHERE arena = 'race' AND script <> 'game' AND IFNULL(person_id, 0) = 5";
        using var r = cmd.ExecuteReader();
        var plan = "";
        while (r.Read()) plan += r.GetString(3) + "\n";
        Assert.Contains("ix_arena_script_data_person", plan);
    }
}
