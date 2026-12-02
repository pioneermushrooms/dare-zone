using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// The Dare HUD protocol on packet type 0x3F (docs/superpowers/plans/2026-11-28-live-hud-timers.md).
public sealed class DareHudTests
{
    [Fact]
    public void timer_set_bytes()
    {
        var b = DareHud.TimerSet(id: 2, paused: false, countsUp: false, ms: 360_000, anchor: 6, dx: -3, dy: 20, style: 1, rgba: 0x11223344, label: "Hold");
        Assert.Equal(new byte[] { 0x3F, 0x01, 2, 0, 0x40, 0x7E, 0x05, 0x00, 6, 0xFD, 0xFF, 20, 0, 1, 0x44, 0x33, 0x22, 0x11, 4, (byte)'H', (byte)'o', (byte)'l', (byte)'d', 0, 0, 0, 0 }, b);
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

    // ---- Phase 5: looks, totals, banner places, map timers and boards ----

    [Fact]
    public void timer_set_appends_the_total()
    {
        var b = DareHud.TimerSet(2, false, false, 5000, 6, 0, 0, 9, 0, "Hold", totalMs: 30_000);
        Assert.Equal(23 + 4, b.Length);
        Assert.Equal(30_000u, BitConverter.ToUInt32(b, 23));
    }

    [Fact]
    public void style_is_look_times_two_plus_large()
    {
        Assert.Equal(9, DareHud.Style(HudLook.Ring, true));
        Assert.Equal(1, DareHud.Style(HudLook.Plain, true));
        Assert.Equal(0, DareHud.Style(HudLook.Plain, false));
        Assert.Equal(12, DareHud.Style(HudLook.Strip, false));
    }

    [Fact]
    public void banner_place_tail_only_when_placed()
    {
        Assert.Equal(10 + 3, DareHud.Banner(3000, 1, 0, "GO!").Length);
        var b = DareHud.Banner(3000, 11, 0, "GO!", (1, -5, -96));
        Assert.Equal(10 + 3 + 5, b.Length);
        Assert.Equal(1, b[13]);
        Assert.Equal(-5, BitConverter.ToInt16(b, 14));
        Assert.Equal(-96, BitConverter.ToInt16(b, 16));
    }

    [Fact]
    public void map_timer_layout()
    {
        var b = DareHud.MapTimerSet(130, paused: false, countsUp: false, ms: 14_000, x: 8200, y: 300, style: 8, rgba: 0x11223344, label: "Hold", totalMs: 30_000);
        Assert.Equal(new byte[] { 0x3F, 6, 130, 0, 0xB0, 0x36, 0, 0, 0x08, 0x20, 0x2C, 0x01, 8, 0x44, 0x33, 0x22, 0x11, 4, (byte)'H', (byte)'o', (byte)'l', (byte)'d', 0x30, 0x75, 0, 0 }, b);
    }

    [Fact]
    public void map_board_layout_and_four_lines_at_most()
    {
        var b = DareHud.MapBoard(128, 16, 32, 0, "Score", [(0xFF0000FFu, "Red 2"), (0x0000FFFFu, "Blue 1")]);
        Assert.Equal(new byte[] { 0x3F, 7, 128, 16, 0, 32, 0, 0, 5, (byte)'S', (byte)'c', (byte)'o', (byte)'r', (byte)'e', 2,
            0xFF, 0, 0, 0xFF, 5, (byte)'R', (byte)'e', (byte)'d', (byte)' ', (byte)'2',
            0xFF, 0xFF, 0, 0, 6, (byte)'B', (byte)'l', (byte)'u', (byte)'e', (byte)' ', (byte)'1' }, b);
        var five = DareHud.MapBoard(128, 0, 0, 0, "", [(1u, "a"), (1u, "b"), (1u, "c"), (1u, "d"), (1u, "e")]);
        Assert.Equal(4, five[9]);
    }

    [Fact]
    public void team_colours_then_white()
    {
        Assert.Equal(0xF87171FFu, DareHud.TeamRgba(0));
        Assert.Equal(0x60A5FAFFu, DareHud.TeamRgba(1));
        Assert.Equal(0x4ADE80FFu, DareHud.TeamRgba(2));
        Assert.Equal(0xFACC15FFu, DareHud.TeamRgba(3));
        Assert.Equal(0xFFFFFFFFu, DareHud.TeamRgba(4));
        Assert.Equal(0xFFFFFFFFu, DareHud.TeamRgba(-1));
    }

    [Fact]
    public void caps_include_map()
    {
        Assert.Equal(8, DareHud.CapMap);
    }
}
