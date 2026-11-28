using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

public class VoicePhrasesTests
{
    private static VoicePhrases Real() =>
        VoicePhrases.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "phrases.json")));

    [Fact]
    public void Real_table_parses_and_matches_spec_examples()
    {
        var t = Real();
        Assert.Equal(58, t.Phrases.Count);
        Assert.True(t.TryGet("gw", out var w));
        Assert.Equal(("Woohoo!", VoiceScope.Global), (w.Text, w.Scope));
        Assert.True(t.TryGet("tr", out var r));
        Assert.Equal(("He's red!", VoiceScope.Team), (r.Text, r.Scope));
        Assert.True(t.TryGet("ne", out var e));
        Assert.Equal("Need an escort at %coords", e.Text);
        Assert.True(t.TryGet("nr", out var n));
        Assert.Equal(("Need a Terrier!", VoiceScope.Team, 36), (n.Text, n.Scope, n.Slot));
        Assert.False(t.TryGet("ml", out _)); // cut in the 2026-11-27 review
        Assert.True(t.TryGet("gtb", out var b));
        Assert.Equal("Is that the best you can do?", b.Text);
        Assert.Equal(Enumerable.Range(0, 58), t.Phrases.Select(p => p.Slot));
    }

    [Fact]
    public void Sound_ids_are_per_voice()
    {
        var t = Real();
        Assert.True(t.TryGet("gy", out var gy));
        Assert.True(t.TryGet("vw", out var vw));
        Assert.Equal(128, gy.SoundFor(1));
        Assert.Equal(192, gy.SoundFor(2));
        Assert.Equal(249, vw.SoundFor(2));
        Assert.Equal(128, gy.SoundFor(0));
        Assert.Equal(128, gy.SoundFor(3));
    }

    [Theory]
    [InlineData(0, 0, "A1")]
    [InlineData(16383, 16383, "T20")]
    [InlineData(8192, 8192, "K11")]
    [InlineData(5000, 4000, "G5")]
    [InlineData(-50, -50, "A1")]
    [InlineData(40000, 0, "T1")]
    public void Map_square_is_continuum_style(int x, int y, string square) =>
        Assert.Equal(square, VoicePhrases.MapSquare(x, y));

    [Theory]
    [InlineData("gw", "gw", 1)]
    [InlineData("gw 2", "gw", 2)]
    [InlineData(" GW   2 ", "GW", 2)]
    [InlineData("gw 3", "gw", 1)]
    [InlineData("gw x", "gw", 1)]
    [InlineData("gw2", "gw2", 1)]
    [InlineData("", "", 1)]
    public void Command_takes_an_optional_voice(string parameters, string code, int voice) =>
        Assert.Equal((code, voice), VoicePhrases.ParseCommand(parameters));

    [Fact]
    public void Escort_line_names_the_senders_square()
    {
        var t = Real();
        Assert.True(t.TryGet("ne", out var ne));
        Assert.Equal("Need an escort at G5", ne.ChatText(5000, 4000));
        Assert.True(t.TryGet("gw", out var gw));
        Assert.Equal("Woohoo!", gw.ChatText(5000, 4000));
    }

    [Fact]
    public void Every_phrase_sits_under_a_menu_and_no_code_is_both()
    {
        var t = Real();
        var menus = t.Menus.Select(m => m.Code).ToHashSet();
        Assert.All(t.Phrases, p => Assert.Contains(p.Code[..^1], menus));
        Assert.All(t.Menus.Where(m => m.Code.Length > 1), m => Assert.Contains(m.Code[..^1], menus));
        Assert.Empty(t.Phrases.Select(p => p.Code).Intersect(menus));
    }

    [Fact]
    public void Lookup_normalises_and_rejects_menus()
    {
        var t = Real();
        Assert.True(t.TryGet("  GW ", out var p));
        Assert.Equal("gw", p.Code);
        Assert.False(t.TryGet("g", out _));
        Assert.False(t.TryGet("zz", out _));
        Assert.False(t.TryGet("", out _));
    }

    [Theory]
    [InlineData("""{"menus":[{"code":"g","label":"G"}],"phrases":[{"code":"gy","slot":64,"scope":"global","label":"Y","text":"Y","delivery":"calm"}]}""")] // id out of range
    [InlineData("""{"menus":[{"code":"g","label":"G"}],"phrases":[{"code":"gy","slot":0,"scope":"both","label":"Y","text":"Y","delivery":"calm"}]}""")] // bad scope
    [InlineData("""{"menus":[],"phrases":[{"code":"gy","slot":0,"scope":"global","label":"Y","text":"Y","delivery":"calm"}]}""")] // orphan
    [InlineData("""{"menus":[{"code":"g","label":"G"}],"phrases":[{"code":"gy","slot":0,"scope":"global","label":"Y","text":"Y","delivery":"calm"},{"code":"gn","slot":0,"scope":"global","label":"N","text":"N","delivery":"calm"}]}""")] // duplicate id
    [InlineData("""{"menus":[{"code":"g","label":"G"}],"phrases":[{"code":"gy","slot":0,"scope":"global","label":"Y","text":"Y","delivery":"loud"}]}""")] // unknown delivery
    [InlineData("""{"menus":[{"code":"g","label":"G"}],"phrases":[{"code":"gy","slot":0,"scope":"global","label":"Y","text":"Yes — sir","delivery":"calm"}]}""")] // chat is single-byte: ASCII only
    [InlineData("""{"menus":[{"code":"g","label":"G"}],"phrases":[{"code":"g","slot":0,"scope":"global","label":"Y","text":"Y","delivery":"calm"}]}""")] // code is a menu too
    [InlineData("""{"menus":[{"code":"g","label":"G"}],"phrases":[{"code":"gy","slot":-1,"scope":"global","label":"Y","text":"Y","delivery":"calm"}]}""")] // negative slot
    [InlineData("""{"menus":[{"code":"g","label":"G"}],"phrases":[{"code":"gy","scope":"global","label":"Y","text":"Y","delivery":"calm"}]}""")] // missing slot
    public void Parse_rejects_bad_tables(string json) =>
        Assert.Throws<FormatException>(() => VoicePhrases.Parse(json));
}
