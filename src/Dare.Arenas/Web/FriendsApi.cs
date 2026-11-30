using System.Net;
using Dare.Arenas.Core;

namespace Dare.Arenas;

public sealed partial class ArenaOwnership
{
    /// <summary>For the web: each friend with the name they're flying and where (null: offline; "": a private arena). Mainloop.</summary>
    internal IReadOnlyList<(Friend Friend, string? Flying, string? Arena)> FriendsWithStatus(IReadOnlyList<Friend> friends) =>
        friends.Select(f => FriendOnline(f) is { } on ? (f, (string?)on.Name, on.Arena) : (f, null, null)).ToList();
}

// ---------------------------------------------------------------------------------------------
// Friends on the site (/account/friends): the signed-in pilot's friends with who's online and
// where, their requests, and add / remove. Friendships are between people (AccountStore.Friends).
// ---------------------------------------------------------------------------------------------
internal sealed partial class WebServer
{
    private static bool IsFriendsApi(string api) => api == "/friends" || api.StartsWith("/friends/", StringComparison.Ordinal);

    private async Task<Reply> FriendsRouteAsync(HttpListenerRequest req, string api)
    {
        var method = req.HttpMethod;
        if (method is "GET" or "HEAD")
        {
            if (api != "/friends") return Text(404, "Not found.");
            if (CurrentAccount(req) is not { } me) return NotSignedInReply();
            return await FriendsGetAsync(me.Account).ConfigureAwait(false);
        }
        if (method != "POST") return MethodNotAllowed();
        if (AccountPostCheck(req) is { } refused) return refused;
        var (body, error) = await ReadJsonAsync(req).ConfigureAwait(false);
        if (body is null) return error!;
        if (CurrentAccount(req) is not { } cur) return NotSignedInReply();
        var name = Str(body, "name");
        switch (api)
        {
            case "/friends/add":
                var r = _m.Accounts.AddFriend(cur.Account.Id, name);
                if (r.Result.Ok) await OnMain(() => { _m.TellFriendRequest(cur.Account.Name, r.Name, r.Friends); return 0; }).ConfigureAwait(false);
                return JsonReply(r.Result.Ok ? 200 : 400, new { ok = r.Result.Ok, message = r.Result.Message, friends = r.Friends });
            case "/friends/remove":
                return ResultReply(_m.Accounts.RemoveFriend(cur.Account.Id, name));
            default:
                return Text(404, "Not found.");
        }
    }

    private async Task<Reply> FriendsGetAsync(Account me)
    {
        var list = _m.Accounts.Friends(me.Id);
        var status = await OnMain(() => _m.FriendsWithStatus(list.Friends)).ConfigureAwait(false);
        return JsonReply(200, new
        {
            ok = true,
            name = me.Name,
            friends = status
                .OrderBy(x => x.Flying is null).ThenBy(x => x.Friend.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => new { name = x.Flying ?? x.Friend.Name, names = x.Friend.Names, online = x.Flying is not null, arena = x.Arena, since = x.Friend.Since }),
            incoming = list.Incoming.Select(f => new { name = f.Name, since = f.Since }),
            outgoing = list.Outgoing.Select(f => new { name = f.Name, since = f.Since }),
        });
    }
}
