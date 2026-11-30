namespace Dare.Arenas.Core;

/// <summary>A named set in a pilot's Armory: pictures they linked to wear together (e.g. "Money": coins as bullets, bags as bombs).</summary>
public sealed record ArmorySet(long Id, string Name, string Created);

/// <summary>Where a picture is in a set: the set (0 = in none) and its place, in the order pictures were put in.</summary>
public readonly record struct SetPlace(long SetId, long Pos);

/// <summary>
/// Armory sets: a loose link between a pilot's own pictures (Armory items and shipyard ships).
/// A picture is in at most one set (<c>set_id</c> on its row, <c>set_pos</c> its place); a set
/// is only a name, so deleting one leaves every picture in it where it was, just in no set.
/// </summary>
public sealed partial class AccountStore
{
    public const int MaxArmorySets = 40;

    private void CreateSetTables()
    {
        Exec("""
            CREATE TABLE IF NOT EXISTS armory_sets (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              person_id INTEGER NOT NULL,
              name TEXT NOT NULL,
              created TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_armory_sets_person ON armory_sets(person_id);
            """);
        foreach (var t in new[] { "armory_items", "shipyard_ships" })
        {
            if (Scalar($"SELECT COUNT(*) FROM pragma_table_info('{t}') WHERE name = 'set_id'") == 0)
                Exec($"ALTER TABLE {t} ADD COLUMN set_id INTEGER NULL;");
            if (Scalar($"SELECT COUNT(*) FROM pragma_table_info('{t}') WHERE name = 'set_pos'") == 0)
                Exec($"ALTER TABLE {t} ADD COLUMN set_pos INTEGER NOT NULL DEFAULT 0;");
        }
    }

    /// <summary>The sets of <paramref name="accountId"/>'s person, oldest first.</summary>
    public IReadOnlyList<ArmorySet> ArmorySets(long accountId)
    {
        lock (_gate)
        {
            var sets = new List<ArmorySet>();
            using var c = Cmd("SELECT id, name, created FROM armory_sets WHERE person_id = $p ORDER BY id", ("$p", PersonKey(accountId)));
            using var r = c.ExecuteReader();
            while (r.Read()) sets.Add(new ArmorySet(r.GetInt64(0), r.GetString(1), r.GetString(2)));
            return sets;
        }
    }

    /// <summary>Where each of the person's Armory items (<paramref name="ships"/>: shipyard ships) is in a set, by id; ones in none are left out.</summary>
    public IReadOnlyDictionary<long, SetPlace> SetPlaces(long accountId, bool ships)
    {
        lock (_gate)
        {
            var places = new Dictionary<long, SetPlace>();
            using var c = Cmd($"SELECT id, set_id, set_pos FROM {(ships ? "shipyard_ships" : "armory_items")} WHERE person_id = $p AND set_id IS NOT NULL",
                ("$p", PersonKey(accountId)));
            using var r = c.ExecuteReader();
            while (r.Read()) places[r.GetInt64(0)] = new SetPlace(r.GetInt64(1), r.GetInt64(2));
            return places;
        }
    }

