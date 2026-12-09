using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

/// <summary>Who may ask for Tripo (3D) ships, and how many an hour.</summary>
public sealed class TripoShipsTests
{
    [Fact]
    public void accounts_are_positive_numbers_separated_by_commas_semicolons_or_spaces()
    {
        Assert.Equal(new long[] { 7, 12, 34, 56 }, TripoShips.ParseAccounts(" 12, 34;56  7,").Order());
    }

    [Fact]
    public void anything_else_in_the_list_is_left_out()
    {
        Assert.Equal(new long[] { 9 }, TripoShips.ParseAccounts("0, -3, +4, 1e3, x, 9, 4.5").Order());
        Assert.Empty(TripoShips.ParseAccounts(null));
        Assert.Empty(TripoShips.ParseAccounts(""));
    }

    [Fact]
    public void the_list_comes_from_the_tripo_section_of_its_file()
    {
        const string text = "; who may make 3D ships\n[Tripo]\nAccounts = 5, 8\n";
        Assert.Equal(new long[] { 5, 8 }, TripoShips.AllowedIn(text).Order());
        Assert.Empty(TripoShips.AllowedIn("[Other]\nAccounts = 5\n"));
        Assert.Empty(TripoShips.AllowedIn(null));
    }

    [Fact]
    public void an_account_starts_three_models_an_hour()
    {
        var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var limit = new RateLimiter(TripoShips.PerAccountPerHour, TimeSpan.FromHours(1), () => now);
        for (var i = 0; i < 3; i++) Assert.True(limit.TryTake("ship:tripo:7"));
        Assert.False(limit.TryTake("ship:tripo:7"));
        Assert.True(limit.TryTake("ship:tripo:8"));
        now = now.AddHours(1).AddSeconds(1);
        Assert.True(limit.TryTake("ship:tripo:7"));
    }
}
