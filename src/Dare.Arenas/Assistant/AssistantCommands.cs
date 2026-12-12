using SS.Core;
using SS.Core.ComponentInterfaces;

namespace Dare.Arenas;

// ?ai: the same as private-messaging the assistant bot (dare-zone#132). It works where the operator
// hides the bot ([Assistant] ShowBot = 0) and is on unless [Assistant] ShortcutCommand = 0.
public sealed partial class ArenaOwnership
{
    [CommandHelp(
        Targets = CommandTarget.None,
        Args = "<what you'd like changed> | yes | no | undo | more | log | help",
        Description = """
            Asks the arena settings assistant, the same as a private message to the Assistant
            player: say in plain words what you'd like changed in your arena (owner), e.g.
            ?ai make bombs bounce twice. It shows the change first; ?ai yes applies it, ?ai undo
            puts it back. Requests go to an outside AI service; player names are left out.
            """)]
    private void Command_ai(ReadOnlySpan<char> commandName, ReadOnlySpan<char> parameters, Player player, ITarget target)
    {
        if (player.Name is null || player.Arena is not { } arena) return;
        if (AssistantSetting("ShortcutCommand", 1) == 0)
        {
            Reply(player, "?ai is off in this zone.");
            return;
        }
        var text = parameters.ToString().Trim();
        if (text.Length == 0)
        {
            Reply(player, "Usage: ?ai <what you'd like changed>   e.g. ?ai make bombs bounce twice. ?ai help for more.");
            return;
        }
        _assistantBots.TryGetValue(arena.Name, out var bot);
        AskAssistant(player, arena, bot, text);
    }
}
