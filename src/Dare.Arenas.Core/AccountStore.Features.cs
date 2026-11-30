namespace Dare.Arenas.Core;

/// <summary>The columns of the features board, in order. Merged cards live on under their target, off the board.</summary>
public static class FeatureStatus
{
    public const string Suggested = "suggested", Planned = "planned", Progress = "progress", Shipped = "shipped", Declined = "declined";
    public const string Merged = "merged", Removed = "removed";
    public static readonly IReadOnlyList<string> Columns = [Suggested, Planned, Progress, Shipped, Declined];
    public static bool IsColumn(string? s) => s is not null && Columns.Contains(s);
    /// <summary>Votes are open on every card on the board except shipped ones.</summary>
    public static bool Votable(string s) => s is Suggested or Planned or Progress or Declined;
}

/// <summary>
/// One card on the features board: what was asked, by whom, its column, the staff note on it, the vote counts,
/// how the viewer voted (-1, 0, 1), and the duplicates merged into it.
/// </summary>
public sealed record FeatureCard(long Id, string Title, string Body, string Author, string Status, string Note,
    DateTimeOffset Created, DateTimeOffset Updated, int Up, int Down, int MyVote, bool Mine,
    IReadOnlyList<(long Id, string Title)> Merged)
{
    public int Net => Up - Down;
}

/// <summary>One step on the path at the top of the board: done, now (being worked on) or next.</summary>
public sealed record FeatureMilestone(string Title, string State, string Note);

/// <summary>
/// The features board (<c>/features.html</c>): a public roadmap and suggestion box. Anyone reads it; signed-in pilots
/// suggest features (plain text, rate-limited) and vote each card up or down, one vote per person (every name of a
/// pilot shares it), changeable or withdrawn. Votes close when a card ships. Staff (the caller says, from the zone's
/// staff groups) move cards between columns with a short note, edit them, merge duplicates (their votes move to the
/// card kept), remove spam, and keep the milestone path at the top. The author may edit a suggestion while it is
/// still under review.
/// </summary>
public sealed partial class AccountStore
{
    public const int MaxFeatureTitle = 100, MaxFeatureBody = 1000, MaxFeatureNote = 140;
    public const int MaxMilestones = 12, MaxMilestoneTitle = 60, MaxMilestoneNote = 140;
    /// <summary>Suggestions per person: 3 in any 10 minutes (<see cref="RateLimiter"/>), 10 in a day (kept in the db).</summary>
    public const int FeaturesPer10Min = 3, FeaturesPerDay = 10;
    /// <summary>Vote changes per person per minute: plenty for clicking around, too few for a script.</summary>
    public const int FeatureVotesPerMinute = 60;

    public static readonly IReadOnlyList<string> MilestoneStates = ["done", "now", "next"];

    private RateLimiter? _featureLimiter, _voteLimiter;
    private RateLimiter FeatureLimiter => _featureLimiter ??= new RateLimiter(FeaturesPer10Min, TimeSpan.FromMinutes(10), _clock);
    private RateLimiter VoteLimiter => _voteLimiter ??= new RateLimiter(FeatureVotesPerMinute, _clock);

    private static readonly FeatureMilestone[] SeedMilestones =
    [
        new("Client extensions spec", "now", "What a zone may ask of a client, written down and agreed"),
        new("Zone-managed HUD and menus", "next", ""),
        new("Zone-uploaded voice phrases", "next", ""),
        new("Zone-delivered skins and content", "next", ""),
        new("Engine/shell split", "next", ""),
    ];

    private void CreateFeatureTables()
    {
        Exec("""
            CREATE TABLE IF NOT EXISTS feature_items (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              title TEXT NOT NULL,
              body TEXT NOT NULL,
              author_id INTEGER NOT NULL,
              person_id INTEGER NOT NULL,
              status TEXT NOT NULL,
              note TEXT NOT NULL DEFAULT '',
              merged_into INTEGER NULL,
              created TEXT NOT NULL,
              updated TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS feature_items_status ON feature_items(status);
            CREATE INDEX IF NOT EXISTS feature_items_person ON feature_items(person_id, created);
            CREATE TABLE IF NOT EXISTS feature_votes (
              item_id INTEGER NOT NULL,
              person_id INTEGER NOT NULL,
              vote INTEGER NOT NULL,
              at TEXT NOT NULL,
              PRIMARY KEY (item_id, person_id)
            );
            CREATE TABLE IF NOT EXISTS feature_milestones (
              pos INTEGER NOT NULL PRIMARY KEY,
              title TEXT NOT NULL,
              state TEXT NOT NULL,
              note TEXT NOT NULL DEFAULT ''
            );
            """);
        if (Scalar("SELECT COUNT(*) FROM account_meta WHERE key = 'features_seeded'") == 0)
        {
            WriteMilestones(SeedMilestones);
            Exec("INSERT INTO account_meta(key, value) VALUES('features_seeded', '1');");
        }
    }

