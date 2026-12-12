namespace Dare.Arenas.Core.Assistant;

/// <summary>One setting to write.</summary>
public sealed record SettingWrite(string Section, string Key, string Value);

/// <summary>What writing a change set did: on failure nothing stays written; <see cref="Note"/> is a restart note or the refusal.</summary>
public sealed record ApplyOutcome(bool Ok, string Note);

/// <summary>
/// The server side the assistant needs. The plugin implements it; tests fake it. Every method is
/// called on the thread that called <see cref="AssistantDesk.Handle"/> (the mainloop in the zone).
/// </summary>
public interface IAssistantHost
{
    /// <summary>Names to replace with <c>[pilot]</c>: everyone in the zone and their squads, the arena's owner and co-mods.</summary>
    IReadOnlyCollection<string> NamesToScrub(string arena);

    /// <summary>The arena's current values (its own arena.conf), read when called; null when the file is missing.</summary>
    Task<Func<string, string, string?>?> ReadValues(string arena);

    /// <summary>Null when the arena may be edited now, else why not (the live-edit lock).</summary>
    string? LockRefusal(string arena);

    /// <summary>The note for a proposal when some of it takes effect only after a restart; null otherwise.</summary>
    string? RestartNote(string arena, IReadOnlyList<AcceptedChange> changes);

    /// <summary>
    /// Writes <paramref name="writes"/> as one change set through the same checks as <c>?arenaset</c>.
    /// If a write fails, puts back the ones already written.
    /// </summary>
    Task<ApplyOutcome> Apply(string arena, string actor, IReadOnlyList<SettingWrite> writes);

    /// <summary>The path of the arena's <see cref="UndoStore"/> file; null when the arena has no folder.</summary>
    string? UndoPath(string arena);

    /// <summary>A line in the public arena log (<c>?arenalog</c>).</summary>
    void PublicLog(string arena, string actor, string detail);

    /// <summary>The request text, for the zone's private log (staff only).</summary>
    void PrivateLog(string arena, string actor, string text);
}

/// <summary>
/// A private message to the assistant. <paramref name="MayChange"/> is the sender's right, as the
/// server knows the sender now; <paramref name="StillMayChange"/> asks again right before a write
/// (after the awaits a yes or undo goes through), and null means "unchanged".
/// </summary>
public sealed record AssistantPm(string Sender, string Arena, bool MayChange, string Text, string BotName, Func<bool>? StillMayChange = null);

/// <summary>
/// The assistant's conversation: limits, rights, the words (yes, no, undo, more, log, help),
/// requests to <see cref="AssistantService"/>, proposals, apply and undo. Returns the reply lines
/// for the plugin to send as private messages; an empty list means say nothing.
/// </summary>
public sealed class AssistantDesk
{
    public const string NonOwnerReply = "I change settings for this arena's owner. You can see what I changed with: log";
    public const string SlowDownReply = "Slow down a little: I read one message every 10 seconds now.";
    public const string NotSetUp = "The assistant is not set up in this zone.";
    public const string Busy = "Still thinking about your last message.";
    public const string ArenaBusy = "This arena has asked me a lot this hour. Try again later.";
    public const string Missing = "This arena's settings file is missing, so nothing changed. Ask staff.";
    public const string NoLongerAllowed = "You can no longer change this arena's settings, so nothing changed.";
    public const int LogLines = 10;
    public const int DroppedShown = 3;

    private readonly Func<AssistantService?> _service;
    private readonly IAssistantHost _host;
    private readonly Func<DateTimeOffset> _clock;

    public AssistantDesk(Func<AssistantService?> service, IAssistantHost host, Func<DateTimeOffset> clock)
    {
        _service = service;
        _host = host;
        _clock = clock;
        State = new AssistantChatState(clock);
    }

    public AssistantChatState State { get; }

    private bool IsOn => _service() is { IsOn: true };

    /// <summary>The greeting for someone who may change settings, at most once a day per person and arena; null otherwise.</summary>
    public string? Greeting(string sender, string arena, bool mayChange)
    {
        if (!mayChange || !IsOn || !State.GreetingDue(sender, arena)) return null;
        return $"Hi {sender}, I can change this arena's settings for you. PM me what you want, or help.";
    }

    public async Task<IReadOnlyList<string>> Handle(AssistantPm pm)
    {
        switch (State.TakePm(pm.Sender))
        {
            case PmGate.Ignore: return [];
            case PmGate.SlowDown: return [SlowDownReply];
        }
        var text = AssistantPrompt.Clean(pm.Text, int.MaxValue);
        if (text.Length == 0) return [];
        if (text.Length > AssistantChatState.MaxPmChars)
            return [$"Please keep it under {AssistantChatState.MaxPmChars} characters."];

        var word = PmWords.Parse(text);
        switch (word)
        {
            case PmWord.Help: return Send(pm.Sender, HelpLines(pm));
            case PmWord.Log: return Send(pm.Sender, LogLinesFor(pm.Arena));
            case PmWord.More:
                var rest = State.TakeMore(pm.Sender);
                return rest.Count == 0 ? ["Nothing more to show."] : Send(pm.Sender, rest);
        }

        if (!pm.MayChange)
            return State.NonOwnerReplyDue(pm.Sender, pm.Arena) ? [NonOwnerReply] : [];

        return word switch
        {
            PmWord.Yes => Send(pm.Sender, await Yes(pm)),
            PmWord.No => [State.ClearPending(pm.Sender, pm.Arena) ? "Dropped. Nothing changed." : "Nothing is waiting for a yes."],
            PmWord.Undo => Send(pm.Sender, await Undo(pm)),
            _ => Send(pm.Sender, await Request(pm, text)),
        };
    }

