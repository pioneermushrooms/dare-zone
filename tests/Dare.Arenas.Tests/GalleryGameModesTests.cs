using System.Text;
using Dare.Arenas.Core;
using Microsoft.Data.Sqlite;

namespace Dare.Arenas.Tests;

// Game modes in the Foundry: a JSON snapshot (name, maker, data, settings) shared as kind "gamemode",
// checked on share, and kept into the keeper's game modes by person, credited to its maker.
public sealed class GalleryGameModesTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"dare-gallery-gm-{Guid.NewGuid():N}.db");
    private readonly string _lib = Path.Combine(Path.GetTempPath(), $"dare-gallery-gmlib-{Guid.NewGuid():N}.db");
    private readonly AccountStore _s;
    private readonly ArenaStore _w;
    private readonly Account _ann;

    private const string Data = "{\"version\":1,\"summary\":\"Capture the flag.\",\"needs\":\"A base and a flag spot for each team.\",\"wizard\":{\"template\":\"ctf\"}}";
    private static readonly Dictionary<string, string> Settings = new() { ["GameMode:Rule"] = "Ctf", ["Flag:FlagCount"] = "2" };

    public GalleryGameModesTests()
    {
        var now = () => new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        _s = new AccountStore(_db, now);
        _w = new ArenaStore(_lib, now);
        Assert.True(_s.StartSignup("ann", "hunter22pw", "ann@example.com", out var code).Ok);
        Assert.True(_s.VerifySignup("ann@example.com", code, out var a).Ok);
        _ann = a!;
    }

    public void Dispose()
    {
        _s.Dispose();
        _w.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var db in new[] { _db, _lib })
            foreach (var f in new[] { db, db + "-wal", db + "-shm", db + "-journal" })
                try { File.Delete(f); } catch { }
    }

    private static byte[] Snap(string name = "Classic CTF", string data = Data, IReadOnlyDictionary<string, string>? settings = null) =>
        GameModeSnapshot.Build(name, "Ann", data, settings ?? Settings);

    [Fact]
    public void a_snapshot_looks_right_and_checks()
    {
        var b = Snap();
        Assert.True(GameModeSnapshot.Looks(b));
        Assert.Null(GameModeSnapshot.Check(b));
        var read = GameModeSnapshot.Read(b)!.Value;
        Assert.Equal("Classic CTF", read.Name);
        Assert.Equal("Ann", read.MadeBy);
        Assert.Equal("Ctf", read.Settings["GameMode:Rule"]);
        Assert.Contains("\"template\":\"ctf\"", read.Data);
    }

    [Fact]
    public void bad_snapshots_are_refused()
    {
        Assert.False(GameModeSnapshot.Looks("not json"u8));
        Assert.False(GameModeSnapshot.Looks("{\"v\":2,\"data\":{}}"u8));
        Assert.NotNull(GameModeSnapshot.Check(Snap(data: "{\"summary\":\"no version\"}")));
        Assert.NotNull(GameModeSnapshot.Check(Snap(settings: new Dictionary<string, string> { ["Modules:AttachModules"] = "x" })));
        Assert.NotNull(GameModeSnapshot.Check(Snap(settings: new Dictionary<string, string> { ["General:Map"] = "x.lvl" })));
        Assert.Null(GameModeSnapshot.Read(Encoding.UTF8.GetBytes("{}")));
    }

    [Fact]
    public void shared_as_a_game_mode_once()
    {
        var b = Snap();
        Assert.Equal(["gamemode"], AccountStore.DetectGalleryKinds(b, out _, out _, out _));
        var r = _s.AddGalleryItem(_ann.Id, "gamemode", 0, "Classic CTF", "Capture the flag", null, "gamemode", b);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("gamemode", _s.GalleryImage(r.Id)!.Value.Kind);
        Assert.False(_s.AddGalleryItem(_ann.Id, "gamemode", 0, "Classic CTF", null, null, "gamemode", b).Ok);
    }

    [Fact]
    public void a_game_mode_comes_only_through_its_share_not_a_plain_upload()
    {
        // an upload could claim any maker; only the share endpoint (source "gamemode") writes the snapshot
        var forged = GameModeSnapshot.Build("Staff picks", "Chris", Data, Settings);
        Assert.False(_s.AddGalleryItem(_ann.Id, "gamemode", 0, "Staff picks", null, null, "uploaded", forged).Ok);
        Assert.False(_s.AddGalleryItem(_ann.Id, null, 0, "Staff picks", null, null, "uploaded", forged).Ok);
    }

    [Fact]
    public void keep_makes_the_keepers_own_copy_credited_to_the_maker()
    {
        Assert.True(_w.KeepGameMode(42, Snap(), out var id).Ok);
        var kept = _w.GameModeOf(42, id)!.Value;
        Assert.Equal("Classic CTF", kept.Name);
        Assert.Equal("Ann", kept.MadeBy);
        Assert.Equal("Ctf", kept.Settings["GameMode:Rule"]);
        Assert.Null(_w.GameModeOf(7, id)); // only the keeper's person
    }

    [Fact]
    public void keep_respects_the_cap()
    {
        for (var i = 0; i < ArenaStore.MaxPilotGameModes; i++)
            Assert.True(_w.SaveGameMode(42, "Bob", null, $"m{i}", "{\"version\":1}", Settings, out _).Ok);
        var r = _w.KeepGameMode(42, Snap(), out _);
        Assert.False(r.Ok);
        Assert.Equal(ArenaStore.MaxPilotGameModes, _w.GameModes(42).Count);
    }
}
