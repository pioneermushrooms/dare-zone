using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// ?gamemode: what it shows, the list, and which saved mode a name or number picks.
public sealed class GameModeCommandTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static PilotGameMode M(long id, string name) => new(id, name, "Ann", 10, At);
    private static readonly IReadOnlyList<PilotGameMode> Two = [M(4, "ctf"), M(9, "CTF 2v2")];

    [Fact]
    public void parse_verbs()
    {
        Assert.Equal((GameModeCommand.Verb.Show, ""), GameModeCommand.Parse(""));
        Assert.Equal((GameModeCommand.Verb.Show, ""), GameModeCommand.Parse("   "));
        Assert.Equal((GameModeCommand.Verb.List, ""), GameModeCommand.Parse(" LIST "));
        Assert.Equal((GameModeCommand.Verb.Switch, "Classic CTF"), GameModeCommand.Parse("  Classic CTF "));
    }

    [Fact]
    public void pick_by_number_name_and_prefix()
    {
        Assert.Equal(9, GameModeCommand.Pick(Two, "2").Mode!.Id);
        Assert.Equal(4, GameModeCommand.Pick(Two, "CTF").Mode!.Id); // an exact name wins over a prefix
        Assert.Equal(9, GameModeCommand.Pick(Two, "ctf 2").Mode!.Id);  // a unique prefix
    }

    [Fact]
    public void pick_ambiguous_or_missing()
    {
        var both = GameModeCommand.Pick([M(1, "Rabbit"), M(2, "Rabbit fast")], "rab");
        Assert.Null(both.Mode);
        Assert.StartsWith("Which one? 1. Rabbit  2. Rabbit fast", both.Message);
        Assert.Null(GameModeCommand.Pick(Two, "0").Mode);
        Assert.Contains("?gamemode list", GameModeCommand.Pick(Two, "99").Message);
        Assert.Contains("“turf”", GameModeCommand.Pick(Two, "turf").Message);
    }

    [Fact]
    public void show_lines()
    {
        Assert.Equal(["This arena has no game mode."], GameModeCommand.ShowLines(null));
        var bare = new GameModeApplied("Old mode", "Bob", "", null, 1, 1, "Bob", At);
        Assert.Equal(["Game mode: Old mode (by Bob)"], GameModeCommand.ShowLines(bare));
        var words = string.Join(" ", Enumerable.Repeat("word", 140)); // 699 characters
        var lines = GameModeCommand.ShowLines(bare with { Summary = words });
        Assert.Equal(4, lines.Count);
        Assert.All(lines, l => Assert.True(l.Length <= 200));
        Assert.EndsWith("…", lines[^1]);
    }

    [Fact]
    public void list_lines()
    {
        Assert.Equal(["You have no game modes yet. Make one on the site: Arena Editor → Game mode."], GameModeCommand.ListLines([]));
        Assert.Equal(["Your game modes: 1. ctf  2. CTF 2v2"], GameModeCommand.ListLines(Two));
        var many = Enumerable.Range(1, 25).Select(i => M(i, $"Game mode number {i}")).ToList();
        Assert.All(GameModeCommand.ListLines(many), l => Assert.True(l.Length <= 200));
    }
}
