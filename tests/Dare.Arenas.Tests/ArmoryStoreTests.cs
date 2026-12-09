using System.Buffers.Binary;
using Dare.Arenas.Core;
using Microsoft.Data.Sqlite;

namespace Dare.Arenas.Tests;

// Each pilot name's armory: weapon sheets at the stock size, worn by every ship or one ship's shots.
public sealed class ArmoryStoreTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-armory-{Guid.NewGuid():N}.db");
    private AccountStore _s;
    private readonly Account _dare;
    private readonly Account _other;

    public ArmoryStoreTests()
    {
        _s = Open();
        Assert.True(_s.StartSignup("dare", "hunter22pw", "dare@example.com", out var code).Ok);
        Assert.True(_s.VerifySignup("dare@example.com", code, out var a).Ok);
        _dare = a!;
        Assert.True(_s.StartSignup("other", "hunter22pw", "other@example.com", out code).Ok);
        Assert.True(_s.VerifySignup("other@example.com", code, out a).Ok);
        _other = a!;
    }

    private AccountStore Open() => new(_db, () => new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        _s.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm", _db + "-journal" })
            try { File.Delete(f); } catch { }
    }

    private static byte[] Png(uint w, uint h, byte mark = 0)
    {
        var b = new byte[33 + 64];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(b, 0);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(8), 13);
        "IHDR"u8.CopyTo(b.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(16), w);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(20), h);
        b[^1] = mark;
        return b;
    }

    [Fact]
    public void add_apply_per_ship_and_remove()
    {
        Assert.True(_s.AddArmoryItem(_dare.Id, "Bombs", "Plasma", "generated", Png(160, 208, 1), out var plasma).Ok);
        Assert.True(_s.AddArmoryItem(_dare.Id, "bombs", "", "random", Png(160, 208, 2), out var spare).Ok);
        Assert.True(_s.AddArmoryItem(_dare.Id, "repel", "Ring", "uploaded", Png(480, 192), out var ring).Ok);
        var (items, slots) = _s.Armory(_dare.Id);
        Assert.Equal(["Plasma", "Bombs", "Ring"], items.Select(i => i.Name));
        Assert.Equal("bombs", items[0].Kind);
        Assert.All(slots.Values, row => Assert.Equal(9, row.Length));

        Assert.True(_s.SetArmorySlot(_dare.Id, "bombs", 0, plasma).Ok); // every ship
        Assert.True(_s.SetArmorySlot(_dare.Id, "bombs", 3, spare).Ok); // the Spider's shots
        Assert.True(_s.SetArmorySlot(_dare.Id, "repel", 0, ring).Ok);
        Assert.False(_s.SetArmorySlot(_dare.Id, "repel", 2, ring).Ok); // repel isn't per ship
        Assert.False(_s.SetArmorySlot(_dare.Id, "mines", 0, plasma).Ok); // a bomb sheet on mines
        Assert.False(_s.SetArmorySlot(_dare.Id, "bombs", 9, plasma).Ok);
        Assert.False(_s.SetArmorySlot(_other.Id, "bombs", 0, plasma).Ok); // not theirs
        slots = _s.Armory(_dare.Id).Slots;
        Assert.Equal([plasma, 0, 0, spare, 0, 0, 0, 0, 0], slots["bombs"]);
        Assert.Equal(ring, slots["repel"][0]);
        Assert.Equal(Png(160, 208, 2), _s.ArmoryImage(_dare.Id, spare));
        Assert.Null(_s.ArmoryImage(_other.Id, spare));

        Assert.True(_s.SetArmorySlot(_dare.Id, "bombs", 3, 0).Ok);
        Assert.Equal(0, _s.Armory(_dare.Id).Slots["bombs"][3]);
        Assert.True(_s.RemoveArmoryItem(_dare.Id, plasma).Ok);
        Assert.Equal(0, _s.Armory(_dare.Id).Slots["bombs"][0]); // taken off with it
        Assert.False(_s.RemoveArmoryItem(_other.Id, ring).Ok);
        Assert.Empty(_s.Armory(_other.Id).Items);
    }

    [Fact]
    public void rename_an_item_keeps_it_worn()
    {
        Assert.True(_s.AddArmoryItem(_dare.Id, "bombs", "Plasma", "generated", Png(160, 208, 1), out var plasma).Ok);
        Assert.True(_s.SetArmorySlot(_dare.Id, "bombs", 0, plasma).Ok);
        var r = _s.RenameArmoryItem(_dare.Id, plasma, "  Green\u0001 plasma  ");
        Assert.True(r.Ok);
        Assert.Equal("Renamed to Green plasma.", r.Message);
        Assert.Equal("Green plasma", _s.Armory(_dare.Id).Items.Single().Name);
        Assert.Equal(plasma, _s.Armory(_dare.Id).Slots["bombs"][0]); // still worn
        Assert.True(_s.RenameArmoryItem(_dare.Id, plasma, new string('x', 99)).Ok); // cut to the longest name
        Assert.False(_s.RenameArmoryItem(_dare.Id, plasma, "   ").Ok); // a name is needed
        Assert.False(_s.RenameArmoryItem(_other.Id, plasma, "Mine now").Ok); // not theirs
        Assert.False(_s.RenameArmoryItem(_dare.Id, 9999, "Nothing").Ok);
        Assert.Equal(new string('x', AccountStore.MaxShipNameLength), _s.Armory(_dare.Id).Items.Single().Name);
    }

    [Fact]
    public void sheets_keep_the_stock_layout()
    {
        Assert.False(_s.AddArmoryItem(_dare.Id, "bombs", "x", "uploaded", Png(320, 416), out _).Ok);
        Assert.False(_s.AddArmoryItem(_dare.Id, "bullets", "x", "uploaded", Png(160, 208), out _).Ok);
        Assert.False(_s.AddArmoryItem(_dare.Id, "prizes", "x", "uploaded", Png(320, 32), out _).Ok); // items keep the stock size too
        Assert.False(_s.AddArmoryItem(_dare.Id, "tiles", "x", "uploaded", Png(304, 160), out _).Ok); // tilesets are kept elsewhere
        Assert.False(_s.AddArmoryItem(_dare.Id, "bombs", "x", "stolen", Png(160, 208), out _).Ok);
        Assert.False(_s.AddArmoryItem(_dare.Id, "bombs", "x", "uploaded", new byte[AccountStore.MaxArmoryImageBytes + 1], out _).Ok);
        foreach (var k in AccountStore.ArmoryKinds.Where(k => k.Name is not ("banner" or "object"))) // a banner is a 12×8 BMP (BannerTests); a map object any strip (GalleryObjectsTests)
            Assert.True(_s.AddArmoryItem(_dare.Id, k.Name, k.Label, "uploaded", Png((uint)k.Width, (uint)k.Height), out _).Ok, k.Name);
    }

    // Option A: one Armory. Every picture an arena can replace (but ships, kept apart) is a kind here,
    // listed under the arena editor's own section, with Random only where the generator has a look.
    [Fact]
    public void every_replaceable_graphic_has_a_home_in_the_armory()
    {
        foreach (var slot in GameGraphics.Slots.Where(s => GameGraphics.ShipIndex(s.Name) == 0))
        {
            var k = AccountStore.FindArmoryKind(slot.Name);
            Assert.NotNull(k);
            Assert.Equal((slot.Label, slot.Group), (k!.Label, k.Group));
        }
        Assert.Equal("recolor", AccountStore.FindArmoryKind("goal")!.RandomMode); // drawn: no procedural look of its own
        Assert.Equal("new", AccountStore.FindArmoryKind("explode1")!.RandomMode);
        Assert.False(AccountStore.FindArmoryKind("gradient")!.Prompt);
        Assert.Equal("Banners", AccountStore.FindArmoryKind("banner")!.Group);
        Assert.Null(AccountStore.FindArmoryKind("ship1"));
    }

    [Fact]
    public void the_armory_is_bounded()
    {
        for (var i = 0; i < AccountStore.MaxArmoryItems; i++)
            Assert.True(_s.AddArmoryItem(_dare.Id, "shrapnel", $"s{i}", "random", Png(80, 48), out _).Ok);
        Assert.False(_s.AddArmoryItem(_dare.Id, "shrapnel", "one more", "random", Png(80, 48), out _).Ok);
        Assert.True(_s.AddArmoryItem(_other.Id, "shrapnel", "theirs", "random", Png(80, 48), out _).Ok);
    }

    [Fact]
    public void weapon_pictures_saved_before_the_armory_move_into_it()
    {
        _s.Dispose();
        SqliteConnection.ClearAllPools();
        // As an older server would have saved them.
        using (var c = new SqliteConnection($"Data Source={_db}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO pilot_graphics(account_id, slot, image, updated) VALUES($a, 'bombs', $p, 'then'), ($a, 'mines', $bad, 'then'), ($a, 'prizes', $prize, 'then')";
            cmd.Parameters.AddWithValue("$a", _dare.Id);
            cmd.Parameters.AddWithValue("$p", Png(160, 208, 7));
            cmd.Parameters.AddWithValue("$bad", Png(32, 32));
            cmd.Parameters.AddWithValue("$prize", Png(160, 16, 3));
            cmd.ExecuteNonQuery();
        }
        _s = Open();
        var (items, slots) = _s.Armory(_dare.Id);
        Assert.Equal([("bombs", "Bombs"), ("prizes", "Greens")], items.Select(i => (i.Kind, i.Name)));
        var bombs = items[0];
        Assert.Equal(bombs.Id, slots["bombs"][0]);
        Assert.Equal(Png(160, 208, 7), _s.ArmoryImage(_dare.Id, bombs.Id));
        Assert.Null(_s.PilotGraphic(_dare.Id, "bombs"));
        Assert.Equal(items[1].Id, slots["prizes"][0]); // items move too, worn as before
        Assert.Null(_s.PilotGraphic(_dare.Id, "prizes"));
        Assert.NotNull(_s.PilotGraphic(_dare.Id, "mines")); // the wrong size: left alone, never lost
        _s.Dispose();
        SqliteConnection.ClearAllPools();
        _s = Open();
        Assert.Equal(2, _s.Armory(_dare.Id).Items.Count); // once
    }

    // Single icons: an item holding just some cells of the icons sheet, worn over the sheet in use.
    [Fact]
    public void single_icons_are_kept_apart_and_worn_over_the_sheet()
    {
        Assert.True(_s.AddArmoryItem(_dare.Id, "icons", "Whole", "uploaded", Png(234, 144, 1), out var whole).Ok);
        Assert.True(_s.AddArmoryItem(_dare.Id, "icons", "Gun", "uploaded", Png(234, 144, 2), out var gun, cells: [13]).Ok);
        Assert.True(_s.AddArmoryItem(_dare.Id, "icons", "Bombs", "uploaded", Png(234, 144, 3), out var bombs, cells: [23, 18, 23]).Ok);
        Assert.True(_s.AddArmoryItem(_dare.Id, "icons", "Every cell", "uploaded", Png(234, 144, 4), out var every, cells: Enumerable.Range(0, 54).ToArray()).Ok);
        var items = _s.Armory(_dare.Id).Items.ToDictionary(i => i.Id);
        Assert.Equal("", items[whole].Cells);
        Assert.Equal("13", items[gun].Cells);
        Assert.Equal("18,23", items[bombs].Cells); // sorted, once each
        Assert.Equal("", items[every].Cells); // every cell is just the whole sheet

        Assert.False(_s.AddArmoryItem(_dare.Id, "icons", "None", "uploaded", Png(234, 144), out _, cells: []).Ok);
        Assert.False(_s.AddArmoryItem(_dare.Id, "icons", "Off the sheet", "uploaded", Png(234, 144), out _, cells: [54]).Ok);
        Assert.False(_s.AddArmoryItem(_dare.Id, "bombs", "A bomb", "uploaded", Png(160, 208), out _, cells: [1]).Ok); // kept whole

        // the whole sheet and the single icons are worn together: icons go over, not in its place
        Assert.True(_s.SetArmorySlot(_dare.Id, "icons", 0, whole).Ok);
        Assert.True(_s.SetArmorySlot(_dare.Id, "icons", 0, gun).Ok);
        Assert.True(_s.SetArmorySlot(_dare.Id, "icons", 0, bombs).Ok);
        Assert.Equal(whole, _s.Armory(_dare.Id).Slots["icons"][0]);
        Assert.Equal([gun, bombs], _s.ArmoryPatches(_dare.Id));
        Assert.False(_s.SetArmorySlot(_other.Id, "icons", 0, gun).Ok); // not theirs

        // the whole sheet back to the default leaves the icons on
        Assert.True(_s.SetArmorySlot(_dare.Id, "icons", 0, 0).Ok);
        Assert.Equal([gun, bombs], _s.ArmoryPatches(_dare.Id));

        // one for the same icon takes the other off, so each cell has one answer
        Assert.True(_s.AddArmoryItem(_dare.Id, "icons", "Gun 2", "uploaded", Png(234, 144, 5), out var gun2, cells: [13, 30]).Ok);
        var r = _s.SetArmorySlot(_dare.Id, "icons", 0, gun2);
        Assert.True(r.Ok);
        Assert.Contains("replaces", r.Message);
        Assert.Equal([bombs, gun2], _s.ArmoryPatches(_dare.Id));

        Assert.True(_s.TakeOffArmoryPatch(_dare.Id, bombs).Ok);
        Assert.False(_s.TakeOffArmoryPatch(_dare.Id, bombs).Ok);
        Assert.True(_s.RemoveArmoryItem(_dare.Id, gun2).Ok);
        Assert.Empty(_s.ArmoryPatches(_dare.Id)); // taken off with it

        // a single icon isn't a sheet others can keep
        Assert.False(_s.AddGalleryFromSaved(_dare.Id, "armory", gun, null, 0, null, null).Ok);
    }

    [Fact]
    public void worn_single_icons_load_onto_another_name_and_survive_a_restart()
    {
        Assert.True(_s.AddArmoryItem(_dare.Id, "icons", "Gun", "uploaded", Png(234, 144, 2), out var gun, cells: [13]).Ok);
        Assert.True(_s.SetArmorySlot(_dare.Id, "icons", 0, gun).Ok);
        Assert.True(_s.AddPilot(_dare.Id, "dare two", out var two).Ok);
        Assert.True(_s.CopyLoadout(_dare.Id, "dare", "dare two", LoadoutParts.Armory).Ok);
        Assert.Equal([gun], _s.ArmoryPatches(two!.Id));
        _s.Dispose();
        SqliteConnection.ClearAllPools();
        _s = Open();
        Assert.Equal("13", _s.Armory(_dare.Id).Items.Single().Cells);
        Assert.Equal([gun], _s.ArmoryPatches(_dare.Id));
    }
}
