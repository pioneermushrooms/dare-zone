using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

public sealed class ScriptDataStoreTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-scriptdata-{Guid.NewGuid():N}.db");
    private readonly ArenaStore _s;

    public ScriptDataStoreTests() => _s = new ArenaStore(_db, () => new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        _s.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm" })
            try { File.Delete(f); } catch { }
    }

    [Fact]
    public void Arena_and_pilot_rows_are_separate()
    {
        _s.SaveScriptData("#a", null, null, "{\"k\":1}");
        _s.SaveScriptData("#a", 7, "p7", "{\"k\":2}");
        Assert.Equal("{\"k\":1}", _s.ScriptData("#a", null));
        Assert.Equal("{\"k\":2}", _s.ScriptData("#a", 7));
        Assert.Null(_s.ScriptData("a", 7));
        Assert.Null(_s.ScriptData("a", null));
    }

    [Fact]
    public void Save_replaces()
    {
        _s.SaveScriptData("#a", 7, "p7", "{\"k\":1}");
        _s.SaveScriptData("#a", 7, "p7", "{\"k\":2}");
        _s.SaveScriptData("#a", null, null, "{}");
        _s.SaveScriptData("#a", null, null, "{\"z\":1}");
        Assert.Equal("{\"k\":2}", _s.ScriptData("#a", 7));
        Assert.Equal("{\"z\":1}", _s.ScriptData("#a", null));
        Assert.Equal(new long[] { 7 }, _s.ScriptDataPersons("#a"));
    }

    [Fact]
    public void Top_orders_by_key()
    {
        _s.SaveScriptData("#a", 1, "p1", "{\"wins\":5}");
        _s.SaveScriptData("#a", 2, "p2", "{\"wins\":9}");
        _s.SaveScriptData("#a", 3, "p3", "{\"x\":1}");
        Assert.Equal(new[] { ("p2", 9d), ("p1", 5d) }, _s.TopScriptData("#a", "wins", 10));
        Assert.Single(_s.TopScriptData("#a", "wins", 0));
    }

    [Theory]
    [InlineData("wins'); DROP")]
    [InlineData("")]
    [InlineData("1abc")]
    [InlineData("a.b")]
    public void Top_refuses_bad_keys(string key)
    {
        _s.SaveScriptData("#a", 1, "p1", "{\"wins\":5}");
        Assert.Empty(_s.TopScriptData("#a", key, 10));
    }

    [Fact]
    public void State_defaults_on_and_remembers_reason()
    {
        var d = _s.ScriptStateOf("#a");
        Assert.True(d.On);
        Assert.Null(d.OffReason);
        _s.SetScriptState("#a", false, "too slow");
        var s = _s.ScriptStateOf("#a");
        Assert.False(s.On);
        Assert.Equal("too slow", s.OffReason);
        Assert.NotNull(s.Changed);
        _s.SetScriptState("#a", true, null);
        Assert.True(_s.ScriptStateOf("#a").On);
        Assert.True(_s.ScriptStateOf("#b").On);
    }

    [Fact]
    public void Wipe_removes_only_that_arena()
    {
        _s.SaveScriptData("#a", 1, "p1", "{}");
        _s.SaveScriptData("#a", null, null, "{}");
        _s.SaveScriptData("b", 1, "p1", "{}");
        _s.DeleteScriptData("#a", "game", "test");
        Assert.Null(_s.ScriptData("#a", 1));
        Assert.Null(_s.ScriptData("#a", null));
        Assert.Empty(_s.ScriptDataPersons("#a"));
        Assert.NotNull(_s.ScriptData("b", 1));
    }

    [Fact]
    public void Arena_names_compare_ignoring_case()
    {
        _s.SaveScriptData("#Foo", 1, "p1", "{\"k\":1}");
        _s.SaveScriptData("#foo", 1, "p1", "{\"k\":2}");
        Assert.Equal("{\"k\":2}", _s.ScriptData("#FOO", 1));
        Assert.Single(_s.ScriptDataPersons("#Foo"));
        _s.SetScriptState("#Foo", false, "slow");
        Assert.False(_s.ScriptStateOf("#foo").On);
        _s.SetScriptState("#foo", true, null);
        Assert.True(_s.ScriptStateOf("#FOO").On);
        _s.DeleteScriptData("#fOO", "game", "test");
        Assert.Null(_s.ScriptData("#Foo", 1));
    }

    [Fact]
    public void Top_refuses_key_with_trailing_newline()
    {
        _s.SaveScriptData("#a", 1, "p1", "{\"wins\":5}");
        Assert.Empty(_s.TopScriptData("#a", "wins\n", 10));
    }

    [Fact]
    public void Save_many_writes_all_rows_and_people_lists_names()
    {
        _s.SaveScriptDataMany("#a", [(1L, "Ann", "{\"k\":1}"), (2L, "Bo", "{\"k\":2}"), (null, null, "{\"m\":1}")]);
        Assert.Equal("{\"k\":2}", _s.ScriptData("#a", 2));
        Assert.Equal("{\"m\":1}", _s.ScriptData("#a", null));
        Assert.Equal([(1L, (string?)"Ann"), (2L, (string?)"Bo")], _s.ScriptDataPeople("#a"));
    }

    [Fact]
    public void Save_many_is_all_or_nothing_and_leaves_the_store_usable()
    {
        Assert.ThrowsAny<Exception>(() => _s.SaveScriptDataMany("#a", [(1L, "Ann", "{}"), (2L, "Bo", null!)]));
        Assert.Null(_s.ScriptData("#a", 1));
        _s.SaveScriptData("#a", 3, "Cy", "{}");
        Assert.Equal("{}", _s.ScriptData("#a", 3));
    }
}
