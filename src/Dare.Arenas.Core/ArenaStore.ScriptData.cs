using System.Text.RegularExpressions;
using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Core;

/// <summary>Whether an arena's script runs, and why not when it doesn't.</summary>
public sealed record ScriptState(bool On, string? OffReason, DateTimeOffset? Changed);

// Saved data for arena scripts: one row per (arena, script) (person NULL) and one per (arena, script, pilot), as JSON.
// Keyed by the arena name as written, so a draft (#name) and the live arena keep separate data, and by the script (ADR 6: several
// scripts per arena, each with its own data, on/off state and staff lock). Rows from before scripts had names belong to "game"
// (game.lua): the migration below is safe to run at every start. The staff lock "*" holds every script of the arena.
public sealed partial class ArenaStore
{
    private static readonly Regex ScriptKey = new("^[A-Za-z_][A-Za-z0-9_]{0,31}\\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>A staff lock on every script of the arena (?script off &lt;arena&gt;).</summary>
    public const string AllScripts = "*";

    private const string Game = ScriptRules.DefaultScript;

    private void EnsureScriptTables()
    {
        Exec("""
            CREATE TABLE IF NOT EXISTS arena_script_data (
              arena TEXT NOT NULL COLLATE NOCASE,
              person_id INTEGER NULL,
              name TEXT NULL,
              value TEXT NOT NULL,
              updated_at TEXT NOT NULL,
              script TEXT NOT NULL DEFAULT 'game' COLLATE NOCASE
            );
            CREATE TABLE IF NOT EXISTS arena_script_state (
              arena TEXT NOT NULL COLLATE NOCASE,
              script TEXT NOT NULL COLLATE NOCASE,
              enabled INTEGER NOT NULL,
              off_reason TEXT NULL,
              changed TEXT NOT NULL,
              PRIMARY KEY (arena, script)
            );
            CREATE TABLE IF NOT EXISTS arena_script_lock (
              arena TEXT NOT NULL COLLATE NOCASE,
              script TEXT NOT NULL COLLATE NOCASE,
              by TEXT NOT NULL,
              PRIMARY KEY (arena, script)
            );
            CREATE TABLE IF NOT EXISTS arena_script_order (
              arena TEXT NOT NULL COLLATE NOCASE,
              script TEXT NOT NULL COLLATE NOCASE,
              pos INTEGER NOT NULL,
              PRIMARY KEY (arena, script)
            );
            """);
        MigrateScriptRowsToGame();
        Exec("""
            DROP INDEX IF EXISTS ux_arena_script_data;
            CREATE UNIQUE INDEX IF NOT EXISTS ux_arena_script_rows ON arena_script_data(arena COLLATE NOCASE, script COLLATE NOCASE, IFNULL(person_id, 0));
            CREATE INDEX IF NOT EXISTS ix_arena_script_data_person ON arena_script_data(arena COLLATE NOCASE, IFNULL(person_id, 0));
            """);
        EnsureScriptCopyTables();
    }

    /// <summary>
    /// Tables from before scripts had names (one game.lua per arena) get a script column, and every old row becomes the script
    /// "game"'s: its saved data, on/off state and staff lock carry on unchanged. Does nothing once done.
    /// </summary>
    private void MigrateScriptRowsToGame()
    {
        if (Scalar("SELECT COUNT(*) FROM pragma_table_info('arena_script_data') WHERE name = 'script'") == 0)
            Exec("ALTER TABLE arena_script_data ADD COLUMN script TEXT NOT NULL DEFAULT 'game' COLLATE NOCASE;");
        foreach (var (table, columns, shape) in new[]
        {
            ("arena_script_state", "enabled, off_reason, changed",
                "enabled INTEGER NOT NULL, off_reason TEXT NULL, changed TEXT NOT NULL"),
            ("arena_script_lock", "by", "by TEXT NOT NULL"),
        })
        {
            if (Scalar($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = 'script'") > 0) continue;
            lock (_gate)
            {
                Exec("BEGIN IMMEDIATE");
                try
                {
                    Exec($"""
                        CREATE TABLE {table}_new (
                          arena TEXT NOT NULL COLLATE NOCASE,
                          script TEXT NOT NULL COLLATE NOCASE,
                          {shape},
                          PRIMARY KEY (arena, script)
                        );
                        INSERT INTO {table}_new(arena, script, {columns}) SELECT arena, 'game', {columns} FROM {table};
                        DROP TABLE {table};
                        ALTER TABLE {table}_new RENAME TO {table};
                        """);
                    Exec("COMMIT");
                }
                catch
                {
                    try { Exec("ROLLBACK"); } catch { }
                    throw;
                }
            }
        }
    }

    /// <summary>The saved JSON for the arena (person null) or one pilot, or null when none.</summary>
    public string? ScriptData(string arena, long? person, string script = Game)
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT value FROM arena_script_data WHERE arena = $a AND script = $s AND IFNULL(person_id, 0) = $p",
                ("$a", arena), ("$s", script), ("$p", person ?? 0L));
            return c.ExecuteScalar() as string;
        }
    }

