namespace Dare.Arenas.Core;

/// <summary>A friend (or a pending request): the person, their active names, and the one to show (the name they used last).</summary>
public sealed record Friend(long Person, string Name, IReadOnlyList<string> Names, DateTimeOffset Since);

/// <summary>A pilot's friends, the requests they've had and the ones they've sent, each by name.</summary>
public sealed record FriendList(IReadOnlyList<Friend> Friends, IReadOnlyList<Friend> Incoming, IReadOnlyList<Friend> Outgoing);

/// <summary>
/// Friends: two people become friends when one asks and the other accepts (or both ask). Friendships and requests
/// are between people, not names, so a pilot's other names share them and switching names keeps them. Either side
/// can end a friendship, or withdraw or turn down a request, with <see cref="RemoveFriend"/>. Online status and
/// joining a friend's arena are the zone's (ArenaOwnership.Friends.cs).
/// </summary>
public sealed partial class AccountStore
{
    public const int MaxFriends = 200, MaxFriendRequests = 25;

    private void CreateFriendTables() => Exec("""
        CREATE TABLE IF NOT EXISTS friendships (
          person_a INTEGER NOT NULL,
          person_b INTEGER NOT NULL,
          since TEXT NOT NULL,
          PRIMARY KEY (person_a, person_b)
        );
        CREATE INDEX IF NOT EXISTS ix_friendships_b ON friendships(person_b);
        CREATE TABLE IF NOT EXISTS friend_requests (
          from_person INTEGER NOT NULL,
          to_person INTEGER NOT NULL,
          created TEXT NOT NULL,
          PRIMARY KEY (from_person, to_person)
        );
        CREATE INDEX IF NOT EXISTS ix_friend_requests_to ON friend_requests(to_person);
        """);

    /// <summary>What <see cref="AddFriend"/> did: <paramref name="Friends"/> when it made a friendship (the other had asked).</summary>
    public sealed record FriendAdd(Result Result, bool Friends, string Name, long Person);

    /// <summary>Asks <paramref name="name"/> to be friends, or accepts their request when they've asked.</summary>
    public FriendAdd AddFriend(long accountId, string? name)
    {
        var target = Find((name ?? "").Trim());
        if (target is null || target.Status != "active") return new(Fail($"No pilot called {name?.Trim()}."), false, "", 0);
        FriendAdd? outcome = null;
        Tx(() =>
        {
            if (PersonOfLocked(accountId) is not { } me || PersonOfLocked(target.Id) is not { } them)
            {
                outcome = new(Fail("No such pilot."), false, target.Name, 0);
                return outcome.Result;
            }
            if (me == them) { outcome = new(Fail("That's one of your own names."), false, target.Name, them); return outcome.Result; }
            var (a, b) = me < them ? (me, them) : (them, me);
            if (Scalar("SELECT COUNT(*) FROM friendships WHERE person_a = $a AND person_b = $b", ("$a", a), ("$b", b)) > 0)
            {
                outcome = new(Ok($"You and {target.Name} are already friends."), true, target.Name, them);
                return outcome.Result;
            }
            if (Scalar("SELECT COUNT(*) FROM friend_requests WHERE from_person = $t AND to_person = $m", ("$t", them), ("$m", me)) > 0)
            {
                if (FriendCount(me) >= MaxFriends || FriendCount(them) >= MaxFriends)
                {
                    outcome = new(Fail($"A pilot can have at most {MaxFriends} friends."), false, target.Name, them);
                    return outcome.Result;
                }
                Run("DELETE FROM friend_requests WHERE (from_person = $t AND to_person = $m) OR (from_person = $m AND to_person = $t)", ("$t", them), ("$m", me));
                Run("INSERT INTO friendships(person_a, person_b, since) VALUES($a, $b, $s)", ("$a", a), ("$b", b), ("$s", Now()));
                outcome = new(Ok($"You and {target.Name} are now friends."), true, target.Name, them);
                return outcome.Result;
            }
            if (Scalar("SELECT COUNT(*) FROM friend_requests WHERE from_person = $m AND to_person = $t", ("$t", them), ("$m", me)) > 0)
            {
                outcome = new(Ok($"You've already asked {target.Name}; they haven't answered yet."), false, target.Name, them);
                return outcome.Result;
            }
            if (Scalar("SELECT COUNT(*) FROM friend_requests WHERE from_person = $m", ("$m", me)) >= MaxFriendRequests)
            {
                outcome = new(Fail($"You have {MaxFriendRequests} requests waiting for an answer; withdraw some first."), false, target.Name, them);
                return outcome.Result;
            }
            if (FriendCount(me) >= MaxFriends)
            {
                outcome = new(Fail($"A pilot can have at most {MaxFriends} friends."), false, target.Name, them);
                return outcome.Result;
            }
            Run("INSERT INTO friend_requests(from_person, to_person, created) VALUES($m, $t, $s)", ("$m", me), ("$t", them), ("$s", Now()));
            outcome = new(Ok($"Asked {target.Name} to be friends."), false, target.Name, them);
            return outcome.Result;
        });
        return outcome!;
    }

