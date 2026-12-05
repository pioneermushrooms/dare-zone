using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Tests;

// Public scripts P1 (ADR 6, #47): only a published, hash-pinned copy runs in a public arena; the owner's switch, the staff lock, the
// zone-wide PublicScripts switch and the ranked-arena rule stop it; publish records one hash per script; a private arena keeps its
// script when it goes public only if it was published.
public sealed class PublicScriptsTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-publicscripts-{Guid.NewGuid():N}.db");
    private DateTimeOffset _now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private readonly ArenaStore _s;

    public PublicScriptsTests() => _s = new ArenaStore(_db, () => _now);

    public void Dispose()
    {
        _s.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm" })
            try { File.Delete(f); } catch { }
    }

    private const string Text = "on('pilot.entered', function(e) message(e.pilot, 'hi') end)\n";
    private static readonly string Hash = ScriptHash.Of(Text);

    private static PublicRunFacts Facts(string? published = "h", string file = "h", bool on = true, string? staffLock = null,
        bool zoneOn = true, bool ranked = false) => new(published, file, on, staffLock, zoneOn, ranked);

    // ---- the run rule ----------------------------------------------------------------------------------------

    [Fact]
    public void A_published_script_with_its_exact_text_runs() =>
        Assert.Equal(ScriptBlock.None, ScriptRules.PublicRun(Facts()));

    [Fact]
    public void A_script_that_was_never_published_does_not_run() =>
        Assert.Equal(ScriptBlock.NotPublished, ScriptRules.PublicRun(Facts(published: null)));

    [Fact]
    public void A_file_changed_after_publishing_does_not_run() =>
        Assert.Equal(ScriptBlock.Changed, ScriptRules.PublicRun(Facts(published: "h", file: "other")));

    [Fact]
    public void The_owner_switch_off_stops_it() =>
        Assert.Equal(ScriptBlock.SwitchedOff, ScriptRules.PublicRun(Facts(on: false)));

    [Fact]
    public void A_staff_lock_stops_it_even_with_the_switch_on() =>
        Assert.Equal(ScriptBlock.StaffLocked, ScriptRules.PublicRun(Facts(on: true, staffLock: "Mod")));

    [Fact]
    public void The_zone_switch_off_stops_it() =>
        Assert.Equal(ScriptBlock.ZoneOff, ScriptRules.PublicRun(Facts(zoneOn: false)));

    [Fact]
    public void A_ranked_arena_runs_no_script() =>
        Assert.Equal(ScriptBlock.Ranked, ScriptRules.PublicRun(Facts(ranked: true)));

    [Fact]
    public void The_zone_switch_wins_over_everything_else() =>
        Assert.Equal(ScriptBlock.ZoneOff, ScriptRules.PublicRun(Facts(published: null, on: false, staffLock: "Mod", zoneOn: false, ranked: true)));

    [Fact]
    public void Hash_compare_ignores_case() =>
        Assert.Equal(ScriptBlock.None, ScriptRules.PublicRun(Facts(published: Hash.ToUpperInvariant(), file: Hash)));

    [Theory]
    [InlineData(ScriptBlock.NotPublished, "isn't published")]
    [InlineData(ScriptBlock.Changed, "changed since it was published")]
    [InlineData(ScriptBlock.SwitchedOff, "switched off")]
    [InlineData(ScriptBlock.StaffLocked, "staff")]
    [InlineData(ScriptBlock.ZoneOff, "PublicScripts")]
    [InlineData(ScriptBlock.Ranked, "ranked")]
    public void Every_block_has_a_reason_for_the_owner(ScriptBlock block, string contains) =>
        Assert.Contains(contains, ScriptRules.BlockText(block, "game"));

    [Fact]
    public void The_hash_is_sha256_of_the_utf8_text()
    {
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", ScriptHash.Of(""));
        Assert.Equal(64, Hash.Length);
        Assert.NotEqual(Hash, ScriptHash.Of(Text + " "));
    }

    // ---- the zone switch ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(false, null, false)]
    [InlineData(true, false, false)]   // staff turned it off while the zone runs
    [InlineData(false, true, true)]    // staff turned it on although the config says off
    public void The_staff_switch_overrides_the_config(bool config, bool? staff, bool expected) =>
        Assert.Equal(expected, ScriptRules.PublicScriptsOn(config, staff));

    [Fact]
    public void The_staff_switch_is_kept_across_restarts()
    {
        Assert.Null(_s.PublicScriptsSwitch());
        _s.SetPublicScriptsSwitch(false, "Mod");
        Assert.False(_s.PublicScriptsSwitch());
        _s.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var again = new ArenaStore(_db, () => _now);
        Assert.False(again.PublicScriptsSwitch());
        again.SetPublicScriptsSwitch(null, "Mod");
        Assert.Null(again.PublicScriptsSwitch());
    }

    // ---- publishing ------------------------------------------------------------------------------------------------

    private static ScriptPublishItem Item(string name = "game", string? compileError = null, bool on = true, string? staffLock = null) =>
        new(name, ScriptRules.FileOf(name), Text, compileError, on, staffLock);

    [Fact]
    public void Publish_records_a_hash_for_a_script_that_passes_the_check()
    {
        var plan = ScriptRules.PlanPublish([Item()], livePublished: []);
        Assert.Equal([("game", Hash)], plan.Record);
        Assert.Empty(plan.KeepLive);
        Assert.Empty(plan.Remove);
        Assert.Empty(plan.Refused);
    }

    [Fact]
    public void A_script_that_does_not_compile_is_not_published_and_the_live_copy_stays()
    {
        var plan = ScriptRules.PlanPublish([Item(compileError: "game.lua line 1: unexpected symbol")], livePublished: ["game"]);
        Assert.Empty(plan.Record);
        Assert.Equal(["game.lua"], plan.KeepLive);
        Assert.Empty(plan.Remove);
        Assert.Contains(plan.Refused, r => r.Contains("game") && r.Contains("line 1"));
    }

    [Fact]
    public void A_script_switched_off_in_the_draft_is_not_published()
    {
        var plan = ScriptRules.PlanPublish([Item(on: false)], livePublished: []);
        Assert.Empty(plan.Record);
        Assert.Equal(["game.lua"], plan.KeepLive);
        Assert.Contains(plan.Refused, r => r.Contains("switched off"));
    }

    [Fact]
    public void A_staff_locked_script_is_not_published()
    {
        var plan = ScriptRules.PlanPublish([Item(on: false, staffLock: "Mod")], livePublished: []);
        Assert.Empty(plan.Record);
        Assert.Contains(plan.Refused, r => r.Contains("staff"));
    }

    [Fact]
    public void A_draft_without_the_script_removes_the_live_one()
    {
        var plan = ScriptRules.PlanPublish([], livePublished: ["game"]);
        Assert.Empty(plan.Record);
        Assert.Equal(["game"], plan.Remove);
        Assert.Empty(plan.KeepLive);
    }

    [Fact]
    public void Each_script_is_checked_on_its_own()
    {
        var plan = ScriptRules.PlanPublish([Item("game"), Item("ladder", compileError: "ladder.lua line 3: oops")], livePublished: ["ladder", "old"]);
        Assert.Equal([("game", Hash)], plan.Record);
        Assert.Equal([ScriptRules.FileOf("ladder")], plan.KeepLive);
        Assert.Equal(["old"], plan.Remove);
        Assert.Single(plan.Refused);
    }

    [Fact]
    public void The_store_records_arena_script_hash_who_and_when()
    {
        _s.SetPublishedScript("sky", "game", Hash, "Ann");
        var rec = _s.PublishedScript("SKY", "game");
        Assert.NotNull(rec);
        Assert.Equal(("sky", "game", Hash, "Ann", _now), (rec!.Arena, rec.Script, rec.Sha256, rec.By, rec.At));
        Assert.Null(_s.PublishedScript("#sky", "game"));   // the draft has no record of its own
        Assert.Equal(["game"], _s.PublishedScripts("sky").Select(r => r.Script));

        _now = _now.AddHours(1);
        _s.SetPublishedScript("sky", "game", "abc", "Bob");
        Assert.Equal(("abc", "Bob", _now), (_s.PublishedScript("sky", "game")!.Sha256, _s.PublishedScript("sky", "game")!.By, _s.PublishedScript("sky", "game")!.At));

        _s.RemovePublishedScript("sky", "game");
        Assert.Null(_s.PublishedScript("sky", "game"));
    }

    [Fact]
    public void Removing_a_published_script_keeps_its_saved_data()
    {
        _s.SaveScriptData("sky", null, null, "{\"season\":3}");
        _s.SetPublishedScript("sky", "game", Hash, "Ann");
        _s.RemovePublishedScript("sky", "game");
        Assert.Equal("{\"season\":3}", _s.ScriptData("sky", null));
    }

    // ---- private -> public ---------------------------------------------------------------------------------------

    [Fact]
    public void A_private_arena_runs_any_text_but_keeps_it_in_public_only_when_published()
    {
        // private: the publish record doesn't matter
        Assert.True(ScriptRules.Decide(ArenaKind.Private, Facts(published: null)).Runs);
        // made public without a published copy: it stops
        Assert.Equal(ScriptBlock.NotPublished, ScriptRules.Decide(ArenaKind.Public, Facts(published: null)).Block);
        // made public after publishing that exact text: it keeps running
        Assert.True(ScriptRules.Decide(ArenaKind.Public, Facts(published: Hash, file: Hash)).Runs);
        // edited after publishing while private, then made public: it stops
        Assert.Equal(ScriptBlock.Changed, ScriptRules.Decide(ArenaKind.Public, Facts(published: Hash, file: ScriptHash.Of("x"))).Block);
    }

    [Fact]
    public void Drafts_and_private_arenas_ignore_the_zone_switch_and_the_ranked_rule()
    {
        Assert.True(ScriptRules.Decide(ArenaKind.Draft, Facts(published: null, zoneOn: false, ranked: true)).Runs);
        Assert.True(ScriptRules.Decide(ArenaKind.Private, Facts(published: null, zoneOn: false, ranked: true)).Runs);
        Assert.False(ScriptRules.Decide(ArenaKind.None, Facts()).Runs);
    }

    [Theory]
    [InlineData(true, true, false, ArenaKind.Draft)]
    [InlineData(true, false, false, ArenaKind.None)]     // "#anything" nobody owns
    [InlineData(false, false, true, ArenaKind.Private)]
    [InlineData(false, false, false, ArenaKind.Public)]
    public void Kind_of_arena(bool isDraft, bool draftKnown, bool isPrivate, ArenaKind expected) =>
        Assert.Equal(expected, ScriptRules.KindOf(isDraft, draftKnown, isPrivate));

    // ---- the ranked rule (one helper with match ratings) ------------------------------------------------------------

    private static readonly Dictionary<string, string> Queues = new(StringComparer.OrdinalIgnoreCase) { ["2v2pub"] = "2v2" };
    private static string? NotRanked(string _) => null;

    [Fact]
    public void An_arena_staff_ranked_is_ranked() =>
        Assert.True(RankedArenas.IsRanked("sky", a => a == "sky" ? "4v4" : null, Queues));

    [Fact]
    public void An_arena_nobody_ranked_is_not() =>
        Assert.False(RankedArenas.IsRanked("sky", NotRanked, Queues));

    [Fact]
    public void A_queue_arena_is_ranked_by_its_queue_like_match_ratings()
    {
        Assert.True(RankedArenas.IsRanked("2v2pub3", NotRanked, Queues));
        Assert.Equal("2v2", RankedArenas.Playlist("2v2pub3", NotRanked, typePlaylist: null, Queues));
    }

    [Fact]
    public void Ranked_looks_up_the_base_name_like_match_ratings()
    {
        string? Stored(string a) => a == "sky" ? "4v4" : null;
        Assert.True(RankedArenas.IsRanked("sky2", Stored, null));
        Assert.Equal("4v4", RankedArenas.Playlist("sky2", Stored, typePlaylist: "1v1", null)); // staff's row wins over the game type
        Assert.Equal("1v1", RankedArenas.Playlist("duel", NotRanked, typePlaylist: "1v1", null));     // then the match's game type
        Assert.Equal("123", RankedArenas.BaseName("123"));
        Assert.Equal("2v2pub", RankedArenas.BaseName("2v2pub10"));
    }

    [Fact]
    public void With_no_store_to_ask_an_arena_counts_as_ranked() =>
        Assert.True(RankedArenas.IsRanked("sky", stored: null, Queues));

    [Fact]
    public void A_store_that_fails_counts_as_ranked() =>
        Assert.True(RankedArenas.IsRanked("sky", _ => throw new InvalidOperationException("db locked"), Queues));

    [Fact]
    public void The_ranked_store_rows_are_read_by_base_name()
    {
        var accountsDb = Path.Combine(Path.GetTempPath(), $"dare-publicscripts-acc-{Guid.NewGuid():N}.db");
        try
        {
            using var accounts = new AccountStore(accountsDb, () => _now);
            Assert.True(accounts.SetRankedArena("sky", "4v4", "Mod").Ok);
            Assert.True(RankedArenas.IsRanked("sky1", accounts.RankedPlaylist, null));
            Assert.False(RankedArenas.IsRanked("other", accounts.RankedPlaylist, null));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var f in new[] { accountsDb, accountsDb + "-wal", accountsDb + "-shm" })
                try { File.Delete(f); } catch { }
        }
    }

    // ---- a reused name never inherits publish records ----------------------------------------------------------------

    private void Owned(string name = "sky") => Assert.True(_s.Create(name, "staff", "Ann", _ => false, () => null).Ok);

    [Fact]
    public void Discarding_an_arena_clears_its_publish_records_but_keeps_saved_data()
    {
        Owned();
        _s.SetPublishedScript("sky", "game", Hash, "Ann");
        _s.SaveScriptData("sky", null, null, "{\"season\":3}");
        Assert.True(_s.Discard("sky", "Ann").Ok);
        Assert.Null(_s.PublishedScript("sky", "game"));
        Assert.Empty(_s.PublishedScripts("sky"));
        Assert.Equal("{\"season\":3}", _s.ScriptData("sky", null));
    }

    [Fact]
    public void Staff_archiving_clears_the_publish_records()
    {
        Owned();
        _s.SetPublishedScript("sky", "game", Hash, "Ann");
        Assert.True(_s.Archive("sky", "Mod").Ok);
        Assert.Null(_s.PublishedScript("sky", "game"));
    }

    [Fact]
    public void Idle_archiving_clears_the_publish_records()
    {
        Owned();
        _s.SetPublishedScript("sky", "game", Hash, "Ann");
        _now = _now.AddDays(400);
        Assert.Contains("sky", _s.ArchiveIdle(TimeSpan.FromDays(30)));
        Assert.Null(_s.PublishedScript("sky", "game"));
    }

    [Fact]
    public void A_new_arena_with_a_used_name_starts_without_records_but_keeps_what_its_creation_pinned()
    {
        _s.SetPublishedScript("sky", "game", Hash, "Old");   // a stale row left for the name
        Assert.True(_s.Create("sky", "staff", "Ann", _ => false, () =>
        {
            _s.SetPublishedScript("sky", "game", "abc", "Ann");   // what CreateApprovalFolders pins while copying
            return null;
        }).Ok);
        Assert.Equal(("abc", "Ann"), (_s.PublishedScript("sky", "game")!.Sha256, _s.PublishedScript("sky", "game")!.By));

        _s.SetPublishedScript("air", "game", Hash, "Old");
        Assert.True(_s.Create("air", "staff", "Ann", _ => false, () => null).Ok);
        Assert.Null(_s.PublishedScript("air", "game"));
    }

    // ---- command decisions ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("", PublicScriptsVerb.Show)]
    [InlineData(" ON ", PublicScriptsVerb.On)]
    [InlineData("off", PublicScriptsVerb.Off)]
    [InlineData("config", PublicScriptsVerb.Config)]
    [InlineData("maybe", PublicScriptsVerb.Usage)]
    [InlineData("off now", PublicScriptsVerb.Usage)]
    public void Publicscripts_parses_its_verb(string args, PublicScriptsVerb expected) =>
        Assert.Equal(expected, ScriptCommands.ParsePublicScripts(args));

    [Fact]
    public void Publicscripts_sets_the_staff_switch()
    {
        Assert.Equal((true, (bool?)true), ScriptCommands.PublicScriptsChange(PublicScriptsVerb.On));
        Assert.Equal((true, (bool?)false), ScriptCommands.PublicScriptsChange(PublicScriptsVerb.Off));
        Assert.Equal((true, (bool?)null), ScriptCommands.PublicScriptsChange(PublicScriptsVerb.Config));
        Assert.False(ScriptCommands.PublicScriptsChange(PublicScriptsVerb.Show).Changes);
        Assert.False(ScriptCommands.PublicScriptsChange(PublicScriptsVerb.Usage).Changes);
    }

    [Fact]
    public void Publicscripts_says_what_is_in_force()
    {
        Assert.Equal("Scripts in public arenas: ON (config PublicScripts = 1; no staff switch).", ScriptCommands.PublicScriptsStatus(true, null));
        Assert.Equal("Scripts in public arenas: OFF (config PublicScripts = 1; staff switched it off).", ScriptCommands.PublicScriptsStatus(true, false));
        Assert.Equal("Scripts in public arenas: ON (config PublicScripts = 0; staff switched it on).", ScriptCommands.PublicScriptsStatus(false, true));
    }

    [Fact]
    public void Script_publish_pins_a_private_arenas_script()
    {
        var (plan, message) = ScriptCommands.PrivatePublish("sky", isPrivate: true, Item());
        Assert.NotNull(plan);
        Assert.Equal([("game", Hash)], plan!.Record);
        Assert.Contains("keeps running when sky is made public", message);
    }

    [Fact]
    public void Script_publish_refuses_drafts_public_arenas_no_file_and_a_failing_check()
    {
        Assert.Contains("?publish", ScriptCommands.PrivatePublish("#sky", isPrivate: false, Item()).Message);
        Assert.Null(ScriptCommands.PrivatePublish("#sky", isPrivate: false, Item()).Plan);
        Assert.Contains("This arena is public", ScriptCommands.PrivatePublish("sky", isPrivate: false, Item()).Message);
        Assert.Contains("no game.lua", ScriptCommands.PrivatePublish("sky", isPrivate: true, null).Message);
        var bad = ScriptCommands.PrivatePublish("sky", isPrivate: true, Item(compileError: "game.lua line 2: oops"));
        Assert.Null(bad.Plan);
        Assert.Equal("Script game was not published: it doesn't compile: game.lua line 2: oops.", bad.Message);
        Assert.Contains("switched off", ScriptCommands.PrivatePublish("sky", isPrivate: true, Item(on: false)).Message);
        Assert.Contains("staff", ScriptCommands.PrivatePublish("sky", isPrivate: true, Item(staffLock: "Mod")).Message);
    }

    private static ScriptTarget Staff(string raw, bool draft, bool arena, bool priv) =>
        ScriptCommands.ResolveForStaff(raw, _ => draft, _ => arena, _ => priv);

    [Fact]
    public void Staff_naming_a_public_arena_mean_the_live_arena_even_with_a_draft() =>
        Assert.Equal(new ScriptTarget("sky", ScriptProblem.None), Staff("sky", draft: true, arena: true, priv: false));

    [Fact]
    public void Staff_naming_the_draft_mean_the_draft() =>
        Assert.Equal("#sky", Staff("#sky", draft: true, arena: true, priv: false).Name);

    [Fact]
    public void Staff_naming_a_private_arena_resolve_as_owners_do()
    {
        Assert.Equal("#sky", Staff("sky", draft: true, arena: true, priv: true).Name);   // its draft first, as before
        Assert.Equal("sky", Staff("sky", draft: false, arena: true, priv: true).Name);
    }

    [Fact]
    public void Staff_naming_nothing_get_the_problem()
    {
        Assert.Equal(ScriptProblem.Unknown, Staff("nosuch", draft: false, arena: false, priv: false).Problem);
        Assert.Equal(ScriptProblem.Invalid, Staff("../x", draft: false, arena: false, priv: false).Problem);
        Assert.Equal(ScriptProblem.Invalid, ScriptCommands.ResolveForStaff(null, _ => true, _ => true, _ => false).Problem);
    }
}
