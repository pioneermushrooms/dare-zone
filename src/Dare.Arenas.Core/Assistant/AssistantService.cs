namespace Dare.Arenas.Core.Assistant;

/// <summary>
/// One request to the assistant. <paramref name="Owner"/> and <paramref name="Arena"/> are for the
/// ledger and caps only: they never reach the provider. <paramref name="Current"/> reads the arena's
/// value for section:key (null when it has none). <paramref name="Names"/> are replaced with
/// <c>[pilot]</c> in the request and history before anything is sent (players in the zone, their
/// squads, the arena's owners); the owner's and arena's own names always are.
/// </summary>
public sealed record AssistantAsk(
    string Owner,
    string Arena,
    string Request,
    Func<string, string, string?> Current,
    IReadOnlyList<AssistantTurn>? History = null,
    IReadOnlyCollection<string>? Names = null);

public enum AssistantStatus
{
    /// <summary>The model answered; see <see cref="AssistantAnswer.Accepted"/> (empty for a question).</summary>
    Ok,
    /// <summary>No key, or the caps turn it off.</summary>
    Off,
    /// <summary>A cap or rate limit; see <see cref="AssistantAnswer.Refusal"/>.</summary>
    Refused,
    /// <summary>The request was empty or too long; nothing was sent.</summary>
    BadRequest,
    /// <summary>The provider failed or answered in the wrong shape.</summary>
    Failed,
}

public sealed record AssistantAnswer(
    AssistantStatus Status,
    string Say,
    IReadOnlyList<AcceptedChange> Accepted,
    IReadOnlyList<DroppedChange> Dropped,
    CapRefusal Refusal = CapRefusal.None);

/// <summary>
/// Asks the provider for a proposal under the ledger's caps, and validates the answer. It never
/// applies anything: the caller shows the proposal and applies it only on the owner's yes.
/// </summary>
public sealed class AssistantService : IDisposable
{
    /// <summary>The longest request sent to the model.</summary>
    public const int MaxRequestChars = 240;

    /// <summary>At most this many earlier turns go with a request.</summary>
    public const int MaxHistory = 6;

    private readonly Func<AssistantCatalogue> _catalogue;
    private readonly IAssistantProvider? _provider;
    private readonly AssistantLedger _ledger;
    private readonly Func<AssistantCaps> _caps;

    /// <param name="catalogue">Built on each request: the server's config help fills in as modules load.</param>
    /// <param name="provider">Null when no key is set: the assistant is off.</param>
    /// <param name="caps">Read on each request, so caps change without a restart.</param>
    public AssistantService(Func<AssistantCatalogue> catalogue, IAssistantProvider? provider, AssistantLedger ledger, Func<AssistantCaps> caps)
    {
        _catalogue = catalogue;
        _provider = provider;
        _ledger = ledger;
        _caps = caps;
    }

    /// <summary>Whether a key is set and the caps allow use at all.</summary>
    public bool IsOn => _provider is not null && !_caps().IsOff;

    public AssistantLedger Ledger => _ledger;

    /// <summary>The caps as configured now.</summary>
    public AssistantCaps Caps => _caps();

    public async Task<AssistantAnswer> Ask(AssistantAsk ask, CancellationToken cancel = default)
    {
        var caps = _caps();
        if (_provider is null || caps.IsOff)
            return new AssistantAnswer(AssistantStatus.Off, "The assistant is not set up in this zone.", [], []);

        var text = AssistantPrompt.Clean(ask.Request, int.MaxValue);
        if (text.Length == 0 || text.Length > MaxRequestChars)
            return new AssistantAnswer(AssistantStatus.BadRequest,
                text.Length == 0 ? "Say what you would like changed." : $"Please keep it under {MaxRequestChars} characters.", [], []);

        var names = (ask.Names ?? []).Append(ask.Owner).Append(ask.Arena).ToList();
        text = NameScrub.Scrub(text, names);
        var catalogue = _catalogue();
        var history = (ask.History ?? []).TakeLast(MaxHistory)
            .Select(t => new AssistantTurn(NameScrub.Scrub(t.Request, names), NameScrub.Scrub(t.Answer, names)))
            .ToList();
        var request = AssistantPrompt.Build(catalogue, ask.Current, history, text);
        var worst = caps.WorstCaseUsd(request.Instructions.Length + request.Catalogue.Length + request.Input.Length);

        var (id, refusal) = _ledger.TryReserve(ask.Owner, ask.Arena, _provider.Model, worst, caps);
        if (id is null)
            return new AssistantAnswer(AssistantStatus.Refused, RefusalText(refusal), [], [], refusal);

        ProviderResult result;
        try
        {
            result = await _provider.Propose(request, caps.MaxOutputTokens, cancel).ConfigureAwait(false);
        }
        catch
        {
            _ledger.Finish(id, ask.Owner, null, null, null);
            throw;
        }
        _ledger.Finish(id, ask.Owner, result.InputTokens, result.OutputTokens, Cost(caps, worst, result));

        if (result.Proposal is null)
            return new AssistantAnswer(AssistantStatus.Failed, "Sorry, I couldn't work that out. Try again in a moment.", [], []);

        var checkedChanges = ProposalValidator.Validate(catalogue, ask.Current, result.Proposal.Changes);
        return new AssistantAnswer(AssistantStatus.Ok, result.Proposal.Say, checkedChanges.Accepted, checkedChanges.Dropped);
    }

    /// <summary>
    /// What the call cost, for the ledger: its reported usage, or null to keep it at its worst case.
    /// Each earlier call (a retry after a timeout) counts at the worst case too, since the provider may
    /// still have billed it.
    /// </summary>
    internal static decimal? Cost(AssistantCaps caps, decimal worst, ProviderResult result)
    {
        decimal? last = result.InputTokens is { } i && result.OutputTokens is { } o ? caps.Usd(i, o) : null;
        var earlier = Math.Max(0, result.Calls - 1);
        if (earlier == 0) return last;
        return earlier * worst + (last ?? worst);
    }

    /// <summary>Words for a refusal. They never name amounts of money.</summary>
    public static string RefusalText(CapRefusal refusal) => refusal switch
    {
        CapRefusal.ZoneDaily => "The assistant is resting until 00:00 UTC (the zone's daily limit).",
        CapRefusal.ZoneMonthly => "The assistant is resting until next month (the zone's monthly limit).",
        CapRefusal.OwnerHourly => "You've asked a lot this hour. Try again a little later.",
        CapRefusal.OwnerDaily => "You've reached today's limit. Try again after 00:00 UTC.",
        CapRefusal.OwnerBusy => "Still thinking about your last message.",
        CapRefusal.ZoneBusy => "The assistant is busy. Try again in a few seconds.",
        _ => "",
    };

    public void Dispose() => _provider?.Dispose();
}
