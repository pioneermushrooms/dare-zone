using System.Text;
using System.Text.Json;

namespace Dare.Arenas.Core;

/// <summary>
/// A game mode as shared in the Foundry: one JSON file, <c>{"v":1, "name", "madeBy", "data":{...}, "settings":{...}}</c>,
/// a snapshot taken when it was shared. Keeping it copies it into the keeper's game modes (<see cref="ArenaStore.KeepGameMode"/>).
/// Spec: docs/superpowers/specs/2026-11-30-game-mode-phase6-templates-design.md.
/// </summary>
public static class GameModeSnapshot
{
    public const int Version = 1;
    /// <summary>The game mode's data plus room for its settings.</summary>
    public const int MaxBytes = ArenaStore.MaxGameModeDataBytes + 64 * 1024;

    public static byte[] Build(string name, string madeBy, string data, IReadOnlyDictionary<string, string> settings)
    {
        using var doc = JsonDocument.Parse(data);
        return JsonSerializer.SerializeToUtf8Bytes(new { v = Version, name, madeBy, data = doc.RootElement, settings });
    }

    /// <summary>A JSON object with "v": 1 and a "data" object (the raw-bytes test the Foundry runs first).</summary>
    public static bool Looks(ReadOnlySpan<byte> file)
    {
        var start = 0;
        while (start < file.Length && file[start] is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t') start++;
        if (start >= file.Length || file[start] != (byte)'{' || file.Length > MaxBytes * 2) return false;
        try
        {
            using var doc = JsonDocument.Parse(file.ToArray());
            var o = doc.RootElement;
            return o.ValueKind == JsonValueKind.Object && o.TryGetProperty("v", out var v) && v.ValueKind == JsonValueKind.Number
                && v.TryGetInt32(out var n) && n == Version && o.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Null when the snapshot is a good game mode (its data and settings pass the game modes' checks, and no
    /// setting is one owners can never change), else why not.</summary>
    public static string? Check(ReadOnlySpan<byte> file)
    {
        if (Read(file.ToArray()) is not { } s) return "That isn't a game mode file.";
        if (string.IsNullOrWhiteSpace(s.Name)) return "A shared game mode needs a name.";
        if (!ArenaStore.TryCheckGameModeData(s.Data, out var error)) return error;
        if (!ArenaStore.TryCheckSettingSet(s.Settings, out _, out error)) return error;
        foreach (var key in s.Settings.Keys)
            if (SettingRef.TryParse(key, out var section, out var k) && SettingsPolicy.IsNeverEditable(section, k))
                return $"{key} can't be part of a game mode.";
        return null;
    }

    public static (string Name, string MadeBy, string Data, IReadOnlyDictionary<string, string> Settings)? Read(byte[] file)
    {
        try
        {
            using var doc = JsonDocument.Parse(file);
            var o = doc.RootElement;
            if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
            string Str(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (o.TryGetProperty("settings", out var s) && s.ValueKind == JsonValueKind.Object)
                foreach (var p in s.EnumerateObject())
                    settings[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.GetRawText();
            return (Str("name").Trim(), Str("madeBy").Trim(), data.GetRawText(), settings);
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>Game modes in the Foundry (kind "gamemode", kept into pilot_game_modes by the web layer).</summary>
public sealed partial class AccountStore
{
    private static IEnumerable<GalleryFileKind> GameModeGalleryKinds() =>
    [
        new(new GalleryKind("gamemode", "Game mode", "Game modes", 0, 0, "gamemodes"), GameModeSnapshot.MaxBytes,
            GameModeSnapshot.Looks, GameModeSnapshot.Check, Extension: "json", ContentType: "application/json"),
    ];
}

public sealed partial class ArenaStore
{
    /// <summary>Keeps a shared game mode: a new game mode of <paramref name="person"/>'s with the snapshot's name, data
    /// and settings, credited to its maker. The usual cap and checks apply.</summary>
    public Result KeepGameMode(long person, byte[] snapshot, out long id)
    {
        id = 0;
        if (GameModeSnapshot.Read(snapshot) is not { } s) return Fail("That isn't a game mode file.");
        return SaveGameMode(person, s.MadeBy.Length > 0 ? s.MadeBy : "someone", null, s.Name, s.Data, s.Settings, out id);
    }
}
