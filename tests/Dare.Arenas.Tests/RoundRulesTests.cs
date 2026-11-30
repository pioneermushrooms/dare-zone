using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// Lives, the round score and the rules settings.
public sealed class RoundRulesTests
{
    [Fact]
    public void parse_rule()
    {
        Assert.Equal(GameRule.Ctf, RulesConfig.ParseRule("ctf"));
        Assert.Equal(GameRule.HoldBase, RulesConfig.ParseRule(" HoldBase "));
        Assert.Equal(GameRule.None, RulesConfig.ParseRule("nonsense"));
        Assert.Equal(GameRule.None, RulesConfig.ParseRule(null));
        Assert.Equal(GameRule.None, RulesConfig.ParseRule("1")); // numbers aren't names
    }

    [Fact]
    public void config_any_is_false_for_an_arena_with_none_set()
    {
        Assert.False(new RulesConfig(GameRule.None, 0, 0, 0, 1000, true, 30, 30, 500).Any);
        Assert.True(new RulesConfig(GameRule.None, 3, 0, 0, 1000, true, 30, 30, 500).Any);
        Assert.True(new RulesConfig(GameRule.None, 0, 5, 0, 1000, true, 30, 30, 500).Any);
        Assert.True(new RulesConfig(GameRule.Ctf, 0, 0, 0, 1000, true, 30, 30, 500).Any);
    }

    // ---- lives --------------------------------------------------------------------------------

    [Fact]
    public void deaths_take_lives_and_zero_is_out()
    {
        var l = new LivesLedger(2);
        Assert.Equal(2, l.Join(1, 0));
        Assert.Equal(1, l.Died(1));
        Assert.Equal(0, l.Died(1));
        Assert.Equal(0, l.Died(1));
        Assert.Equal(0, l.LivesOf(1));
        Assert.True(l.TeamOut(0));
        Assert.True(l.Knows(1));
        Assert.False(l.Knows(2));
    }

    [Fact]
    public void leaving_and_rejoining_keeps_your_lives()
    {
        var l = new LivesLedger(3);
        l.Join(1, 0); l.Join(2, 0);
        l.Died(1);
        Assert.Equal(2, l.Join(1, 0)); // left and came back
        l.Died(1); l.Died(1);
        Assert.Equal(0, l.Join(1, 0)); // out, even after rejoining
    }

    [Fact]
    public void freq_change_keeps_lives()
    {
        var l = new LivesLedger(3);
        l.Join(1, 0); l.Join(2, 1);
        l.Died(1);
        l.Moved(1, 1);
        Assert.Equal(2, l.LivesOf(1));
        Assert.Equal(2, l.Join(1, 1));
        Assert.False(l.TeamOut(0)); // Red has nobody now: empty, not out
    }

    [Fact]
    public void a_pilot_who_left_doesnt_keep_their_team_alive()
    {
        var l = new LivesLedger(1);
        l.Join(1, 0); l.Join(2, 0); l.Join(3, 1);
        l.Leave(2);
        l.Died(1);
        Assert.True(l.TeamOut(0));
        Assert.Equal((short)1, l.LastTeam());
        Assert.Equal(0, l.Join(2, 0)); // coming back to a team that's out
    }

    [Fact]
    public void a_late_joiner_gets_the_fewest_on_their_team()
    {
        var l = new LivesLedger(5);
        l.Join(1, 0); l.Join(2, 0);
        l.Died(1); l.Died(1); // 3
        l.Died(2);            // 4
        Assert.Equal(3, l.Join(3, 0));
        Assert.Equal(5, l.Join(4, 1)); // a team with nobody yet
    }

    [Fact]
    public void a_team_that_is_out_stays_out()
    {
        var l = new LivesLedger(1);
        l.Join(1, 0); l.Join(2, 1);
        l.Died(1);
        Assert.True(l.TeamOut(0));
        Assert.Equal(0, l.Join(3, 0)); // a new Red pilot can't revive Red
        Assert.True(l.TeamOut(0));
    }

