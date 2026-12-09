namespace Dare.Arenas.Core;

/// <summary>One sheet in a pilot's armory: a weapon, item, effect, map art or banner (its image is fetched separately).</summary>
/// <summary><see cref="Cells"/>: "" for a whole sheet, else the cells it holds ("13,23"), worn over the sheet in use (AccountStore.ArmoryPatches.cs).</summary>
public sealed record ArmoryItem(long Id, string Kind, string Name, string Source, string Created, string Prompt = "", string Cells = "");

/// <summary>
/// A weapon graphic the armory holds: the game's sheet of that name, its exact size (the game
/// reads frames at fixed cells, so a replacement keeps the stock layout), and whether it can be
/// set for one ship's shots (projectiles know their ship; repel and rocket effects don't).
/// <see cref="Generate"/> is false for kinds the ship service doesn't make (banners). <see cref="Group"/> is
/// the section it is listed under (Weapons, Items, Effects, Map, Screen, Banners); <see cref="RandomMode"/>
/// the ship service's mode for Random ("new", or "recolor" for pictures it has no look of its own for).
/// </summary>
public sealed record ArmoryKind(string Name, string Label, int Width, int Height, bool PerShip, bool Prompt, string Hint, bool Generate = true,
    string Group = "Weapons", string RandomMode = "new");

/// <summary>
/// Each pilot name's armory: weapon sheets (bullets, bombs, mines, shrapnel, repel, rocket) they
/// generated or uploaded, and which one each weapon wears, for every ship (ship 0) or for shots
/// from one ship (1..8, over the every-ship one). Like the shipyard, but a slot is a weapon on a
/// ship. Only this pilot sees them, laid over the arena's while "Use my own" is on.
/// </summary>
public sealed partial class AccountStore
{
    public const int MaxArmoryItems = 120;
    public const int MaxArmoryImageBytes = 1024 * 1024; // the biggest stock sheet (the big explosion) is 320×880

    // Everything else a pilot can wear over the arena's (the arena editor's slots, GameGraphics):
    // the stock sheet's size; label, hint, section and generator modes come from GameGraphics.
    private static readonly (string Name, int W, int H)[] OtherSheets =
    [
        ("prizes", 160, 16), ("powerb", 160, 48), ("flag", 160, 32), ("goal", 144, 32),
        ("explode0", 112, 16), ("explode1", 288, 288), ("explode2", 320, 880), ("empburst", 400, 160),
        ("warp", 288, 144), ("warppnt", 160, 16), ("exhaust", 304, 32), ("shield", 160, 16), ("super", 160, 16),
        ("over1", 240, 32), ("over2", 320, 96), ("over3", 240, 32), ("over4", 480, 192), ("over5", 320, 480),
        ("wall", 160, 32), ("gradient", 14, 8),
        ("hlthbar", 232, 28), ("engyfont", 160, 24), ("icons", 234, 144), ("icondoor", 132, 26), ("tallfont", 384, 192), ("colors", 128, 40),
    ];

    private static ArmoryKind OtherKind((string Name, int W, int H) o)
    {
        var slot = GameGraphics.Find(o.Name)!;
        var random = slot.Generate.Contains("new") ? "new" : "recolor";
        return new ArmoryKind(o.Name, slot.Label, o.W, o.H, false, slot.Generate.Contains("prompt"), slot.Hint,
            Generate: slot.Generate.Count > 0, Group: slot.Group, RandomMode: random);
    }