    /// <summary>Ends a friendship with <paramref name="name"/>'s person, or withdraws or turns down a request between you.</summary>
    public Result RemoveFriend(long accountId, string? name)
    {
        var target = Find((name ?? "").Trim());
        if (target is null) return Fail($"No pilot called {name?.Trim()}.");
        return Tx(() =>
        {
            if (PersonOfLocked(accountId) is not { } me || PersonOfLocked(target.Id) is not { } them) return Fail("No such pilot.");
            var (a, b) = me < them ? (me, them) : (them, me);
            using var c1 = Cmd("DELETE FROM friendships WHERE person_a = $a AND person_b = $b", ("$a", a), ("$b", b));
            var ended = c1.ExecuteNonQuery();
            using var c2 = Cmd("DELETE FROM friend_requests WHERE (from_person = $t AND to_person = $m) OR (from_person = $m AND to_person = $t)", ("$t", them), ("$m", me));
            var asked = c2.ExecuteNonQuery();
            return ended > 0 ? Ok($"You and {target.Name} are no longer friends.")
                : asked > 0 ? Ok($"Request between you and {target.Name} removed.")
                : Fail($"{target.Name} isn't on your friends list.");
        });
    }

    /// <summary>The pilot's friends, incoming and outgoing requests, each by the name its person used last.</summary>
    public FriendList Friends(long accountId)
    {
        lock (_gate)
        {
            if (PersonOfLocked(accountId) is not { } me) return new([], [], []);
            List<(long Person, string Since)> Read(string sql)
            {
                var list = new List<(long, string)>();
                using var c = Cmd(sql, ("$m", me));
                using var r = c.ExecuteReader();
                while (r.Read()) list.Add((r.GetInt64(0), r.GetString(1)));
                return list;
            }
            List<Friend> Named(List<(long Person, string Since)> rows) => rows
                .Select(x => FriendOf(x.Person, Parse(x.Since))).OfType<Friend>()
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return new(
                Named(Read("SELECT CASE WHEN person_a = $m THEN person_b ELSE person_a END, since FROM friendships WHERE person_a = $m OR person_b = $m")),
                Named(Read("SELECT from_person, created FROM friend_requests WHERE to_person = $m")),
                Named(Read("SELECT to_person, created FROM friend_requests WHERE from_person = $m")));
        }
    }

    /// <summary>The people who are friends with <paramref name="name"/>'s person (for "is online" notes).</summary>
    public IReadOnlyList<Friend> FriendsOfName(string name) =>
        Find((name ?? "").Trim()) is { } a ? Friends(a.Id).Friends : [];

    /// <summary>Under the lock: the person as a friend line (null when they have no active names left).</summary>
    private Friend? FriendOf(long person, DateTimeOffset since)
    {
        var names = new List<string>();
        using var c = Cmd("SELECT name FROM accounts WHERE person_id = $p AND status = 'active' ORDER BY COALESCE(last_login, created) DESC, name COLLATE NOCASE", ("$p", person));
        using var r = c.ExecuteReader();
        while (r.Read()) names.Add(r.GetString(0));
        return names.Count == 0 ? null : new Friend(person, names[0], names, since);
    }

    private long FriendCount(long person) =>
        Scalar("SELECT COUNT(*) FROM friendships WHERE person_a = $p OR person_b = $p", ("$p", person));
}
