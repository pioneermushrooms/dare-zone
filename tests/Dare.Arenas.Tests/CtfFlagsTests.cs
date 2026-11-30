using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// Capture the flag: each team's flag (index = team) is home, carried or dropped.
public sealed class CtfFlagsTests
{
    private static readonly DateTime T0 = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
    private static CtfFlags Two(bool needOwn = true, int returnSec = 30) => new(2, TimeSpan.FromSeconds(returnSec), needOwn);

    [Fact]
    public void enemy_picks_up_and_own_team_returns()
    {
        var f = Two();
        Assert.Equal(CtfTouch.PickUp, f.Touch(1, 0)); // Red takes Blue's flag
        Assert.Equal(CtfFlagState.Carried, f.State(1));
        f.Dropped(1, T0);
        Assert.Equal(CtfFlagState.Dropped, f.State(1));
        Assert.Equal(CtfTouch.Return, f.Touch(1, 1)); // a Blue pilot touches it
        Assert.Equal(CtfFlagState.Home, f.State(1));
        f.Dropped(1, T0);
        Assert.Equal(CtfTouch.PickUp, f.Touch(1, 0)); // Red picks the dropped one up again
    }

    [Fact]
    public void touching_your_own_flag_at_home_does_nothing()
    {
        var f = Two();
        Assert.Equal(CtfTouch.Ignore, f.Touch(0, 0));
        Assert.Equal(CtfFlagState.Home, f.State(0));
        Assert.Equal(CtfTouch.Ignore, f.Touch(5, 0)); // no such flag
    }

    [Fact]
    public void capture_needs_own_flag_home_when_set()
    {
        var f = Two(needOwn: true);
        f.Touch(1, 0); // Red carries Blue's
        f.Touch(0, 1); // Blue carries Red's
        Assert.Empty(f.TryCapture(0, [1]));
        Assert.Equal(CtfFlagState.Carried, f.State(1));

        var g = Two(needOwn: false);
        g.Touch(1, 0); g.Touch(0, 1);
        Assert.Equal([1], g.TryCapture(0, [1]));
    }

    [Fact]
    public void capture_sends_the_flag_home()
    {
        var f = Two();
        f.Touch(1, 0);
        Assert.Empty(f.TryCapture(0, [])); // carrying nothing
        Assert.Empty(f.TryCapture(0, [0])); // your own flag is no capture
        Assert.Equal([1], f.TryCapture(0, [1]));
        Assert.Equal(CtfFlagState.Home, f.State(1));
    }

    [Fact]
    public void dropped_flag_returns_after_the_delay_and_never_with_zero()
    {
        var f = Two(returnSec: 30);
        f.Touch(1, 0); f.Dropped(1, T0);
        Assert.Empty(f.Tick(T0.AddSeconds(29)));
        Assert.Equal([1], f.Tick(T0.AddSeconds(30)));
        Assert.Equal(CtfFlagState.Home, f.State(1));

        var never = Two(returnSec: 0);
        never.Touch(1, 0); never.Dropped(1, T0);
        Assert.Empty(never.Tick(T0.AddHours(1)));
        Assert.Equal(CtfFlagState.Dropped, never.State(1));
    }

    [Fact]
    public void reset()
    {
        var f = Two();
        f.Touch(1, 0); f.Touch(0, 1); f.Dropped(0, T0);
        f.Reset();
        Assert.Equal(CtfFlagState.Home, f.State(0));
        Assert.Equal(CtfFlagState.Home, f.State(1));
    }
}
