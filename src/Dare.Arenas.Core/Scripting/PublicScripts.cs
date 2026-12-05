using System.Security.Cryptography;
using System.Text;

namespace Dare.Arenas.Core.Scripting;

/// <summary>What kind of arena a script would run in. None: not a draft anyone owns, or an arena that isn't active.</summary>
public enum ArenaKind { None, Draft, Private, Public }

/// <summary>Why a script doesn't run (None: it runs). Public arenas check all of them; drafts and private arenas only the switch and lock.</summary>
public enum ScriptBlock { None, NotHere, ZoneOff, Ranked, StaffLocked, SwitchedOff, NotPublished, Changed }

/// <summary>
/// The facts the run rule needs for one script: the hash publish recorded (null: never published), the hash of the file as it is now,
/// the script's own on/off switch, the staff lock (who, or null), the zone-wide PublicScripts switch, and whether the arena is in a
/// ranked playlist.
/// </summary>
public readonly record struct PublicRunFacts(string? PublishedHash, string FileHash, bool On, string? StaffLock, bool ZoneOn, bool Ranked);

public readonly record struct RunDecision(bool Runs, ScriptBlock Block);

/// <summary>The SHA-256 a publish records for a script: of the UTF-8 text, as lowercase hex.</summary>
public static class ScriptHash
{
    public static string Of(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

/// <summary>
/// The per-arena message and pay() limits a script gets. Public arenas get the tighter ones (ADR 6): the players there didn't
/// choose the script. Every other S1 limit (HUD, steps, memory, time) is the same everywhere.
/// </summary>
public sealed record ScriptLimits(int MessagesPerSecond, int PayPerMinute)
{
    public static ScriptLimits Default { get; } = new(ScriptApi.MaxMessagesPerSecond, ScriptApi.MaxPayPerMinute);
    public static ScriptLimits Public { get; } = new(3, 25_000);

    public static ScriptLimits For(ArenaKind kind) => kind == ArenaKind.Public ? Public : Default;
}

/// <summary>One of the draft's scripts as a publish sees it: its text (null: can't be read), the Save compile check's error, its switch and staff lock.</summary>
public sealed record ScriptPublishItem(string Name, string File, string? Text, string? CompileError, bool On, string? StaffLock);

/// <summary>
/// What a publish does with scripts. Record: the (script, hash) pairs to pin. KeepLive: files the live arena keeps as they are
/// (a script that failed the check: its live copy, if any, stays with its record). Remove: published scripts that are no longer
/// in the draft (their records go; saved data stays). Refused: one line per script that wasn't published, for the owner.
/// </summary>
public sealed record ScriptPublishPlan(
    IReadOnlyList<(string Name, string Hash)> Record,
    IReadOnlyList<string> KeepLive,
    IReadOnlyList<string> Remove,
    IReadOnlyList<string> Refused);