    [Fact]
    public void last_team_needs_two_teams_to_have_played()
    {
        var l = new LivesLedger(1);
        l.Join(1, 0);
        Assert.Null(l.LastTeam()); // only Red has played
        l.Join(2, 1); l.Join(3, 2);
        Assert.Null(l.LastTeam());
        l.Died(2);
        Assert.Null(l.LastTeam()); // Red and Green left
        l.Died(3);
        Assert.Equal((short)0, l.LastTeam());
    }

    [Fact]
    public void a_team_that_only_went_to_spectator_doesnt_lose()
    {
        var l = new LivesLedger(2);
        l.Join(1, 0); l.Join(2, 1);
        l.Leave(2); // Blue's only pilot spectates by choice
        Assert.Null(l.LastTeam());
        Assert.False(l.TeamOut(1));
    }

    [Fact]
    public void moving_onto_a_team_thats_out_doesnt_revive_it()
    {
        var l = new LivesLedger(1);
        l.Join(1, 0); l.Join(2, 1); l.Join(3, 2);
        l.Died(1); // Red is out
        l.Moved(3, 0);
        Assert.Equal(0, l.LivesOf(3));
        Assert.True(l.TeamOut(0));
    }

    [Fact]
    public void start_round_resets()
    {
        var l = new LivesLedger(1);
        l.Join(1, 0); l.Join(2, 1); l.Died(1);
        l.StartRound();
        Assert.False(l.TeamOut(0));
        Assert.Equal(1, l.Join(1, 0));
        Assert.Null(l.LastTeam());
    }

    // ---- score --------------------------------------------------------------------------------

    [Fact]
    public void first_to_n_wins()
    {
        var s = new RoundScore(2);
        Assert.Equal(1, s.Add(0));
        Assert.Null(s.Winner);
        s.Add(1); s.Add(1);
        Assert.Equal((short)1, s.Winner);
        s.Add(0); s.Add(0);
        Assert.Equal((short)1, s.Winner); // the first to get there
        Assert.Null(new RoundScore(0).Winner);
        var off = new RoundScore(0); off.Add(0, 99);
        Assert.Null(off.Winner);
    }

    [Fact]
    public void leader_is_null_on_a_tie()
    {
        var s = new RoundScore(0);
        Assert.Null(s.Leader());
        s.Add(0); s.Add(1);
        Assert.Null(s.Leader());
        s.Add(1);
        Assert.Equal((short)1, s.Leader());
        s.Reset();
        Assert.Empty(s.Scores);
        Assert.Null(s.Winner);
    }

    [Fact]
    public void line_names_teams()
    {
        var s = new RoundScore(3);
        s.Add(1); s.Add(0, 2);
        Assert.Equal("Red 2 · Blue 1", s.Line());
        s.Add(7);
        Assert.Equal("Red 2 · Blue 1 · Freq 7 1", s.Line());
    }

    // ---- what the round score counts (Phase 6: goals in Powerball) ------------------------------

    [Fact]
    public void score_word_follows_the_rule_and_goals()
    {
        Assert.Equal("goals", new RulesConfig(GameRule.None, 0, 5, 0, 1000, true, 30, 30, 500, Goals: true).ScoreWord);
        Assert.Equal("kills", new RulesConfig(GameRule.None, 0, 5, 0, 1000, true, 30, 30, 500).ScoreWord);
        Assert.Equal("captures", new RulesConfig(GameRule.Ctf, 0, 3, 0, 1000, true, 30, 30, 500).ScoreWord);
        Assert.Equal("base holds", new RulesConfig(GameRule.HoldBase, 0, 3, 0, 1000, true, 30, 30, 500).ScoreWord);
    }

    [Fact]
    public void fifth_goal_wins()
    {
        var s = new RoundScore(5);
        s.Add(0, 0); s.Add(1, 0);
        for (var i = 0; i < 4; i++) s.Add(0);
        Assert.Null(s.Winner);
        s.Add(1);
        s.Add(0);
        Assert.Equal((short)0, s.Winner);
    }
}
