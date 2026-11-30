using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// The matchmaker's team split: as even as the ratings allow, never worse than the snake order it replaces.
public sealed class TeamBalancerTests
{
    private static double[] Avgs(IReadOnlyList<double> r, int[][] teams) => teams.Select(t => t.Average(i => r[i])).ToArray();

    [Fact]
    public void two_teams_get_the_split_with_the_smallest_gap()
    {
        // every split: {1900,1300} vs {1800,1500} = 1600 vs 1650; {1900,1500} vs {1800,1300}; {1900,1800} vs {1500,1300}. Best gap is 50.
        double[] r = [1900, 1800, 1500, 1300];
        var teams = TeamBalancer.Split(r, [2, 2], new Random(1));
        Assert.Equal(50, TeamBalancer.Score(r, teams).Gap, 6);
    }

    [Fact]
    public void it_beats_the_snake_order_where_snake_is_lopsided()
    {
        // 4v4: one star and one new pilot. Snake order (ABBAABBA) gives 2000+1580+1570+1000 = 6150 vs 1600+1590+1560+1550 = 6300.
        double[] r = [2000, 1600, 1590, 1580, 1570, 1560, 1550, 1000];
        var snake = new[] { new[] { 0, 3, 4, 7 }, new[] { 1, 2, 5, 6 } };
        var best = TeamBalancer.Split(r, [4, 4], new Random(2));
        Assert.Equal(37.5, TeamBalancer.Score(r, snake).Gap, 6);
        Assert.Equal(17.5, TeamBalancer.Score(r, best).Gap, 6); // the best there is: 2000+1590+1600+1000 vs the rest, 6190 vs 6260
        Assert.Equal(8, best.SelectMany(t => t).Distinct().Count());
    }

    [Fact]
    public void many_teams_are_improved_by_swaps_and_keep_their_sizes()
    {
        var rnd = new Random(3);
        var r = Enumerable.Range(0, 24).Select(_ => 1000 + rnd.NextDouble() * 1200).ToArray();
        var teams = TeamBalancer.Split(r, [6, 6, 6, 6], new Random(4));
        Assert.All(teams, t => Assert.Equal(6, t.Length));
        Assert.Equal(24, teams.SelectMany(t => t).Distinct().Count());
        var a = Avgs(r, teams);
        Assert.True(a.Max() - a.Min() < 40, $"gap {a.Max() - a.Min()}");
    }

    [Fact]
    public void equal_pilots_are_shuffled_between_fair_splits()
    {
        double[] r = [1500, 1500, 1500, 1500];
        var seen = new HashSet<string>();
        for (var s = 0; s < 30; s++)
            seen.Add(string.Join(",", TeamBalancer.Split(r, [2, 2], new Random(s))[0].OrderBy(i => i)));
        Assert.True(seen.Count > 1);
    }

    [Fact]
    public void win_chance_is_even_for_equal_teams_and_favours_the_stronger()
    {
        Assert.Equal(0.5, TeamBalancer.WinChance(1500, 1500), 6);
        Assert.True(TeamBalancer.WinChance(1700, 1500) > 0.7);
        Assert.Throws<ArgumentException>(() => TeamBalancer.Split([1, 2, 3], [2, 2], new Random()));
    }
}
