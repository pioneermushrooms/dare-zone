using System.Buffers.Binary;
using Dare.Arenas.Core;
using Microsoft.Data.Sqlite;

namespace Dare.Arenas.Tests;

// Map objects (PNG strips of square frames) in the Foundry: detected from their size, shared, and kept
// in the keeper's Armory (kind "object"), which never wears them.
public sealed class GalleryObjectsTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-gallery-objects-{Guid.NewGuid():N}.db");
    private readonly AccountStore _s;
    private readonly Account _dare, _kim;

    public GalleryObjectsTests()
    {
        _s = new AccountStore(_db, () => new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
        _dare = Signup("dare");
        _kim = Signup("kim");
    }

    private Account Signup(string name)
    {
        Assert.True(_s.StartSignup(name, "hunter22pw", $"{name}@example.com", out var code).Ok);
        Assert.True(_s.VerifySignup($"{name}@example.com", code, out var a).Ok);
        return a!;
    }

    public void Dispose()
    {
        _s.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm", _db + "-journal" })
            try { File.Delete(f); } catch { }
    }

    private static byte[] Png(uint w, uint h, byte mark = 0, int pad = 64)
    {
        var b = new byte[33 + pad];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(b, 0);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(8), 13);
        "IHDR"u8.CopyTo(b.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(16), w);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(20), h);
        b[^1] = mark;
        return b;
    }

    [Theory]
    [InlineData(2880, 144, 20)] // the stock Escort beacon: 20 frames of 144
    [InlineData(144, 144, 1)]
    [InlineData(640, 16, 40)]
    [InlineData(4096, 256, 16)]
    public void A_strip_of_square_frames_is_a_map_object(int w, int h, int frames)
    {
        Assert.True(MapObjectFile.IsStrip(w, h));
        Assert.Equal(frames, MapObjectFile.Frames(w, h));
        Assert.Null(MapObjectFile.Check(Png((uint)w, (uint)h)));
    }

    [Theory]
    [InlineData(2300, 144)] // frames not square
    [InlineData(150, 15)]   // frames too small
    [InlineData(300, 300)]  // frames too big
    [InlineData(656, 16)]   // 41 frames
    public void Anything_else_is_not(int w, int h)
    {
        Assert.False(MapObjectFile.IsStrip(w, h));
        Assert.Equal(0, MapObjectFile.Frames(w, h));
        Assert.Contains("strip of square frames", MapObjectFile.Check(Png((uint)w, (uint)h)));
    }

    [Fact]
    public void Map_objects_are_png_and_at_most_512_KB()
    {
        var bmp = new byte[2304 * 144 + 1078];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BitConverter.GetBytes(2304).CopyTo(bmp, 18);
        BitConverter.GetBytes(144).CopyTo(bmp, 22);
        Assert.Equal("Save map objects as PNG.", MapObjectFile.Check(bmp));
        Assert.False(MapObjectFile.Looks(bmp));
        Assert.Contains("512 KB", MapObjectFile.Check(Png(2304, 144, pad: MapObjectFile.MaxBytes)));
        Assert.False(MapObjectFile.IsStrip(4352, 256)); // wider than the game takes
    }

    [Fact]
    public void The_foundry_detects_a_strip_as_a_map_object_and_the_armory_keeps_it_unworn()
    {
        Assert.Equal(["object"], AccountStore.DetectGalleryKinds(Png(2304, 144), out _, out _, out _));
        var kind = AccountStore.FindGalleryKind("object")!;
        Assert.Equal(("Map object", "Map objects", "armory"), (kind.Label, kind.Group, kind.Save));

        var shared = _s.AddGalleryItem(_dare.Id, null, 0, "Escort beacon", "escort", null, "uploaded", Png(2304, 144, 7));
        Assert.True(shared.Ok, shared.Message);
        Assert.True(_s.SaveGalleryItem(_kim.Id, shared.Id).Ok);
        var item = Assert.Single(_s.Armory(_kim.Id).Items);
        Assert.Equal(("object", "Escort beacon"), (item.Kind, item.Name));
        Assert.True(_s.Gallery(_kim.Id, kind: "object").Items.Single().Have);
        Assert.False(_s.SaveGalleryItem(_kim.Id, shared.Id).Ok); // already in the Armory

        var worn = _s.SetArmorySlot(_kim.Id, "object", 0, item.Id);
        Assert.False(worn.Ok);
        Assert.Contains("aren't worn", worn.Message);
    }

    [Fact]
    public void A_stock_sheet_shaped_like_a_strip_stays_that_sheet_unless_map_object_is_chosen()
    {
        // 112×16 is seven 16-pixel frames, and the bullet hit sheet: shared without a kind, it's the bullet hit.
        Assert.Equal(["explode0", "object"], AccountStore.DetectGalleryKinds(Png(112, 16), out _, out _, out _));
        var hit = _s.AddGalleryItem(_dare.Id, null, 0, "Hit", null, null, "uploaded", Png(112, 16, 1));
        Assert.True(hit.Ok, hit.Message);
        Assert.Equal("explode0", _s.Gallery(_dare.Id).Items.Single().Kind);
        // 160×16 is also prizes, shield, super and warp point: those are asked about, the map object listed last.
        var kinds = AccountStore.DetectGalleryKinds(Png(160, 16), out _, out _, out _);
        Assert.Equal("object", kinds[^1]);
        Assert.False(_s.AddGalleryItem(_dare.Id, null, 0, "Coin", null, null, "uploaded", Png(160, 16, 3)).Ok);
        Assert.True(_s.AddGalleryItem(_dare.Id, "object", 0, "Coin", null, null, "uploaded", Png(160, 16, 3)).Ok);
    }

    [Theory]
    [InlineData(160, 16)]  // prizes, shield, super, warp point
    [InlineData(112, 16)]  // the bullet hit
    [InlineData(384, 192)]
    public void A_stock_size_over_the_sheet_limit_is_a_map_object_only_when_chosen(int w, int h)
    {
        // over 256 KB the stock sheet refuses it, but it's still under the map object's 512 KB
        var big = Png((uint)w, (uint)h, 5, pad: AccountStore.MaxGalleryImageBytes + 1024);
        Assert.Equal(["object"], AccountStore.DetectGalleryKinds(big, out _, out _, out _));
        var auto = _s.AddGalleryItem(_dare.Id, null, 0, "Big", null, null, "uploaded", big);
        Assert.False(auto.Ok);
        Assert.Contains("choose Map object", auto.Message);
        Assert.Equal(["object"], auto.Choices);
        Assert.Empty(_s.Gallery(_dare.Id).Items);
        var chosen = _s.AddGalleryItem(_dare.Id, "object", 0, "Big", null, null, "uploaded", big);
        Assert.True(chosen.Ok, chosen.Message);
        Assert.Equal("object", _s.Gallery(_dare.Id).Items.Single().Kind);
    }

    [Fact]
    public void An_armory_object_can_be_shared_to_the_foundry()
    {
        Assert.True(_s.AddArmoryItem(_dare.Id, "object", "Beacon", "uploaded", Png(1440, 144, 9), out var id).Ok);
        Assert.False(_s.AddArmoryItem(_dare.Id, "object", "Bad", "uploaded", Png(1440, 140), out _).Ok);
        var r = _s.AddGalleryFromSaved(_dare.Id, "armory", id, null, 0, null, null);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("object", _s.Gallery(_dare.Id).Items.Single().Kind);
    }
}