    /// <summary>Plain text on one line (titles, notes): control characters and line breaks out, runs of spaces kept as typed.</summary>
    public static string CleanLine(string? s) =>
        new string((s ?? "").Select(ch => ch is '\n' or '\r' or '\t' ? ' ' : ch).Where(ch => !char.IsControl(ch)).ToArray()).Trim();

    // ---- reading -----------------------------------------------------------------------------------------------

    /// <summary>
    /// Every card on the board (merged and removed ones left out), best first within each column: net score, then
    /// up votes, then newest. <paramref name="viewerId"/> (a name row, or null signed out) fills MyVote and Mine.
    /// </summary>
    public IReadOnlyList<FeatureCard> FeatureCards(long? viewerId)
    {
        lock (_gate)
        {
            var person = viewerId is { } v ? PersonKey(v) : -1;
            var merged = new Dictionary<long, List<(long, string)>>();
            using (var c = Cmd("SELECT id, title, merged_into FROM feature_items WHERE status = 'merged' ORDER BY id"))
            using (var r = c.ExecuteReader())
                while (r.Read())
                {
                    var into = r.GetInt64(2);
                    if (!merged.TryGetValue(into, out var l)) merged[into] = l = [];
                    l.Add((r.GetInt64(0), r.GetString(1)));
                }
            var list = new List<FeatureCard>();
            using (var c = Cmd("""
                SELECT f.id, f.title, f.body, a.name, f.status, f.note, f.created, f.updated,
                  (SELECT COUNT(*) FROM feature_votes v WHERE v.item_id = f.id AND v.vote > 0),
                  (SELECT COUNT(*) FROM feature_votes v WHERE v.item_id = f.id AND v.vote < 0),
                  COALESCE((SELECT v.vote FROM feature_votes v WHERE v.item_id = f.id AND v.person_id = $p), 0),
                  f.person_id = $p
                FROM feature_items f JOIN accounts a ON a.id = f.author_id
                WHERE f.status IN ('suggested', 'planned', 'progress', 'shipped', 'declined')
                """, ("$p", person)))
            using (var r = c.ExecuteReader())
                while (r.Read())
                {
                    var id = r.GetInt64(0);
                    list.Add(new FeatureCard(id, r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                        Parse(r.GetString(6)), Parse(r.GetString(7)), r.GetInt32(8), r.GetInt32(9), r.GetInt32(10), r.GetInt64(11) == 1,
                        merged.TryGetValue(id, out var m) ? m : []));
                }
            return SortCards(list);
        }
    }

    /// <summary>The board's order: by column, then net score, up votes, newest.</summary>
    public static IReadOnlyList<FeatureCard> SortCards(IEnumerable<FeatureCard> cards) =>
        cards.OrderBy(c => FeatureStatus.Columns.ToList().IndexOf(c.Status))
             .ThenByDescending(c => c.Net).ThenByDescending(c => c.Up).ThenByDescending(c => c.Id).ToList();

    /// <summary>One card as the board shows it, or null when it is not on the board.</summary>
    public FeatureCard? FindFeatureCard(long id, long? viewerId) => FeatureCards(viewerId).FirstOrDefault(c => c.Id == id);

