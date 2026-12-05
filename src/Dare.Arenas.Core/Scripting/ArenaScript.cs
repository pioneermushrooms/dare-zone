using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using MoonSharp.Interpreter;

namespace Dare.Arenas.Core.Scripting;

public sealed record ScriptStats(double MsLastSecond, int Overruns, long MemoryEstimate, int Handlers);

/// <summary>
/// One arena's script: loads game.lua into a sandbox, raises game events to its handlers, runs its timers,
/// and switches it off when it uses too much time or memory. Runs on the server's main loop, so every Lua call
/// is bounded (ScriptBudget) and no script error escapes.
/// </summary>
public sealed partial class ArenaScript : IDisposable
{
    public const int MaxSourceBytes = 64 * 1024, MaxLogLines = 200, MaxLogLine = 200, MaxQueue = 16, MaxChained = 64, MaxNesting = 200;
    public const int MaxEvery = 8, MaxAfter = 256, MaxHandlers = 256, OverrunsToSwitchOff = 3;
    public const double MsPerSecond = 20, MaxTimerSeconds = 7 * 86400;
    public const long MaxKeptBytes = 16L << 20, MemoryCheckAfterBytes = 1L << 20, ParseStackBytes = 256L << 20;
    private static readonly TimeSpan OverrunSpan = TimeSpan.FromSeconds(60), MemoryEvery = TimeSpan.FromSeconds(10),
        FlushEvery = TimeSpan.FromSeconds(5);

    private sealed class Timer(DynValue fn, DateTime due, double interval)
    {
        public DynValue Fn { get; } = fn;
        public DateTime Due { get; set; } = due;
        public double Interval { get; } = interval; // 0 = after (runs once)
    }

    /// <summary>Everything one loaded game.lua owns; replaced whole on a successful Load.</summary>
    private sealed class State(Script script, ScriptBudget budget)
    {
        public Script Script { get; } = script;
        public ScriptBudget Budget { get; } = budget;
        public Dictionary<string, List<DynValue>> Handlers { get; } = new(StringComparer.Ordinal);
        public List<Timer> Timers { get; } = [];
        public int HandlerCount { get; set; }
        public int EveryCount { get; set; }
        /// <summary>HUD ids by name ("t:" text line, "b:" timer): first come first served from 64, never given back (see HudId).</summary>
        public Dictionary<string, byte> HudIds { get; } = new(StringComparer.Ordinal);
        /// <summary>While loading: the running script's HUD ids, so a name keeps its id across a reload and a new name avoids the old ones.</summary>
        public Dictionary<string, byte>? PreviousHudIds { get; set; }
        /// <summary>While loading: the HUD calls the top level made, shown only once the load succeeds (a failed load draws nothing).</summary>
        public List<(string What, Action Call)>? PendingHud { get; set; }
        public Dictionary<string, HudTimer> HudTimers { get; } = new(StringComparer.Ordinal);
        /// <summary>True once this script was replaced, unloaded or failed to load: its actions then do nothing.</summary>
        public bool Dead { get; set; }
        /// <summary>Saved data this script loaded: the arena's, and one per account (PersonId), each the same table for the life of the script.</summary>
        public SavedData? ArenaData { get; set; }
        public Table? ArenaRoot { get; set; }
        public Dictionary<long, SavedData> People { get; } = [];
        /// <summary>Tables for pilots with no account: kept per pilot id, never saved.</summary>
        public Dictionary<int, DynValue> Unsaved { get; } = [];
    }

    /// <summary>A script timer(name): the engine keeps the end time and raises timer.ended:name; the host only draws it.</summary>
    private sealed class HudTimer(string name, byte id)
    {
        public string Name { get; } = name;
        public byte Id { get; } = id;
        public string Label { get; set; } = name;
        public int Seconds { get; set; }
        public DateTime End { get; set; }
        public bool Running { get; set; }
    }

    private readonly string _arena;
    private readonly IScriptHost _host;
    private readonly IScriptDataStore _data;
    private readonly Func<DateTime> _clock;
    private readonly Func<double>? _callMs;

