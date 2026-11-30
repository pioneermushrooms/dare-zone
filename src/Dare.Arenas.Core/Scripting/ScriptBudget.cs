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
    private long _allocStart;

    public long Steps { get; private set; }
    public long Allocated => GC.GetAllocatedBytesForCurrentThread() - _allocStart;

    public void Begin()
    {
        Steps = 0;
        _allocStart = GC.GetAllocatedBytesForCurrentThread();
    }

    public void CheckAlloc()
    {
        if (Allocated > maxAllocBytes) throw new ScriptBudgetException("script allocated too much memory");
    }

    public bool IsPauseRequested()
    {
        if (++Steps > maxSteps) throw new ScriptBudgetException("script ran too many steps");
        CheckAlloc();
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
