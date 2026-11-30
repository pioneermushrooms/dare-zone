using Dare.Arenas.Core;
using SS.Core;
using SS.Core.ComponentCallbacks;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// Friends in the zone: ?friend (list, add, accept, remove), ?join <friend> to go to their arena, and a note to
// friends when a pilot comes online. The friendships themselves are in the accounts db (AccountStore.Friends.cs).
// Our clients that announced zone tables get ?friend as a table window (pick a friend to join them, or a request
// to accept it); everyone else gets chat lines. A friend's arena shows only when it's public: private arenas and
// drafts (#name) read as "a private arena" and can't be joined from here. Mainloop only; db work off it.
public sealed partial class ArenaOwnership
{
    private const byte FriendsTableId = 2;
    private readonly HashSet<Player> _friendsGreeted = new();

    private void StartFriends(IComponentBroker broker) => PlayerActionCallback.Register(broker, Callback_FriendsPlayerAction);

    private void StopFriends(IComponentBroker broker)
    {
        PlayerActionCallback.Unregister(broker, Callback_FriendsPlayerAction);
        _friendsGreeted.Clear();
    }

    private void RegisterFriendCommands()
    {
        Add("friend", Command_friend);
        Add("friends", Command_friend);
        Add("join", Command_join);
    }

    // ---- online -----------------------------------------------------------------------------------------

    /// <summary>The friend's name that's in the zone now, and the arena to show (null: offline; "" : a private arena).</summary>
    private (string Name, string? Arena)? FriendOnline(Friend f)
    {
        foreach (var n in f.Names)
            if (_playerData.FindPlayer(n) is { Status: PlayerState.Playing } p && p.Name is { } name)
                return (name, p.Arena is { } a && IsJoinable(a) ? a.Name : "");
        return null;
    }

    /// <summary>Whether friends may see and join this arena: not a draft or the tutorial (#name), not private.</summary>
    private bool IsJoinable(Arena a)
    {
        if (a.Name.StartsWith('#')) return false;
        var hidden = Store.PrivateArenas();
        return !hidden.Contains(a.Name) && !hidden.Contains(a.BaseName);
    }

    private static string Where((string Name, string? Arena)? on) =>
        on is not { } o ? "offline" : o.Arena is { Length: > 0 } a ? $"in {a}" : "in a private arena";

    /// <summary>On the first arena a pilot enters after logging in: tell their online friends, and tell them who's on.</summary>
    private void Callback_FriendsPlayerAction(Player player, PlayerAction action, Arena? arena)
    {
        if (action == PlayerAction.Disconnect) { _friendsGreeted.Remove(player); return; }
        if (action != PlayerAction.EnterArena || arena is null || !player.Flags.Authenticated || player.Name is not { } name
            || _accounts is not { } accounts || !_friendsGreeted.Add(player)) return;
        _ = Task.Run(() =>
        {
            var me = accounts.Find(name);
            var list = me is null ? null : accounts.Friends(me.Id);
            if (list is null) return;
            _mainloop.QueueMainWorkItem(_ =>
            {
                if (player.Status != PlayerState.Playing) return;
                var on = new List<string>();
                foreach (var f in list.Friends)
                {
                    if (FriendOnline(f) is not { } o) continue;
                    on.Add($"{o.Name} ({Where(o)[3..]})".Replace("(a private arena)", "(private)"));
                    if (_playerData.FindPlayer(o.Name) is { } fp && fp != player)
                        _chat.SendMessage(fp, $"Friend: {name} is online" + (IsJoinable(arena) ? $" in {arena.Name} (?join {name})." : "."));
                }
                if (on.Count > 0) _chat.SendMessage(player, "Friends online: " + string.Join(", ", on) + ".");
                if (list.Incoming.Count > 0)
                    _chat.SendMessage(player, $"Friend requests from {string.Join(", ", list.Incoming.Select(f => f.Name))}: ?friend accept <name>.");
            }, 0);
        });
    }

    /// <summary>A request (or an accept) made on the site: tell the other pilot if they're in the zone.</summary>
    internal void TellFriendRequest(string from, string to, bool nowFriends)
    {
        if (_playerData.FindPlayer(to) is not { } them) return;
        _chat.SendMessage(them, nowFriends ? $"Friends: {from} accepted; you're friends now." : $"Friends: {from} wants to be friends. ?friend accept {from}");
    }

    // ---- commands ---------------------------------------------------------------------------------------