    private State? _state;
    private string? _offReason;
    private readonly Queue<string> _log = new();
    private readonly Queue<GameEvent> _queue = new();
    private bool _queueDropped, _busy, _yielded;
    private int _chain;
    /// <summary>The arena's shared limits (messages, HUD, pay(), script time, memory): one for all of an arena's scripts.</summary>
    private readonly ArenaScriptBudget _shared;
    private readonly string _script, _file;

    private long _windowSecond = long.MinValue;
    private double _windowMs;
    private readonly List<DateTime> _overruns = [];

    private bool _memoryDirty;
    /// <summary>What the script's calls allocated since the last walk: many small calls that keep a little each add up.</summary>
    private long _allocatedSinceWalk;
    private DateTime _lastMemoryCheck = DateTime.MinValue, _lastFlush;
    private long _memoryEstimate;

    /// <param name="clock">Must return UTC: <c>now()</c> in Lua is its Unix time, and the switch-off windows are measured on it.</param>
    /// <param name="callMs">Test hook: if set, replaces the stopwatch reading of how long each Lua call took.</param>
    /// <param name="shared">The arena's budget, shared by all its scripts (ADR 6); null: this script has one of its own.</param>
    /// <param name="script">The script's name ("game" is game.lua, any other scripts/&lt;name&gt;.lua), for its messages.</param>
    public ArenaScript(string arena, IScriptHost host, IScriptDataStore data, Func<DateTime> clock, Func<double>? callMs = null,
        ArenaScriptBudget? shared = null, string script = ScriptRules.DefaultScript)
    {
        _shared = shared ?? new ArenaScriptBudget();
        _script = script;
        _file = ScriptRules.FileOf(script);
        _arena = arena;
        _host = host;
        _data = data;
        _clock = clock;
        _callMs = callMs;
    }

    private readonly Dictionary<string, Action> _testNatives = [];

    /// <summary>Test hook: makes a C# callback callable from the next loaded script as <c>name()</c> (Task 6's host actions don't exist yet).</summary>
    internal void SetNativeForTest(string name, Action callback) => _testNatives[name] = callback;

    public string Arena => _arena;
    public string Name => _script;
    /// <summary>The script's file in the arena's folder: game.lua or scripts/&lt;name&gt;.lua.</summary>
    public string File => _file;
    public ArenaScriptBudget Shared => _shared;

    /// <summary>The message and pay() limits (the arena's, shared): <see cref="ScriptLimits.Public"/> in a public arena (the host sets it before loading).</summary>
    public ScriptLimits Limits { get => _shared.Limits; set => _shared.Limits = value; }
    public bool On => _state != null;
    public string? OffReason => _offReason;
    public event Action<string>? SwitchedOff;
    public IReadOnlyList<string> Log => _log.ToArray();

    public ScriptStats Stats
    {
        get
        {
            var now = _clock();
            var sec = Second(now);
            var ms = _windowSecond == sec || _windowSecond == sec - 1 ? _windowMs : 0;
            return new ScriptStats(ms, _overruns.Count(t => now - t < OverrunSpan), _memoryEstimate, _state?.HandlerCount ?? 0);
        }
    }

