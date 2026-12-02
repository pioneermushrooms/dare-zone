using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// hud.json: where and how our clients show an arena's HUD items, and its timers and boards on the map
// (docs/superpowers/specs/2026-11-30-game-mode-phase5-hud-design.md).
public sealed class HudLayoutTests
{
    private static readonly HudPlace Score = new(true, 6, 0, 40, 0, null, false);

    private static readonly MapLabel[] Labels =
    [
        new("Base 1", "base", 0, null, -1, -1), new("Base 2", "base", 1, null, -1, -1),
        new("Base 3", "base", null, null, -1, -1), new("Base 4", "base", null, null, -1, -1), new("Base 5", "base", null, null, -1, -1),
        new("Red flag", "flag", 0, null, 100, 200),
    ];

    private static (int X, int Y)? Centre(string name) => name == "Base 1" ? (8200, 4100) : (1000, 1000);

    private static HudLayout Parse(string? json, out IReadOnlyList<string> problems) => HudLayout.Parse(json, Labels, Centre, out problems);

    [Fact]
    public void Parse_NullIsDefault()
    {
        var l = Parse(null, out var problems);
        Assert.Empty(l.Map);
        Assert.Empty(problems);
        Assert.Equal(Score, l.Place("score", Score));
        Assert.True(l.ShowsTimer("hold"));
    }

    [Fact]
    public void Parse_MergesItemFields()
    {
        var p = Parse("""{"v":1,"items":{"score":{"anchor":1,"dy":-20}}}""", out _).Place("score", Score);
        Assert.Equal(new HudPlace(true, 1, 0, -20, 0, null, false) { HasPlace = true }, p);
    }

    [Fact]
    public void Parse_BuiltInWithoutPlaceHasNone()
    {
        var p = Parse("""{"items":{"banner":{"style":12,"colour":"#ff0000"}}}""", out _).Place("banner", new HudPlace(true, 1, 0, 0, 1, 0xFFD84AFF, false));
        Assert.False(p.HasPlace);
        Assert.Equal(12, p.Style);
        Assert.Equal(0xFF0000FFu, p.Rgba);
    }

    [Fact]
    public void Parse_TeamColourAndHidden()
    {
        var p = Parse("""{"items":{"score":{"colour":"team","show":false}}}""", out _).Place("score", Score);
        Assert.True(p.TeamColour);
        Assert.False(p.Show);
    }

    [Fact]
    public void Parse_ClampsStylesPerItem()
    {
        var l = Parse("""{"items":{"score":{"style":9},"round":{"style":9},"banner":{"style":5},"lives":{"style":3}}}""", out _);
        Assert.Equal(3, l.Place("score", Score).Style);   // texts: Plain or Digital
        Assert.Equal(9, l.Place("round", Score).Style);
        Assert.Equal(1, l.Place("banner", Score).Style);  // not a banner look: default
        Assert.Equal(3, l.Place("lives", Score).Style);
    }

    [Fact]
    public void Parse_TimerHide()
    {
        var l = Parse("""{"items":{"timer:Hold":{"show":false}}}""", out _);
        Assert.False(l.ShowsTimer("hold"));
        Assert.True(l.ShowsTimer("other"));
    }

    [Fact]
    public void Parse_MapByLabelAndPixels()
    {
        var l = Parse("""{"map":[{"id":"m1","show":"bases","at":{"label":"base 1"},"style":8,"colour":"team"}, {"id":"m2","show":"score","at":{"x":8192,"y":300}}, {"id":"m3","show":"timer:hold","at":{"label":"Red flag"},"style":9,"colour":"#00ff00"}]}""", out var problems);
        Assert.Empty(problems);
        Assert.Equal(3, l.Map.Count);
        Assert.Equal(new HudMapObject(128, "m1", HudMapShow.Bases, null, "Base 1", 8200, 4100, 8, null, true), l.Map[0]);
        Assert.Equal(new HudMapObject(129, "m2", HudMapShow.Score, null, null, 8192, 300, 0, null, false), l.Map[1]);
        Assert.Equal(new HudMapObject(130, "m3", HudMapShow.Timer, "hold", null, 100 * 16 + 8, 200 * 16 + 8, 9, 0x00FF00FF, false), l.Map[2]);
    }

    [Fact]
    public void Parse_SkipsMissingLabel()
    {
        var l = Parse("""{"map":[{"id":"m1","show":"round","at":{"label":"Gone"}},{"id":"m2","show":"round","at":{"x":10,"y":10}}]}""", out var problems);
        Assert.Single(l.Map);
        Assert.Equal((byte)128, l.Map[0].HudId);
        Assert.Contains(problems, p => p.Contains("Gone"));
    }

    [Fact]
    public void Parse_BasesNeedsABaseThatGetsAHold()
    {
        var l = Parse("""{"map":[{"show":"bases","at":{"x":10,"y":10}},{"show":"bases","at":{"label":"Red flag"}}, {"show":"bases","at":{"label":"Base 5"}},{"show":"bases","at":{"label":"Base 4"}}]}""", out var problems);
        Assert.Single(l.Map);
        Assert.Equal("Base 4", l.Map[0].BaseLabel);
        Assert.Equal(3, problems.Count);
    }

    [Fact]
    public void Parse_UnknownShowIsSkipped()
    {
        var l = Parse("""{"map":[{"show":"weather","at":{"x":1,"y":1}},{"show":"timer:","at":{"x":1,"y":1}}]}""", out var problems);
        Assert.Empty(l.Map);
        Assert.Equal(2, problems.Count);
    }

    [Fact]
    public void Parse_MapCap16()
    {
        var many = string.Join(",", Enumerable.Range(0, 20).Select(_ => """{"show":"round","at":{"x":1,"y":1}}"""));
        var l = Parse($$"""{"map":[{{many}}]}""", out var problems);
        Assert.Equal(HudLayout.MaxMap, l.Map.Count);
        Assert.Equal(16, HudLayout.MaxMap);
        Assert.Contains(problems, p => p.Contains("16"));
    }

    [Fact]
    public void Parse_BrokenJson()
    {
        var l = Parse("{nope", out var problems);
        Assert.Same(HudLayout.Default, l);
        Assert.Single(problems);
    }
}