    /// <summary>Wraps, pages and keeps the rest for <c>more</c>.</summary>
    private List<string> Send(string sender, IEnumerable<string> lines)
    {
        var (now, rest) = ProposalText.Page(ProposalText.Wrap(lines));
        State.SetMore(sender, rest);
        return now;
    }

    private IEnumerable<string> HelpLines(AssistantPm pm)
    {
        yield return "I'm the arena settings assistant. PM me what you'd like changed, e.g. make bombs bounce twice.";
        yield return "I show the change first. Reply yes to apply it, no to drop it, undo to put back the last change, log to see changes.";
        yield return "Anyone who may change this arena's settings can undo the last assistant change here, whoever asked for it.";
        yield return "Requests go to an outside AI service. Player names are left out.";
        var service = _service();
        if (service is not { IsOn: true })
        {
            yield return NotSetUp;
            yield break;
        }
        if (!pm.MayChange)
        {
            yield return "Only this arena's owner can ask me for changes.";
            yield break;
        }
        // no amounts of money: only the requests left
        var caps = service.Caps;
        var (hour, day) = service.Ledger.Requests(pm.Sender);
        yield return $"I'm on here. You can ask {Math.Max(0, caps.PerOwnerPerHour - hour)} more this hour and {Math.Max(0, caps.PerOwnerPerDay - day)} more today.";
    }

    private IEnumerable<string> LogLinesFor(string arena)
    {
        var path = _host.UndoPath(arena);
        var sets = path is null ? [] : new UndoStore(path).All();
        if (sets.Count == 0) return ["I haven't changed anything in this arena yet."];
        return sets.TakeLast(LogLines).Select(s =>
            $"{s.At.UtcDateTime:yyyy-MM-dd HH:mm} {s.Actor}{(s.Kind == UndoSet.UndoKind ? " (undo)" : "")}: {ProposalText.Summary(s.Changes)}{(s.Undone ? " (undone)" : "")}");
    }

    private async Task<List<string>> Request(AssistantPm pm, string text)
    {
        if (!State.TryBegin(pm.Sender)) return [Busy];
        try
        {
            var service = _service();
            if (service is not { IsOn: true }) return [NotSetUp];
            if (_host.LockRefusal(pm.Arena) is { } locked) return [locked];
            if (!State.TryArenaRequest(pm.Arena)) return [ArenaBusy];
            var values = await _host.ReadValues(pm.Arena);
            if (values is null) return [Missing];

            var names = _host.NamesToScrub(pm.Arena).Append(pm.BotName).Append(pm.Sender).ToList();
            var scrubbed = NameScrub.Scrub(text, names);
            _host.PrivateLog(pm.Arena, pm.Sender, text);
            AssistantAnswer answer;
            try
            {
                answer = await service.Ask(new AssistantAsk(pm.Sender, pm.Arena, scrubbed, values, State.History(pm.Sender, pm.Arena), names));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return ["Sorry, that failed. Try again in a moment."];
            }
            if (answer.Status != AssistantStatus.Ok) return [answer.Say];

            State.AddTurn(pm.Sender, pm.Arena, new AssistantTurn(scrubbed, answer.Say));
            var lines = new List<string>();
            if (answer.Accepted.Count > 0)
            {
                if (State.SetPending(pm.Sender, pm.Arena, text, answer.Accepted)) lines.Add("That replaces your last proposal.");
                if (answer.Say.Length > 0) lines.Add(answer.Say);
                lines.AddRange(ProposalText.Lines(answer.Accepted));
                lines.AddRange(Dropped(answer.Dropped));
                if (_host.RestartNote(pm.Arena, answer.Accepted) is { } note) lines.Add(note);
                var n = answer.Accepted.Count;
                lines.Add($"{n} setting{(n == 1 ? "" : "s")}. Reply yes to apply ({(int)AssistantChatState.ProposalFor.TotalMinutes} min), or no.");
            }
            else
            {
                lines.Add(answer.Say.Length > 0 ? answer.Say : "I couldn't find a setting for that.");
                lines.AddRange(Dropped(answer.Dropped));
            }
            return lines;
        }
        finally
        {
            State.End(pm.Sender);
        }
    }

