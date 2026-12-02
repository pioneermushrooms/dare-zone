namespace Dare.Arenas.Core.Scripting;

public enum ScriptAction { Read, Save, Switch, Wipe }

/// <summary>Who may do what with an arena's script (the web API and the in-game commands share it).</summary>
public static class ScriptRights
{
    /// <summary>The least time between two saves by one account.</summary>
    public static readonly TimeSpan MinSaveInterval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Why this role may not do this, or null when it may. Role is the arena role ("owner", "comod" or null).
    /// Reading and switching are the owner's and co-mods'; saving and wiping the owner's. While staff hold the script off
    /// (<paramref name="staffLock"/> names who), nobody in the arena can switch it on.
    /// </summary>
    public static string? Refusal(string? role, ScriptAction action, bool turningOn, string? staffLock)
    {
        if (role is not ("owner" or "comod")) return "Only this arena's owner or co-mods can do that.";
        if (action is ScriptAction.Save or ScriptAction.Wipe && role != "owner") return "Only the arena's owner can do that.";
        if (action == ScriptAction.Switch && turningOn && staffLock is not null)
            return $"The script was switched off by staff ({staffLock}); ask them to switch it on.";
        return null;
    }
}

/// <summary>
/// Reloading or switching on a script loads it in full on the main loop (a big-stack parse, up to 100,000 top-level steps), so each
/// arena may do it at most once every <see cref="ScriptRights.MinSaveInterval"/>, whoever asks (?script and the web switch).
/// Thread safe: the web server asks from its own threads.
/// </summary>
public sealed class ScriptReloadLimiter(Func<DateTime> clock)
{
    public const string Refusal = "Too fast: wait a couple of seconds before reloading or switching the script on again.";
    private readonly Dictionary<string, DateTime> _last = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    /// <summary>Null when the arena may load now (and the time is taken), else the refusal to show.</summary>
    public string? TryTake(string arena)
    {
        var now = clock();
        lock (_lock)
        {
            if (_last.TryGetValue(arena, out var last) && now - last < ScriptRights.MinSaveInterval) return Refusal;
            if (_last.Count > 1000)
                foreach (var old in _last.Where(kv => now - kv.Value >= ScriptRights.MinSaveInterval).Select(kv => kv.Key).ToList()) _last.Remove(old);
            _last[arena] = now;
            return null;
        }
    }
}
