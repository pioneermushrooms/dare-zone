using Dare.Arenas.Core;
using Microsoft.Data.Sqlite;

namespace Dare.Arenas.Tests;

// The features board: suggestions, one vote per person (up, down or none, changeable), the board's order,
// what only staff may do, merging duplicates, the milestone path, and the abuse limits.
public sealed class FeaturesBoardTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-features-{Guid.NewGuid():N}.db");
    private DateTimeOffset _now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private readonly AccountStore _s;
    private readonly Account _dare, _kim, _lee;

    public FeaturesBoardTests()
    {
        _s = new AccountStore(_db, () => _now);
        _dare = Make("Big Dare", "dare@example.com");
        _kim = Make("Kim", "kim@example.com");
        _lee = Make("Lee", "lee@example.com");
    }

    private Account Make(string name, string email)
    {
        Assert.True(_s.StartSignup(name, "hunter22pw", email, out var code).Ok);
        Assert.True(_s.VerifySignup(email, code, out var a).Ok);
        return a!;
    }

    public void Dispose()
    {
        _s.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm", _db + "-journal" })
            try { File.Delete(f); } catch { }
    }

    private long Suggest(Account who, string title, string body = "")
    {
        var r = _s.SuggestFeature(who.Id, title, body, out var id);
        Assert.True(r.Ok, r.Message);
        _now += TimeSpan.FromMinutes(5);
        return id;
    }

    private FeatureCard Card(long id, Account? viewer = null) => _s.FindFeatureCard(id, viewer?.Id)!;

    // ---- suggesting -------------------------------------------------------------------------------------------

    [Fact]
    public void a_suggestion_starts_under_review_with_its_authors_up_vote()
    {
        var id = Suggest(_kim, "  Zone-driven HUD  ", "Let the zone\r\nplace gauges.");
        var c = Card(id, _kim);
        Assert.Equal("Zone-driven HUD", c.Title);
        Assert.Equal("Let the zone\nplace gauges.", c.Body);
        Assert.Equal("Kim", c.Author);
        Assert.Equal(FeatureStatus.Suggested, c.Status);
        Assert.Equal((1, 0, 1, 1), (c.Up, c.Down, c.Net, c.MyVote));
        Assert.True(c.Mine);
        Assert.False(Card(id, _lee).Mine);
        Assert.Equal(0, Card(id).MyVote); // signed out
    }

    [Fact]
    public void titles_are_one_line_and_lengths_are_capped()
    {
        Assert.False(_s.SuggestFeature(_kim.Id, "hi", "", out _).Ok);
        Assert.False(_s.SuggestFeature(_kim.Id, new string('x', AccountStore.MaxFeatureTitle + 1), "", out _).Ok);
        Assert.False(_s.SuggestFeature(_kim.Id, "Fine title", new string('x', AccountStore.MaxFeatureBody + 1), out _).Ok);
        var id = Suggest(_kim, "Two\nlines\tand\u0007bell");
        Assert.Equal("Two lines andbell", Card(id).Title);
    }

    [Fact]
    public void markup_is_kept_as_plain_text()
    {
        var id = Suggest(_kim, "<script>alert(1)</script>", "<img src=x onerror=alert(1)>");
        // stored as typed; the page inserts it with textContent, so it shows as text and never runs
        Assert.Equal("<script>alert(1)</script>", Card(id).Title);
        Assert.Equal("<img src=x onerror=alert(1)>", Card(id).Body);
    }

    [Fact]
    public void suggestions_are_rate_limited_per_person()
    {
        for (var i = 0; i < AccountStore.FeaturesPer10Min; i++)
            Assert.True(_s.SuggestFeature(_kim.Id, $"Idea number {i}", "", out _).Ok);
        var r = _s.SuggestFeature(_kim.Id, "One too many", "", out _);
        Assert.False(r.Ok);
        Assert.Contains("few minutes", r.Message);
        Assert.True(_s.SuggestFeature(_lee.Id, "Someone else's idea", "", out _).Ok); // per person
        _now += TimeSpan.FromMinutes(11);
        Assert.True(_s.SuggestFeature(_kim.Id, "One too many", "", out _).Ok);
    }

    [Fact]
    public void suggestions_are_capped_per_day()
    {
        for (var i = 0; i < AccountStore.FeaturesPerDay; i++) Suggest(_kim, $"Idea number {i}");
        Assert.Contains("tomorrow", _s.SuggestFeature(_kim.Id, "Eleventh idea", "", out _).Message);
        _now += TimeSpan.FromDays(1);
        Assert.True(_s.SuggestFeature(_kim.Id, "Eleventh idea", "", out _).Ok);
    }

    [Fact]
    public void only_staff_put_a_new_card_straight_into_another_column_and_skip_the_limits()
    {
        Assert.False(_s.SuggestFeature(_kim.Id, "Planned already", "", out _, staff: false, status: "planned").Ok);
        Assert.False(_s.SuggestFeature(_dare.Id, "Nowhere", "", out _, staff: true, status: "merged").Ok);
        for (var i = 0; i < AccountStore.FeaturesPer10Min + 2; i++)
            Assert.True(_s.SuggestFeature(_dare.Id, $"Roadmap item {i}", "", out _, staff: true, status: "planned").Ok);
        Assert.All(_s.FeatureCards(null), c => Assert.Equal(FeatureStatus.Planned, c.Status));
    }

    // ---- voting -----------------------------------------------------------------------------------------------

    [Fact]
    public void one_vote_per_person_up_down_or_none_and_it_can_change()
    {
        var id = Suggest(_kim, "Voice phrases from the zone");
        Assert.True(_s.VoteFeature(_lee.Id, id, 1).Ok);
        Assert.True(_s.VoteFeature(_lee.Id, id, 1).Ok); // again: still one vote
        Assert.Equal((2, 0, 2), (Card(id).Up, Card(id).Down, Card(id).Net));
        Assert.True(_s.VoteFeature(_lee.Id, id, -1).Ok);
        Assert.Equal((1, 1, 0, -1), (Card(id, _lee).Up, Card(id, _lee).Down, Card(id, _lee).Net, Card(id, _lee).MyVote));
        Assert.True(_s.VoteFeature(_lee.Id, id, 0).Ok);
        Assert.Equal((1, 0, 0), (Card(id, _lee).Up, Card(id, _lee).Down, Card(id, _lee).MyVote));
        Assert.True(_s.VoteFeature(_kim.Id, id, -1).Ok); // the author can change theirs too
        Assert.Equal((0, 1, -1), (Card(id).Up, Card(id).Down, Card(id).Net));
        Assert.False(_s.VoteFeature(_lee.Id, id, 2).Ok);
        Assert.False(_s.VoteFeature(_lee.Id, 999, 1).Ok);
    }

    [Fact]
    public void every_name_of_a_pilot_shares_one_vote()
    {
        Assert.True(_s.AddPilot(_lee.Id, "Lee Two", out var alt).Ok, "add name");
        var id = Suggest(_kim, "Skins from the zone");
        Assert.True(_s.VoteFeature(_lee.Id, id, 1).Ok);
        Assert.True(_s.VoteFeature(alt!.Id, id, 1).Ok);
        Assert.Equal(2, Card(id).Up); // Kim's and Lee's, not three
        Assert.Equal(1, Card(id, alt).MyVote);
        Assert.True(_s.VoteFeature(alt.Id, id, -1).Ok);
        Assert.Equal(-1, Card(id, _lee).MyVote);
    }

    [Fact]
    public void votes_are_rate_limited()
    {
        var id = Suggest(_kim, "Lots of clicking");
        for (var i = 0; i < AccountStore.FeatureVotesPerMinute; i++) Assert.True(_s.VoteFeature(_lee.Id, id, i % 2 == 0 ? 1 : -1).Ok);
        Assert.False(_s.VoteFeature(_lee.Id, id, 1).Ok);
        _now += TimeSpan.FromMinutes(1.1);
        Assert.True(_s.VoteFeature(_lee.Id, id, 1).Ok);
    }

    [Fact]
    public void voting_closes_when_a_card_ships()
    {
        var id = Suggest(_kim, "Engine and shell split");
        Assert.True(_s.MoveFeature(id, "shipped", "Shipped in client 0.9", staff: true).Ok);
        Assert.Contains("closed", _s.VoteFeature(_lee.Id, id, 1).Message);
        Assert.True(_s.MoveFeature(id, "declined", "Declined: out of scope", staff: true).Ok);
        Assert.True(_s.VoteFeature(_lee.Id, id, 1).Ok); // declined cards can still gather votes
    }

    [Fact]
    public void the_board_sorts_by_column_then_net_score()
    {
        var a = Suggest(_kim, "Alpha idea");
        var b = Suggest(_kim, "Bravo idea");
        var c = Suggest(_kim, "Charlie idea");
        var p = Suggest(_kim, "Planned idea");
        _s.VoteFeature(_lee.Id, b, 1);
        _s.VoteFeature(_dare.Id, b, 1);
        _s.VoteFeature(_lee.Id, a, -1);
        _s.VoteFeature(_dare.Id, a, -1);
        _s.MoveFeature(p, "planned", "", staff: true);
        Assert.Equal([b, c, a, p], _s.FeatureCards(null).Select(x => x.Id));
        Assert.Equal([3, 1, -1, 1], _s.FeatureCards(null).Select(x => x.Net));
    }

    // ---- editing and staff ------------------------------------------------------------------------------------

    [Fact]
    public void the_author_edits_while_under_review_staff_any_time()
    {
        var id = Suggest(_kim, "Typo in titel");
        Assert.False(_s.EditFeature(_lee.Id, id, "Hijacked", "", staff: false).Ok);
        Assert.True(_s.EditFeature(_kim.Id, id, "Typo in title", "fixed", staff: false).Ok);
        Assert.Equal(("Typo in title", "fixed"), (Card(id).Title, Card(id).Body));
        _s.MoveFeature(id, "planned", "", staff: true);
        Assert.False(_s.EditFeature(_kim.Id, id, "Changed after planning", "", staff: false).Ok);
        Assert.True(_s.EditFeature(_dare.Id, id, "Staff wording", "", staff: true).Ok);
        Assert.Equal("Staff wording", Card(id).Title);
    }

    [Fact]
    public void only_staff_move_merge_remove_and_edit_milestones()
    {
        var id = Suggest(_kim, "Some idea");
        var other = Suggest(_lee, "Same idea");
        Assert.False(_s.MoveFeature(id, "planned", "", staff: false).Ok);
        Assert.False(_s.MergeFeature(other, id, staff: false).Ok);
        Assert.False(_s.RemoveFeature(id, staff: false).Ok);
        Assert.False(_s.SaveFeatureMilestones([new("Mine now", "done", "")], staff: false).Ok);
        Assert.Equal(FeatureStatus.Suggested, Card(id).Status);
        Assert.Equal(2, _s.FeatureCards(null).Count);
        Assert.Equal(5, _s.FeatureMilestones().Count);
    }

    [Fact]
    public void staff_move_a_card_with_a_short_note()
    {
        var id = Suggest(_kim, "Zone menus");
        Assert.True(_s.MoveFeature(id, "progress", "Started on the client side", staff: true).Ok);
        Assert.Equal((FeatureStatus.Progress, "Started on the client side"), (Card(id).Status, Card(id).Note));
        Assert.False(_s.MoveFeature(id, "merged", "", staff: true).Ok);
        Assert.False(_s.MoveFeature(id, "shipped", new string('x', AccountStore.MaxFeatureNote + 1), staff: true).Ok);
        Assert.True(_s.MoveFeature(id, "shipped", "", staff: true).Ok);
        Assert.Equal("", Card(id).Note);
    }

    [Fact]
    public void merging_moves_votes_and_lists_the_duplicate_under_the_card_kept()
    {
        var keep = Suggest(_kim, "Zone HUD"); // Kim +1
        var dup = Suggest(_lee, "Let zones draw the HUD"); // Lee +1
        _s.VoteFeature(_dare.Id, dup, -1);
        _s.VoteFeature(_kim.Id, dup, -1); // Kim voted on both: keeps her vote on the card kept
        Assert.True(_s.MergeFeature(dup, keep, staff: true).Ok);
        var c = Card(keep, _lee);
        Assert.Equal((2, 1), (c.Up, c.Down)); // Kim +1, Lee +1, Dare -1
        Assert.Equal(1, c.MyVote);
        Assert.Equal([(dup, "Let zones draw the HUD")], c.Merged);
        Assert.Null(_s.FindFeatureCard(dup, null));
        Assert.False(_s.VoteFeature(_lee.Id, dup, 1).Ok);
        Assert.False(_s.MergeFeature(keep, dup, staff: true).Ok); // the duplicate is off the board
        Assert.False(_s.MergeFeature(keep, keep, staff: true).Ok);
    }

    [Fact]
    public void merging_a_card_that_had_duplicates_carries_them_along()
    {
        var a = Suggest(_kim, "Idea alpha");
        var b = Suggest(_kim, "Idea bravo");
        var c = Suggest(_kim, "Idea charlie");
        _s.MergeFeature(a, b, staff: true);
        _s.MergeFeature(b, c, staff: true);
        Assert.Equal([a, b], Card(c).Merged.Select(m => m.Id));
    }

    [Fact]
    public void removed_cards_leave_the_board()
    {
        var id = Suggest(_kim, "Buy gold cheap");
        Assert.True(_s.RemoveFeature(id, staff: true).Ok);
        Assert.Empty(_s.FeatureCards(null));
        Assert.False(_s.RemoveFeature(id, staff: true).Ok);
        Assert.False(_s.EditFeature(_kim.Id, id, "Back again", "", staff: false).Ok);
    }

    // ---- milestones -------------------------------------------------------------------------------------------

    [Fact]
    public void the_milestone_path_is_seeded_once_and_staff_replace_it()
    {
        Assert.Equal(["Client extensions spec", "Zone-managed HUD and menus", "Zone-uploaded voice phrases",
            "Zone-delivered skins and content", "Engine/shell split"], _s.FeatureMilestones().Select(m => m.Title));
        Assert.Equal("now", _s.FeatureMilestones()[0].State);
        Assert.True(_s.SaveFeatureMilestones([new("Spec", "done", "v1 agreed"), new("  ", "next", ""), new("HUD", "now", "")], staff: true).Ok);
        Assert.Equal([("Spec", "done", "v1 agreed"), ("HUD", "now", "")], _s.FeatureMilestones().Select(m => (m.Title, m.State, m.Note)));
        Assert.False(_s.SaveFeatureMilestones([new("Bad state", "someday", "")], staff: true).Ok);
        Assert.False(_s.SaveFeatureMilestones(Enumerable.Range(0, 13).Select(i => new FeatureMilestone($"M{i}", "next", "")).ToList(), staff: true).Ok);

        // reopening the store does not seed again
        _s.SaveFeatureMilestones([], staff: true);
        using var again = new AccountStore(_db, () => _now);
        Assert.Empty(again.FeatureMilestones());
    }
}
