namespace Dare.Arenas.Core;

public enum CtfFlagState { Home, Carried, Dropped }

/// <summary>What touching a flag does: nothing, the toucher picks it up, or it goes home.</summary>
public enum CtfTouch { Ignore, PickUp, Return }

/// <summary>
/// Capture the flag's flags: one per team, flag index = owning team = the server's flag id. A carrier entering their
/// own base with enemy flags captures them (optionally only while their own flag is home); a dropped flag goes home
/// when a teammate touches it or after <paramref name="returnAfter"/> (zero: never). Not thread-safe (mainloop).
/// Spec: docs/superpowers/specs/2026-11-29-game-mode-phase4-rules-design.md.
/// </summary>
public sealed class CtfFlags(int teams, TimeSpan returnAfter, bool needOwnFlagHome)
{
    private readonly CtfFlagState[] _state = new CtfFlagState[Math.Max(0, teams)];
    private readonly DateTime[] _droppedAt = new DateTime[Math.Max(0, teams)];

    public int Teams => _state.Length;

    private bool Valid(int flag) => flag >= 0 && flag < _state.Length;

    public CtfFlagState State(int flag) => Valid(flag) ? _state[flag] : CtfFlagState.Home;

    public CtfTouch Touch(int flag, short playerTeam)
    {
        if (!Valid(flag) || _state[flag] == CtfFlagState.Carried) return CtfTouch.Ignore;
        if (flag == playerTeam)
        {
            if (_state[flag] != CtfFlagState.Dropped) return CtfTouch.Ignore;
            _state[flag] = CtfFlagState.Home;
            return CtfTouch.Return;
        }
        _state[flag] = CtfFlagState.Carried;
        return CtfTouch.PickUp;
    }

    public void Dropped(int flag, DateTime now)
    {
        if (!Valid(flag)) return;
        _state[flag] = CtfFlagState.Dropped;
        _droppedAt[flag] = now;
    }

    /// <summary>Sends a flag home (a capture, a return, a flag the server lost track of).</summary>
    public void Home(int flag)
    {
        if (Valid(flag)) _state[flag] = CtfFlagState.Home;
    }

    /// <summary>The enemy flags in <paramref name="carried"/> captured now (they go home); none when the carrier's own flag must be home and isn't.</summary>
    public IReadOnlyList<int> TryCapture(short carrierTeam, IReadOnlyList<int> carried)
    {
        if (!Valid(carrierTeam)) return [];
        var enemy = carried.Where(f => Valid(f) && f != carrierTeam && _state[f] == CtfFlagState.Carried).Distinct().ToList();
        if (enemy.Count == 0 || (needOwnFlagHome && _state[carrierTeam] != CtfFlagState.Home)) return [];
        foreach (var f in enemy) _state[f] = CtfFlagState.Home;
        return enemy;
    }

    /// <summary>Dropped flags that have waited long enough go home; returns them.</summary>
    public IReadOnlyList<int> Tick(DateTime now)
    {
        if (returnAfter <= TimeSpan.Zero) return [];
        var back = new List<int>();
        for (var f = 0; f < _state.Length; f++)
            if (_state[f] == CtfFlagState.Dropped && now - _droppedAt[f] >= returnAfter) { _state[f] = CtfFlagState.Home; back.Add(f); }
        return back;
    }

    public void Reset() => Array.Fill(_state, CtfFlagState.Home);
}
