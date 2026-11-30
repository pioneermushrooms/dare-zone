using System.Buffers.Binary;
using System.Text;

namespace Dare.Arenas.Core;

/// <summary>
/// The Dare HUD protocol: game-mode timers and banners our clients (oss-client: browser and native) draw natively.
/// Packet type 0x3F both ways (the server takes client types below 0x40 only; 0x3F is unused by SubspaceServer and
/// Continuum). A client says hello (3F, version 1, capabilities u16) after entering an arena; only those clients
/// get zone messages, so Continuum never sees one. Little-endian; strings are a u8 length and UTF-8, at most 64 bytes.
/// Spec: docs/superpowers/specs/2026-11-28-live-hud-timers-design.md; plan: docs/superpowers/plans/2026-11-28-live-hud-timers.md.
/// </summary>
public static class DareHud
{
    public const byte Type = 0x3F;
    public const byte Version = 1;
    public const ushort CapTimers = 1, CapBanners = 2;
    /// <summary>The client draws zone tables (experimental extension 128, <see cref="ZoneTable"/>).</summary>
    public const ushort CapTables = 4;
    private const byte MsgTimerSet = 1, MsgTimerClear = 2, MsgBanner = 3, MsgClearAll = 4, MsgText = 5;
    private const int MaxText = 64;

    /// <summary>A timer to show (or update): ms left, or ms elapsed when it counts up; the client counts from receipt.</summary>
    public static byte[] TimerSet(byte id, bool paused, bool countsUp, uint ms, byte anchor, short dx, short dy, byte style, uint rgba, string label)
    {
        var text = Utf8(label);
        var b = new byte[19 + text.Length];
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
        return b;
    }

    public static byte[] TimerClear(byte id) => [Type, MsgTimerClear, id];

    /// <summary>A banner across the screen for <paramref name="ms"/>.</summary>
    public static byte[] Banner(ushort ms, byte style, uint rgba, string text)
    {
        var t = Utf8(text);
        var b = new byte[10 + t.Length];
        b[0] = Type; b[1] = MsgBanner;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), ms);
        b[4] = style;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(5), rgba);
        b[9] = (byte)t.Length;
        t.CopyTo(b, 10);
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
