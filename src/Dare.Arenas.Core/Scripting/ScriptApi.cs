namespace Dare.Arenas.Core.Scripting;

/// <summary>The Lua functions a script gets, with a one-line doc each (S2 shows them on the arena page).</summary>
public static class ScriptApi
{
    public const int MaxMessage = 200, MaxShort = 48, MaxMessagesPerSecond = 10, MaxHudName = 64;
    public const int HudFirst = 64, HudLast = 127, MaxTeam = 9999, MaxPay = 100_000, MaxScore = 1_000_000;
    public const int MinTimerSeconds = 1, MaxTimerSeconds = 86_400;
    /// <summary>Per arena: HUD updates (text, timer start/stop/restart) a second; pay() calls a second; pay() points in any minute.</summary>
    public const int MaxHudPerSecond = 20, MaxPayPerSecond = 10, MaxPayPerMinute = 100_000;
    /// <summary>Per arena: move_object() and warp() calls a second; the most pixels a map has across; the longest glide.</summary>
    public const int MaxMovesPerSecond = 20, MaxWarpsPerSecond = 40, MapPixels = 16384, MaxGlideSeconds = 10;
    public const uint DefaultBannerColour = 0xFFFFFFFF;

    public static IReadOnlyList<(string Name, string Doc)> Reference { get; } =
    [
        ("on", "on(\"event.name\", function(e) ... end): run a function when the game raises that event"),
        ("every", "every(seconds, fn): run fn every N seconds (at least 1; at most 8 per script)"),
        ("after", "after(seconds, fn): run fn once, N seconds from now"),
        ("log", "log(...): add a line to the script's log, shown to the arena owner"),
        ("now", "now(): the time in whole seconds since 1970 (UTC)"),
        ("announce", "announce(text): a banner and an arena message for everyone"),
        ("message", "message(text), message(pilot, text) or message(team, text): an arena, private or team message"),
        ("banner", "banner(text [, colour]) or banner(pilot, text [, colour]): a banner on the screen, colour as 0xRRGGBBAA (default white)"),
        ("text", "text(name, line [, pilot]): a text line that stays on screen; text(name, nil) clears it"),
        ("timer", "timer(name) gives a timer: :start(seconds [, label]), :stop(), :restart(); when it ends the event timer.ended:<name> is raised"),
        ("score", "score(team, n [, why]): add n to a team's score"),
        ("win", "win(team_or_nil, text): end the round with that team as the winner (nil for no winner)"),
        ("end_round", "end_round(): end the round now"),
        ("pay", "pay(team, points) or pay(pilot, points): give flag points (1 to 100000)"),
        ("players", "players(): a list of read-only pilot views, as they are now"),
        ("pilot_named", "pilot_named(name): the pilot view with that name (any capitals), or nil"),
        ("team_score", "team_score(team): a team's score"),
        ("labels", "labels(): a list of the map's label names"),
        ("points", "points(kind_or_name): the map's point labels of that kind (like \"route\" or \"stage\") or name, by index: { x, y, index, team } each, in pixels"),
        ("move_object", "move_object(id, x, y, seconds): move the arena's map object (LVZ) to pixel x, y, gliding there over seconds (0 or none: at once)"),
        ("warp", "warp(pilot, x, y): warp the pilot to pixel x, y"),
        ("top", "top(key, n): the n (1 to 50) pilots with the highest saved number data.key, as a list of {name=, value=}"),
        ("for_each_pilot_data", "for_each_pilot_data(fn): once an hour, call fn(data, name) for every pilot with saved data, then save them (for a season reset); if it stops partway (error or out of budget) the pilots done so far stay changed"),
        ("setting", "setting(section, key): the arena setting's value as text, or nil"),
    ];
}
