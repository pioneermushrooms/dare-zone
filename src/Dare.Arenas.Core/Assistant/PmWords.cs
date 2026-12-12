namespace Dare.Arenas.Core.Assistant;

public enum PmWord { Request, Yes, No, Undo, More, Log, Help }

/// <summary>The words the assistant understands as a whole private message (case ignored, trimmed).</summary>
public static class PmWords
{
    public static PmWord Parse(string text) => text.Trim().ToLowerInvariant() switch
    {
        "yes" or "y" or "apply" => PmWord.Yes,
        "no" or "n" or "cancel" => PmWord.No,
        "undo" => PmWord.Undo,
        "more" => PmWord.More,
        "log" => PmWord.Log,
        "help" => PmWord.Help,
        _ => PmWord.Request,
    };
}
