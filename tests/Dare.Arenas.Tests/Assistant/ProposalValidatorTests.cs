using Dare.Arenas.Core.Assistant;
using static Dare.Arenas.Tests.Assistant.AssistantTestData;

namespace Dare.Arenas.Tests.Assistant;

public class ProposalValidatorTests
{
    private static ValidationResult Check(Func<string, string, string?> current, params ProposedChange[] changes) =>
        ProposalValidator.Validate(Catalogue(), current, changes);

    // an arena where every setting has a value of its own (one no test proposes)
    private static string? Seeded(string section, string key) => "seed";

    private static ValidationResult Check(params ProposedChange[] changes) => Check(Seeded, changes);

    private static ProposedChange C(string section, string key, string value, string why = "") => new(section, key, value, why);

    [Fact]
    public void An_invented_key_is_dropped()
    {
        var r = Check(C("Bomb", "BombBounceForever", "1"));
        Assert.Empty(r.Accepted);
        Assert.Equal("not a setting you can change here", Assert.Single(r.Dropped).Reason);
    }

    [Fact]
    public void A_setting_owners_may_not_change_is_dropped() =>
        Assert.Equal("not a setting you can change here", Assert.Single(Check(C("General", "Map", "x.lvl")).Dropped).Reason);

    [Fact]
    public void An_out_of_range_value_is_dropped() =>
        Assert.Equal("outside 0 to 255", Assert.Single(Check(C("Warbird", "BombBounceCount", "300")).Dropped).Reason);

    [Fact]
    public void A_value_that_is_not_a_whole_number_is_dropped() =>
        Assert.Equal("not a whole number", Assert.Single(Check(C("Warbird", "BombBounceCount", "2.5")).Dropped).Reason);

    [Fact]
    public void AllShips_expands_to_eight_ship_changes()
    {
        var r = Check(C("AllShips", "BombBounceCount", "2", "bounce twice"));
        Assert.Equal(AssistantCatalogue.Ships, r.Accepted.Select(a => a.Section));
        Assert.All(r.Accepted, a => { Assert.Equal("2", a.New); Assert.True(a.PerShip); Assert.Equal("bounce twice", a.Why); });
    }

    [Fact]
    public void Old_values_come_from_the_arena_and_canonical_names_from_the_catalogue()
    {
        var a = Assert.Single(Check(Values(("Bullet", "BulletDamageLevel", "200")), C("bullet", "bulletdamagelevel", " +250 ")).Accepted);
        Assert.Equal(("Bullet", "BulletDamageLevel", "200", "250"), (a.Section, a.Key, a.Old, a.New));
    }

    [Fact]
    public void A_value_already_set_is_dropped()
    {
        var r = Check(Values(("Bullet", "BulletDamageLevel", "0250")), C("Bullet", "BulletDamageLevel", "250"));
        Assert.Equal("already set to that", Assert.Single(r.Dropped).Reason);
    }

    [Fact]
    public void A_setting_with_no_value_is_left_out_with_how_to_set_it_by_hand()
    {
        // undo could not put it back: the server's config can't remove a key (AssistantWrites)
        var r = Check(Values(), C("Bullet", "BulletDamageLevel", "200"));
        Assert.Empty(r.Accepted);
        Assert.Equal("has no value in this arena yet, so I couldn't put it back later. Set it once by hand: ?arenaset Bullet:BulletDamageLevel 200",
            Assert.Single(r.Dropped).Reason);
    }

    [Fact]
    public void A_change_proposed_twice_keeps_the_first()
    {
        var r = Check(C("Bullet", "BulletDamageLevel", "300"), C("BULLET", "BulletDamageLevel", "400"));
        Assert.Equal("300", Assert.Single(r.Accepted).New);
        Assert.Equal("proposed twice", Assert.Single(r.Dropped).Reason);
    }

    [Theory]
    [InlineData("on", "1")]
    [InlineData("TRUE", "1")]
    [InlineData("yes", "1")]
    [InlineData("0", "0")]
    [InlineData("off", "0")]
    public void On_and_off_are_written_as_1_and_0(string raw, string written) =>
        Assert.Equal(written, Assert.Single(Check(C("Flag", "FlaggerOnRadar", raw)).Accepted).New);

    [Fact]
    public void A_bool_that_is_not_on_or_off_is_dropped() =>
        Assert.Equal("not on or off", Assert.Single(Check(C("Flag", "FlaggerOnRadar", "maybe")).Dropped).Reason);

    [Fact]
    public void A_bool_compares_as_the_server_reads_it() =>
        Assert.Equal("already set to that", Assert.Single(Check(Values(("Flag", "FlaggerOnRadar", "Yes")), C("Flag", "FlaggerOnRadar", "1")).Dropped).Reason);

    [Fact]
    public void An_enum_takes_its_names_only()
    {
        Assert.Equal("LeftRight", Assert.Single(Check(C("Soccer", "Mode", "leftright")).Accepted).New);
        Assert.Equal("not one of All, LeftRight, TopBottom", Assert.Single(Check(C("Soccer", "Mode", "1")).Dropped).Reason);
    }

    [Fact]
    public void Text_follows_the_servers_value_rules()
    {
        Assert.Equal("Welcome!", Assert.Single(Check(C("Misc", "GreetMessage", "Welcome!")).Accepted).New);
        Assert.Contains("';'", Assert.Single(Check(C("Misc", "GreetMessage", "a;b")).Dropped).Reason);
    }

    [Fact]
    public void At_most_32_changes_are_accepted()
    {
        var big = AssistantCatalogue.Build(
            Enumerable.Range(0, 40).Select(i => new HelpRecord("Kill", "K" + i, CatalogueKind.Int, 0, 10, "0", "")),
            (_, _) => true, (_, _) => false);
        var r = ProposalValidator.Validate(big, (_, _) => "0", Enumerable.Range(0, 40).Select(i => C("Kill", "K" + i, "1")).ToList());
        Assert.Equal(ProposalValidator.MaxChanges, r.Accepted.Count);
        Assert.Equal(8, r.Dropped.Count);
        Assert.All(r.Dropped, d => Assert.Equal("more than 32 changes at once", d.Reason));
    }

    [Fact]
    public void Why_is_cut_to_60_characters() =>
        Assert.Equal(60, Assert.Single(Check(C("Bullet", "BulletDamageLevel", "300", new string('w', 90))).Accepted).Why.Length);
}
