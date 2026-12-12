namespace Dare.Arenas.Core.Assistant;

/// <summary>What to do with one private message, before anything else looks at it.</summary>
public enum PmGate
{
    Ok,
    /// <summary>The first message over the per-minute limit: answer once with "slow down".</summary>
    SlowDown,
    /// <summary>Over the limit and already told: say nothing.</summary>
    Ignore,
}

/// <summary>A proposal waiting for the asker's yes.</summary>
public sealed record PendingProposal(string Request, IReadOnlyList<AcceptedChange> Changes, DateTimeOffset Expires);

/// <summary>
/// The assistant's memory of who said what: the private-message limits, each person's recent turns
/// and pending proposal, the rest of a long reply, and when someone was last greeted or turned away.
/// Kept in memory only (a restart forgets it). Any thread may call it.
/// </summary>
public sealed class AssistantChatState
{
    public const int PmsPerMinute = 6;
    public const int MaxPmChars = 240;
    public const int ArenaRequestsPerHour = 30;
    public const int HistoryTurns = 6;
    public static readonly TimeSpan HistoryFor = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ProposalFor = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan NonOwnerReplyEvery = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan GreetEvery = TimeSpan.FromDays(1);

    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private readonly Dictionary<string, Queue<DateTimeOffset>> _pms = new();
    private readonly Dictionary<string, DateTimeOffset> _slowDownSent = new();
    private readonly HashSet<string> _inFlight = new();
    private readonly RateLimiter _arenaRequests;
    private readonly Dictionary<string, List<(DateTimeOffset At, AssistantTurn Turn)>> _history = new();
    private readonly Dictionary<string, PendingProposal> _pending = new();
    private readonly Dictionary<string, List<string>> _more = new();
    private readonly Dictionary<string, DateTimeOffset> _nonOwnerReplied = new();
    private readonly Dictionary<string, DateTimeOffset> _greeted = new();

    public AssistantChatState(Func<DateTimeOffset> clock)
    {
        _clock = clock;
        _arenaRequests = new RateLimiter(ArenaRequestsPerHour, TimeSpan.FromHours(1), clock);
    }

    private static string Person(string sender) => sender.ToLowerInvariant();
    private static string PersonIn(string sender, string arena) => sender.ToLowerInvariant() + "\n" + arena.ToLowerInvariant();

    /// <summary>Counts one private message from <paramref name="sender"/> against the per-minute limit.</summary>
    public PmGate TakePm(string sender)
    {
        lock (_lock)
        {
            var now = _clock();
            var key = Person(sender);
            if (!_pms.TryGetValue(key, out var q)) _pms[key] = q = new Queue<DateTimeOffset>();
            while (q.Count > 0 && q.Peek() <= now - TimeSpan.FromMinutes(1)) q.Dequeue();
            if (q.Count < PmsPerMinute)
            {
                q.Enqueue(now);
                return PmGate.Ok;
            }
            // one "slow down" per full minute window
            if (_slowDownSent.TryGetValue(key, out var sent) && sent > now - TimeSpan.FromMinutes(1)) return PmGate.Ignore;
            _slowDownSent[key] = now;
            return PmGate.SlowDown;
        }
    }

    /// <summary>Starts a request for <paramref name="sender"/>; false while one is still being worked on.</summary>
    public bool TryBegin(string sender)
    {
        lock (_lock) return _inFlight.Add(Person(sender));
    }

    public void End(string sender)
    {
        lock (_lock) _inFlight.Remove(Person(sender));
    }

    /// <summary>Counts one request against the arena's hourly limit, whoever sends it.</summary>
    public bool TryArenaRequest(string arena) => _arenaRequests.TryTake(arena.ToLowerInvariant());

    /// <summary>True at most once per <see cref="NonOwnerReplyEvery"/> per person and arena.</summary>
    public bool NonOwnerReplyDue(string sender, string arena) => Due(_nonOwnerReplied, PersonIn(sender, arena), NonOwnerReplyEvery);

    /// <summary>True at most once per <see cref="GreetEvery"/> per person and arena.</summary>
    public bool GreetingDue(string sender, string arena) => Due(_greeted, PersonIn(sender, arena), GreetEvery);

    private bool Due(Dictionary<string, DateTimeOffset> last, string key, TimeSpan every)
    {
        lock (_lock)
        {
            var now = _clock();
            if (last.TryGetValue(key, out var at) && now - at < every) return false;
            last[key] = now;
            return true;
        }
    }

    /// <summary>The person's turns in this arena from the last <see cref="HistoryFor"/>, oldest first.</summary>
    public IReadOnlyList<AssistantTurn> History(string sender, string arena)
    {
        lock (_lock)
        {
            if (!_history.TryGetValue(PersonIn(sender, arena), out var list)) return [];
            var cutoff = _clock() - HistoryFor;
            list.RemoveAll(t => t.At < cutoff);
            return list.Select(t => t.Turn).ToList();
        }
    }

    public void AddTurn(string sender, string arena, AssistantTurn turn)
    {
        lock (_lock)
        {
            var key = PersonIn(sender, arena);
            if (!_history.TryGetValue(key, out var list)) _history[key] = list = new();
            list.Add((_clock(), turn));
            if (list.Count > HistoryTurns) list.RemoveRange(0, list.Count - HistoryTurns);
        }
    }

    /// <summary>Sets the person's pending proposal; true when it replaced one that had not expired.</summary>
    public bool SetPending(string sender, string arena, string request, IReadOnlyList<AcceptedChange> changes)
    {
        lock (_lock)
        {
            var key = PersonIn(sender, arena);
            var now = _clock();
            var replaced = _pending.TryGetValue(key, out var old) && old.Expires > now;
            _pending[key] = new PendingProposal(request, changes, now + ProposalFor);
            return replaced;
        }
    }

    /// <summary>The person's pending proposal; <paramref name="expired"/> when there was one but its time ran out.</summary>
    public PendingProposal? Pending(string sender, string arena, out bool expired)
    {
        lock (_lock)
        {
            expired = false;
            var key = PersonIn(sender, arena);
            if (!_pending.TryGetValue(key, out var p)) return null;
            if (p.Expires > _clock()) return p;
            _pending.Remove(key);
            expired = true;
            return null;
        }
    }

    /// <summary>Drops the person's pending proposal; true when there was one.</summary>
    public bool ClearPending(string sender, string arena)
    {
        lock (_lock) return _pending.Remove(PersonIn(sender, arena));
    }

    /// <summary>Keeps the rest of a long reply for <c>more</c>.</summary>
    public void SetMore(string sender, IReadOnlyList<string> lines)
    {
        lock (_lock)
        {
            if (lines.Count == 0) _more.Remove(Person(sender));
            else _more[Person(sender)] = lines.ToList();
        }
    }

    /// <summary>The rest of the person's last long reply, and forgets it.</summary>
    public IReadOnlyList<string> TakeMore(string sender)
    {
        lock (_lock)
        {
            if (!_more.Remove(Person(sender), out var lines)) return [];
            return lines;
        }
    }
}
