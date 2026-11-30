using System.Text.Json;

namespace Dare.Arenas.Core;

/// <summary>
/// The game mode last applied to an arena (arenas/&lt;arena&gt;/gamemode-applied.json), written by the site's Apply
/// and by ?gamemode &lt;name&gt;, read by ?gamemode. Settings changed by hand afterwards don't change it.
/// Spec: docs/superpowers/specs/2026-11-30-game-mode-phase6-templates-design.md.
/// </summary>
public sealed record GameModeApplied(string Name, string MadeBy, string Summary, string? Template, long ModeId, long Person, string AppliedBy, DateTimeOffset At)
{
    public const string FileName = "gamemode-applied.json";
    public const int MaxName = 200, MaxSummary = 1000;

    private static string Cut(string? s, int max) => (s ?? "").Trim() is var t && t.Length > max ? t[..max] : (s ?? "").Trim();

    private static GameModeApplied Clean(GameModeApplied r) => r with
    {
        Name = Cut(r.Name, MaxName), MadeBy = Cut(r.MadeBy, MaxName), Summary = Cut(r.Summary, MaxSummary),
        Template = string.IsNullOrWhiteSpace(r.Template) ? null : Cut(r.Template, 40), AppliedBy = Cut(r.AppliedBy, MaxName),
    };

    /// <summary>The record for a saved game mode: <paramref name="dataJson"/> is its data, whose summary and
    /// wizard.template the page stores on save (older modes have neither).</summary>
    public static GameModeApplied From(long modeId, long person, string appliedBy, DateTimeOffset at, string name, string madeBy, string dataJson)
    {
        string summary = "";
        string? template = null;
        try
        {
            using var doc = JsonDocument.Parse(dataJson);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String) summary = s.GetString() ?? "";
                if (root.TryGetProperty("wizard", out var w) && w.ValueKind == JsonValueKind.Object
                    && w.TryGetProperty("template", out var t) && t.ValueKind == JsonValueKind.String) template = t.GetString();
            }
        }
        catch (JsonException) { }
        return Clean(new GameModeApplied(name, madeBy, summary, template, modeId, person, appliedBy, at));
    }

    public static string ToJson(GameModeApplied r) => JsonSerializer.Serialize(new
    {
        name = r.Name, madeBy = r.MadeBy, summary = r.Summary, template = r.Template, modeId = r.ModeId, person = r.Person,
        appliedBy = r.AppliedBy, at = r.At,
    });

    /// <summary>The record, or null when the text isn't one (missing, not JSON, no name).</summary>
    public static GameModeApplied? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var o = doc.RootElement;
            if (o.ValueKind != JsonValueKind.Object) return null;
            string? Str(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            long Num(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
            if (string.IsNullOrWhiteSpace(Str("name"))) return null;
            var at = o.TryGetProperty("at", out var a) && a.ValueKind == JsonValueKind.String && a.TryGetDateTimeOffset(out var d) ? d : DateTimeOffset.MinValue;
            return Clean(new GameModeApplied(Str("name")!, Str("madeBy") ?? "", Str("summary") ?? "", Str("template"), Num("modeId"), Num("person"), Str("appliedBy") ?? "", at));
        }
        catch (JsonException) { return null; }
    }
}
