using Dare.Arenas.Core.Assistant;
using static Dare.Arenas.Tests.Assistant.AssistantTestData;

namespace Dare.Arenas.Tests.Assistant;

public class AssistantDeskTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeProvider(Func<AssistantRequest, ProviderResult> answer) : IAssistantProvider
    {
        public readonly List<AssistantRequest> Seen = [];
        public Func<AssistantRequest, ProviderResult> Answer { get; set; } = answer;
        public TaskCompletionSource? Gate { get; set; }
        public string Model => "fake-small";
        public async Task<ProviderResult> Propose(AssistantRequest request, int maxOutputTokens, CancellationToken cancel = default)
        {
            Seen.Add(request);
            if (Gate is { } g) await g.Task;
            return Answer(request);
        }
        public void Dispose() { }
    }

    private sealed class FakeHost : IAssistantHost
    {
        public readonly Dictionary<string, string?> Values = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Public = [];
        public readonly List<string> Private = [];
        public readonly List<IReadOnlyList<SettingWrite>> Applied = [];
        public readonly string Dir = Path.Combine(Path.GetTempPath(), "dare-desk-" + Guid.NewGuid().ToString("N"));
        public string[] Names = ["Nova", "Orion", "TheSquad"];
        public string? Lock;
        public bool FailApply;
        public bool MissingFile;

        public FakeHost()
        {
            foreach (var ship in AssistantCatalogue.Ships)
            {
                Values[$"{ship}:BombBounceCount"] = "0";
                Values[$"{ship}:BombSpeed"] = "2000";
            }
        }

        public IReadOnlyCollection<string> NamesToScrub(string arena) => Names;
        public Task<Func<string, string, string?>?> ReadValues(string arena)
        {
            if (MissingFile) return Task.FromResult<Func<string, string, string?>?>(null);
            var snapshot = new Dictionary<string, string?>(Values, StringComparer.OrdinalIgnoreCase);
            return Task.FromResult<Func<string, string, string?>?>((s, k) => snapshot.TryGetValue($"{s}:{k}", out var v) ? v : null);
        }
        public string? LockRefusal(string arena) => Lock;
        public string? RestartNote(string arena, IReadOnlyList<AcceptedChange> changes) => null;
        public Task<ApplyOutcome> Apply(string arena, string actor, IReadOnlyList<SettingWrite> writes)
        {
            if (FailApply) return Task.FromResult(new ApplyOutcome(false, "A write failed, so I put back what I had written. Nothing changed."));
            Applied.Add(writes);
            foreach (var w in writes) Values[$"{w.Section}:{w.Key}"] = w.Value;
            return Task.FromResult(new ApplyOutcome(true, ""));
        }
        public string? UndoPath(string arena) => Path.Combine(Dir, arena, UndoStore.FileName);
        public void PublicLog(string arena, string actor, string detail) => Public.Add($"{arena} {actor}: {detail}");
        public void PrivateLog(string arena, string actor, string text) => Private.Add($"{arena} {actor}: {text}");
    }

    private static ProviderResult Answer(string say, params (string Section, string Key, string Value)[] changes) =>
        new(new Proposal(say, changes.Select(c => new ProposedChange(c.Section, c.Key, c.Value, "")).ToList()), 1000, 50);

    private static ProviderResult Bounce(string value = "2") => Answer("Bombs bounce more.", ("AllShips", "BombBounceCount", value));

    private sealed record Rig(AssistantDesk Desk, FakeHost Host, FakeProvider Provider, TestClock Clock, string LedgerPath);

    private static Rig Make(AssistantCaps? caps = null, Func<AssistantRequest, ProviderResult>? answer = null, bool withProvider = true)
    {
        var clock = new TestClock(T0);
        var ledgerPath = TempFile();
        var ledger = new AssistantLedger(ledgerPath, clock.Get);
        var provider = new FakeProvider(answer ?? (_ => Bounce()));
        var service = new AssistantService(Catalogue, withProvider ? provider : null, ledger, () => caps ?? new AssistantCaps());
        var host = new FakeHost();
        return new Rig(new AssistantDesk(() => service, host, clock.Get), host, provider, clock, ledgerPath);
    }

    private static AssistantPm Pm(string text, string sender = "Nova", bool mayChange = true, Func<bool>? still = null) =>
        new(sender, "skyrace", mayChange, text, "Assistant", still);

    private static int LedgerRows(string path) => File.Exists(path) ? File.ReadAllLines(path).Count(l => l.Length > 0) : 0;

    [Fact]
    public async Task A_request_then_yes_applies_logs_and_keeps_undo()
    {
        var r = Make();
        var reply = await r.Desk.Handle(Pm("make bombs bounce twice"));
        Assert.Contains("Bombs bounce more.", reply);
        Assert.Contains("  BombBounceCount  0 -> 2  (all 8 ships)", reply);
        Assert.Contains("8 settings. Reply yes to apply (2 min), or no.", reply);
        Assert.Empty(r.Host.Applied);

        reply = await r.Desk.Handle(Pm("yes"));
        Assert.Equal("Applied 8 settings. Reply undo to put them back.", reply[0]);
        Assert.Equal(8, Assert.Single(r.Host.Applied).Count);
        Assert.Equal("2", r.Host.Values["Shark:BombBounceCount"]);
        Assert.Equal("skyrace Nova (assistant): BombBounceCount 0->2 on 8 ships", Assert.Single(r.Host.Public));
        Assert.DoesNotContain(r.Host.Public, l => l.Contains("bounce twice")); // the request text stays private
        Assert.Contains(r.Host.Private, l => l.Contains("make bombs bounce twice"));
        Assert.Equal("Nova", new UndoStore(r.Host.UndoPath("skyrace")!).NewestUndoable()!.Actor);

        Assert.Equal(["Nothing is waiting for a yes. Ask me for a change first."], await r.Desk.Handle(Pm("y")));
    }

    [Fact]
    public async Task Undo_puts_back_and_skips_lines_changed_since()
    {
        var r = Make();
        await r.Desk.Handle(Pm("make bombs bounce twice"));
        await r.Desk.Handle(Pm("apply"));
        r.Host.Values["Warbird:BombBounceCount"] = "5"; // a human changed it since

        var reply = await r.Desk.Handle(Pm("undo"));
        Assert.Equal("Put back 7 settings.", reply[0]);
        Assert.Equal("Left Warbird:BombBounceCount alone: changed since.", reply[1]);
        Assert.Equal("5", r.Host.Values["Warbird:BombBounceCount"]);
        Assert.Equal("0", r.Host.Values["Javelin:BombBounceCount"]);
        Assert.Contains(r.Host.Public, l => l.StartsWith("skyrace Nova (assistant undo): BombBounceCount 2->0 on "));
        Assert.Equal(["Nothing to undo."], await r.Desk.Handle(Pm("undo")));
    }

    [Fact]
    public async Task A_follow_up_carries_the_last_turns_and_replaces_the_proposal()
    {
        var r = Make();
        await r.Desk.Handle(Pm("make bombs bounce five times"));
        r.Provider.Answer = _ => Bounce("3");
        var reply = await r.Desk.Handle(Pm("a bit less"));
        Assert.Equal("That replaces your last proposal.", reply[0]);
        Assert.Contains("make bombs bounce five times", r.Provider.Seen[^1].Input);
        await r.Desk.Handle(Pm("yes"));
        Assert.Equal("3", r.Host.Values["Warbird:BombBounceCount"]);
    }

    [Fact]
    public async Task Yes_skips_settings_changed_since_the_proposal()
    {
        var r = Make();
        await r.Desk.Handle(Pm("make bombs bounce twice"));
        r.Host.Values["Shark:BombBounceCount"] = "4";
        var reply = await r.Desk.Handle(Pm("yes"));
        Assert.Equal("Applied 7 settings. Reply undo to put them back.", reply[0]);
        Assert.Equal("Skipped Shark:BombBounceCount: changed since. Ask again.", reply[1]);
        Assert.Equal("4", r.Host.Values["Shark:BombBounceCount"]);
    }

    [Fact]
    public async Task No_drops_and_a_proposal_expires()
    {
        var r = Make();
        await r.Desk.Handle(Pm("make bombs bounce twice"));
        Assert.Equal(["Dropped. Nothing changed."], await r.Desk.Handle(Pm("cancel")));
        Assert.Equal(["Nothing is waiting for a yes."], await r.Desk.Handle(Pm("no")));

        await r.Desk.Handle(Pm("make bombs bounce twice"));
        r.Clock.Now = T0.AddMinutes(3);
        Assert.Equal(["That proposal expired. Ask again."], await r.Desk.Handle(Pm("yes")));
        Assert.Empty(r.Host.Applied);
    }

    [Fact]
    public async Task A_failed_write_keeps_nothing()
    {
        var r = Make();
        await r.Desk.Handle(Pm("make bombs bounce twice"));
        r.Host.FailApply = true;
        Assert.Equal(["A write failed, so I put back what I had written. Nothing changed."], await r.Desk.Handle(Pm("yes")));
        Assert.Null(new UndoStore(r.Host.UndoPath("skyrace")!).NewestUndoable());
        Assert.Empty(r.Host.Public);
    }

    [Fact]
    public async Task Names_never_reach_the_provider()
    {
        var r = Make();
        await r.Desk.Handle(Pm("make Nova's ship faster like orion and thesquad want, says Assistant"));
        var sent = Assert.Single(r.Provider.Seen);
        var body = sent.Instructions + sent.Catalogue + sent.Input;
        Assert.Contains("make [pilot]'s ship faster like [pilot] and [pilot] want, says [pilot]", sent.Input);
        foreach (var name in new[] { "Nova", "Orion", "TheSquad", "Assistant", "skyrace" })
            Assert.DoesNotContain(name, body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_bystanders_name_and_squad_never_reach_the_provider()
    {
        var r = Make();
        r.Host.Names = ["Nova", "Bystander", "Night Owls", "CoModPal"]; // players in the zone, a squad, a co-mod
        await r.Desk.Handle(Pm("give Bystander and the night owls slower bombs, like CoModPal said"));
        var sent = Assert.Single(r.Provider.Seen);
        var body = sent.Instructions + sent.Catalogue + sent.Input;
        foreach (var name in new[] { "Bystander", "Night Owls", "CoModPal" })
            Assert.DoesNotContain(name, body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("give [pilot] and the [pilot] slower bombs, like [pilot] said", sent.Input);

        // and in the follow-up's history
        await r.Desk.Handle(Pm("and for bystander too"));
        Assert.DoesNotContain("bystander", r.Provider.Seen[^1].Input, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_non_owner_gets_one_fixed_reply_and_no_model_call()
    {
        var r = Make();
        Assert.Equal([AssistantDesk.NonOwnerReply], await r.Desk.Handle(Pm("make bombs bounce", "Guest1", mayChange: false)));
        Assert.Empty(await r.Desk.Handle(Pm("please?", "Guest1", mayChange: false)));
        Assert.Empty(await r.Desk.Handle(Pm("yes", "Guest1", mayChange: false)));
        Assert.Empty(r.Provider.Seen);
        Assert.Equal(0, LedgerRows(r.LedgerPath));

        // log and help work for anyone
        Assert.Equal(["I haven't changed anything in this arena yet."], await r.Desk.Handle(Pm("log", "Guest1", mayChange: false)));
        Assert.Contains("Only this arena's owner can ask me for changes.", await r.Desk.Handle(Pm("help", "Guest1", mayChange: false)));

        r.Clock.Now = T0.AddMinutes(10);
        Assert.Equal([AssistantDesk.NonOwnerReply], await r.Desk.Handle(Pm("hello", "Guest1", mayChange: false)));
    }

    [Fact]
    public async Task Slow_down_after_six_messages_a_minute()
    {
        var r = Make();
        for (var i = 0; i < 6; i++) Assert.NotEmpty(await r.Desk.Handle(Pm("log")));
        Assert.Equal([AssistantDesk.SlowDownReply], await r.Desk.Handle(Pm("make bombs bounce twice")));
        Assert.Empty(await r.Desk.Handle(Pm("make bombs bounce twice")));
        Assert.Empty(r.Provider.Seen);
    }

    [Fact]
    public async Task Too_long_a_message_is_refused_before_any_call()
    {
        var r = Make();
        Assert.Equal(["Please keep it under 240 characters."], await r.Desk.Handle(Pm(new string('a', 241))));
        Assert.Equal(0, LedgerRows(r.LedgerPath));
    }

    [Fact]
    public async Task One_request_in_flight_per_sender()
    {
        var r = Make();
        r.Provider.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = r.Desk.Handle(Pm("make bombs bounce twice"));
        Assert.Equal([AssistantDesk.Busy], await r.Desk.Handle(Pm("and faster")));
        r.Provider.Gate.SetResult();
        Assert.Contains("Bombs bounce more.", await first);
        Assert.Single(r.Provider.Seen);
    }

    [Fact]
    public async Task Thirty_requests_an_hour_per_arena()
    {
        var r = Make(new AssistantCaps { PerOwnerPerHour = 1000, PerOwnerPerDay = 1000 });
        for (var i = 0; i < 30; i++)
        {
            r.Clock.Now = T0.AddSeconds(15 * i);
            Assert.Contains("Bombs bounce more.", await r.Desk.Handle(Pm("make bombs bounce twice", sender: $"Owner{i % 3}")));
        }
        r.Clock.Now = T0.AddMinutes(9);
        Assert.Equal([AssistantDesk.ArenaBusy], await r.Desk.Handle(Pm("make bombs bounce twice")));
        Assert.Equal(30, r.Provider.Seen.Count);
    }

    [Fact]
    public async Task A_cap_refusal_names_no_money()
    {
        var r = Make(new AssistantCaps { PerOwnerPerHour = 1 });
        await r.Desk.Handle(Pm("make bombs bounce twice"));
        var reply = Assert.Single(await r.Desk.Handle(Pm("make bombs bounce three times")));
        Assert.Equal(AssistantService.RefusalText(CapRefusal.OwnerHourly), reply);
        Assert.DoesNotContain("$", reply);
        Assert.Single(r.Provider.Seen);
    }

    [Fact]
    public async Task Refusals_before_any_call_lock_off_and_missing_file()
    {
        var r = Make();
        r.Host.Lock = "The arena is mid-game; try after the round.";
        Assert.Equal(["The arena is mid-game; try after the round."], await r.Desk.Handle(Pm("make bombs bounce twice")));
        r.Host.Lock = null;
        r.Host.MissingFile = true;
        Assert.Equal([AssistantDesk.Missing], await r.Desk.Handle(Pm("make bombs bounce twice")));
        Assert.Empty(r.Provider.Seen);
        Assert.Equal(0, LedgerRows(r.LedgerPath));

        var off = Make(withProvider: false);
        Assert.Equal([AssistantDesk.NotSetUp], await off.Desk.Handle(Pm("make bombs bounce twice")));
        Assert.Null(off.Desk.Greeting("Nova", "skyrace", mayChange: true));
    }

    [Fact]
    public async Task A_long_proposal_pages_with_more()
    {
        var changes = AssistantCatalogue.Ships.SelectMany((s, i) => new[] { (s, "BombSpeed", (2100 + i).ToString()), (s, "BombBounceCount", (i + 1).ToString()) }).ToArray();
        var r = Make(answer: _ => Answer("Lots.", changes));
        var reply = await r.Desk.Handle(Pm("change everything"));
        Assert.Equal(14, reply.Count);
        Assert.StartsWith("...and ", reply[^1]);
        var more = await r.Desk.Handle(Pm("more"));
        Assert.Equal("16 settings. Reply yes to apply (2 min), or no.", more[^1]);
        Assert.Equal(["Nothing more to show."], await r.Desk.Handle(Pm("more")));
    }

    [Fact]
    public async Task Log_lists_changes_and_undos()
    {
        var r = Make();
        await r.Desk.Handle(Pm("make bombs bounce twice"));
        await r.Desk.Handle(Pm("yes"));
        await r.Desk.Handle(Pm("undo"));
        var log = await r.Desk.Handle(Pm("log", "Guest1", mayChange: false));
        Assert.Equal(2, log.Count);
        Assert.EndsWith("Nova: BombBounceCount 0->2 on 8 ships (undone)", log[0]);
        Assert.EndsWith("Nova (undo): BombBounceCount 2->0 on 8 ships", log[1]);
    }

    [Fact]
    public void Greets_people_who_may_change_settings_once_a_day()
    {
        var r = Make();
        Assert.Null(r.Desk.Greeting("Guest1", "skyrace", mayChange: false));
        Assert.StartsWith("Hi Nova,", r.Desk.Greeting("Nova", "skyrace", mayChange: true));
        Assert.Null(r.Desk.Greeting("Nova", "skyrace", mayChange: true));
        r.Clock.Now = T0.AddDays(1);
        Assert.NotNull(r.Desk.Greeting("Nova", "skyrace", mayChange: true));
    }

    [Fact]
    public async Task Help_shows_requests_left_and_no_money()
    {
        var r = Make();
        await r.Desk.Handle(Pm("make bombs bounce twice"));
        var help = await r.Desk.Handle(Pm("help"));
        Assert.Contains("I'm on here. You can ask 19 more this hour and 59 more today.", help);
        Assert.DoesNotContain(help, l => l.Contains('$'));
    }

    [Fact]
    public async Task Rights_are_checked_again_right_before_the_write()
    {
        var r = Make();
        await r.Desk.Handle(Pm("make bombs bounce twice"));
        Assert.Equal([AssistantDesk.NoLongerAllowed], await r.Desk.Handle(Pm("yes", still: () => false)));
        Assert.Empty(r.Host.Applied);

        await r.Desk.Handle(Pm("make bombs bounce twice"));
        await r.Desk.Handle(Pm("yes", still: () => true));
        Assert.Single(r.Host.Applied);
        Assert.Equal([AssistantDesk.NoLongerAllowed], await r.Desk.Handle(Pm("undo", still: () => false)));
        Assert.Single(r.Host.Applied);
        Assert.Equal("2", r.Host.Values["Warbird:BombBounceCount"]);
    }

    [Fact]
    public async Task The_desk_strips_names_itself_before_keeping_or_sending_them()
    {
        var r = Make();
        r.Host.Names = ["Bystander"];
        await r.Desk.Handle(Pm("slow Bystander's bombs, Assistant, for Nova"));
        // what the desk keeps for follow-ups and hands to the service: already scrubbed here
        var turn = Assert.Single(r.Desk.State.History("Nova", "skyrace"));
        Assert.Equal("slow [pilot]'s bombs, [pilot], for [pilot]", turn.Request);
    }

    [Fact]
    public async Task Help_says_who_may_undo()
    {
        var r = Make();
        Assert.Contains("Anyone who may change this arena's settings can undo the last assistant change here, whoever asked for it.",
            await r.Desk.Handle(Pm("help")));
    }

    [Fact]
    public async Task A_setting_with_no_value_is_left_out_and_never_pending()
    {
        var r = Make(answer: _ => Answer("Greeting set.", ("Misc", "GreetMessage", "Welcome")));
        var reply = await r.Desk.Handle(Pm("greet people"));
        Assert.Contains("  Left out Misc:GreetMessage: has no value in this arena yet, so I couldn't put it back later. Set it once by hand: ?arenaset Misc:GreetMessage Welcome", reply);
        Assert.Equal(["Nothing is waiting for a yes. Ask me for a change first."], await r.Desk.Handle(Pm("yes")));
        Assert.Empty(r.Host.Applied);
    }

    [Fact]
    public async Task Undo_of_a_set_holding_a_setting_with_no_value_says_so_and_writes_nothing_for_it()
    {
        // a set written before the no-value rule: the setting can't be put back (no key removal)
        var r = Make();
        r.Host.Values["Misc:GreetMessage"] = "Welcome";
        new UndoStore(r.Host.UndoPath("skyrace")!).Add(new UndoSet("old", T0, "Nova", UndoSet.Apply,
            [new UndoChange("Misc", "GreetMessage", null, "Welcome")]));
        Assert.Equal(["I can't put back Misc:GreetMessage: it had no value before, and settings can't be removed. Set it by hand with ?arenaset."],
            await r.Desk.Handle(Pm("undo")));
        Assert.Empty(r.Host.Applied);
        Assert.Equal("Welcome", r.Host.Values["Misc:GreetMessage"]);
    }
}
