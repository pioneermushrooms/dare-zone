using System.Globalization;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;
using SS.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// ?script (owner and co-mods, in the arena or its draft; smod and up: ?script off <arena>), ?scriptinfo and ?publicscripts
// (smod and up). Every command works on the draft "#<name>", the private arena or the public arena the pilot is in (a public
// arena runs only its published copy: ADR 6). The name always comes from the store, never from what was typed.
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
    /// The arena a script command means for a pilot standing in <paramref name="arena"/>: a draft is itself; an active private or
    /// public arena is itself (even if it also has a draft: it is the arena the pilot is in, and since ADR 6 a public arena runs its
    /// published script, which its owner can switch).
    /// </summary>
    private ScriptTarget ScriptTargetHere(Arena? arena)
    {
        if (arena is null) return new(null, ScriptProblem.Unknown);
        var name = arena.BaseName;
        if (!DraftRules.IsDraft(name) && Store.Get(name) is { Status: ArenaStatus.Active } mine)
            return new(mine.Name, ScriptProblem.None);
        return ScriptTargetNamed(name);
    }

    /// <summary>
    /// The arena a staff command names: "#foo" is the draft; "foo" is the public arena itself when it is public (where its published
    /// script runs), else what owners' commands resolve ("#foo" if there is a draft, else the private arena).
    /// </summary>
    private ScriptTarget ScriptTargetForStaff(string raw)
    {
        if (!DraftRules.IsDraft(raw.Trim()) && ScriptRequests.PublicName(raw) is { } pub
            && Store.Get(pub) is { Status: ArenaStatus.Active } live && !Store.IsPrivate(live.Name))
            return new(live.Name, ScriptProblem.None);
        return ScriptTargetNamed(raw);
    }

    [CommandHelp(
        Targets = CommandTarget.None,
        Args = "[on | off | reload | publish] | on|off <arena>",
        Description = """
            Your arena's script (game.lua). It runs in drafts and private arenas, and in a public arena only as the copy ?publish published.
            ?script shows whether it runs (and why not), its last error and what it used; on / off switch it (off keeps its saved data);
            reload reads game.lua again; publish (owner, in a private arena) pins the script so it keeps running when the arena goes public.
            Owners and co-mods only, in the arena or its draft.
            Smod and up: ?script off <arena> switches any arena's script off for good, public arenas too (the owner can't undo it);
            ?script on <arena> lifts that. "<arena>" is the live arena; "#<arena>" its draft.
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
        if (verb is not ("" or "on" or "off" or "reload" or "publish") || rest.Length > 0)
        {
            Reply(player, "Usage: ?script   or   ?script on | off | reload | publish");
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
        // publishing pins what runs in public: the owner's, like saving
        var action = verb == "" ? ScriptAction.Read : verb == "publish" ? ScriptAction.Save : ScriptAction.Switch;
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
            case "publish":
                Reply(player, Latin1(PublishPrivateScript(draft, hasFile, player.Name)));
                break;
        }
    }

    /// <summary>
    /// ?script publish in a private arena (one with no draft, tested in place): the same check as ?publish (on, not staff-locked, it
    /// compiles), then the zone records its hash, so the script keeps running when the arena is made public.
    /// </summary>
    private string PublishPrivateScript(string arena, bool hasFile, string by)
    {
        if (DraftRules.IsDraft(arena)) return "A draft's script is published with ?publish, with the rest of the draft.";
        if (!Store.IsPrivate(arena)) return "This arena is public: change the script in its draft, then ?publish.";
        if (!hasFile) return $"{arena} has no game.lua to publish.";
        var plan = ScriptRules.PlanPublish(ScriptsForPublish(arena), []);
        if (plan.Refused.Count > 0) return plan.Refused[0].Replace(" The live arena keeps the copy it had.", "", StringComparison.Ordinal);
        ApplyScriptPublish(arena, plan, by);
        Log(LogLevel.Info, $"{by} published the script of private arena {arena}.");
        return $"Script {ScriptRules.DefaultScript} published: it keeps running when {arena} is made public. Change it later and it stops in public until you publish again.";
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
        var target = ScriptTargetForStaff(rawArena);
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
        : $"There is no draft, private or player-owned public arena '{raw}'.";

    /// <summary>The ?script lines: state, last error, time used, handlers and kept memory.</summary>
    private List<string> ScriptStatusLines(string draft, bool hasFile)
    {
        var info = ScriptInfo(draft);
        var lines = new List<string>();
        if (!hasFile) { lines.Add($"{draft}: no game.lua."); return lines; }
        var state = info.Running ? "ON (running)" : info.State.On ? "on, not running" : "OFF" + (info.State.OffReason is { } why ? $" ({why})" : "");
        lines.Add($"Script of {draft}: {state}.");
        if (!DraftRules.IsDraft(draft)) lines.AddRange(PublishedLines(draft, info.Running));
        if (info.Stats is { } s)
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"  {s.MsLastSecond:0.0} ms in the last second (limit {Dare.Arenas.Core.Scripting.ArenaScript.MsPerSecond:0}), {s.Handlers} handlers, about {s.MemoryEstimate / 1024.0 / 1024.0:0.0} MB kept, {s.Overruns} overruns in the last minute."));
        var last = info.Log.LastOrDefault(l => l.StartsWith("load failed:", StringComparison.Ordinal) || l.Contains("error", StringComparison.OrdinalIgnoreCase));
        lines.Add(last is null ? "  No error." : "  Last error: " + last);
        return lines;
    }

    /// <summary>For a private or public arena: who published its script and when (or that it isn't published), and in a public arena why it doesn't run.</summary>
    private List<string> PublishedLines(string arena, bool running)
    {
        var lines = new List<string>();
        var rec = Store.PublishedScript(arena, ScriptRules.DefaultScript);
        var isPublic = ScriptKindOf(arena) == ArenaKind.Public;
        lines.Add(rec is null
            ? isPublic ? "  Not published: it doesn't run in public." : "  Not published (?script publish keeps it running if the arena goes public)."
            : $"  Published by {rec.By}, {When(rec.At)}.");
        if (!isPublic || running) return lines;
        var source = ReadScript(Path.Combine(ArenasDir, arena, ScriptFile), out _);
        if (source is null) return lines;
        var decision = ScriptRules.Decide(ArenaKind.Public, PublicRunFactsOf(arena, source));
        if (!decision.Runs) lines.Add("  " + ScriptRules.BlockText(decision.Block, ScriptRules.DefaultScript));
        return lines;
    }

    [CommandHelp(
        Targets = CommandTarget.None,
        Args = "[on | off | config]",
        Description = """
            Staff: the zone-wide switch for scripts in public arenas ([DareArenas] PublicScripts). ?publicscripts shows it; off stops every
            public arena's script at once (drafts and private arenas keep theirs; saved data is kept); on starts them again; config goes
            back to the zone config. The switch is kept across restarts.
            """)]
    private void Command_publicscripts(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (player.Name is null) return;
        if (!_capabilityManager.HasCapability(player, AdminCapability))
        {
            Reply(player, "Only zone staff (smod and up) can use ?publicscripts.");
            return;
        }
        var verb = parameters.Trim().ToString().ToLowerInvariant();
        switch (verb)
        {
            case "on": SetPublicScripts(true, player.Name); break;
            case "off": SetPublicScripts(false, player.Name); break;
            case "config": SetPublicScripts(null, player.Name); break;
            case "": break;
            default: Reply(player, "Usage: ?publicscripts [on | off | config]"); return;
        }
        var flip = _publicScriptsFlipLoaded ? _publicScriptsFlip : Store.PublicScriptsSwitch();
        Reply(player, $"Scripts in public arenas: {(PublicScriptsOn ? "ON" : "OFF")} (config PublicScripts = {(PublicScriptsConfig ? 1 : 0)}; "
            + (flip is null ? "no staff switch)." : $"staff switched it {(flip.Value ? "on" : "off")})."));
    }

    [CommandHelp(
        Targets = CommandTarget.None,
        Args = "[arena]",
        Description = """
            Staff: an arena script's numbers (time used, handlers, memory, overruns) and its last 10 log lines. With no arena,
            the arena you are in (a draft, a private or a public arena). "<arena>" is the live arena; "#<arena>" its draft.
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
        var resolved = raw.Length > 0 ? ScriptTargetForStaff(raw) : ScriptTargetHere(player.Arena);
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
