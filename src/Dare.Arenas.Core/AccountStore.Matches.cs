using System.Text.RegularExpressions;

namespace Dare.Arenas.Core;

/// <summary>A pilot's rating in one playlist. Fewer than <see cref="AccountStore.LeaderboardMinGames"/> games: provisional.</summary>
public sealed record PilotRating(string Playlist, int Rating, int Rd, int Games, int Wins, int Losses, int Draws, DateTimeOffset LastPlayed)
{
    public bool Provisional => Games < AccountStore.LeaderboardMinGames;
}

/// <summary>One row of a playlist's leaderboard.</summary>
public sealed record LeaderRow(int Rank, string Name, int Rating, int Rd, int Games, int Wins, int Losses, int Draws);

/// <summary>A pilot's rating change from one match.</summary>
public sealed record RatingChange(string Name, string Playlist, int Before, int After);

/// <summary>A match as listed: <paramref name="Playlist"/> null when it wasn't rated.</summary>
public sealed record MatchSummary(long Id, string Arena, string Mode, string? Playlist, DateTimeOffset Ended, int Seconds,
    short? Winner, string Score);

/// <summary>One pilot's line in a saved match, with the rating change when it was rated.</summary>
public sealed record MatchLine(string Name, short Team, int Kills, int Deaths, int Seconds, bool Counted, int? Before, int? After);

/// <summary>A match on a pilot's history: the match, and how that pilot did in it.</summary>
public sealed record PilotMatch(MatchSummary Match, MatchLine Line, int Place);

/// <summary>A saved match in full.</summary>
public sealed record MatchDetail(MatchSummary Match, IReadOnlyList<MatchTeam> Teams, IReadOnlyList<MatchLine> Pilots);

/// <summary>
/// Match records and ratings: every finished round of an arena with rounds (<see cref="MatchTracker"/>), and a
/// Glicko-2 rating per pilot name per playlist for arenas staff put in a playlist. Ratings change only in
/// <see cref="SaveMatch"/>, in the same transaction as the match. A match is unrated when fewer than two teams have
/// a signed-in pilot who counted, or when one person flew two names in it.
/// Spec: docs/superpowers/specs/2026-11-29-match-records-rankings-design.md.
/// </summary>
public sealed partial class AccountStore
{
    public const int LeaderboardMinGames = 5, LeaderboardPage = 20, MaxPlaylistLength = 16;
    private static readonly Regex PlaylistName = new("^[a-z0-9][a-z0-9-]{0,15}$", RegexOptions.CultureInvariant);

    public static string? CleanPlaylist(string? s)
    {
        var t = (s ?? "").Trim().ToLowerInvariant();
        return PlaylistName.IsMatch(t) ? t : null;
    }

    private void CreateMatchTables() => Exec("""
        CREATE TABLE IF NOT EXISTS matches (
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          arena TEXT NOT NULL,
          mode TEXT NOT NULL,
          playlist TEXT NULL,
          started TEXT NOT NULL,
          ended TEXT NOT NULL,
          seconds INTEGER NOT NULL,
          winner INTEGER NULL
        );
        CREATE INDEX IF NOT EXISTS ix_matches_ended ON matches(ended);
        CREATE TABLE IF NOT EXISTS match_teams (
          match_id INTEGER NOT NULL,
          team INTEGER NOT NULL,
          score INTEGER NOT NULL,
          place INTEGER NOT NULL,
          PRIMARY KEY (match_id, team)
        );
        CREATE TABLE IF NOT EXISTS match_pilots (
          match_id INTEGER NOT NULL,
          name TEXT NOT NULL COLLATE NOCASE,
          account_id INTEGER NULL,
          team INTEGER NOT NULL,
          kills INTEGER NOT NULL,
          deaths INTEGER NOT NULL,
          seconds INTEGER NOT NULL,
          counted INTEGER NOT NULL,
          rating_before REAL NULL,
          rating_after REAL NULL,
          PRIMARY KEY (match_id, name)
        );
        CREATE INDEX IF NOT EXISTS ix_match_pilots_name ON match_pilots(name, match_id);
        CREATE TABLE IF NOT EXISTS ratings (
          account_id INTEGER NOT NULL,
          playlist TEXT NOT NULL,
          rating REAL NOT NULL,
          rd REAL NOT NULL,
          volatility REAL NOT NULL,
          games INTEGER NOT NULL,
          wins INTEGER NOT NULL,
          losses INTEGER NOT NULL,
          draws INTEGER NOT NULL,
          last_played TEXT NOT NULL,
          PRIMARY KEY (account_id, playlist)
        );
        CREATE INDEX IF NOT EXISTS ix_ratings_board ON ratings(playlist, rating DESC);
        CREATE TABLE IF NOT EXISTS ranked_arenas (
          arena TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
          playlist TEXT NOT NULL,
          set_by TEXT NOT NULL,
          updated TEXT NOT NULL
        );
        """);

