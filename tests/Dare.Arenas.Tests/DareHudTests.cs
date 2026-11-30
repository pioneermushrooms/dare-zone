using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// The Dare HUD protocol on packet type 0x3F (docs/superpowers/plans/2026-11-28-live-hud-timers.md).
public sealed class DareHudTests
{
    [Fact]
    public void timer_set_bytes()
    {
        var b = DareHud.TimerSet(id: 2, paused: false, countsUp: false, ms: 360_000, anchor: 6, dx: -3, dy: 20, style: 1, rgba: 0x11223344, label: "Hold");
        Assert.Equal(new byte[] { 0x3F, 0x01, 2, 0, 0x40, 0x7E, 0x05, 0x00, 6, 0xFD, 0xFF, 20, 0, 1, 0x44, 0x33, 0x22, 0x11, 4, (byte)'H', (byte)'o', (byte)'l', (byte)'d' }, b);
    }

    [Fact]
    public void text_bytes()
    {
        // the same bytes oss-client's dare_hud tests read
        Assert.Equal(new byte[] { 0x3F, 5, 3, 6, 0xFD, 0xFF, 20, 0, 1, 0x44, 0x33, 0x22, 0x11, 5, (byte)'R', (byte)'e', (byte)'d', (byte)' ', (byte)'2' },
            DareHud.Text(3, 6, -3, 20, 1, 0x11223344, "Red 2"));
    }

    [Fact]
    public void flags_mark_paused_and_counting_up()
    {
        Assert.Equal(3, DareHud.TimerSet(1, paused: true, countsUp: true, 0, 0, 0, 0, 0, 0, "")[3]);
    }

    [Fact]
    public void clear_banner_and_clear_all_bytes()
    {
        Assert.Equal(new byte[] { 0x3F, 0x02, 7 }, DareHud.TimerClear(7));
        Assert.Equal(new byte[] { 0x3F, 0x03, 0xB8, 0x0B, 1, 0xFF, 0, 0, 0xFF, 3, (byte)'G', (byte)'O', (byte)'!' }, DareHud.Banner(3000, 1, 0xFF0000FF, "GO!"));
        Assert.Equal(new byte[] { 0x3F, 0x04 }, DareHud.ClearAll());
    }

    [Fact]
    public void text_is_cut_to_64_bytes_on_a_character_boundary()
    {
        var b = DareHud.Banner(1000, 0, 0, new string('é', 40)); // 80 bytes of UTF-8
        Assert.Equal(64, b[9]);
        Assert.Equal(10 + 64, b.Length);
    }

    [Fact]
    public void hello_parses_and_short_or_wrong_ones_are_refused()
    {
        Assert.True(DareHud.TryParseHello(new byte[] { 0x3F, 1, 3, 0 }, out var v, out var caps));
        Assert.Equal(1, v); Assert.Equal(3, caps);
        Assert.False(DareHud.TryParseHello(new byte[] { 0x3F, 1, 3 }, out _, out _));
        Assert.False(DareHud.TryParseHello(new byte[] { 0x3E, 1, 3, 0 }, out _, out _));
        Assert.False(DareHud.TryParseHello(new byte[] { 0x3F, 0, 3, 0 }, out _, out _));
    }
}
