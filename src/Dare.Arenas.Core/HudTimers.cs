using System.Text.Json;

namespace Dare.Arenas.Core;

/// <summary>
/// A game-mode timer (GameMode:Timers, a JSON list). Events start, stop or restart it; when it runs out, its end
/// actions run: "message:&lt;text&gt;", "banner:&lt;text&gt;", "start:&lt;id&gt;", "endround". Ending also raises
/// "timer.ended:&lt;id&gt;". Anchor is one of the 12 HUD anchors (Lvz.REFS order; 6 = top centre), style = look × 2 + large (DareHud.Style; 0-9),
/// team null for everyone. Spec: docs/superpowers/specs/2026-11-28-live-hud-timers-design.md.
/// </summary>
public sealed record TimerDef(string Id, string Label, int Seconds, byte Anchor, short Dx, short Dy, byte Style, uint Rgba, short? Team,
    IReadOnlyList<string> Start, IReadOnlyList<string> Stop, IReadOnlyList<string> Restart, IReadOnlyList<string> End);

public enum HudChangeKind { Started, Stopped, Ended }

/// <summary>What an event or tick did to one timer; Actions are the end actions of an Ended timer.</summary>
public sealed record HudChange(HudChangeKind Kind, TimerDef Timer, TimeSpan Left, IReadOnlyList<string> Actions);

public static class HudTimers
{
    public const int MaxTimers = 16, MaxSeconds = 86_400;
    public const uint DefaultRgba = 0xFFFFFFFF;

    /// <summary>The timers in <paramref name="json"/>; none (and a reason) when it isn't a valid list.</summary>
    public static IReadOnlyList<TimerDef> Parse(string? json, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) { error = "GameMode:Timers must be a list."; return []; }
            var list = new List<TimerDef>();
            foreach (var e in doc.RootElement.EnumerateArray().Take(MaxTimers))
            {
                var id = Str(e, "id")?.Trim();
                if (string.IsNullOrEmpty(id)) { error = "Every timer needs an id."; return []; }
                if (list.Any(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) { error = $"Two timers are called {id}."; return []; }
                list.Add(new TimerDef(id, Str(e, "label") ?? id,
                    Math.Clamp(Int(e, "seconds", 60), 1, MaxSeconds),
                    (byte)Math.Clamp(Int(e, "anchor", 6), 0, 11),
                    (short)Math.Clamp(Int(e, "dx", 0), -2048, 2047), (short)Math.Clamp(Int(e, "dy", 0), -2048, 2047),
                    (byte)Math.Clamp(Int(e, "style", 1), 0, 9),
                    Colour(Str(e, "colour") ?? Str(e, "color")),
                    e.TryGetProperty("team", out var t) && t.ValueKind == JsonValueKind.Number ? (short)Math.Clamp(t.GetInt32(), 0, 9999) : null,
                    Strs(e, "start"), Strs(e, "stop"), Strs(e, "restart"), Strs(e, "end")));
            }
            return list;
        }
        catch (JsonException ex) { error = $"GameMode:Timers isn't valid JSON: {ex.Message}"; return []; }
    }

    private static string? Str(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Int(JsonElement e, string k, int dflt) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : dflt;

    private static IReadOnlyList<string> Strs(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim()).Where(x => x.Length > 0).Take(8).ToList()
            : [];

    /// <summary>"#rrggbb" (or "#rrggbbaa") to RGBA; white otherwise.</summary>
    public static uint Colour(string? hex)
    {
        if (hex is null) return DefaultRgba;
        var h = hex.TrimStart('#');
        if (h.Length == 6) h += "ff";
        return h.Length == 8 && uint.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : DefaultRgba;
    }
}

/// <summary>One arena's game-mode timers while they run. Not thread-safe: the plugin uses it on the mainloop.</summary>
public sealed class HudTimerSet(IReadOnlyList<TimerDef> defs)
{
    /// <summary>HUD ids 16 and up (1-15 are the plugin's built-in timers: the round, the flag hold).</summary>
    public const byte FirstId = 16;
    private readonly Dictionary<string, DateTime> _endsAt = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<TimerDef> Defs { get; } = defs;

    public byte HudId(TimerDef d) => (byte)(FirstId + IndexOf(d));

    private int IndexOf(TimerDef d)
    {
        for (var i = 0; i < Defs.Count; i++) if (ReferenceEquals(Defs[i], d)) return i;
        return 0;
    }

    public IEnumerable<(TimerDef Timer, TimeSpan Left)> Running(DateTime now) =>
        Defs.Where(d => _endsAt.ContainsKey(d.Id)).Select(d => (d, Max(_endsAt[d.Id] - now)));

    public void Reset() => _endsAt.Clear();

    /// <summary>Applies a game event: timers listing it in start (if not running), restart (always) or stop (if running).</summary>
    public IReadOnlyList<HudChange> On(string ev, DateTime now)
    {
        var changes = new List<HudChange>();
        Apply(ev, now, changes, depth: 0);
        return changes;
    }

    /// <summary>Ends the timers that have run out (with their end actions and what they chain to).</summary>
    public IReadOnlyList<HudChange> Tick(DateTime now)
    {
        var changes = new List<HudChange>();
        foreach (var d in Defs.Where(d => _endsAt.TryGetValue(d.Id, out var at) && at <= now).ToList())
            End(d, now, changes, depth: 0);
        return changes;
    }

    private void End(TimerDef d, DateTime now, List<HudChange> changes, int depth)
    {
        _endsAt.Remove(d.Id);
        changes.Add(new(HudChangeKind.Ended, d, TimeSpan.Zero, d.End));
        if (depth > 8) return; // a chain that loops back on itself stops here
        foreach (var a in d.End)
            if (a.StartsWith("start:", StringComparison.OrdinalIgnoreCase)
                && Defs.FirstOrDefault(x => x.Id.Equals(a[6..].Trim(), StringComparison.OrdinalIgnoreCase)) is { } next)
                Start(next, now, changes, restart: true);
        Apply($"timer.ended:{d.Id}", now, changes, depth + 1);
    }

    private void Apply(string ev, DateTime now, List<HudChange> changes, int depth)
    {
        bool Has(IReadOnlyList<string> l) => l.Any(x => x.Equals(ev, StringComparison.OrdinalIgnoreCase));
        foreach (var d in Defs)
        {
            if (Has(d.Restart)) Start(d, now, changes, restart: true);
            else if (Has(d.Start)) Start(d, now, changes, restart: false);
            else if (Has(d.Stop) && _endsAt.Remove(d.Id)) changes.Add(new(HudChangeKind.Stopped, d, TimeSpan.Zero, []));
        }
    }

    private void Start(TimerDef d, DateTime now, List<HudChange> changes, bool restart)
    {
        if (!restart && _endsAt.ContainsKey(d.Id)) return;
        _endsAt[d.Id] = now.AddSeconds(d.Seconds);
        changes.Add(new(HudChangeKind.Started, d, TimeSpan.FromSeconds(d.Seconds), []));
    }

    private static TimeSpan Max(TimeSpan t) => t < TimeSpan.Zero ? TimeSpan.Zero : t;
}
