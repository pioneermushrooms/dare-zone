using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace Dare.Arenas.Core;

/// <summary>
/// A game label from the map editor (Phase 3): a base, flag spot, spawn or area. Team is the label's team index
/// (0-3 = freq 0-3), X/Y the point or tile for point labels and flag spots (-1 otherwise).
/// </summary>
public sealed record MapLabel(string Name, string Kind, short? Team, int? Index, int X, int Y);

/// <summary>
/// Reads the game labels out of a .lvl: eLVL REGN regions carrying our rDGM JSON chunk ({"v":1,"kind":...}).
/// Same layout as the editor's tiles.js (LvlFile.split) and elvl.js. Never throws; returns what it could read.
/// Spec: docs/superpowers/specs/2026-11-29-game-mode-phase4-rules-design.md.
/// </summary>
public static class MapLabels
{
    private static readonly string[] Teams = ["Red", "Blue", "Green", "Yellow"];

    public static string TeamName(short freq) => freq >= 0 && freq < Teams.Length ? Teams[freq] : $"Freq {freq}";

    public static IReadOnlyList<MapLabel> Read(ReadOnlySpan<byte> lvl)
    {
        var list = new List<MapLabel>();
        var elvl = Elvl(lvl);
        if (elvl.Length < 12) return list;
        foreach (var (type, data) in Chunks(elvl[12..]))
            if (type == "REGN" && Region(data) is { } label) list.Add(label);
        return list;
    }

    private static ReadOnlySpan<byte> Elvl(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 54 && b[0] == 'B' && b[1] == 'M')
        {
            var end = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(b[2..]), (uint)b.Length);
            var at = BinaryPrimitives.ReadUInt32LittleEndian(b[6..]);
            if (at == 0 || at + 12 > end || !b.Slice((int)at, 4).SequenceEqual("elvl"u8)) return [];
            return Sized(b[(int)at..end]);
        }
        return b.Length >= 12 && b[..4].SequenceEqual("elvl"u8) ? Sized(b) : [];
    }

    private static ReadOnlySpan<byte> Sized(ReadOnlySpan<byte> elvl) =>
        elvl[..(int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(elvl[4..]), (uint)elvl.Length)];

    private static List<(string Type, byte[] Data)> Chunks(ReadOnlySpan<byte> b)
    {
        var list = new List<(string, byte[])>();
        var p = 0;
        while (p + 8 <= b.Length)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(b[(p + 4)..]);
            if (size > b.Length - p - 8) break;
            list.Add((Encoding.ASCII.GetString(b.Slice(p, 4)), b.Slice(p + 8, (int)size).ToArray()));
            p += 8 + (int)size + (int)((4 - (size & 3)) & 3);
        }
        return list;
    }

    private static MapLabel? Region(byte[] data)
    {
        string name = "";
        JsonElement? meta = null;
        foreach (var (type, d) in Chunks(data))
        {
            if (type == "rNAM") name = Encoding.ASCII.GetString(d);
            else if (type == "rDGM")
            {
                try { using var doc = JsonDocument.Parse(d); meta = doc.RootElement.Clone(); }
                catch (JsonException) { return null; }
            }
        }
        if (meta is not { ValueKind: JsonValueKind.Object } m || Int(m, "v") != 1
            || !m.TryGetProperty("kind", out var k) || k.ValueKind != JsonValueKind.String) return null;
        return new MapLabel(name, k.GetString()!, Int(m, "team") is { } t ? (short)t : null, Int(m, "index"), Int(m, "x") ?? -1, Int(m, "y") ?? -1);
    }

    private static int? Int(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
}