    /// <summary>
    /// Loads game.lua. Returns null when it loaded, else the error ("game.lua line N: …"); on error the previous script keeps running,
    /// unless a top level stopped by the budget made the third overrun within a minute (then it is switched off).
    /// </summary>
    public string? Load(string source)
    {
        if (_busy) return $"{_file} can't be loaded while the script is running";
        if (Encoding.UTF8.GetByteCount(source) > MaxSourceBytes) return $"{_file} is over the {MaxSourceBytes / 1024} KB limit";
        if (TooDeep(source) is var deepLine and > 0) return $"{_file} line {deepLine}: nested more than {MaxNesting} levels deep";

        // The new script reads its saved data as it is built, so the running one's changes go to the store first.
        Flush();
        var budget = new ScriptBudget();
        var st = new State(ScriptSandbox.Create(budget), budget)
        {
            PreviousHudIds = _state == null ? null : new(_state.HudIds, StringComparer.Ordinal),
            PendingHud = [],
        };
        InstallGlobals(st);
        var (chunk, parseError) = Parse(st.Script, source, _file);
        if (chunk == null) return parseError;
        _busy = true;
        string? error;
        try { error = Invoke(st, _file, chunk, [], loading: true); }
        finally { _busy = false; }
        if (error != null)
        {
            // A chunk that raised events before failing must not leave them for the old script.
            _queue.Clear();
            _queueDropped = false;
            // What its top level drew was never shown (PendingHud), so the running script's lines and timers are untouched.
            st.Dead = true;
            st.PendingHud = null;
            // A top level stopped by the budget counted as an overrun (Invoke); reloading again and again must not dodge the switch-off.
            if (RecentOverruns(_clock()) >= OverrunsToSwitchOff) TooMuchTime();
            return error;
        }

        if (_state != null)
        {
            // Old lines and timers the new script doesn't own would stay on screen with nobody to end them.
            _state.Dead = true;
            ClearHud(_state, st);
        }
        var pending = st.PendingHud;
        st.PendingHud = null;
        st.PreviousHudIds = null;
        _state = st;
        _offReason = null;
        // _overruns is kept: a reload must not reset the switch-off count within its 60 s window.
        _queue.Clear();
        _queueDropped = false;
        _memoryEstimate = 0;
        _allocatedSinceWalk = Math.Max(0, st.Budget.Allocated) + st.Budget.Lent;
        _memoryDirty = _allocatedSinceWalk > MemoryCheckAfterBytes;
        _lastMemoryCheck = DateTime.MinValue;
        _lastFlush = _clock();
        // Drawn after the old script's HUD was cleared, so an id that changed kind is never left in the other kind's store.
        foreach (var (what, call) in pending) Host(what, call);
        MaybeCheckMemory();
        return null;
    }

    /// <summary>
    /// MoonSharp's parser is recursive, so a deeply nested or long-chained source can overflow the stack, which kills the process
    /// and cannot be caught. The nesting scan (TooDeep) refuses the usual forms; the parse then runs on a thread with a
    /// large stack so that what the scan cannot see (long "not not not", "a^a^a" or "a..a..a" chains, at most 64 KB of them) fits too.
    /// </summary>
    private static (DynValue? Chunk, string? Error) Parse(Script script, string source, string file)
    {
        DynValue? chunk = null;
        string? error = null;
        var thread = new Thread(() =>
        {
            try { chunk = script.LoadString(source, null, file); }
            catch (InterpreterException e) { error = Friendly(e, file); }
            catch (Exception e) { error = $"{file}: could not be read ({e.GetType().Name})"; }
        }, (int)ParseStackBytes) { IsBackground = true };
        try
        {
            thread.Start();
            thread.Join();
        }
        catch (Exception e) when (e is OutOfMemoryException or ThreadStartException or ThreadStateException)
        {
            return (null, $"{file}: could not be read ({e.GetType().Name})");
        }
        return chunk != null ? (chunk, null) : (null, error ?? $"{file}: could not be read");
    }

    /// <summary>The line where ( [ { and the block words function/do/if/repeat first nest deeper than MaxNesting, or 0. Skips strings and comments.</summary>
    private static int TooDeep(string src)
    {
        int depth = 0, line = 1, i = 0;
        var n = src.Length;
        while (i < n)
        {
            var c = src[i];
            if (c == '\n') { line++; i++; continue; }
            if (c is '"' or '\'')
            {
                i++;
                while (i < n && src[i] != c && src[i] != '\n') i += src[i] == '\\' ? 2 : 1;
                i++;
                continue;
            }
            if (c == '-' && i + 1 < n && src[i + 1] == '-')
            {
                i += 2;
                if (i < n && src[i] == '[' && LongBracket(src, i) is { } lvl)
                {
                    i = SkipLong(src, i, lvl, ref line);
                    continue;
                }
                while (i < n && src[i] != '\n') i++;
                continue;
            }
            if (c == '[' && LongBracket(src, i) is { } level)
            {
                i = SkipLong(src, i, level, ref line);
                continue;
            }
            if (c is '(' or '[' or '{') { if (++depth > MaxNesting) return line; i++; continue; }
            if (c is ')' or ']' or '}') { depth = Math.Max(0, depth - 1); i++; continue; }
            if (char.IsAsciiLetter(c) || c == '_')
            {
                var j = i;
                while (j < n && (char.IsAsciiLetterOrDigit(src[j]) || src[j] == '_')) j++;
                var word = src.AsSpan(i, j - i);
                if (word is "function" or "do" or "if" or "repeat") { if (++depth > MaxNesting) return line; }
                else if (word is "end" or "until") depth = Math.Max(0, depth - 1);
                i = j;
                continue;
            }
            i++;
        }
        return 0;
    }

