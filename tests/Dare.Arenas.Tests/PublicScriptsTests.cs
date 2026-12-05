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
}
