using System.Buffers;
using System.Globalization;
using System.Text.Json;
using MoonSharp.Interpreter;

namespace Dare.Arenas.Core.Scripting;

/// <summary>Converts between Lua values and the JSON kept in saved data: numbers, strings, booleans and nested tables.</summary>
public static class ScriptValues
{
    public const int MaxArenaBytes = 64 * 1024, MaxPilotBytes = 4 * 1024;
    /// <summary>The per-arena caps over all of an arena's scripts (ADR 6): arena data together, and one pilot's data together.</summary>
    public const int MaxArenaTotalBytes = 256 * 1024, MaxPilotTotalBytes = 16 * 1024;
    private const int MaxDepth = 32;

    private sealed class Fail(string message) : Exception(message);

    public static bool TryToJson(DynValue v, int maxBytes, out string json, out string error)
    {
        json = "";
        error = "";
        try
        {
            var buf = new ArrayBufferWriter<byte>();
            using (var w = new Utf8JsonWriter(buf))
                Write(w, v, new HashSet<Table>(ReferenceEqualityComparer.Instance), 0, maxBytes);
            if (buf.WrittenCount > maxBytes)
            {
                error = TooBig(maxBytes);
                return false;
            }
            json = System.Text.Encoding.UTF8.GetString(buf.WrittenSpan);
            return true;
        }
        catch (Fail f)
        {
            error = f.Message;
            return false;
        }
    }

    private static string TooBig(int maxBytes) => $"saved data is over the {maxBytes / 1024} KB limit";

    // The limit is checked as the JSON grows, so a table far over the cap is refused early instead of being written out whole.
    private static void Write(Utf8JsonWriter w, DynValue v, HashSet<Table> path, int depth, int max)
    {
        if (w.BytesCommitted + w.BytesPending > max) throw new Fail(TooBig(max));
        switch (v.Type)
        {
            case DataType.Boolean: w.WriteBooleanValue(v.Boolean); return;
            case DataType.String: w.WriteStringValue(v.String); return;
            case DataType.Number:
                var d = v.Number;
                if (double.IsNaN(d) || double.IsInfinity(d)) throw new Fail("a number in saved data is not a real number (NaN or infinity)");
                if (d == Math.Floor(d) && Math.Abs(d) < 1e15) w.WriteNumberValue((long)d);
                else w.WriteNumberValue(d);
                return;
            case DataType.Table: WriteTable(w, v.Table, path, depth, max); return;
            case DataType.Function or DataType.ClrFunction or DataType.Thread or DataType.UserData:
                throw new Fail("saved data can't hold a function");
            default:
                throw new Fail($"saved data can't hold a {v.Type.ToString().ToLowerInvariant()} value");
        }
    }

    private static void WriteTable(Utf8JsonWriter w, Table t, HashSet<Table> path, int depth, int max)
    {
        if (depth >= MaxDepth) throw new Fail("saved data is nested too deeply");
        if (!path.Add(t)) throw new Fail("saved data contains a loop (a table that holds itself)");
        var nums = new List<(double K, DynValue V)>();
        var strs = new List<(string K, DynValue V)>();
        foreach (var p in t.Pairs)
        {
            if (p.Key.Type == DataType.Number) nums.Add((p.Key.Number, p.Value));
            else if (p.Key.Type == DataType.String) strs.Add((p.Key.String, p.Value));
            else throw new Fail("saved data keys must be numbers or strings");
        }
        if (nums.Count > 0 && strs.Count > 0) throw new Fail("a table with mixed list items and named keys can't be saved");
        if (nums.Count > 0)
        {
            nums.Sort((a, b) => a.K.CompareTo(b.K));
            for (var i = 0; i < nums.Count; i++)
                if (nums[i].K != i + 1) throw new Fail("a list in saved data must be numbered 1..n with no gaps (mixed or sparse keys)");
            w.WriteStartArray();
            foreach (var (_, val) in nums) Write(w, val, path, depth + 1, max);
            w.WriteEndArray();
        }
        else
        {
            strs.Sort((a, b) => string.CompareOrdinal(a.K, b.K));
            w.WriteStartObject();
            foreach (var (k, val) in strs)
            {
                w.WritePropertyName(k);
                Write(w, val, path, depth + 1, max);
            }
            w.WriteEndObject();
        }
        path.Remove(t);
    }

    /// <summary>The Lua value for saved JSON; nothing saved (or unreadable JSON) gives an empty table.</summary>
    public static DynValue FromJson(Script s, string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return DynValue.NewTable(s);
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Read(s, doc.RootElement);
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            return DynValue.NewTable(s);
        }
    }

    private static DynValue Read(Script s, JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.True: return DynValue.True;
            case JsonValueKind.False: return DynValue.False;
            case JsonValueKind.String: return DynValue.NewString(e.GetString());
            case JsonValueKind.Number: return DynValue.NewNumber(e.GetDouble());
            case JsonValueKind.Array:
                var arr = new Table(s);
                var i = 1;
                foreach (var x in e.EnumerateArray()) arr.Set(i++, Read(s, x));
                return DynValue.NewTable(arr);
            case JsonValueKind.Object:
                var obj = new Table(s);
                foreach (var p in e.EnumerateObject()) obj.Set(p.Name, Read(s, p.Value));
                return DynValue.NewTable(obj);
            default: return DynValue.Nil;
        }
    }
}
