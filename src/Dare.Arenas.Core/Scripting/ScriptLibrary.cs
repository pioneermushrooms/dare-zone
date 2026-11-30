using System.Text;
using System.Text.RegularExpressions;
using MoonSharp.Interpreter;

namespace Dare.Arenas.Core.Scripting;

/// <summary>
/// Size-checked replacements for the string and table functions that can build huge results in one call,
/// and length caps on the pattern functions (Lua patterns backtrack, so a long pattern on a long subject is slow).
/// </summary>
internal static class ScriptLibrary
{
    public const int MaxString = 1 << 20, MaxPatternSubject = 2048, MaxPattern = 32;

    public static void Install(Script s, ScriptBudget b)
    {
        var str = s.Globals.Get("string").Table;
        var tbl = s.Globals.Get("table").Table;

        str["rep"] = DynValue.NewCallback((ctx, a) =>
        {
            var x = a.AsType(0, "rep", DataType.String).String;
            var nv = a.AsType(1, "rep", DataType.Number).Number;
            var n = double.IsNaN(nv) || nv < 1 ? 0L : (long)Math.Min(int.MaxValue, nv);
            var sep = a.Count > 2 && a[2].Type == DataType.String ? a[2].String : "";
            if (n == 0 || x.Length + sep.Length == 0) return DynValue.NewString("");
            if ((long)x.Length * n + (long)sep.Length * (n - 1) > MaxString)
                throw new ScriptRuntimeException($"string.rep: result over {MaxString} characters");
            var sb = new StringBuilder(checked((int)((long)x.Length * n + (long)sep.Length * (n - 1))));
            for (long i = 0; i < n; i++)
            {
                if (i > 0) sb.Append(sep);
                sb.Append(x);
            }
            return DynValue.NewString(sb.ToString());
        });

        var concat = tbl.Get("concat");
        tbl["concat"] = DynValue.NewCallback((ctx, a) =>
        {
            var t = a.AsType(0, "concat", DataType.Table).Table;
            long sep = a.Count > 1 && a[1].Type == DataType.String ? a[1].String.Length : 0, total = 0;
            long i = a.Count > 2 && a[2].Type == DataType.Number ? (long)a[2].Number : 1;
            long j = a.Count > 3 && a[3].Type == DataType.Number ? (long)a[3].Number : t.Length;
            for (var k = i; k <= j; k++)
            {
                var v = t.Get((int)k);
                total += (v.Type == DataType.String ? v.String.Length : 24) + sep;
                if (total > MaxString) throw new ScriptRuntimeException($"table.concat: result over {MaxString} characters");
            }
            return ctx.GetScript().Call(concat, a.GetArray());
        });

        var format = str.Get("format");
        str["format"] = DynValue.NewCallback((ctx, a) =>
        {
            long total = 0;
            for (var k = 0; k < a.Count; k++) total += a[k].Type == DataType.String ? a[k].String.Length : 32;
            if (total > MaxString) throw new ScriptRuntimeException($"string.format: result over {MaxString} characters");
            return ctx.GetScript().Call(format, a.GetArray());
        });

        // Keep the unwrapped find: gsub is rebuilt on it so every match is a step we can size- and allocation-check.
        var find = str.Get("find");
        foreach (var name in new[] { "find", "match", "gmatch" })
        {
            var orig = str.Get(name);
            str[name] = DynValue.NewCallback((ctx, a) =>
            {
                var plain = name == "find" && a.Count > 3 && a[3].CastToBool();
                if (!plain) CapPattern(name, a);
                return ctx.GetScript().Call(orig, a.GetArray());
            });
        }

        str["gsub"] = DynValue.NewCallback((ctx, a) =>
        {
            CapPattern("gsub", a);
            var sc = ctx.GetScript();
            var subj = a.AsType(0, "gsub", DataType.String).String;
            var pat = a.AsType(1, "gsub", DataType.String).String;
            var repl = a[2];
            if (repl.Type == DataType.Number) repl = DynValue.NewString(repl.CastToString());
            var max = a.Count > 3 && a[3].Type == DataType.Number ? (int)Math.Min(int.MaxValue, a[3].Number) : int.MaxValue;
            if (pat.StartsWith('^')) max = Math.Min(max, 1);
            var sb = new StringBuilder();
            int pos = 1, n = 0;
            while (n < max && pos <= subj.Length + 1)
            {
                var r = sc.Call(find, subj, pat, pos);
                if (r.IsNil()) break;
                var t = r.Tuple;
                int st = (int)t[0].Number, en = (int)t[1].Number;
                var whole = subj.Substring(st - 1, en - st + 1);
                var caps = t.Length > 2 ? t.Skip(2).ToArray() : [DynValue.NewString(whole)];
                sb.Append(subj, pos - 1, st - pos);
                if (repl.Type == DataType.String)
                {
                    // expand into the shared builder, checking the cap as we go
                    var rs = repl.String;
                    for (var k = 0; k < rs.Length; k++)
                    {
                        if (rs[k] != '%') { sb.Append(rs[k]); }
                        else
                        {
                            if (++k >= rs.Length) throw new ScriptRuntimeException("invalid use of '%' in replacement string");
                            var c = rs[k];
                            if (c == '%') sb.Append('%');
                            else if (c == '0') sb.Append(whole);
                            else if (c >= '1' && c <= '9' && c - '0' <= caps.Length) sb.Append(caps[c - '1'].CastToString() ?? "");
                            else throw new ScriptRuntimeException("invalid use of '%' in replacement string");
                        }
                        if (sb.Length > MaxString) throw new ScriptRuntimeException($"string.gsub: result over {MaxString} characters");
                    }
                }
                else
                {
                    var rep = repl.Type switch
                    {
                        DataType.Table => repl.Table.Get(caps[0]),
                        DataType.Function or DataType.ClrFunction => sc.Call(repl, caps).ToScalar(),
                        _ => throw new ScriptRuntimeException("bad argument #3 to 'gsub' (string/function/table expected)"),
                    };
                    if (rep.Type is DataType.Void or DataType.Nil || (rep.Type == DataType.Boolean && !rep.Boolean)) sb.Append(whole);
                    else if (rep.Type is DataType.String or DataType.Number) sb.Append(rep.CastToString());
                    else throw new ScriptRuntimeException($"invalid replacement value (a {rep.Type.ToLuaTypeString()})");
                }
                n++;
                if (sb.Length > MaxString) throw new ScriptRuntimeException($"string.gsub: result over {MaxString} characters");
                b.CheckAlloc();
                if (en >= st) pos = en + 1;
                else
                {
                    // empty match at st: copy the character it sits before and move on
                    if (st <= subj.Length) sb.Append(subj[st - 1]);
                    pos = st + 1;
                }
            }
            if (pos <= subj.Length) sb.Append(subj, pos - 1, subj.Length - pos + 1);
            return DynValue.NewTuple(DynValue.NewString(sb.ToString()), DynValue.NewNumber(n));
        });
    }

    private static void CapPattern(string fn, CallbackArguments a)
    {
        if (a.Count < 2) return; // let the original report the bad arguments
        var subject = a[0].CastToString();
        var pattern = a[1].CastToString();
        if ((subject?.Length ?? 0) > MaxPatternSubject || (pattern?.Length ?? 0) > MaxPattern)
            throw new ScriptRuntimeException($"{fn}: pattern or text too long");
    }
}
