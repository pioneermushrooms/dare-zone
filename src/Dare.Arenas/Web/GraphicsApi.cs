using System.Net;
using System.Reflection;
using System.Text.Json;
using Dare.Arenas.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// ---------------------------------------------------------------------------------------------
// The arena editor's Graphics page (/arena/api/graphics...): the game's replaceable graphics, the
// arena's current picture for each (its own, another .lvz's, or the stock one), uploads, resets,
// and new pictures from the ship service's generators (previewed first; nothing is saved until
// the owner uses one).
// ---------------------------------------------------------------------------------------------
internal sealed partial class WebServer
{
    private static readonly Dictionary<string, byte[]> StockGraphics = LoadStockGraphics();

    private static Dictionary<string, byte[]> LoadStockGraphics()
    {
        var asm = Assembly.GetExecutingAssembly();
        var map = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var res in asm.GetManifestResourceNames().Where(n => n.StartsWith("gfx/", StringComparison.Ordinal)))
        {
            using var s = asm.GetManifestResourceStream(res)!;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            map[Path.GetFileNameWithoutExtension(res[4..])] = ms.ToArray();
        }
        return map;
    }

    /// <summary>The stock picture: ship1..ship8 share ships.bm2 (a 144-pixel band each, cut out by the page).</summary>
    private static byte[]? Stock(string slot) =>
        StockGraphics.GetValueOrDefault(GameGraphics.ShipIndex(slot) > 0 ? "ships" : slot);

    private static string ImageType(byte[] b) => b.Length > 4 && b[0] == 0x89 && b[1] == (byte)'P' ? "image/png" : "image/bmp";

    private async Task<Reply?> GraphicsRouteAsync(HttpListenerRequest req, string path, string method)
    {
        switch (path)
        {
            case "/api/graphics": return method == "GET" ? await GraphicsListAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/graphics/image": return method == "GET" ? await GraphicImageAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/graphics/set": return method == "POST" ? await GraphicSetAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/graphics/clear":
                return method == "POST" ? await OwnerConfigActionAsync(req, (cfg, p, a, b) => _m.ClearGraphic(cfg, a, p, Str(b, "name") ?? "")).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/graphics/generate": return method == "POST" ? await GraphicGenerateAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/graphics/picture": return method == "POST" ? await GraphicPictureAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/graphics/turn": return method == "POST" ? await GraphicTurnAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            case "/api/graphics/restyle": return method == "POST" ? await GraphicRestyleAsync(req).ConfigureAwait(false) : MethodNotAllowed();
            default: return null;
        }
    }

    /// <summary>Owner or co-mod of ?arena=: the picked arena, or a refusal.</summary>
    private Reply? PickArena(HttpListenerRequest req, string player, string? wanted, bool ownerOnly, out string arena)
    {
        arena = "";
        var pick = Pick(_m.WebRolesFor(player), wanted);
        if (pick is null || (ownerOnly && pick.Value.Role != "owner"))
            return JsonReply(403, new { ok = false, message = ownerOnly ? "Only the arena's owner can change its graphics." : "You are not an owner or co-mod of that arena." });
        arena = pick.Value.Arena;
        return null;
    }

    private async Task<T?> WithConfigAsync<T>(string arena, Func<SS.Core.ConfigHandle, T?> work) where T : class
    {
        var cfg = await _m.OpenArenaConfigAsync(arena).ConfigureAwait(false);
        if (cfg is null) return null;
        try { return await OnMain(() => work(cfg)).ConfigureAwait(false); }
        finally { _m.CloseArenaConfig(cfg); }
    }

    private async Task<Reply> GraphicsListAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: false, out var player) is { } denied) return denied;
        if (PickArena(req, player, req.QueryString["arena"], ownerOnly: false, out var arena) is { } refused) return refused;
        var data = await WithConfigAsync(arena, cfg => _m.GraphicsData(cfg, arena)).ConfigureAwait(false);
        return data is null
            ? JsonReply(409, new { ok = false, message = "Your arena's settings file is missing; ask staff." })
            : JsonReply(200, new { ok = true, arena, graphics = data });
    }

    private async Task<Reply> GraphicImageAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: false, out var player) is { } denied) return denied;
        var name = req.QueryString["name"] ?? "";
        if (GameGraphics.Find(name) is not { } slot) return Text(404, "Not found.");
        if (req.QueryString["stock"] == "1")
            return Stock(slot.Name) is { } stock ? new Reply(200, ImageType(stock), stock) : Text(404, "Not found.");
        if (PickArena(req, player, req.QueryString["arena"], ownerOnly: false, out var arena) is { } refused) return refused;
        var own = await WithConfigAsync(arena, cfg => _m.GraphicImage(cfg, arena, slot.Name)).ConfigureAwait(false);
        var bytes = own ?? Stock(slot.Name);
        if (bytes is null) return Text(404, "Not found.");
        return new Reply(200, ImageType(bytes), bytes, [("X-Graphic-Source", own is null ? "stock" : "arena"), ("Cache-Control", "no-store")]);
    }

    /// <summary>POST ?arena=&amp;name= with the PNG/BMP bytes.</summary>
    private async Task<Reply> GraphicSetAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        if (PickArena(req, player, req.QueryString["arena"], ownerOnly: true, out var arena) is { } refused) return refused;
        if (req.ContentLength64 > GameGraphics.MaxImageBytes)
            return JsonReply(413, new { ok = false, message = "Images must be 1 MB or smaller." });
        var image = await ReadBodyAsync(req, GameGraphics.MaxImageBytes, UploadBodyTimeout).ConfigureAwait(false);
        if (image is null) return JsonReply(413, new { ok = false, message = "Images must be 1 MB or smaller." });
        var name = req.QueryString["name"] ?? "";
        var result = await WithConfigAsync(arena, cfg => _m.SetGraphic(cfg, arena, player, name, image)).ConfigureAwait(false);
        return result is null ? JsonReply(409, new { ok = false, message = "Your arena's settings file is missing; ask staff." }) : ResultReply(result);
    }

    private async Task<Reply> OwnerConfigActionAsync(HttpListenerRequest req, Func<SS.Core.ConfigHandle, string, string, JsonElement, Result> act)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req).ConfigureAwait(false);
        if (body is null) return error!;
        if (PickArena(req, player, Str(body, "arena"), ownerOnly: true, out var arena) is { } refused) return refused;
        var json = body.Value;
        var result = await WithConfigAsync(arena, cfg => act(cfg, player, arena, json)).ConfigureAwait(false);
        return result is null ? JsonReply(409, new { ok = false, message = "Your arena's settings file is missing; ask staff." }) : ResultReply(result);
    }

    /// <summary>
    /// {"arena", "name", "mode", "prompt"? | "batch"?}: a new picture from the ship service, not saved. Ships use the
    /// ship generator ("ship" = random, "ship-prompt"); other graphics send the arena's current picture as
    /// the template the generator keeps the size and frame layout of ("recolor", "new", "prompt").
    /// </summary>
    /// <summary>POST {"prompt", "width", "height", "layer"}: one part of a HUD icon drawn from a description (the cell editor).</summary>
    private async Task<Reply> GraphicPictureAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req).ConfigureAwait(false);
        if (body is null) return error!;
        return await DrawPartAsync(req, "gfx:prompt:" + player, body).ConfigureAwait(false);
    }

    /// <summary>
    /// One part of a HUD icon (the picture, the panel behind it, or its frame) drawn to size by the
    /// ship service's /picture: a paid call, so it counts against the same limits as other prompts.
    /// </summary>
    private async Task<Reply> DrawPartAsync(HttpListenerRequest req, string limitKey, JsonElement? body)
    {
        var prompt = (Str(body, "prompt") ?? "").Trim();
        var layer = Str(body, "layer");
        var width = (int)Num(body, "width");
        var height = (int)Num(body, "height");
        if (prompt.Length == 0) return Bad("Describe what you want.");
        if (prompt.Length > 500) return Bad("Keep the description under 501 characters.");
        if (layer is not ("contents" or "background" or "frame")) return Bad("Choose the picture, the background or the frame.");
        if (width is < 1 or > 128 || height is < 1 or > 128) return Bad("A part is at most 128 pixels a side.");
        if (!_m.ShipPromptPerAccount.TryTake(limitKey)) return Bad("You've drawn a lot this hour. Come back later.", 429);
        if (!_m.ShipPromptPerIp.TryTake("ship:prompt:ip:" + ClientIp(req))) return Bad(TooMany, 429);
        try
        {
            using var content = JsonContent(new { prompt, width, height, layer });
            using var res = await ShipService.PostAsync(ShipServiceUrl + "/picture", content).ConfigureAwait(false);
            var bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            var status = (int)res.StatusCode;
            _m.Log(status == 200 ? LogLevel.Info : LogLevel.Warn, $"Picture {layer} {width}x{height} ({limitKey}): {status}.");
            return JsonBytes(status == 200 ? 200 : status is 400 or 429 or 503 ? status : 502, bytes);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _m.Log(LogLevel.Warn, $"Ship service unreachable at {ShipServiceUrl}: {ex.GetType().Name}.");
            return Bad("The generator is offline right now. Try again later.", 503);
        }
    }

    /// <summary>POST {"name", "sheet", "turn"}: a picture already shown, turned another way (the generate dialog's Turn choice).</summary>
    private async Task<Reply> GraphicTurnAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req, MaxArmoryJsonBytes).ConfigureAwait(false);
        if (body is null) return error!;
        return await TurnSheetAsync("gfx:turn:" + player, Str(body, "name"), body).ConfigureAwait(false);
    }

    /// <summary>
    /// A sheet turned by the ship service's /turn: a tumbling item's rows or an asteroid remade in 3D
    /// ("right", "left", "toward", "away") or "flat" (a coin), or a ship's headings "relit". Pure code (nothing
    /// paid for), but capped like Random.
    /// </summary>
    private async Task<Reply> TurnSheetAsync(string limitKey, string? kind, JsonElement? body)
    {
        var turn = Str(body, "turn");
        var sheet = Str(body, "sheet");
        if (kind is not { Length: > 0 and <= 16 } || !kind.All(char.IsAsciiLetterOrDigit)) return Bad("Unknown graphic.");
        if (turn is not ("right" or "left" or "toward" or "away" or "flat" or "plain" or "relit")) return Bad("Choose how it turns.");
        if (string.IsNullOrEmpty(sheet)) return Bad("Send the picture to turn.");
        if (!_m.ShipRandomPerAccount.TryTake(limitKey)) return Bad(TooMany, 429);
        try
        {
            // a ship's shine strength, 0..100 (the service's default when not given)
            int? strength = long.TryParse(Str(body, "strength"), out var st) ? (int)Math.Clamp(st, 0, 100) : null;
            using var content = JsonContent(new { kind, turn, sheet, strength });
            using var res = await ShipService.PostAsync(ShipServiceUrl + "/turn", content).ConfigureAwait(false);
            var bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            var status = (int)res.StatusCode;
            if (status != 200) _m.Log(LogLevel.Warn, $"Turn {kind} {turn} ({limitKey}): {status}.");
            return JsonBytes(status == 200 ? 200 : status is 400 or 429 or 503 ? status : 502, bytes);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _m.Log(LogLevel.Warn, $"Ship service unreachable at {ShipServiceUrl}: {ex.GetType().Name}.");
            return Bad("The generator is offline right now. Try again later.", 503);
        }
    }

    /// <summary>
    /// How a drawing becomes the sheet, passed to the ship service's /graphic as given (graphics.Look there):
    /// "look" (clean | game | reference), "halo", "crackle", "tints" (true or false) and "rows" (the sheet
    /// rows to draw). Anything else in the body is left out; what isn't sent takes the service's default.
    /// </summary>
    internal static Dictionary<string, object?> LookFields(JsonElement? body)
    {
        var d = new Dictionary<string, object?>();
        if (Str(body, "look") is "clean" or "game" or "reference") d["look"] = Str(body, "look");
        if (body is not { ValueKind: JsonValueKind.Object } b) return d;
        foreach (var k in new[] { "halo", "crackle", "tints" })
            if (b.TryGetProperty(k, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) d[k] = v.GetBoolean();
        if (b.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
        {
            var list = new List<int>();
            foreach (var r in rows.EnumerateArray())
            {
                // the service refuses a bad row, so one is passed on rather than dropped
                if (list.Count >= 64) break;
                list.Add(r.TryGetInt32(out var n) ? n : -1);
            }
            d["rows"] = list;
        }
        return d;
    }

    /// <summary>A request carrying a reference picture (GuideFields): one frame, at most 128 px a side.</summary>
    internal const int MaxGuideJsonBytes = 128 * 1024;

    /// <summary>
    /// Use a reference and a palette on a fresh prompt, passed to the ship service as given (it checks them:
    /// palettes.guided_by, palettes.NAMES): "guide" (one frame of the reference picture, base64 PNG), "guideKind"
    /// (what that picture is: ship, bombs...) and "palette" (default | reference | a named scheme). Added to `d`.
    /// </summary>
    internal static Dictionary<string, object?> GuideFields(JsonElement? body, Dictionary<string, object?> d)
    {
        static bool Word(string? s) => s is { Length: > 0 and <= 16 } && s.All(char.IsAsciiLetterOrDigit);
        if (Str(body, "guide") is { Length: > 0 and <= MaxGuideJsonBytes } guide && Word(Str(body, "guideKind")))
        {
            d["guide"] = guide;
            d["guideKind"] = Str(body, "guideKind");
        }
        if (Word(Str(body, "palette"))) d["palette"] = Str(body, "palette");
        return d;
    }

    /// <summary>POST {"arena", "name", "base", ...}: one type, a row or all of an arena sheet of types restyled (RestyleAsync).</summary>
    private async Task<Reply> GraphicRestyleAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req, MaxArmoryJsonBytes).ConfigureAwait(false);
        if (body is null) return error!;
        if (PickArena(req, player, Str(body, "arena"), ownerOnly: true, out var arena) is { } refused) return refused;
        if (GameGraphics.Find(Str(body, "name")) is not { } slot || GameGraphics.ShipIndex(slot.Name) > 0 || !slot.Generate.Contains("prompt"))
            return Bad("That picture can't be restyled here.");
        return await RestyleAsync(req, "gfx:prompt:" + player, "gfx:random:" + player, slot.Name, $"[{arena}] by {player}", body).ConfigureAwait(false);
    }

    /// <summary>
    /// The type editor (armory-kit.js editTypes): {"base": the sheet being edited, "mode": "prompt" (with
    /// "prompt", or "batch" for another take) or "picture" (an upload, with "picture"), the look fields
    /// (LookFields), "reference"?: a picture of the same kind a Use a reference drawing starts from}. The
    /// sheet comes back whole, only the rows picked changed. A prompt is paid for and counts as one; an
    /// upload or another take counts as Random does.
    /// </summary>
    private async Task<Reply> RestyleAsync(HttpListenerRequest req, string promptKey, string randomKey, string kind, string who, JsonElement? body)
    {
        var mode = Str(body, "mode");
        if (Str(body, "base") is not { Length: > 0 } sheet) return Bad("Send the picture being edited.");
        var request = LookFields(body);
        request["kind"] = kind;
        request["mode"] = mode;
        request["template"] = sheet;
        if (mode == "picture")
        {
            if (Str(body, "picture") is not { Length: > 0 } picture) return Bad("Send the picture.");
            if (!_m.ShipRandomPerAccount.TryTake(randomKey)) return Bad(TooMany, 429);
            request["picture"] = picture;
        }
        else if (mode == "prompt")
        {
            if (Str(body, "batch") is { Length: > 0 and <= 64 } batch)
            {
                if (!_m.ShipRandomPerAccount.TryTake(randomKey)) return Bad(TooMany, 429);
                request["batch"] = batch;
            }
            else
            {
                var prompt = (Str(body, "prompt") ?? "").Trim();
                if (prompt.Length == 0) return Bad("Describe what you want.");
                if (prompt.Length > 500) return Bad("Keep the description under 501 characters.");
                if (!_m.ShipPromptPerAccount.TryTake(promptKey)) return Bad("You've drawn a lot this hour. Come back later.", 429);
                if (!_m.ShipPromptPerIp.TryTake("ship:prompt:ip:" + ClientIp(req))) return Bad(TooMany, 429);
                request["prompt"] = prompt;
                GuideFields(body, request); // the game's look over a reference: one frame of it guides the drawing
            }
            if (Str(body, "reference") is { Length: > 0 } reference) request["reference"] = reference;
        }
        else return Bad("Draw it from a description, or upload a picture.");
        try
        {
            using var content = JsonContent(request);
            using var res = await ShipService.PostAsync(ShipServiceUrl + "/graphic", content).ConfigureAwait(false);
            var bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            var status = (int)res.StatusCode;
            _m.Log(status == 200 ? LogLevel.Info : LogLevel.Warn, $"Restyle {kind} {mode} {who}: {status}.");
            return JsonBytes(status == 200 ? 200 : status is 400 or 410 or 429 or 503 ? status : 502, bytes);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _m.Log(LogLevel.Warn, $"Ship service unreachable at {ShipServiceUrl}: {ex.GetType().Name}.");
            return Bad("The generator is offline right now. Try again later.", 503);
        }
    }

    private async Task<Reply> GraphicGenerateAsync(HttpListenerRequest req)
    {
        if (Gate(req, write: true, out var player) is { } denied) return denied;
        var (body, error) = await ReadJsonAsync(req, MaxGuideJsonBytes).ConfigureAwait(false);
        if (body is null) return error!;
        if (PickArena(req, player, Str(body, "arena"), ownerOnly: true, out var arena) is { } refused) return refused;
        if (GameGraphics.Find(Str(body, "name")) is not { } slot) return Bad("That isn't one of the game's graphics.");
        var mode = Str(body, "mode") ?? "";
        if (!slot.Generate.Contains(mode)) return Bad($"{slot.Label} can't be generated that way.");
        var prompt = (Str(body, "prompt") ?? "").Trim();
        var prompted = mode is "prompt" or "ship-prompt";
        // Try again on a prompt: the run of tries the first answer started (a take unlike those shown).
        var batch = prompted && Str(body, "batch") is { Length: > 0 and <= 64 } b ? b : null;
        if (batch is not null)
        {
            if (!_m.ShipRandomPerAccount.TryTake("gfx:random:" + player)) return Bad(TooMany, 429);
        }
        else if (prompted)
        {
            if (prompt.Length == 0) return Bad("Describe what you want.");
            if (prompt.Length > 500) return Bad("Keep the description under 501 characters.");
            if (!_m.ShipPromptPerAccount.TryTake("gfx:prompt:" + player)) return Bad("You've drawn a lot this hour. Try a random one, or come back later.", 429);
            if (!_m.ShipPromptPerIp.TryTake("ship:prompt:ip:" + ClientIp(req))) return Bad(TooMany, 429);
        }
        else if (!_m.ShipRandomPerAccount.TryTake("gfx:random:" + player)) return Bad(TooMany, 429);

        string endpoint;
        object request;
        if (GameGraphics.ShipIndex(slot.Name) > 0)
        {
            endpoint = "/generate";
            request = batch is not null ? new { mode = "prompt", batch }
                // Draw it as: "creative" (What I describe) draws just the subject; else a spaceship in the stock style
                : prompted ? GuideFields(body, new() { ["mode"] = "prompt", ["prompt"] = prompt, ["creative"] = Str(body, "creative") == "true", ["variation"] = false })
                : (object)new { mode = "random" };
        }
        else
        {
            var current = await WithConfigAsync(arena, cfg => _m.GraphicImage(cfg, arena, slot.Name)).ConfigureAwait(false) ?? Stock(slot.Name);
            if (current is null) return Bad("There's no picture to start from.");
            endpoint = "/graphic";
            var fields = LookFields(body);
            fields["kind"] = slot.Name; fields["mode"] = mode; fields["prompt"] = prompted && batch is null ? prompt : null;
            fields["batch"] = batch; fields["template"] = Convert.ToBase64String(current);
            request = prompted && batch is null ? GuideFields(body, fields) : fields;
        }

        try
        {
            using var content = JsonContent(request);
            using var res = await ShipService.PostAsync(ShipServiceUrl + endpoint, content).ConfigureAwait(false);
            var bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            var status = (int)res.StatusCode;
            _m.Log(status == 200 ? LogLevel.Info : LogLevel.Warn, $"Graphic {slot.Name} {mode} for {player} in [{arena}]: {status}.");
            return JsonBytes(status == 200 ? 200 : status is 400 or 410 or 429 or 503 ? status : 502, bytes);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _m.Log(LogLevel.Warn, $"Ship service unreachable at {ShipServiceUrl}: {ex.GetType().Name}.");
            return Bad("The generator is offline right now. Try again later.", 503);
        }
    }
}