    /// <summary>A set name as kept: printable, trimmed, at most 40 characters; "Set" when nothing is left.</summary>
    public static string CleanSetName(string? name)
    {
        var kept = new string((name ?? "").Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        if (kept.Length > MaxShipNameLength) kept = kept[..MaxShipNameLength].TrimEnd();
        return kept.Length == 0 ? "Set" : kept;
    }

    /// <summary>Makes a new, empty set; <paramref name="setId"/> is its id.</summary>
    public Result CreateArmorySet(long accountId, string? name, out long setId)
    {
        setId = 0;
        var clean = CleanSetName(name);
        long id = 0;
        var r = Tx(() =>
        {
            if (Scalar("SELECT COUNT(*) FROM accounts WHERE id = $id AND status = 'active'", ("$id", accountId)) == 0)
                return Fail("Sign in again first.");
            var person = PersonKey(accountId);
            if (Scalar("SELECT COUNT(*) FROM armory_sets WHERE person_id = $p", ("$p", person)) >= MaxArmorySets)
                return Fail($"You have {MaxArmorySets} sets, the most there can be. Delete one first.");
            if (Scalar("SELECT COUNT(*) FROM armory_sets WHERE person_id = $p AND name = $n COLLATE NOCASE", ("$p", person), ("$n", clean)) > 0)
                return Fail($"You already have a set called {clean}.");
            Run("INSERT INTO armory_sets(person_id, name, created) VALUES($p, $n, $c)", ("$p", person), ("$n", clean), ("$c", Now()));
            id = Scalar("SELECT last_insert_rowid()");
            return Ok($"Made the set {clean}.");
        });
        setId = id;
        return r;
    }

    public Result RenameArmorySet(long accountId, long setId, string? name)
    {
        var clean = CleanSetName(name);
        return Tx(() =>
        {
            var person = PersonKey(accountId);
            if (Scalar("SELECT COUNT(*) FROM armory_sets WHERE id = $id AND person_id = $p", ("$id", setId), ("$p", person)) == 0)
                return Fail("That set isn't in your Armory.");
            if (Scalar("SELECT COUNT(*) FROM armory_sets WHERE person_id = $p AND id <> $id AND name = $n COLLATE NOCASE",
                    ("$p", person), ("$id", setId), ("$n", clean)) > 0)
                return Fail($"You already have a set called {clean}.");
            Run("UPDATE armory_sets SET name = $n WHERE id = $id", ("$n", clean), ("$id", setId));
            return Ok($"Renamed to {clean}.");
        });
    }

    /// <summary>Deletes a set. Its pictures stay in the Armory, worn or not as before, just in no set.</summary>
    public Result DeleteArmorySet(long accountId, long setId) => Tx(() =>
    {
        var person = PersonKey(accountId);
        if (Scalar("SELECT COUNT(*) FROM armory_sets WHERE id = $id AND person_id = $p", ("$id", setId), ("$p", person)) == 0)
            return Fail("That set isn't in your Armory.");
        foreach (var t in new[] { "armory_items", "shipyard_ships" })
            Run($"UPDATE {t} SET set_id = NULL, set_pos = 0 WHERE set_id = $id", ("$id", setId));
        Run("DELETE FROM armory_sets WHERE id = $id", ("$id", setId));
        return Ok("Set deleted. Its pictures are still in your Armory.");
    });

    /// <summary>
    /// Puts one of the person's pictures (an Armory item, or a shipyard ship when <paramref name="ship"/>)
    /// into set <paramref name="setId"/>, last in it, out of any set it was in; 0 takes it out of its set.
    /// </summary>
    public Result PutInArmorySet(long accountId, bool ship, long pictureId, long setId) => Tx(() =>
    {
        var person = PersonKey(accountId);
        var table = ship ? "shipyard_ships" : "armory_items";
        if (Scalar($"SELECT COUNT(*) FROM {table} WHERE id = $id AND person_id = $p", ("$id", pictureId), ("$p", person)) == 0)
            return Fail(ship ? "That ship isn't in your Armory." : "That isn't in your Armory.");
        if (setId == 0)
        {
            Run($"UPDATE {table} SET set_id = NULL, set_pos = 0 WHERE id = $id", ("$id", pictureId));
            return Ok("Taken out of its set.");
        }
        string? name;
        using (var c = Cmd("SELECT name FROM armory_sets WHERE id = $id AND person_id = $p", ("$id", setId), ("$p", person)))
            name = c.ExecuteScalar() as string;
        if (name is null) return Fail("That set isn't in your Armory.");
        if (Scalar($"SELECT COUNT(*) FROM {table} WHERE id = $id AND set_id = $s", ("$id", pictureId), ("$s", setId)) > 0)
            return Ok($"Already in {name}.");
        var next = 1 + Math.Max(Scalar("SELECT COALESCE(MAX(set_pos), 0) FROM armory_items WHERE set_id = $s", ("$s", setId)),
            Scalar("SELECT COALESCE(MAX(set_pos), 0) FROM shipyard_ships WHERE set_id = $s", ("$s", setId)));
        Run($"UPDATE {table} SET set_id = $s, set_pos = $n WHERE id = $id", ("$s", setId), ("$n", next), ("$id", pictureId));
        return Ok($"Put in {name}.");
    });
}
