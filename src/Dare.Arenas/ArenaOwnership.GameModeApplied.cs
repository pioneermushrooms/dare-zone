using Dare.Arenas.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// Game mode Phase 6: which game mode an arena plays (arenas/<arena>/gamemode-applied.json) and ?gamemode.
// Spec: docs/superpowers/specs/2026-11-30-game-mode-phase6-templates-design.md.
public sealed partial class ArenaOwnership
{
    private static string GameModeAppliedPath(string arena) => Path.Combine(ArenasDir, arena, GameModeApplied.FileName);

    /// <summary>The game mode last applied to <paramref name="arena"/> (its folder name), or null.</summary>
    internal GameModeApplied? GameModeAppliedOf(string arena)
    {
        try
        {
            var path = GameModeAppliedPath(arena);
            return File.Exists(path) ? GameModeApplied.Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Writes the record (to a .tmp file, then moved over), logging rather than throwing on failure.</summary>
    internal void RecordGameModeApplied(string arena, GameModeApplied record)
    {
        var path = GameModeAppliedPath(arena);
        try
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return;
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, GameModeApplied.ToJson(record));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log(LogLevel.Warn, $"[{arena}] can't write {GameModeApplied.FileName}: {ex.Message}");
        }
    }
}
