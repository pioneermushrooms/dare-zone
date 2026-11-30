using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// Hold the base: a team alone in a base for the hold time scores, and the clock starts again.
public sealed class BaseHoldTests
{
    private static readonly DateTime T0 = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
    private static HashSet<short> Teams(params short[] t) => [.. t];

    [Fact]
    public void a_team_alone_starts_a_hold()
    {
        var h = new BaseHold(TimeSpan.FromSeconds(30));
        Assert.Equal([new HoldEvent("B1", HoldKind.Started, 0, TimeSpan.FromSeconds(30))], h.Update("B1", Teams(0), T0));
        Assert.Empty(h.Update("B1", Teams(0), T0.AddSeconds(5))); // still alone: nothing new
        Assert.Empty(new BaseHold(TimeSpan.FromSeconds(30)).Update("B1", Teams(), T0)); // nobody
    }

    [Fact]
    public void an_enemy_entering_contests_it()
    {
        var h = new BaseHold(TimeSpan.FromSeconds(30));
        h.Update("B1", Teams(0), T0);
        Assert.Equal([new HoldEvent("B1", HoldKind.Contested, 0, TimeSpan.Zero)], h.Update("B1", Teams(0, 1), T0.AddSeconds(3)));
        Assert.Empty(h.Update("B1", Teams(0, 1), T0.AddSeconds(4)));
        // Red leaves: Blue alone starts its own hold
        Assert.Equal(HoldKind.Started, h.Update("B1", Teams(1), T0.AddSeconds(5)).Single().Kind);
    }

    [Fact]
    public void leaving_empty_contests_it()
    {
        var h = new BaseHold(TimeSpan.FromSeconds(30));
        h.Update("B1", Teams(0), T0);
        Assert.Equal(HoldKind.Contested, h.Update("B1", Teams(), T0.AddSeconds(2)).Single().Kind);
        Assert.Empty(h.Running(T0.AddSeconds(2)));
    }

    [Fact]
    public void holding_for_the_time_scores_and_starts_again()
    {
        var h = new BaseHold(TimeSpan.FromSeconds(30));
        h.Update("B1", Teams(0), T0);
        Assert.Empty(h.Update("B1", Teams(0), T0.AddSeconds(29)));
        var e = h.Update("B1", Teams(0), T0.AddSeconds(30));
        Assert.Equal([new HoldEvent("B1", HoldKind.Held, 0, TimeSpan.Zero), new HoldEvent("B1", HoldKind.Started, 0, TimeSpan.FromSeconds(30))], e);
        Assert.Equal(TimeSpan.FromSeconds(20), h.Running(T0.AddSeconds(40)).Single().Left);
    }

    [Fact]
    public void two_bases_have_their_own_clocks()
    {
        var h = new BaseHold(TimeSpan.FromSeconds(30));
        h.Update("B1", Teams(0), T0);
        h.Update("B2", Teams(1), T0.AddSeconds(10));
        Assert.Equal(HoldKind.Held, h.Update("B1", Teams(0), T0.AddSeconds(30))[0].Kind);
        Assert.Empty(h.Update("B2", Teams(1), T0.AddSeconds(30)));
    }

    [Fact]
    public void running_reports_time_left()
    {
        var h = new BaseHold(TimeSpan.FromSeconds(30));
        h.Update("B1", Teams(2), T0);
        Assert.Equal([("B1", (short)2, TimeSpan.FromSeconds(18))], h.Running(T0.AddSeconds(12)));
        h.Reset();
        Assert.Empty(h.Running(T0.AddSeconds(12)));
    }
}