    /// <summary>?friend, ?friend add|accept &lt;name&gt;, ?friend remove|decline &lt;name&gt;.</summary>
    private void Command_friend(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (_accounts is not { } accounts) return;
        if (!player.Flags.Authenticated || player.Name is not { } myName)
        {
            Reply(player, "Friends: sign in with a Foundation pilot name to keep friends (guests can't).");
            return;
        }
        var (verb, rest) = SplitFirst(parameters);
        var who = rest.Trim();
        var table = _tablePlayers.Contains(player);
        switch (verb.ToLowerInvariant())
        {
            case "":
            case "list":
                _ = Task.Run(() =>
                {
                    var me = accounts.Find(myName);
                    var list = me is null ? new FriendList([], [], []) : accounts.Friends(me.Id);
                    _mainloop.QueueMainWorkItem(_ => ShowFriends(player, list, table), 0);
                });
                return;
            case "add":
            case "accept":
                if (who.Length == 0) { Reply(player, $"Usage: ?friend {verb.ToLowerInvariant()} <name>"); return; }
                _ = Task.Run(() =>
                {
                    var me = accounts.Find(myName);
                    var r = me is null ? null : accounts.AddFriend(me.Id, who);
                    _mainloop.QueueMainWorkItem(_ =>
                    {
                        if (r is null) return;
                        Reply(player, "Friends: " + r.Result.Message);
                        if (!r.Result.Ok || _playerData.FindPlayer(r.Name) is not { } them || them == player) return;
                        if (r.Friends) _chat.SendMessage(them, $"Friends: {myName} accepted; you're friends now.");
                        else _chat.SendMessage(them, $"Friends: {myName} wants to be friends. ?friend accept {myName}");
                        if (table) Command_friend("friend", "", player, target);
                    }, 0);
                });
                return;
            case "remove":
            case "decline":
            case "del":
                if (who.Length == 0) { Reply(player, $"Usage: ?friend {verb.ToLowerInvariant()} <name>"); return; }
                _ = Task.Run(() =>
                {
                    var me = accounts.Find(myName);
                    var r = me is null ? null : accounts.RemoveFriend(me.Id, who);
                    _mainloop.QueueMainWorkItem(_ => { if (r is not null) Reply(player, "Friends: " + r.Message); }, 0);
                });
                return;
            default:
                Reply(player, "Friends: ?friend lists them; ?friend add <name>, ?friend accept <name>, ?friend remove <name>; ?join <name> goes to their arena.");
                return;
        }
    }

    private void ShowFriends(Player player, FriendList list, bool table)
    {
        var rows = list.Friends
            .Select(f => (f, on: FriendOnline(f)))
            .OrderBy(x => x.on is null).ThenBy(x => x.f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (table)
        {
            var lines = new List<TableRow>();
            foreach (var f in list.Incoming) lines.Add(new([f.Name, "wants to be friends: pick to accept"], $"?friend accept {f.Name}"));
            foreach (var (f, on) in rows)
                lines.Add(new([on?.Name ?? f.Name, Where(on)], on is { Arena: { Length: > 0 } } ? $"?join {on.Value.Name}" : ""));
            foreach (var f in list.Outgoing) lines.Add(new([f.Name, "asked; waiting for them"]));
            var online = rows.Count(x => x.on is not null);
            Send(player, ZoneTable.Table(FriendsTableId, $"Friends: {online} of {rows.Count} online",
                "Pick a friend to join their arena. ?friend add <name> to ask someone. Esc closes.",
                [new("Pilot", 20), new("Where", 34)], lines));
            return;
        }
        if (rows.Count == 0 && list.Incoming.Count == 0 && list.Outgoing.Count == 0)
        {
            Reply(player, "Friends: none yet. ?friend add <name> asks a pilot to be friends.");
            return;
        }
        if (rows.Count > 0)
        {
            Reply(player, $"Friends ({rows.Count(x => x.on is not null)} of {rows.Count} online):");
            foreach (var (f, on) in rows.Take(30))
                Reply(player, $"  {on?.Name ?? f.Name,-20} {Where(on)}" + (on is { Arena: { Length: > 0 } } ? $"  (?join {on.Value.Name})" : ""));
        }
        if (list.Incoming.Count > 0) Reply(player, $"Requests from: {string.Join(", ", list.Incoming.Select(f => f.Name))} (?friend accept <name>).");
        if (list.Outgoing.Count > 0) Reply(player, $"Waiting for: {string.Join(", ", list.Outgoing.Select(f => f.Name))}.");
    }

    /// <summary>?join &lt;friend&gt;: go to the arena a friend is in (when it's public).</summary>
    private void Command_join(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (_accounts is not { } accounts) return;
        var who = parameters.Trim().ToString();
        if (!player.Flags.Authenticated || player.Name is not { } myName) { Reply(player, "Join: sign in with a Foundation pilot name to use friends."); return; }
        if (who.Length == 0) { Reply(player, "Usage: ?join <friend>"); return; }
        _ = Task.Run(() =>
        {
            var me = accounts.Find(myName);
            var friends = me is null ? [] : accounts.Friends(me.Id).Friends;
            _mainloop.QueueMainWorkItem(_ =>
            {
                var f = friends.FirstOrDefault(x => x.Names.Contains(who, StringComparer.OrdinalIgnoreCase));
                if (f is null) { Reply(player, $"Join: {who} isn't on your friends list (?friend add {who})."); return; }
                if (FriendOnline(f) is not { } on) { Reply(player, $"Join: {f.Name} is offline."); return; }
                if (on.Arena is not { Length: > 0 } arena) { Reply(player, $"Join: {on.Name} is in a private arena."); return; }
                if (player.Arena?.Name == arena) { Reply(player, $"Join: you're already in {arena}."); return; }
                Reply(player, $"Join: going to {arena}.");
                _arenaManager.SendToArena(player, arena, 0, 0);
            }, 0);
        });
    }
}
