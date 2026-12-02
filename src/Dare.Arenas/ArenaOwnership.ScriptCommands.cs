using System.Globalization;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;
using SS.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// ?script (owner and co-mods, in the arena or its draft; smod and up: ?script off <arena>) and ?scriptinfo (smod and up).
// Scripts run in draft arenas only (S1), so every command works on the draft "#<name>" of the arena the pilot is in.
public sealed partial class ArenaOwnership
{
    private const int ScriptInfoLogLines = 10;

    /// <summary>The draft a script command means: the arena the pilot is in if it is a draft, else the draft of that arena. Null if none.</summary>
    private string? ScriptDraftOf(Arena? arena)
    {
        if (arena is null) return null;
        var name = DraftRules.IsDraft(arena.Name) ? arena.Name : DraftRules.DraftOf(arena.Name);
        return Store.Draft(name) is null ? null : name.ToLowerInvariant();
    }

    [CommandHelp(
        Targets = CommandTarget.None,
        Args = "[on | off | reload] | on|off <arena>",
        Description = """
            Your arena's script (game.lua, draft arenas only for now). ?script shows whether it runs, its last error and what it
            used; on / off switch it; reload reads game.lua again. Owners and co-mods only, in the arena or its draft.
            Smod and up: ?script off <arena> switches any arena's script off for good (the owner can't undo it); ?script on <arena> lifts that.
            """)]
    private void Command_script(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (player.Name is null) return;
        var (verb, rest) = SplitFirst(parameters);
        verb = verb.ToLowerInvariant();

        // ?script off|on <arena>: staff; naming your own draft is just the plain command
        if (verb is "off" or "on" && rest.Length > 0 && !IsOwnScriptArena(player, rest.Trim()))
        {
            ScriptStaffSwitch(player, verb == "on", rest.Trim());
            return;
        }
        if (verb is "off" or "on" && rest.Length > 0) rest = "";
        if (verb is not ("" or "on" or "off" or "reload") || rest.Length > 0)
        {
            Reply(player, "Usage: ?script   or   ?script on | off | reload");
            return;
        }
        if (!player.Flags.Authenticated)
        {
            Reply(player, "Your name is not authenticated, so arena owner commands are not available. Log in with your password.");
            return;
        }
        if (ScriptDraftOf(player.Arena) is not { } draft)
        {
            Reply(player, "Scripts run in draft arenas for now: use this in your draft (see ?draft).");
            return;
        }
        var action = verb == "" ? ScriptAction.Read : ScriptAction.Switch;
        if (ScriptRights.Refusal(Store.RoleIn(draft, player.Name), action, turningOn: verb == "on", Store.ScriptStaffLock(draft)) is { } refused)
        {
            Reply(player, refused);
            return;
        }
        var hasFile = File.Exists(Path.Combine(ArenasDir, draft, ScriptFile));

        switch (verb)
        {
            case "":
                foreach (var line in ScriptStatusLines(draft, hasFile)) Reply(player, Latin1(line));
                break;
            case "on" or "reload" when !hasFile:
                Reply(player, $"{draft} has no game.lua yet: save one from the arena's script page.");
                break;
            case "on" or "reload" when (verb == "on" || Store.ScriptStateOf(draft).On) && ScriptReloads.TryTake(draft) is { } tooFast:
                Reply(player, tooFast);
                break;
            case "on":
                SetScriptOn(draft, true, player.Name);
                Reply(player, "Script switched on.");
                break;
            case "off":
                SetScriptOn(draft, false, player.Name);
                Reply(player, "Script switched off.");
                break;
            case "reload":
                if (!Store.ScriptStateOf(draft).On) { Reply(player, "The script is off: ?script on to run it."); break; }
                ReloadScript(draft);
                Reply(player, "Reloading game.lua.");
                break;
        }
    }

    /// <summary>True when <paramref name="rawArena"/> names the draft the pilot is in and has a role in.</summary>
    private bool IsOwnScriptArena(Player player, string rawArena)
    {
        var mine = ScriptDraftOf(player.Arena);
        if (mine is null || player.Name is null || !player.Flags.Authenticated) return false;
        var named = (DraftRules.IsDraft(rawArena) ? rawArena : DraftRules.DraftOf(rawArena)).ToLowerInvariant();
        return named == mine && Store.RoleIn(mine, player.Name) is not null;
    }

