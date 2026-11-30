using Dare.Arenas.Core;
using Microsoft.Data.Sqlite;

namespace Dare.Arenas.Tests;

// Glicko-2, the match tracker (who flew, for how long, kills, places) and the store (saving, rating, leaderboard).
public sealed class MatchRatingTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-matches-{Guid.NewGuid():N}.db");
    private DateTimeOffset _now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private readonly AccountStore _s;

    public MatchRatingTests() => _s = new AccountStore(_db, () => _now);

    public void Dispose()
    {
        _s.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm", _db + "-journal" })
            try { File.Delete(f); } catch { }
    }

    private Account Make(string name, string? email = null)
    {
        email ??= $"{name.Replace(" ", "").ToLowerInvariant()}@example.com";
        Assert.True(_s.StartSignup(name, "hunter22pw", email, out var code).Ok);
        Assert.True(_s.VerifySignup(email, code, out var a).Ok);
        return a!;
    }

    // ---- Glicko-2 ---------------------------------------------------------------------------------------------

    [Fact]
    public void glicko2_matches_glickmans_worked_example()
    {
        var r = Glicko2.Update(new GlickoRating(1500, 200, 0.06),
        [
            (new GlickoRating(1400, 30, 0.06), 1),
            (new GlickoRating(1550, 100, 0.06), 0),
            (new GlickoRating(1700, 300, 0.06), 0),
        ]);
        Assert.Equal(1464.06, r.Rating, 1);
        Assert.Equal(151.52, r.Rd, 1);
        Assert.Equal(0.05999, r.Volatility, 4);
    }

    [Fact]
    public void idle_time_grows_rd_up_to_the_start_value()
    {
        var r = new GlickoRating(1600, 60, 0.06);
        Assert.True(Glicko2.Idle(r, 30).Rd > 60);
        Assert.Equal(350, Glicko2.Idle(r, 1_000_000).Rd);
        Assert.Equal(r, Glicko2.Idle(r, 0));
    }

    // ---- the tracker ------------------------------------------------------------------------------------------

    private MatchTracker Tracker() => new("ctf", "ctf", _now);

    [Fact]
    public void a_match_counts_pilots_by_time_and_kills_and_places_the_winner_first()
    {
        var t = Tracker();
        t.Fly("Kim", true, 0, _now);
        t.Fly("Lee", true, 1, _now);
        t.Fly("Max", false, 1, _now + TimeSpan.FromSeconds(250)); // 50 s of 300: under 40 %
        t.Kill("Kim", 0, "Lee", 1);
        t.Kill("Kim", 0, "Lee", 1);
        t.Kill("Lee", 1, "Max", 1); // a team kill: a death, no kill
        var m = t.Finish(_now + TimeSpan.FromMinutes(5), winner: 1, scores: new Dictionary<short, int> { [0] = 1, [1] = 3 })!;
        Assert.Equal(300, m.Seconds);
        Assert.Equal((short)1, m.Winner);
        Assert.Equal([new MatchTeam(1, 3, 1), new MatchTeam(0, 1, 2)], m.Teams);
        Assert.Equal(new MatchPilot("Kim", true, 0, 2, 0, 300, true), m.Pilots[0]);
        Assert.Equal(new MatchPilot("Lee", true, 1, 0, 2, 300, true), m.Pilots[1]);
        Assert.Equal(new MatchPilot("Max", false, 1, 0, 1, 50, false), m.Pilots[2]);
    }

    [Fact]
    public void without_a_score_kills_are_the_score_and_equal_scores_share_a_place()
    {
        var t = Tracker();
        t.Fly("A", true, 0, _now);
        t.Fly("B", true, 1, _now);
        t.Fly("C", true, 2, _now);
        t.Kill("A", 0, "C", 2);
        t.Kill("B", 1, "C", 2);
        var m = t.Finish(_now + TimeSpan.FromMinutes(2), winner: null, scores: null)!;
        Assert.Null(m.Winner);
        Assert.Equal([new MatchTeam(0, 1, 1), new MatchTeam(1, 1, 1), new MatchTeam(2, 0, 3)], m.Teams);
    }

    [Fact]
    public void a_pilot_is_on_the_team_they_flew_longest_and_spectating_stops_the_clock()
    {
        var t = Tracker();
        t.Fly("Kim", true, 0, _now);
        t.Fly("Lee", true, 1, _now);
        t.Fly("Kim", true, 1, _now + TimeSpan.FromSeconds(20));
        t.Out("Kim", _now + TimeSpan.FromSeconds(100));
        var m = t.Finish(_now + TimeSpan.FromSeconds(200), null, null);
        Assert.Null(m); // Kim moved to Lee's team: only one team counts
        var t2 = Tracker();
        t2.Fly("Kim", true, 0, _now);
        t2.Fly("Lee", true, 1, _now);
        t2.Fly("Max", true, 0, _now);
        t2.Out("Kim", _now + TimeSpan.FromSeconds(60));
        var m2 = t2.Finish(_now + TimeSpan.FromSeconds(200), null, null)!;
        Assert.Equal(60, m2.Pilots.Single(p => p.Name == "Kim").Seconds);
        Assert.True(m2.Pilots.Single(p => p.Name == "Kim").Counted == false); // 60 s of 200 < 80 s
    }

    [Fact]
    public void short_or_one_sided_matches_are_dropped()
    {
        var t = Tracker();
        t.Fly("Kim", true, 0, _now);
        t.Fly("Lee", true, 1, _now);
        Assert.Null(t.Finish(_now + TimeSpan.FromSeconds(20), null, null));
        var solo = Tracker();
        solo.Fly("Kim", true, 0, _now);
        Assert.Null(solo.Finish(_now + TimeSpan.FromMinutes(10), 0, null));
    }

    // ---- the store --------------------------------------------------------------------------------------------

    private MatchRecord Duel(string winner, string loser, int minutes = 5)
    {
        var t = new MatchTracker("duel", "lives", _now);
        t.Fly(winner, true, 0, _now);
        t.Fly(loser, true, 1, _now);
        t.Kill(winner, 0, loser, 1);
        _now += TimeSpan.FromMinutes(minutes);
        return t.Finish(_now, 0, null)!;
    }

    [Fact]
    public void an_unranked_arena_saves_the_match_without_ratings()
    {
        Make("Kim"); Make("Lee");
        var id = _s.SaveMatch(Duel("Kim", "Lee"), playlist: null, out var changes);
        Assert.Empty(changes);
        Assert.Empty(_s.RatingsOf("Kim"));
        var d = _s.Match(id)!;
        Assert.Null(d.Match.Playlist);
        Assert.Equal("Red 1 · Blue 0", d.Match.Score);
        Assert.Equal(2, d.Pilots.Count);
        Assert.Null(d.Pilots[0].Before);
    }

    [Fact]
    public void a_ranked_match_rates_both_sides_and_counts_wins()
    {
        Make("Kim"); Make("Lee");
        _s.SaveMatch(Duel("Kim", "Lee"), "duel", out var changes);
        Assert.Equal(2, changes.Count);
        var kim = changes.Single(c => c.Name == "Kim");
        Assert.Equal(1500, kim.Before);
        Assert.True(kim.After > 1500);
        Assert.True(changes.Single(c => c.Name == "Lee").After < 1500);
        var r = _s.RatingsOf("Kim").Single();
        Assert.Equal(("duel", 1, 1, 0, 0), (r.Playlist, r.Games, r.Wins, r.Losses, r.Draws));
        Assert.True(r.Provisional);
        var line = _s.MatchesOf("Kim", 10).Single();
        Assert.Equal(1, line.Place);
        Assert.Equal(1500, line.Line.Before);
        Assert.Equal("duel", line.Match.Playlist);
    }

    [Fact]
    public void guests_and_alts_are_not_rated()
    {
        var kim = Make("Kim"); Make("Lee");
        var t = new MatchTracker("duel", "lives", _now);
        t.Fly("Kim", true, 0, _now);
        t.Fly("Wobbly Nebula", false, 1, _now); // a guest
        _now += TimeSpan.FromMinutes(5);
        _s.SaveMatch(t.Finish(_now, 0, null)!, "duel", out var changes);
        Assert.Empty(changes);

        // Kim's second name (the same person) on the other side
        Assert.True(_s.AddPilot(kim.Id, "Kim Two", out _).Ok);
        _s.SaveMatch(Duel("Kim", "Kim Two"), "duel", out changes);
        Assert.Empty(changes);
        _s.SaveMatch(Duel("Kim", "Lee"), "duel", out changes);
        Assert.Equal(2, changes.Count);
    }

    [Fact]
    public void the_leaderboard_lists_pilots_with_five_games_best_first()
    {
        Make("Kim"); Make("Lee"); Make("Max");
        for (var i = 0; i < 5; i++) _s.SaveMatch(Duel("Kim", "Lee"), "duel", out _);
        _s.SaveMatch(Duel("Max", "Lee"), "duel", out _);
        var rows = _s.Leaderboard("duel", 1, out var total);
        Assert.Equal(2, total);
        Assert.Equal(["Kim", "Lee"], rows.Select(r => r.Name));
        Assert.Equal(1, rows[0].Rank);
        Assert.Equal((5, 5, 0), (rows[0].Games, rows[0].Wins, rows[0].Losses));
        Assert.Equal(1, _s.LeaderboardRank("Kim", "duel"));
        Assert.Equal(2, _s.LeaderboardRank("Lee", "duel"));
        Assert.Null(_s.LeaderboardRank("Max", "duel")); // one game: provisional

        Assert.True(_s.ModerateProfile("Kim", clearBio: null, hidden: true).Ok);
        Assert.Equal(["Lee"], _s.Leaderboard("duel", 1, out _).Select(r => r.Name));
    }

    [Fact]
    public void ranked_arenas_are_set_by_staff_with_a_clean_playlist_name()
    {
        Assert.Null(_s.RankedPlaylist("duel"));
        Assert.False(_s.SetRankedArena("duel", "Bad Name!", "Big Dare").Ok);
        Assert.True(_s.SetRankedArena("duel", "Duel", "Big Dare").Ok);
        Assert.Equal("duel", _s.RankedPlaylist("DUEL"));
        Assert.Equal(["duel"], _s.Playlists());
        Assert.True(_s.SetRankedArena("duel", null, "Big Dare").Ok);
        Assert.Null(_s.RankedPlaylist("duel"));
    }

    [Fact]
    public void time_away_makes_the_next_change_bigger()
    {
        Make("Kim"); Make("Lee"); Make("Max"); Make("Ned");
        for (var i = 0; i < 6; i++) { _s.SaveMatch(Duel("Kim", "Lee"), "duel", out _); _s.SaveMatch(Duel("Max", "Ned"), "duel", out _); }
        _s.SaveMatch(Duel("Kim", "Max"), "duel", out var soon);
        _now += TimeSpan.FromDays(200);
        _s.SaveMatch(Duel("Max", "Kim"), "duel", out var later);
        var soonGain = Math.Abs(soon.Single(c => c.Name == "Kim").After - soon.Single(c => c.Name == "Kim").Before);
        var laterLoss = Math.Abs(later.Single(c => c.Name == "Kim").After - later.Single(c => c.Name == "Kim").Before);
        Assert.True(laterLoss > soonGain, $"{laterLoss} vs {soonGain}");
    }

    [Fact]
    public void teams_win_and_lose_together_so_an_even_draw_moves_nobody_much()
    {
        var r = new Dictionary<string, GlickoRating>
        {
            ["Kim"] = new(1900, 80, 0.06), ["Ned"] = new(1300, 80, 0.06),
            ["Lee"] = new(1700, 80, 0.06), ["Max"] = new(1500, 80, 0.06),
        };
        List<(string, short)> pilots = [("Kim", 0), ("Ned", 0), ("Lee", 1), ("Max", 1)];
        var draw = MatchRating.Rate([new MatchTeam(0, 1, 1), new MatchTeam(1, 1, 1)], pilots, r);
        Assert.All(draw, kv => Assert.InRange(kv.Value.Rating - r[kv.Key].Rating, -0.5, 0.5));

        var win = MatchRating.Rate([new MatchTeam(0, 2, 1), new MatchTeam(1, 1, 2)], pilots, r);
        Assert.True(win["Kim"].Rating > 1900 && win["Ned"].Rating > 1300);
        Assert.Equal(win["Kim"].Rating - 1900, win["Ned"].Rating - 1300, 6); // same RD: same change
        Assert.True(win["Lee"].Rating < 1700 && win["Max"].Rating < 1500);
    }
}
