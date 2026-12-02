using System.Globalization;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;
using SS.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// ?script (owner and co-mods, in the arena or its draft; smod and up: ?script off <arena>) and ?scriptinfo (smod and up).
// Scripts run in drafts and private arenas (ScriptRules), so every command works on the draft "#<name>" or the private arena
// the pilot is in. The name always comes from the store, never from what was typed.
public sealed partial class ArenaOwnership
{
    private const int ScriptInfoLogLines = 10;

    /// <summary>The arena a typed name means (a draft, else a private arena), spelled as the store has it; no role check.</summary>
    private ScriptTarget ScriptTargetNamed(string? raw)
    {
        var t = ScriptRules.Resolve(raw,
            Store.IsLiveDraft,
            a => Store.Get(a) is { Status: ArenaStatus.Active },
            a => Store.IsPrivate(a));
        if (t.Name is null) return t;
        return t with { Name = DraftRules.IsDraft(t.Name) ? DraftRules.DraftOf(Store.Draft(t.Name)!.Name) : Store.Get(t.Name)!.Name };
    }

    /// <summary>
    /// The arena a script command means for a pilot standing in <paramref name="arena"/>: a draft is itself; a private arena is itself
    /// (even if it also has a draft: it is the arena the pilot is in); a public one means its draft, if any.
    /// </summary>
    private ScriptTarget ScriptTargetHere(Arena? arena)
    {
        if (arena is null) return new(null, ScriptProblem.Unknown);
        var name = arena.BaseName;
        if (!DraftRules.IsDraft(name) && Store.IsPrivate(name) && Store.Get(name) is { Status: ArenaStatus.Active } mine)
            return new(mine.Name, ScriptProblem.None);
        return ScriptTargetNamed(name);
    }

    [CommandHelp(
        Targets = CommandTarget.None,
        Args = "[on | off | reload] | on|off <arena>",
        Description = """
            Your arena's script (game.lua; runs in drafts and private arenas, not public ones). ?script shows whether it runs, its last error and what it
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
        var here = ScriptTargetHere(player.Arena);
        if (here.Name is not { } draft)
        {
            Reply(player, here.Problem == ScriptProblem.Public
                ? ScriptRules.PublicRefusal
                : "Use this in your draft or your private arena.");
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

    /// <summary>True when <paramref name="rawArena"/> names the draft or private arena the pilot is in and has a role in.</summary>
    private bool IsOwnScriptArena(Player player, string rawArena)
    {
        var mine = ScriptTargetHere(player.Arena).Name;
        if (mine is null || player.Name is null || !player.Flags.Authenticated) return false;
        if (Store.RoleIn(mine, player.Name) is null) return false;
        // the typed name is the arena stood in, spelled as its arena or its draft ("?script off foo" inside "foo" with a draft "#foo")
        var typed = ScriptRequests.PublicName(rawArena);
        if (typed is not null && string.Equals(typed, DraftRules.PublicOf(mine), StringComparison.OrdinalIgnoreCase)) return true;
        return string.Equals(ScriptTargetNamed(rawArena).Name, mine, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Staff (cmd_arenaadmin): ?script off <arena> switches any script off and locks it so its owner can't undo it; ?script on <arena> lifts the lock.</summary>
    private void ScriptStaffSwitch(Player player, bool on, string rawArena)
    {
        if (!_capabilityManager.HasCapability(player, AdminCapability))
        {
            Reply(player, "Only zone staff (smod and up) can switch another arena's script.");
            return;
        }
        var target = ScriptTargetNamed(rawArena);
        if (target.Name is not { } name)
        {
            Reply(player, ScriptProblemText(target.Problem, rawArena));
            return;
        }
        Store.SetScriptStaffLock(name, on ? null : player.Name!);
        SetScriptOn(name, on, player.Name!);
        Reply(player, on ? $"Script of {name} switched on (staff lock lifted)." : $"Script of {name} switched off; its owner can't switch it on until staff do.");
    }

    private static string ScriptProblemText(ScriptProblem problem, string raw) => problem == ScriptProblem.Public
        ? ScriptRules.PublicRefusal
        : $"There is no draft or private arena '{raw}'.";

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
            the arena you are in (a draft or a private arena; for a public arena, its draft).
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
        var resolved = raw.Length > 0 ? ScriptTargetNamed(raw) : ScriptTargetHere(player.Arena);
        if (resolved.Name is not { } draft)
        {
            Reply(player, raw.Length > 0 ? ScriptProblemText(resolved.Problem, raw) : "Usage: ?scriptinfo <arena>  (or use it inside a draft or a private arena)");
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
