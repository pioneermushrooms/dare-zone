using System.Net;
using Dare.Arenas.Core;

namespace Dare.Arenas;

// ---------------------------------------------------------------------------------------------
// Match records and rankings on the site: the leaderboard page (/account/leaderboard) and the
// pilot page's Ratings and Recent matches. Public reads only; matches are written by the zone
// (ArenaOwnership.Matches.cs). A pilot whose profile staff hid reads as unknown, as on /pilot.
// Spec: docs/superpowers/specs/2026-11-29-match-records-rankings-design.md.
// ---------------------------------------------------------------------------------------------
internal sealed partial class WebServer
{
    private static bool IsRankingsApi(string api) => api is "/ratings" or "/leaderboard" or "/match";

    private async Task<Reply> RankingsRouteAsync(HttpListenerRequest req, string api)
    {
        if (req.HttpMethod is not ("GET" or "HEAD")) return MethodNotAllowed();
        return api switch
        {
            "/ratings" => await RatingsAsync(req).ConfigureAwait(false),
            "/leaderboard" => LeaderboardReply(req),
            _ => MatchReply(req),
        };
    }

    /// <summary>GET /ratings?name=: the pilot's ratings (with leaderboard place) and last 10 matches.</summary>
    private async Task<Reply> RatingsAsync(HttpListenerRequest req)
    {
        var name = (req.QueryString["name"] ?? "").Trim();
        var me = CurrentAccount(req)?.Account;
        var mine = me is not null && string.Equals(me.Name, name, StringComparison.OrdinalIgnoreCase);
        var staff = me is not null && await OnMain(() => _m.IsWebStaff(me.Name)).ConfigureAwait(false);
        if (_m.Accounts.PublicPilot(name, privileged: mine || staff) is not { } p) return JsonReply(404, new { ok = false, message = NoSuchPilot });
        var ratings = _m.Accounts.RatingsOf(p.Name);
        return JsonReply(200, new
        {
            ok = true,
            name = p.Name,
            minGames = AccountStore.LeaderboardMinGames,
            ratings = ratings.Select(r => new
            {
                playlist = r.Playlist, rating = r.Rating, rd = r.Rd, games = r.Games, wins = r.Wins, losses = r.Losses, draws = r.Draws,
                provisional = r.Provisional, rank = _m.Accounts.LeaderboardRank(p.Name, r.Playlist), lastPlayed = r.LastPlayed,
            }),
            matches = _m.Accounts.MatchesOf(p.Name, 10).Select(pm => new
            {
                id = pm.Match.Id, arena = pm.Match.Arena, mode = pm.Match.Mode, playlist = pm.Match.Playlist, ended = pm.Match.Ended,
                seconds = pm.Match.Seconds, score = pm.Match.Score, place = pm.Place, draw = pm.Match.Winner is null && pm.Place == 1,
                team = pm.Line.Team, kills = pm.Line.Kills, deaths = pm.Line.Deaths, before = pm.Line.Before, after = pm.Line.After,
            }),
        });
    }

    /// <summary>GET /leaderboard?playlist=&amp;page=: one page of a playlist (the first playlist without one).</summary>
    private Reply LeaderboardReply(HttpListenerRequest req)
    {
        var playlists = _m.Accounts.Playlists();
        var playlist = AccountStore.CleanPlaylist(req.QueryString["playlist"]) ?? playlists.FirstOrDefault();
        var page = int.TryParse(req.QueryString["page"], out var n) ? Math.Clamp(n, 1, 10000) : 1;
        var total = 0;
        var rows = playlist is null ? [] : _m.Accounts.Leaderboard(playlist, page, out total);
        return JsonReply(200, new
        {
            ok = true,
            playlists,
            playlist,
            page,
            pages = Math.Max(1, (total + AccountStore.LeaderboardPage - 1) / AccountStore.LeaderboardPage),
            total,
            minGames = AccountStore.LeaderboardMinGames,
            arenas = _m.Accounts.RankedArenas().Where(a => a.Playlist == playlist).Select(a => a.Arena),
            rows = rows.Select(r => new { rank = r.Rank, name = r.Name, rating = r.Rating, rd = r.Rd, games = r.Games, wins = r.Wins, losses = r.Losses, draws = r.Draws }),
        });
    }

    /// <summary>GET /match?id=: one match in full.</summary>
    private Reply MatchReply(HttpListenerRequest req)
    {
        if (!long.TryParse(req.QueryString["id"], out var id) || _m.Accounts.Match(id) is not { } d)
            return JsonReply(404, new { ok = false, message = "No such match." });
        var m = d.Match;
        return JsonReply(200, new
        {
            ok = true,
            id = m.Id, arena = m.Arena, mode = m.Mode, playlist = m.Playlist, ended = m.Ended, seconds = m.Seconds, winner = m.Winner,
            score = m.Score,
            teams = d.Teams.Select(t => new { team = t.Team, name = MapLabels.TeamName(t.Team), score = t.Score, place = t.Place }),
            pilots = d.Pilots.Select(p => new { name = p.Name, team = p.Team, kills = p.Kills, deaths = p.Deaths, seconds = p.Seconds, counted = p.Counted, before = p.Before, after = p.After }),
        });
    }
}
