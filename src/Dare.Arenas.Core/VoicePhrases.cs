using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dare.Arenas.Core;

public enum VoiceScope { Global, Team }

/// <summary>
/// One voice-menu line: <see cref="Code"/> is the letters typed after V (e.g. "gw"); <see cref="Slot"/>
/// (0-63) places its clip in each voice pack.
/// </summary>
public sealed record VoicePhrase(int Slot, string Code, VoiceScope Scope, string Label, string Text, string Delivery)
{
    /// <summary>The chat sound id for this line in a voice: 192 + slot for voice 2, else 128 + slot.</summary>
    public byte SoundFor(int voice) => (byte)((voice == 2 ? 192 : 128) + Slot);

    /// <summary>The chat text, with <c>%coords</c> filled by the sender's map square (pixels).</summary>
    public string ChatText(int x, int y) =>
        Text.Contains("%coords") ? Text.Replace("%coords", VoicePhrases.MapSquare(x, y)) : Text;
}

/// <summary>A voice-menu level (e.g. "g" Global, "gc" Compliment).</summary>
public sealed record VoiceMenu(string Code, string Label);

/// <summary>
/// The voice-menu phrase table (<c>voice/phrases.json</c>): the single source the plugin, the clip
/// tooling and the client's generated table all read. Each phrase has a slot (0-63); its sound id is
/// 128 + slot in voice 1 and 192 + slot in voice 2.
/// </summary>
public sealed partial class VoicePhrases
{
    /// <summary>Slots per voice pack: voice 1 uses ids 128-191, voice 2 192-255.</summary>
    public const int MaxSlots = 64;

    private static readonly HashSet<string> Deliveries = ["calm", "urgent", "hype", "smug"];
    private readonly Dictionary<string, VoicePhrase> _byCode;

    public IReadOnlyList<VoiceMenu> Menus { get; }
    public IReadOnlyList<VoicePhrase> Phrases { get; }

    private VoicePhrases(List<VoiceMenu> menus, List<VoicePhrase> phrases)
    {
        Menus = menus;
        Phrases = phrases;
        _byCode = phrases.ToDictionary(p => p.Code);
    }

    /// <summary>Looks up a typed code, ignoring case and surrounding spaces. Menus aren't phrases.</summary>
    public bool TryGet(string typed, out VoicePhrase phrase) =>
        _byCode.TryGetValue(typed.Trim().ToLowerInvariant(), out phrase!);

    /// <summary>Parses and validates a table; throws <see cref="FormatException"/> naming what's wrong.</summary>
    public static VoicePhrases Parse(string json)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(json).RootElement; }
        catch (JsonException ex) { throw new FormatException($"voice table: {ex.Message}", ex); }

        var menus = new List<VoiceMenu>();
        foreach (var m in Array(root, "menus"))
        {
            var code = Code(m);
            if (menus.Any(x => x.Code == code)) throw Bad(code, "duplicate menu");
            menus.Add(new VoiceMenu(code, Str(m, "label", code)));
        }
        var menuCodes = menus.Select(m => m.Code).ToHashSet();
        foreach (var m in menus.Where(m => m.Code.Length > 1 && !menuCodes.Contains(m.Code[..^1])))
            throw Bad(m.Code, "menu has no parent menu");

        var phrases = new List<VoicePhrase>();
        foreach (var p in Array(root, "phrases"))
        {
            var code = Code(p);
            if (menuCodes.Contains(code)) throw Bad(code, "is both a menu and a phrase");
            if (code.Length < 2 || !menuCodes.Contains(code[..^1])) throw Bad(code, "phrase has no menu");
            if (phrases.Any(x => x.Code == code)) throw Bad(code, "duplicate phrase");
            if (!p.TryGetProperty("slot", out var s) || !s.TryGetInt32(out var slot) || slot is < 0 or >= MaxSlots)
                throw Bad(code, $"slot must be 0-{MaxSlots - 1}");
            if (phrases.Any(x => x.Slot == slot)) throw Bad(code, $"slot {slot} already used");
            var scope = Str(p, "scope", code) switch
            {
                "global" => VoiceScope.Global,
                "team" => VoiceScope.Team,
                _ => throw Bad(code, "scope must be global or team"),
            };
            var delivery = Str(p, "delivery", code);
            if (!Deliveries.Contains(delivery)) throw Bad(code, $"unknown delivery '{delivery}'");
            phrases.Add(new VoicePhrase(slot, code, scope, Str(p, "label", code), Str(p, "text", code), delivery));
        }
        return new VoicePhrases(menus, phrases);
    }

    /// <summary>
    /// Splits <c>?v</c>'s parameters: the code, then an optional voice. The voice is 2 only when the
    /// second word is exactly "2"; anything else (missing, older clients, junk) is voice 1.
    /// </summary>
    public static (string Code, int Voice) ParseCommand(string parameters)
    {
        var words = parameters.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return (words.Length > 0 ? words[0] : "", words.Length > 1 && words[1] == "2" ? 2 : 1);
    }

    /// <summary>
    /// The Continuum-style map square for a position in pixels: A-T across, 1-20 down (e.g. "G7").
    /// Off-map positions clamp to the edge square.
    /// </summary>
    public static string MapSquare(int x, int y)
    {
        static int Cell(int px) => Math.Clamp((int)(px * 20L / 16384), 0, 19);
        return $"{(char)('A' + Cell(x))}{Cell(y) + 1}";
    }

    private static JsonElement.ArrayEnumerator Array(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray()
            : throw new FormatException($"voice table: missing '{name}' array");

    private static string Code(JsonElement e)
    {
        var code = e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : "";
        return CodePattern().IsMatch(code) ? code : throw Bad(code, "code must be lower-case letters");
    }

    // SubSpace chat is single-byte text: anything outside printable ASCII arrives garbled.
    private static string Str(JsonElement e, string name, string code) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.All(c => c is >= ' ' and <= '~') ? v.GetString()! : throw Bad(code, $"{name} must be plain ASCII")
            : throw Bad(code, $"missing {name}");

    private static FormatException Bad(string code, string why) => new($"voice table: '{code}' {why}");

    [GeneratedRegex("^[a-z]+$")]
    private static partial Regex CodePattern();
}
