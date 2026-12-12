using Dare.Arenas.Core.Assistant;
using static Dare.Arenas.Tests.Assistant.AssistantTestData;

namespace Dare.Arenas.Tests.Assistant;

public class AssistantServiceTests
{
    private sealed class FakeProvider(Func<AssistantRequest, ProviderResult> answer) : IAssistantProvider
    {
        public readonly List<AssistantRequest> Seen = [];
        public string Model => "fake-small";
        public Task<ProviderResult> Propose(AssistantRequest request, int maxOutputTokens, CancellationToken cancel = default)
        {
            Seen.Add(request);
            return Task.FromResult(answer(request));
        }
        public void Dispose() { }
    }

    private static ProviderResult Bounce() => new(
        new Proposal("Bombs bounce twice.", [new ProposedChange("AllShips", "BombBounceCount", "2", "two bounces"), new ProposedChange("Bomb", "Teleport", "1", "")]),
        1000, 50);

    private static (AssistantService, FakeProvider, AssistantLedger, string) Make(Func<AssistantRequest, ProviderResult>? answer = null, AssistantCaps? caps = null)
    {
        var path = TempFile();
        var ledger = new AssistantLedger(path, () => new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
        var provider = new FakeProvider(answer ?? (_ => Bounce()));
        return (new AssistantService(Catalogue, provider, ledger, () => caps ?? new AssistantCaps()), provider, ledger, path);
    }

    private static AssistantAsk Ask(string text = "make bombs bounce twice") =>
        new("NovaPilot", "secret-arena", text, (section, key) => key == "BombBounceCount" ? "0" : null);

    [Fact]
    public async Task Proposes_and_validates_without_applying()
    {
        var (svc, _, _, _) = Make();
        var a = await svc.Ask(Ask());
        Assert.Equal(AssistantStatus.Ok, a.Status);
        Assert.Equal("Bombs bounce twice.", a.Say);
        Assert.Equal(8, a.Accepted.Count);
        Assert.Equal("0", a.Accepted[0].Old);
        Assert.Equal("not a setting you can change here", Assert.Single(a.Dropped).Reason);
    }

    [Fact]
    public async Task No_player_or_arena_name_reaches_the_provider()
    {
        var (svc, provider, _, _) = Make();
        await svc.Ask(Ask());
        var r = Assert.Single(provider.Seen);
        var all = r.Instructions + r.Catalogue + r.Input;
        Assert.DoesNotContain("NovaPilot", all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret-arena", all, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("make bombs bounce twice", r.Input);
    }

    [Fact]
    public async Task Off_without_a_provider_and_with_a_zero_cap()
    {
        var ledger = new AssistantLedger(TempFile(), () => DateTimeOffset.UtcNow);
        var none = new AssistantService(Catalogue, null, ledger, () => new AssistantCaps());
        Assert.False(none.IsOn);
        Assert.Equal(AssistantStatus.Off, (await none.Ask(Ask())).Status);

        var (zero, provider, _, _) = Make(caps: new AssistantCaps { MonthlyUsd = 0 });
        Assert.Equal(AssistantStatus.Off, (await zero.Ask(Ask())).Status);
        Assert.Empty(provider.Seen);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_empty_request_sends_nothing(string text)
    {
        var (svc, provider, _, path) = Make();
        Assert.Equal(AssistantStatus.BadRequest, (await svc.Ask(Ask(text))).Status);
        Assert.Empty(provider.Seen);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task A_long_request_sends_nothing()
    {
        var (svc, provider, _, _) = Make();
        Assert.Equal(AssistantStatus.BadRequest, (await svc.Ask(Ask(new string('a', 241)))).Status);
        Assert.Empty(provider.Seen);
        Assert.Equal(AssistantStatus.Ok, (await svc.Ask(Ask("make bombs bounce twice " + new string('a', 216)))).Status); // 240 is fine
    }

    [Fact]
    public async Task A_refused_request_writes_no_ledger_row_and_names_no_money()
    {
        var (svc, provider, _, path) = Make(caps: new AssistantCaps { DailyUsd = 0.0000001m });
        var a = await svc.Ask(Ask());
        Assert.Equal(AssistantStatus.Refused, a.Status);
        Assert.Equal(CapRefusal.ZoneDaily, a.Refusal);
        Assert.DoesNotContain("$", a.Say);
        Assert.Empty(provider.Seen);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Usage_is_recorded_at_its_actual_cost()
    {
        var caps = new AssistantCaps { InputUsdPerMTok = 1m, OutputUsdPerMTok = 2m };
        var (svc, _, ledger, path) = Make(caps: caps);
        await svc.Ask(Ask());
        Assert.Equal((1000m * 1m + 50m * 2m) / 1_000_000m, ledger.Spent().Day);
        Assert.Equal(2, File.ReadAllLines(path).Length);
    }

    [Fact]
    public async Task A_failed_call_counts_at_its_worst_case_and_frees_the_owner()
    {
        var (svc, _, ledger, _) = Make(_ => new ProviderResult(null, null, null));
        var a = await svc.Ask(Ask());
        Assert.Equal(AssistantStatus.Failed, a.Status);
        Assert.True(ledger.Spent().Day > 0);
        Assert.Equal(AssistantStatus.Failed, (await svc.Ask(Ask())).Status);
    }

    [Fact]
    public async Task A_question_proposes_nothing()
    {
        var (svc, _, _, _) = Make(_ => new ProviderResult(new Proposal("Bombs bounce 0 times now.", []), 10, 10));
        var a = await svc.Ask(Ask("how many times do bombs bounce?"));
        Assert.Equal(AssistantStatus.Ok, a.Status);
        Assert.Empty(a.Accepted);
        Assert.Empty(a.Dropped);
    }

    [Fact]
    public async Task At_most_six_earlier_turns_go_with_a_request()
    {
        var (svc, provider, _, _) = Make();
        var history = Enumerable.Range(1, 9).Select(i => new AssistantTurn("ask " + i, "answer " + i)).ToList();
        await svc.Ask(Ask() with { History = history });
        var input = provider.Seen[0].Input;
        Assert.DoesNotContain("ask 3\n", input);
        Assert.Contains("ask 4", input);
        Assert.Contains("ask 9", input);
    }

    [Fact]
    public async Task Names_in_the_request_and_history_never_reach_the_provider()
    {
        var (svc, provider, _, _) = Make();
        var ask = new AssistantAsk("NovaPilot", "secretarena", "make Orion's bombs bounce like in secretarena, says NovaPilot",
            Values(), [new AssistantTurn("ask orion and THESQUAD", "Sure, orion.")], ["Orion", "TheSquad"]);
        await svc.Ask(ask);
        var r = Assert.Single(provider.Seen);
        var body = r.Instructions + r.Catalogue + r.Input;
        foreach (var name in new[] { "NovaPilot", "secretarena", "Orion", "TheSquad" })
            Assert.DoesNotContain(name, body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("make [pilot]'s bombs bounce like in [pilot], says [pilot]", r.Input);
        Assert.Contains("ask [pilot] and [pilot]", r.Input);
        Assert.Contains("Sure, [pilot].", r.Input);
    }

    [Fact]
    public async Task A_retry_after_a_timeout_counts_both_calls()
    {
        var caps = new AssistantCaps { InputUsdPerMTok = 1m, OutputUsdPerMTok = 2m };
        var actual = (1000m * 1m + 50m * 2m) / 1_000_000m;

        var (svc, provider, ledger, _) = Make(_ => Bounce() with { Calls = 2 }, caps);
        await svc.Ask(Ask());
        var worst = Worst(caps, provider.Seen[0]);
        Assert.Equal(worst + actual, ledger.Spent().Day);
        Assert.True(ledger.Spent().Day >= 2 * actual);

        // usage unknown for the last call too: both at the worst case
        var (svc2, provider2, ledger2, _) = Make(_ => new ProviderResult(null, null, null, 2), caps);
        await svc2.Ask(Ask());
        Assert.Equal(2 * Worst(caps, provider2.Seen[0]), ledger2.Spent().Day);
    }

    private static decimal Worst(AssistantCaps caps, AssistantRequest r) =>
        caps.WorstCaseUsd(r.Instructions.Length + r.Catalogue.Length + r.Input.Length);

    [Fact]
    public async Task A_real_provider_retry_is_counted_in_the_ledger()
    {
        var calls = 0;
        var handler = new TimeoutThenAnswer(() => ++calls);
        var path = TempFile();
        var ledger = new AssistantLedger(path, () => new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
        var caps = new AssistantCaps { InputUsdPerMTok = 1m, OutputUsdPerMTok = 2m };
        using var provider = new HostedProvider("sk-test-FAKE", "gpt-4.1-mini", _ => { }, handler);
        var svc = new AssistantService(Catalogue, provider, ledger, () => caps);
        Assert.Equal(AssistantStatus.Ok, (await svc.Ask(Ask())).Status);
        Assert.Equal(2, calls);
        var actual = (1200m * 1m + 80m * 2m) / 1_000_000m;
        Assert.True(ledger.Spent().Day > 2 * actual); // the first call at its worst case, plus the second's usage
    }

    private sealed class TimeoutThenAnswer(Func<int> count) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (count() == 1) throw new TaskCanceledException("timed out");
            var body = System.Text.Json.JsonSerializer.Serialize(new
            {
                output = new object[] { new { type = "message", content = new object[] { new { type = "output_text", text = """{"say":"ok","changes":[]}""" } } } },
                usage = new { input_tokens = 1200, output_tokens = 80 },
            });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public void Negative_token_counts_cost_nothing()
    {
        var caps = new AssistantCaps();
        Assert.Equal(0m, caps.Usd(-1_000_000, -5));
        Assert.Equal(caps.Usd(0, 10), AssistantService.Cost(caps, 1m, new ProviderResult(null, -50, 10)));
    }
}
