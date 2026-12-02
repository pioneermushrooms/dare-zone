using System.Net;
using System.Text.Json;
using Dare.Arenas.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// ---------------------------------------------------------------------------------------------
// The in-game Graphics overlay's armory (/account/api/armory...): the signed-in pilot's saved
// weapon sheets, which one each weapon wears for every ship or for one ship's shots, and new ones
// from the ship service's generators (Random: a fresh procedural look; Prompt: drawn by PixelLab
// from a description). Every generator starts from the stock sheet, so rows and frames stay where
// the game reads them. Nothing is saved until the pilot approves it.
// ---------------------------------------------------------------------------------------------
internal sealed partial class WebServer
{
    private const int MaxArmoryJsonBytes = 1400 * 1024; // a base64 sheet of up to 1 MB

    private async Task<Reply> ArmoryRouteAsync(HttpListenerRequest req, string api)
    {
        var method = req.HttpMethod;
        if (api == "/armory")
            return method == "GET" ? ArmoryList(req) : MethodNotAllowed();
        if (api == "/armory/sheet")
            return method == "GET" ? ArmorySheet(req) : MethodNotAllowed();
        if (method != "POST") return MethodNotAllowed();
        if (AccountPostCheck(req) is { } refused) return refused;
        var (body, error) = await ReadJsonAsync(req, api is "/armory/add" or "/armory/turn" or "/armory/restyle" ? MaxArmoryJsonBytes : api == "/armory/generate" ? MaxGuideJsonBytes : MaxJsonBytes).ConfigureAwait(false);
        if (body is null) return error!;
        if (CurrentAccount(req) is not { } cur) return NotSignedInReply();
        var id = cur.Account.Id;
        return api switch
        {
            "/armory/generate" => await GenerateWeaponAsync(req, id, body).ConfigureAwait(false),
            "/armory/picture" => await DrawPartAsync(req, "armory:prompt:" + id, body).ConfigureAwait(false),
            "/armory/add" => AddWeapon(id, body),
            "/armory/turn" => await TurnSheetAsync("armory:turn:" + id, Str(body, "kind"), body).ConfigureAwait(false),
            // {"kind", "base", ...}: one type, a row or all of a sheet of types restyled (the type editor)
            "/armory/restyle" => AccountStore.FindArmoryKind(Str(body, "kind")) is { Prompt: true } k
                ? await RestyleAsync(req, "armory:prompt:" + id, "armory:random:" + id, k.Name, "for account " + id, body).ConfigureAwait(false)
                : Bad("That picture can't be restyled."),
            "/armory/remove" => ResultReply(_m.Accounts.RemoveArmoryItem(id, Num(body, "id"))),
            "/armory/rename" => ResultReply(_m.Accounts.RenameArmoryItem(id, Num(body, "id"), Str(body, "name"))),
            "/armory/slot" => await ArmorySlotAsync(cur.Account, body).ConfigureAwait(false),
            // {"id"}: takes a worn single-icon item off (wearing one is /armory/slot, on every ship)
            "/armory/patch/off" => ResultReply(_m.Accounts.TakeOffArmoryPatch(id, Num(body, "id"))),
            "/armory/sets/new" => NewArmorySet(id, body),
            "/armory/sets/rename" => ResultReply(_m.Accounts.RenameArmorySet(id, Num(body, "id"), Str(body, "name"))),
            "/armory/sets/delete" => ResultReply(_m.Accounts.DeleteArmorySet(id, Num(body, "id"))),
            // {"what": "item" | "ship", "id", "set" (0 = out of its set)}: one picture into a set
            "/armory/sets/put" => ResultReply(_m.Accounts.PutInArmorySet(id, Str(body, "what") == "ship", Num(body, "id"), Num(body, "set"))),
            _ => Text(404, "Not found."),
        };
    }

