using System.Net;
using System.Text.Json;
using Dare.Arenas.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

public sealed partial class ArenaOwnership
{
    // Generated ships, per pilot name. Prompted ones are paid (PixelLab), so they are scarcer;
    // the ship service also draws only one prompted ship at a time for the whole zone.
    // A prompt draws a batch of options (about $0.12); Try again takes the next one from it for free.
    internal readonly RateLimiter ShipPromptPerAccount = new(10, TimeSpan.FromHours(1), Clock);
    internal readonly RateLimiter ShipRandomPerAccount = new(120, TimeSpan.FromHours(1), Clock);
    internal readonly RateLimiter ShipPromptPerIp = new(24, TimeSpan.FromHours(1), Clock);
    // Tripo (3D) ships are a test: only the accounts in conf/dare-tripo.conf [Tripo] Accounts, a few
    // new (paid) models an hour each; the ship service makes one at a time, under a daily cap.
    internal readonly RateLimiter ShipTripoPerAccount = new(TripoShips.PerAccountPerHour, TimeSpan.FromHours(1), Clock);

    private sealed record TripoList(DateTime Stamp, IReadOnlySet<long> Ids);
    private TripoList _tripoList = new(DateTime.MinValue, new HashSet<long>());

    /// <summary>Whether this account may ask for Tripo ships. The list is read again when the file changes.</summary>
    internal bool TripoAllowed(long accountId)
    {
        try
        {
            var path = TripoShips.ListPath;
            var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            var list = _tripoList;
            if (stamp != list.Stamp)
                _tripoList = list = new(stamp, stamp == DateTime.MinValue ? new HashSet<long>() : TripoShips.AllowedIn(File.ReadAllText(path)));
            return list.Ids.Contains(accountId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

// ---------------------------------------------------------------------------------------------
// The in-game Graphics overlay's shipyard (/account/api/shipyard...): the signed-in pilot's saved
// ship sheets, which of the eight ships each replaces, and new ones from the ship service.
// The ship service (ships/service.py) listens on loopback only and holds the PixelLab key; the
// browser never talks to it, and nothing it is sent identifies the pilot.
// ---------------------------------------------------------------------------------------------
internal sealed partial class WebServer
{
    private const int MaxShipJsonBytes = 400 * 1024; // a base64 sheet is at most ~350 KB

    // PixelLab's queue takes 1.5-4.5 minutes for a fresh batch (the ship service gives up at 7).
    private static readonly HttpClient ShipService = new() { Timeout = TimeSpan.FromSeconds(450) };

    // Whether the ship service can make Tripo ships (a key and Blender), asked at most once a minute.
    private static readonly HttpClient ShipHealth = new() { Timeout = TimeSpan.FromSeconds(3) };
    private static (DateTimeOffset At, bool Ready) _tripoHealth = (DateTimeOffset.MinValue, false);

    private static async Task<bool> TripoReadyAsync()
    {
        var known = _tripoHealth;
        if (DateTimeOffset.UtcNow - known.At < TimeSpan.FromMinutes(1)) return known.Ready;
        var ready = false;
        try
        {
            using var res = await ShipHealth.GetAsync(ShipServiceUrl + "/health").ConfigureAwait(false);
            using var doc = JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
            ready = res.IsSuccessStatusCode && doc.RootElement.TryGetProperty("tripo", out var t) && t.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { }
        _tripoHealth = (DateTimeOffset.UtcNow, ready);
        return ready;
    }

    /// <summary>The ship service's base URL: DARE_SHIPS_URL, else the loopback default.</summary>
    private static readonly string ShipServiceUrl =
        (Environment.GetEnvironmentVariable("DARE_SHIPS_URL") is { Length: > 0 } u ? u : "http://127.0.0.1:8089").TrimEnd('/');

    private async Task<Reply> ShipyardRouteAsync(HttpListenerRequest req, string api)
    {
        var method = req.HttpMethod;
        if (api == "/shipyard")
            return method == "GET" ? await ShipyardListAsync(req).ConfigureAwait(false) : MethodNotAllowed();
        if (api == "/shipyard/sheet")
            return method == "GET" ? ShipyardSheet(req) : MethodNotAllowed();
        if (method != "POST") return MethodNotAllowed();
        if (AccountPostCheck(req) is { } refused) return refused;
        var (body, error) = await ReadJsonAsync(req, api == "/shipyard/add" ? MaxShipJsonBytes : api == "/shipyard/generate" ? MaxGuideJsonBytes : MaxJsonBytes).ConfigureAwait(false);
        if (body is null) return error!;
        if (CurrentAccount(req) is not { } cur) return NotSignedInReply();
        var id = cur.Account.Id;
        return api switch
        {
            "/shipyard/generate" => await GenerateShipAsync(req, id, body).ConfigureAwait(false),
            "/shipyard/add" => AddShip(id, body),
            "/shipyard/remove" => ResultReply(_m.Accounts.RemoveShipyardShip(id, Num(body, "id"))),
            "/shipyard/rename" => ResultReply(_m.Accounts.RenameShipyardShip(id, Num(body, "id"), Str(body, "name"))),
            "/shipyard/slot" => ResultReply(_m.Accounts.SetShipyardSlot(id, (int)Num(body, "slot"), Num(body, "id"))),
            _ => Text(404, "Not found."),
        };
    }

    private async Task<Reply> ShipyardListAsync(HttpListenerRequest req)
    {
        if (CurrentAccount(req) is not { } cur) return NotSignedInReply();
        // Generate offers Tripo (3D) ships only to the accounts allowed, and only when the service can make them.
        var tripo = _m.TripoAllowed(cur.Account.Id) && await TripoReadyAsync().ConfigureAwait(false);
        var (ships, slots) = _m.Accounts.Shipyard(cur.Account.Id);
        var places = _m.Accounts.SetPlaces(cur.Account.Id, ships: true);
        return JsonReply(200, new
        {
            ok = true,
            name = cur.Account.Name,
            ships = ships.Select(s => new
            {
                id = s.Id, name = s.Name, source = s.Source, created = s.Created, prompt = s.Prompt,
                set = places.GetValueOrDefault(s.Id).SetId, setPos = places.GetValueOrDefault(s.Id).Pos,
            }),
            slots,
            max = AccountStore.MaxShipyardShips,
            tripo,
        });
    }

    private Reply ShipyardSheet(HttpListenerRequest req)
    {
        if (CurrentAccount(req) is not { } cur) return NotSignedInReply();
        if (!long.TryParse(req.QueryString["id"], out var shipId)) return Text(400, "Bad ship id.");
        var png = _m.Accounts.ShipyardSheet(cur.Account.Id, shipId);
        if (png is null) return Text(404, "Not found.");
        // A ship's sheet never changes once saved (a flip or an edit is a new ship), so the
        // browser may keep it; private, because it is this pilot's.
        return new Reply(200, "image/png", png, [("Cache-Control", "private, max-age=31536000, immutable")]);
    }

    private Reply AddShip(long accountId, JsonElement? body)
    {
        byte[] png;
        try { png = Convert.FromBase64String(Str(body, "sheet") ?? ""); }
        catch (FormatException) { return Bad("That isn't a ship sheet."); }
        var r = _m.Accounts.AddShipyardShip(accountId, Str(body, "name"), Str(body, "source") ?? "", png, out var shipId, Str(body, "prompt"));
        return r.Ok ? JsonReply(200, new { ok = true, message = r.Message, id = shipId }) : Bad(r.Message);
    }

    /// <summary>Asks the ship service for one ship. Nothing is saved: the pilot approves it first, then adds it.</summary>
    private async Task<Reply> GenerateShipAsync(HttpListenerRequest req, long accountId, JsonElement? body)
    {
        var mode = Str(body, "mode");
        object request;
        if (mode == "random")
        {
            if (!_m.ShipRandomPerAccount.TryTake("ship:random:" + accountId)) return Bad(TooMany, 429);
            // Try again continues the pilot's run, so the next ship differs from those shown.
            request = Str(body, "batch") is { Length: > 0 and <= 64 } again
                ? new { mode = "random", batch = again }
                : (object)new { mode = "random" };
        }
        else if (mode == "prompt" && Str(body, "batch") is { Length: > 0 and <= 64 } batch)
        {
            // Try again on a prompt: usually a ship already drawn; the ship service caps how many
            // fresh (paid) batches one run of tries may draw.
            if (!_m.ShipRandomPerAccount.TryTake("ship:random:" + accountId)) return Bad(TooMany, 429);
            request = new { mode = "prompt", batch };
        }
        else if (mode == "prompt")
        {
            var prompt = (Str(body, "prompt") ?? "").Trim();
            if (prompt.Length == 0) return Bad("Describe the ship you want.");
            if (prompt.Length > 500) return Bad("Keep the description under 501 characters.");
            if (!_m.ShipPromptPerAccount.TryTake("ship:prompt:" + accountId)) return Bad("You've drawn a lot of ships this hour. Try Random, or come back later.", 429);
            if (!_m.ShipPromptPerIp.TryTake("ship:prompt:ip:" + ClientIp(req))) return Bad(TooMany, 429);
            // Use a reference (one frame of a default or Armory picture) and a palette: GuideFields.
            request = GuideFields(body, new()
            {
                ["mode"] = "prompt", ["prompt"] = prompt, ["creative"] = Str(body, "creative") == "true", ["variation"] = Str(body, "variation") == "true",
            });
        }
        else if (mode == "tripo")
        {
            if (!_m.TripoAllowed(accountId)) return Bad("3D ships are a test open to a few pilots for now.", 403);
            if (Str(body, "batch") is { Length: > 0 and <= 64 } job)
            {
                // The same model: still being made, or fetched or rendered again. Nothing new is paid for.
                if (!_m.ShipRandomPerAccount.TryTake("ship:random:" + accountId)) return Bad(TooMany, 429);
                request = new { mode = "prompt", engine = "tripo", batch = job };
            }
            else
            {
                var prompt = (Str(body, "prompt") ?? "").Trim();
                if (prompt.Length == 0) return Bad("Describe the ship you want.");
                if (prompt.Length > 500) return Bad("Keep the description under 501 characters.");
                if (!_m.ShipTripoPerAccount.TryTake("ship:tripo:" + accountId))
                    return Bad($"You've made {TripoShips.PerAccountPerHour} 3D ships this hour. Try Prompt, or come back later.", 429);
                if (!_m.ShipPromptPerIp.TryTake("ship:prompt:ip:" + ClientIp(req))) return Bad(TooMany, 429);
                request = new { mode = "prompt", engine = "tripo", prompt };
            }
        }
        else
        {
            return Bad("Choose Random or Prompt.");
        }

        try
        {
            using var content = JsonContent(request);
            using var res = await ShipService.PostAsync(ShipServiceUrl + "/generate", content).ConfigureAwait(false);
            var bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            // The service's answers are written for pilots (and carry no secrets), so pass them on.
            var status = (int)res.StatusCode is >= 200 and < 600 ? (int)res.StatusCode : 502;
            _m.Log(status == 200 ? LogLevel.Info : LogLevel.Warn, $"Ship {mode} for account {accountId}: {status}.");
            return JsonBytes(status == 200 ? 200 : status is 400 or 410 or 429 or 503 ? status : 502, bytes);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _m.Log(LogLevel.Warn, $"Ship service unreachable at {ShipServiceUrl}: {ex.GetType().Name}.");
            return Bad("The ship generator is offline right now. Try again later.", 503);
        }
    }

    private static StringContent JsonContent(object payload) =>
        new(JsonSerializer.Serialize(payload, Json), System.Text.Encoding.UTF8, "application/json");

    private static long Num(JsonElement? body, string name) =>
        long.TryParse(Str(body, name), out var n) ? n : -1;
}
