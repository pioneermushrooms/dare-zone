using Dare.Arenas.Core;
using Microsoft.Data.Sqlite;

namespace Dare.Arenas.Tests;

// Friends: ask and accept, both asking, removing (ends a friendship, withdraws or turns down a request), names of one person.
public sealed class FriendsTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-friends-{Guid.NewGuid():N}.db");
    private DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private readonly AccountStore _s;
    private readonly Account _kim, _lee, _max;

    public FriendsTests()
    {
        _s = new AccountStore(_db, () => _now);
        _kim = Make("Kim"); _lee = Make("Lee"); _max = Make("Max");
    }

    private Account Make(string name)
    {
        var email = name.ToLowerInvariant() + "@example.com";
        Assert.True(_s.StartSignup(name, "hunter22pw", email, out var code).Ok);
        Assert.True(_s.VerifySignup(email, code, out var a).Ok);
        return a!;
    }

    public void Dispose()
    {
        _s.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm", _db + "-journal" })
            try { File.Delete(f); } catch { }
    }

    private static IEnumerable<string> Names(IEnumerable<Friend> l) => l.Select(f => f.Name);

    [Fact]
    public void a_request_waits_until_the_other_accepts()
    {
        var r = _s.AddFriend(_kim.Id, "lee");
        Assert.True(r.Result.Ok);
        Assert.False(r.Friends);
        Assert.Equal("Lee", r.Name);
        Assert.Equal(["Lee"], Names(_s.Friends(_kim.Id).Outgoing));
        Assert.Equal(["Kim"], Names(_s.Friends(_lee.Id).Incoming));
        Assert.Empty(_s.Friends(_kim.Id).Friends);

        Assert.Contains("already asked", _s.AddFriend(_kim.Id, "Lee").Result.Message);
        var accept = _s.AddFriend(_lee.Id, "Kim");
        Assert.True(accept.Friends);
        Assert.Equal(["Lee"], Names(_s.Friends(_kim.Id).Friends));
        Assert.Equal(["Kim"], Names(_s.Friends(_lee.Id).Friends));
        Assert.Empty(_s.Friends(_kim.Id).Outgoing);
        Assert.Empty(_s.Friends(_lee.Id).Incoming);
        Assert.Equal(["Lee"], Names(_s.FriendsOfName("Kim")));
    }

    [Fact]
    public void unknown_pilots_and_your_own_names_are_refused()
    {
        Assert.False(_s.AddFriend(_kim.Id, "Nobody").Result.Ok);
        Assert.True(_s.AddPilot(_kim.Id, "Kim Two", out _).Ok);
        Assert.False(_s.AddFriend(_kim.Id, "Kim Two").Result.Ok);
    }

    [Fact]
    public void remove_ends_a_friendship_or_withdraws_or_declines_a_request()
    {
        _s.AddFriend(_kim.Id, "Lee");
        Assert.True(_s.RemoveFriend(_lee.Id, "Kim").Ok); // turned down
        Assert.Empty(_s.Friends(_kim.Id).Outgoing);
        _s.AddFriend(_kim.Id, "Max");
        Assert.True(_s.RemoveFriend(_kim.Id, "Max").Ok); // withdrawn
        Assert.Empty(_s.Friends(_max.Id).Incoming);
        _s.AddFriend(_kim.Id, "Lee"); _s.AddFriend(_lee.Id, "Kim");
        Assert.True(_s.RemoveFriend(_kim.Id, "Lee").Ok);
        Assert.Empty(_s.Friends(_lee.Id).Friends);
        Assert.False(_s.RemoveFriend(_kim.Id, "Lee").Ok);
    }

    [Fact]
    public void friendships_belong_to_the_person_so_other_names_share_them()
    {
        _s.AddFriend(_kim.Id, "Lee"); _s.AddFriend(_lee.Id, "Kim");
        Assert.True(_s.AddPilot(_kim.Id, "Kim Two", out var two).Ok);
        Assert.Equal(["Lee"], Names(_s.Friends(two!.Id).Friends));
        // asking an alt of a friend: already friends
        Assert.True(_s.AddFriend(_lee.Id, "Kim Two").Friends);
        var f = _s.Friends(_lee.Id).Friends.Single();
        Assert.Equal(2, f.Names.Count);
    }
}
