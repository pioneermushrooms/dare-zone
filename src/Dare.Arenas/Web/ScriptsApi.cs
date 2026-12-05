using System.Net;
using System.Text;
using System.Text.Json;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas;

// ---------------------------------------------------------------------------------------------
// An arena's script (/api/arena/script...): game.lua in a draft or a private arena. The arena is "#foo" (the draft), or "foo":
// the draft "#foo" if the player has one, else the private arena "foo". A public arena's script can be read (GET, with
// "publicArena": true) but not saved, switched or wiped there: a public arena runs only its published copy (ADR 6; ?publish
// from the draft, ?script off in game).
//  - Reads and the on/off switch: the owner or a co-mod. Saving and wiping the saved data: the owner only. Wiping a private
//    arena's data (the only copy) needs {"confirm": the arena's name}.
//  - The script engine's log isn't thread safe, so GET goes through the main loop (OnMain) to read it.
// Spec: docs/superpowers/specs/2026-11-28-arena-scripting-design.md.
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
            default: return null;
        }
    }

    private static string ScriptPath(string draft) => Path.Combine(ArenaOwnership.ArenasDir, draft, ArenaOwnership.ScriptFile);

    /// <summary>The refusal for this player doing <paramref name="action"/> on the arena the request names, or null with its name (the store's spelling).</summary>
    private Reply? ScriptRole(string player, string? arena, ScriptAction action, bool turningOn, out string draft) =>
        ScriptRole(player, arena, action, turningOn, out draft, out _);

    /// <param name="publicArena">True when a read resolved to a public arena (read-only here: it runs only its published copy).</param>
    private Reply? ScriptRole(string player, string? arena, ScriptAction action, bool turningOn, out string draft, out bool publicArena)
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
        if (ScriptRights.Refusal(pick.Role, action, turningOn, _m.WebStore.ScriptStaffLock(draft)) is { } refused)
            return JsonReply(403, new { ok = false, message = refused });
        return null;
    }

    /// <summary>GET ?arena=: {ok, arena, source, on, enabled, offReason, log, role, publicArena, staffLock: {by}|null, stats: {msLastSecond, memory}|null}.
    /// The log is the script's last 200 lines (and why a load failed). publicArena: read-only here (it runs only its published copy).</summary>
    private async Task<Reply> ScriptGetAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: false, out var player) is { } denied) return denied;
        if (ScriptRole(player, req.QueryString["arena"], ScriptAction.Read, false, out var draft, out var publicArena) is { } refused) return refused;
        string source;
        try { source = File.Exists(ScriptPath(draft)) ? await File.ReadAllTextAsync(ScriptPath(draft), Encoding.UTF8).ConfigureAwait(false) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { source = ""; }
        var info = await OnMain(() => _m.ScriptInfo(draft)).ConfigureAwait(false);
        var role = Pick(_m.WebRolesFor(player), draft)?.Role ?? "comod"; // "owner" or "comod": ScriptRole has already refused anyone else
        var staffLock = _m.WebStore.ScriptStaffLock(draft);
        return JsonReply(200, new
        {
            ok = true, arena = draft, source, on = info.Running, enabled = info.State.On, offReason = info.State.OffReason, log = info.Log,
            role,
            publicArena,
            staffLock = staffLock is null ? null : new { by = staffLock },
            stats = info.Stats is { } st ? new { msLastSecond = st.MsLastSecond, memory = st.MemoryEstimate } : null,
        });
    }

    /// <summary>POST {arena, source} (owner): compiles it in a sandbox first ({ok:false, message, line} on error), then saves and reloads.</summary>
    private async Task<Reply> ScriptSaveAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req, MaxScriptJsonBytes).ConfigureAwait(false);
        if (body is null) return error!;
        if (ScriptRole(player, Str(body, "arena"), ScriptAction.Save, false, out var draft) is { } refused) return refused;
        if (!body.Value.TryGetProperty("source", out var src) || src.ValueKind != JsonValueKind.String)
            return JsonReply(400, new { ok = false, message = "Send {\"arena\", \"source\"}." });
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

        var path = ScriptPath(draft);
        try
        {
            var tmp = path + ".tmp";
            await File.WriteAllTextAsync(tmp, source, new UTF8Encoding(false)).ConfigureAwait(false);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return JsonReply(500, new { ok = false, message = "Couldn't save game.lua." });
        }
        // editing the file doesn't change arena.conf, so nothing else would notice
        _m.ReloadScript(draft);
        // saving doesn't turn a switched-off script back on (a script that ran too long stays off until its owner says so)
        var off = !_m.WebStore.ScriptStateOf(draft).On;
        return JsonReply(200, new { ok = true, arena = draft, on = !off, message = off ? "game.lua saved. The script is switched off: switch it on to run it." : "game.lua saved; it loads now." });
    }

    /// <summary>POST {arena, on} (owner or co-mod): switches the script on or off.</summary>
    private async Task<Reply> ScriptStateAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req).ConfigureAwait(false);
        if (body is null) return error!;
        if (!body.Value.TryGetProperty("on", out var on) || on.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return JsonReply(400, new { ok = false, message = "Send {\"arena\", \"on\": true or false}." });
        var turnOn = on.GetBoolean();
        if (ScriptRole(player, Str(body, "arena"), ScriptAction.Switch, turnOn, out var draft) is { } refused) return refused;
        if (turnOn && !File.Exists(ScriptPath(draft)))
            return JsonReply(409, new { ok = false, message = "Save a game.lua first." });
        // switching on loads the script in full on the main loop: once every 2 s per arena, shared with ?script on / reload
        if (turnOn && _m.ScriptReloads.TryTake(draft) is { } tooFast)
            return JsonReply(429, new { ok = false, message = tooFast });
        _m.SetScriptOn(draft, turnOn, player);
        return JsonReply(200, new { ok = true, arena = draft, on = turnOn, message = turnOn ? "Script switched on." : "Script switched off." });
    }

    /// <summary>POST {arena[, confirm]} (owner): deletes the arena's saved script data; the running script forgets it too. A private arena's data is its only copy, so the body must carry confirm = its name.</summary>
    private async Task<Reply> ScriptWipeAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req).ConfigureAwait(false);
        if (body is null) return error!;
        if (ScriptRole(player, Str(body, "arena"), ScriptAction.Wipe, false, out var draft) is { } refused) return refused;
        if (ScriptRules.WipeConfirmProblem(draft, Str(body, "confirm")) is { } unconfirmed)
            return JsonReply(400, new { ok = false, confirm = draft, message = unconfirmed });
        await OnMain(() => { _m.WipeScriptData(draft); return true; }).ConfigureAwait(false);
        return JsonReply(200, new { ok = true, arena = draft, message = "Saved script data deleted." });
    }

    /// <summary>GET: the functions a script gets, one line each (no sign-in; it is documentation).</summary>
    private static Reply ScriptReference() =>
        JsonReply(200, new { ok = true, functions = ScriptApi.Reference.Select(r => new { name = r.Name, doc = r.Doc }) });
}
