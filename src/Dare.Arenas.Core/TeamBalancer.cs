namespace Dare.Arenas.Core;

/// <summary>
/// Splits queued pilots into teams as evenly as their ratings allow: the smallest gap between the strongest and the
/// weakest team's average rating (then the smallest spread overall). Two teams of up to 16 pilots in all: every split
/// is tried. Bigger or more teams: a greedy split, then swapping pairs across teams while that narrows the gap.
/// Among equally fair splits one is picked at random, so the same group doesn't always get the same teams. Pure.
/// </summary>
public static class TeamBalancer
{
    private const int ExhaustiveMax = 16;

    /// <summary>Teams of the given sizes (they must add up to the pilots), by index into <paramref name="ratings"/>.</summary>
    public static int[][] Split(IReadOnlyList<double> ratings, IReadOnlyList<int> sizes, Random random)
    {
        if (sizes.Sum() != ratings.Count) throw new ArgumentException("Team sizes must add up to the pilots.");
        if (sizes.Count < 2) return [Enumerable.Range(0, ratings.Count).ToArray()];
        return sizes.Count == 2 && ratings.Count <= ExhaustiveMax
            ? Exhaustive(ratings, sizes[0], random)
            : Improve(ratings, Greedy(ratings, sizes), random);
    }

    /// <summary>The gap between the strongest and weakest team's average, and the sum of squared distances from the mean.</summary>
    public static (double Gap, double Spread) Score(IReadOnlyList<double> ratings, int[][] teams)
    {
        var avgs = teams.Select(t => t.Length == 0 ? 0 : t.Average(i => ratings[i])).ToList();
        var mean = avgs.Average();
        return (avgs.Max() - avgs.Min(), avgs.Sum(a => (a - mean) * (a - mean)));
    }

    /// <summary>The chance the first team beats the second (Elo/Glicko expectation on the team averages).</summary>
    public static double WinChance(double avgA, double avgB) => 1 / (1 + Math.Pow(10, (avgB - avgA) / 400));

    private static int[][] Exhaustive(IReadOnlyList<double> ratings, int sizeA, Random random)
    {
        var n = ratings.Count;
        var best = new List<int>();
        var bestScore = (double.MaxValue, double.MaxValue);
        // pilot 0 always on team A when the teams are the same size, so each split is tried once
        for (var mask = 0; mask < 1 << n; mask++)
        {
            if (System.Numerics.BitOperations.PopCount((uint)mask) != sizeA) continue;
            if (sizeA * 2 == n && (mask & 1) == 0) continue;
            var score = Score(ratings, ToTeams(mask, n));
            var cmp = Compare(score, bestScore);
            if (cmp < 0) { best.Clear(); best.Add(mask); bestScore = score; }
            else if (cmp == 0) best.Add(mask);
        }
        return ToTeams(best[random.Next(best.Count)], n);
    }

    private static int[][] ToTeams(int mask, int n)
    {
        var a = new List<int>(); var b = new List<int>();
        for (var i = 0; i < n; i++) ((mask >> i & 1) == 1 ? a : b).Add(i);
        return [a.ToArray(), b.ToArray()];
    }

    /// <summary>Strongest first, each pilot to the team with room and the lowest total so far.</summary>
    private static int[][] Greedy(IReadOnlyList<double> ratings, IReadOnlyList<int> sizes)
    {
        var teams = sizes.Select(_ => new List<int>()).ToList();
        var sums = new double[sizes.Count];
        foreach (var i in Enumerable.Range(0, ratings.Count).OrderByDescending(i => ratings[i]))
        {
            var t = Enumerable.Range(0, sizes.Count).Where(k => teams[k].Count < sizes[k]).OrderBy(k => sums[k]).First();
            teams[t].Add(i);
            sums[t] += ratings[i];
        }
        return teams.Select(x => x.ToArray()).ToArray();
    }

    private static int[][] Improve(IReadOnlyList<double> ratings, int[][] teams, Random random)
    {
        var score = Score(ratings, teams);
        for (var round = 0; round < 1000; round++)
        {
            var improved = false;
            for (var a = 0; a < teams.Length && !improved; a++)
                for (var b = a + 1; b < teams.Length && !improved; b++)
                    foreach (var i in Enumerable.Range(0, teams[a].Length).OrderBy(_ => random.Next()))
                    {
                        for (var j = 0; j < teams[b].Length; j++)
                        {
                            (teams[a][i], teams[b][j]) = (teams[b][j], teams[a][i]);
                            var s = Score(ratings, teams);
                            if (Compare(s, score) < 0) { score = s; improved = true; break; }
                            (teams[a][i], teams[b][j]) = (teams[b][j], teams[a][i]);
                        }
                        if (improved) break;
                    }
            if (!improved) break;
        }
        return teams;
    }

    private static int Compare((double Gap, double Spread) x, (double Gap, double Spread) y)
    {
        const double eps = 1e-9;
        if (Math.Abs(x.Gap - y.Gap) > eps) return x.Gap < y.Gap ? -1 : 1;
        if (Math.Abs(x.Spread - y.Spread) > eps) return x.Spread < y.Spread ? -1 : 1;
        return 0;
    }
}
