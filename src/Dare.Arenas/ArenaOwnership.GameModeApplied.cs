using Dare.Arenas.Core;
using SS.Core;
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

    // ---- ?gamemode ------------------------------------------------------------------------------------

    [CommandHelp(
        Targets = CommandTarget.None,
        Args = "[list | <number or name>]",
        Description = """
            Shows the game mode this arena plays (the last one applied from the site or here). Owners and
            co-mods: ?gamemode list shows your account's game modes, and ?gamemode <number or name> applies
            one to this arena now, with the same checks as Apply on the site.
            """)]
    private void Command_gamemode(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (player.Arena is not { } current || player.Name is null) return;
        var (verb, arg) = GameModeCommand.Parse(parameters);
        var owned = Store.OwnedOrDraft(current.BaseName.ToLowerInvariant());
        var shown = GameModeCommand.ShowLines(owned is null ? null : GameModeAppliedOf(owned.Name));
        if (verb == GameModeCommand.Verb.Show)
        {
            foreach (var line in shown) Reply(player, line);
            return;
        }
        if (owned is null || !player.Flags.Authenticated || Store.RoleIn(owned.Name, player.Name) is null)
        {
            foreach (var line in shown) Reply(player, line);
            Reply(player, "Only the arena's owners and co-mods can switch game modes.");
            return;
        }
        if (Store.PersonOfName(player.Name) is not { } person)
        {
            Reply(player, "Sign in with your account to use your game modes.");
            return;
        }
        var modes = Store.GameModes(person);
        if (verb == GameModeCommand.Verb.List)
        {
            foreach (var line in GameModeCommand.ListLines(modes)) Reply(player, line);
            return;
        }
        var pick = GameModeCommand.Pick(modes, arg);
        if (pick.Mode is not { } mode || Store.GameModeOf(person, mode.Id) is not { } saved)
        {
            Reply(player, pick.Message ?? "That game mode isn't in your collection any more.");
            return;
        }
        var arenaName = owned.Name;
        var actor = player.Name;
        var settings = saved.Settings.ToList();
        WithOwnConfig(player, arenaName, ownerOnly: false, cfg =>
        {
            var batch = ApplySettings(cfg, arenaName, actor, settings);
            var r = ReportBatch(player, batch);
            if (!r.Ok) return r;
            var before = GameModeAppliedOf(arenaName);
            RecordGameModeApplied(arenaName, GameModeApplied.From(mode.Id, person, actor, DateTimeOffset.UtcNow, saved.Name, saved.MadeBy, saved.Data));
            // tell the arena when its game changed (not for a repeat that changed nothing)
            var news = before is null || before.ModeId != mode.Id || before.Person != person || batch.Rows.Any(x => x.Status == "change");
            if (news && _arenaManager.FindArena(arenaName) is { } live) _chat.SendArenaMessage(live, $"Game mode is now {saved.Name} (set by {actor}).");
            Log(LogLevel.Info, $"{actor} applied game mode {mode.Id} \"{saved.Name}\" to [{arenaName}] in game: {r.Message}");
            return r with { Message = $"Applied {saved.Name}: {r.Message}" };
        });
    }
}

