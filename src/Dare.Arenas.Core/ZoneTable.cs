using System.Text;

namespace Dare.Arenas.Core;

/// <summary>A column of a <see cref="ZoneTable"/>: its heading, width in characters, and whether it's right-aligned.</summary>
public sealed record TableColumn(string Title, byte Width, bool Right = false);

/// <summary>A row: one cell per column, and the command (a chat line such as <c>?rank Kim duel</c>) picking it sends; empty for none.</summary>
public sealed record TableRow(IReadOnlyList<string> Cells, string Command = "");

/// <summary>
/// Experimental client extension 128, zone tables: a window of rows the zone describes and the client draws in its
/// own style (leaderboards, a pilot's ratings, later friends). Nothing in it is about rankings, so it can move under
/// zoneui (ext 4) once that's designed. Sent on packet 0x3F with byte 1 = 0x80, which no Dare HUD message uses, only
/// to clients that set <see cref="DareHud.CapTables"/> in their hello. Everyone else gets the command's chat lines.
/// Spec: docs/superpowers/specs/2026-11-29-match-records-rankings-design.md ("Experimental extension 128").
/// </summary>
public static class ZoneTable
{
    public const byte Ext = 0x80;
    private const byte MsgTable = 1, MsgClose = 2;
    public const int MaxColumns = 8, MaxRows = 40, MaxCell = 48;

    public static byte[] Table(byte id, string title, string foot, IReadOnlyList<TableColumn> columns, IReadOnlyList<TableRow> rows)
    {
        var cols = columns.Take(MaxColumns).ToList();
        var b = new List<byte> { DareHud.Type, Ext, MsgTable, id };
        Str(b, title, 64);
        Str(b, foot, 120);
        b.Add((byte)cols.Count);
        foreach (var c in cols) { Str(b, c.Title, MaxCell); b.Add(c.Width); b.Add(c.Right ? (byte)1 : (byte)0); }
        var list = rows.Take(MaxRows).ToList();
        b.Add((byte)list.Count);
        foreach (var r in list)
        {
            Str(b, r.Command, 200);
            for (var i = 0; i < cols.Count; i++) Str(b, i < r.Cells.Count ? r.Cells[i] : "", MaxCell);
        }
        return b.ToArray();
    }

    public static byte[] Close(byte id) => [DareHud.Type, Ext, MsgClose, id];

    /// <summary>A u8 length and UTF-8, cut to <paramref name="max"/> bytes on a character boundary.</summary>
    private static void Str(List<byte> b, string s, int max)
    {
        var bytes = Encoding.UTF8.GetBytes(s ?? "");
        var n = Math.Min(bytes.Length, Math.Min(max, 255));
        while (n > 0 && n < bytes.Length && (bytes[n] & 0xC0) == 0x80) n--;
        b.Add((byte)n);
        b.AddRange(bytes.AsSpan(0, n).ToArray());
    }
}
