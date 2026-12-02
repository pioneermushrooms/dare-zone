using Dare.Arenas.Core.Scripting;
using Xunit;

namespace Dare.Arenas.Tests;

public class ScriptZoneLoadTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Under_the_limit_says_nothing()
    {
        var z = new ScriptZoneLoad();
        Assert.Null(z.Check(T0, [("#a", 60), ("#b", 40)])); // exactly 100 is fine
        Assert.Null(z.Check(T0, []));
    }

    [Fact]
    public void Over_the_limit_names_the_top_three_busiest_first()
    {
        var z = new ScriptZoneLoad();
        var line = z.Check(T0, [("#a", 10), ("#b", 50), ("#c", 30), ("#d", 20), ("#e", 5)]);
        Assert.Equal("Arena scripts used 115 ms in a second (limit 100); busiest: #b 50 ms, #c 30 ms, #d 20 ms.", line);
    }

    [Fact]
    public void Warns_at_most_once_a_minute()
    {
        var z = new ScriptZoneLoad();
        var busy = new[] { ("#a", 120.0) };
        Assert.NotNull(z.Check(T0, busy));
        Assert.Null(z.Check(T0.AddSeconds(59), busy));
        Assert.NotNull(z.Check(T0.AddSeconds(60), busy));
    }

    [Fact]
    public void A_quiet_second_does_not_use_up_the_minute()
    {
        var z = new ScriptZoneLoad();
        Assert.Null(z.Check(T0, [("#a", 10)]));
        Assert.NotNull(z.Check(T0.AddSeconds(1), [("#a", 200)]));
    }
}
