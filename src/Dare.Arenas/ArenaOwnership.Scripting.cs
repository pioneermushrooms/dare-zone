using System.Collections.Concurrent;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;
using SS.Core;
using SS.Core.ComponentInterfaces;
using SS.Packets.Game;

namespace Dare.Arenas;

// Arena scripts (S1). This part: the game events and their payloads. HudEvent (Hud.cs) hands every event to the
// arena's timers and to ScriptEvent; the pilot, team, flag and label fields are the spec's Events table.
// ScriptEvent is a no-op until the script host is wired in (Task 9), and it costs nothing in an arena with no script:
// call sites build their payload through Pilot(arena, p), which is null when no script runs there, so no person
// lookup (SQLite) or flag-game call is made, and the event is dropped on the first line of ScriptEvent.
public sealed partial class ArenaOwnership
{
    /// <summary>Arenas with a running script (filled by the script host, Task 9). Mainloop only.</summary>
    private readonly HashSet<Arena> _scriptArenas = [];

    /// <summary>The person behind a pilot, looked up once while they are in the arena (null value: no account).</summary>
    private readonly ConcurrentDictionary<Player, long?> _scriptPersons = new();

    private bool HasScript(Arena arena) => _scriptArenas.Contains(arena);

    /// <summary>A pilot's read-only view for a payload; null (no work done) when no script runs in the arena.</summary>
    private ScriptPilot? Pilot(Arena arena, Player p) => HasScript(arena) ? ScriptPilotOf(p) : null;

    private ScriptPilot ScriptPilotOf(Player p)
    {
        var person = _scriptPersons.GetOrAdd(p, static (x, store) => x.Name is { } n ? store.PersonOfName(n) : null, Store);
        var pos = p.Position;
        // kills and deaths: the server's arena stats aren't readable through the interfaces the plugin holds (IAllPlayerStats only writes), so 0
        return new ScriptPilot(p.Id, p.Name ?? "?", (int)p.Ship, p.Freq, pos.X, pos.Y, (int)pos.Bounty, FlagsCarried(p), 0, 0, person);
    }

    private static int FlagsCarried(Player p)
    {
        if (p.Arena is not { } arena) return 0;
        var game = arena.GetInterface<ICarryFlagGame>();
        if (game is null) return 0;
        try { return game.GetFlagCount(p); }
        finally { arena.ReleaseInterface(ref game); }
    }

    /// <summary>Several pilots as a payload list; empty when no script runs there.</summary>
    private IReadOnlyList<ScriptPilot> Pilots(Arena arena, IEnumerable<Player> players) =>
        HasScript(arena) ? players.Select(ScriptPilotOf).ToList() : [];

    /// <summary>Raise an event to the arena's script. A no-op until Task 9.</summary>
    private void ScriptEvent(Arena arena, GameEvent ev)
    {
        if (!HasScript(arena)) return;
    }
}
