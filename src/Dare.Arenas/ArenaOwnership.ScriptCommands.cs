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
        var t = ScriptCommands.ResolveForStaff(raw,
            Store.IsLiveDraft,
            a => Store.Get(a) is { Status: ArenaStatus.Active },
            a => Store.IsPrivate(a));
        if (t.Name is null) return t;
        // the store's spelling, never the typed one
        return t with { Name = DraftRules.IsDraft(t.Name) ? DraftRules.DraftOf(Store.Draft(t.Name)!.Name) : Store.Get(t.Name)!.Name };
    }

    [CommandHelp(
        Targets = CommandTarget.None,
        Args = "[on|off [script] | reload [script] | publish [script] | order <scripts> | wipe <script> <confirm>] | on|off <arena> [script]",
        Description = """
            Your arena's scripts: game.lua (the script "game") and scripts/<name>.lua, up to 8, each with its own switch and saved data.
            They run in drafts and private arenas, and in a public arena as the copy that was published. ?script shows each one;
            on / off switch one (or all; off keeps its saved data); reload reads it again; publish (owner, in a private arena) pins
            the scripts so they keep running when the arena goes public; order sets the order events reach them; wipe deletes one
            script's saved data (owner; type <arena>/<script> to confirm; staff can restore it for 7 days).
            Smod and up: ?script off <arena> [script] switches scripts off for good, public arenas too (the owner can't undo it);
            ?script on <arena> [script] lifts that. "<arena>" is the live arena; "#<arena>" its draft.
            """)]
    private void Command_script(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (player.Name is null) return;
        var words = parameters.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var verb = words.Count > 0 ? words[0].ToLowerInvariant() : "";
        var args = words.Skip(1).ToList();

        if (verb is "off" or "on" && args.Count > 0)
        {
            var hereName = ScriptTargetHere(player.Arena).Name;
            var mine = hereName is not null && player.Flags.Authenticated && Store.RoleIn(hereName, player.Name) is not null;
            var (staff, arenaWord, scriptWord) = ScriptCommands.OnOffTarget(args, mine ? ScriptNamesOf(hereName!) : null,
                raw => IsOwnScriptArena(player, raw));
            if (staff) { ScriptStaffSwitch(player, verb == "on", arenaWord!, scriptWord); return; }
            args = scriptWord is null ? [] : [scriptWord];
        }
        if (verb is not ("" or "on" or "off" or "reload" or "publish" or "order" or "wipe")
            || verb is "" && args.Count > 0 || verb is "on" or "off" or "reload" or "publish" && args.Count > 1)
        {
            Reply(player, ScriptCommands.ScriptUsage);
            return;
        }
        if (!player.Flags.Authenticated)
        {
            Reply(player, "Your name is not authenticated, so arena owner commands are not available. Log in with your password.");
            return;
        }
        var here = ScriptTargetHere(player.Arena);
        if (here.Name is not { } arena)
        {
            Reply(player, here.Problem == ScriptProblem.Public ? ScriptRules.PublicRefusal : "Use this in your draft or your arena.");
            return;
        }
        var names = ScriptNamesOf(arena);
        string? script = verb is "on" or "off" or "reload" or "publish" or "wipe" && args.Count > 0 ? args[0].ToLowerInvariant() : null;
        if (script is not null && verb != "wipe" && !names.Contains(script))
        {
            Reply(player, $"{arena} has no script {script}" + (names.Count > 0 ? $" (it has {string.Join(", ", names)})." : "."));
            return;
        }
        // publishing and wiping are the owner's, like saving
        var action = verb == "" ? ScriptAction.Read : verb == "publish" ? ScriptAction.Save : verb == "wipe" ? ScriptAction.Wipe : ScriptAction.Switch;
        var lockOf = script is null ? names.Select(n => Store.ScriptStaffLock(arena, n)).FirstOrDefault(l => l is not null) : Store.ScriptStaffLock(arena, script);
        if (ScriptRights.Refusal(Store.RoleIn(arena, player.Name), action, turningOn: verb == "on", lockOf) is { } refused)
        {
            Reply(player, refused);
            return;
        }

        switch (verb)
        {
            case "":
                foreach (var line in ScriptStatusLines(arena)) Reply(player, Latin1(line));
                break;
            case "on" or "reload" when names.Count == 0:
                Reply(player, $"{arena} has no script yet: save one from the arena's Script tab.");
                break;
            case "on" or "reload" when (verb == "on" || names.Any(n => Store.ScriptStateOf(arena, n).On)) && ScriptReloads.TryTake(arena) is { } tooFast:
                Reply(player, tooFast);
                break;
            case "on" when ScriptKindOf(arena) == ArenaKind.Public
                           && PublicSwitchOn(arena, script is null ? names : [script], Store.RoleIn(arena, player.Name), player.Name) is { } notOn:
                Reply(player, Latin1(notOn));
                break;
            case "on":
                SetScriptOn(arena, true, player.Name, script);
                Reply(player, script is null ? "Scripts switched on." : $"Script {script} switched on.");
                break;
            case "off":
                SetScriptOn(arena, false, player.Name, script);
                Reply(player, (script is null ? "Scripts switched off." : $"Script {script} switched off.") + " Their saved data is kept.");
                break;
            case "reload":
                if (script is not null && !Store.ScriptStateOf(arena, script).On) { Reply(player, $"Script {script} is off: ?script on {script} to run it."); break; }
                ReloadScript(arena, script);
                Reply(player, script is null ? "Reloading the scripts." : $"Reloading {ScriptRules.FileOf(script)}.");
                break;
            case "publish":
                foreach (var line in PublishPrivateScripts(arena, script is null ? names : [script], player.Name)) Reply(player, Latin1(line));
                break;
            case "order":
                var (order, problem) = ScriptNames.Reorder(names, args.Select(x => x.ToLowerInvariant()).ToList());
                if (order is null) { Reply(player, problem!); break; }
                Store.SetScriptOrder(arena, order);
                ReloadScriptOrder(arena);
                Reply(player, $"Events now reach the scripts in this order: {string.Join(", ", order)}.");
                break;
            case "wipe":
                if (script is null) { Reply(player, "Usage: ?script wipe <script> <confirm>"); break; }
                var size = Store.ScriptDataSizeOf(arena, script);
                if (size.Bytes == 0) { Reply(player, $"Script {script} has no saved data in {arena}."); break; }
                if (ScriptCommands.WipeInGameProblem(arena, script, size.Bytes, size.Pilots, args.Count > 1 ? args[1] : null) is { } ask)
                {
                    Reply(player, Latin1(ask));
                    break;
                }
                DeleteScriptData(arena, script, player.Name);
                Reply(player, $"Saved data of script {script} deleted. Staff can restore it within 7 days if that was a mistake.");
                break;
        }
    }

    /// <summary>
    /// Switching scripts on in a public arena: a published copy just switches on; the owner's On publishes the copy the arena has
    /// (it must compile) so it runs. Null when every one may go on (and is pinned where needed), else why not (nothing changed).
    /// </summary>
    /// <summary>Whether <see cref="PublicSwitchOn"/> would compile any of these scripts (the web takes its checker slot only then).</summary>
    internal bool PublicSwitchNeedsCheck(string arena, IReadOnlyList<string> scripts, string? role) =>
        scripts.Any(name =>
        {
            var file = ScriptRules.FileOf(name);
            return ScriptRules.PublicSwitchNeedsCheck(role, Store.PublishedScript(arena, name)?.Sha256,
                ReadScript(Path.Combine(ArenasDir, arena, file), file, out _));
        });

    internal string? PublicSwitchOn(string arena, IReadOnlyList<string> scripts, string? role, string by)
    {
        var pins = new List<(string Name, string Hash)>();
        foreach (var name in scripts)
        {
            var file = ScriptRules.FileOf(name);
            var text = ReadScript(Path.Combine(ArenasDir, arena, file), file, out _);
            var published = Store.PublishedScript(arena, name)?.Sha256;
            // compile only for a real pin: an already-published copy (or a co-mod's refused On) needs no sandbox
            var compileError = ScriptRules.PublicSwitchNeedsCheck(role, published, text) ? ScriptRequests.Check(text!).Message : null;
            var (pin, problem) = ScriptRules.PublicSwitchOn(role, published, text, compileError);
            if (problem is not null) return $"Script {name}: {problem}";
            if (pin) pins.Add((name, ScriptHash.Of(text!)));
        }
        foreach (var (name, hash) in pins)
        {
            Store.SetPublishedScript(arena, name, hash, by);
            Log(LogLevel.Info, $"{by} published script {name} of public arena {arena} by switching it on.");
        }
        return null;
    }

    /// <summary>The order changed: the running scripts take it at once (no reload). Queued onto the main loop.</summary>
    private void ReloadScriptOrder(string arenaName) =>
        _mainloop.QueueMainWorkItem(n =>
        {
            if (_arenaManager.FindArena(n) is { } a && _scripts.TryGetValue(a, out var run)) run.Set.SetOrder(ScriptNamesOf(a.BaseName));
        }, arenaName);

    /// <summary>
    /// ?script publish in a private arena (one with no draft, tested in place): the same check as ?publish per script (on, not
    /// staff-locked, it compiles), then the zone records its hash, so the script keeps running when the arena is made public.
    /// </summary>
    private List<string> PublishPrivateScripts(string arena, IReadOnlyList<string> scripts, string by)
    {
        var isPrivate = !DraftRules.IsDraft(arena) && Store.IsPrivate(arena);
        var items = isPrivate ? ScriptsForPublish(arena) : [];
        var lines = new List<string>();
        if (scripts.Count == 0) scripts = [ScriptRules.DefaultScript]; // "has no game.lua to publish"
        foreach (var name in scripts)
        {
            var (plan, message) = ScriptCommands.PrivatePublish(arena, isPrivate, items.FirstOrDefault(i => i.Name == name), name);
            if (plan is not null)
            {
                ApplyScriptPublish(arena, plan, by);
                Log(LogLevel.Info, $"{by} published script {name} of private arena {arena}.");
            }
            lines.Add(message);
        }
        return lines;
    }

    /// <summary>True when <paramref name="rawArena"/> names the draft or arena the pilot is in and has a role in.</summary>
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

    /// <summary>
    /// Staff (cmd_arenaadmin): ?script off &lt;arena&gt; [script] switches one script, or all of them, off and locks it so its owner can't
    /// undo it; ?script on &lt;arena&gt; [script] lifts the lock (all locks of the arena without a script).
    /// </summary>
    private void ScriptStaffSwitch(Player player, bool on, string rawArena, string? script)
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
        if (script is not null && !ScriptNames.IsValid(script)) { Reply(player, $"'{script}' isn't a script name: {ScriptNames.NameRuleText}."); return; }
        Store.SetScriptStaffLock(name, on ? null : player.Name!, script ?? ArenaStore.AllScripts);
        SetScriptOn(name, on, player.Name!, script);
        var what = script is null ? $"Scripts of {name}" : $"Script {script} of {name}";
        Reply(player, on ? $"{what} switched on (staff lock lifted)." : $"{what} switched off; its owner can't switch it on until staff do. Saved data is kept.");
    }

    private static string ScriptProblemText(ScriptProblem problem, string raw) => problem == ScriptProblem.Public
        ? ScriptRules.PublicRefusal
        : $"There is no draft, private or player-owned public arena '{raw}'.";

    /// <summary>The ?script lines: each script's state, last error, time used, handlers and kept memory; removed scripts' saved data.</summary>
    private List<string> ScriptStatusLines(string arena)
    {
        var lines = new List<string>();
        var views = ScriptViews(arena);
        if (views.Count == 0) { lines.Add($"{arena}: no scripts."); return lines; }
        var isPublic = ScriptKindOf(arena) == ArenaKind.Public;
        foreach (var v in views)
        {
            if (!v.HasFile)
            {
                var size = Store.ScriptDataSizeOf(arena, v.Name);
                lines.Add($"Script {v.Name}: removed; its saved data is kept ({ArenaStore.Kb(size.Bytes)}, {size.Pilots} pilots) until it is wiped.");
                continue;
            }
            var state = v.Running ? "ON (running)" : v.State.On ? "on, not running" : "OFF" + (v.State.OffReason is { } why ? $" ({why})" : "");
            lines.Add($"Script {v.Name} ({v.File}): {state}.");
            if (!DraftRules.IsDraft(arena)) lines.AddRange(PublishedLines(arena, v.Name, v.Running, isPublic));
            if (v.Stats is { } s)
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"  {s.MsLastSecond:0.0} ms in the last second (the arena's limit {Dare.Arenas.Core.Scripting.ArenaScript.MsPerSecond:0}), {s.Handlers} handlers, about {s.MemoryEstimate / 1024.0 / 1024.0:0.0} MB kept, {s.Overruns} overruns in the last minute."));
            var last = v.Log.LastOrDefault(l => l.StartsWith("load failed:", StringComparison.Ordinal) || l.Contains("error", StringComparison.OrdinalIgnoreCase));
            lines.Add(last is null ? "  No error." : "  Last error: " + last);
        }
        return lines;
    }

    /// <summary>For a private or public arena: who published the script and when (or that it isn't published), and in a public arena why it doesn't run.</summary>
    private List<string> PublishedLines(string arena, string script, bool running, bool isPublic)
    {
        var lines = new List<string>();
        var rec = Store.PublishedScript(arena, script);
        lines.Add(rec is null
            ? isPublic ? "  Not published: it doesn't run in public." : "  Not published (?script publish keeps it running if the arena goes public)."
            : $"  Published by {rec.By}, {When(rec.At)}.");
        if (!isPublic || running) return lines;
        var file = ScriptRules.FileOf(script);
        var source = ReadScript(Path.Combine(ArenasDir, arena, file), file, out _);
        if (source is null) return lines;
        var decision = ScriptRules.Decide(ArenaKind.Public, PublicRunFactsOf(arena, script, source));
        if (!decision.Runs) lines.Add("  " + ScriptRules.BlockText(decision.Block, script));
        return lines;
    }

    [CommandHelp(
        Targets = CommandTarget.None,
        Args = "<arena> [script] | <copy number>",
        Description = """
            Staff: the kept copies of a script's saved data (deleted data is kept 7 days, and each script's data is copied once a day
            and kept 7 days). ?scriptrestore <arena> [script] lists them; ?scriptrestore <copy number> puts that copy back (the data it
            replaces is kept as a copy too). A restore over the script's or the arena's caps is refused with the sizes.
            """)]
    private void Command_scriptrestore(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (player.Name is null) return;
        if (!_capabilityManager.HasCapability(player, AdminCapability))
        {
            Reply(player, "Only zone staff (smod and up) can use ?scriptrestore.");
            return;
        }
        var words = parameters.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 1 && long.TryParse(words[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            var copy = Store.ScriptDataCopyById(id);
            var result = Store.RestoreScriptData(id, player.Name);
            if (result.Ok && copy is not null) ScriptDataRestored(copy.Arena, copy.Script);
            Log(LogLevel.Info, $"{player.Name} ?scriptrestore {id}: {result.Message}");
            Reply(player, Latin1(result.Message));
            return;
        }
        if (words.Length is < 1 or > 2) { Reply(player, "Usage: ?scriptrestore <arena> [script]   or   ?scriptrestore <copy number>"); return; }
        var resolved = ScriptTargetForStaff(words[0]);
        var arena = resolved.Name ?? words[0];
        var copies = Store.ScriptDataCopies(arena, words.Length > 1 ? words[1].ToLowerInvariant() : null);
        if (copies.Count == 0) { Reply(player, $"No kept copies for {arena}."); return; }
        foreach (var c in copies.Take(15))
            Reply(player, Latin1($"  #{c.Id} {c.Script}: {c.Kind} by {c.By}, {When(c.At)}, {ArenaStore.Kb(c.Bytes)}, {c.Pilots} pilots"));
        Reply(player, "?scriptrestore <number> puts one back.");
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
        var verb = ScriptCommands.ParsePublicScripts(parameters.ToString());
        if (verb == PublicScriptsVerb.Usage) { Reply(player, ScriptCommands.PublicScriptsUsage); return; }
        var (changes, to) = ScriptCommands.PublicScriptsChange(verb);
        if (changes) SetPublicScripts(to, player.Name);
        _ = PublicScriptsOn; // loads the staff switch if this is its first use
        Reply(player, _publicScriptsFlipLoaded
            ? ScriptCommands.PublicScriptsStatus(PublicScriptsConfig, _publicScriptsFlip)
            : "Scripts in public arenas: OFF (the staff switch can't be read; see the log).");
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
        // Log lines and load errors carry script text: Latin1 also turns any control character into '?'.
        foreach (var line in ScriptStatusLines(draft)) Reply(player, Latin1(line));
        foreach (var v in ScriptViews(draft).Where(v => v.Log.Count > 0))
        {
            Reply(player, $"  {v.Name} log:");
            foreach (var l in v.Log.TakeLast(ScriptInfoLogLines)) Reply(player, Latin1("  " + (l.Length > 180 ? l[..180] : l)));
        }
    }
}
