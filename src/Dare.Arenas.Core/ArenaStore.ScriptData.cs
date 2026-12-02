using System.Globalization;
using System.Text.RegularExpressions;

namespace Dare.Arenas.Core;

/// <summary>Whether an arena's script runs, and why not when it doesn't.</summary>
public sealed record ScriptState(bool On, string? OffReason, DateTimeOffset? Changed);

// Saved data for arena scripts: one row per arena (person NULL) and one per pilot (person id), as JSON.
// Keyed by the arena name as written, so a draft (#name) and the live arena keep separate data.
public sealed partial class ArenaStore
{
    private static readonly Regex ScriptKey = new("^[A-Za-z_][A-Za-z0-9_]{0,31}\\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private void EnsureScriptTables() => Exec("""
        CREATE TABLE IF NOT EXISTS arena_script_data (
          arena TEXT NOT NULL COLLATE NOCASE,
          person_id INTEGER NULL,
          name TEXT NULL,
          value TEXT NOT NULL,
          updated_at TEXT NOT NULL
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ux_arena_script_data ON arena_script_data(arena COLLATE NOCASE, IFNULL(person_id, 0));
        CREATE TABLE IF NOT EXISTS arena_script_state (
          arena TEXT PRIMARY KEY COLLATE NOCASE,
          enabled INTEGER NOT NULL,
          off_reason TEXT NULL,
          changed TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS arena_script_lock (
          arena TEXT PRIMARY KEY COLLATE NOCASE,
          by TEXT NOT NULL
        );
        """);

    /// <summary>The saved JSON for the arena (person null) or one pilot, or null when none.</summary>
    public string? ScriptData(string arena, long? person)
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT value FROM arena_script_data WHERE arena = $a AND IFNULL(person_id, 0) = $p", ("$a", arena), ("$p", person ?? 0L));
            return c.ExecuteScalar() as string;
        }
    }

    /// <summary>Insert or replace the row. <paramref name="name"/> is the pilot's last-seen name (null for the arena row).</summary>
    public void SaveScriptData(string arena, long? person, string? name, string json)
    {
        lock (_gate)
            Run("""
                INSERT INTO arena_script_data(arena, person_id, name, value, updated_at) VALUES($a, $p, $n, $v, $t)
                ON CONFLICT(arena, IFNULL(person_id, 0)) DO UPDATE SET name = excluded.name, value = excluded.value, updated_at = excluded.updated_at
                """, ("$a", arena), ("$p", person is { } p ? p : DBNull.Value), ("$n", (object?)name ?? DBNull.Value), ("$v", json), ("$t", Now()));
    }

    /// <summary>Several rows in ONE transaction (one disk sync, all or nothing): a season reset would otherwise be a write per pilot.</summary>
    public void SaveScriptDataMany(string arena, IReadOnlyList<(long? Person, string? Name, string Json)> rows)
    {
        lock (_gate)
        {
            Run("BEGIN IMMEDIATE");
            try
            {
                foreach (var (person, name, json) in rows) SaveScriptData(arena, person, name, json);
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
    public IReadOnlyList<(string Name, double Value)> TopScriptData(string arena, string key, int n)
    {
        var list = new List<(string, double)>();
        if (key == null || !ScriptKey.IsMatch(key)) return list;
        n = Math.Clamp(n, 1, 50);
        lock (_gate)
        {
            using var c = Cmd("""
                SELECT name, json_extract(value, '$.' || $k) AS v FROM arena_script_data
                WHERE arena = $a AND person_id IS NOT NULL AND name IS NOT NULL
                  AND json_type(value, '$.' || $k) IN ('integer', 'real')
                ORDER BY v DESC, name LIMIT $n
                """, ("$a", arena), ("$k", key), ("$n", n));
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add((r.GetString(0), r.GetDouble(1)));
        }
        return list;
    }

    public IReadOnlyList<long> ScriptDataPersons(string arena)
    {
        var list = new List<long>();
        lock (_gate)
        {
            using var c = Cmd("SELECT person_id FROM arena_script_data WHERE arena = $a AND person_id IS NOT NULL ORDER BY person_id", ("$a", arena));
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add(r.GetInt64(0));
        }
        return list;
    }

    /// <summary>Every pilot with a row and the name saved with it, in one query.</summary>
    public IReadOnlyList<(long Person, string? Name)> ScriptDataPeople(string arena)
    {
        var list = new List<(long, string?)>();
        lock (_gate)
        {
            using var c = Cmd("SELECT person_id, name FROM arena_script_data WHERE arena = $a AND person_id IS NOT NULL ORDER BY person_id", ("$a", arena));
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add((r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1)));
        }
        return list;
    }

    public void WipeScriptData(string arena)
    {
        lock (_gate) Run("DELETE FROM arena_script_data WHERE arena = $a", ("$a", arena));
    }

    public ScriptState ScriptStateOf(string arena)
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT enabled, off_reason, changed FROM arena_script_state WHERE arena = $a", ("$a", arena));
            using var r = c.ExecuteReader();
            if (!r.Read()) return new ScriptState(true, null, null);
            return new ScriptState(r.GetInt64(0) != 0, r.IsDBNull(1) ? null : r.GetString(1), Parse(r.GetString(2)));
        }
    }

    public void SetScriptState(string arena, bool on, string? offReason)
    {
        lock (_gate)
            Run("""
                INSERT INTO arena_script_state(arena, enabled, off_reason, changed) VALUES($a, $e, $r, $t)
                ON CONFLICT(arena) DO UPDATE SET enabled = excluded.enabled, off_reason = excluded.off_reason, changed = excluded.changed
                """, ("$a", arena), ("$e", on ? 1L : 0L), ("$r", on ? DBNull.Value : (object?)offReason ?? DBNull.Value), ("$t", Now()));
    }

    /// <summary>Who in zone staff switched the arena's script off (the owner can't switch it on until they clear it), or null.</summary>
    public string? ScriptStaffLock(string arena)
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT by FROM arena_script_lock WHERE arena = $a", ("$a", arena));
            return c.ExecuteScalar() as string;
        }
    }

    /// <summary>Sets (<paramref name="by"/> names the staff member) or clears (null) the staff lock.</summary>
    public void SetScriptStaffLock(string arena, string? by)
    {
        lock (_gate)
        {
            if (by is null) Run("DELETE FROM arena_script_lock WHERE arena = $a", ("$a", arena));
            else Run("INSERT INTO arena_script_lock(arena, by) VALUES($a, $b) ON CONFLICT(arena) DO UPDATE SET by = excluded.by", ("$a", arena), ("$b", by));
        }
    }
}
