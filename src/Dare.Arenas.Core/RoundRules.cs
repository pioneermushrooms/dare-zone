namespace Dare.Arenas.Core;

/// <summary>The game type the plugin runs (GameMode:Rule).</summary>
public enum GameRule { None, Ctf, HoldBase }

/// <summary>An arena's rules settings (GameMode:*). Spec: docs/superpowers/specs/2026-11-29-game-mode-phase4-rules-design.md.</summary>
public sealed record RulesConfig(GameRule Rule, int Lives, int WinScore, int RoundReward, int CaptureReward,
    bool CtfNeedOwnFlag, int CtfReturnSec, int HoldBaseSec, int HoldBaseReward, bool Goals = false)
{
    /// <summary>What the round score counts: captures (CTF), base holds, goals (a ball game with no rule: Goals), or kills.</summary>
    public string ScoreWord => Rule switch
    {
        GameRule.Ctf => "captures",
        GameRule.HoldBase => "base holds",
        _ => Goals ? "goals" : "kills",
    };

    /// <summary>Whether the arena uses any of the rules; when false it behaves as before Phase 4.</summary>
    public bool Any => Rule != GameRule.None || Lives > 0 || WinScore > 0;

    public static GameRule ParseRule(string? s)
    {
        var t = s?.Trim();
        return !string.IsNullOrEmpty(t) && !char.IsDigit(t[0]) && Enum.TryParse<GameRule>(t, ignoreCase: true, out var r) && Enum.IsDefined(r) ? r : GameRule.None;
    }
}

/// <summary>
/// Lives for one round. Pilots are kept by id with their team, lives and whether they're in the arena, so leaving and
/// coming back (or changing team) never gives fresh lives. A team with pilots here and none with lives is out, and
/// stays out for the round: anyone joining it gets none. Not thread-safe (mainloop).
/// </summary>
public sealed class LivesLedger(int lives)
{
    private sealed class Pilot { public short Team; public int Lives; public bool Here; }
    private readonly Dictionary<int, Pilot> _pilots = new();
    private readonly HashSet<short> _out = new(), _played = new();

    public int Lives { get; } = lives;

    public int Join(int playerId, short team)
    {
        _played.Add(team);
        if (_pilots.TryGetValue(playerId, out var p))
        {
            p.Team = team; p.Here = true;
            if (_out.Contains(team)) p.Lives = 0;
        }
        else
        {
            var mates = _pilots.Values.Where(x => x.Here && x.Team == team && x.Lives > 0).Select(x => x.Lives).ToList();
            p = new Pilot { Team = team, Here = true, Lives = _out.Contains(team) ? 0 : mates.Count > 0 ? mates.Min() : Lives };
            _pilots[playerId] = p;
        }
        UpdateOut();
        return p.Lives;
    }

    public int Died(int playerId)
    {
        if (!_pilots.TryGetValue(playerId, out var p)) return 0;
        p.Lives = Math.Max(0, p.Lives - 1);
        UpdateOut();
        return p.Lives;
    }

    /// <summary>Whether the pilot has played this round.</summary>
    public bool Knows(int playerId) => _pilots.ContainsKey(playerId);

    public int LivesOf(int playerId) => _pilots.TryGetValue(playerId, out var p) ? p.Lives : 0;

    public void Moved(int playerId, short team)
    {
        if (!_pilots.TryGetValue(playerId, out var p)) return;
        p.Team = team;
        _played.Add(team);
        if (_out.Contains(team)) p.Lives = 0; // moving onto a team that's out doesn't revive it
        UpdateOut();
    }

    /// <summary>Left the arena or went to spectator by choice: their lives are kept for if they come back, but they don't keep the team alive.</summary>
    public void Leave(int playerId)
    {
        if (!_pilots.TryGetValue(playerId, out var p)) return;
        p.Here = false;
        UpdateOut();
    }

    public bool TeamOut(short team) => _out.Contains(team);

    /// <summary>
    /// The one team with lives left once two or more teams have played this round and every other one is out of lives;
    /// null otherwise (a team whose pilots only went to spectator or left hasn't lost).
    /// </summary>
    public short? LastTeam()
    {
        if (_played.Count < 2) return null;
        var alive = _pilots.Values.Where(p => p.Here && p.Lives > 0).Select(p => p.Team).Distinct().ToList();
        return alive.Count == 1 && _played.All(t => t == alive[0] || _out.Contains(t)) ? alive[0] : null;
    }

    public void StartRound() { _pilots.Clear(); _out.Clear(); _played.Clear(); }

    private void UpdateOut()
    {
        foreach (var team in _played)
        {
            var here = _pilots.Values.Where(p => p.Here && p.Team == team).ToList();
            if (here.Count > 0 && here.All(p => p.Lives == 0)) _out.Add(team);
        }
    }
}

/// <summary>A round's team scores (captures, holds or kills) and first to <paramref name="winScore"/> (0: no target).</summary>
public sealed class RoundScore(int winScore)
{
    private readonly SortedDictionary<short, int> _scores = new();

    public int WinScore { get; } = winScore;
    public short? Winner { get; private set; }
    public IReadOnlyDictionary<short, int> Scores => _scores;

    public int Add(short team, int n = 1)
    {
        var total = _scores.GetValueOrDefault(team) + n;
        _scores[team] = total;
        if (Winner is null && WinScore > 0 && total >= WinScore) Winner = team;
        return total;
    }

    public short? Leader()
    {
        if (_scores.Count == 0) return null;
        var top = _scores.Values.Max();
        var leaders = _scores.Where(kv => kv.Value == top).ToList();
        return leaders.Count == 1 ? leaders[0].Key : null;
    }

    /// <summary>"Red 2 · Blue 1", in freq order.</summary>
    public string Line() => string.Join(" · ", _scores.Select(kv => $"{MapLabels.TeamName(kv.Key)} {kv.Value}"));

    public void Reset() { _scores.Clear(); Winner = null; }
}
