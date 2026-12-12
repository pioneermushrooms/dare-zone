using Dare.Arenas.Core;
using Dare.Arenas.Core.Assistant;

namespace Dare.Arenas.Tests.Assistant;

public class NameScrubTests
{
    [Fact]
    public void Replaces_whole_names_case_ignored()
    {
        Assert.Equal("make [pilot]'s ship faster", NameScrub.Scrub("make Nova's ship faster", ["Nova"]));
        Assert.Equal("ask [pilot] and [pilot]", NameScrub.Scrub("ask NOVA and nova", ["Nova"]));
    }

    [Fact]
    public void Leaves_words_that_only_contain_a_name()
    {
        Assert.Equal("novas are bright", NameScrub.Scrub("novas are bright", ["Nova"]));
        Assert.Equal("supernova", NameScrub.Scrub("supernova", ["Nova"]));
    }

    [Fact]
    public void Longest_name_first_and_names_with_symbols()
    {
        Assert.Equal("[pilot] flies", NameScrub.Scrub("Red Baron flies", ["Red", "Red Baron"]));
        Assert.Equal("hi [pilot]", NameScrub.Scrub("hi A.B+", ["A.B+"]));
        Assert.Equal("no names", NameScrub.Scrub("no names", ["", null]));
    }
}

public class PmWordsTests
{
    [Theory]
    [InlineData("yes", PmWord.Yes)]
    [InlineData(" Y ", PmWord.Yes)]
    [InlineData("APPLY", PmWord.Yes)]
    [InlineData("no", PmWord.No)]
    [InlineData("n", PmWord.No)]
    [InlineData("Cancel", PmWord.No)]
    [InlineData("undo", PmWord.Undo)]
    [InlineData("more", PmWord.More)]
    [InlineData("log", PmWord.Log)]
    [InlineData("help", PmWord.Help)]
    [InlineData("yes please make it faster", PmWord.Request)]
    [InlineData("a bit less", PmWord.Request)]
    public void Whole_message_words(string text, PmWord word) => Assert.Equal(word, PmWords.Parse(text));
}

public class AssistantPresenceTests
{
    [Fact]
    public void An_arena_holding_only_the_bot_is_empty()
    {
        Assert.True(AssistantPresence.IsEmpty([(IsFake: true, IsBot: false)]));
        Assert.True(AssistantPresence.IsEmpty([(true, false), (false, true)])); // the bot and a zone bot
        Assert.True(AssistantPresence.IsEmpty([]));
        Assert.False(AssistantPresence.IsEmpty([(true, false), (false, false)]));
    }
}

