using System.Net;
using System.Text.Json;
using Dare.Arenas.Core;

namespace Dare.Arenas;

// ---------------------------------------------------------------------------------------------
// An account's game modes (/arena/api/gamemodes...). A game mode belongs to the account's person,
// so every pilot name on the account sees the same ones; the signed-in name is kept as made_by
// for credit. Applying one to an arena goes through /api/settings/preview and /apply (SettingSetsApi).
// Spec: docs/superpowers/specs/2026-11-27-game-mode-phase1-ships-design.md.
// ---------------------------------------------------------------------------------------------
internal sealed partial class WebServer
{
    private const int MaxGameModeJsonBytes = MaxSettingsJsonBytes + ArenaStore.MaxGameModeDataBytes;

    private async Task<Reply?> GameModesRouteAsync(HttpListenerRequest req, string path, string method)
    {
        switch (path)
        {
            case "/api/gamemodes": return method == "GET" ? GameModeList(req) : MethodNotAllowed();
            case "/api/gamemode/timers": return method == "GET" ? ArenaTimersGet(req) : method == "POST" ? await ArenaTimersSaveAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/gamemode/hud": return method == "GET" ? await ArenaHudGetAsync(req).ConfigureAwait(false) : method == "POST" ? await ArenaHudSaveAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/gamemodes/get": return method == "GET" ? GameModeGet(req) : MethodNotAllowed();
            case "/api/gamemodes/save": return method == "POST" ? await GameModeSaveAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/gamemodes/share": return method == "POST" ? await GameModeShareAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/gamemodes/rename":
            case "/api/gamemodes/duplicate":
            case "/api/gamemodes/remove":
                return method == "POST" ? await GameModeActionAsync(req, path).ConfigureAwait(false) : MethodNotAllowed();
            default: return null;
        }
    }

    /// <summary>The signed-in account's person: the only place a game mode's owner is resolved.</summary>
    private long? PersonKey(HttpListenerRequest req) =>
        CurrentAccount(req) is { } cur ? _m.Accounts.PersonOf(cur.Account.Id) : null;

    private static Reply NoPersonReply() =>
        JsonReply(401, new { ok = false, message = "Sign in with your account to keep game modes." });

    private Reply GameModeList(HttpListenerRequest req)
    {
        if (Gate(req, write: false, out _) is { } denied) return denied;
        if (PersonKey(req) is not { } person) return NoPersonReply();
        return JsonReply(200, new { ok = true, max = ArenaStore.MaxPilotGameModes, modes = _m.WebStore.GameModes(person) });
    }

    private Reply GameModeGet(HttpListenerRequest req)
    {
        if (Gate(req, write: false, out _) is { } denied) return denied;
        if (PersonKey(req) is not { } person) return NoPersonReply();
        if (!long.TryParse(req.QueryString["id"], out var id) || _m.WebStore.GameModeOf(person, id) is not { } mode)
            return JsonReply(404, new { ok = false, message = "That game mode isn't in your collection." });
        using var data = JsonDocument.Parse(mode.Data);
        return JsonReply(200, new { ok = true, id, name = mode.Name, madeBy = mode.MadeBy, data = data.RootElement.Clone(), settings = mode.Settings });
    }

    /// <summary>POST {"id"?, "name", "data": {...}, "settings": {"Section:Key": "value"}}: a new game mode, or (with id) replaces that one.</summary>
    // ---- an arena's live HUD timers (arenas/<arena>/timers.json; ArenaOwnership.Hud.cs) -----------------

    private static string TimersPath(string arena) => Path.Combine(ArenaOwnership.ArenasDir, arena, ArenaOwnership.TimersFile);

    /// <summary>GET ?arena=: the arena's game-mode timers (owner or co-mod).</summary>
    private Reply ArenaTimersGet(HttpListenerRequest req)
    {
        if (Gate(req, write: false, out var player) is { } denied) return denied;
        if (Pick(_m.WebRolesFor(player), req.QueryString["arena"]) is not { } pick)
            return JsonReply(403, new { ok = false, message = "You are not an owner or co-mod of that arena." });
        string json;
        try { json = File.Exists(TimersPath(pick.Arena)) ? File.ReadAllText(TimersPath(pick.Arena)) : "[]"; }
        catch (IOException) { json = "[]"; }
        var defs = HudTimers.Parse(json, out _);
        return JsonReply(200, new { ok = true, arena = pick.Arena, timers = defs });
    }