    /// <summary>Insert or replace the row. <paramref name="name"/> is the pilot's last-seen name (null for the arena row).</summary>
    public void SaveScriptData(string arena, long? person, string? name, string json, string script = Game)
    {
        lock (_gate)
            Run("""
                INSERT INTO arena_script_data(arena, script, person_id, name, value, updated_at) VALUES($a, $s, $p, $n, $v, $t)
                ON CONFLICT(arena, script, IFNULL(person_id, 0)) DO UPDATE SET name = excluded.name, value = excluded.value, updated_at = excluded.updated_at
                """, ("$a", arena), ("$s", script), ("$p", person is { } p ? p : DBNull.Value), ("$n", (object?)name ?? DBNull.Value), ("$v", json), ("$t", Now()));
    }

    /// <summary>Several rows in ONE transaction (one disk sync, all or nothing): a season reset would otherwise be a write per pilot.</summary>
    public void SaveScriptDataMany(string arena, IReadOnlyList<(long? Person, string? Name, string Json)> rows, string script = Game)
    {
        lock (_gate)
        {
            Run("BEGIN IMMEDIATE");
            try
            {
                foreach (var (person, name, json) in rows) SaveScriptData(arena, person, name, json, script);
                Run("COMMIT");
            }
            catch
            {
                try { Run("ROLLBACK"); } catch (Exception) { /* the original error is the one to report */ }
                throw;
            }
        }
    }

    /// <summary>The pilots' rows for a numeric key, highest first (n clamped to 1..50). A key that isn't a plain identifier gives nothing.</summary>
    public IReadOnlyList<(string Name, double Value)> TopScriptData(string arena, string key, int n, string script = Game)
    {
        var list = new List<(string, double)>();
        if (key == null || !ScriptKey.IsMatch(key)) return list;
        n = Math.Clamp(n, 1, 50);
        lock (_gate)
        {
            using var c = Cmd("""
                SELECT name, json_extract(value, '$.' || $k) AS v FROM arena_script_data
                WHERE arena = $a AND script = $s AND person_id IS NOT NULL AND name IS NOT NULL
                  AND json_type(value, '$.' || $k) IN ('integer', 'real')
                ORDER BY v DESC, name LIMIT $n
                """, ("$a", arena), ("$s", script), ("$k", key), ("$n", n));
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add((r.GetString(0), r.GetDouble(1)));
        }
        return list;
    }

    public IReadOnlyList<long> ScriptDataPersons(string arena, string script = Game) =>
        ScriptDataPeople(arena, script).Select(p => p.Person).ToList();

