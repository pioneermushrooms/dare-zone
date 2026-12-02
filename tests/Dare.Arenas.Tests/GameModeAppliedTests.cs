using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// The arena's record of the game mode last applied to it (arenas/<arena>/gamemode-applied.json), read by ?gamemode.
public sealed class GameModeAppliedTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void round_trips()
    {
        var r = new GameModeApplied("Classic CTF", "Chris", "Capture the flag.", "ctf", 7, 3, "Chris", At);
        Assert.Equal(r, GameModeApplied.Parse(GameModeApplied.ToJson(r)));
    }

    [Fact]
    public void bad_or_missing_json_is_null()
    {
        Assert.Null(GameModeApplied.Parse(null));
        Assert.Null(GameModeApplied.Parse(""));
        Assert.Null(GameModeApplied.Parse("not json"));
        Assert.Null(GameModeApplied.Parse("[1,2]"));
        Assert.Null(GameModeApplied.Parse("{\"summary\":\"x\"}")); // no name
    }

    [Fact]
    public void from_a_mode_with_no_summary_has_an_empty_one()
    {
        var r = GameModeApplied.From(7, 3, "Ann", At, "Old mode", "Bob", "{\"version\":1}");
        Assert.Equal("", r.Summary);
        Assert.Null(r.Template);
        Assert.Equal("Bob", r.MadeBy);
        Assert.Equal("Ann", r.AppliedBy);
    }

    [Fact]
    public void from_reads_summary_and_template()
    {
        var r = GameModeApplied.From(7, 3, "Ann", At, "CTF", "Bob",
            "{\"version\":1,\"summary\":\"Capture the flag: take the enemy flag to your base.\",\"wizard\":{\"template\":\"ctf\"}}");
        Assert.Equal("Capture the flag: take the enemy flag to your base.", r.Summary);
        Assert.Equal("ctf", r.Template);
    }

    [Fact]
    public void long_text_is_cut()
    {
        var r = GameModeApplied.From(7, 3, "Ann", At, new string('n', 500), "Bob", $"{{\"version\":1,\"summary\":\"{new string('s', 5000)}\"}}");
        Assert.Equal(1000, r.Summary.Length);
        Assert.Equal(200, r.Name.Length);
        Assert.Equal(1000, GameModeApplied.Parse(GameModeApplied.ToJson(r))!.Summary.Length);
    }
}
