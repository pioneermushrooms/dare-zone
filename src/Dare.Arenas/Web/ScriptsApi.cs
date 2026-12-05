using System.Net;
using System.Text;
using System.Text.Json;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas;

// ---------------------------------------------------------------------------------------------
// An arena's scripts (/api/arena/script...): game.lua (the script "game") and scripts/<name>.lua, up to 8 (ADR 6). The arena is
// "#foo" (the draft), or "foo": the draft "#foo" if the player has one, else the arena "foo". Every request names a script
// ("script", default "game").
//  - A public arena: its scripts are read and switched here but never saved (it runs only a published copy). Switching one on
//    when its file isn't the published copy publishes it first (the owner's, with the Save compile check: 2026-12-05).
//  - Reads and the on/off switch: the owner or a co-mod. Saving, deleting saved data and downloading it: the owner only.
//    Deleting needs {"confirm": "<arena>/<script>"} when the data is the only copy (not a draft) or large (ScriptRules).
//  - The script engine's log isn't thread safe, so GET goes through the main loop (OnMain) to read it.
// Spec: docs/superpowers/specs/2026-11-28-arena-scripting-design.md, 2026-12-04-public-scripts-design.md.
// ---------------------------------------------------------------------------------------------
internal sealed partial class WebServer
{
    /// <summary>A JSON body for a script save: 64 KB of source, escaped (a control character is six bytes) plus the envelope.</summary>
    private const int MaxScriptJsonBytes = ArenaScript.MaxSourceBytes * 6 + 4096;

    private readonly SemaphoreSlim _scriptChecks = new(2);
    private readonly RateLimiter _scriptSaves = new(1, ScriptRights.MinSaveInterval, () => DateTimeOffset.UtcNow);

    private async Task<Reply?> ScriptsRouteAsync(HttpListenerRequest req, string path, string method)
    {
        switch (path)
        {
            case "/api/arena/script":
                return method == "GET" ? await ScriptGetAsync(req).ConfigureAwait(false)
                    : method == "POST" ? await ScriptSaveAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/arena/script/state": return method == "POST" ? await ScriptStateAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/arena/script/wipe": return method == "POST" ? await ScriptWipeAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/arena/script/reference": return method == "GET" ? ScriptReference() : MethodNotAllowed();
            case "/api/arena/script/export": return method == "GET" ? ScriptExport(req) : MethodNotAllowed();
            default: return null;
        }
    }

    private static string ScriptPath(string draft, string script = ScriptRules.DefaultScript) =>
        Path.Combine(ArenaOwnership.ArenasDir, draft, ScriptRules.FileOf(script));

    /// <summary>The script a request names ("game" when it names none), or a 400 reply.</summary>
    private static Reply? ScriptName(string? raw, out string script)
    {
        script = string.IsNullOrWhiteSpace(raw) ? ScriptRules.DefaultScript : raw.Trim();
        return ScriptNames.IsValid(script) ? null
            : JsonReply(400, new { ok = false, message = $"'{script}' isn't a script name: {ScriptNames.NameRuleText}." });
    }

    /// <summary>The refusal for this player doing <paramref name="action"/> on the arena the request names, or null with its name (the store's spelling).</summary>
    private Reply? ScriptRole(string player, string? arena, ScriptAction action, bool turningOn, out string draft) =>
        ScriptRole(player, arena, action, turningOn, out draft, out _);

    /// <param name="publicArena">True when a read resolved to a public arena (read-only here: it runs only its published copy).</param>
    private Reply? ScriptRole(string player, string? arena, ScriptAction action, bool turningOn, out string draft, out bool publicArena,
        string script = ScriptRules.DefaultScript)
    {
        draft = "";
        publicArena = false;
        var roles = _m.WebRolesFor(player);
        var target = ScriptRules.ResolveFor(action, arena,
            d => Pick(roles, d) is not null,
            a => Pick(roles, a) is not null,
            a => _m.WebStore.IsPrivate(a));
        if (target.Name is not { } name)
            return target.Problem switch
            {
                ScriptProblem.Invalid => JsonReply(400, new { ok = false, message = "Send the arena's name (\"#name\" for its draft)." }),
                ScriptProblem.Public => JsonReply(403, new { ok = false, message = ScriptRules.PublicRefusal }),
                _ => JsonReply(403, new { ok = false, message = "You are not an owner or co-mod of that draft or private arena." }),
            };
        var pick = Pick(roles, name)!.Value; // the name on disk and in the store is the one the store gave, never the typed one
        draft = pick.Arena;
        publicArena = target.ReadOnly;
        if (ScriptRights.Refusal(pick.Role, action, turningOn, _m.WebStore.ScriptStaffLock(draft, script)) is { } refused)
            return JsonReply(403, new { ok = false, message = refused });
        return null;
    }

