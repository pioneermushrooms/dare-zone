namespace Dare.Arenas.Core;

public enum HoldKind { Started, Contested, Held }

/// <summary>A change to one base's hold clock. Left is the time to go for Started, zero otherwise.</summary>
public sealed record HoldEvent(string Base, HoldKind Kind, short Team, TimeSpan Left);

/// <summary>
/// Hold the base: a team alone in a base (pilots of theirs in it, nobody else's) for <paramref name="holdFor"/>
/// holds it, and the clock starts again while they stay alone. Anyone else in it, or nobody, contests it.
/// One clock per base. Not thread-safe (mainloop). Spec: docs/superpowers/specs/2026-11-29-game-mode-phase4-rules-design.md.
/// </summary>
public sealed class BaseHold(TimeSpan holdFor)
{
    private readonly Dictionary<string, (short Team, DateTime EndsAt)> _clocks = new(StringComparer.Ordinal);

    public IReadOnlyList<HoldEvent> Update(string baseName, IReadOnlySet<short> teamsInside, DateTime now)
    {
        var events = new List<HoldEvent>();
        short? alone = teamsInside.Count == 1 ? teamsInside.First() : null;
        if (_clocks.TryGetValue(baseName, out var c))
        {
            if (alone != c.Team)
            {
                _clocks.Remove(baseName);
                events.Add(new(baseName, HoldKind.Contested, c.Team, TimeSpan.Zero));
            }
            else
            {
                if (now >= c.EndsAt)
                {
                    events.Add(new(baseName, HoldKind.Held, c.Team, TimeSpan.Zero));
                    _clocks[baseName] = (c.Team, now + holdFor);
                    events.Add(new(baseName, HoldKind.Started, c.Team, holdFor));
                }
                return events;
            }
        }
        if (alone is { } team)
        {
            _clocks[baseName] = (team, now + holdFor);
            events.Add(new(baseName, HoldKind.Started, team, holdFor));
        }
        return events;
    }

    public IEnumerable<(string Base, short Team, TimeSpan Left)> Running(DateTime now) =>
        _clocks.Select(kv => (kv.Key, kv.Value.Team, kv.Value.EndsAt > now ? kv.Value.EndsAt - now : TimeSpan.Zero)).ToList();

    public void Reset() => _clocks.Clear();
}
