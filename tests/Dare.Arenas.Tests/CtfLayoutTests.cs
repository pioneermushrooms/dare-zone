using System.Text;
using System.Text.Json;
using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// Capture the flag on a map (dare-zone#106): the server takes a classic map's own flags and team regions as well as the
// map editor's labels. tests/ctf-layout-vectors.json is shared with the wizard's tests/js/ctf-layout.test.js.
public sealed class CtfLayoutTests
{
    private const int N = 1024;

    private static HashSet<int> Rect(int x, int y, int w, int h)
    {
        var s = new HashSet<int>();
        for (var yy = y; yy < y + h; yy++) for (var xx = x; xx < x + w; xx++) s.Add(yy * N + xx);
        return s;
    }

    private static JsonElement Vectors()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dare.sln"))) dir = dir.Parent;
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "tests", "ctf-layout-vectors.json"))).RootElement;
    }

    public static IEnumerable<object[]> Cases() =>
        Vectors().GetProperty("cases").EnumerateArray().Select(c => new object[] { c.GetProperty("name").GetString()! });

    private static int? Int(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static MapContents ContentsOf(JsonElement c)
    {
        var regions = new List<MapRegionInfo>();
        foreach (var r in c.GetProperty("regions").EnumerateArray())
        {
            var name = r.GetProperty("name").GetString()!;
            var rect = r.GetProperty("rect").EnumerateArray().Select(v => v.GetInt32()).ToArray();
            MapLabel? label = null;
            if (r.TryGetProperty("label", out var l))
                label = new MapLabel(name, l.GetProperty("kind").GetString()!, Int(l, "team") is { } t ? (short)t : null, null, Int(l, "x") ?? -1, Int(l, "y") ?? -1);
            regions.Add(new MapRegionInfo(name, r.TryGetProperty("base", out var b) && b.GetBoolean(), Rect(rect[0], rect[1], rect[2], rect[3]), label));
        }
        var flags = c.GetProperty("flags").EnumerateArray().Select(f => (f[0].GetInt32(), f[1].GetInt32())).ToList();
        return new MapContents(regions.Where(r => r.Label is not null).Select(r => r.Label!).ToList(), regions, flags);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void the_server_places_bases_and_flags_as_the_wizard_does(string name)
    {
        var c = Vectors().GetProperty("cases").EnumerateArray().First(x => x.GetProperty("name").GetString() == name);
        var plan = CtfLayout.Resolve(c.GetProperty("teams").GetInt32(), ContentsOf(c));
        var expect = c.GetProperty("expect").EnumerateArray().ToList();
        Assert.Equal(expect.Count, plan.Teams.Count);
        for (var t = 0; t < expect.Count; t++)
        {
            var e = expect[t];
            var o = plan.Teams[t];
            Assert.Equal(e.GetProperty("base").GetString(), o.Base?.Name);
            Assert.Equal(e.GetProperty("baseFrom").GetString(), o.Base?.From);
            var spot = e.GetProperty("spot");
            Assert.Equal(spot.ValueKind == JsonValueKind.Null ? null : $"{spot[0].GetInt32()},{spot[1].GetInt32()}", o.Spot is { } s ? $"{s.X},{s.Y}" : null);
            Assert.Equal(e.GetProperty("spotFrom").GetString(), o.Spot?.From);
        }
        Assert.Equal(c.GetProperty("missing").GetString(), CtfLayout.Missing(plan));
        Assert.Equal(c.GetProperty("missing").ValueKind == JsonValueKind.Null, plan.Complete);
    }

    // ---- a classic map as the server reads it from its .lvl ----------------------------------------------------------

    private static byte[] Chunk(string type, byte[] data)
    {
        var pad = (4 - (data.Length & 3)) & 3;
        var b = new byte[8 + data.Length + pad];
        Encoding.ASCII.GetBytes(type).CopyTo(b, 0);
        BitConverter.GetBytes((uint)data.Length).CopyTo(b, 4);
        data.CopyTo(b, 8);
        return b;
    }

    private static void Op(List<byte> o, int op, int n)
    {
        if (n <= 32) o.Add((byte)((op << 6) | (n - 1)));
        else { o.Add((byte)((op << 6) | 32 | ((n - 1) >> 8))); o.Add((byte)((n - 1) & 255)); }
    }

    /// <summary>rTIL for a rectangle: rows skipped, then each row's run, then the rest of the map.</summary>
    private static byte[] RectTiles(int x, int y, int w, int h)
    {
        var o = new List<byte>();
        if (y > 0) Op(o, 2, y);
        for (var r = 0; r < h; r++)
        {
            if (x > 0) Op(o, 0, x);
            Op(o, 1, w);
            if (N - x - w > 0) Op(o, 0, N - x - w);
        }
        if (N - y - h > 0) Op(o, 2, N - y - h);
        return [.. o];
    }

    private static byte[] Region(string name, (int X, int Y, int W, int H) r, bool isBase = false, string? meta = null) =>
        Chunk("REGN", [.. Chunk("rNAM", Encoding.ASCII.GetBytes(name)), .. Chunk("rTIL", RectTiles(r.X, r.Y, r.W, r.H)),
            .. isBase ? Chunk("rBSE", []) : [], .. meta is null ? [] : Chunk("rDGM", Encoding.UTF8.GetBytes(meta))]);

    private static byte[] Tile(int x, int y, int type) => BitConverter.GetBytes((uint)(x | (y << 12) | (type << 24)));

    /// <summary>A .lvl: a BMP header whose u32 at 6 points at the eLVL block, then the tiles.</summary>
    private static byte[] Lvl(byte[][] regions, params byte[][] tiles)
    {
        var body = regions.SelectMany(r => r).ToArray();
        var elvl = new byte[12 + body.Length];
        Encoding.ASCII.GetBytes("elvl").CopyTo(elvl, 0);
        BitConverter.GetBytes((uint)elvl.Length).CopyTo(elvl, 4);
        body.CopyTo(elvl, 12);
        var bmp = new byte[56];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BitConverter.GetBytes((uint)(bmp.Length + elvl.Length)).CopyTo(bmp, 2);
        BitConverter.GetBytes((uint)bmp.Length).CopyTo(bmp, 6);
        return [.. bmp, .. elvl, .. tiles.SelectMany(t => t)];
    }

    private static readonly byte[] Classic = Lvl(
        [Region("Red Base", (100, 500, 20, 20)), Region("Blue Base", (900, 500, 20, 20), isBase: true), Region("Safe", (500, 500, 8, 8))],
        Tile(110, 510, 170), Tile(910, 508, 170), Tile(3, 3, 1));

    [Fact]
    public void the_server_reads_a_maps_regions_tiles_and_flag_tiles()
    {
        var map = MapLabels.ReadMap(Classic);
        Assert.Empty(map.Labels);
        Assert.Equal(["Red Base", "Blue Base", "Safe"], map.Regions.Select(r => r.Name));
        Assert.Equal([false, true, false], map.Regions.Select(r => r.IsBase));
        Assert.Equal(Rect(100, 500, 20, 20), map.Regions[0].Tiles);
        Assert.Equal([(110, 510), (910, 508)], map.FlagTiles);
        Assert.Null(MapLabels.DecodeTiles([0b0100_0000])); // a run that never reaches the end of the map
    }

    [Fact]
    public void a_classic_two_flag_map_is_ready_so_capture_the_flag_runs_active()
    {
        // The server runs its CTF flags (CtfFlagBehavior Active, not Inert) when MissingLabels is null: CtfLayout.Missing.
        var map = MapLabels.ReadMap(Classic);
        var plan = CtfLayout.Resolve(2, map);
        Assert.Null(CtfLayout.Missing(plan));
        var (labels, spots) = CtfLayout.Apply(plan, map.Labels);
        Assert.Equal([new MapLabel("Red Base", "base", 0, null, -1, -1), new MapLabel("Blue Base", "base", 1, null, -1, -1)], labels);
        Assert.Equal((110, 510), spots[0]);
        Assert.Equal((910, 508), spots[1]);
    }

    [Fact]
    public void a_map_with_no_flags_still_asks_for_labels()
    {
        var map = MapLabels.ReadMap(Lvl([Region("Red Base", (100, 500, 20, 20)), Region("Blue Base", (900, 500, 20, 20))], Tile(3, 3, 1)));
        var plan = CtfLayout.Resolve(2, map);
        Assert.Equal("Your map has no flags and a base for Red and a base for Blue. Capture the flag needs a flag spot for Red, a flag spot for Blue.",
            CtfLayout.Missing(plan));
        Assert.Empty(CtfLayout.Apply(plan, map.Labels).Spots);
    }

    [Fact]
    public void labelled_maps_read_as_before()
    {
        var map = MapLabels.ReadMap(Lvl([
            Region("Red base", (100, 100, 10, 10), meta: """{"v":1,"kind":"base","team":0}"""),
            Region("Blue base", (700, 100, 10, 10), meta: """{"v":1,"kind":"base","team":1}"""),
            Region("Red flag", (104, 104, 1, 1), meta: """{"v":1,"kind":"flagspot","team":0,"x":104,"y":104}"""),
            Region("Blue flag", (704, 104, 1, 1), meta: """{"v":1,"kind":"flagspot","team":1,"x":704,"y":104}""")]));
        var plan = CtfLayout.Resolve(2, map);
        Assert.True(plan.Complete);
        var (labels, spots) = CtfLayout.Apply(plan, map.Labels);
        Assert.Equal(map.Labels, labels); // nothing derived
        Assert.Equal((104, 104), spots[0]);
        Assert.Equal((704, 104), spots[1]);
    }

    [Theory]
    [InlineData("Red Base", false, 0)]
    [InlineData("GREEN_home", false, 2)]
    [InlineData("Team0", false, 0)]
    [InlineData("freq 1", false, 1)]
    [InlineData("Base-A", false, 0)]
    [InlineData("side b", false, 1)]
    [InlineData("Team 1", true, 0)]
    [InlineData("Redwood", false, -1)]
    [InlineData("Bored", false, -1)]
    [InlineData("Team 12", false, -1)]
    public void team_names(string name, bool oneBased, int team) => Assert.Equal(team, CtfLayout.TeamOfName(name, oneBased));
}
