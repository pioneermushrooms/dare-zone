using System.Globalization;
using Dare.Arenas.Core;
using SS.Core;
using SS.Core.ComponentCallbacks;
using SS.Core.ComponentInterfaces;
using SS.Packets.Game;

namespace Dare.Arenas;

// Match records and rankings. Every round of an arena with rounds (GameMode:RoundTime, a game mode rule, a flag game) is
// followed by a MatchTracker; when the round code ends it (RoundOver, a win, a timer's endround) the match is saved in
// the accounts db, and rated when staff put the arena in a playlist (?rankedarena). The round hooks are calls from
// FlagHold.cs and Rules.cs: MatchBegin, MatchWinner, MatchScores, MatchFinish.
// Chat: ?rank, ?top, ?matches for everyone (Continuum too); our clients that announced zone tables (DareHud.CapTables)
// get ?top and ?rank as a table window instead.
// Spec: docs/superpowers/specs/2026-11-29-match-records-rankings-design.md. Mainloop only; db work off it.
public sealed partial class ArenaOwnership
{
    private const byte RankTableId = 1;
    private const int MatchesListed = 5;

    private sealed class MatchState(MatchTracker tracker)
    {
        public MatchTracker Tracker = tracker;
        public short? Winner;
        public Dictionary<short, int>? Scores;
    }

    private readonly Dictionary<Arena, MatchState> _matches = new();
    private readonly HashSet<Player> _tablePlayers = new();

    private void StartMatches(IComponentBroker broker)
    {
        KillCallback.Register(broker, Callback_MatchKill);
        ShipFreqChangeCallback.Register(broker, Callback_MatchShipFreq);
        PlayerActionCallback.Register(broker, Callback_MatchPlayerAction);
        ArenaActionCallback.Register(broker, Callback_MatchArenaAction);
    }

    private void RegisterMatchCommands()
    {
        Add("rank", Command_rank);
        Add("top", Command_top);
        Add("matches", Command_matches);
        Add("rankedarena", Command_rankedarena);
    }

    private void StopMatches(IComponentBroker broker)
    {
        KillCallback.Unregister(broker, Callback_MatchKill);
        ShipFreqChangeCallback.Unregister(broker, Callback_MatchShipFreq);
        PlayerActionCallback.Unregister(broker, Callback_MatchPlayerAction);
        ArenaActionCallback.Unregister(broker, Callback_MatchArenaAction);
        _matches.Clear();
        _tablePlayers.Clear();
    }

    // ---- the round hooks --------------------------------------------------------------------------------

    /// <summary>Whether the arena has rounds, so its matches are recorded.</summary>
    private bool HasMatches(Arena arena) => _rounds.ContainsKey(arena) || (_rules.TryGetValue(arena, out var rs) && !rs.ScriptOnly) || // a script-only ledger is no game of ours
         _flagRules.ContainsKey(arena);

    /// <summary>What kind of game it is, as saved with the match.</summary>
    private string MatchMode(Arena arena)
    {
        if (_rules.TryGetValue(arena, out var s))
            return s.Config.Rule switch
            {
                GameRule.Ctf => "ctf",
                GameRule.HoldBase => "holdbase",
                _ => s.Config.Lives > 0 ? "lives" : "firstto",
            };
        return _flagRules.ContainsKey(arena) ? "flags" : "rounds";
    }

    /// <summary>A round began: a fresh match with the pilots in ships now (an unfinished one is thrown away).</summary>
    private void MatchBegin(Arena arena)
    {
        if (!HasMatches(arena)) { _matches.Remove(arena); return; }
        var now = DateTimeOffset.UtcNow;
        var state = new MatchState(new MatchTracker(arena.Name, MatchMode(arena), now));
        _matches[arena] = state;
        foreach (var p in PlayersIn(arena, ships: true)) FlyIn(state, p, now);
    }

    /// <summary>The current match, started now when the arena has rounds but no match yet (rules without a round clock).</summary>
    private MatchState? CurrentMatch(Arena arena)
    {
        if (_matches.TryGetValue(arena, out var m)) return m;
        if (!HasMatches(arena)) return null;
        MatchBegin(arena);
        return _matches.GetValueOrDefault(arena);
    }

