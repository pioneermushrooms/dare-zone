using Dare.Arenas.Core.Assistant;

namespace Dare.Arenas.Tests.Assistant;

public class AssistantLedgerTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    private static (AssistantLedger, TestClock, string) Make()
    {
        var path = AssistantTestData.TempFile();
        var clock = new TestClock(Noon);
        return (new AssistantLedger(path, clock.Get), clock, path);
    }

    [Fact]
    public void Caps_default_to_the_delegated_values()
    {
        var c = AssistantCaps.From(_ => null);
        Assert.Equal((2m, 20m, 20, 60, 1), (c.DailyUsd, c.MonthlyUsd, c.PerOwnerPerHour, c.PerOwnerPerDay, c.InFlightPerOwner));
        Assert.False(c.IsOff);
    }

    [Fact]
    public void Caps_are_read_from_settings_and_a_zero_money_cap_turns_it_off()
    {
        var c = AssistantCaps.From(k => k switch { "DailyCapUsd" => "0.5", "PerOwnerPerHour" => "3", "MonthlyCapUsd" => "junk", _ => null });
        Assert.Equal((0.5m, 20m, 3), (c.DailyUsd, c.MonthlyUsd, c.PerOwnerPerHour));
        Assert.True(AssistantCaps.From(k => k == "DailyCapUsd" ? "0" : null).IsOff);
    }

    [Fact]
    public void A_reserve_row_is_written_before_the_call()
    {
        var (ledger, _, path) = Make();
        var (id, refusal) = ledger.TryReserve("Nova", "duel", "small", 0.01m, new AssistantCaps());
        Assert.Equal(CapRefusal.None, refusal);
        var line = Assert.Single(File.ReadAllLines(path));
        Assert.Contains("\"kind\":\"reserve\"", line);
        Assert.Contains(id!, line);
        Assert.Contains("\"owner\":\"nova\"", line);
    }

    [Fact]
    public void One_call_in_flight_per_owner()
    {
        var (ledger, _, _) = Make();
        var caps = new AssistantCaps();
        var (id, _) = ledger.TryReserve("Nova", "a", "m", 0.01m, caps);
        Assert.Equal(CapRefusal.OwnerBusy, ledger.TryReserve("nova", "a", "m", 0.01m, caps).Refusal);
        Assert.Equal(CapRefusal.None, ledger.TryReserve("Comet", "b", "m", 0.01m, caps).Refusal);
        Assert.Equal(CapRefusal.ZoneBusy, ledger.TryReserve("Orbit", "c", "m", 0.01m, caps).Refusal);
        ledger.Finish(id!, "Nova", 10, 10, 0.001m);
        Assert.Equal(CapRefusal.None, ledger.TryReserve("Nova", "a", "m", 0.01m, caps).Refusal);
    }

    [Fact]
    public void Per_owner_hourly_and_daily_limits()
    {
        var (ledger, clock, _) = Make();
        var caps = new AssistantCaps { PerOwnerPerHour = 2, PerOwnerPerDay = 3 };
        void Call() { var (id, r) = ledger.TryReserve("Nova", "a", "m", 0.001m, caps); Assert.Equal(CapRefusal.None, r); ledger.Finish(id!, "Nova", 1, 1, 0.0001m); }
        Call();
        Call();
        Assert.Equal(CapRefusal.OwnerHourly, ledger.TryReserve("Nova", "a", "m", 0.001m, caps).Refusal);
        clock.Now = Noon.AddHours(1).AddMinutes(1);
        Call();
        Assert.Equal(CapRefusal.OwnerDaily, ledger.TryReserve("Nova", "a", "m", 0.001m, caps).Refusal);
        clock.Now = Noon.AddDays(1);
        Assert.Equal(CapRefusal.None, ledger.TryReserve("Nova", "a", "m", 0.001m, caps).Refusal);
    }

    [Fact]
    public void Zone_daily_and_monthly_money_caps()
    {
        var (ledger, clock, _) = Make();
        var caps = new AssistantCaps { DailyUsd = 0.10m, MonthlyUsd = 0.15m, PerOwnerPerDay = 100, PerOwnerPerHour = 100 };
        var (id, _) = ledger.TryReserve("Nova", "a", "m", 0.08m, caps);
        ledger.Finish(id!, "Nova", 1, 1, 0.08m);
        Assert.Equal(CapRefusal.ZoneDaily, ledger.TryReserve("Nova", "a", "m", 0.05m, caps).Refusal);
        clock.Now = Noon.AddDays(1);
        Assert.Equal(CapRefusal.ZoneMonthly, ledger.TryReserve("Nova", "a", "m", 0.08m, caps).Refusal);
        clock.Now = new DateTimeOffset(2027, 1, 1, 0, 0, 1, TimeSpan.Zero);
        Assert.Equal(CapRefusal.None, ledger.TryReserve("Nova", "a", "m", 0.08m, caps).Refusal);
    }

    [Fact]
    public void A_call_with_no_usage_counts_at_its_worst_case_and_usage_replaces_it()
    {
        var (ledger, _, _) = Make();
        var caps = new AssistantCaps();
        var (a, _) = ledger.TryReserve("Nova", "x", "m", 0.02m, caps);
        ledger.Finish(a!, "Nova", null, null, null);
        var (b, _) = ledger.TryReserve("Nova", "x", "m", 0.02m, caps);
        ledger.Finish(b!, "Nova", 1000, 100, 0.0006m);
        Assert.Equal(0.0206m, ledger.Spent().Day);
    }

    [Fact]
    public void A_restart_keeps_the_totals()
    {
        var (ledger, clock, path) = Make();
        var caps = new AssistantCaps();
        var (id, _) = ledger.TryReserve("Nova", "x", "m", 0.02m, caps);
        ledger.Finish(id!, "Nova", 10, 10, 0.01m);
        var again = new AssistantLedger(path, clock.Get);
        Assert.Equal(0.01m, again.Spent().Day);
        Assert.Equal((1, 1), again.Requests("NOVA"));
    }

    [Fact]
    public void A_torn_tail_is_repaired_and_counted()
    {
        var path = AssistantTestData.TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{\"t\":1,\"kind\":\"res");
        var clock = new TestClock(Noon);
        var ledger = new AssistantLedger(path, clock.Get);
        Assert.Equal(AssistantLedger.TornLineUsd, ledger.Spent().Day);
        ledger.TryReserve("Nova", "x", "m", 0.01m, new AssistantCaps());
        var lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("{\"t\":", lines[1]);
        Assert.Contains("\"kind\":\"reserve\"", lines[1]);
        Assert.Equal(AssistantLedger.TornLineUsd + 0.01m, new AssistantLedger(path, clock.Get).Spent().Day);
    }

    [Fact]
    public void Worst_case_counts_the_prompt_and_a_full_answer()
    {
        var caps = new AssistantCaps { InputUsdPerMTok = 1m, OutputUsdPerMTok = 2m, MaxOutputTokens = 500 };
        Assert.Equal((1000m * 1m + 500m * 2m) / 1_000_000m, caps.WorstCaseUsd(3000));
    }

    [Fact]
    public void Prices_follow_the_model_or_the_assistant_is_off()
    {
        var mini = AssistantCaps.From(_ => null, "gpt-4.1-mini");
        Assert.Equal((0.40m, 1.60m), (mini.InputUsdPerMTok, mini.OutputUsdPerMTok));
        Assert.False(mini.IsOff);
        var nano = AssistantCaps.From(_ => null, "GPT-4.1-NANO");
        Assert.Equal((0.10m, 0.40m), (nano.InputUsdPerMTok, nano.OutputUsdPerMTok));

        var unknown = AssistantCaps.From(_ => null, "some-big-model");
        Assert.False(unknown.PricesKnown);
        Assert.True(unknown.IsOff);
        Assert.True(AssistantCaps.From(k => k == "InputUsdPerMTok" ? "5" : null, "some-big-model").IsOff); // both are needed

        var set = AssistantCaps.From(k => k switch { "InputUsdPerMTok" => "5", "OutputUsdPerMTok" => "15", _ => null }, "some-big-model");
        Assert.False(set.IsOff);
        Assert.Equal((5m, 15m), (set.InputUsdPerMTok, set.OutputUsdPerMTok));
    }
}
