namespace Dare.Arenas.Core;

/// <summary>One pilot's line in a finished match. <paramref name="Counted"/>: present long enough to count (and be rated).</summary>
public sealed record MatchPilot(string Name, bool SignedIn, short Team, int Kills, int Deaths, int Seconds, bool Counted);

/// <summary>One team's line: its score (captures, holds or kills) and its place (1 = first; equal scores share one).</summary>
public sealed record MatchTeam(short Team, int Score, int Place);

/// <summary>A finished match, ready to save. <paramref name="Winner"/> is null for a draw or a round nobody won.</summary>
public sealed record MatchRecord(string Arena, string Mode, DateTimeOffset Started, DateTimeOffset Ended, short? Winner,
    IReadOnlyList<MatchTeam> Teams, IReadOnlyList<MatchPilot> Pilots)
{
    public int Seconds => (int)Math.Round((Ended - Started).TotalSeconds);
}

/// <summary>
/// Follows one arena's current match (a round): who flew, on which team and for how long, kills and deaths. The
/// plugin feeds it from the round code and the kill/ship callbacks and asks for the record when the round ends.
/// Pilots are keyed by name (case-insensitive). Not thread-safe (mainloop).
/// Spec: docs/superpowers/specs/2026-11-29-match-records-rankings-design.md.
/// </summary>
public sealed class MatchTracker(string arena, string mode, DateTimeOffset started)
{
    /// <summary>A match shorter than this is dropped.</summary>
    public static readonly TimeSpan MinLength = TimeSpan.FromSeconds(30);
    /// <summary>A pilot counts after max(30 s, this share of the match) in a ship.</summary>
    public const double MinShare = 0.4;

    private sealed class Pilot
    {
        public required string Name;
        public bool SignedIn;
        public short? Team; // in a ship on this team now; null when out
        public DateTimeOffset Since;
        public readonly Dictionary<short, TimeSpan> Time = new();
        public int Kills, Deaths;
    }

    private readonly Dictionary<string, Pilot> _pilots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<short, int> _teamKills = new();

    public string Arena { get; } = arena;
    public string Mode { get; set; } = mode;
    public DateTimeOffset Started { get; } = started;

    /// <summary>The pilot is in a ship on <paramref name="team"/> from now (a freq change counts as leaving one team for another).</summary>
    public void Fly(string name, bool signedIn, short team, DateTimeOffset now)
    {
        if (!_pilots.TryGetValue(name, out var p)) _pilots[name] = p = new Pilot { Name = name };
        p.SignedIn |= signedIn;
        if (p.Team == team) return;
        Stop(p, now);
        p.Team = team;
        p.Since = now;
    }

    /// <summary>Spectating or gone: their time stops.</summary>
    public void Out(string name, DateTimeOffset now)
    {
        if (_pilots.TryGetValue(name, out var p)) Stop(p, now);
    }

    public void Kill(string killer, short killerTeam, string killed, short killedTeam)
    {
        if (string.Equals(killer, killed, StringComparison.OrdinalIgnoreCase)) return;
        if (_pilots.TryGetValue(killed, out var d)) d.Deaths++;
        if (killerTeam == killedTeam) return; // a team kill isn't a kill
        if (_pilots.TryGetValue(killer, out var k)) k.Kills++;
        _teamKills[killerTeam] = _teamKills.GetValueOrDefault(killerTeam) + 1;
    }