    private Reply ArmoryList(HttpListenerRequest req)
    {
        if (CurrentAccount(req) is not { } cur) return NotSignedInReply();
        var (items, slots) = _m.Accounts.Armory(cur.Account.Id);
        var places = _m.Accounts.SetPlaces(cur.Account.Id, ships: false);
        return JsonReply(200, new
        {
            ok = true,
            kinds = AccountStore.ArmoryKinds.Select(k => new
            {
                name = k.Name,
                label = k.Label,
                hint = k.Hint,
                width = k.Width,
                height = k.Height,
                perShip = k.PerShip,
                group = k.Group,
                generate = !k.Generate ? [] : k.Prompt ? new[] { "random", "prompt" } : ["random"],
            }),
            items = items.Select(i => new
            {
                id = i.Id, kind = i.Kind, name = i.Name, source = i.Source, created = i.Created, prompt = i.Prompt,
                cells = AccountStore.ParseCells(i.Cells), // [] for a whole sheet, else the single icons it holds
                set = places.GetValueOrDefault(i.Id).SetId, setPos = places.GetValueOrDefault(i.Id).Pos,
            }),
            slots,
            // single-icon items worn over the sheet in use, in the order they go on (later on top)
            patches = _m.Accounts.ArmoryPatches(cur.Account.Id),
            max = AccountStore.MaxArmoryItems,
            // the pilot's sets; what is in each is on its items here and its ships in /shipyard
            sets = _m.Accounts.ArmorySets(cur.Account.Id).Select(x => new { id = x.Id, name = x.Name }),
            maxSets = AccountStore.MaxArmorySets,
        });
    }

    private Reply ArmorySheet(HttpListenerRequest req)
    {
        if (CurrentAccount(req) is not { } cur) return NotSignedInReply();
        if (!long.TryParse(req.QueryString["id"], out var itemId)) return Text(400, "Bad id.");
        var image = _m.Accounts.ArmoryImage(cur.Account.Id, itemId);
        if (image is null) return Text(404, "Not found.");
        // Saved sheets never change (a new look is a new item), so the browser may keep them.
        return new Reply(200, ImageType(image), image, [("Cache-Control", "private, max-age=31536000, immutable")]);
    }

    /// <summary>Puts an item on a weapon, or the pilot's banner (which, when they're in the game, changes there at once).</summary>
    private async Task<Reply> ArmorySlotAsync(Account account, JsonElement? body)
    {
        var kind = Str(body, "kind");
        var r = _m.Accounts.SetArmorySlot(account.Id, kind, (int)Num(body, "ship"), Num(body, "id"));
        if (r.Ok && kind == "banner") await ApplyBannerNowAsync(account).ConfigureAwait(false);
        return ResultReply(r);
    }

    /// <summary>Shows the pilot's Armory banner (or none) in the game now, when they're in it under that name.</summary>
    private async Task ApplyBannerNowAsync(Account account)
    {
        var px = _m.Accounts.PilotBanner(account.Id);
        await OnMain(() => { _m.ShowBanner(account.Name, px); return true; }).ConfigureAwait(false);
    }

    private Reply NewArmorySet(long accountId, JsonElement? body)
    {
        var r = _m.Accounts.CreateArmorySet(accountId, Str(body, "name"), out var setId);
        return r.Ok ? JsonReply(200, new { ok = true, message = r.Message, id = setId }) : Bad(r.Message);
    }

