using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Tests;

// Where a script runs (drafts and private arenas; public ones only as published: PublicScriptsTests), which arena a script request means, and the wipe confirmation.
public sealed class ScriptRulesTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-scriptrules-{Guid.NewGuid():N}.db");
    private readonly ArenaStore _s;

    public ScriptRulesTests() => _s = new ArenaStore(_db, () => new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        _s.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm" })
            try { File.Delete(f); } catch { }
    }

    private static ScriptTarget Resolve(string? raw, bool draft, bool arena, bool priv) =>
        ScriptRules.Resolve(raw, d => draft, a => arena, a => priv);

    [Fact]
    public void a_draft_wins_over_the_arena_of_the_same_name()
    {
        Assert.Equal("#foo", Resolve("foo", draft: true, arena: true, priv: true).Name);
        Assert.Equal("#foo", Resolve("#foo", draft: true, arena: false, priv: false).Name);
    }

    [Fact]
    public void a_private_arena_is_its_own_target()
    {
        var t = Resolve("Foo", draft: false, arena: true, priv: true);
        Assert.Equal("Foo", t.Name);
        Assert.Equal(ScriptProblem.None, t.Problem);
    }

    [Fact]
    public void a_public_arena_is_refused_with_the_reason()
    {
        var t = Resolve("foo", draft: false, arena: true, priv: false);
        Assert.Null(t.Name);
        Assert.Equal(ScriptProblem.Public, t.Problem);
        Assert.Equal("A public arena's script can't be changed here: it runs only as published. Change it in the arena's draft and ?publish, or make the arena private to edit it.", ScriptRules.PublicRefusal);
    }

    [Fact]
    public void a_public_arena_can_be_read_but_only_read()
    {
        var t = ScriptRules.Resolve("foo", d => false, a => true, a => false, forRead: true);
        Assert.Equal("foo", t.Name);
        Assert.Equal(ScriptProblem.None, t.Problem);
        Assert.True(t.ReadOnly);
        // a draft or a private arena is never read-only, read or not
        Assert.False(ScriptRules.Resolve("foo", d => true, a => true, a => false, forRead: true).ReadOnly);
        Assert.False(ScriptRules.Resolve("foo", d => false, a => true, a => true, forRead: true).ReadOnly);
        // an arena the player has no role in stays unknown
        Assert.Equal(ScriptProblem.Unknown, ScriptRules.Resolve("foo", d => false, a => false, a => false, forRead: true).Problem);
        Assert.Equal(ScriptProblem.Unknown, ScriptRules.Resolve("#foo", d => false, a => true, a => false, forRead: true).Problem);
    }

    [Theory]
    [InlineData(ScriptAction.Read)]
    [InlineData(ScriptAction.Switch)]
    [InlineData(ScriptAction.Wipe)]
    public void only_saving_is_refused_in_a_public_arena(ScriptAction action)
    {
        var refused = ScriptRules.ResolveFor(ScriptAction.Save, "foo", d => false, a => true, a => false);
        Assert.Null(refused.Name);
        Assert.Equal(ScriptProblem.Public, refused.Problem);
        var seen = ScriptRules.ResolveFor(action, "foo", d => false, a => true, a => false);
        Assert.Equal(("foo", true), (seen.Name, seen.ReadOnly));
        // a private arena is writable for every action, never read-only
        Assert.Equal(("foo", false), (ScriptRules.ResolveFor(action, "foo", d => false, a => true, a => true).Name,
            ScriptRules.ResolveFor(action, "foo", d => false, a => true, a => true).ReadOnly));
    }

    [Fact]
    public void switching_on_in_public_pins_the_owners_copy_and_a_published_one_just_runs()
    {
        var text = "on('x', function() end)";
        Assert.Equal((false, (string?)null), ScriptRules.PublicSwitchOn("comod", ScriptHash.Of(text), text, null)); // published: just on
        Assert.Equal((true, (string?)null), ScriptRules.PublicSwitchOn("owner", null, text, null));                 // the owner's On publishes
        Assert.Equal((true, (string?)null), ScriptRules.PublicSwitchOn("owner", ScriptHash.Of("old"), text, null)); // changed: pinned again
        Assert.Contains("owner", ScriptRules.PublicSwitchOn("comod", null, text, null).Problem);
        Assert.Contains("doesn't compile", ScriptRules.PublicSwitchOn("owner", null, text, "game.lua line 1: x").Problem);
        Assert.NotNull(ScriptRules.PublicSwitchOn("owner", null, null, null).Problem);
        // the compile check runs only for a real pin
        Assert.False(ScriptRules.PublicSwitchNeedsCheck("owner", ScriptHash.Of(text), text)); // already published
        Assert.False(ScriptRules.PublicSwitchNeedsCheck("comod", null, text));                // refused anyway
        Assert.False(ScriptRules.PublicSwitchNeedsCheck("owner", null, null));                // unreadable
        Assert.True(ScriptRules.PublicSwitchNeedsCheck("owner", null, text));
        Assert.True(ScriptRules.PublicSwitchNeedsCheck("owner", ScriptHash.Of("old"), text));
    }

    [Fact]
    public void a_hash_name_means_the_draft_only_and_unknown_names_are_unknown()
    {
        Assert.Equal(ScriptProblem.Unknown, Resolve("#foo", draft: false, arena: true, priv: true).Problem);
        Assert.Equal(ScriptProblem.Unknown, Resolve("foo", draft: false, arena: false, priv: false).Problem);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#")]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData("a b")]
    [InlineData("##x")]
    [InlineData("x:y")]
    public void a_name_that_could_walk_the_filesystem_is_invalid_whatever_exists(string? raw) =>
        Assert.Equal(ScriptProblem.Invalid, Resolve(raw, draft: true, arena: true, priv: true).Problem);

    [Fact]
    public void the_predicates_are_asked_with_the_clean_names()
    {
        var drafts = new List<string>();
        var arenas = new List<string>();
        ScriptRules.Resolve("  foo ", d => { drafts.Add(d); return false; }, a => { arenas.Add(a); return true; }, _ => true);
        Assert.Equal(new[] { "#foo" }, drafts);
        Assert.Equal(new[] { "foo" }, arenas);
    }

    [Theory]
    [InlineData("#foo", 100, 2, null, true)]          // a small draft: no typing
    [InlineData("#foo", 5000, 2, null, false)]        // large
    [InlineData("#foo", 100, 11, null, false)]        // many pilots
    [InlineData("#foo", 5000, 2, "foo/game", true)]
    [InlineData("foo", 10, 0, null, false)]           // the only copy
    [InlineData("foo", 10, 0, "foo", false)]          // the arena name alone isn't enough
    [InlineData("foo", 10, 0, "bar/game", false)]
    [InlineData("foo", 10, 0, " FOO/GAME ", true)]
    [InlineData("foo", 10, 0, "#foo/game", true)]
    public void deleting_saved_data_needs_arena_slash_script_typed_unless_a_small_draft(string arena, long bytes, int pilots, string? confirm, bool ok)
    {
        var problem = ScriptRules.DeleteConfirmProblem(arena, "game", bytes, pilots, confirm);
        Assert.Equal(ok, problem is null);
        if (!ok) Assert.Contains("foo/game", problem);
    }

    // ---- promotion: a draft's script rows follow it to the arena it becomes ----

    private void Promote(string name, string owner = "dare")
    {
        Assert.True(_s.CreateDraft(owner, name, _ => false, () => null).Ok);
        Assert.Equal(new[] { name }, _s.PromoteDrafts(_ => null));
    }

    [Fact]
    public void promotion_moves_data_state_and_lock_and_the_arena_may_run()
    {
        Assert.True(_s.CreateDraft("dare", "race", _ => false, () => null).Ok);
        _s.SaveScriptData("#race", null, null, "{\"season\":3}");
        _s.SaveScriptData("#race", 7, "p7", "{\"coins\":5}");
        _s.SetScriptState("#race", false, "too slow");
        _s.SetScriptStaffLock("#race", "Smod");
        Assert.Equal(new[] { "race" }, _s.PromoteDrafts(_ => null));

        Assert.Equal("{\"season\":3}", _s.ScriptData("race", null));
        Assert.Equal("{\"coins\":5}", _s.ScriptData("race", 7));
        Assert.Equal(new long[] { 7 }, _s.ScriptDataPersons("race"));
        Assert.Null(_s.ScriptData("#race", null));
        Assert.Null(_s.ScriptData("#race", 7));
        var state = _s.ScriptStateOf("race");
        Assert.False(state.On);
        Assert.Equal("too slow", state.OffReason);
        Assert.Equal("Smod", _s.ScriptStaffLock("race"));
        Assert.Null(_s.ScriptStaffLock("#race"));
        Assert.True(_s.ScriptStateOf("#race").On); // no row left: the default

        // a promoted draft is a plain private arena, and a private arena runs its script
        Assert.True(_s.IsPrivate("race"));
        Assert.Equal(ArenaKind.Private, ScriptRules.KindOf(isDraft: false, draftKnown: false, isPrivate: _s.IsPrivate("race")));
        Assert.Equal(ArenaKind.None, ScriptRules.KindOf(isDraft: true, draftKnown: _s.Draft("#race") is { Status: not DraftStatus.Archived }, isPrivate: false));
        Assert.True(ScriptRules.Decide(ArenaKind.Private, new PublicRunFacts(null, "h", true, null, true, false)).Runs);
    }

    [Fact]
    public void promotion_keeps_an_on_state_on_and_a_draft_without_rows_is_fine()
    {
        Promote("quiet");
        Assert.True(_s.ScriptStateOf("quiet").On);
        Assert.Null(_s.ScriptStaffLock("quiet"));
        Assert.Null(_s.ScriptData("quiet", null));
    }

    [Fact]
    public void promotion_does_not_touch_other_arenas_rows()
    {
        Assert.True(_s.CreateDraft("dare", "mine", _ => false, () => null).Ok);
        _s.SaveScriptData("other", null, null, "{\"o\":1}");
        _s.SaveScriptData("#mine", null, null, "{\"m\":1}");
        _s.PromoteDrafts(_ => null);
        Assert.Equal("{\"o\":1}", _s.ScriptData("other", null));
        Assert.Equal("{\"m\":1}", _s.ScriptData("mine", null));
    }

    [Fact]
    public void promotion_onto_existing_rows_keeps_the_arenas_data_and_the_stricter_state_and_lock()
    {
        Assert.True(_s.CreateDraft("dare", "clash", _ => false, () => null).Ok);
        _s.SaveScriptData("#clash", null, null, "{\"from\":\"draft\"}");
        _s.SaveScriptData("#clash", 7, "p7", "{\"d\":1}");
        _s.SaveScriptData("clash", null, null, "{\"from\":\"arena\"}");
        _s.SaveScriptData("clash", 8, "p8", "{\"a\":1}");
        _s.SetScriptState("#clash", false, "draft off");
        _s.SetScriptState("clash", true, null);
        _s.SetScriptStaffLock("#clash", "StaffD");
        _s.SetScriptStaffLock("clash", "StaffA");
        _s.PromoteDrafts(_ => null);

        Assert.Equal("{\"from\":\"arena\"}", _s.ScriptData("clash", null)); // the arena's row wins
        Assert.Equal("{\"d\":1}", _s.ScriptData("clash", 7));               // a pilot only the draft had comes over
        Assert.Equal("{\"a\":1}", _s.ScriptData("clash", 8));
        Assert.Null(_s.ScriptData("#clash", null));
        Assert.Empty(_s.ScriptDataPersons("#clash"));
        Assert.False(_s.ScriptStateOf("clash").On);                         // off wins
        Assert.Equal("draft off", _s.ScriptStateOf("clash").OffReason);
        Assert.Equal("StaffA", _s.ScriptStaffLock("clash"));                // the arena's lock stays
        Assert.Null(_s.ScriptStaffLock("#clash"));
    }

    [Fact]
    public void promotion_onto_an_off_arena_state_keeps_it_off()
    {
        Assert.True(_s.CreateDraft("dare", "offa", _ => false, () => null).Ok);
        _s.SetScriptState("#offa", true, null);
        _s.SetScriptState("offa", false, "arena off");
        _s.PromoteDrafts(_ => null);
        Assert.False(_s.ScriptStateOf("offa").On);
        Assert.Equal("arena off", _s.ScriptStateOf("offa").OffReason);
    }

    [Fact]
    public void a_draft_that_cannot_move_keeps_its_rows()
    {
        Assert.True(_s.CreateDraft("dare", "stuck", _ => false, () => null).Ok);
        _s.SaveScriptData("#stuck", null, null, "{}");
        _s.SetScriptStaffLock("#stuck", "Smod");
        Assert.Empty(_s.PromoteDrafts(_ => "folder in the way"));
        Assert.Equal("{}", _s.ScriptData("#stuck", null));
        Assert.Equal("Smod", _s.ScriptStaffLock("#stuck"));
        Assert.Null(_s.ScriptData("stuck", null));
    }

    // The host resolves names with the store's own predicates (a promoted draft's row is Archived, not gone).
    private ScriptTarget HostResolve(string raw) =>
        ScriptRules.Resolve(raw, _s.IsLiveDraft, a => _s.Get(a) is { Status: ArenaStatus.Active }, _s.IsPrivate);

    [Fact]
    public void after_promotion_the_arena_name_means_the_private_arena_not_the_archived_draft()
    {
        Promote("race");
        Assert.False(_s.IsLiveDraft("#race"));
        Assert.Equal("race", HostResolve("race").Name);
        Assert.Equal(ScriptProblem.Unknown, HostResolve("#race").Problem);
    }

    [Fact]
    public void a_live_draft_still_resolves_to_the_draft()
    {
        Assert.True(_s.CreateDraft("dare", "wip", _ => false, () => null).Ok);
        Assert.True(_s.IsLiveDraft("#wip"));
        Assert.Equal("#wip", HostResolve("wip").Name);
    }
}
