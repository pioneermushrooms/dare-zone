using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Tests;

public sealed class ScriptRightsTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-scriptrights-{Guid.NewGuid():N}.db");
    private readonly ArenaStore _s;

    public ScriptRightsTests() => _s = new ArenaStore(_db, () => new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        _s.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm" })
            try { File.Delete(f); } catch { }
    }

    [Theory]
    [InlineData("owner", ScriptAction.Read, true)]
    [InlineData("owner", ScriptAction.Save, true)]
    [InlineData("owner", ScriptAction.Switch, true)]
    [InlineData("owner", ScriptAction.Wipe, true)]
    [InlineData("comod", ScriptAction.Read, true)]
    [InlineData("comod", ScriptAction.Save, false)]
    [InlineData("comod", ScriptAction.Switch, true)]
    [InlineData("comod", ScriptAction.Wipe, false)]
    [InlineData(null, ScriptAction.Read, false)]
    [InlineData(null, ScriptAction.Save, false)]
    [InlineData(null, ScriptAction.Switch, false)]
    [InlineData(null, ScriptAction.Wipe, false)]
    public void rights_matrix(string? role, ScriptAction action, bool allowed)
    {
        Assert.Equal(allowed, ScriptRights.Refusal(role, action, turningOn: false, staffLock: null) is null);
        Assert.Equal(allowed, ScriptRights.Refusal(role, action, turningOn: true, staffLock: null) is null);
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("comod")]
    public void staff_lock_stops_owner_and_comod_switching_on_but_not_off_or_reading(string role)
    {
        Assert.Contains("staff", ScriptRights.Refusal(role, ScriptAction.Switch, turningOn: true, staffLock: "Smod")!);
        Assert.Null(ScriptRights.Refusal(role, ScriptAction.Switch, turningOn: false, staffLock: "Smod"));
        Assert.Null(ScriptRights.Refusal(role, ScriptAction.Read, turningOn: false, staffLock: "Smod"));
    }

    [Fact]
    public void store_keeps_the_staff_lock_until_staff_clear_it()
    {
        Assert.Null(_s.ScriptStaffLock("#a"));
        _s.SetScriptStaffLock("#a", "Smod");
        Assert.Equal("Smod", _s.ScriptStaffLock("#A"));
        Assert.Null(_s.ScriptStaffLock("#b"));
        _s.SetScriptState("#a", true, null); // an ordinary state change doesn't clear it
        Assert.Equal("Smod", _s.ScriptStaffLock("#a"));
        _s.SetScriptStaffLock("#a", null);
        Assert.Null(_s.ScriptStaffLock("#a"));
    }

    [Fact]
    public void save_limiter_allows_one_per_two_seconds_per_account()
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var l = new RateLimiter(1, ScriptRights.MinSaveInterval, () => now);
        Assert.True(l.TryTake("a"));
        Assert.False(l.TryTake("a"));
        Assert.True(l.TryTake("b"));
        now += TimeSpan.FromSeconds(2.1);
        Assert.True(l.TryTake("a"));
    }

    [Fact]
    public void Reload_and_switch_on_are_limited_per_arena()
    {
        var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        var limit = new ScriptReloadLimiter(() => now);
        Assert.Null(limit.TryTake("#a"));
        Assert.Contains("wait", limit.TryTake("#A"));   // same arena, any capitals
        Assert.Null(limit.TryTake("#b"));               // another arena has its own
        now = now.AddSeconds(1.9);
        Assert.NotNull(limit.TryTake("#a"));
        now = now.AddSeconds(0.1);
        Assert.Null(limit.TryTake("#a"));
    }
}
