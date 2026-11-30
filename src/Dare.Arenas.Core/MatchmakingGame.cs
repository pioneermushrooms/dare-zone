using System.Globalization;
using System.Text.Json;

namespace Dare.Arenas.Core;

/// <summary>
/// Reads the game JSON SubspaceServer's matchmaking stats modules hand to their stats store (IGameStatsRepository
/// SaveGameAsync): team games (TeamVersusStats: <c>team_stats</c> with player slots, subs included) and duels
/// (OneVersusOneStats: <c>solo_stats</c>). The result is one of our <see cref="MatchRecord"/>s, so a queued match is
/// saved and rated like any other. Pure.
/// </summary>
public static class MatchmakingGame
{
    /// <summary>The game type, arena and match; null when the JSON isn't a game we can read.</summary>
    public static (long GameTypeId, MatchRecord Match)? Parse(string json, string mode)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var gameType = root.TryGetProperty("game_type_id", out var gt) && gt.TryGetInt64(out var g) ? g : 0;
            var arena = Str(root, "arena") ?? "";
            if (!DateTimeOffset.TryParse(Str(root, "start_timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start)
                || !DateTimeOffset.TryParse(Str(root, "end_timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var end))
                return null;
            var seconds = (int)Math.Round(Math.Max(0, (end - start).TotalSeconds));
            var pilots = new List<MatchPilot>();
            var scores = new Dictionary<short, int>();
            short? winner = null;

            if (root.TryGetProperty("team_stats", out var teams) && teams.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in teams.EnumerateArray())
                {
                    var freq = (short)Int(t, "freq");
                    scores[freq] = Int(t, "score");
                    if (Bool(t, "is_winner")) winner = freq;
                    if (!t.TryGetProperty("player_slots", out var slots)) continue;
                    foreach (var slot in slots.EnumerateArray())
                    {
                        if (!slot.TryGetProperty("player_stats", out var members)) continue;
                        foreach (var m in members.EnumerateArray())
                            Add(pilots, Str(m, "player"), freq, Int(m, "kills"), Int(m, "deaths"), seconds);
                    }
                }
            }
            else if (root.TryGetProperty("solo_stats", out var solo) && solo.ValueKind == JsonValueKind.Array)
            {
                short i = 0;
                foreach (var s in solo.EnumerateArray())
                {
                    var freq = i++;
                    scores[freq] = Int(s, "score");
                    if (Bool(s, "is_winner")) winner = freq;
                    var played = s.TryGetProperty("play_duration", out var d) && d.ValueKind == JsonValueKind.String
                        && TryIsoDuration(d.GetString()!, out var dur) ? (int)Math.Round(dur.TotalSeconds) : seconds;
                    Add(pilots, Str(s, "player"), freq, Int(s, "kills"), Int(s, "deaths"), played);
                }
            }
            else return null;

            if (pilots.Count == 0 || scores.Count < 2) return null;
            var places = MatchTracker.Places(scores.Keys.OrderBy(k => k).ToList(), scores, winner);
            // Everyone the match put in counts: the matchmaker chose them; it's not an open arena anyone can walk into.
            return (gameType, new MatchRecord(arena, mode, start, end, winner, places, pilots));
        }
        catch (JsonException) { return null; }
    }

    /// <summary>A player who played more than one slot (a sub coming back) is one line, kills and deaths added.</summary>
    private static void Add(List<MatchPilot> pilots, string? name, short team, int kills, int deaths, int seconds)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var i = pilots.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) { pilots.Add(new MatchPilot(name, true, team, kills, deaths, seconds, true)); return; }
        var p = pilots[i];
        pilots[i] = p with { Kills = p.Kills + kills, Deaths = p.Deaths + deaths };
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>An ISO 8601 duration as the stats modules write it (PT1M30.5S).</summary>
    public static bool TryIsoDuration(string s, out TimeSpan d)
    {
        try { d = System.Xml.XmlConvert.ToTimeSpan(s); return true; }
        catch (FormatException) { d = default; return false; }
    }
}
