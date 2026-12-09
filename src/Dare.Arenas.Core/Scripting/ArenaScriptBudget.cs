namespace Dare.Arenas.Core.Scripting;

/// <summary>A count for one second: once over, the rest of that second is refused (and the first refusal is logged once).</summary>
public sealed class PerSecond
{
    private long _second = long.MinValue;
    private int _count;
    private bool _logged;

    /// <summary>True when one more fits in <paramref name="second"/> (and it is counted).</summary>
    public bool Take(long second, int max)
    {
        if (second != _second) (_second, _count, _logged) = (second, 0, false);
        if (_count >= max) return false;
        _count++;
        return true;
    }

    /// <summary>True only for the first refusal of the second, so the drop is logged once.</summary>
    public bool FirstRefusal()
    {
        if (_logged) return false;
        _logged = true;
        return true;
    }
}

/// <summary>
/// The limits players feel, held once per arena and shared by all its scripts (ADR 6), so adding scripts never multiplies them:
/// messages, HUD updates, pay() calls and points, script time (20 ms a second for the whole arena) and kept memory (32 MB).
/// The engine still counts each script's own per-call budget and overruns. Main loop only, like the scripts.
/// </summary>
public sealed class ArenaScriptBudget
{
    public const long MaxArenaMemory = 32L << 20;

    public ScriptLimits Limits { get; set; } = ScriptLimits.Default;

    internal PerSecond Messages { get; } = new();
    internal PerSecond Hud { get; } = new();
    internal PerSecond Pays { get; } = new();
    internal PerSecond Moves { get; } = new();
    internal PerSecond Warps { get; } = new();

    private readonly Queue<(DateTime At, int Points)> _paid = new();

    private long _second = long.MinValue;
    private double _ms;
    private bool _counted;
    private readonly Dictionary<ArenaScript, double> _byScript = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ArenaScript, long> _memory = new(ReferenceEqualityComparer.Instance);

    /// <summary>pay(): true when <paramref name="points"/> fit in the arena's points for the last minute (and they are counted).</summary>
    internal bool TakePay(DateTime now, int points)
    {
        while (_paid.Count > 0 && now - _paid.Peek().At >= TimeSpan.FromMinutes(1)) _paid.Dequeue();
        if (_paid.Sum(p => p.Points) + points > Limits.PayPerMinute) return false;
        _paid.Enqueue((now, points));
        return true;
    }

    /// <summary>
    /// Counts a call's time against the arena's second. The first time the second goes over <see cref="ArenaScript.MsPerSecond"/>,
    /// returns the script that used the most of it, to be charged an overrun; else null.
    /// </summary>
    internal ArenaScript? AddTime(ArenaScript script, double ms, long second)
    {
        if (second != _second)
        {
            _second = second;
            _ms = 0;
            _counted = false;
            _byScript.Clear();
        }
        _ms += ms;
        _byScript[script] = _byScript.GetValueOrDefault(script) + ms;
        if (_ms <= ArenaScript.MsPerSecond || _counted) return null;
        _counted = true;
        return _byScript.MaxBy(kv => kv.Value).Key;
    }

    /// <summary>True when the arena's script time for <paramref name="second"/> is already used up: no script starts more work in it.</summary>
    internal bool OverThisSecond(long second) => _second == second && _ms > ArenaScript.MsPerSecond;

    /// <summary>The arena's script time in this second or the one before (all scripts).</summary>
    public double MsLastSecond(DateTime now)
    {
        var sec = now.Ticks / TimeSpan.TicksPerSecond;
        return _second == sec || _second == sec - 1 ? _ms : 0;
    }

    /// <summary>Records what a script keeps (0 when it stops) and returns the arena's total.</summary>
    internal long SetMemory(ArenaScript script, long bytes)
    {
        if (bytes <= 0) _memory.Remove(script);
        else _memory[script] = bytes;
        return _memory.Values.Sum();
    }

    public long Memory => _memory.Values.Sum();

    /// <summary>The script that keeps the most memory (the one switched off when the arena goes over its total), or null.</summary>
    internal ArenaScript? LargestMemory() =>
        _memory.Count == 0 ? null : _memory.MaxBy(kv => kv.Value).Key;
}
