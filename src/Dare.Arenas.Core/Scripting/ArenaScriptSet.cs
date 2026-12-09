using System.Text.RegularExpressions;

namespace Dare.Arenas.Core.Scripting;

/// <summary>
/// Script names and files (ADR 6): an arena runs up to 8 scripts, each scripts/&lt;name&gt;.lua in its folder (1-24 lowercase letters,
/// digits and '-'); its game.lua is the script "game". Pure, except <see cref="InFolder"/>, which lists a folder.
/// </summary>
public static partial class ScriptNames
{
    public const int MaxScripts = 8, MaxName = 24;
    public const string Folder = "scripts";

    [GeneratedRegex("^[a-z0-9-]{1,24}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex NameRule();

    /// <summary>A script name: 1-24 lowercase letters, digits and '-'.</summary>
    public static bool IsValid(string? name) => name is not null && NameRule().IsMatch(name);

    public const string NameRuleText = "a script name is 1 to 24 lowercase letters, digits and '-'";

    /// <summary>
    /// The scripts in an arena's folder: "game" when it has game.lua, then every scripts/&lt;name&gt;.lua with a valid name (not a
    /// link; scripts/game.lua is ignored: "game" is game.lua). Unordered names, as the folder has them.
    /// </summary>
    public static IReadOnlyList<string> InFolder(string arenaFolder)
    {
        var names = new List<string>();
        try
        {
            var game = new FileInfo(Path.Combine(arenaFolder, DraftRules.ScriptFile));
            if (game.Exists && game.LinkTarget is null) names.Add(ScriptRules.DefaultScript);
            var dir = new DirectoryInfo(Path.Combine(arenaFolder, Folder));
            if (dir.Exists && dir.LinkTarget is null)
                foreach (var f in dir.EnumerateFiles("*.lua"))
                {
                    var name = Path.GetFileNameWithoutExtension(f.Name);
                    if (f.LinkTarget is null && IsValid(name) && name != ScriptRules.DefaultScript && f.Name == name + ".lua") names.Add(name);
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return names;
    }

    /// <summary>
    /// The arena's scripts in running order: the owner's stored order first (only names present), then the rest, "game" first and
    /// the others by name.
    /// </summary>
    public static IReadOnlyList<string> Ordered(IEnumerable<string> present, IReadOnlyList<string> stored)
    {
        var set = present.ToHashSet(StringComparer.Ordinal);
        var list = stored.Where(set.Contains).Distinct(StringComparer.Ordinal).ToList();
        list.AddRange(set.Where(n => !list.Contains(n, StringComparer.Ordinal))
            .OrderBy(n => n == ScriptRules.DefaultScript ? 0 : 1).ThenBy(n => n, StringComparer.Ordinal));
        return list;
    }

    /// <summary>The arena's order after the owner asks for <paramref name="wanted"/> first (names it doesn't have are refused, with why).</summary>
    public static (IReadOnlyList<string>? Order, string? Problem) Reorder(IReadOnlyList<string> current, IReadOnlyList<string> wanted)
    {
        if (wanted.Count == 0) return (null, "Name the scripts in the order they should run.");
        var unknown = wanted.Where(w => !current.Contains(w, StringComparer.Ordinal)).ToList();
        if (unknown.Count > 0) return (null, $"No script {string.Join(", ", unknown)} here.");
        if (wanted.Distinct(StringComparer.Ordinal).Count() != wanted.Count) return (null, "Name each script once.");
        return (wanted.Concat(current.Where(c => !wanted.Contains(c, StringComparer.Ordinal))).ToList(), null);
    }
}

/// <summary>
/// The arena's HUD ids (64-127) shared by its scripts: each script numbers its own lines and timers from 64 up, and the pool maps
/// (script, its id) to an arena id, first come first served, so two scripts never draw over each other. A script's ids go back to
/// the pool when it stops (its lines are cleared first). Main loop only.
/// </summary>
public sealed class ScriptHudPool
{
    private readonly Dictionary<(string Script, byte Local), byte> _map = [];

    /// <summary>The arena id for the script's id, taking a free one the first time; null when all 64 are in use.</summary>
    public byte? Map(string script, byte local)
    {
        if (_map.TryGetValue((script, local), out var id)) return id;
        var used = _map.Values.ToHashSet();
        for (var i = ScriptApi.HudFirst; i <= ScriptApi.HudLast; i++)
            if (!used.Contains((byte)i))
            {
                _map[(script, local)] = (byte)i;
                return (byte)i;
            }
        return null;
    }

    /// <summary>The arena id the script's id already has, or null (nothing was drawn under it).</summary>
    public byte? Find(string script, byte local) => _map.TryGetValue((script, local), out var id) ? id : null;

    public void Release(string script)
    {
        foreach (var k in _map.Keys.Where(k => k.Script == script).ToList()) _map.Remove(k);
    }

    public int Count => _map.Count;
}

/// <summary>One script's view of the arena's host: its HUD ids go through the arena's pool; everything else passes straight on.</summary>
public sealed class PooledScriptHost(IScriptHost inner, ScriptHudPool pool, string script) : IScriptHost
{
    public void Announce(string text) => inner.Announce(text);
    public void Message(string text) => inner.Message(text);
    public void MessageTeam(short team, string text) => inner.MessageTeam(team, text);
    public void MessageTo(int pilotId, string text) => inner.MessageTo(pilotId, text);
    public void Banner(int? pilotId, string text, uint rgba) => inner.Banner(pilotId, text, rgba);

    public void Text(byte hudId, string? line, int? pilotId)
    {
        var id = line is null ? pool.Find(script, hudId) : pool.Map(script, hudId);
        if (id is { } mapped) inner.Text(mapped, line, pilotId);
    }

    public void TimerShow(byte hudId, string label, int seconds)
    {
        if (pool.Map(script, hudId) is { } mapped) inner.TimerShow(mapped, label, seconds);
    }

    public void TimerClear(byte hudId)
    {
        if (pool.Find(script, hudId) is { } mapped) inner.TimerClear(mapped);
    }

    public void Score(short team, int n, string why) => inner.Score(team, n, why);
    public void Win(short? team, string text) => inner.Win(team, text);
    public void EndRound() => inner.EndRound();
    public void PayTeam(short team, int points) => inner.PayTeam(team, points);
    public void PayPilot(int pilotId, int points) => inner.PayPilot(pilotId, points);
    public IReadOnlyList<ScriptPilot> Players() => inner.Players();
    public ScriptPilot? Pilot(int id) => inner.Pilot(id);
    public int TeamScore(short team) => inner.TeamScore(team);
    public IReadOnlyList<string> Labels() => inner.Labels();
    public void MoveObject(short id, int x, int y, double seconds) => inner.MoveObject(id, x, y, seconds);
    public void Warp(int pilotId, int x, int y) => inner.Warp(pilotId, x, y);
    public IReadOnlyList<ScriptPoint> Points(string name) => inner.Points(name);
    public string? Setting(string section, string key) => inner.Setting(section, key);
}

/// <summary>
/// All of one arena's scripts (ADR 6): each its own engine (sandbox, globals, handlers, timers, saved data, log, overruns), sharing
/// one <see cref="ArenaScriptBudget"/> and one <see cref="ScriptHudPool"/>. An event goes to every running script in the arena's
/// order, each building its own read-only tables from the same fields, so no script can change what the next one sees. Main loop only.
/// </summary>
public sealed class ArenaScriptSet(string arena, IScriptHost host, Func<string, IScriptDataStore> dataFor, Func<DateTime> clock,
    Func<double>? callMs = null) : IDisposable
{
    private readonly List<ArenaScript> _scripts = [];

    public string Arena => arena;
    public ArenaScriptBudget Budget { get; } = new();
    public ScriptHudPool Hud { get; } = new();

    /// <summary>The scripts in running order.</summary>
    public IReadOnlyList<ArenaScript> Scripts => _scripts;

    public bool AnyOn => _scripts.Any(s => s.On);

    public ArenaScript? Get(string name) => _scripts.FirstOrDefault(s => s.Name == name);

    /// <summary>The script's engine, made (last in order, until <see cref="SetOrder"/>) the first time.</summary>
    public ArenaScript GetOrAdd(string name)
    {
        if (Get(name) is { } s) return s;
        s = new ArenaScript(arena, new PooledScriptHost(host, Hud, name), dataFor(name), clock, callMs, Budget, name);
        _scripts.Add(s);
        return s;
    }

    /// <summary>Puts the scripts in this order (names not listed keep their place after the listed ones).</summary>
    public void SetOrder(IReadOnlyList<string> order)
    {
        var at = order.ToList();
        var sorted = _scripts.OrderBy(s => at.IndexOf(s.Name) is var i and >= 0 ? i : int.MaxValue).ToList();
        _scripts.Clear();
        _scripts.AddRange(sorted);
    }

    /// <summary>Stops the script (its data flushed and kept, its HUD cleared) and drops it; its HUD ids go back to the pool.</summary>
    public void Remove(string name)
    {
        if (Get(name) is not { } s) return;
        Stop(s);
        _scripts.Remove(s);
    }

    /// <summary>Stops the script but keeps its engine (its log stays for the owner).</summary>
    public void Stop(ArenaScript s)
    {
        s.Unload();
        Hud.Release(s.Name);
    }

    /// <summary>The event to every running script, in order.</summary>
    public void Raise(GameEvent e)
    {
        foreach (var s in _scripts.ToList())
            if (s.On) s.Raise(e);
    }

    public void Tick()
    {
        foreach (var s in _scripts.ToList())
            if (s.On) s.Tick();
    }

    public void Dispose()
    {
        foreach (var s in _scripts) Stop(s);
        _scripts.Clear();
    }
}
