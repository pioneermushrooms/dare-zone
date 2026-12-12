using Dare.Arenas.Core.Assistant;
using static Dare.Arenas.Tests.Assistant.AssistantTestData;

namespace Dare.Arenas.Tests.Assistant;

public class AssistantCatalogueTests
{
    [Fact]
    public void Catalogue_for_a_known_help_set()
    {
        var lines = Catalogue().Entries.Select(e => $"{e.Section}:{e.Key} {e.Kind} {e.Min}..{e.Max} ship={e.PerShip}").ToList();
        var ships = AssistantCatalogue.Ships;
        var expected = new List<string>
        {
            "Bullet:BulletDamageLevel Int -2147483648..2147483647 ship=False",
            "Flag:FlaggerOnRadar Bool 0..1 ship=False",
            "Misc:GreetMessage Text 0..0 ship=False",
            "Soccer:Mode Enum 0..0 ship=False",
        };
        expected.AddRange(ships.Select(s => $"{s}:BombBounceCount Int 0..255 ship=True"));
        expected.AddRange(ships.Select(s => $"{s}:BombSpeed Int -32768..32767 ship=True"));
        Assert.Equal(expected, lines);
    }

    [Fact]
    public void Leaves_out_settings_owners_may_not_change_and_upload_only_keys()
    {
        var c = Catalogue();
        Assert.Null(c.Find("General", "Map"));
        Assert.Null(c.Find("Modules", "AttachModules"));
        Assert.Null(c.Find("Misc", "LevelFilesUpload"));
    }

    [Fact]
    public void Find_is_case_insensitive_and_ship_settings_are_per_ship()
    {
        var e = Catalogue().Find("warbird", "bombbouncecount");
        Assert.NotNull(e);
        Assert.Equal("Warbird", e.Section);
        Assert.True(e.PerShip);
        Assert.Null(Catalogue().Find("All", "BombBounceCount"));
    }

    [Fact]
    public void Long_descriptions_are_cut()
    {
        var c = AssistantCatalogue.Build([new HelpRecord("Kill", "X", CatalogueKind.Int, 0, 1, "0", new string('a', 300))], (_, _) => true, (_, _) => false);
        Assert.Equal(AssistantCatalogue.DescriptionChars, c.Entries[0].Description.Length);
        Assert.EndsWith("...", c.Entries[0].Description);
    }

    [Fact]
    public void A_ship_setting_one_ship_may_not_change_is_left_out_for_that_ship_only()
    {
        var c = AssistantCatalogue.Build(Help, (s, k) => Editable(s, k) && !s.Equals("Shark", StringComparison.OrdinalIgnoreCase), UploadOnly);
        Assert.Null(c.Find("Shark", "BombSpeed"));
        Assert.NotNull(c.Find("Javelin", "BombSpeed"));
    }
}