public class AssistantChatStateTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Six_messages_a_minute_then_one_slow_down_then_silence()
    {
        var clock = new TestClock(T0);
        var s = new AssistantChatState(clock.Get);
        for (var i = 0; i < 6; i++) Assert.Equal(PmGate.Ok, s.TakePm("Nova"));
        Assert.Equal(PmGate.SlowDown, s.TakePm("nova"));
        Assert.Equal(PmGate.Ignore, s.TakePm("Nova"));
        Assert.Equal(PmGate.Ok, s.TakePm("Other")); // per sender
        clock.Now = T0.AddSeconds(61);
        Assert.Equal(PmGate.Ok, s.TakePm("Nova"));
    }

    [Fact]
    public void One_request_in_flight_per_sender()
    {
        var s = new AssistantChatState(() => T0);
        Assert.True(s.TryBegin("Nova"));
        Assert.False(s.TryBegin("NOVA"));
        Assert.True(s.TryBegin("Other"));
        s.End("Nova");
        Assert.True(s.TryBegin("Nova"));
    }

    [Fact]
    public void Thirty_requests_an_hour_per_arena()
    {
        var clock = new TestClock(T0);
        var s = new AssistantChatState(clock.Get);
        for (var i = 0; i < 30; i++) Assert.True(s.TryArenaRequest("skyrace"));
        Assert.False(s.TryArenaRequest("SkyRace"));
        Assert.True(s.TryArenaRequest("other"));
        clock.Now = T0.AddHours(1).AddSeconds(1);
        Assert.True(s.TryArenaRequest("skyrace"));
    }

    [Fact]
    public void Non_owner_reply_every_ten_minutes_and_greeting_daily()
    {
        var clock = new TestClock(T0);
        var s = new AssistantChatState(clock.Get);
        Assert.True(s.NonOwnerReplyDue("Guest", "skyrace"));
        Assert.False(s.NonOwnerReplyDue("Guest", "skyrace"));
        Assert.True(s.GreetingDue("Nova", "skyrace"));
        Assert.False(s.GreetingDue("Nova", "skyrace"));
        clock.Now = T0.AddMinutes(10);
        Assert.True(s.NonOwnerReplyDue("Guest", "skyrace"));
        Assert.False(s.GreetingDue("Nova", "skyrace"));
        clock.Now = T0.AddDays(1);
        Assert.True(s.GreetingDue("Nova", "skyrace"));
    }

    [Fact]
    public void History_keeps_six_turns_for_ten_minutes()
    {
        var clock = new TestClock(T0);
        var s = new AssistantChatState(clock.Get);
        for (var i = 0; i < 8; i++) s.AddTurn("Nova", "skyrace", new AssistantTurn($"r{i}", $"a{i}"));
        var h = s.History("nova", "SKYRACE");
        Assert.Equal(6, h.Count);
        Assert.Equal("r2", h[0].Request);
        Assert.Empty(s.History("Nova", "other"));
        clock.Now = T0.AddMinutes(11);
        Assert.Empty(s.History("Nova", "skyrace"));
    }

    [Fact]
    public void A_proposal_expires_after_two_minutes_and_a_new_one_replaces_it()
    {
        var clock = new TestClock(T0);
        var s = new AssistantChatState(clock.Get);
        AcceptedChange[] one = [new("Misc", "GreetMessage", null, "hi", "", false)];
        Assert.False(s.SetPending("Nova", "skyrace", "first", one));
        Assert.True(s.SetPending("Nova", "skyrace", "second", one));
        Assert.Equal("second", s.Pending("Nova", "skyrace", out _)!.Request);
        clock.Now = T0.AddMinutes(2).AddSeconds(1);
        Assert.Null(s.Pending("Nova", "skyrace", out var expired));
        Assert.True(expired);
        Assert.Null(s.Pending("Nova", "skyrace", out expired));
        Assert.False(expired);
    }
}

public class ProposalTextTests
{
    private static AcceptedChange Ship(string ship, string key, string? old, string value) => new(ship, key, old, value, "", true);

    [Fact]
    public void All_eight_ships_with_the_same_change_are_one_line()
    {
        var changes = AssistantCatalogue.Ships.Select(s => Ship(s, "BombBounceCount", "0", "2")).ToList();
        var line = Assert.Single(ProposalText.Lines(changes));
        Assert.Equal("  BombBounceCount  0 -> 2  (all 8 ships)", line);
        Assert.Equal("BombBounceCount 0->2 on 8 ships",
            ProposalText.Summary(changes.Select(c => new UndoChange(c.Section, c.Key, c.Old, c.New))));
    }

    [Fact]
    public void Some_ships_and_other_sections()
    {
        AcceptedChange[] changes =
        [
            Ship("Warbird", "BombSpeed", "2000", "2400"),
            Ship("Javelin", "BombSpeed", "2000", "2400"),
            Ship("Shark", "BombSpeed", "1800", "2400"),
            new("Flag", "FlaggerOnRadar", "0", "1", "show flaggers", false),
            new("Misc", "GreetMessage", null, "", "", false),
        ];
        var lines = ProposalText.Lines(changes);
        Assert.Contains("  Flag:FlaggerOnRadar  0 -> 1  show flaggers", lines);
        Assert.Contains("  Misc:GreetMessage  (unset) -> (off)", lines);
        Assert.Contains("  BombSpeed  2000 -> 2400  (Warbird, Javelin)", lines);
        Assert.Contains("  Shark:BombSpeed  1800 -> 2400", lines);
    }

    [Fact]
    public void Wraps_long_lines_and_pages_after_fourteen()
    {
        var wrapped = ProposalText.Wrap([new string('x', 150) + " " + new string('y', 150)]);
        Assert.Equal(2, wrapped.Count);
        Assert.All(wrapped, l => Assert.True(l.Length <= ProposalText.LineChars));

        var lines = Enumerable.Range(1, 20).Select(i => $"line {i}").ToList();
        var (now, later) = ProposalText.Page(lines);
        Assert.Equal(14, now.Count);
        Assert.Equal("...and 7 more lines: reply more", now[^1]);
        Assert.Equal(7, later.Count);
        Assert.Equal("line 14", later[0]);
    }