    /// <summary>The level of a long bracket "[==[" starting at i, or null.</summary>
    private static int? LongBracket(string s, int i)
    {
        var j = i + 1;
        while (j < s.Length && s[j] == '=') j++;
        return j < s.Length && s[j] == '[' ? j - i - 1 : null;
    }

    private static int SkipLong(string s, int i, int level, ref int line)
    {
        var close = "]" + new string('=', level) + "]";
        var start = i + level + 2;
        var end = s.IndexOf(close, start, StringComparison.Ordinal);
        var stop = end < 0 ? s.Length : end + close.Length;
        for (var k = i; k < stop; k++) if (s[k] == '\n') line++;
        return stop;
    }

    /// <summary>Raises an event to the script's handlers. While a handler is running it is queued (at most 16) and run after it, never nested.</summary>
    public void Raise(GameEvent e)
    {
        if (_state == null) return;
        if (_busy)
        {
            if (_queue.Count < MaxQueue) _queue.Enqueue(e);
            else if (!_queueDropped)
            {
                _queueDropped = true;
                AddLog($"events dropped: the queue is full ({MaxQueue}); {e.Name} and any more are lost until it empties");
            }
            return;
        }
        _busy = true;
        _chain = 0;
        _yielded = false;
        try
        {
            if (Dispatch(e)) Drain();
            else DropQueue();
        }
        finally { _busy = false; }
        MaybeCheckMemory();
    }

    /// <summary>Runs due after/every timers, flushes saved data every 5 s, and runs a waiting memory check.</summary>
    public void Tick()
    {
        var st = _state;
        if (st == null || _busy) return;
        var now = _clock();
        _busy = true;
        _chain = 0;
        _yielded = false;
        try
        {
            foreach (var t in st.Timers.Where(t => t.Due <= now).OrderBy(t => t.Due).ToList())
            {
                if (_state != st) break;
                if (OutOfTime()) break; // this second's time is already used: the timers stay due for the next Tick
                if (t.Interval == 0) st.Timers.Remove(t);
                else t.Due = now.AddSeconds(t.Interval);
                Invoke(st, t.Interval == 0 ? "after timer" : "every timer", t.Fn, []);
                if (_state != st) break;
                if (OutOfTime())
                {
                    DropQueue();
                    break; // the timers not run yet stay due and go on at the next Tick
                }
                Drain();
                if (_yielded) break;
            }
            if (_state == st && !_yielded) RunHudTimers(st, now);
        }
        finally { _busy = false; }
        if (_state == st && now - _lastFlush >= FlushEvery)
        {
            Flush();
            Evict(st);
            _lastFlush = now;
        }
        MaybeCheckMemory();
    }

    /// <summary>Ends script timers that are due: the host clears the HUD timer, then timer.ended:name is raised.</summary>
    private void RunHudTimers(State st, DateTime now)
    {
        foreach (var t in st.HudTimers.Values.Where(t => t.Running && t.End <= now).OrderBy(t => t.End).ToList())
        {
            if (_state != st) return;
            if (!t.Running || t.End > now) continue; // stopped or started again by an earlier handler
            if (OutOfTime()) return; // not ended yet, so timer.ended isn't lost: it goes at the next Tick
            t.Running = false;
            Host("TimerClear", () => _host.TimerClear(t.Id));
            if (!Dispatch(GameEvent.Of("timer.ended:" + t.Name, ("timer", t.Name))))
            {
                DropQueue();
                return; // the timers not run yet stay due and go on at the next Tick
            }
            Drain();
            if (_yielded) return;
        }
    }

