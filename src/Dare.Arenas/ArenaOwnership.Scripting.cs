using System.Collections.Concurrent;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;
using SS.Core;
using SS.Core.ComponentInterfaces;
using SS.Packets.Game;

namespace Dare.Arenas;

// Arena scripts (S1). This part: the game events and their payloads. HudEvent (Hud.cs) hands every event to the
// arena's timers and to ScriptEvent; the pilot, team, flag and label fields are the spec's Events table.
//
// Threads and order: callbacks run on network threads as well as the main loop. A payload is captured at the moment of
// the event, on the calling thread, from Player fields and the server's in-memory stats only (Pilot): no SQLite. ScriptEvent
// then ALWAYS queues delivery to the main loop, one FIFO queue for every event, so scripts hear causes before effects
// (the callbacks raise their script event before running the rules code that raises score.reached, pilot.out, ...).
// On the main loop the pilots' saved-person ids are filled in (cached while the pilot is in the arena) and the event
// goes to the script. With no script in the arena nothing is captured or queued.
//
// Running scripts (Task 9, ArenaOwnership.ScriptRuns.cs): the lifecycle, the 250 ms tick and the host live there.
public sealed partial class ArenaOwnership
{
    /// <summary>Arenas with a running script (the script host adds and removes them on the main loop; any thread may read).</summary>
    private readonly ConcurrentDictionary<Arena, byte> _scriptArenas = new();

    /// <summary>The person behind a pilot, looked up once while they are in the arena (null value: no account). Mainloop only.</summary>
    private readonly Dictionary<Player, long?> _scriptPersons = new();

    private bool HasScript(Arena arena) => _scriptArenas.ContainsKey(arena);

    /// <summary>A pilot's read-only view for a payload; null (no work done) when no script runs in the arena.</summary>
    private ScriptPilot? Pilot(Arena arena, Player p) => HasScript(arena) ? ScriptPilotOf(p) : null;

    /// <summary>The pilot as they are now, from Player fields and the arena's stats. PersonId is filled in later, on the main loop.</summary>
    private ScriptPilot ScriptPilotOf(Player p)
    {
        var pos = p.Position;
        var (kills, deaths) = KillsDeaths(p);
        return new ScriptPilot(p.Id, p.Name ?? "?", (int)p.Ship, p.Freq, pos.X, pos.Y, (int)pos.Bounty, FlagsCarried(p), kills, deaths, null)
        {
            Authenticated = p.Flags.Authenticated,
        };
    }

    /// <summary>This arena's kills and deaths (the stats interval since the last reset); 0 if the stats aren't there.</summary>
    private (int Kills, int Deaths) KillsDeaths(Player p)
    {
        if (_arenaPlayerStats is not { } stats) return (0, 0);
        var kills = stats.TryGetStat(p, StatCodes.Kills, PersistInterval.Reset, out ulong k) ? k : 0;
        var deaths = stats.TryGetStat(p, StatCodes.Deaths, PersistInterval.Reset, out ulong d) ? d : 0;
        return ((int)Math.Min(kills, int.MaxValue), (int)Math.Min(deaths, int.MaxValue));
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

    /// <summary>Raise an event to the arena's script: queued to the main loop, in order.</summary>
    private void ScriptEvent(Arena arena, GameEvent ev)
    {
        if (!HasScript(arena)) return;
        _mainloop.QueueMainWorkItem(x => DeliverScriptEvent(x.arena, x.ev), (arena, ev));
    }

    private void DeliverScriptEvent(Arena arena, GameEvent ev)
    {
        if (!HasScript(arena) || !_scripts.TryGetValue(arena, out var run) || !run.Set.AnyOn) return; // stopped meanwhile
        var here = PlayersIn(arena, ships: false);
        // Authenticated was captured with the event, so a pilot who has left since (pilot.left) is still judged as they were.
        var resolved = ev.MapPilots(p => p with { PersonId = p.Authenticated ? PersonOf(here.FirstOrDefault(x => x.Id == p.Id && x.Name == p.Name), p.Name) : null });
        try { run.Set.Raise(resolved); } // every running script, in the arena's order
        catch (Exception ex) { Log(LogLevel.Error, $"{{{arena.Name}}} Script: {ev.Name} failed ({ex.GetType().Name}): {ex.Message}"); }
    }

    /// <summary>
    /// The saved person of a pilot. Cached only while that pilot is still in the arena (not for one who has left). Only a logged-in
    /// pilot has one (the spec): anyone can fly under a name, so a guest's data goes to the unsaved per-pilot store instead.
    /// The caller checks a pilot who has left (null player) with the Authenticated flag captured in the event.
    /// </summary>
    private long? PersonOf(Player? player, string? name)
    {
        if (player is not null && !player.Flags.Authenticated) return null;
        if (player is not null && _scriptPersons.TryGetValue(player, out var cached)) return cached;
        var person = name is null ? null : Store.PersonOfName(name);
        if (player is not null) _scriptPersons[player] = person;
        return person;
    }
}
