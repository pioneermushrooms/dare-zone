using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace Dare.Arenas.Core;

/// <summary>
/// A game label from the map editor (Phase 3): a base, flag spot, spawn or area. Team is the label's team index
/// (0-3 = freq 0-3), X/Y the point or tile for point labels and flag spots (-1 otherwise).
/// </summary>
public sealed record MapLabel(string Name, string Kind, short? Team, int? Index, int X, int Y);

/// <summary>An eLVL region of a map: its name, whether it is marked a base (rBSE), its tiles (y * 1024 + x) and,
/// for one the map editor labelled, the label.</summary>
public sealed record MapRegionInfo(string Name, bool IsBase, IReadOnlySet<int> Tiles, MapLabel? Label);

/// <summary>What a map holds for game rules: its labels, every region (labelled or not) and its flag tiles (170).</summary>
public sealed record MapContents(IReadOnlyList<MapLabel> Labels, IReadOnlyList<MapRegionInfo> Regions, IReadOnlyList<(int X, int Y)> FlagTiles);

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

    /// <summary>The map's labels, all its regions with their tiles, and its flag tiles. Never throws.</summary>
    public static MapContents ReadMap(ReadOnlySpan<byte> lvl)
    {
        var labels = new List<MapLabel>();
        var regions = new List<MapRegionInfo>();
        var elvl = Elvl(lvl);
        if (elvl.Length >= 12)
            foreach (var (type, data) in Chunks(elvl[12..]))
            {
                if (type != "REGN") continue;
                var label = Region(data);
                if (label is not null) labels.Add(label);
                regions.Add(RegionInfo(data, label));
            }
        return new MapContents(labels, regions, FlagTiles(lvl));
    }

    /// <summary>The [x, y] of the map's flag tiles (type 170): the tile list after the BMP (or the whole file without one).</summary>
    private static List<(int X, int Y)> FlagTiles(ReadOnlySpan<byte> b)
    {
        var list = new List<(int, int)>();
        var p = 0;
        if (b.Length >= 6 && b[0] == 'B' && b[1] == 'M') p = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(b[2..]), (uint)b.Length);
        for (; p + 4 <= b.Length; p += 4)
        {
            var v = BinaryPrimitives.ReadUInt32LittleEndian(b[p..]);
            int x = (int)(v & 0xFFF), y = (int)((v >> 12) & 0xFFF);
            if (v >> 24 == 170 && x < 1024 && y < 1024) list.Add((x, y));
        }
        return list;
    }

    private static MapRegionInfo RegionInfo(byte[] data, MapLabel? label)
    {
        string name = "";
        var isBase = false;
        IReadOnlySet<int> tiles = new HashSet<int>();
        foreach (var (type, d) in Chunks(data))
        {
            if (type == "rNAM") name = Encoding.ASCII.GetString(d);
            else if (type == "rBSE") isBase = true;
            else if (type == "rTIL") tiles = DecodeTiles(d) ?? new HashSet<int>();
        }
        return new MapRegionInfo(name, isBase, tiles, label);
    }

    /// <summary>rTIL's run-length tiles, as the server and elvl.js decode them; null where the server would refuse them.</summary>
    public static HashSet<int>? DecodeTiles(ReadOnlySpan<byte> src)
    {
        const int N = 1024;
        var set = new HashSet<int>();
        int i = 0, cx = 0, cy = 0, lastRow = -1;
        var lastRowData = new List<(int X, int W)>();
        while (i < src.Length)
        {
            if (cx < 0 || cx > N - 1 || cy < 0 || cy > N - 1) return null;
            var b = src[i++];
            var op = (b & 192) >> 6;
            int n;
            if ((b & 32) == 0) n = (b & 31) + 1;
            else { if (i >= src.Length) return null; n = (((b & 3) << 8) | src[i++]) + 1; }
            switch (op)
            {
                case 0: cx += n; break;
                case 1:
                    if (cy != lastRow) { lastRowData = []; lastRow = cy; }
                    lastRowData.Add((cx, n));
                    for (var k = 0; k < n; k++) set.Add(cy * N + cx + k);
                    cx += n;
                    break;
                case 2: if (cx != 0) return null; cy += n; break;
                case 3:
                    if (cx != 0 || cy == 0) return null;
                    for (var r = 0; r < n; r++) foreach (var (x0, w) in lastRowData) for (var k = 0; k < w; k++) set.Add((cy + r) * N + x0 + k);
                    cy += n; lastRow = cy - 1;
                    break;
            }
            if (cx == N) { cx = 0; cy++; }
        }
        return i == src.Length && cy == N ? set : null;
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