    [Fact]
    public void Summary_is_cut_short()
    {
        var changes = Enumerable.Range(0, 30).Select(i => new UndoChange("Misc", $"Key{i}", "0", "1"));
        var s = ProposalText.Summary(changes);
        Assert.True(s.Length <= 160);
        Assert.EndsWith("...", s);
    }
}

public class UndoStoreTests
{
    private static UndoSet Set(string id, string kind = UndoSet.Apply) =>
        new(id, DateTimeOffset.UnixEpoch, "Nova", kind, [new UndoChange("Misc", "X", "0", "1")]);

    [Fact]
    public void Keeps_the_last_ten_and_finds_the_newest_to_undo()
    {
        var path = AssistantTestData.TempFile();
        var store = new UndoStore(path);
        Assert.Null(store.NewestUndoable());
        for (var i = 0; i < 12; i++) store.Add(Set($"s{i}"));
        Assert.Equal(UndoStore.Keep, store.All().Count);
        Assert.Equal("s2", store.All()[0].Id);
        Assert.Equal("s11", store.NewestUndoable()!.Id);

        store.MarkUndone("s11", Set("u1", UndoSet.UndoKind));
        var reread = new UndoStore(path);
        Assert.Equal("s10", reread.NewestUndoable()!.Id);
        Assert.True(reread.All().Single(s => s.Id == "s11").Undone);
        Assert.Equal(UndoSet.UndoKind, reread.All()[^1].Kind);
    }

    [Fact]
    public void A_broken_file_reads_as_empty()
    {
        var path = AssistantTestData.TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ not json");
        Assert.Empty(new UndoStore(path).All());
    }
}

public class ReservedNameTests
{
    [Fact]
    public void A_reserved_name_is_taken_for_sign_ups_and_guests()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dare-reserve-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = new AccountStore(Path.Combine(dir, "a.db"), () => DateTimeOffset.UtcNow);
        var name = "Helper" + Guid.NewGuid().ToString("N")[..6];
        Assert.False(store.BotNameTaken(name));
        AccountStore.Reserve(name);
        try
        {
            Assert.True(store.BotNameTaken(name.ToUpperInvariant()));
            Assert.True(store.IsBotLogin(name)); // a login under it goes to the bot pass check, which it can't pass
        }
        finally
        {
            AccountStore.Release(name);
        }
        Assert.False(store.BotNameTaken(name));
    }
}

public class AssistantRightsTests
{
    [Fact]
    public void Owners_and_settings_staff_may_ask_co_mods_only_when_allowed()
    {
        Assert.True(AssistantRights.MayAsk(staffWithSettings: false, authenticated: true, role: "owner", coModsMayAsk: false));
        Assert.False(AssistantRights.MayAsk(false, true, "comod", coModsMayAsk: false)); // the default
        Assert.True(AssistantRights.MayAsk(false, true, "comod", coModsMayAsk: true));
        Assert.False(AssistantRights.MayAsk(false, true, null, true));
        Assert.True(AssistantRights.MayAsk(staffWithSettings: true, authenticated: false, role: null, coModsMayAsk: false));
    }

    [Fact]
    public void An_unauthenticated_name_never_passes_even_as_the_owner()
    {
        Assert.False(AssistantRights.MayAsk(false, authenticated: false, role: "owner", coModsMayAsk: true));
        Assert.False(AssistantRights.MayAsk(false, false, "comod", true));
    }
}

public class AssistantWritesTests
{
    [Fact]
    public void Every_old_value_is_read_first_and_one_missing_refuses_the_whole_set()
    {
        SettingWrite[] writes = [new("Warbird", "BombSpeed", "2400"), new("Misc", "GreetMessage", "hi")];
        var (plan, refusal) = AssistantWrites.WithOldValues(writes, (s, k) => k == "BombSpeed" ? "2000" : null);
        Assert.Null(plan);
        Assert.Equal("Nothing changed: Misc:GreetMessage has no value in this arena yet, so I couldn't put it back later. Set it once by hand: ?arenaset Misc:GreetMessage hi", refusal);

        (plan, refusal) = AssistantWrites.WithOldValues(writes, (s, k) => k == "BombSpeed" ? "2000" : "hello");
        Assert.Null(refusal);
        Assert.Equal(["2000", "hello"], plan!.Select(p => p.Old));
    }
}