    /// <summary>
    /// Takes a script's text lines and timers off the screen, except where <paramref name="keep"/> uses the same name on the same id
    /// (it redraws that slot as the same kind). An id <paramref name="keep"/> uses for another name or kind is cleared first: the host
    /// keeps texts and timers in separate stores, so a slot that changed kind would otherwise keep the old one for late joiners.
    /// </summary>
    private void ClearHud(State from, State? keep)
    {
        foreach (var (key, id) in from.HudIds)
        {
            if (keep != null && keep.HudIds.TryGetValue(key, out var kept) && kept == id) continue;
            if (key[0] == 'b') Host("TimerClear", () => _host.TimerClear(id));
            else Host("Text", () => _host.Text(id, null, null));
        }
    }

    /// <summary>Flushes saved data, takes the script's timers and text lines off the screen, and drops handlers and timers. Idempotent; later Raise/Tick do nothing.</summary>
    public void Unload()
    {
        if (_state == null) return;
        Flush();
        _state.Dead = true;
        ClearHud(_state, null);
        _state = null;
        _queue.Clear();
        _shared.SetMemory(this, 0);
    }

    public void Dispose() => Unload();

    /// <summary>Another script's call took the arena over its time this second, and this script used the most of it: an overrun here.</summary>
    internal void ChargeOverrun(DateTime now)
    {
        if (_state == null) return;
        AddLog("ran over the arena's script time this second (this script used the most of it)");
        _overruns.Add(now);
        if (RecentOverruns(now) >= OverrunsToSwitchOff) TooMuchTime();
    }

    private int RecentOverruns(DateTime now)
    {
        _overruns.RemoveAll(t => now - t >= OverrunSpan);
        return _overruns.Count;
    }

    /// <summary>Three overruns in a minute: the running script goes off. With none running (a load kept failing), it is still marked off and the host told.</summary>
    private void TooMuchTime()
    {
        const string reason = "used too much time";
        if (_state != null) { SwitchOff(reason); return; }
        AddLog($"switched off: {reason}");
        _offReason = reason;
        try { SwitchedOff?.Invoke(reason); }
        catch (Exception e) { AddLog($"switch-off listener failed ({e.GetType().Name})"); }
    }

    private void SwitchOff(string reason)
    {
        if (_state == null) return;
        AddLog($"switched off: {reason}");
        Unload();
        _offReason = reason;
        try { SwitchedOff?.Invoke(reason); }
        catch (Exception e) { AddLog($"switch-off listener failed ({e.GetType().Name})"); }
    }

    /// <summary>Runs the event's handlers. Returns false when it stopped early (out of time this second, or the script went off).</summary>
    private bool Dispatch(GameEvent e)
    {
        var st = _state;
        if (st == null || !st.Handlers.TryGetValue(e.Name, out var handlers)) return true;
        if (OutOfTime()) return false; // no handler starts once this second's time is used up
        foreach (var h in handlers.ToArray())
        {
            if (_state != st) return false;
            DynValue payload;
            try { payload = Payload(st, e); }
            catch (Exception ex)
            {
                AddLog($"event {e.Name} skipped: {ex.Message}");
                return true;
            }
            Invoke(st, $"on(\"{e.Name}\")", h, [payload]);
            if (_state != st) return false;
            if (OutOfTime()) return false;
        }
        return true;
    }

    private void Drain()
    {
        while (_queue.Count > 0 && _state != null)
        {
            if (++_chain > MaxChained)
            {
                AddLog($"too many chained events: stopped after {MaxChained}");
                _yielded = true;
                break;
            }
            if (!Dispatch(_queue.Dequeue())) break;
        }
        DropQueue();
    }

    private void DropQueue()
    {
        _queue.Clear();
        _queueDropped = false;
    }

    /// <summary>True (and logged once per Raise/Tick) when this second's script time is already over the limit, so the rest of the work waits.</summary>
    private bool OutOfTime()
    {
        if (!_shared.OverThisSecond(Second(_clock()))) return false;
        if (!_yielded) AddLog("ran out of time this second: skipped the rest");
        _yielded = true;
        return true;
    }