    /// <summary>Every pilot with a row and the name saved with it, in one query.</summary>
    public IReadOnlyList<(long Person, string? Name)> ScriptDataPeople(string arena, string script = Game)
    {
        var list = new List<(long, string?)>();
        lock (_gate)
        {
            using var c = Cmd("SELECT person_id, name FROM arena_script_data WHERE arena = $a AND script = $s AND person_id IS NOT NULL ORDER BY person_id",
                ("$a", arena), ("$s", script));
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add((r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1)));
        }
        return list;
    }

    /// <summary>
    /// Bytes the arena's OTHER scripts keep for the arena (person null) or one pilot: the per-arena caps (256 KB of arena data and
    /// 16 KB per pilot across all its scripts) count them with this script's own.
    /// </summary>
    public long OtherScriptsBytes(string arena, string script, long? person)
    {
        lock (_gate)
            return Scalar("""
                SELECT IFNULL(SUM(length(CAST(value AS BLOB))), 0) FROM arena_script_data
                WHERE arena = $a AND script <> $s AND IFNULL(person_id, 0) = $p
                """, ("$a", arena), ("$s", script), ("$p", person ?? 0L));
    }

    /// <summary>Whether a script other than <paramref name="script"/> keeps any data in the arena (one indexed lookup).</summary>
    public bool HasOtherScriptsData(string arena, string script)
    {
        lock (_gate)
            return Scalar("SELECT EXISTS(SELECT 1 FROM arena_script_data WHERE arena = $a AND script <> $s)", ("$a", arena), ("$s", script)) != 0;
    }

    /// <summary>The scripts of the arena that have saved data (a removed script's data stays until it is deleted).</summary>
    public IReadOnlyList<string> ScriptsWithData(string arena)
    {
        var list = new List<string>();
        lock (_gate)
        {
            using var c = Cmd("SELECT DISTINCT script FROM arena_script_data WHERE arena = $a ORDER BY script", ("$a", arena));
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add(r.GetString(0));
        }
        return list;
    }

    /// <summary>How much one script keeps: bytes over every row, and how many pilots have a row.</summary>
    public ScriptDataSize ScriptDataSizeOf(string arena, string script = Game)
    {
        lock (_gate)
        {
            using var c = Cmd("""
                SELECT IFNULL(SUM(length(CAST(value AS BLOB))), 0), COUNT(person_id) FROM arena_script_data WHERE arena = $a AND script = $s
                """, ("$a", arena), ("$s", script));
            using var r = c.ExecuteReader();
            r.Read();
            return new ScriptDataSize(r.GetInt64(0), (int)r.GetInt64(1));
        }
    }

    public ScriptState ScriptStateOf(string arena, string script = Game)
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT enabled, off_reason, changed FROM arena_script_state WHERE arena = $a AND script = $s", ("$a", arena), ("$s", script));
            using var r = c.ExecuteReader();
            if (!r.Read()) return new ScriptState(true, null, null);
            return new ScriptState(r.GetInt64(0) != 0, r.IsDBNull(1) ? null : r.GetString(1), Parse(r.GetString(2)));
        }
    }

    public void SetScriptState(string arena, bool on, string? offReason, string script = Game)
    {
        lock (_gate)
            Run("""
                INSERT INTO arena_script_state(arena, script, enabled, off_reason, changed) VALUES($a, $s, $e, $r, $t)
                ON CONFLICT(arena, script) DO UPDATE SET enabled = excluded.enabled, off_reason = excluded.off_reason, changed = excluded.changed
                """, ("$a", arena), ("$s", script), ("$e", on ? 1L : 0L), ("$r", on ? DBNull.Value : (object?)offReason ?? DBNull.Value), ("$t", Now()));
    }

    /// <summary>
    /// Who in zone staff switched the script off (the owner can't switch it on until they clear it), or null. A lock on every script
    /// of the arena (<see cref="AllScripts"/>) holds this one too.
    /// </summary>
    public string? ScriptStaffLock(string arena, string script = Game)
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT by FROM arena_script_lock WHERE arena = $a AND script IN ($s, '*') ORDER BY script = '*' DESC LIMIT 1",
                ("$a", arena), ("$s", script));
            return c.ExecuteScalar() as string;
        }
    }

    /// <summary>
    /// Sets (<paramref name="by"/> names the staff member) or clears (null) the staff lock on one script, or with
    /// <see cref="AllScripts"/> on all of them (clearing it then lifts every lock the arena has).
    /// </summary>
    public void SetScriptStaffLock(string arena, string? by, string script = Game)
    {
        lock (_gate)
        {
            if (by is null && script == AllScripts) Run("DELETE FROM arena_script_lock WHERE arena = $a", ("$a", arena));
            else if (by is null) Run("DELETE FROM arena_script_lock WHERE arena = $a AND script = $s", ("$a", arena), ("$s", script));
            else Run("INSERT INTO arena_script_lock(arena, script, by) VALUES($a, $s, $b) ON CONFLICT(arena, script) DO UPDATE SET by = excluded.by",
                ("$a", arena), ("$s", script), ("$b", by));
        }
    }

    /// <summary>The order the owner gave the arena's scripts (the order they were added unless reordered); scripts never listed are not in it.</summary>
    public IReadOnlyList<string> ScriptOrder(string arena)
    {
        var list = new List<string>();
        lock (_gate)
        {
            using var c = Cmd("SELECT script FROM arena_script_order WHERE arena = $a ORDER BY pos, script", ("$a", arena));
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add(r.GetString(0));
        }
        return list;
    }

    /// <summary>Replaces the arena's script order.</summary>
    public void SetScriptOrder(string arena, IReadOnlyList<string> scripts)
    {
        lock (_gate)
        {
            Run("BEGIN IMMEDIATE");
            try
            {
                Run("DELETE FROM arena_script_order WHERE arena = $a", ("$a", arena));
                for (var i = 0; i < scripts.Count; i++)
                    Run("INSERT OR IGNORE INTO arena_script_order(arena, script, pos) VALUES($a, $s, $p)", ("$a", arena), ("$s", scripts[i]), ("$p", (long)i));
                Run("COMMIT");
            }
            catch
            {
                try { Run("ROLLBACK"); } catch (Exception) { }
                throw;
            }
        }
    }

    /// <summary>A new script goes last in the arena's order (nothing changes when it is already listed).</summary>
    public void AddToScriptOrder(string arena, string script)
    {
        lock (_gate)
            Run("""
                INSERT OR IGNORE INTO arena_script_order(arena, script, pos)
                VALUES($a, $s, (SELECT IFNULL(MAX(pos), -1) + 1 FROM arena_script_order WHERE arena = $a))
                """, ("$a", arena), ("$s", script));
    }
}

/// <summary>What one script keeps: bytes over its rows and how many pilots have one.</summary>
public sealed record ScriptDataSize(long Bytes, int Pilots);