    private static IEnumerable<string> Dropped(IReadOnlyList<DroppedChange> dropped)
    {
        foreach (var d in dropped.Take(DroppedShown))
            yield return $"  Left out {d.Section}:{d.Key}: {d.Reason}";
        if (dropped.Count > DroppedShown)
            yield return $"  ...and {dropped.Count - DroppedShown} more left out.";
    }

    /// <summary>Same value as the server reads it: trimmed text, or the same whole number.</summary>
    internal static bool Same(string? a, string? b) =>
        string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.Ordinal)
        || (long.TryParse(a, out var x) && long.TryParse(b, out var y) && x == y);

    private async Task<List<string>> Yes(AssistantPm pm)
    {
        var pending = State.Pending(pm.Sender, pm.Arena, out var expired);
        if (pending is null)
            return [expired ? "That proposal expired. Ask again." : "Nothing is waiting for a yes. Ask me for a change first."];
        if (_host.LockRefusal(pm.Arena) is { } locked) return [locked];
        var path = _host.UndoPath(pm.Arena);
        var values = path is null ? null : await _host.ReadValues(pm.Arena);
        if (values is null) return [Missing];

        var writes = new List<UndoChange>();
        var changedSince = new List<string>();
        foreach (var c in pending.Changes)
        {
            var now = values(c.Section, c.Key);
            if (Same(now, c.Old)) writes.Add(new UndoChange(c.Section, c.Key, c.Old, c.New));
            else changedSince.Add($"{c.Section}:{c.Key}");
        }
        State.ClearPending(pm.Sender, pm.Arena);
        if (writes.Count == 0) return ["Nothing applied: those settings changed since. Ask again."];
        if (pm.StillMayChange is { } still && !still()) return [NoLongerAllowed];

        var outcome = await _host.Apply(pm.Arena, pm.Sender, writes.Select(w => new SettingWrite(w.Section, w.Key, w.New)).ToList());
        if (!outcome.Ok) return [outcome.Note];

        var set = new UndoSet(Guid.NewGuid().ToString("N"), _clock(), pm.Sender, UndoSet.Apply, writes);
        new UndoStore(path!).Add(set);
        _host.PublicLog(pm.Arena, $"{pm.Sender} (assistant)", ProposalText.Summary(writes));
        _host.PrivateLog(pm.Arena, pm.Sender, $"applied: {pending.Request}");

        var lines = new List<string> { $"Applied {Count(writes.Count)}. Reply undo to put them back." };
        if (changedSince.Count > 0) lines.Add($"Skipped {string.Join(", ", changedSince)}: changed since. Ask again.");
        if (outcome.Note.Length > 0) lines.Add(outcome.Note);
        return lines;
    }

    private static string Count(int n) => n == 1 ? "1 setting" : $"{n} settings";

    private async Task<List<string>> Undo(AssistantPm pm)
    {
        if (_host.LockRefusal(pm.Arena) is { } locked) return [locked];
        var path = _host.UndoPath(pm.Arena);
        var store = path is null ? null : new UndoStore(path);
        var set = store?.NewestUndoable();
        if (set is null) return ["Nothing to undo."];
        var values = await _host.ReadValues(pm.Arena);
        if (values is null) return [Missing];

        var writes = new List<UndoChange>();
        var skipped = new List<string>();
        var noValue = new List<string>();
        foreach (var c in set.Changes)
        {
            // never overwrite a newer human change; a set from before AssistantWrites' rule may hold a
            // setting that had no value, which can't be put back exactly (the config can't remove keys)
            if (c.Old is null) noValue.Add($"{c.Section}:{c.Key}");
            else if (Same(values(c.Section, c.Key), c.New)) writes.Add(new UndoChange(c.Section, c.Key, c.New, c.Old));
            else skipped.Add($"{c.Section}:{c.Key}");
        }
        if (writes.Count == 0)
            return [noValue.Count > 0 && skipped.Count == 0
                ? $"I can't put back {string.Join(", ", noValue)}: it had no value before, and settings can't be removed. Set it by hand with ?arenaset."
                : "Nothing to put back: those settings changed since."];
        if (pm.StillMayChange is { } still && !still()) return [NoLongerAllowed];

        var outcome = await _host.Apply(pm.Arena, pm.Sender, writes.Select(w => new SettingWrite(w.Section, w.Key, w.New)).ToList());
        if (!outcome.Ok) return [outcome.Note];

        store!.MarkUndone(set.Id, new UndoSet(Guid.NewGuid().ToString("N"), _clock(), pm.Sender, UndoSet.UndoKind, writes));
        _host.PublicLog(pm.Arena, $"{pm.Sender} (assistant undo)", ProposalText.Summary(writes));

        var lines = new List<string> { $"Put back {Count(writes.Count)}." };
        if (skipped.Count > 0) lines.Add($"Left {string.Join(", ", skipped)} alone: changed since.");
        if (noValue.Count > 0) lines.Add($"Couldn't put back {string.Join(", ", noValue)}: it had no value before, and settings can't be removed. Set it by hand with ?arenaset.");
        if (outcome.Note.Length > 0) lines.Add(outcome.Note);
        return lines;
    }
}
