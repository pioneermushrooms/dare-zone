using MoonSharp.Interpreter;
using MoonSharp.Interpreter.Debugging;

namespace Dare.Arenas.Core.Scripting;

/// <summary>Thrown when a script runs out of budget. Not a ScriptRuntimeException, so pcall cannot catch it.</summary>
public sealed class ScriptBudgetException(string reason) : Exception(reason);

/// <summary>
/// Per-call instruction and allocation budget. Attached as MoonSharp's debugger: IsPauseRequested runs on every
/// VM instruction, so counting there stops every loop, including ones inside callbacks. Call Begin() before each entry.
/// </summary>
public sealed class ScriptBudget(long maxSteps = 100_000, long maxAllocBytes = 8L << 20) : IDebugger
{
    private long _maxSteps = maxSteps, _maxAlloc = maxAllocBytes;
    private long _allocStart;
    private bool _tooDeep;

    public long Steps { get; private set; }
    public long Allocated => GC.GetAllocatedBytesForCurrentThread() - _allocStart;

    /// <summary>Bytes the Lua code allocated inside Extend stretches since Begin (store and serializer work excluded). Not part of Allocated.</summary>
    public long Lent { get; private set; }

    public void Begin()
    {
        Steps = 0;
        Lent = 0;
        _tooDeep = false;
        _allocStart = GC.GetAllocatedBytesForCurrentThread();
    }

    /// <summary>
    /// Inside a Lua call, gives a nested stretch its own limits (for_each_pilot_data runs a callback per saved pilot).
    /// The stretch's steps and allocations are not charged to the surrounding call; both limits are restored on dispose.
    /// </summary>
    public IDisposable Extend(long steps, long allocBytes)
    {
        var saved = (Steps, _allocStart, _maxSteps, _maxAlloc);
        Steps = 0;
        _allocStart = GC.GetAllocatedBytesForCurrentThread();
        var inner = _allocStart;
        (_maxSteps, _maxAlloc) = (steps, allocBytes);
        return new Restore(() =>
        {
            var used = GC.GetAllocatedBytesForCurrentThread() - inner;
            Lent += Math.Max(0, Allocated);
            (Steps, _allocStart, _maxSteps, _maxAlloc) = (saved.Steps, saved.Item2 + used, saved.Item3, saved.Item4);
        });
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>Runs C# work (a store read) without charging what it allocates to the allocation limit.</summary>
    public T Uncharged<T>(Func<T> work)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        try { return work(); }
        finally { _allocStart += GC.GetAllocatedBytesForCurrentThread() - before; }
    }

    public void CheckAlloc()
    {
        if (Allocated > _maxAlloc) throw new ScriptBudgetException("script allocated too much memory");
    }

    public bool IsPauseRequested()
    {
        if (++Steps > _maxSteps) throw new ScriptBudgetException("script ran too many steps");
        CheckAlloc();
        // Lua code that re-enters the CLR (sort comparators, pcall, gsub callbacks, metamethods) nests real stack frames;
        // an overflow cannot be caught, so stop while there is still room.
        // Sticky: a host callback such as table.sort may swallow one exception and carry on, so every later instruction throws again.
        if (_tooDeep || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            _tooDeep = true;
            throw new ScriptBudgetException("script nested too deeply");
        }
        return false;
    }

    public DebuggerAction GetAction(int ip, SourceRef sourceref) => new() { Action = DebuggerAction.ActionType.Run };
    public DebuggerCaps GetDebuggerCaps() => DebuggerCaps.CanDebugSourceCode;
    public void SetDebugService(DebugService debugService) { }
    public void SetSourceCode(SourceCode sourceCode) { }
    public void SetByteCode(string[] byteCode) { }
    public bool SignalRuntimeException(ScriptRuntimeException ex) => false;
    public void Update(WatchType watchType, IEnumerable<WatchItem> items) { }
    public List<DynamicExpression> GetWatchItems() => [];
    public void RefreshBreakpoints(IEnumerable<SourceRef> refs) { }
    public bool EvaluateExpressions(List<DynamicExpression> dynExprs) => false;
    public void SignalExecutionEnded() { }
}
