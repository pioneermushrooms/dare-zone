using System.Net;
using System.Text;
using System.Text.Json;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas;

// ---------------------------------------------------------------------------------------------
// An arena's script (/api/arena/script...): game.lua in a draft arena. The arena is the draft's name ("#foo", or "foo").
//  - Reads and the on/off switch: the draft's owner or a co-mod. Saving and wiping the saved data: the owner only.
//  - The script engine's log isn't thread safe, so GET goes through the main loop (OnMain) to read it.
// Spec: docs/superpowers/specs/2026-11-28-arena-scripting-design.md.
// ---------------------------------------------------------------------------------------------
internal sealed partial class WebServer
{
    /// <summary>A JSON body for a script save: 64 KB of source, escaped (a control character is six bytes) plus the envelope.</summary>
    private const int MaxScriptJsonBytes = ArenaScript.MaxSourceBytes * 6 + 4096;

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

    /// <summary>The signed-in player's role (owner or comod) in the draft the request names; or the refusal.</summary>
    private Reply? ScriptRole(string player, string? arena, bool ownerOnly, out string draft)
    {
        draft = "";
        if (ScriptRequests.DraftName(arena) is not { } name)
            return JsonReply(400, new { ok = false, message = "Send the arena's draft name (\"#name\")." });
        if (Pick(_m.WebRolesFor(player), name) is not { } pick)
            return JsonReply(403, new { ok = false, message = "You are not an owner or co-mod of that draft." });
        if (ownerOnly && pick.Role != "owner")
            return JsonReply(403, new { ok = false, message = "Only the arena's owner can do that." });
        draft = pick.Arena;
        return null;
    }

    /// <summary>GET ?arena=: {ok, arena, source, on, offReason, log}. The log is the script's last 200 lines (and why a load failed).</summary>
    private async Task<Reply> ScriptGetAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: false, out var player) is { } denied) return denied;
        if (ScriptRole(player, req.QueryString["arena"], ownerOnly: false, out var draft) is { } refused) return refused;
        string source;
        try { source = File.Exists(ScriptPath(draft)) ? await File.ReadAllTextAsync(ScriptPath(draft), Encoding.UTF8).ConfigureAwait(false) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { source = ""; }
        var info = await OnMain(() => _m.ScriptInfo(draft)).ConfigureAwait(false);
        return JsonReply(200, new { ok = true, arena = draft, source, on = info.Running, enabled = info.State.On, offReason = info.State.OffReason, log = info.Log });
    }

    /// <summary>POST {arena, source} (owner): compiles it in a sandbox first ({ok:false, message, line} on error), then saves and reloads.</summary>
    private async Task<Reply> ScriptSaveAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req, MaxScriptJsonBytes).ConfigureAwait(false);
        if (body is null) return error!;
        if (ScriptRole(player, Str(body, "arena"), ownerOnly: true, out var draft) is { } refused) return refused;
        if (!body.Value.TryGetProperty("source", out var src) || src.ValueKind != JsonValueKind.String)
            return JsonReply(400, new { ok = false, message = "Send {\"arena\", \"source\"}." });
        var source = src.GetString()!;
        if (ScriptRequests.SourceProblem(source) is { } problem) return JsonReply(400, new { ok = false, message = problem });
        if (!Directory.Exists(Path.Combine(ArenaOwnership.ArenasDir, draft)))
            return JsonReply(409, new { ok = false, message = "That draft's folder isn't there; ask staff." });

        // The check runs the script's top level in an engine of its own (no host, no saved data); the budget stops a loop.
        var check = await Task.Run(() => ScriptRequests.Check(source)).ConfigureAwait(false);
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
        if (ScriptRole(player, Str(body, "arena"), ownerOnly: false, out var draft) is { } refused) return refused;
        if (!body.Value.TryGetProperty("on", out var on) || on.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return JsonReply(400, new { ok = false, message = "Send {\"arena\", \"on\": true or false}." });
        var turnOn = on.GetBoolean();
        if (turnOn && !File.Exists(ScriptPath(draft)))
            return JsonReply(409, new { ok = false, message = "Save a game.lua first." });
        _m.SetScriptOn(draft, turnOn, player);
        return JsonReply(200, new { ok = true, arena = draft, on = turnOn, message = turnOn ? "Script switched on." : "Script switched off." });
    }

    /// <summary>POST {arena} (owner): deletes the draft's saved script data; the running script forgets it too.</summary>
    private async Task<Reply> ScriptWipeAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req).ConfigureAwait(false);
        if (body is null) return error!;
        if (ScriptRole(player, Str(body, "arena"), ownerOnly: true, out var draft) is { } refused) return refused;
        await OnMain(() => { _m.WipeScriptData(draft); return true; }).ConfigureAwait(false);
        return JsonReply(200, new { ok = true, arena = draft, message = "Saved script data deleted." });
    }

    /// <summary>GET: the functions a script gets, one line each (no sign-in; it is documentation).</summary>
    private static Reply ScriptReference() =>
        JsonReply(200, new { ok = true, functions = ScriptApi.Reference.Select(r => new { name = r.Name, doc = r.Doc }) });
}