    /// <summary>
    /// GET ?arena=[&amp;script=]: the script ({ok, arena, script, file, source, on, enabled, offReason, why, log, role, publicArena,
    /// staffLock: {by}|null, stats, data: {bytes, pilots}, deleteConfirm}) and the arena's list of scripts (scripts: [{name, file,
    /// hasFile, on, enabled, why, staffLock, published, data}]). why: in plain words, why it isn't running (null when it is).
    /// </summary>
    private async Task<Reply> ScriptGetAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: false, out var player) is { } denied) return denied;
        if (ScriptName(req.QueryString["script"], out var script) is { } badName) return badName;
        if (ScriptRole(player, req.QueryString["arena"], ScriptAction.Read, false, out var draft, out var publicArena) is { } refused) return refused;
        string source;
        try { source = File.Exists(ScriptPath(draft, script)) ? await File.ReadAllTextAsync(ScriptPath(draft, script), Encoding.UTF8).ConfigureAwait(false) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { source = ""; }
        var list = await OnMain(() => _m.ScriptRows(draft)).ConfigureAwait(false);
        var info = await OnMain(() => _m.ScriptInfo(draft, script)).ConfigureAwait(false);
        var role = Pick(_m.WebRolesFor(player), draft)?.Role ?? "comod"; // "owner" or "comod": ScriptRole has already refused anyone else
        var staffLock = _m.WebStore.ScriptStaffLock(draft, script);
        var row = list.FirstOrDefault(r => r.Name == script);
        var size = _m.WebStore.ScriptDataSizeOf(draft, script);
        return JsonReply(200, new
        {
            ok = true, arena = draft, script, file = ScriptRules.FileOf(script), source, on = info.Running, enabled = info.State.On,
            offReason = info.State.OffReason, why = row?.Why, log = info.Log,
            role,
            publicArena,
            staffLock = staffLock is null ? null : new { by = staffLock },
            stats = info.Stats is { } st ? new { msLastSecond = st.MsLastSecond, memory = st.MemoryEstimate } : null,
            data = new { bytes = size.Bytes, pilots = size.Pilots },
            deleteConfirm = ScriptRules.DeleteNeedsTyping(draft, size.Bytes, size.Pilots) ? ScriptRules.DeleteConfirmText(draft, script) : null,
            maxScripts = ScriptNames.MaxScripts,
            scripts = list.Select(r => new
            {
                name = r.Name, file = r.File, hasFile = r.HasFile, on = r.Running, enabled = r.Enabled, switchOn = r.SwitchOn, why = r.Why,
                staffLock = r.StaffLock is null ? null : new { by = r.StaffLock }, published = r.Published, pin = r.Pin,
                data = new { bytes = r.DataBytes, pilots = r.DataPilots },
            }),
        });
    }

    /// <summary>POST {arena, source} (owner): compiles it in a sandbox first ({ok:false, message, line} on error), then saves and reloads.</summary>
    private async Task<Reply> ScriptSaveAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req, MaxScriptJsonBytes).ConfigureAwait(false);
        if (body is null) return error!;
        if (ScriptRole(player, Str(body, "arena"), ScriptAction.Save, false, out var draft) is { } refused) return refused;
        if (ScriptName(Str(body, "script"), out var script) is { } badName) return badName;
        var isNew = !File.Exists(ScriptPath(draft, script));
        if (isNew && ScriptNames.InFolder(Path.Combine(ArenaOwnership.ArenasDir, draft)).Count >= ScriptNames.MaxScripts)
            return JsonReply(409, new { ok = false, message = $"An arena has at most {ScriptNames.MaxScripts} scripts." });
        if (!body.Value.TryGetProperty("source", out var src) || src.ValueKind != JsonValueKind.String)
            return JsonReply(400, new { ok = false, message = "Send {\"arena\", \"script\", \"source\"}." });
        var source = src.GetString()!;
        if (ScriptRequests.SourceProblem(source) is { } problem) return JsonReply(400, new { ok = false, message = problem });
        if (!Directory.Exists(Path.Combine(ArenaOwnership.ArenasDir, draft)))
            return JsonReply(409, new { ok = false, message = "That arena's folder isn't there; ask staff." });

        // one save every 2 s per account, and at most two compile checks at once (each builds a sandbox and a big-stack parse thread)
        if (!_scriptSaves.TryTake(player))
            return JsonReply(429, new { ok = false, message = "Saving too fast: wait a couple of seconds and try again." });
        if (!await _scriptChecks.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false))
            return JsonReply(429, new { ok = false, message = "The script checker is busy: try again in a moment." });
        ScriptCheckResult check;
        try
        {
            // The check runs the script's top level in an engine of its own (no host, no saved data); the budget stops a loop.
            check = await Task.Run(() => ScriptRequests.Check(source)).ConfigureAwait(false);
        }
        finally { _scriptChecks.Release(); }
        if (!check.Ok) return JsonReply(200, new { ok = false, message = check.Message, line = check.Line });

        var path = ScriptPath(draft, script);
        var file = ScriptRules.FileOf(script);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            await File.WriteAllTextAsync(tmp, source, new UTF8Encoding(false)).ConfigureAwait(false);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return JsonReply(500, new { ok = false, message = $"Couldn't save {file}." });
        }
        if (isNew) _m.WebStore.AddToScriptOrder(draft, script); // a new script runs after the ones before it
        // editing the file doesn't change arena.conf, so nothing else would notice
        _m.ReloadScript(draft, script);
        // saving doesn't turn a switched-off script back on (a script that ran too long stays off until its owner says so)
        var off = !_m.WebStore.ScriptStateOf(draft, script).On;
        return JsonReply(200, new { ok = true, arena = draft, script, on = !off, message = off ? $"{file} saved. The script is switched off: switch it on to run it." : $"{file} saved; it loads now." });
    }

    /// <summary>
    /// POST {arena, script, on} (owner or co-mod): switches one script on or off (off keeps its saved data). In a public arena, On
    /// publishes the arena's copy first when it isn't the published one (the owner's, and it must compile).
    /// </summary>
    private async Task<Reply> ScriptStateAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req).ConfigureAwait(false);
        if (body is null) return error!;
        if (!body.Value.TryGetProperty("on", out var on) || on.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return JsonReply(400, new { ok = false, message = "Send {\"arena\", \"script\", \"on\": true or false}." });
        if (ScriptName(Str(body, "script"), out var script) is { } badName) return badName;
        var turnOn = on.GetBoolean();
        if (ScriptRole(player, Str(body, "arena"), ScriptAction.Switch, turnOn, out var draft, out var publicArena, script) is { } refused) return refused;
        if (turnOn && !File.Exists(ScriptPath(draft, script)))
            return JsonReply(409, new { ok = false, message = $"Save {ScriptRules.FileOf(script)} first." });
        // switching on loads the script in full on the main loop: once every 2 s per arena, shared with ?script on / reload
        if (turnOn && _m.ScriptReloads.TryTake(draft) is { } tooFast)
            return JsonReply(429, new { ok = false, message = tooFast });
        if (turnOn && publicArena)
        {
            var role = Pick(_m.WebRolesFor(player), draft)?.Role;
            // a pin compiles the script: take one of the two checker slots, as Save does (none needed when the copy is published)
            var check = _m.PublicSwitchNeedsCheck(draft, [script], role);
            if (check && !await _scriptChecks.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false))
                return JsonReply(429, new { ok = false, message = "The script checker is busy: try again in a moment." });
            string? problem;
            try { problem = await Task.Run(() => _m.PublicSwitchOn(draft, [script], role, player)).ConfigureAwait(false); }
            finally { if (check) _scriptChecks.Release(); }
            if (problem is not null) return JsonReply(409, new { ok = false, message = problem });
        }
        _m.SetScriptOn(draft, turnOn, player, script);
        return JsonReply(200, new { ok = true, arena = draft, script, on = turnOn,
            message = turnOn ? $"Script {script} switched on." : $"Script {script} switched off. Its saved data is kept." });
    }

    /// <summary>
    /// POST {arena, script[, confirm]} (owner): deletes one script's saved data; the running script forgets it too. Staff can restore
    /// it for 7 days. The only copy (not a draft) or large data needs confirm = "&lt;arena&gt;/&lt;script&gt;".
    /// </summary>
    private async Task<Reply> ScriptWipeAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req).ConfigureAwait(false);
        if (body is null) return error!;
        if (ScriptName(Str(body, "script"), out var script) is { } badName) return badName;
        if (ScriptRole(player, Str(body, "arena"), ScriptAction.Wipe, false, out var draft) is { } refused) return refused;
        var size = _m.WebStore.ScriptDataSizeOf(draft, script);
        if (ScriptRules.DeleteConfirmProblem(draft, script, size.Bytes, size.Pilots, Str(body, "confirm")) is { } unconfirmed)
            return JsonReply(400, new { ok = false, confirm = ScriptRules.DeleteConfirmText(draft, script), message = unconfirmed });
        await OnMain(() => _m.DeleteScriptData(draft, script, player)).ConfigureAwait(false);
        return JsonReply(200, new { ok = true, arena = draft, script, message = "Saved data deleted. Staff can restore it within 7 days if that was a mistake." });
    }

    /// <summary>GET ?arena=&amp;script= (owner): the script's saved data as one JSON file (the arena data and every pilot's).</summary>
    private Reply ScriptExport(HttpListenerRequest req)
    {
        if (Gate(req, write: false, out var player) is { } denied) return denied;
        if (ScriptName(req.QueryString["script"], out var script) is { } badName) return badName;
        if (ScriptRole(player, req.QueryString["arena"], ScriptAction.Wipe, false, out var draft) is { } refused) return refused;
        var json = _m.WebStore.ExportScriptData(draft, script);
        var stem = DraftRules.PublicOf(draft) + (DraftRules.IsDraft(draft) ? "-draft" : "") + "-" + script;
        return new Reply(200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json),
            [("Content-Disposition", $"attachment; filename=\"{stem}-data.json\"")]);
    }

    /// <summary>GET: the functions a script gets, one line each (no sign-in; it is documentation).</summary>
    private static Reply ScriptReference() =>
        JsonReply(200, new { ok = true, functions = ScriptApi.Reference.Select(r => new { name = r.Name, doc = r.Doc }) });
}
