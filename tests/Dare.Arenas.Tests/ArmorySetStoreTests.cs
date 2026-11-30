using System.Buffers.Binary;
using Dare.Arenas.Core;
using Microsoft.Data.Sqlite;

namespace Dare.Arenas.Tests;

// Armory sets: a loose, named link between a pilot's own pictures (items and ships), at most one set each.
public sealed class ArmorySetStoreTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-sets-{Guid.NewGuid():N}.db");
    private AccountStore _s;
    private readonly Account _dare;
    private readonly Account _other;

    public ArmorySetStoreTests()
    {
        _s = Open();
        Assert.True(_s.StartSignup("dare", "hunter22pw", "dare@example.com", out var code).Ok);
        Assert.True(_s.VerifySignup("dare@example.com", code, out var a).Ok);
        _dare = a!;
        Assert.True(_s.StartSignup("other", "hunter22pw", "other@example.com", out code).Ok);
        Assert.True(_s.VerifySignup("other@example.com", code, out a).Ok);
        _other = a!;
    }

    private AccountStore Open() => new(_db, () => new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));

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

    private (long Coins, long Bags, long Ship) Money()
    {
        Assert.True(_s.AddArmoryItem(_dare.Id, "bullets", "Coins", "uploaded", Png(20, 50), out var coins).Ok);
        Assert.True(_s.AddArmoryItem(_dare.Id, "bombs", "Money bags", "uploaded", Png(160, 208), out var bags).Ok);
        Assert.True(_s.AddShipyardShip(_dare.Id, "Gold ship", "uploaded", Png(360, 144), out var ship).Ok);
        return (coins, bags, ship);
    }

    [Fact]
    public void make_fill_and_list_a_set_in_the_order_pictures_went_in()
    {
        var (coins, bags, ship) = Money();
        Assert.True(_s.CreateArmorySet(_dare.Id, "  Money  ", out var money).Ok);
        Assert.Equal(["Money"], _s.ArmorySets(_dare.Id).Select(x => x.Name));

        Assert.True(_s.PutInArmorySet(_dare.Id, ship: false, bags, money).Ok);
        Assert.True(_s.PutInArmorySet(_dare.Id, ship: true, ship, money).Ok);
        Assert.True(_s.PutInArmorySet(_dare.Id, ship: false, coins, money).Ok);
        var items = _s.SetPlaces(_dare.Id, ships: false);
        var ships = _s.SetPlaces(_dare.Id, ships: true);
        Assert.Equal(new SetPlace(money, 1), items[bags]);
        Assert.Equal(new SetPlace(money, 2), ships[ship]);
        Assert.Equal(new SetPlace(money, 3), items[coins]);

        // again: no change of place
        Assert.True(_s.PutInArmorySet(_dare.Id, ship: false, bags, money).Ok);
        Assert.Equal(1, _s.SetPlaces(_dare.Id, ships: false)[bags].Pos);
    }

    [Fact]
    public void a_picture_is_in_one_set_at_most()
    {
        var (coins, _, _) = Money();
        Assert.True(_s.CreateArmorySet(_dare.Id, "Money", out var money).Ok);
        Assert.True(_s.CreateArmorySet(_dare.Id, "Gold", out var gold).Ok);
        Assert.True(_s.PutInArmorySet(_dare.Id, false, coins, money).Ok);
        Assert.True(_s.PutInArmorySet(_dare.Id, false, coins, gold).Ok);
        Assert.Equal(gold, _s.SetPlaces(_dare.Id, false)[coins].SetId);
        Assert.True(_s.PutInArmorySet(_dare.Id, false, coins, 0).Ok); // out of any
        Assert.Empty(_s.SetPlaces(_dare.Id, false));
    }

    [Fact]
    public void deleting_a_set_keeps_its_pictures_and_what_is_worn()
    {
        var (coins, bags, ship) = Money();
        Assert.True(_s.CreateArmorySet(_dare.Id, "Money", out var money).Ok);
        foreach (var id in new[] { coins, bags }) Assert.True(_s.PutInArmorySet(_dare.Id, false, id, money).Ok);
        Assert.True(_s.PutInArmorySet(_dare.Id, true, ship, money).Ok);
        Assert.True(_s.SetArmorySlot(_dare.Id, "bombs", 0, bags).Ok);
        Assert.True(_s.SetShipyardSlot(_dare.Id, 1, ship).Ok);

        Assert.True(_s.DeleteArmorySet(_dare.Id, money).Ok);
        Assert.Empty(_s.ArmorySets(_dare.Id));
        Assert.Equal(["Coins", "Money bags"], _s.Armory(_dare.Id).Items.Select(i => i.Name));
        Assert.Equal(["Gold ship"], _s.Shipyard(_dare.Id).Ships.Select(s => s.Name));
        Assert.Equal(bags, _s.Armory(_dare.Id).Slots["bombs"][0]);
        Assert.Equal(ship, _s.Shipyard(_dare.Id).Slots[0]);
        Assert.Empty(_s.SetPlaces(_dare.Id, false));
        Assert.Empty(_s.SetPlaces(_dare.Id, true));
        Assert.NotNull(_s.ArmoryImage(_dare.Id, coins));
    }

    [Fact]
    public void rename_and_names_are_unique_per_pilot()
    {
        Assert.True(_s.CreateArmorySet(_dare.Id, "Money", out var money).Ok);
        Assert.False(_s.CreateArmorySet(_dare.Id, "money", out _).Ok);
        Assert.True(_s.CreateArmorySet(_other.Id, "Money", out _).Ok); // someone else's
        Assert.True(_s.CreateArmorySet(_dare.Id, "Gold", out var gold).Ok);
        Assert.False(_s.RenameArmorySet(_dare.Id, gold, "MONEY").Ok);
        Assert.True(_s.RenameArmorySet(_dare.Id, money, "Cash").Ok);
        Assert.Equal(["Cash", "Gold"], _s.ArmorySets(_dare.Id).Select(x => x.Name));
        Assert.True(_s.CreateArmorySet(_dare.Id, "", out var blank).Ok);
        Assert.Equal("Set", _s.ArmorySets(_dare.Id).Single(x => x.Id == blank).Name);
    }

    [Fact]
    public void only_your_own_sets_and_pictures()
    {
        var (coins, _, _) = Money();
        Assert.True(_s.CreateArmorySet(_dare.Id, "Money", out var money).Ok);
        Assert.True(_s.AddArmoryItem(_other.Id, "bullets", "Theirs", "uploaded", Png(20, 50), out var theirs).Ok);
        Assert.False(_s.PutInArmorySet(_dare.Id, false, theirs, money).Ok);
        Assert.False(_s.PutInArmorySet(_other.Id, false, theirs, money).Ok); // not their set
        Assert.False(_s.PutInArmorySet(_other.Id, false, coins, 0).Ok);
        Assert.False(_s.RenameArmorySet(_other.Id, money, "Mine").Ok);
        Assert.False(_s.DeleteArmorySet(_other.Id, money).Ok);
        Assert.Empty(_s.ArmorySets(_other.Id));
    }

    [Fact]
    public void removing_a_picture_leaves_the_set_and_sets_survive_reopening()
    {
        var (coins, bags, _) = Money();
        Assert.True(_s.CreateArmorySet(_dare.Id, "Money", out var money).Ok);
        Assert.True(_s.PutInArmorySet(_dare.Id, false, coins, money).Ok);
        Assert.True(_s.PutInArmorySet(_dare.Id, false, bags, money).Ok);
        Assert.True(_s.RemoveArmoryItem(_dare.Id, coins).Ok);
        _s.Dispose();
        SqliteConnection.ClearAllPools();
        _s = Open();
        Assert.Equal(["Money"], _s.ArmorySets(_dare.Id).Select(x => x.Name));
        Assert.Equal([bags], _s.SetPlaces(_dare.Id, false).Keys);
    }

    [Fact]
    public void at_most_so_many_sets()
    {
        for (var i = 0; i < AccountStore.MaxArmorySets; i++) Assert.True(_s.CreateArmorySet(_dare.Id, $"Set {i}", out _).Ok);
        Assert.False(_s.CreateArmorySet(_dare.Id, "One more", out _).Ok);
    }
}
