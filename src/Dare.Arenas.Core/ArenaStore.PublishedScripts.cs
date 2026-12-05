namespace Dare.Arenas.Core;

/// <summary>A script's published copy: the arena (its live name), the script, the SHA-256 of its text, who published it and when.</summary>
public sealed record PublishedScriptRecord(string Arena, string Script, string Sha256, string By, DateTimeOffset At);

// Public scripts (ADR 6, P1): the hash each publish pins per (arena, script), and the zone-wide PublicScripts switch staff flip
// while the zone runs. A public arena runs a script only when its file's hash is the recorded one (ScriptRules.PublicRun).
// Removing a record never touches the script's saved data (arena_script_data).
public sealed partial class ArenaStore
{
    private const string PublicScriptsSwitchName = "PublicScripts";

    private void EnsurePublishedScriptTables() => Exec("""
        CREATE TABLE IF NOT EXISTS arena_script_published (
          arena TEXT NOT NULL COLLATE NOCASE,
          script TEXT NOT NULL COLLATE NOCASE,
          sha256 TEXT NOT NULL,
          by TEXT NOT NULL,
          at TEXT NOT NULL,
          PRIMARY KEY (arena, script)
        );
        CREATE TABLE IF NOT EXISTS zone_switches (
          name TEXT PRIMARY KEY COLLATE NOCASE,
          value INTEGER NOT NULL,
          by TEXT NOT NULL,
          changed TEXT NOT NULL
        );
        """);

    /// <summary>The published copy of <paramref name="script"/> in <paramref name="arena"/>, or null when it was never published (or was removed).</summary>
    public PublishedScriptRecord? PublishedScript(string arena, string script)
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT arena, script, sha256, by, at FROM arena_script_published WHERE arena = $a AND script = $s", ("$a", arena), ("$s", script));
            using var r = c.ExecuteReader();
            return r.Read() ? new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), Parse(r.GetString(4))) : null;
        }
    }

    /// <summary>Every published script of the arena, by name.</summary>
    public IReadOnlyList<PublishedScriptRecord> PublishedScripts(string arena)
    {
        var list = new List<PublishedScriptRecord>();
        lock (_gate)
        {
            using var c = Cmd("SELECT arena, script, sha256, by, at FROM arena_script_published WHERE arena = $a ORDER BY script", ("$a", arena));
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), Parse(r.GetString(4))));
        }
        return list;
    }

    /// <summary>Pins the script's text: records its hash, who published it and now.</summary>
    public void SetPublishedScript(string arena, string script, string sha256, string by)
    {
        lock (_gate)
            Run("""
                INSERT INTO arena_script_published(arena, script, sha256, by, at) VALUES($a, $s, $h, $b, $t)
                ON CONFLICT(arena, script) DO UPDATE SET sha256 = excluded.sha256, by = excluded.by, at = excluded.at
                """, ("$a", arena), ("$s", script), ("$h", sha256.ToLowerInvariant()), ("$b", by), ("$t", Now()));
    }

    /// <summary>The script is no longer published (it left the draft): it stops in public. Its saved data stays.</summary>
    public void RemovePublishedScript(string arena, string script)
    {
        lock (_gate) Run("DELETE FROM arena_script_published WHERE arena = $a AND script = $s", ("$a", arena), ("$s", script));
    }

    /// <summary>
    /// Inside the caller's transaction: the name's publish records go when its arena is archived (discard, staff, idle; the folder
    /// moves away) or a new arena takes the name, so a reused name never inherits another arena's pins. Saved data is untouched.
    /// </summary>
    private void ForgetPublishedScripts(string arena) => Run("DELETE FROM arena_script_published WHERE arena = $a", ("$a", arena));

    /// <summary>The staff flip of PublicScripts made while the zone ran (kept across restarts), or null when staff haven't flipped it (the config decides).</summary>
    public bool? PublicScriptsSwitch()
    {
        lock (_gate)
        {
            using var c = Cmd("SELECT value FROM zone_switches WHERE name = $n", ("$n", PublicScriptsSwitchName));
            return c.ExecuteScalar() is long v ? v != 0 : null;
        }
    }

    /// <summary>Staff flip PublicScripts on or off (<paramref name="on"/> null: back to the config).</summary>
    public void SetPublicScriptsSwitch(bool? on, string by)
    {
        lock (_gate)
        {
            if (on is null) Run("DELETE FROM zone_switches WHERE name = $n", ("$n", PublicScriptsSwitchName));
            else Run("""
                INSERT INTO zone_switches(name, value, by, changed) VALUES($n, $v, $b, $t)
                ON CONFLICT(name) DO UPDATE SET value = excluded.value, by = excluded.by, changed = excluded.changed
                """, ("$n", PublicScriptsSwitchName), ("$v", on.Value ? 1L : 0L), ("$b", by), ("$t", Now()));
        }
    }
}
