namespace Dare.Arenas.Core.Assistant;

/// <summary>
/// Who counts as someone in an arena for the assistant bot: real pilots only. Fake players (the bot
/// itself) and the zone's bots never count, so an arena holding only the bot is empty and the bot
/// leaves it. The server's own population and idle checks skip fake players the same way.
/// </summary>
public static class AssistantPresence
{
    public static bool IsPilot(bool isFake, bool isBot) => !isFake && !isBot;

    /// <summary>True when nobody in <paramref name="present"/> is a pilot.</summary>
    public static bool IsEmpty(IEnumerable<(bool IsFake, bool IsBot)> present) => !present.Any(p => IsPilot(p.IsFake, p.IsBot));
}