    /// <summary>
    /// The one way into Lua: budget, time, errors, overruns and the memory trigger. Logs errors and returns null,
    /// except while loading, when it returns the error and adds an overrun only if the top level was budget-stopped (the owner sees the error directly).
    /// </summary>
    private string? Invoke(State st, string where, DynValue fn, DynValue[] args, bool loading = false)
    {
        string? error = null;
        bool stopped = false, broken = false;
        var start = Stopwatch.GetTimestamp();
        st.Budget.Begin();
        try
        {
            st.Script.Call(fn, args);
        }
        catch (ScriptBudgetException e)
        {
            stopped = true;
            error = $"{where} stopped: {e.Message switch
            {
                "script ran too many steps" => "too many steps",
                "script allocated too much memory" => "allocated too much memory",
                var m => m,
            }}";
        }
        catch (InterpreterException e)
        {
            error = Friendly(e, _file);
        }
        catch (Exception e)
        {
            // Not a script error: MoonSharp itself failed. The state may be damaged, so the script can't go on.
            broken = true;
            error = $"{where} failed inside the script engine ({e.GetType().Name})";
        }
        if (!loading)
        {
            _allocatedSinceWalk += Math.Max(0, st.Budget.Allocated) + st.Budget.Lent;
            if (_allocatedSinceWalk > MemoryCheckAfterBytes) _memoryDirty = true;
        }
        var ms = _callMs?.Invoke() ?? Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        var now = _clock();
        var sec = Second(now);
        if (sec != _windowSecond)
        {
            _windowSecond = sec;
            _windowMs = 0;
        }
        _windowMs += ms;
        // The arena's 20 ms a second is shared: the first time a second goes over, the script that used the most of it is charged
        // (never simply the one that ran last). A call stopped by its own per-call budget is charged to this script.
        var charged = _shared.AddTime(this, ms, sec);
        var overrun = stopped || charged == this;
        if (charged != null && charged != this) charged.ChargeOverrun(now);