    /// <summary>Who won the round ending now (null: a draw).</summary>
    private void MatchWinner(Arena arena, short? team)
    {
        if (_matches.TryGetValue(arena, out var m)) m.Winner = team;
    }

    /// <summary>The round's team scores, taken before the rules reset them.</summary>
    private void MatchScores(Arena arena, IReadOnlyDictionary<short, int> scores)
    {
        if (_matches.TryGetValue(arena, out var m)) m.Scores = new Dictionary<short, int>(scores);
    }

    /// <summary>The round is over: save the match (and rate it) off the mainloop, then start the next one.</summary>
    private void MatchFinish(Arena arena)
    {
        if (!_matches.Remove(arena, out var m)) return;
        m.Tracker.Mode = MatchMode(arena); // as it is now: a new arena's first round starts before its rules are read
        var record = m.Tracker.Finish(DateTimeOffset.UtcNow, m.Winner, m.Scores);
        MatchBegin(arena);
        if (record is null) { Log(LogLevel.Info, $"{{{arena.Name}}} Match not kept: under {MatchTracker.MinLength.TotalSeconds:0} s, or fewer than two teams played."); return; }
        if (_accounts is not { } accounts) return;
        var baseName = arena.BaseName;
        _ = Task.Run(() =>
        {
            try
            {
                var playlist = accounts.RankedPlaylist(baseName);
                var id = accounts.SaveMatch(record, playlist, out var changes);
                Log(LogLevel.Info, $"{{{record.Arena}}} Match #{id}: {record.Mode}, {record.Seconds} s, {record.Pilots.Count} pilot(s), "
                    + (changes.Count > 0 ? $"rated in {playlist}." : "not rated."));
                if (changes.Count > 0) _mainloop.QueueMainWorkItem(TellRatings, changes);
            }
            catch (Exception ex) { Log(LogLevel.Error, $"{{{record.Arena}}} Match not saved: {ex.Message}"); }
        });
    }

    private void TellRatings(IReadOnlyList<RatingChange> changes)
    {
        foreach (var c in changes)
            if (_playerData.FindPlayer(c.Name) is { } p)
                _chat.SendMessage(p, $"Rating ({c.Playlist}): {c.After} ({(c.After >= c.Before ? "+" : "")}{c.After - c.Before}).");
    }

    private static void FlyIn(MatchState m, Player p, DateTimeOffset now)
    {
        if (p.Name is { } name) m.Tracker.Fly(name, p.Flags.Authenticated, p.Freq, now);
    }

    // ---- callbacks --------------------------------------------------------------------------------------

    private void Callback_MatchKill(Arena arena, Player killer, Player killed, short bounty, short flagCount, short points, Prize green)
    {
        if (killer.Name is null || killed.Name is null || CurrentMatch(arena) is not { } m) return;
        m.Tracker.Kill(killer.Name, killer.Freq, killed.Name, killed.Freq);
    }

    private void Callback_MatchShipFreq(Player player, ShipType newShip, ShipType oldShip, short newFreq, short oldFreq)
    {
        if (player.Arena is not { } arena || player.Name is null || CurrentMatch(arena) is not { } m) return;
        var now = DateTimeOffset.UtcNow;
        if (newShip == ShipType.Spec) m.Tracker.Out(player.Name, now);
        else m.Tracker.Fly(player.Name, player.Flags.Authenticated, newFreq, now);
    }

    private void Callback_MatchPlayerAction(Player player, PlayerAction action, Arena? arena)
    {
        if (action is PlayerAction.LeaveArena or PlayerAction.Disconnect) _tablePlayers.Remove(player);
        // entering straight into a ship (no ship change follows)
        if (action == PlayerAction.EnterGame && arena is not null && player.Ship != ShipType.Spec && CurrentMatch(arena) is { } now)
            FlyIn(now, player, DateTimeOffset.UtcNow);
        if (action == PlayerAction.LeaveArena && arena is not null && player.Name is { } name && _matches.TryGetValue(arena, out var m))
            m.Tracker.Out(name, DateTimeOffset.UtcNow);
    }