    public static readonly IReadOnlyList<ArmoryKind> ArmoryKinds =
    [
        new("bullets", "Bullets", 20, 50, true, true, "5×5 frames, 4 to a row. Rows: levels 1–4, burst item, bouncing levels 1–4, burst going off."),
        new("bombs", "Bombs", 160, 208, true, true, "16×16 frames, 10 to a row. Rows: levels 1–4, EMP 1–4, bouncing 1–4, then thor."),
        new("mines", "Mines", 160, 128, true, true, "16×16 frames, 10 to a row. Rows: levels 1–4 (tumbling), then EMP 1–4."),
        new("shrapnel", "Shrapnel", 80, 48, true, true, "8×8 frames, 10 to a row. Rows: levels 1–3, then bouncing 1–3."),
        new("repel", "Repel", 480, 192, false, true, "96×96 frames: the repel's ring, growing frame by frame. Every ship's repel looks the same."),
        new("rocket", "Rocket", 312, 48, false, true, "24×24 frames: the rocket's trail, a flash, a glow, then smoke. Every ship's rocket looks the same."),
        // Not a weapon: the pilot's banner, shown beside their name. Its slot (every ship) is the banner the zone shows.
        new("banner", "Banner", BannerFile.Width, BannerFile.Height, false, false,
            "12×8 pixels in the game's 256 colours, shown beside your name in the game. A banner you set in Continuum itself wins over this one.", false, Group: "Banners"),
        .. OtherSheets.Select(OtherKind),
        // Not worn: a picture an arena places on its map (MapObjectFile), any strip size; the LVZ layer adds it to an arena.
        new(MapObjectKind, "Map object", 0, 0, false, false,
            "A strip of square frames side by side, played left to right: placed on an arena's map from the Arena Editor's LVZ panel.",
            false, Group: "Map objects"),
    ];

    public static ArmoryKind? FindArmoryKind(string? name) =>
        ArmoryKinds.FirstOrDefault(k => string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The weapon sheets of <paramref name="accountId"/>, oldest first, and per kind the item on ship 0 (every ship) and ships 1..8 (0 = none).</summary>
    public (IReadOnlyList<ArmoryItem> Items, IReadOnlyDictionary<string, long[]> Slots) Armory(long accountId)
    {
        lock (_gate)
        {
            var items = new List<ArmoryItem>();
            using (var c = Cmd("SELECT id, kind, name, source, created, prompt, cells FROM armory_items WHERE person_id = $p ORDER BY id", ("$p", PersonKey(accountId))))
            using (var r = c.ExecuteReader())
                while (r.Read()) items.Add(new ArmoryItem(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6)));
            var slots = ArmoryKinds.ToDictionary(k => k.Name, _ => new long[ShipSlots + 1]);
            using (var c = Cmd("SELECT kind, ship, item_id FROM armory_slots WHERE account_id = $a", ("$a", accountId)))
            using (var r = c.ExecuteReader())
                while (r.Read())
                {
                    var ship = r.GetInt64(1);
                    if (slots.TryGetValue(r.GetString(0), out var row) && ship is >= 0 and <= ShipSlots) row[ship] = r.GetInt64(2);
                }
            return (items, slots);
        }
    }

