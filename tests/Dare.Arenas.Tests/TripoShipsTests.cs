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

    // ---- the zone's gate: who may ask, and which limits a request takes ----

    private sealed class Limits
    {
        public int Tripo, Ip, Again;
        public bool TripoOk = true, IpOk = true, AgainOk = true;

        public TripoGate Gate(bool allowed, string? prompt, string? batch) => TripoShips.Gate(allowed, prompt, batch,
            () => { Tripo++; return TripoOk; }, () => { Ip++; return IpOk; }, () => { Again++; return AgainOk; });
    }

    [Fact]
    public void an_account_not_on_the_list_is_refused_before_anything_else()
    {
        var l = new Limits();
        foreach (var (prompt, batch) in new[] { ("a red interceptor", (string?)null), (null, "token-1"), ("", null) })
        {
            var g = l.Gate(false, prompt, batch);
            Assert.False(g.Go);
            Assert.Equal(403, g.Status);
        }
        Assert.Equal((0, 0, 0), (l.Tripo, l.Ip, l.Again));
    }

    [Fact]
    public void a_new_model_takes_an_account_token_and_an_ip_token()
    {
        var l = new Limits();
        var g = l.Gate(true, "  a red interceptor ", null);
        Assert.True(g.Go);
        Assert.Equal("a red interceptor", g.Prompt);
        Assert.Null(g.Batch);
        Assert.Equal((1, 1, 0), (l.Tripo, l.Ip, l.Again));
    }

    [Fact]
    public void a_new_model_is_refused_when_either_limit_is_spent()
    {
        var l = new Limits { TripoOk = false };
        var g = l.Gate(true, "a ship", null);
        Assert.Equal(429, g.Status);
        Assert.Contains("3 3D ships this hour", g.Message);
        Assert.Equal((1, 0, 0), (l.Tripo, l.Ip, l.Again));

        l = new Limits { IpOk = false };
        g = l.Gate(true, "a ship", null);
        Assert.Equal(429, g.Status);
        Assert.Null(g.Message); // the zone's usual "too many requests"
        Assert.Equal((1, 1, 0), (l.Tripo, l.Ip, l.Again));
    }

    [Fact]
    public void asking_again_with_a_token_never_takes_a_tripo_or_ip_token()
    {
        var l = new Limits();
        var g = l.Gate(true, "a ship", "token-1");
        Assert.True(g.Go);
        Assert.Equal("token-1", g.Batch);
        Assert.Null(g.Prompt);
        Assert.Equal((0, 0, 1), (l.Tripo, l.Ip, l.Again));

        l = new Limits { AgainOk = false };
        Assert.Equal(429, l.Gate(true, null, "token-1").Status);
        Assert.Equal((0, 0, 1), (l.Tripo, l.Ip, l.Again));
    }

    [Fact]
    public void a_bad_description_takes_no_token()
    {
        var l = new Limits();
        Assert.Equal(400, l.Gate(true, "   ", null).Status);
        Assert.Equal(400, l.Gate(true, new string('x', 501), null).Status);
        Assert.Equal(400, l.Gate(true, null, new string('t', 65)).Status); // a token too long is no token
        Assert.True(l.Gate(true, new string('x', 500), null).Go);
        Assert.Equal((1, 1, 0), (l.Tripo, l.Ip, l.Again));
    }
}