    private void Callback_MatchArenaAction(Arena arena, ArenaAction action)
    {
        if (action == ArenaAction.Destroy) _matches.Remove(arena);
    }

    /// <summary>From the hello (Hud.cs): this client draws zone tables.</summary>
    private void TablesHello(Player p, ushort caps)
    {
        if ((caps & DareHud.CapTables) != 0) _tablePlayers.Add(p); else _tablePlayers.Remove(p);
    }

    // ---- commands ---------------------------------------------------------------------------------------

    /// <summary>?rank [name]: a pilot's ratings (yours without a name).</summary>
    private void Command_rank(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (_accounts is not { } accounts) return;
        var name = parameters.Trim().ToString();
        if (name.Length == 0 && target is IPlayerTarget { Player: { } t }) name = t.Name ?? "";
        if (name.Length == 0) name = player.Name ?? "";
        var table = _tablePlayers.Contains(player);
        _ = Task.Run(() =>
        {
            var known = accounts.PublicPilot(name, privileged: false);
            var ratings = known is null ? [] : accounts.RatingsOf(known.Name);
            var ranks = ratings.ToDictionary(r => r.Playlist, r => accounts.LeaderboardRank(known!.Name, r.Playlist));
            _mainloop.QueueMainWorkItem(_ =>
            {
                if (known is null) { Reply(player, $"Rank: no pilot called {name}."); return; }
                if (ratings.Count == 0) { Reply(player, $"Rank: {known.Name} has no rated games yet."); return; }
                if (table)
                {
                    var rows = ratings.Select(r => new TableRow(
                        [r.Playlist, r.Rating.ToString(CultureInfo.InvariantCulture), r.Rd.ToString(CultureInfo.InvariantCulture), RankText(ranks[r.Playlist], r),
                         $"{r.Wins}-{r.Losses}-{r.Draws}"], $"?top {r.Playlist}")).ToList();
                    Send(player, ZoneTable.Table(RankTableId, $"{known.Name}: ratings", "Pick a playlist for its top pilots. Esc closes.",
                        [new("Playlist", 12), new("Rating", 7, true), new("RD", 5, true), new("Rank", 11, true), new("W-L-D", 9, true)], rows));
                    return;
                }
                foreach (var r in ratings)
                    Reply(player, $"Rank: {known.Name} {r.Playlist} {r.Rating} RD {r.Rd}, {RankText(ranks[r.Playlist], r)}, {r.Wins}-{r.Losses}-{r.Draws} (W-L-D).");
            }, 0);
        });
    }

    private static string RankText(int? rank, PilotRating r) =>
        rank is { } n ? $"#{n}" : r.Provisional ? $"provisional ({r.Games}/{AccountStore.LeaderboardMinGames})" : "-";