    /// <summary>The image of item <paramref name="itemId"/> when it belongs to <paramref name="accountId"/>.</summary>
    public byte[]? ArmoryImage(long accountId, long itemId)
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT png FROM armory_items WHERE id = $id AND person_id = $p", ("$id", itemId), ("$p", PersonKey(accountId)));
            return c.ExecuteScalar() as byte[];
        }
    }

    /// <summary>
    /// Adds a weapon sheet to the armory; <paramref name="itemId"/> is its id. <paramref name="prompt"/> is what it was drawn from, if anything.
    /// <paramref name="cells"/> keeps just those cells of a sheet of icons (the image is still the whole sheet's size); null keeps it whole.
    /// </summary>
    public Result AddArmoryItem(long accountId, string? kind, string? name, string source, byte[] image, out long itemId, string? prompt = null,
        IReadOnlyCollection<int>? cells = null)
    {
        itemId = 0;
        if (FindArmoryKind(kind) is not { } k) return Fail("That isn't something the armory keeps.");
        if (!ShipSources.Contains(source)) return Fail("Unknown source.");
        if (!IsArmorySheet(k, image, out var why)) return Fail(why);
        if (CleanCells(k, cells, out why) is not { } kept) return Fail(why);
        if (k.Name == "banner") image = BannerFile.Normalise(image); // the game's own 8-bit file, whatever it came as
        var clean = CleanShipName(string.IsNullOrWhiteSpace(name) ? k.Label : name);
        long id = 0;
        var r = Tx(() =>
        {
            if (Scalar("SELECT COUNT(*) FROM accounts WHERE id = $id AND status = 'active'", ("$id", accountId)) == 0)
                return Fail("Sign in again first.");
            if (Scalar("SELECT COUNT(*) FROM armory_items WHERE person_id = $p", ("$p", PersonKey(accountId))) >= MaxArmoryItems)
                return Fail($"Your Armory is full ({MaxArmoryItems}). Remove one first.");
            Run("INSERT INTO armory_items(account_id, person_id, kind, name, source, png, created, prompt, cells) VALUES($a, $who, $k, $n, $s, $p, $c, $pr, $cl)", ("$who", PersonKey(accountId)),
                ("$a", accountId), ("$k", k.Name), ("$n", clean), ("$s", source), ("$p", image), ("$c", Now()), ("$pr", CleanPrompt(prompt)), ("$cl", kept));
            id = Scalar("SELECT last_insert_rowid()");
            return Ok("Added to your Armory.");
        });
        itemId = id;
        return r;
    }

    /// <summary>Renames an item (the name is cleaned as when it was added); what wears it keeps wearing it.</summary>
    public Result RenameArmoryItem(long accountId, long itemId, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return Fail("Give it a name.");
        var clean = CleanShipName(name);
        return Tx(() =>
        {
            if (Scalar("SELECT COUNT(*) FROM armory_items WHERE id = $id AND person_id = $p", ("$id", itemId), ("$p", PersonKey(accountId))) == 0)
                return Fail("That isn't in your Armory.");
            Run("UPDATE armory_items SET name = $n WHERE id = $id", ("$n", clean), ("$id", itemId));
            return Ok($"Renamed to {clean}.");
        });
    }

    /// <summary>Removes an item; any weapon wearing it goes back to the arena's.</summary>
    public Result RemoveArmoryItem(long accountId, long itemId) => Tx(() =>
    {
        if (Scalar("SELECT COUNT(*) FROM armory_items WHERE id = $id AND person_id = $p", ("$id", itemId), ("$p", PersonKey(accountId))) == 0)
            return Fail("That isn't in your Armory.");
        Run("DELETE FROM armory_slots WHERE item_id = $id", ("$id", itemId)); // every name of the account that had it equipped
        Run("DELETE FROM armory_patches WHERE item_id = $id", ("$id", itemId));
        Run("DELETE FROM armory_items WHERE id = $id", ("$id", itemId));
        return Ok("Removed from your Armory.");
    });

    /// <summary>
    /// Puts item <paramref name="itemId"/> on weapon <paramref name="kind"/> for <paramref name="ship"/>
    /// (0 = every ship, 1..8 = shots from that ship), or takes it off with 0.
    /// </summary>
    public Result SetArmorySlot(long accountId, string? kind, int ship, long itemId)
    {
        if (FindArmoryKind(kind) is not { } k) return Fail("That isn't something the armory keeps.");
        if (k.Name == MapObjectKind) return Fail("Map objects aren't worn: add one to an arena from the Arena Editor's LVZ panel.");
        if (ship is < 0 or > ShipSlots) return Fail("Choose every ship, or a ship from 1 to 8.");
        if (ship > 0 && !k.PerShip) return Fail($"{k.Label} looks the same for every ship.");
        var where = ship == 0 ? "every ship" : $"ship {ship}";
        return Tx(() =>
        {
            if (itemId == 0)
            {
                Run("DELETE FROM armory_slots WHERE account_id = $a AND kind = $k AND ship = $s", ("$a", accountId), ("$k", k.Name), ("$s", ship));
                return Ok($"{k.Label} on {where}: back to the default.");
            }
            string? cells = null, name = "";
            using (var c = Cmd("SELECT cells, name FROM armory_items WHERE id = $id AND person_id = $p AND kind = $k",
                       ("$id", itemId), ("$p", PersonKey(accountId)), ("$k", k.Name)))
            using (var r = c.ExecuteReader())
                if (r.Read()) (cells, name) = (r.GetString(0), r.GetString(1));
            if (cells is null) return Fail($"That isn't {k.Label.ToLowerInvariant()} in your Armory.");
            // single icons go over the sheet in use instead of taking its place
            if (cells.Length > 0)
                return ship == 0 ? WearArmoryPatch(accountId, k, itemId, name, ParseCells(cells)) : Fail($"{name} goes over every ship's {k.Label.ToLowerInvariant()}.");
            Run("INSERT OR REPLACE INTO armory_slots(account_id, kind, ship, item_id) VALUES($a, $k, $s, $id)",
                ("$a", accountId), ("$k", k.Name), ("$s", ship), ("$id", itemId));
            return Ok($"{k.Label} on {where}.");
        });
    }

    /// <summary>
    /// Whether <paramref name="image"/> is a PNG or BMP of exactly <paramref name="kind"/>'s stock
    /// size (the game cuts frames at fixed cells), within <see cref="MaxArmoryImageBytes"/>.
    /// </summary>
    public static bool IsArmorySheet(ArmoryKind kind, ReadOnlySpan<byte> image, out string error)
    {
        if (image.Length > MaxArmoryImageBytes) { error = $"That sheet is over {MaxArmoryImageBytes / 1024} KB."; return false; }
        if (kind.Name == "banner") { error = BannerFile.Check(image) ?? ""; return error.Length == 0; }
        if (kind.Name == MapObjectKind) { error = MapObjectFile.Check(image) ?? ""; return error.Length == 0; }
        if (!GameGraphics.TryCheckImage(image, out _, out var w, out var h, out error)) return false;
        if (w != kind.Width || h != kind.Height)
        {
            error = $"A {kind.Label.ToLowerInvariant()} sheet is {kind.Width}×{kind.Height}, laid out like the game's own; that one is {w}×{h}.";
            return false;
        }
        return true;
    }

    /// <summary>
    /// Weapon pictures saved before the armory (one per weapon in pilot_graphics) become armory
    /// items worn on every ship, so nobody loses theirs. Runs once per row; others are left.
    /// </summary>
    private void MoveWeaponGraphicsToArmory()
    {
        var moved = new List<(long Account, string Kind, byte[] Image, string Updated)>();
        using (var c = Cmd("SELECT account_id, slot, image, updated FROM pilot_graphics"))
        using (var r = c.ExecuteReader())
            while (r.Read())
                if (FindArmoryKind(r.GetString(1)) is { } k && IsArmorySheet(k, (byte[])r.GetValue(2), out _))
                    moved.Add((r.GetInt64(0), k.Name, (byte[])r.GetValue(2), r.GetString(3)));
        foreach (var (account, kind, image, updated) in moved)
            Tx(() =>
            {
                Run("INSERT INTO armory_items(account_id, kind, name, source, png, created) VALUES($a, $k, $n, 'uploaded', $p, $c)",
                    ("$a", account), ("$k", kind), ("$n", FindArmoryKind(kind)!.Label), ("$p", image), ("$c", updated));
                var id = Scalar("SELECT last_insert_rowid()");
                Run("INSERT OR IGNORE INTO armory_slots(account_id, kind, ship, item_id) VALUES($a, $k, 0, $id)", ("$a", account), ("$k", kind), ("$id", id));
                Run("DELETE FROM pilot_graphics WHERE account_id = $a AND slot = $k", ("$a", account), ("$k", kind));
                return Ok("");
            });
    }
}
