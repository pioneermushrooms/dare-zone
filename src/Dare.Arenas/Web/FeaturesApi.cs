using System.Net;
using System.Text.Json;
using Dare.Arenas.Core;

namespace Dare.Arenas;

// ---------------------------------------------------------------------------------------------
// The features board (/features.html on the site): its data under /account/api/features.
// Reads are public (signed out too). Signed-in pilots suggest and vote; zone staff (the Admin
// page's staff) move, edit, merge and remove cards and keep the milestone path. Everything is
// plain text; the page inserts it with textContent.
// ---------------------------------------------------------------------------------------------
internal sealed partial class WebServer
{
    private static bool IsFeaturesApi(string api) => api == "/features" || api.StartsWith("/features/", StringComparison.Ordinal);

    private async Task<Reply> FeaturesRouteAsync(HttpListenerRequest req, string api)
    {
        var method = req.HttpMethod;
        if (api == "/features" && method is "GET" or "HEAD") return await FeaturesGetAsync(req).ConfigureAwait(false);
        if (method != "POST") return MethodNotAllowed();
        if (AccountPostCheck(req) is { } refused) return refused;
        var (body, error) = await ReadJsonAsync(req).ConfigureAwait(false);
        if (body is null) return error!;
        if (CurrentAccount(req) is not { } cur) return NotSignedInReply();
        var me = cur.Account;
        var staff = await OnMain(() => _m.IsWebStaff(me.Name)).ConfigureAwait(false);
        var id = Num(body, "id");
        Result r;
        switch (api)
        {
            case "/features":
                r = _m.Accounts.SuggestFeature(me.Id, Str(body, "title"), Str(body, "body"), out var made, staff, Str(body, "status"));
                if (!r.Ok) return ResultReply(r);
                if (staff) StaffLog(me, $"added feature #{made}");
                return JsonReply(200, new { ok = true, message = r.Message, card = FeatureJson(_m.Accounts.FindFeatureCard(made, me.Id)!, staff) });
            case "/features/vote":
                r = _m.Accounts.VoteFeature(me.Id, id, long.TryParse(Str(body, "vote"), out var v) ? (int)Math.Clamp(v, -2, 2) : 2);
                break;
            case "/features/edit":
                r = _m.Accounts.EditFeature(me.Id, id, Str(body, "title"), Str(body, "body"), staff);
                if (r.Ok && staff) StaffLog(me, $"edited feature #{id}");
                break;
            case "/features/move":
                r = _m.Accounts.MoveFeature(id, Str(body, "status"), Str(body, "note"), staff);
                if (r.Ok) StaffLog(me, $"moved feature #{id} to {Str(body, "status")}");
                break;
            case "/features/merge":
                var into = Num(body, "into");
                r = _m.Accounts.MergeFeature(id, into, staff);
                if (r.Ok) StaffLog(me, $"merged feature #{id} into #{into}");
                if (r.Ok) return JsonReply(200, new { ok = true, message = r.Message, card = _m.Accounts.FindFeatureCard(into, me.Id) is { } k ? FeatureJson(k, staff) : null });
                break;
            case "/features/remove":
                r = _m.Accounts.RemoveFeature(id, staff);
                if (r.Ok) StaffLog(me, $"removed feature #{id}");
                return ResultReply(r);
            case "/features/milestones":
                r = _m.Accounts.SaveFeatureMilestones(ReadMilestones(body), staff);
                if (r.Ok) StaffLog(me, "saved the features milestones");
                return r.Ok ? JsonReply(200, new { ok = true, message = r.Message, milestones = MilestonesJson() }) : ResultReply(r);
            default:
                return Text(404, "Not found.");
        }
        if (!r.Ok) return ResultReply(r);
        var card = _m.Accounts.FindFeatureCard(id, me.Id);
        return JsonReply(200, new { ok = true, message = r.Message, card = card is null ? null : FeatureJson(card, staff) });
    }

    private void StaffLog(Account me, string what) =>
        _m.Log(SS.Core.ComponentInterfaces.LogLevel.Info, $"Features board: {me.Name} {what}");

    /// <summary>GET /features: the whole board (it stays small), the milestone path, and what the viewer may do.</summary>
    private async Task<Reply> FeaturesGetAsync(HttpListenerRequest req)
    {
        var me = CurrentAccount(req)?.Account;
        var staff = me is not null && await OnMain(() => _m.IsWebStaff(me.Name)).ConfigureAwait(false);
        var cards = _m.Accounts.FeatureCards(me?.Id);
        return JsonReply(200, new
        {
            ok = true,
            me = me?.Name,
            staff,
            columns = FeatureStatus.Columns,
            cards = cards.Select(c => FeatureJson(c, staff)),
            milestones = MilestonesJson(),
            max = new { title = AccountStore.MaxFeatureTitle, body = AccountStore.MaxFeatureBody, note = AccountStore.MaxFeatureNote },
        });
    }

    private object MilestonesJson() => _m.Accounts.FeatureMilestones().Select(m => new { title = m.Title, state = m.State, note = m.Note });

    private static object FeatureJson(FeatureCard c, bool staff) => new
    {
        id = c.Id,
        title = c.Title,
        body = c.Body,
        author = c.Author,
        status = c.Status,
        note = c.Note,
        created = c.Created,
        updated = c.Updated,
        up = c.Up,
        down = c.Down,
        net = c.Net,
        myVote = c.MyVote,
        merged = c.Merged.Select(m => new { id = m.Id, title = m.Title }),
        canEdit = staff || (c.Mine && c.Status == FeatureStatus.Suggested),
        canVote = FeatureStatus.Votable(c.Status),
    };

    private static List<FeatureMilestone> ReadMilestones(JsonElement? body)
    {
        var list = new List<FeatureMilestone>();
        if (body is not { } b || !b.TryGetProperty("milestones", out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var m in arr.EnumerateArray().Take(AccountStore.MaxMilestones + 1))
            list.Add(new FeatureMilestone(Str(m, "title") ?? "", Str(m, "state") ?? "", Str(m, "note") ?? ""));
        return list;
    }
}