    /// <summary>
    /// The finished match, or null when it doesn't count (too short, or fewer than two teams with a pilot who counts).
    /// <paramref name="scores"/>: the round's team scores when the mode keeps one; otherwise kills are the score.
    /// </summary>
    public MatchRecord? Finish(DateTimeOffset now, short? winner, IReadOnlyDictionary<short, int>? scores)
    {
        var length = now - Started;
        foreach (var p in _pilots.Values) Stop(p, now);
        if (length < MinLength) return null;
        var need = TimeSpan.FromSeconds(Math.Max(30, length.TotalSeconds * MinShare));

        var pilots = new List<MatchPilot>();
        foreach (var p in _pilots.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (p.Time.Count == 0) continue;
            var (team, _) = p.Time.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First();
            var total = TimeSpan.FromTicks(p.Time.Values.Sum(t => t.Ticks));
            pilots.Add(new MatchPilot(p.Name, p.SignedIn, team, p.Kills, p.Deaths, (int)Math.Round(total.TotalSeconds), total >= need));
        }
        var teamsPlayed = pilots.Where(p => p.Counted).Select(p => p.Team).Distinct().OrderBy(t => t).ToList();
        if (teamsPlayed.Count < 2) return null;

        var useScores = scores is { Count: > 0 };
        var teamScores = teamsPlayed.ToDictionary(t => t, t => useScores ? scores!.GetValueOrDefault(t) : _teamKills.GetValueOrDefault(t));
        if (winner is { } w && !teamsPlayed.Contains(w)) winner = null; // a winner nobody counted for: no winner
        var teams = Places(teamsPlayed, teamScores, winner);
        return new MatchRecord(Arena, Mode, Started, now, winner, teams, pilots);
    }

    /// <summary>The winner first, then by score; equal scores share a place.</summary>
    internal static List<MatchTeam> Places(IReadOnlyList<short> teams, IReadOnlyDictionary<short, int> scores, short? winner)
    {
        var order = teams.OrderByDescending(t => t == winner).ThenByDescending(t => scores[t]).ThenBy(t => t).ToList();
        var list = new List<MatchTeam>();
        for (var i = 0; i < order.Count; i++)
        {
            var t = order[i];
            var place = i == 0 || (winner is not null && i == 1) || scores[t] != scores[order[i - 1]] ? i + 1 : list[i - 1].Place;
            list.Add(new MatchTeam(t, scores[t], place));
        }
        return list;
    }

    private static void Stop(Pilot p, DateTimeOffset now)
    {
        if (p.Team is not { } t) return;
        if (now > p.Since) p.Time[t] = p.Time.GetValueOrDefault(t) + (now - p.Since);
        p.Team = null;
    }
}

/// <summary>
/// Turns a match's places into Glicko-2 games. Pilots win and lose as a team: the expected result comes from their
/// team's average rating against each other team's (average rating, RMS RD), and each pilot moves by the change that
/// result means for their team, scaled by their own RD (a new pilot moves more, a settled one less). So an even match
/// that ends even moves nobody much, whoever carried. Higher place wins, the same place draws. Pure.
/// </summary>
public static class MatchRating
{
    /// <summary>New ratings for the pilots (name → rating before), by team and place.</summary>
    public static Dictionary<string, GlickoRating> Rate(IReadOnlyList<MatchTeam> teams,
        IReadOnlyList<(string Name, short Team)> pilots, IReadOnlyDictionary<string, GlickoRating> current)
    {
        var byTeam = pilots.GroupBy(p => p.Team).ToDictionary(g => g.Key, g => g.Select(p => current[p.Name]).ToList());
        var composite = byTeam.ToDictionary(kv => kv.Key, kv => new GlickoRating(
            kv.Value.Average(r => r.Rating), Math.Sqrt(kv.Value.Average(r => r.Rd * r.Rd)), 0.06));
        var place = teams.ToDictionary(t => t.Team, t => t.Place);
        var result = new Dictionary<string, GlickoRating>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, team) in pilots)
        {
            var games = new List<(GlickoRating, double)>();
            foreach (var other in composite.Keys)
            {
                if (other == team || !place.ContainsKey(other)) continue;
                var score = place[team] < place[other] ? 1 : place[team] == place[other] ? 0.5 : 0;
                games.Add((composite[other], score));
            }
            // the pilot's own RD and volatility, at their team's rating: the change is the team's, sized for this pilot
            var me = current[name];
            var asTeam = Glicko2.Update(me with { Rating = composite[team].Rating }, games);
            result[name] = asTeam with { Rating = me.Rating + (asTeam.Rating - composite[team].Rating) };
        }
        return result;
    }
}