    private Reply AddWeapon(long accountId, JsonElement? body)
    {
        byte[] image;
        try { image = Convert.FromBase64String(Str(body, "sheet") ?? ""); }
        catch (FormatException) { return Bad("That isn't a weapon sheet."); }
        // "cells": [13, 23] keeps just those icons of the sheet; left out, the whole sheet
        int[]? cells = null;
        if (body is { } b && b.TryGetProperty("cells", out var cv) && cv.ValueKind == JsonValueKind.Array)
        {
            if (cv.GetArrayLength() > 512 || cv.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Number || !x.TryGetInt32(out _)))
                return Bad("That isn't a list of icons.");
            cells = cv.EnumerateArray().Select(x => x.GetInt32()).ToArray();
        }
        var r = _m.Accounts.AddArmoryItem(accountId, Str(body, "kind"), Str(body, "name"), Str(body, "source") ?? "", image, out var itemId, Str(body, "prompt"), cells);
        return r.Ok ? JsonReply(200, new { ok = true, message = r.Message, id = itemId }) : Bad(r.Message);
    }

    /// <summary>{"kind", "mode": "random"|"prompt", "prompt"? | "batch"?, GuideFields?}: a new sheet from the ship service, not saved.
    /// "batch" (from an earlier prompted answer) is Try again: a take unlike the ones shown.</summary>
    private async Task<Reply> GenerateWeaponAsync(HttpListenerRequest req, long accountId, JsonElement? body)
    {
        if (AccountStore.FindArmoryKind(Str(body, "kind")) is not { } kind) return Bad("That isn't something the armory keeps.");
        if (!kind.Generate) return Bad($"{kind.Label}s aren't generated: upload one, or keep one from the Foundry.");
        var mode = Str(body, "mode");
        var prompt = (Str(body, "prompt") ?? "").Trim();
        string serviceMode;
        var batch = mode == "prompt" && Str(body, "batch") is { Length: > 0 and <= 64 } b ? b : null;
        if (batch is not null && kind.Prompt)
        {
            // Try again on a prompt: usually a take already drawn; the ship service caps the paid ones.
            if (!_m.ShipRandomPerAccount.TryTake("armory:random:" + accountId)) return Bad(TooMany, 429);
            serviceMode = "prompt";
            prompt = "";
        }
        else if (mode == "random")
        {
            if (!_m.ShipRandomPerAccount.TryTake("armory:random:" + accountId)) return Bad(TooMany, 429);
            serviceMode = kind.RandomMode;
        }
        else if (mode == "prompt" && kind.Prompt)
        {
            if (prompt.Length == 0) return Bad("Describe what you want.");
            if (prompt.Length > 500) return Bad("Keep the description under 501 characters.");
            if (!_m.ShipPromptPerAccount.TryTake("armory:prompt:" + accountId)) return Bad("You've drawn a lot this hour. Try Random, or come back later.", 429);
            if (!_m.ShipPromptPerIp.TryTake("ship:prompt:ip:" + ClientIp(req))) return Bad(TooMany, 429);
            serviceMode = "prompt";
        }
        else
        {
            return Bad(kind.Prompt ? "Choose Random or Prompt." : $"{kind.Label} can only be made with Random.");
        }

        if (Stock(kind.Name) is not { } template) return Bad("There's no picture to start from.");
        try
        {
            var request = LookFields(body); // how a prompt is used (Start clean...), when the page says
            request["kind"] = kind.Name; request["mode"] = serviceMode; request["prompt"] = serviceMode == "prompt" && batch is null ? prompt : null;
            request["batch"] = batch; request["template"] = Convert.ToBase64String(template);
            if (serviceMode == "prompt" && batch is null) GuideFields(body, request); // Use a reference, a palette
            using var content = JsonContent(request);
            using var res = await ShipService.PostAsync(ShipServiceUrl + "/graphic", content).ConfigureAwait(false);
            var bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            var status = (int)res.StatusCode;
            _m.Log(status == 200 ? LogLevel.Info : LogLevel.Warn, $"Armory {kind.Name} {mode} for account {accountId}: {status}.");
            return JsonBytes(status == 200 ? 200 : status is 400 or 410 or 429 or 503 ? status : 502, bytes);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _m.Log(LogLevel.Warn, $"Ship service unreachable at {ShipServiceUrl}: {ex.GetType().Name}.");
            return Bad("The generator is offline right now. Try again later.", 503);
        }
    }
}