    /// <summary>?top [playlist] [page]: a playlist's leaderboard (this arena's playlist without one).</summary>
    private void Command_top(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (_accounts is not { } accounts) return;
        var words = parameters.Trim().ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var page = 1;
        if (words.Length > 0 && int.TryParse(words[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var n)) { page = Math.Clamp(n, 1, 1000); words = words[..^1]; }
        var asked = words.Length > 0 ? AccountStore.CleanPlaylist(words[0]) : null;
        var arena = player.Arena?.BaseName;
        var table = _tablePlayers.Contains(player);
        _ = Task.Run(() =>
        {
            var lists = accounts.Playlists();
            var playlist = asked ?? (arena is not null ? accounts.RankedPlaylist(arena) : null) ?? lists.FirstOrDefault();
            var total = 0;
            var rows = playlist is null ? [] : accounts.Leaderboard(playlist, page, out total);
            _mainloop.QueueMainWorkItem(_ =>
            {
                if (playlist is null) { Reply(player, "Top: no playlists are ranked yet."); return; }
                var pages = Math.Max(1, (total + AccountStore.LeaderboardPage - 1) / AccountStore.LeaderboardPage);
                var others = string.Join(", ", lists.Where(l => l != playlist));
                if (table)
                {
                    var foot = $"Page {page}/{pages}." + (page < pages ? $" ?top {playlist} {page + 1} for more." : "")
                        + (others.Length > 0 ? $" Also: {others}." : "") + " Pick a pilot for their ratings.";
                    Send(player, ZoneTable.Table(RankTableId, $"Top pilots: {playlist}", foot,
                        [new("#", 4, true), new("Pilot", 20), new("Rating", 7, true), new("RD", 5, true), new("W-L-D", 9, true)],
                        rows.Select(r => new TableRow([r.Rank.ToString(CultureInfo.InvariantCulture), r.Name,
                            r.Rating.ToString(CultureInfo.InvariantCulture), r.Rd.ToString(CultureInfo.InvariantCulture), $"{r.Wins}-{r.Losses}-{r.Draws}"], $"?rank {r.Name}")).ToList()));
                    return;
                }
                if (rows.Count == 0) { Reply(player, $"Top ({playlist}): nobody has {AccountStore.LeaderboardMinGames} rated games yet."); return; }
                Reply(player, $"Top ({playlist}), page {page}/{pages}:");
                foreach (var r in rows.Take(10)) Reply(player, $"  {r.Rank,3}. {r.Name,-20} {r.Rating,5} RD {r.Rd,-3} {r.Wins}-{r.Losses}-{r.Draws}");
                if (rows.Count > 10 || page < pages) Reply(player, $"More on the site's leaderboard, or ?top {playlist} {page + 1}.");
                if (others.Length > 0) Reply(player, $"Other playlists: {others}.");
            }, 0);
        });
    }

    /// <summary>?matches [name]: a pilot's last few matches.</summary>
    private void Command_matches(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (_accounts is not { } accounts) return;
        var name = parameters.Trim().ToString();
        if (name.Length == 0) name = player.Name ?? "";
        _ = Task.Run(() =>
        {
            var list = accounts.MatchesOf(name, MatchesListed);
            _mainloop.QueueMainWorkItem(_ =>
            {
                if (list.Count == 0) { Reply(player, $"Matches: none recorded for {name}."); return; }
                foreach (var pm in list)
                {
                    var m = pm.Match;
                    var result = m.Winner is null && pm.Place == 1 ? "draw" : pm.Place == 1 ? "won" : $"place {pm.Place}";
                    var rating = pm.Line.Before is { } b && pm.Line.After is { } a ? $", {m.Playlist} {a} ({(a >= b ? "+" : "")}{a - b})" : "";
                    Reply(player, $"Matches: #{m.Id} {m.Arena} {m.Mode}, {result}, {m.Score.Replace(" · ", ", ")}, {pm.Line.Kills}-{pm.Line.Deaths} (K-D){rating}.");
                }
            }, 0);
        });
    }

    /// <summary>?rankedarena [arena] [playlist|off]: staff put an arena in a playlist (owners can't, so nobody rates their own games).</summary>
    private void Command_rankedarena(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (!_capabilityManager.HasCapability(player, ApproveCapability)) { Reply(player, "Ranked arenas are set by zone staff."); return; }
        if (_accounts is not { } accounts) return;
        var words = parameters.Trim().ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            var all = accounts.RankedArenas();
            Reply(player, all.Count == 0 ? "Ranked: no arenas yet. ?rankedarena <arena> <playlist> adds one." :
                "Ranked: " + string.Join(", ", all.Select(a => $"{a.Arena} ({a.Playlist})")) + ".");
            return;
        }
        if (words.Length != 2) { Reply(player, "Usage: ?rankedarena <arena> <playlist>, or ?rankedarena <arena> off."); return; }
        var res = accounts.SetRankedArena(words[0], words[1].Equals("off", StringComparison.OrdinalIgnoreCase) ? null : words[1], player.Name ?? "?");
        Reply(player, "Ranked: " + res.Message);
        if (res.Ok) Log(LogLevel.Info, $"Ranked arenas: {player.Name}: {res.Message}");
        if (res.Ok) ScriptVisibilityChanged(words[0]); // no script runs in a ranked arena (ADR 6): it stops, or starts again
    }
}