    /// <summary>Staff (cmd_arenaadmin): ?script off <arena> switches any script off and locks it so its owner can't undo it; ?script on <arena> lifts the lock.</summary>
    private void ScriptStaffSwitch(Player player, bool on, string rawArena)
    {
        if (!_capabilityManager.HasCapability(player, AdminCapability))
        {
            Reply(player, "Only zone staff (smod and up) can switch another arena's script.");
            return;
        }
        var name = DraftRules.IsDraft(rawArena) ? rawArena : DraftRules.DraftOf(rawArena);
        if (Store.Draft(name) is null)
        {
            Reply(player, $"There is no draft arena '{rawArena}' (scripts run in drafts for now).");
            return;
        }
        name = name.ToLowerInvariant();
        Store.SetScriptStaffLock(name, on ? null : player.Name!);
        SetScriptOn(name, on, player.Name!);
        Reply(player, on ? $"Script of {name} switched on (staff lock lifted)." : $"Script of {name} switched off; its owner can't switch it on until staff do.");
    }

    /// <summary>The ?script lines: state, last error, time used, handlers and kept memory.</summary>
    private List<string> ScriptStatusLines(string draft, bool hasFile)
    {
        var info = ScriptInfo(draft);
        var lines = new List<string>();
        if (!hasFile) { lines.Add($"{draft}: no game.lua."); return lines; }
        var state = info.Running ? "ON (running)" : info.State.On ? "on, not running" : "OFF" + (info.State.OffReason is { } why ? $" ({why})" : "");
        lines.Add($"Script of {draft}: {state}.");
        if (info.Stats is { } s)
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"  {s.MsLastSecond:0.0} ms in the last second (limit {Dare.Arenas.Core.Scripting.ArenaScript.MsPerSecond:0}), {s.Handlers} handlers, about {s.MemoryEstimate / 1024.0 / 1024.0:0.0} MB kept, {s.Overruns} overruns in the last minute."));
        var last = info.Log.LastOrDefault(l => l.StartsWith("load failed:", StringComparison.Ordinal) || l.Contains("error", StringComparison.OrdinalIgnoreCase));
        lines.Add(last is null ? "  No error." : "  Last error: " + last);
        return lines;
    }

    [CommandHelp(
        Targets = CommandTarget.None,
        Args = "[arena]",
        Description = """
            Staff: an arena script's numbers (time used, handlers, memory, overruns) and its last 10 log lines. With no arena,
            the arena you are in (a draft's own, or the draft of a live arena).
            """)]
    private void Command_scriptinfo(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (player.Name is null) return;
        if (!_capabilityManager.HasCapability(player, AdminCapability))
        {
            Reply(player, "Only zone staff (smod and up) can use ?scriptinfo.");
            return;
        }
        var raw = parameters.Trim().ToString();
        string? draft;
        if (raw.Length > 0) draft = Store.Draft(DraftRules.DraftOf(raw)) is null ? null : DraftRules.DraftOf(raw).ToLowerInvariant();
        else draft = ScriptDraftOf(player.Arena);
        if (draft is null)
        {
            Reply(player, raw.Length > 0 ? $"There is no draft arena '{raw}'." : "Usage: ?scriptinfo <arena>  (or use it inside a draft)");
            return;
        }
        var hasFile = File.Exists(Path.Combine(ArenasDir, draft, ScriptFile));
        // Log lines and load errors carry script text: Latin1 also turns any control character into '?'.
        foreach (var line in ScriptStatusLines(draft, hasFile)) Reply(player, Latin1(line));
        var log = ScriptInfo(draft).Log;
        if (log.Count == 0) { Reply(player, "  (log is empty)"); return; }
        foreach (var l in log.TakeLast(ScriptInfoLogLines)) Reply(player, Latin1("  " + (l.Length > 180 ? l[..180] : l)));
    }
}
