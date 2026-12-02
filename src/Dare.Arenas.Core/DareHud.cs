using System.Buffers.Binary;
using System.Text;

namespace Dare.Arenas.Core;

/// <summary>
/// The Dare HUD protocol: game-mode timers and banners our clients (oss-client: browser and native) draw natively.
/// Packet type 0x3F both ways (the server takes client types below 0x40 only; 0x3F is unused by SubspaceServer and
/// Continuum). A client says hello (3F, version 1, capabilities u16) after entering an arena; only those clients
/// get zone messages, so Continuum never sees one. Little-endian; strings are a u8 length and UTF-8, at most 64 bytes.
/// Spec: docs/superpowers/specs/2026-11-28-live-hud-timers-design.md; plan: docs/superpowers/plans/2026-11-28-live-hud-timers.md.
/// Phase 5 (docs/superpowers/specs/2026-11-30-game-mode-phase5-hud-design.md): the style byte is look × 2 + large
/// (<see cref="HudLook"/>; older clients read only "1 = large"), <c>01</c> ends with the timer's total ms, <c>03</c> may
/// end with a place (anchor, dx, dy), <c>06</c> is a timer at a map spot and <c>07</c> a board at a map spot (only to
/// clients with <see cref="CapMap"/>). Older clients stop reading at the old end and ignore unknown kinds.
/// </summary>
public enum HudLook : byte { Plain, Digital, BigCentre, Bar, Ring, Pop, Strip }

public static class DareHud
{
    public const byte Type = 0x3F;
    public const byte Version = 1;
    public const ushort CapTimers = 1, CapBanners = 2;
    /// <summary>The client draws zone tables (experimental extension 128, <see cref="ZoneTable"/>).</summary>
    public const ushort CapTables = 4;
    /// <summary>The client draws timers and boards at map spots (06, 07).</summary>
    public const ushort CapMap = 8;
    private const byte MsgTimerSet = 1, MsgTimerClear = 2, MsgBanner = 3, MsgClearAll = 4, MsgText = 5, MsgMapTimer = 6, MsgMapBoard = 7;
    public const int MaxBoardLines = 4;

    /// <summary>The style byte: look × 2, plus 1 when large.</summary>
    public static byte Style(HudLook look, bool large) => (byte)((byte)look * 2 + (large ? 1 : 0));

    private static readonly uint[] TeamColours = [0xF87171FF, 0x60A5FAFF, 0x4ADE80FF, 0xFACC15FF];

    /// <summary>A team's colour (freq 0-3: Red, Blue, Green, Yellow as the map editor draws them); white otherwise.</summary>
    public static uint TeamRgba(int freq) => freq >= 0 && freq < TeamColours.Length ? TeamColours[freq] : 0xFFFFFFFF;
    private const int MaxText = 64;

    /// <summary>A timer to show (or update): ms left, or ms elapsed when it counts up; the client counts from receipt.</summary>
    public static byte[] TimerSet(byte id, bool paused, bool countsUp, uint ms, byte anchor, short dx, short dy, byte style, uint rgba, string label, uint totalMs = 0)
    {
        var text = Utf8(label);
        var b = new byte[19 + text.Length + 4];
        b[0] = Type; b[1] = MsgTimerSet; b[2] = id;
        b[3] = (byte)((paused ? 1 : 0) | (countsUp ? 2 : 0));
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), ms);
        b[8] = anchor;
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(9), dx);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(11), dy);
        b[13] = style;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(14), rgba);
        b[18] = (byte)text.Length;
        text.CopyTo(b, 19);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(19 + text.Length), totalMs);
        return b;
    }

    public static byte[] TimerClear(byte id) => [Type, MsgTimerClear, id];

    /// <summary>A banner across the screen for <paramref name="ms"/>.</summary>
    public static byte[] Banner(ushort ms, byte style, uint rgba, string text, (byte Anchor, short Dx, short Dy)? place = null)
    {
        var t = Utf8(text);
        var b = new byte[10 + t.Length + (place is null ? 0 : 5)];
        b[0] = Type; b[1] = MsgBanner;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), ms);
        b[4] = style;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(5), rgba);
        b[9] = (byte)t.Length;
        t.CopyTo(b, 10);
        if (place is { } p)
        {
            var at = 10 + t.Length;
            b[at] = p.Anchor;
            BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(at + 1), p.Dx);
            BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(at + 3), p.Dy);
        }
        return b;
    }

    /// <summary>A timer at a map spot (x, y in map pixels, the item's centre); 02 clears it.</summary>
    public static byte[] MapTimerSet(byte id, bool paused, bool countsUp, uint ms, ushort x, ushort y, byte style, uint rgba, string label, uint totalMs)
    {
        var text = Utf8(label);
        var b = new byte[18 + text.Length + 4];
        b[0] = Type; b[1] = MsgMapTimer; b[2] = id;
        b[3] = (byte)((paused ? 1 : 0) | (countsUp ? 2 : 0));
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), ms);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(8), x);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(10), y);
        b[12] = style;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(13), rgba);
        b[17] = (byte)text.Length;
        text.CopyTo(b, 18);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(18 + text.Length), totalMs);
        return b;
    }

    /// <summary>A board at a map spot: a title and up to four lines, each in its own colour; 02 clears it.</summary>
    public static byte[] MapBoard(byte id, ushort x, ushort y, byte style, string title, IReadOnlyList<(uint Rgba, string Text)> lines)
    {
        var t = Utf8(title);
        var rows = lines.Take(MaxBoardLines).Select(l => (l.Rgba, Text: Utf8(l.Text))).ToList();
        var b = new byte[9 + t.Length + 1 + rows.Sum(r => 5 + r.Text.Length)];
        b[0] = Type; b[1] = MsgMapBoard; b[2] = id;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(3), x);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(5), y);
        b[7] = style;
        b[8] = (byte)t.Length;
        t.CopyTo(b, 9);
        var at = 9 + t.Length;
        b[at++] = (byte)rows.Count;
        foreach (var (rgba, text) in rows)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), rgba);
            b[at + 4] = (byte)text.Length;
            text.CopyTo(b, at + 5);
            at += 5 + text.Length;
        }
        return b;
    }

    /// <summary>A line of text that stays on screen until cleared (02, sharing ids with timers): a score line, your lives.</summary>
    public static byte[] Text(byte id, byte anchor, short dx, short dy, byte style, uint rgba, string text)
    {
        var t = Utf8(text);
        var b = new byte[14 + t.Length];
        b[0] = Type; b[1] = MsgText; b[2] = id; b[3] = anchor;
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(4), dx);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(6), dy);
        b[8] = style;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(9), rgba);
        b[13] = (byte)t.Length;
        t.CopyTo(b, 14);
        return b;
    }

    public static byte[] ClearAll() => [Type, MsgClearAll];

    public static bool TryParseHello(ReadOnlySpan<byte> data, out int version, out ushort caps)
    {
        version = 0; caps = 0;
        if (data.Length < 4 || data[0] != Type || data[1] == 0) return false;
        version = data[1];
        caps = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        return true;
    }

    /// <summary>UTF-8, cut to 64 bytes without splitting a character.</summary>
    private static byte[] Utf8(string? s)
    {
        var all = Encoding.UTF8.GetBytes(s ?? "");
        if (all.Length <= MaxText) return all;
        var n = MaxText;
        while (n > 0 && (all[n] & 0xC0) == 0x80) n--; // all[n] would start the next character
        return all[..n];
    }
}
