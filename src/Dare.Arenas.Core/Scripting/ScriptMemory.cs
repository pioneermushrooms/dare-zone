using MoonSharp.Interpreter;

namespace Dare.Arenas.Core.Scripting;

/// <summary>Estimates the memory a script keeps alive: globals, tables, strings, and data hidden in closure upvalues.</summary>
public static class ScriptMemory
{
    /// <summary>Multiplier from the walk's rough byte count to real bytes (measured in the S0 spike).</summary>
    public const int Calibration = 4;

    public static long Estimate(Script s, IEnumerable<DynValue>? extraRoots = null)
    {
        // Explicit stack and a seen set keep the walk linear: each object is visited once, no recursion.
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<DynValue>();
        stack.Push(DynValue.NewTable(s.Globals));
        if (extraRoots != null)
            foreach (var r in extraRoots) if (r != null) stack.Push(r);
        long bytes = 0;
        while (stack.Count > 0)
        {
            var v = stack.Pop();
            switch (v.Type)
            {
                case DataType.String:
                    if (seen.Add(v.String)) bytes += 24 + 2L * v.String.Length;
                    break;
                case DataType.Table:
                    if (!seen.Add(v.Table)) break;
                    bytes += 64;
                    foreach (var kv in v.Table.Pairs) { bytes += 48; stack.Push(kv.Key); stack.Push(kv.Value); }
                    if (v.Table.MetaTable is { } mt) stack.Push(DynValue.NewTable(mt));
                    break;
                case DataType.Function:
                    if (!seen.Add(v.Function)) break;
                    bytes += 64;
                    for (int i = 0; i < v.Function.GetUpvaluesCount(); i++) stack.Push(v.Function.GetUpvalue(i));
                    break;
            }
        }
        return bytes * Calibration;
    }
}
