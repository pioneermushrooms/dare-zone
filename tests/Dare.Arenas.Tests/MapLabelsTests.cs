using System.Text;
using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// Game labels (bases, flag spots...) as the map editor writes them: eLVL REGN regions with our rDGM JSON chunk.
public sealed class MapLabelsTests
{
    private static byte[] Chunk(string type, byte[] data)
    {
        var pad = (4 - (data.Length & 3)) & 3;
        var b = new byte[8 + data.Length + pad];
        Encoding.ASCII.GetBytes(type).CopyTo(b, 0);
        BitConverter.GetBytes((uint)data.Length).CopyTo(b, 4);
        data.CopyTo(b, 8);
        return b;
    }

    private static byte[] Region(string name, string? meta) =>
        Chunk("REGN", [.. Chunk("rNAM", Encoding.ASCII.GetBytes(name)), .. meta is null ? [] : Chunk("rDGM", Encoding.UTF8.GetBytes(meta))]);

    /// <summary>A .lvl: a 54-byte BMP header whose u32 at 6 points at the eLVL block, then tiles.</summary>
    internal static byte[] Lvl(params byte[][] regions)
    {
        var body = regions.SelectMany(r => r).ToArray();
        var elvl = new byte[12 + body.Length];
        Encoding.ASCII.GetBytes("elvl").CopyTo(elvl, 0);
        BitConverter.GetBytes((uint)elvl.Length).CopyTo(elvl, 4);
        body.CopyTo(elvl, 12);
        var bmp = new byte[56]; // 54 rounded up to 4
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BitConverter.GetBytes((uint)(bmp.Length + elvl.Length)).CopyTo(bmp, 2);
        BitConverter.GetBytes((uint)bmp.Length).CopyTo(bmp, 6);
        return [.. bmp, .. elvl, 1, 2, 3, 4]; // a tile after it
    }

    [Fact]
    public void reads_our_labels_from_the_elvl()
    {
        var labels = MapLabels.Read(Lvl(
            Region("Red base", """{"v":1,"kind":"base","team":0}"""),
            Region("Blue flag", """{"v":1,"kind":"flagspot","team":1,"x":500,"y":512}""")));
        Assert.Equal([new MapLabel("Red base", "base", 0, null, -1, -1), new MapLabel("Blue flag", "flagspot", 1, null, 500, 512)], labels);
    }

    [Fact]
    public void skips_regions_without_our_chunk_or_bad_json()
    {
        var labels = MapLabels.Read(Lvl(Region("plain", null), Region("broken", "{nope"), Region("old", """{"v":2,"kind":"base"}"""),
            Region("ok", """{"v":1,"kind":"area","index":3}""")));
        Assert.Equal([new MapLabel("ok", "area", null, 3, -1, -1)], labels);
    }

    [Fact]
    public void a_plain_lvl_has_no_labels()
    {
        Assert.Empty(MapLabels.Read([1, 2, 3, 4, 5, 6, 7, 8]));
        var noElvl = new byte[60]; noElvl[0] = (byte)'B'; noElvl[1] = (byte)'M';
        BitConverter.GetBytes(56u).CopyTo(noElvl, 2);
        Assert.Empty(MapLabels.Read(noElvl));
        var cut = Lvl(Region("Red base", """{"v":1,"kind":"base","team":0}"""));
        Assert.Empty(MapLabels.Read(cut.AsSpan(0, 70))); // cut mid-chunk: nothing, no throw
    }

    [Fact]
    public void team_names()
    {
        Assert.Equal("Red", MapLabels.TeamName(0));
        Assert.Equal("Yellow", MapLabels.TeamName(3));
        Assert.Equal("Freq 7", MapLabels.TeamName(7));
    }
}
