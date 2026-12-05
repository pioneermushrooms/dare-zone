using System.Globalization;
using System.Text;
using System.Text.Json;
using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Core;

/// <summary>A kept copy of one script's saved data: why it was kept (deleted, daily, replaced by a restore), who, when and how big.</summary>
public sealed record ScriptDataCopy(long Id, string Arena, string Script, string Kind, string By, DateTimeOffset At, long Bytes, int Pilots);

/// <summary>A staff restore: done, or refused with why (nothing changed then).</summary>
public sealed record ScriptRestoreResult(bool Ok, string Message);

// The safety net for saved script data (ADR 6, P1): deleting a script's data keeps a copy for 7 days, and once a day each script's
// data is copied and kept 7 days, so staff can restore it after a mistaken delete or a script that reset its own data by accident.
// A restore that would go over the script's or the arena's cap is refused with the sizes, never cut short; the data it replaces is
// kept as a copy too, so a restore can be undone the same way.
public sealed partial class ArenaStore
{
    /// <summary>
    /// Kinds of kept copy: a delete, the daily copy, the data a restore replaced, and a draft's rows that its arena already had
    /// (when a draft becomes its arena, the arena's own row wins and the draft's is kept here, NR18).
    /// </summary>
    public const string CopyDeleted = "deleted", CopyDaily = "daily", CopyReplaced = "replaced", CopyMerged = "draft rows";
    public static readonly TimeSpan CopyKeep = TimeSpan.FromDays(7), DailyEvery = TimeSpan.FromDays(1);

    private void EnsureScriptCopyTables() => Exec("""
        CREATE TABLE IF NOT EXISTS arena_script_copies (
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          arena TEXT NOT NULL COLLATE NOCASE,
          script TEXT NOT NULL COLLATE NOCASE,
          kind TEXT NOT NULL,
          by TEXT NOT NULL,
          at TEXT NOT NULL,
          bytes INTEGER NOT NULL,
          pilots INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS arena_script_copy_rows (
          copy_id INTEGER NOT NULL,
          person_id INTEGER NULL,
          name TEXT NULL,
          value TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_arena_script_copy_rows ON arena_script_copy_rows(copy_id);
        """);

    /// <summary>
    /// Deletes one script's saved data (the arena row and every pilot's) and keeps a copy for 7 days. Returns the copy's id, or null
    /// when there was nothing to delete. This is the only way saved data is deleted.
    /// </summary>
    public long? DeleteScriptData(string arena, string script, string by)
    {
        long? id = null;
        Tx(() =>
        {
            id = CopyRows(arena, script, CopyDeleted, by);
            Run("DELETE FROM arena_script_data WHERE arena = $a AND script = $s", ("$a", arena), ("$s", script));
            return Ok("");
        });
        return id;
    }

    /// <summary>
    /// Once a day per script: a copy of every script's data that has no daily copy from the last 24 hours, and copies older than
    /// 7 days go. Returns how many copies it made.
    /// </summary>
    public int KeepDailyScriptCopies()
    {
        PruneScriptDataCopies();
        var since = Fmt(_clock() - DailyEvery);
        var due = new List<(string Arena, string Script)>();
        lock (_gate)
        {
            using var c = Cmd("""
                SELECT DISTINCT d.arena, d.script FROM arena_script_data d
                WHERE NOT EXISTS (SELECT 1 FROM arena_script_copies k
                                  WHERE k.arena = d.arena AND k.script = d.script AND k.kind = 'daily' AND k.at > $since)
                ORDER BY d.arena, d.script
                """, ("$since", since));
            using var r = c.ExecuteReader();
            while (r.Read()) due.Add((r.GetString(0), r.GetString(1)));
        }
        var made = 0;
        foreach (var (arena, script) in due)
            Tx(() =>
            {
                if (CopyRows(arena, script, CopyDaily, "zone") is not null) made++;
                return Ok("");
            });
        return made;
    }