        if (loading)
        {
            if (stopped) _overruns.Add(now); // Load decides whether that makes three
            return error;
        }
        if (error != null) AddLog(error);
        if (broken)
        {
            SwitchOff("hit an error in the script engine");
            return null;
        }
        if (overrun)
        {
            _overruns.Add(now);
            if (RecentOverruns(now) >= OverrunsToSwitchOff) TooMuchTime();
        }
        return null;
    }

    private void MaybeCheckMemory()
    {
        var st = _state;
        if (st == null || !_memoryDirty) return;
        var now = _clock();
        if (now - _lastMemoryCheck < MemoryEvery) return;
        _memoryDirty = false;
        _allocatedSinceWalk = 0;
        _lastMemoryCheck = now;
        // Not reachable from globals, so walked as extra roots: handler and timer closures, the saved-data tables
        // (arena data, every loaded pilot's: one over 4 KB can't be saved, so it is never let go) and guests' unsaved tables.
        var roots = st.Handlers.Values.SelectMany(l => l).Concat(st.Timers.Select(t => t.Fn))
            .Concat(st.ArenaData is { } arena ? [arena.Table] : [])
            .Concat(st.People.Values.Select(p => p.Table))
            .Concat(st.Unsaved.Values)
            .ToList();
        _memoryEstimate = ScriptMemory.Estimate(st.Script, roots, stopAfter: MaxKeptBytes);
        if (_memoryEstimate > MaxKeptBytes) SwitchOff("uses too much memory");
        else if (_shared.SetMemory(this, _memoryEstimate) > ArenaScriptBudget.MaxArenaMemory)
        {
            // the script that keeps the most goes off, not the one measured last (a small script must not pay for a big one)
            var biggest = _shared.LargestMemory() ?? this;
            biggest.OverArenaMemory($"the arena's scripts together keep more than {ArenaScriptBudget.MaxArenaMemory >> 20} MB (this script keeps the most)");
        }
    }

    /// <summary>The arena's scripts together keep too much, and this one keeps the most: it goes off (Unload drops its share).</summary>
    internal void OverArenaMemory(string reason) => SwitchOff(reason);

    private void AddLog(string text)
    {
        if (text.Length > MaxLogLine) text = text[..(MaxLogLine - 1)] + "…";
        // Script text reaches the log (log(), error messages); it is shown in game and on the web, so no control characters.
        if (text.Any(char.IsControl)) text = string.Create(text.Length, text, (span, t) =>
        {
            for (var i = 0; i < t.Length; i++) span[i] = char.IsControl(t[i]) ? ' ' : t[i];
        });
        _log.Enqueue($"{_clock():HH:mm:ss} {text}");
        while (_log.Count > MaxLogLines) _log.Dequeue();
    }

    private static long Second(DateTime t) => t.Ticks / TimeSpan.TicksPerSecond;

    [GeneratedRegex(@"^[^:(]*:\((\d+),[^)]*\):\s*")]
    private static partial Regex Location();

    /// <summary>MoonSharp's "game.lua:(5,10-14): text" becomes "game.lua line 5: text" (the script's own file name).</summary>
    private static string Friendly(InterpreterException e, string file)
    {
        var msg = e.DecoratedMessage ?? e.Message;
        var m = Location().Match(msg);
        return m.Success ? $"{file} line {m.Groups[1].Value}: {msg[m.Length..]}" : $"{file}: {msg}";
    }

    // ---- Lua globals: on, every, after, log, now ----

    private void InstallGlobals(State st)
    {
        var g = st.Script.Globals;
        g["on"] = DynValue.NewCallback((_, a) =>
        {
            if (a.Count < 2 || a[0].Type != DataType.String || !IsFunction(a[1]))
                throw new ScriptRuntimeException("on: expects an event name and a function, like on(\"flag.captured\", function(e) ... end)");
            if (st.HandlerCount >= MaxHandlers) throw new ScriptRuntimeException($"on: at most {MaxHandlers} handlers");
            if (!st.Handlers.TryGetValue(a[0].String, out var list)) st.Handlers[a[0].String] = list = [];
            list.Add(a[1]);
            st.HandlerCount++;
            return DynValue.Nil;
        });
        g["every"] = DynValue.NewCallback((_, a) =>
        {
            var sec = TimerArgs(a, "every");
            if (sec < 1) throw new ScriptRuntimeException("every: the interval must be at least 1 second");
            if (st.EveryCount >= MaxEvery) throw new ScriptRuntimeException($"every: at most {MaxEvery} per script");
            st.EveryCount++;
            st.Timers.Add(new Timer(a[1], _clock().AddSeconds(sec), sec));
            return DynValue.Nil;
        });
        g["after"] = DynValue.NewCallback((_, a) =>
        {
            var sec = TimerArgs(a, "after");
            if (st.Timers.Count(t => t.Interval == 0) >= MaxAfter)
                throw new ScriptRuntimeException($"after: at most {MaxAfter} waiting at once");
            st.Timers.Add(new Timer(a[1], _clock().AddSeconds(sec), 0));
            return DynValue.Nil;
        });
        g["log"] = DynValue.NewCallback((_, a) =>
        {
            var sb = new StringBuilder();
            // Copy only what the line can keep: a script may pass 1 MB strings many times.
            for (var i = 0; i < a.Count && sb.Length < MaxLogLine; i++)
            {
                if (i > 0) sb.Append(' ');
                var text = a[i].ToPrintString();
                sb.Append(text, 0, Math.Min(text.Length, MaxLogLine - sb.Length));
            }
            AddLog(sb.ToString());
            return DynValue.Nil;
        });
        InstallApi(st);
        InstallData(st);
        foreach (var (name, cb) in _testNatives)
            g[name] = DynValue.NewCallback((_, _) => { cb(); return DynValue.Nil; });
        g["now"] = DynValue.NewCallback((_, _) =>
            DynValue.NewNumber(new DateTimeOffset(DateTime.SpecifyKind(_clock(), DateTimeKind.Utc)).ToUnixTimeSeconds()));
    }

    private static bool IsFunction(DynValue v) => v.Type is DataType.Function or DataType.ClrFunction;

    private static double TimerArgs(CallbackArguments a, string name)
    {
        if (a.Count < 2 || a[0].Type != DataType.Number || !IsFunction(a[1]))
            throw new ScriptRuntimeException($"{name}: expects seconds and a function, like {name}(5, function() ... end)");
        var sec = a[0].Number;
        if (double.IsNaN(sec) || sec < 0 || sec > MaxTimerSeconds)
            throw new ScriptRuntimeException($"{name}: seconds must be from 0 to {MaxTimerSeconds}");
        return sec;
    }

    // ---- Event payloads: fresh read-only tables ----

    private DynValue Payload(State st, GameEvent e)
    {
        var s = st.Script;
        var data = new Table(s);
        foreach (var (key, value) in e.Fields)
        {
            var v = ToLua(st, value);
            if (v.IsNotNil()) data[key] = v;
        }
        return ReadOnly(s, data);
    }

    private DynValue ToLua(State st, object? value) => value switch
    {
        null => DynValue.Nil,
        string x => DynValue.NewString(x),
        bool x => DynValue.NewBoolean(x),
        short x => DynValue.NewNumber(x),
        int x => DynValue.NewNumber(x),
        long x => DynValue.NewNumber(x),
        double x => DynValue.NewNumber(x),
        ScriptPilot p => Pilot(st, p),
        IReadOnlyList<ScriptPilot> ps => List(st.Script, ps.Select(p => Pilot(st, p))),
        IReadOnlyList<short> ts => List(st.Script, ts.Select(t => DynValue.NewNumber(t))),
        _ => throw new ArgumentException($"event field of type {value.GetType().Name} can't be given to a script"),
    };

    private DynValue Pilot(State st, ScriptPilot p)
    {
        var s = st.Script;
        var t = new Table(s)
        {
            ["id"] = p.Id, ["name"] = p.Name, ["ship"] = p.Ship, ["team"] = (int)p.Team, ["x"] = p.X, ["y"] = p.Y,
            ["bounty"] = p.Bounty, ["flags"] = p.Flags, ["kills"] = p.Kills, ["deaths"] = p.Deaths,
        };
        // pilot.data is resolved on first use: a script that never reads it never touches the store.
        t.MetaTable = new Table(s)
        {
            ["__index"] = DynValue.NewCallback((_, a) =>
                a.Count > 1 && a[1].Type == DataType.String && a[1].String == "data" ? PilotData(st, p) : DynValue.Nil),
        };
        return ReadOnly(s, t);
    }

    private static DynValue List(Script s, IEnumerable<DynValue> items)
    {
        var t = new Table(s);
        var i = 1;
        foreach (var v in items) t[i++] = v;
        return ReadOnly(s, t);
    }

    private static readonly DynValue ReadOnlyError = DynValue.NewCallback((_, _) =>
        throw new ScriptRuntimeException("this table is read-only"));

    /// <summary>
    /// An empty proxy whose metatable reads from data. pairs/ipairs/# go through metamethods that never hand out
    /// the data table itself, and __metatable stops setmetatable from unlocking it.
    /// </summary>
    private static DynValue ReadOnly(Script s, Table data)
    {
        var proxy = DynValue.NewTable(s);
        var next = DynValue.NewCallback((_, a) =>
        {
            var p = data.NextKey(a.Count > 1 ? a[1] : DynValue.Nil);
            return p == null || p.Value.Key.IsNil() ? DynValue.Nil : DynValue.NewTuple(p.Value.Key, p.Value.Value);
        });
        var inext = DynValue.NewCallback((_, a) =>
        {
            var i = (a.Count > 1 && a[1].Type == DataType.Number ? (int)a[1].Number : 0) + 1;
            var v = data.Get(i);
            return v.IsNil() ? DynValue.Nil : DynValue.NewTuple(DynValue.NewNumber(i), v);
        });
        proxy.Table.MetaTable = new Table(s)
        {
            ["__index"] = data,
            ["__newindex"] = ReadOnlyError,
            ["__len"] = DynValue.NewCallback((_, _) => DynValue.NewNumber(data.Length)),
            ["__pairs"] = DynValue.NewCallback((_, _) => DynValue.NewTuple(next, proxy, DynValue.Nil)),
            ["__ipairs"] = DynValue.NewCallback((_, _) => DynValue.NewTuple(inext, proxy, DynValue.NewNumber(0))),
            ["__metatable"] = "read-only",
        };
        return proxy;
    }
}
