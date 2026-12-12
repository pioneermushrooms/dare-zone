namespace Dare.Arenas.Core.Assistant;

/// <summary>
/// Who may ask the assistant for changes, from the sending player as the server knows them (never a
/// name typed in the message): staff with settings rights; otherwise a logged-in owner; co-mods only
/// where the operator turned <c>[Assistant] CoModsMayAsk</c> on (default off).
/// </summary>
public static class AssistantRights
{
    /// <param name="role">The player's role in the arena: "owner", "comod" or null.</param>
    public static bool MayAsk(bool staffWithSettings, bool authenticated, string? role, bool coModsMayAsk)
    {
        if (staffWithSettings) return true;
        if (!authenticated) return false;
        return role switch
        {
            "owner" => true,
            null => false,
            _ => coModsMayAsk,
        };
    }
}