    /// <summary>The kept copies of the arena's data (one script, or all with null), newest first; none older than 7 days.</summary>
    public IReadOnlyList<ScriptDataCopy> ScriptDataCopies(string arena, string? script = null)
    {
        PruneScriptDataCopies();
        var list = new List<ScriptDataCopy>();
        lock (_gate)
        {
            using var c = Cmd("""
                SELECT id, arena, script, kind, by, at, bytes, pilots FROM arena_script_copies
                WHERE arena = $a AND ($s IS NULL OR script = $s) ORDER BY at DESC, id DESC
                """, ("$a", arena), ("$s", (object?)script ?? DBNull.Value));
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add(ReadCopy(r));
        }
        return list;
    }

    public ScriptDataCopy? ScriptDataCopyById(long id)
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT id, arena, script, kind, by, at, bytes, pilots FROM arena_script_copies WHERE id = $i AND at > $old",
                ("$i", id), ("$old", Fmt(_clock() - CopyKeep)));
            using var r = c.ExecuteReader();
            return r.Read() ? ReadCopy(r) : null;
        }
    }

    /// <summary>
    /// Staff: puts a kept copy back as its script's saved data. Refused, with the sizes, when a row would go over the script's caps
    /// (64 KB arena data, 4 KB per pilot) or the arena's (256 KB of arena data and 16 KB per pilot over all its scripts). The data it
    /// replaces is kept as a copy first.
    /// </summary>
    public ScriptRestoreResult RestoreScriptData(long copyId, string by)
    {
        ScriptRestoreResult? result = null;
        Tx(() =>
        {
            using (var c = Cmd("SELECT arena, script FROM arena_script_copies WHERE id = $i AND at > $old", ("$i", copyId), ("$old", Fmt(_clock() - CopyKeep))))
            using (var r = c.ExecuteReader())
            {
                if (!r.Read())
                {
                    result = new(false, $"There is no kept copy {copyId} (copies are kept {CopyKeep.TotalDays:0} days).");
                    return Fail("");
                }
                var arena = r.GetString(0);
                var script = r.GetString(1);
                r.Close();
                var rows = CopyRowsOf(copyId);
                if (RestoreProblem(arena, script, rows) is { } problem)
                {
                    result = new(false, "Not restored: " + problem);
                    return Fail("");
                }
                CopyRows(arena, script, CopyReplaced, by);
                Run("DELETE FROM arena_script_data WHERE arena = $a AND script = $s", ("$a", arena), ("$s", script));
                var now = Now();
                foreach (var (person, name, value) in rows)
                    Run("INSERT INTO arena_script_data(arena, script, person_id, name, value, updated_at) VALUES($a, $s, $p, $n, $v, $t)",
                        ("$a", arena), ("$s", script), ("$p", person is { } p ? p : DBNull.Value), ("$n", (object?)name ?? DBNull.Value), ("$v", value), ("$t", now));
                AddEvent(now, arena, by, "script-data-restore", $"{script} from copy {copyId}");
                var pilots = rows.Count(x => x.Person is not null);
                result = new(true, $"Restored {arena}/{script} from copy {copyId}: {Kb(rows.Sum(x => Bytes(x.Value)))}, {pilots} pilot{(pilots == 1 ? "" : "s")}.");
                return Ok("");
            }
        });
        return result!;
    }

    /// <summary>One JSON file of a script's saved data: the arena data and every pilot's (person id, last name, data).</summary>
    public string ExportScriptData(string arena, string script)
    {
        List<(long? Person, string? Name, string Value)> rows;
        lock (_gate) rows = DataRowsOf(arena, script);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("arena", arena);
            w.WriteString("script", script);
            w.WriteString("exported", Now());
            w.WritePropertyName("arenaData");
            var arenaRow = rows.FirstOrDefault(r => r.Person is null);
            if (arenaRow.Value is null) w.WriteNullValue(); else WriteJson(w, arenaRow.Value);
            w.WriteStartArray("pilots");
            foreach (var (person, name, value) in rows.Where(r => r.Person is not null))
            {
                w.WriteStartObject();
                w.WriteNumber("person", person!.Value);
                if (name is null) w.WriteNull("name"); else w.WriteString("name", name);
                w.WritePropertyName("data");
                WriteJson(w, value);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>A stored value as JSON (what the engine saved); a row that isn't valid JSON goes in as a string.</summary>
    private static void WriteJson(Utf8JsonWriter w, string value)
    {
        try
        {
            using var doc = JsonDocument.Parse(value);
            doc.RootElement.WriteTo(w);
        }
        catch (JsonException) { w.WriteStringValue(value); }
    }

    private string? RestoreProblem(string arena, string script, List<(long? Person, string? Name, string Value)> rows)
    {
        foreach (var (person, name, value) in rows)
        {
            var bytes = Bytes(value);
            var own = person is null ? ScriptValues.MaxArenaBytes : ScriptValues.MaxPilotBytes;
            var total = person is null ? ScriptValues.MaxArenaTotalBytes : ScriptValues.MaxPilotTotalBytes;
            var what = person is null ? "the arena data" : $"the data of {name ?? "pilot " + person}";
            if (bytes > own) return $"{what} is {Kb(bytes)}, over the {Kb(own)} a script may keep.";
            var others = OtherScriptsBytes(arena, script, person);
            if (others + bytes > total)
                return $"{what} is {Kb(bytes)} and the arena's other scripts keep {Kb(others)}: together over the {Kb(total)} an arena may keep.";
        }
        return null;
    }

    /// <summary>
    /// Copies the script's current rows into a new kept copy (inside the caller's transaction). Null when it has none.
    /// <paramref name="from"/> reads another arena's rows (a draft's) into a copy listed under <paramref name="arena"/>.
    /// </summary>
    private long? CopyRows(string arena, string script, string kind, string by, string? from = null)
    {
        from ??= arena;
        var rows = DataRowsOf(from, script);
        if (rows.Count == 0) return null;
        Run("INSERT INTO arena_script_copies(arena, script, kind, by, at, bytes, pilots) VALUES($a, $s, $k, $b, $t, $n, $p)",
            ("$a", arena), ("$s", script), ("$k", kind), ("$b", by), ("$t", Now()),
            ("$n", rows.Sum(r => Bytes(r.Value))), ("$p", (long)rows.Count(r => r.Person is not null)));
        var id = Scalar("SELECT last_insert_rowid()");
        Run("INSERT INTO arena_script_copy_rows(copy_id, person_id, name, value) SELECT $i, person_id, name, value FROM arena_script_data WHERE arena = $a AND script = $s",
            ("$i", id), ("$a", from), ("$s", script));
        return id;
    }

    private List<(long? Person, string? Name, string Value)> DataRowsOf(string arena, string script)
    {
        var rows = new List<(long?, string?, string)>();
        using var c = Cmd("SELECT person_id, name, value FROM arena_script_data WHERE arena = $a AND script = $s ORDER BY IFNULL(person_id, 0)",
            ("$a", arena), ("$s", script));
        using var r = c.ExecuteReader();
        while (r.Read()) rows.Add((r.IsDBNull(0) ? null : r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2)));
        return rows;
    }

    private List<(long? Person, string? Name, string Value)> CopyRowsOf(long copyId)
    {
        var rows = new List<(long?, string?, string)>();
        using var c = Cmd("SELECT person_id, name, value FROM arena_script_copy_rows WHERE copy_id = $i ORDER BY IFNULL(person_id, 0)", ("$i", copyId));
        using var r = c.ExecuteReader();
        while (r.Read()) rows.Add((r.IsDBNull(0) ? null : r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2)));
        return rows;
    }

    /// <summary>Copies older than 7 days go, with their rows.</summary>
    private void PruneScriptDataCopies()
    {
        var old = Fmt(_clock() - CopyKeep);
        Tx(() =>
        {
            Run("DELETE FROM arena_script_copy_rows WHERE copy_id IN (SELECT id FROM arena_script_copies WHERE at <= $old)", ("$old", old));
            Run("DELETE FROM arena_script_copies WHERE at <= $old", ("$old", old));
            return Ok("");
        });
    }

    private ScriptDataCopy ReadCopy(Microsoft.Data.Sqlite.SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), Parse(r.GetString(5)), r.GetInt64(6), (int)r.GetInt64(7));

    private static long Bytes(string s) => Encoding.UTF8.GetByteCount(s);

    /// <summary>A size for people: "512 bytes", "3.2 KB".</summary>
    public static string Kb(long bytes) => bytes < 1024
        ? $"{bytes} bytes"
        : (bytes / 1024.0).ToString(bytes % 1024 == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " KB";
}
