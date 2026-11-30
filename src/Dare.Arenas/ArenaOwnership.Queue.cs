using System.Collections;
using System.Globalization;
using System.Reflection;
using Dare.Arenas.Core;
using SS.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// ?play: the matchmaking queues as a window. SubspaceServer's matchmaking (SS.Matchmaking: ?next, ?cancelnext,
// ?group) runs the queues and the matches; this only shows them: each queue, how many are searching, whether you
// are, and your rating there (MatchmakingStats rates queued matches). Picking a queue runs ?next <queue> for you
// (or ?cancelnext <queue> when you're already searching) and the window refreshes. Our clients get a zone table;
// everyone else gets chat lines, and ?next works as always.
// SS.Matchmaking lives in its own plugin assembly context, so its types are reached by reflection (MatchmakingView).
public sealed partial class ArenaOwnership
{
    private const byte PlayTableId = 3;

    private void RegisterQueueCommands() => Add("play", Command_play);

    /// <summary>?play shows the queues; ?play &lt;queue&gt; starts or stops searching on it.</summary>
    private void Command_play(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (player.Status != PlayerState.Playing || player.Arena is null) return;
        var view = MatchmakingView.Find(_broker);
        if (view is null) { Reply(player, "Play: there are no matchmaking queues in this zone."); return; }
        var asked = parameters.Trim().ToString();
        if (asked.Length > 0)
        {
            var q = view.Queues().FirstOrDefault(x => string.Equals(x.Name, asked, StringComparison.OrdinalIgnoreCase));
            if (q is null) { Reply(player, $"Play: no queue called {asked}. ?play lists them."); return; }
            var line = (q.Has(player) ? "cancelnext " : "next ") + q.Name;
            _commandManager.Command(line, player, player.Arena, ChatSound.None);
            // the matchmaker answers in chat; show the window again with the new state
            _mainloop.QueueMainWorkItem(p => ShowQueues(p, view), player);
            return;
        }
        ShowQueues(player, view);
    }

    /// <summary>The playlist a queue's games are rated in: the duel queues (1v1, 1v1b4, ...) share "1v1"; team queues are their own name.</summary>
    internal static string? QueuePlaylist(string queue) =>
        queue.StartsWith("1v1", StringComparison.OrdinalIgnoreCase) ? "1v1" : AccountStore.CleanPlaylist(queue);

    private void ShowQueues(Player player, MatchmakingView view)
    {
        if (player.Status != PlayerState.Playing) return;
        var queues = view.Queues();
        var name = player.Name ?? "";
        var ratings = _accounts is { } a && player.Flags.Authenticated ? a.RatingsOf(name) : [];
        string Rating(MatchmakingView.Queue q) =>
            ratings.FirstOrDefault(r => r.Playlist == QueuePlaylist(q.Name)) is { } r ? r.Rating.ToString(CultureInfo.InvariantCulture) : "-";
        if (queues.Count == 0) { Reply(player, "Play: no queues are open."); return; }
        if (_tablePlayers.Contains(player))
        {
            var searching = queues.Count(q => q.Has(player));
            Send(player, ZoneTable.Table(PlayTableId, searching > 0 ? $"Play: searching on {searching} queue(s)" : "Play: pick a queue",
                "Pick a queue to search, again to stop. Teams are balanced by rating. Esc closes.",
                [new("Queue", 8), new("Searching", 9, true), new("You", 9), new("Rating", 6, true), new("About", 30)],
                queues.Select(q => new TableRow(
                    [q.Name, q.Count.ToString(CultureInfo.InvariantCulture), q.Has(player) ? "searching" : "", Rating(q), q.Description ?? ""],
                    $"?play {q.Name}")).ToList()));
            return;
        }
        Reply(player, "Play: queues (?play <queue> to search, again to stop; ?next works too):");
        foreach (var q in queues)
            Reply(player, $"  {q.Name,-8} {q.Count,2} searching{(q.Has(player) ? ", you too" : "")}, your rating {Rating(q)}" + (q.Description is { Length: > 0 } d ? $" - {d}" : ""));
    }
}

/// <summary>
/// A read-only view of SS.Matchmaking's queues, by reflection: its types load in their own assembly context, so this
/// plugin can't name them. Reads MatchmakingQueues' queue table and each queue's GetQueued. Null when matchmaking
/// isn't loaded or its shape changed (logged by the caller as "not running").
/// </summary>
internal sealed class MatchmakingView
{
    internal sealed record Queue(string Name, string? Description, int Count, IReadOnlySet<Player> Players)
    {
        public bool Has(Player p) => Players.Contains(p);
    }

    private readonly object _module;
    private readonly FieldInfo _queuesField;
    private readonly Type _groupType;

    private MatchmakingView(object module, FieldInfo queues, Type groupType) { _module = module; _queuesField = queues; _groupType = groupType; }

    private static MatchmakingView? _cached;

    public static MatchmakingView? Find(IComponentBroker broker)
    {
        var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "SS.Matchmaking");
        var iface = asm?.GetType("SS.Matchmaking.Interfaces.IMatchmakingQueues");
        var groupType = asm?.GetType("SS.Matchmaking.IPlayerGroup");
        if (iface is null || groupType is null) return null;
        var get = typeof(IComponentBroker).GetMethods().FirstOrDefault(m => m.Name == nameof(IComponentBroker.GetInterface) && m.IsGenericMethod && m.GetParameters().Length == 1);
        var module = get?.MakeGenericMethod(iface).Invoke(broker, [null]);
        if (module is null) return null;
        try
        {
            if (_cached is { } c && ReferenceEquals(c._module, module)) return c;
            var field = module.GetType().GetField("_queues", BindingFlags.Instance | BindingFlags.NonPublic);
            if (field is null) return null;
            return _cached = new MatchmakingView(module, field, groupType);
        }
        finally
        {
            var release = typeof(IComponentBroker).GetMethods().FirstOrDefault(m => m.Name == nameof(IComponentBroker.ReleaseInterface) && m.IsGenericMethod && m.GetParameters().Length == 2);
            // GetInterface took a reference; give it back (the module outlives this call)
            if (release is not null) { object?[] args = [module, null]; release.MakeGenericMethod(iface).Invoke(broker, args); }
        }
    }

    public IReadOnlyList<Queue> Queues()
    {
        var list = new List<Queue>();
        if (_queuesField.GetValue(_module) is not IDictionary queues) return list;
        foreach (var q in queues.Values)
        {
            if (q is null) continue;
            var t = q.GetType();
            var name = t.GetProperty("Name")?.GetValue(q) as string ?? "?";
            var description = t.GetProperty("Description")?.GetValue(q) as string;
            var solo = new HashSet<Player>();
            var groups = Activator.CreateInstance(typeof(HashSet<>).MakeGenericType(_groupType))!;
            t.GetMethod("GetQueued")?.Invoke(q, [solo, groups]);
            var players = new HashSet<Player>(solo);
            foreach (var g in (IEnumerable)groups)
                if (g.GetType().GetProperty("Members")?.GetValue(g) is IEnumerable members)
                    foreach (var m in members) if (m is Player p) players.Add(p);
            list.Add(new Queue(name, description, players.Count, players));
        }
        return list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
