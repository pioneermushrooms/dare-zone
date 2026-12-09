namespace Dare.Arenas.Core.Scripting;

/// <summary>
/// One arena's map objects that scripts move (move_object): where each was last sent, and the glides under way. A glide goes
/// in a straight line from where the object is to where the script asked, over the seconds it gave; the plugin calls
/// <see cref="Due"/> every <see cref="StepMs"/> ms and sends each position, so a script ticking once a second still moves an
/// object smoothly. A new move of an object replaces its glide, starting from where it is now. Main loop only.
/// </summary>
public sealed class ObjectGlides
{
    public const int StepMs = 100;
    /// <summary>At most this many objects glide at once in an arena; a move past it goes there at once.</summary>
    public const int MaxGliding = 16;

    private sealed record Glide(int FromX, int FromY, int ToX, int ToY, DateTime Start, double Seconds);

    private readonly Dictionary<short, (int X, int Y)> _at = [];
    private readonly Dictionary<short, Glide> _gliding = [];

    /// <summary>Where object <paramref name="id"/> was last sent, if any script moved it.</summary>
    public (int X, int Y)? At(short id) => _at.TryGetValue(id, out var p) ? p : null;

    public int Gliding => _gliding.Count;

    /// <summary>
    /// A move. <paramref name="from"/> is where the object is when no script moved it yet (the map file's place), else null.
    /// Returns the position to send now when the move is at once (0 seconds, no known start, or too many gliding); null
    /// when it glides (<see cref="Due"/> sends it) or when the object is already there (nothing to send: a script ticking an
    /// idle object costs no packets).
    /// </summary>
    public (int X, int Y)? Move(short id, int x, int y, double seconds, DateTime now, (int X, int Y)? from = null)
    {
        var start = Current(id, now) ?? from;
        _gliding.Remove(id);
        if (start == (x, y)) { _at[id] = (x, y); return null; }
        if (seconds <= 0 || start is null || _gliding.Count >= MaxGliding)
        {
            _at[id] = (x, y);
            return (x, y);
        }
        _gliding[id] = new Glide(start.Value.X, start.Value.Y, x, y, now, seconds);
        return null;
    }

    /// <summary>The positions to send at <paramref name="now"/>: each gliding object's, the last one exactly where it was asked to go.</summary>
    public IReadOnlyList<(short Id, int X, int Y)> Due(DateTime now)
    {
        if (_gliding.Count == 0) return [];
        var out_ = new List<(short, int, int)>(_gliding.Count);
        foreach (var (id, g) in _gliding.ToList())
        {
            var p = Position(g, now);
            if (Done(g, now)) _gliding.Remove(id);
            if (_at.TryGetValue(id, out var last) && last == p) continue; // nothing new to send
            _at[id] = p;
            out_.Add((id, p.X, p.Y));
        }
        return out_;
    }

    /// <summary>Forgets everything (the script stopped or the arena's map objects were reset).</summary>
    public void Clear() { _at.Clear(); _gliding.Clear(); }

    private (int X, int Y)? Current(short id, DateTime now) =>
        _gliding.TryGetValue(id, out var g) ? Position(g, now) : _at.TryGetValue(id, out var p) ? p : null;

    private static bool Done(Glide g, DateTime now) => (now - g.Start).TotalSeconds >= g.Seconds;

    private static (int X, int Y) Position(Glide g, DateTime now)
    {
        var t = Math.Clamp((now - g.Start).TotalSeconds / g.Seconds, 0, 1);
        return ((int)Math.Round(g.FromX + (g.ToX - g.FromX) * t), (int)Math.Round(g.FromY + (g.ToY - g.FromY) * t));
    }
}