    public IReadOnlyList<FeatureMilestone> FeatureMilestones()
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT title, state, note FROM feature_milestones ORDER BY pos");
            using var r = c.ExecuteReader();
            var list = new List<FeatureMilestone>();
            while (r.Read()) list.Add(new FeatureMilestone(r.GetString(0), r.GetString(1), r.GetString(2)));
            return list;
        }
    }

    // ---- pilots ------------------------------------------------------------------------------------------------

    /// <summary>
    /// A new suggestion from <paramref name="authorId"/>, which comes back in <paramref name="id"/>. It starts under
    /// review with the author's up vote. Staff may put it straight into another column (<paramref name="status"/>).
    /// </summary>
    public Result SuggestFeature(long authorId, string? title, string? body, out long id, bool staff = false, string? status = null)
    {
        long made = 0;
        var t = CleanLine(title);
        var b = CleanBio(body);
        var res = Tx(() =>
        {
            if (t.Length < 4) return Fail("Give it a short title (a few words).");
            if (t.Length > MaxFeatureTitle) return Fail($"Keep the title to {MaxFeatureTitle} characters.");
            if (b.Length > MaxFeatureBody) return Fail($"Keep the description to {MaxFeatureBody} characters.");
            var col = FeatureStatus.Suggested;
            if (status is { Length: > 0 } && status != col)
            {
                if (!staff) return Fail("New suggestions start under review.");
                if (!FeatureStatus.IsColumn(status)) return Fail("No such column.");
                col = status;
            }
            var me = LoadAccount("id = $id", ("$id", authorId));
            if (me is null || me.Status != "active") return Fail("Sign in again first.");
            var person = PersonKey(authorId);
            var now = _clock();
            if (!staff)
            {
                if (Scalar("SELECT COUNT(*) FROM feature_items WHERE person_id = $p AND created > $t", ("$p", person), ("$t", Fmt(now - TimeSpan.FromDays(1)))) >= FeaturesPerDay)
                    return Fail("That's a lot of suggestions for one day. Try again tomorrow.");
                if (!FeatureLimiter.TryTake("p" + person))
                    return Fail("A few suggestions at a time: try again in a few minutes.");
            }
            Run("INSERT INTO feature_items(title, body, author_id, person_id, status, created, updated) VALUES($t, $b, $a, $p, $s, $c, $c)",
                ("$t", t), ("$b", b), ("$a", authorId), ("$p", person), ("$s", col), ("$c", Fmt(now)));
            made = Scalar("SELECT last_insert_rowid()");
            Run("INSERT INTO feature_votes(item_id, person_id, vote, at) VALUES($i, $p, 1, $c)", ("$i", made), ("$p", person), ("$c", Fmt(now)));
            return Ok("Thanks: it's on the board.");
        });
        id = made;
        return res;
    }

    /// <summary>
    /// <paramref name="voterId"/>'s vote on card <paramref name="id"/>: 1 up, -1 down, 0 takes it back. One per
    /// person (all their names), changeable. Closed on shipped, merged and removed cards.
    /// </summary>
    public Result VoteFeature(long voterId, long id, int vote)
    {
        if (vote is < -1 or > 1) return Fail("Vote up, down, or not at all.");
        return Tx(() =>
        {
            var me = LoadAccount("id = $id", ("$id", voterId));
            if (me is null || me.Status != "active") return Fail("Sign in again first.");
            var status = FeatureStatusOf(id);
            if (status is null or FeatureStatus.Merged or FeatureStatus.Removed) return Fail("That card is gone.");
            if (!FeatureStatus.Votable(status)) return Fail("Voting is closed: it shipped.");
            var person = PersonKey(voterId);
            if (!VoteLimiter.TryTake("p" + person)) return Fail("Slow down a little, then vote again.");
            if (vote == 0) Run("DELETE FROM feature_votes WHERE item_id = $i AND person_id = $p", ("$i", id), ("$p", person));
            else Run("""
                INSERT INTO feature_votes(item_id, person_id, vote, at) VALUES($i, $p, $v, $c)
                ON CONFLICT(item_id, person_id) DO UPDATE SET vote = $v, at = $c
                """, ("$i", id), ("$p", person), ("$v", vote), ("$c", Now()));
            return Ok(vote == 0 ? "Vote taken back." : "Voted.");
        });
    }

    /// <summary>
    /// New words for card <paramref name="id"/>: staff any time; its author (any of their names) while it is still
    /// under review.
    /// </summary>
    public Result EditFeature(long actorId, long id, string? title, string? body, bool staff)
    {
        var t = CleanLine(title);
        var b = CleanBio(body);
        return Tx(() =>
        {
            if (t.Length < 4) return Fail("Give it a short title (a few words).");
            if (t.Length > MaxFeatureTitle) return Fail($"Keep the title to {MaxFeatureTitle} characters.");
            if (b.Length > MaxFeatureBody) return Fail($"Keep the description to {MaxFeatureBody} characters.");
            var status = FeatureStatusOf(id);
            if (status is null or FeatureStatus.Merged or FeatureStatus.Removed) return Fail("That card is gone.");
            if (!staff)
            {
                var me = LoadAccount("id = $id", ("$id", actorId));
                if (me is null || me.Status != "active") return Fail("Sign in again first.");
                if (Scalar("SELECT person_id FROM feature_items WHERE id = $i", ("$i", id)) != PersonKey(actorId))
                    return Fail("Only its author or staff can edit it.");
                if (status != FeatureStatus.Suggested) return Fail("Staff have picked it up: ask them to change it.");
            }
            Run("UPDATE feature_items SET title = $t, body = $b, updated = $u WHERE id = $i", ("$t", t), ("$b", b), ("$u", Now()), ("$i", id));
            return Ok("Saved.");
        });
    }

    // ---- staff -------------------------------------------------------------------------------------------------

    /// <summary>Staff: put card <paramref name="id"/> in column <paramref name="status"/> with a short note ("" clears it).</summary>
    public Result MoveFeature(long id, string? status, string? note, bool staff)
    {
        if (!staff) return Fail(StaffOnly);
        if (!FeatureStatus.IsColumn(status)) return Fail("No such column.");
        var n = CleanLine(note);
        if (n.Length > MaxFeatureNote) return Fail($"Keep the note to {MaxFeatureNote} characters.");
        return Tx(() =>
        {
            var was = FeatureStatusOf(id);
            if (was is null or FeatureStatus.Merged or FeatureStatus.Removed) return Fail("That card is gone.");
            Run("UPDATE feature_items SET status = $s, note = $n, updated = $u WHERE id = $i", ("$s", status!), ("$n", n), ("$u", Now()), ("$i", id));
            return Ok("Moved.");
        });
    }

    /// <summary>
    /// Staff: card <paramref name="id"/> is a duplicate of <paramref name="into"/>. Its votes move over (a person who
    /// voted on both keeps their vote on the card kept), and it is listed under that card instead of on the board.
    /// </summary>
    public Result MergeFeature(long id, long into, bool staff)
    {
        if (!staff) return Fail(StaffOnly);
        if (id == into) return Fail("Pick a different card to merge it into.");
        return Tx(() =>
        {
            var from = FeatureStatusOf(id);
            var to = FeatureStatusOf(into);
            if (from is null or FeatureStatus.Merged or FeatureStatus.Removed) return Fail("That card is gone.");
            if (to is null or FeatureStatus.Merged or FeatureStatus.Removed) return Fail($"There is no card #{into} on the board.");
            var now = Now();
            Run("""
                INSERT INTO feature_votes(item_id, person_id, vote, at)
                SELECT $to, person_id, vote, at FROM feature_votes WHERE item_id = $from
                ON CONFLICT(item_id, person_id) DO NOTHING
                """, ("$to", into), ("$from", id));
            Run("DELETE FROM feature_votes WHERE item_id = $from", ("$from", id));
            // what was merged into the duplicate follows it
            Run("UPDATE feature_items SET merged_into = $to WHERE merged_into = $from", ("$to", into), ("$from", id));
            Run("UPDATE feature_items SET status = 'merged', merged_into = $to, updated = $u WHERE id = $from", ("$to", into), ("$u", now), ("$from", id));
            Run("UPDATE feature_items SET updated = $u WHERE id = $to", ("$u", now), ("$to", into));
            return Ok($"Merged into #{into}.");
        });
    }

    /// <summary>Staff: take card <paramref name="id"/> off the board (spam, not a feature). It is kept, marked removed.</summary>
    public Result RemoveFeature(long id, bool staff)
    {
        if (!staff) return Fail(StaffOnly);
        return Tx(() =>
        {
            var was = FeatureStatusOf(id);
            if (was is null or FeatureStatus.Removed) return Fail("That card is already gone.");
            Run("UPDATE feature_items SET status = 'removed', updated = $u WHERE id = $i", ("$u", Now()), ("$i", id));
            return Ok("Removed.");
        });
    }

    /// <summary>Staff: the whole milestone path, in order (replaces what was there).</summary>
    public Result SaveFeatureMilestones(IReadOnlyList<FeatureMilestone> milestones, bool staff)
    {
        if (!staff) return Fail(StaffOnly);
        if (milestones.Count > MaxMilestones) return Fail($"At most {MaxMilestones} milestones.");
        var clean = new List<FeatureMilestone>();
        foreach (var m in milestones)
        {
            var t = CleanLine(m.Title);
            var n = CleanLine(m.Note);
            if (t.Length == 0) continue;
            if (t.Length > MaxMilestoneTitle) return Fail($"Keep each milestone to {MaxMilestoneTitle} characters.");
            if (n.Length > MaxMilestoneNote) return Fail($"Keep each milestone's note to {MaxMilestoneNote} characters.");
            if (!MilestoneStates.Contains(m.State)) return Fail("Each milestone is done, now or next.");
            clean.Add(new FeatureMilestone(t, m.State, n));
        }
        return Tx(() =>
        {
            WriteMilestones(clean);
            return Ok("Saved.");
        });
    }

    private const string StaffOnly = "Only zone staff can do that.";

    /// <summary>Under the lock.</summary>
    private void WriteMilestones(IEnumerable<FeatureMilestone> list)
    {
        Run("DELETE FROM feature_milestones");
        var pos = 0;
        foreach (var m in list)
            Run("INSERT INTO feature_milestones(pos, title, state, note) VALUES($p, $t, $s, $n)",
                ("$p", pos++), ("$t", m.Title), ("$s", m.State), ("$n", m.Note));
    }

    /// <summary>Under the lock: the card's status, or null when there is no such card.</summary>
    private string? FeatureStatusOf(long id)
    {
        using var c = Cmd("SELECT status FROM feature_items WHERE id = $i", ("$i", id));
        return c.ExecuteScalar() as string;
    }
}
