namespace Dare.Arenas.Core;

/// <summary>
/// Single icons: an Armory item can hold just some cells of a sheet made of many small pictures
/// (the HUD item icons), not the whole sheet. Its image is still the full sheet's size, with only
/// those cells kept (the rest see-through), and <see cref="ArmoryItem.Cells"/> lists them. Worn,
/// it is laid over whatever sheet of that kind is in use (the pilot's worn whole sheet, else the
/// default), changing only its cells; any number can be worn at once, and wearing one takes off
/// any other worn one that holds a cell it holds, so a cell always has one answer.
/// </summary>
public sealed partial class AccountStore
{
    /// <summary>Sheets an item can hold single cells of: the cell size, cells to a row, and how many there are.</summary>
    private static readonly Dictionary<string, (int W, int H, int Cols, int Count)> CellGrids = new(StringComparer.OrdinalIgnoreCase)
    {
        ["icons"] = (26, 24, 9, 54),
    };

    /// <summary>Whether items of <paramref name="kind"/> can hold just some of its cells.</summary>
    public static bool HoldsCells(string? kind) => kind is not null && CellGrids.ContainsKey(kind);

    /// <summary>"13,23" as cell numbers (none for a whole sheet).</summary>
    public static int[] ParseCells(string? cells) =>
        string.IsNullOrEmpty(cells) ? [] : cells.Split(',').Select(int.Parse).ToArray();

    private void CreateArmoryPatchTables()
    {
        if (Scalar("SELECT COUNT(*) FROM pragma_table_info('armory_items') WHERE name = 'cells'") == 0)
            Exec("ALTER TABLE armory_items ADD COLUMN cells TEXT NOT NULL DEFAULT '';");
        Exec("""
            CREATE TABLE IF NOT EXISTS armory_patches (
              account_id INTEGER NOT NULL,
              item_id INTEGER NOT NULL,
              pos INTEGER NOT NULL,
              PRIMARY KEY (account_id, item_id)
            );
            """);
    }

    /// <summary>
    /// The cells an item of <paramref name="kind"/> keeps, sorted, as stored ("" for the whole
    /// sheet, which is also what every cell at once comes to), or null with <paramref name="error"/>.
    /// </summary>
    private static string? CleanCells(ArmoryKind kind, IReadOnlyCollection<int>? cells, out string error)
    {
        error = "";
        if (cells is null) return "";
        if (!CellGrids.TryGetValue(kind.Name, out var grid)) { error = $"A {kind.Label.ToLowerInvariant()} sheet is kept whole."; return null; }
        if (cells.Count == 0) { error = "Change an icon first: there's nothing to keep."; return null; }
        if (cells.Any(c => c < 0 || c >= grid.Count)) { error = "That isn't one of the sheet's cells."; return null; }
        var sorted = cells.Distinct().Order().ToArray();
        return sorted.Length == grid.Count ? "" : string.Join(',', sorted);
    }

    /// <summary>The single-icon items <paramref name="accountId"/> wears, in the order they were put on (later on top).</summary>
    public IReadOnlyList<long> ArmoryPatches(long accountId)
    {
        lock (_gate)
        {
            var worn = new List<long>();
            using var c = Cmd("SELECT item_id FROM armory_patches WHERE account_id = $a ORDER BY pos, item_id", ("$a", accountId));
            using var r = c.ExecuteReader();
            while (r.Read()) worn.Add(r.GetInt64(0));
            return worn;
        }
    }

    /// <summary>Wears single-icon item <paramref name="itemId"/> over the sheet in use, taking off any worn one it overlaps.</summary>
    private Result WearArmoryPatch(long accountId, ArmoryKind kind, long itemId, string name, int[] cells)
    {
        var worn = new List<(long Id, string Cells)>();
        using (var c = Cmd("SELECT i.id, i.cells FROM armory_patches p JOIN armory_items i ON i.id = p.item_id " +
                           "WHERE p.account_id = $a AND i.kind = $k AND i.id <> $id", ("$a", accountId), ("$k", kind.Name), ("$id", itemId)))
        using (var r = c.ExecuteReader())
            while (r.Read()) worn.Add((r.GetInt64(0), r.GetString(1)));
        var off = 0;
        foreach (var (id, other) in worn)
            if (ParseCells(other).Intersect(cells).Any())
            {
                Run("DELETE FROM armory_patches WHERE account_id = $a AND item_id = $id", ("$a", accountId), ("$id", id));
                off++;
            }
        var pos = Scalar("SELECT COALESCE(MAX(pos), 0) FROM armory_patches WHERE account_id = $a", ("$a", accountId)) + 1;
        Run("INSERT OR REPLACE INTO armory_patches(account_id, item_id, pos) VALUES($a, $id, $p)", ("$a", accountId), ("$id", itemId), ("$p", pos));
        var what = cells.Length == 1 ? "its icon" : $"its {cells.Length} icons";
        return Ok($"{name}: {what} on, over your {kind.Label.ToLowerInvariant()}." + (off > 0 ? " It replaces one you wore for the same icon." : ""));
    }

    /// <summary>Takes worn single-icon item <paramref name="itemId"/> off; its cells show the sheet underneath again.</summary>
    public Result TakeOffArmoryPatch(long accountId, long itemId) => Tx(() =>
    {
        if (Scalar("SELECT COUNT(*) FROM armory_patches WHERE account_id = $a AND item_id = $id", ("$a", accountId), ("$id", itemId)) == 0)
            return Fail("You aren't wearing that.");
        Run("DELETE FROM armory_patches WHERE account_id = $a AND item_id = $id", ("$a", accountId), ("$id", itemId));
        return Ok("Taken off: those icons are back to the sheet underneath.");
    });

    /// <summary>The cells item <paramref name="itemId"/> holds ("" for a whole sheet), or null when it isn't <paramref name="accountId"/>'s.</summary>
    public string? ArmoryCells(long accountId, long itemId)
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT cells FROM armory_items WHERE id = $id AND person_id = $p", ("$id", itemId), ("$p", PersonKey(accountId)));
            return c.ExecuteScalar() as string;
        }
    }
}
