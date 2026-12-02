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