    /// <summary>POST {"arena", "timers": [...]}: replaces the arena's timers (an empty list removes them). Takes effect at once.</summary>
    private async Task<Reply> ArenaTimersSaveAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req, MaxGameModeJsonBytes).ConfigureAwait(false);
        if (body is null) return error!;
        if (Pick(_m.WebRolesFor(player), Str(body, "arena")) is not { } pick)
            return JsonReply(403, new { ok = false, message = "You are not an owner or co-mod of that arena." });
        if (body.Value.ValueKind != JsonValueKind.Object || !body.Value.TryGetProperty("timers", out var list) || list.ValueKind != JsonValueKind.Array)
            return JsonReply(400, new { ok = false, message = "Send {\"arena\", \"timers\": [...]}." });
        var raw = list.GetRawText();
        var defs = HudTimers.Parse(raw, out var bad);
        if (bad is not null) return JsonReply(400, new { ok = false, message = bad });
        var path = TimersPath(pick.Arena);
        try
        {
            if (defs.Count == 0) File.Delete(path);
            else
            {
                var tmp = path + ".tmp";
                await File.WriteAllTextAsync(tmp, raw).ConfigureAwait(false);
                File.Move(tmp, path, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return JsonReply(500, new { ok = false, message = "Couldn't save the timers." });
        }
        _m.ReloadHudTimers(pick.Arena);
        return JsonReply(200, new { ok = true, count = defs.Count, message = defs.Count == 0 ? "Timers removed." : $"{defs.Count} timer{(defs.Count == 1 ? "" : "s")} saved; they run now." });
    }

    // ---- the arena's HUD layout (hud.json; Phase 5 screen designer) --------------------------------------

    private static string HudPath(string arena) => Path.Combine(ArenaOwnership.ArenasDir, arena, ArenaOwnership.HudFile);

    /// <summary>The arena's map labels (from its current .lvl, as the zone reads them); none when it has no map.</summary>
    private async Task<IReadOnlyList<MapLabel>> ArenaLabelsAsync(string arena)
    {
        var cfg = await _m.OpenArenaConfigAsync(arena).ConfigureAwait(false);
        if (cfg is null) return [];
        string? setting;
        try { setting = await OnMain(() => _m.MapSetting(cfg)).ConfigureAwait(false); }
        finally { _m.CloseArenaConfig(cfg); }
        foreach (var path in MapFile.Candidates(ArenaOwnership.ArenasDir, arena, ArenaOwnership.MapsDir, setting))
        {
            var info = new FileInfo(path);
            if (!info.Exists) continue;
            if (info.Length > MapFile.MaxReadBytes || info.Length == 0) return [];
            try { return MapLabels.Read(await File.ReadAllBytesAsync(path).ConfigureAwait(false)); }
            catch (IOException) { return []; }
        }
        return [];
    }

    private static object LabelsJson(IReadOnlyList<MapLabel> labels) => labels.Select(l => new { name = l.Name, kind = l.Kind, team = l.Team, x = l.X, y = l.Y });

    /// <summary>GET ?arena=: the arena's hud.json ({} when none) and its map labels, for the map editor's HUD panel.</summary>
    private async Task<Reply> ArenaHudGetAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: false, out var player) is { } denied) return denied;
        if (Pick(_m.WebRolesFor(player), req.QueryString["arena"]) is not { } pick)
            return JsonReply(403, new { ok = false, message = "You are not an owner or co-mod of that arena." });
        var labels = await ArenaLabelsAsync(pick.Arena).ConfigureAwait(false);
        string json;
        try { json = File.Exists(HudPath(pick.Arena)) ? await File.ReadAllTextAsync(HudPath(pick.Arena)).ConfigureAwait(false) : "{}"; }
        catch (IOException) { json = "{}"; }
        HudLayout.Parse(json, labels, _ => (0, 0), out var problems);
        JsonElement hud;
        try { using var doc = JsonDocument.Parse(json); hud = doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : JsonDocument.Parse("{}").RootElement.Clone(); }
        catch (JsonException) { hud = JsonDocument.Parse("{}").RootElement.Clone(); }
        return JsonReply(200, new { ok = true, arena = pick.Arena, hud, labels = LabelsJson(labels), problems });
    }

    /// <summary>POST {"arena", "hud": {...}}: replaces the arena's hud.json ({} removes it). Takes effect at once; what can't be used is named.</summary>
    private async Task<Reply> ArenaHudSaveAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req, MaxGameModeJsonBytes).ConfigureAwait(false);
        if (body is null) return error!;
        if (Pick(_m.WebRolesFor(player), Str(body, "arena")) is not { } pick)
            return JsonReply(403, new { ok = false, message = "You are not an owner or co-mod of that arena." });
        if (body.Value.ValueKind != JsonValueKind.Object || !body.Value.TryGetProperty("hud", out var hud) || hud.ValueKind != JsonValueKind.Object)
            return JsonReply(400, new { ok = false, message = "Send {\"arena\", \"hud\": {...}}." });
        var raw = hud.GetRawText();
        var labels = await ArenaLabelsAsync(pick.Arena).ConfigureAwait(false);
        HudLayout.Parse(raw, labels, _ => (0, 0), out var problems);
        var path = HudPath(pick.Arena);
        var empty = !hud.EnumerateObject().Any();
        try
        {
            if (empty) File.Delete(path);
            else
            {
                var tmp = path + ".tmp";
                await File.WriteAllTextAsync(tmp, raw).ConfigureAwait(false);
                File.Move(tmp, path, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return JsonReply(500, new { ok = false, message = "Couldn't save the HUD layout." });
        }
        _m.ReloadHudLayout(pick.Arena);
        var message = empty ? "HUD layout removed: the default layout is back." : problems.Count == 0 ? "Saved; live for pilots now." : $"Saved; left out: {string.Join(" ", problems)}";
        return JsonReply(200, new { ok = true, message, problems });
    }

    private async Task<Reply> GameModeSaveAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        if (PersonKey(req) is not { } person) return NoPersonReply();
        var (body, error) = await ReadJsonAsync(req, MaxGameModeJsonBytes).ConfigureAwait(false);
        if (body is null) return error!;
        if (body.Value.ValueKind != JsonValueKind.Object || !body.Value.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return JsonReply(400, new { ok = false, message = "Send {\"name\", \"data\": {...}, \"settings\": {...}}." });
        if (SettingsMap(body, out var bad) is not { } settings) return JsonReply(400, new { ok = false, message = bad });
        long? id = long.TryParse(Str(body, "id"), out var n) ? n : null;
        var result = _m.WebStore.SaveGameMode(person, player, id, Str(body, "name") ?? "game mode", data.GetRawText(), settings, out var savedId);
        return JsonReply(result.Ok ? 200 : 400, new { ok = result.Ok, message = result.Message, id = savedId });
    }

    /// <summary>POST {"id"}: shares a snapshot of that game mode to the Foundry (kind "gamemode"), credited to the
    /// signed-in name; its maker stays in the snapshot. The same snapshot twice is "Already in the Foundry."</summary>
    private async Task<Reply> GameModeShareAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out _) is { } denied) return denied;
        if (CurrentAccount(req) is not { } cur) return NoPersonReply();
        var (body, error) = await ReadJsonAsync(req).ConfigureAwait(false);
        if (body is null) return error!;
        if (!_m.GalleryAddPerAccount.TryTake("gallery:add:" + cur.Account.Id)) return JsonReply(429, new { ok = false, message = "You've shared a lot this hour. Come back later." });
        return ShareGameMode(cur.Account.Id, long.TryParse(Str(body, "id"), out var id) ? id : 0, Str(body, "name"), Str(body, "keywords"));
    }

    /// <summary>Shares the account's game mode <paramref name="id"/> to the Foundry (from the Game mode tab, the Armory or
    /// the Foundry's own Share picker): a snapshot built here, so its maker is always the saved one.</summary>
    private Reply ShareGameMode(long accountId, long id, string? name, string? keywords)
    {
        if (_m.Accounts.PersonOf(accountId) is not { } person) return NoPersonReply();
        if (_m.WebStore.GameModeOf(person, id) is not { } mode)
            return JsonReply(404, new { ok = false, message = "That game mode isn't in your collection." });
        var shown = string.IsNullOrWhiteSpace(name) ? mode.Name : name.Trim();
        var snapshot = GameModeSnapshot.Build(mode.Name, mode.MadeBy, mode.Data, mode.Settings);
        if (GameModeSnapshot.Check(snapshot) is { } bad) return JsonReply(400, new { ok = false, message = bad });
        var r = _m.Accounts.AddGalleryItem(accountId, "gamemode", 0, shown, keywords, null, "gamemode", snapshot);
        if (!r.Ok && r.Message.Contains("already shared", StringComparison.OrdinalIgnoreCase))
            return JsonReply(400, new { ok = false, message = "Already in the Foundry." });
        return JsonReply(r.Ok ? 200 : 400, new { ok = r.Ok, message = r.Ok ? $"Shared “{shown}” to the Foundry." : r.Message, id = r.Id });
    }

    /// <summary>POST {"id"} to remove or duplicate, {"id", "name"} to rename.</summary>
    private async Task<Reply> GameModeActionAsync(HttpListenerRequest req, string path)
    {
        if (Gate(req, write: true, out _) is { } denied) return denied;
        if (PersonKey(req) is not { } person) return NoPersonReply();
        var (body, error) = await ReadJsonAsync(req).ConfigureAwait(false);
        if (body is null) return error!;
        if (!long.TryParse(Str(body, "id"), out var id))
            return JsonReply(400, new { ok = false, message = "Send {\"id\"}." });
        switch (path)
        {
            case "/api/gamemodes/remove": return ResultReply(_m.WebStore.RemoveGameMode(person, id));
            case "/api/gamemodes/duplicate":
                var r = _m.WebStore.DuplicateGameMode(person, id, out var copy);
                return JsonReply(r.Ok ? 200 : 400, new { ok = r.Ok, message = r.Message, id = copy });
            default:
                if (string.IsNullOrWhiteSpace(Str(body, "name"))) return JsonReply(400, new { ok = false, message = "Send {\"id\", \"name\"}." });
                return ResultReply(_m.WebStore.RenameGameMode(person, id, Str(body, "name")!));
        }
    }
}