    // ---- ranked arenas ----------------------------------------------------------------------------------------

    /// <summary>The playlist <paramref name="arena"/> (its base name) is rated in, or null.</summary>
    public string? RankedPlaylist(string arena)
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT playlist FROM ranked_arenas WHERE arena = $a", ("$a", arena.Trim()));
            return c.ExecuteScalar() as string;
        }
    }

    /// <summary>Staff only (the caller checks): puts the arena in a playlist, or takes it out (<paramref name="playlist"/> null).</summary>
    public Result SetRankedArena(string arena, string? playlist, string by)
    {
        var a = arena.Trim();
        if (a.Length == 0) return Fail("Which arena?");
        if (playlist is null)
            return Tx(() =>
            {
                Run("DELETE FROM ranked_arenas WHERE arena = $a", ("$a", a));
                return Ok($"{a} is no longer ranked.");
            });
        if (CleanPlaylist(playlist) is not { } p) return Fail("A playlist name is 1-16 lowercase letters, digits or dashes.");
        return Tx(() =>
        {
            Run("""
                INSERT INTO ranked_arenas(arena, playlist, set_by, updated) VALUES($a, $p, $b, $t)
                ON CONFLICT(arena) DO UPDATE SET playlist = $p, set_by = $b, updated = $t
                """, ("$a", a), ("$p", p), ("$b", by), ("$t", Now()));
            return Ok($"{a} is ranked in the {p} playlist.");
        });
    }

    /// <summary>Every ranked arena and its playlist, by arena.</summary>
    public IReadOnlyList<(string Arena, string Playlist)> RankedArenas()
    {
        lock (_gate)
        {
            var list = new List<(string, string)>();
            using var c = Cmd("SELECT arena, playlist FROM ranked_arenas ORDER BY arena COLLATE NOCASE");
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add((r.GetString(0), r.GetString(1)));
            return list;
        }
    }

    /// <summary>Playlists with an arena or with ratings, by name.</summary>
    public IReadOnlyList<string> Playlists()
    {
        lock (_gate)
        {
            var list = new List<string>();
            using var c = Cmd("SELECT playlist FROM ranked_arenas UNION SELECT playlist FROM ratings ORDER BY 1");
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add(r.GetString(0));
            return list;
        }
    }

    // ---- saving a match ---------------------------------------------------------------------------------------

    /// <summary>
    /// Saves a finished match; rates it when <paramref name="playlist"/> is set and it can be rated. Returns the
    /// match id, and in <paramref name="changes"/> the rating change of each rated pilot (none when unrated).
    /// </summary>
    public long SaveMatch(MatchRecord m, string? playlist, out IReadOnlyList<RatingChange> changes)
    {
        long id = 0;
        var list = new List<RatingChange>();
        playlist = CleanPlaylist(playlist);
        Tx(() =>
        {
            var now = _clock();
            // who can be rated: counted, signed in, an active name; one person flying two names makes it unrated
            var rated = new List<(string Name, short Team, long Account)>();
            var persons = new HashSet<long>();
            var twice = false;
            if (playlist is not null)
                foreach (var p in m.Pilots.Where(p => p.Counted && p.SignedIn))
                {
                    using var c = Cmd("SELECT id, person_id FROM accounts WHERE name = $n AND status = 'active'", ("$n", p.Name));
                    using var r = c.ExecuteReader();
                    if (!r.Read()) continue;
                    var acct = r.GetInt64(0);
                    if (!r.IsDBNull(1) && !persons.Add(r.GetInt64(1))) twice = true;
                    rated.Add((p.Name, p.Team, acct));
                }
            var isRated = playlist is not null && !twice && rated.Select(p => p.Team).Distinct().Count() >= 2;

            Run("INSERT INTO matches(arena, mode, playlist, started, ended, seconds, winner) VALUES($a, $m, $p, $s, $e, $n, $w)",
                ("$a", m.Arena), ("$m", m.Mode), ("$p", isRated ? playlist! : DBNull.Value), ("$s", Fmt(m.Started)), ("$e", Fmt(m.Ended)),
                ("$n", m.Seconds), ("$w", m.Winner is { } w ? (object)(long)w : DBNull.Value));
            id = Scalar("SELECT last_insert_rowid()");
            foreach (var t in m.Teams)
                Run("INSERT INTO match_teams(match_id, team, score, place) VALUES($id, $t, $s, $p)",
                    ("$id", id), ("$t", (long)t.Team), ("$s", t.Score), ("$p", t.Place));

            var before = new Dictionary<string, GlickoRating>(StringComparer.OrdinalIgnoreCase);
            var after = new Dictionary<string, GlickoRating>(StringComparer.OrdinalIgnoreCase);
            if (isRated)
            {
                foreach (var (name, _, acct) in rated) before[name] = CurrentRating(acct, playlist!, now);
                var teams = m.Teams.Where(t => rated.Any(p => p.Team == t.Team)).ToList();
                after = MatchRating.Rate(teams, rated.Select(p => (p.Name, p.Team)).ToList(), before);
                var places = teams.Select(t => t.Place).Distinct().Count();
                foreach (var (name, team, acct) in rated)
                {
                    var place = teams.First(t => t.Team == team).Place;
                    var (win, loss, draw) = places == 1 ? (0, 0, 1) : place == 1 ? (1, 0, 0) : (0, 1, 0);
                    var a = after[name];
                    Run("""
                        INSERT INTO ratings(account_id, playlist, rating, rd, volatility, games, wins, losses, draws, last_played)
                        VALUES($id, $p, $r, $rd, $v, 1, $w, $l, $d, $t)
                        ON CONFLICT(account_id, playlist) DO UPDATE SET rating = $r, rd = $rd, volatility = $v, games = games + 1,
                          wins = wins + $w, losses = losses + $l, draws = draws + $d, last_played = $t
                        """, ("$id", acct), ("$p", playlist!), ("$r", a.Rating), ("$rd", a.Rd), ("$v", a.Volatility),
                        ("$w", win), ("$l", loss), ("$d", draw), ("$t", Fmt(now)));
                    list.Add(new RatingChange(name, playlist!, Round(before[name].Rating), Round(a.Rating)));
                }
            }
            foreach (var p in m.Pilots)
            {
                var acct = rated.FirstOrDefault(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase)).Account;
                Run("""
                    INSERT INTO match_pilots(match_id, name, account_id, team, kills, deaths, seconds, counted, rating_before, rating_after)
                    VALUES($id, $n, $a, $t, $k, $d, $s, $c, $b, $f)
                    """, ("$id", id), ("$n", p.Name), ("$a", acct != 0 ? acct : DBNull.Value), ("$t", (long)p.Team),
                    ("$k", p.Kills), ("$d", p.Deaths), ("$s", p.Seconds), ("$c", p.Counted ? 1 : 0),
                    ("$b", before.TryGetValue(p.Name, out var b) ? b.Rating : DBNull.Value),
                    ("$f", after.TryGetValue(p.Name, out var f) ? f.Rating : DBNull.Value));
            }
            return Ok("");
        });
        changes = list;
        return id;
    }

    /// <summary>Under the lock: the rating as of now (RD grown for each day since the last game), or a fresh one.</summary>
    private GlickoRating CurrentRating(long account, string playlist, DateTimeOffset now)
    {
        using var c = Cmd("SELECT rating, rd, volatility, last_played FROM ratings WHERE account_id = $a AND playlist = $p",
            ("$a", account), ("$p", playlist));
        using var r = c.ExecuteReader();
        if (!r.Read()) return GlickoRating.Start;
        var g = new GlickoRating(r.GetDouble(0), r.GetDouble(1), r.GetDouble(2));
        return Glicko2.Idle(g, Math.Floor((now - Parse(r.GetString(3))).TotalDays));
    }

    private static int Round(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

    // ---- reading ----------------------------------------------------------------------------------------------

    /// <summary>The ratings of the pilot name <paramref name="name"/>, best first.</summary>
    public IReadOnlyList<PilotRating> RatingsOf(string name)
    {
        lock (_gate)
        {
            var list = new List<PilotRating>();
            using var c = Cmd("""
                SELECT r.playlist, r.rating, r.rd, r.games, r.wins, r.losses, r.draws, r.last_played
                FROM ratings r JOIN accounts a ON a.id = r.account_id
                WHERE a.name = $n ORDER BY r.rating DESC
                """, ("$n", (name ?? "").Trim()));
            using var r = c.ExecuteReader();
            while (r.Read())
                list.Add(new PilotRating(r.GetString(0), Round(r.GetDouble(1)), Round(r.GetDouble(2)), r.GetInt32(3), r.GetInt32(4),
                    r.GetInt32(5), r.GetInt32(6), Parse(r.GetString(7))));
            return list;
        }
    }

    /// <summary>A page of the playlist's leaderboard (pilots with enough games, profiles staff hid left out), and how many rows it has.</summary>
    public IReadOnlyList<LeaderRow> Leaderboard(string playlist, int page, out int total)
    {
        lock (_gate)
        {
            const string from = """
                FROM ratings r JOIN accounts a ON a.id = r.account_id
                LEFT JOIN pilot_profiles pp ON pp.account_id = a.id
                WHERE r.playlist = $p AND r.games >= $g AND a.status = 'active' AND COALESCE(pp.mod_hidden, 0) = 0
                """;
            total = (int)Scalar("SELECT COUNT(*) " + from, ("$p", playlist), ("$g", LeaderboardMinGames));
            var skip = Math.Max(0, page - 1) * LeaderboardPage;
            var list = new List<LeaderRow>();
            using var c = Cmd($"SELECT a.name, r.rating, r.rd, r.games, r.wins, r.losses, r.draws {from} ORDER BY r.rating DESC, a.name COLLATE NOCASE LIMIT $n OFFSET $o",
                ("$p", playlist), ("$g", LeaderboardMinGames), ("$n", LeaderboardPage), ("$o", skip));
            using var r = c.ExecuteReader();
            var rank = skip;
            while (r.Read())
                list.Add(new LeaderRow(++rank, r.GetString(0), Round(r.GetDouble(1)), Round(r.GetDouble(2)), r.GetInt32(3), r.GetInt32(4),
                    r.GetInt32(5), r.GetInt32(6)));
            return list;
        }
    }

    /// <summary>The pilot's place on the playlist's leaderboard (1 = top), or null when they aren't on it.</summary>
    public int? LeaderboardRank(string name, string playlist)
    {
        lock (_gate)
        {
            using var c = Cmd("""
                SELECT 1 + (SELECT COUNT(*) FROM ratings r2 JOIN accounts a2 ON a2.id = r2.account_id
                            LEFT JOIN pilot_profiles p2 ON p2.account_id = a2.id
                            WHERE r2.playlist = r.playlist AND r2.games >= $g AND a2.status = 'active'
                              AND COALESCE(p2.mod_hidden, 0) = 0 AND r2.rating > r.rating)
                FROM ratings r JOIN accounts a ON a.id = r.account_id
                WHERE a.name = $n AND r.playlist = $p AND r.games >= $g
                """, ("$n", (name ?? "").Trim()), ("$p", playlist), ("$g", LeaderboardMinGames));
            return c.ExecuteScalar() is long n ? (int)n : null;
        }
    }

    /// <summary>The pilot's most recent matches, newest first.</summary>
    public IReadOnlyList<PilotMatch> MatchesOf(string name, int count)
    {
        lock (_gate)
        {
            var rows = new List<(long Id, MatchLine Line)>();
            using (var c = Cmd("""
                SELECT match_id, name, team, kills, deaths, seconds, counted, rating_before, rating_after
                FROM match_pilots WHERE name = $n ORDER BY match_id DESC LIMIT $c
                """, ("$n", (name ?? "").Trim()), ("$c", Math.Clamp(count, 1, 100))))
            using (var r = c.ExecuteReader())
                while (r.Read()) rows.Add((r.GetInt64(0), ReadLine(r, 1)));
            var list = new List<PilotMatch>();
            foreach (var (id, line) in rows)
            {
                if (MatchSummaryLocked(id) is not { } m) continue;
                var place = (int)Scalar("SELECT COALESCE((SELECT place FROM match_teams WHERE match_id = $id AND team = $t), 0)",
                    ("$id", id), ("$t", (long)line.Team));
                list.Add(new PilotMatch(m, line, place));
            }
            return list;
        }
    }

    /// <summary>One match in full, or null.</summary>
    public MatchDetail? Match(long id)
    {
        lock (_gate)
        {
            if (MatchSummaryLocked(id) is not { } m) return null;
            return new MatchDetail(m, TeamsLocked(id), PilotsLocked(id));
        }
    }

    private MatchSummary? MatchSummaryLocked(long id)
    {
        using var c = Cmd("SELECT arena, mode, playlist, ended, seconds, winner FROM matches WHERE id = $id", ("$id", id));
        using var r = c.ExecuteReader();
        if (!r.Read()) return null;
        var teams = TeamsLocked(id);
        var score = string.Join(" · ", teams.OrderBy(t => t.Team).Select(t => $"{MapLabels.TeamName(t.Team)} {t.Score}"));
        return new MatchSummary(id, r.GetString(0), r.GetString(1), Str(r, 2), Parse(r.GetString(3)), r.GetInt32(4),
            r.IsDBNull(5) ? null : (short)r.GetInt64(5), score);
    }

    private List<MatchTeam> TeamsLocked(long id)
    {
        var list = new List<MatchTeam>();
        using var c = Cmd("SELECT team, score, place FROM match_teams WHERE match_id = $id ORDER BY place, team", ("$id", id));
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add(new MatchTeam((short)r.GetInt64(0), r.GetInt32(1), r.GetInt32(2)));
        return list;
    }

    private List<MatchLine> PilotsLocked(long id)
    {
        var list = new List<MatchLine>();
        using var c = Cmd("""
            SELECT name, team, kills, deaths, seconds, counted, rating_before, rating_after
            FROM match_pilots WHERE match_id = $id ORDER BY team, kills DESC, name COLLATE NOCASE
            """, ("$id", id));
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add(ReadLine(r, 0));
        return list;
    }

    private static MatchLine ReadLine(Microsoft.Data.Sqlite.SqliteDataReader r, int o) => new(
        r.GetString(o), (short)r.GetInt64(o + 1), r.GetInt32(o + 2), r.GetInt32(o + 3), r.GetInt32(o + 4), r.GetInt64(o + 5) != 0,
        r.IsDBNull(o + 6) ? null : Round(r.GetDouble(o + 6)), r.IsDBNull(o + 7) ? null : Round(r.GetDouble(o + 7)));
}
