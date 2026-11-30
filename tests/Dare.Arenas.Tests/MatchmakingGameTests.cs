using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// The game JSON SubspaceServer's matchmaking stats modules save (TeamVersusStats, OneVersusOneStats), read as our match records.
public sealed class MatchmakingGameTests
{
    private const string TeamGame = """
        {"game_type_id":2,"zone_server_name":"Test","arena":"2v2pub1","box_number":1,
         "start_timestamp":"2026-11-30T05:00:00Z","end_timestamp":"2026-11-30T05:10:00Z","replay_path":null,
         "players":{"Kim":{"squad":""},"Lee":{"squad":""}},
         "team_stats":[
          {"freq":10,"is_winner":true,"score":2,"player_slots":[
            {"player_stats":[{"player":"Kim","lag_outs":0,"kills":3,"deaths":1}]},
            {"player_stats":[{"player":"Max","kills":1,"deaths":2},{"player":"Ned","kills":0,"deaths":0}]}]},
          {"freq":20,"is_winner":false,"score":1,"player_slots":[
            {"player_stats":[{"player":"Lee","kills":2,"deaths":2}]},
            {"player_stats":[{"player":"Oz","kills":0,"deaths":2},{"player":"Lee","kills":1,"deaths":0}]}]}]}
        """;

    [Fact]
    public void a_team_game_becomes_a_match_with_subs_and_the_winner_first()
    {
        var (type, m) = MatchmakingGame.Parse(TeamGame, "2v2")!.Value;
        Assert.Equal(2, type);
        Assert.Equal("2v2pub1", m.Arena);
        Assert.Equal("2v2", m.Mode);
        Assert.Equal(600, m.Seconds);
        Assert.Equal((short)10, m.Winner);
        Assert.Equal([new MatchTeam(10, 2, 1), new MatchTeam(20, 1, 2)], m.Teams);
        Assert.Equal(["Kim", "Max", "Ned", "Lee", "Oz"], m.Pilots.Select(p => p.Name));
        var lee = m.Pilots.Single(p => p.Name == "Lee");
        Assert.Equal((3, 2, (short)20), (lee.Kills, lee.Deaths, lee.Team)); // two slots, one line
        Assert.All(m.Pilots, p => Assert.True(p.Counted));
    }

    [Fact]
    public void a_duel_is_two_one_pilot_teams()
    {
        var json = """
            {"game_type_id":1,"arena":"duel","start_timestamp":"2026-11-30T05:00:00Z","end_timestamp":"2026-11-30T05:02:00Z",
             "solo_stats":[{"player":"Kim","play_duration":"PT2M","is_winner":false,"score":0,"kills":0,"deaths":1},
                           {"player":"Lee","play_duration":"PT1M30S","is_winner":true,"score":1,"kills":1,"deaths":0}]}
            """;
        var (_, m) = MatchmakingGame.Parse(json, "1v1")!.Value;
        Assert.Equal((short)1, m.Winner);
        Assert.Equal([new MatchTeam(1, 1, 1), new MatchTeam(0, 0, 2)], m.Teams);
        Assert.Equal(90, m.Pilots.Single(p => p.Name == "Lee").Seconds);
    }

    [Fact]
    public void anything_else_is_not_a_game()
    {
        Assert.Null(MatchmakingGame.Parse("{}", "x"));
        Assert.Null(MatchmakingGame.Parse("not json", "x"));
        Assert.Null(MatchmakingGame.Parse("""{"start_timestamp":"2026-11-30T05:00:00Z","end_timestamp":"2026-11-30T05:02:00Z","team_stats":[]}""", "x"));
    }
}
