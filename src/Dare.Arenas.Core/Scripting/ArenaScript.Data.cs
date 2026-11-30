using System.Text.RegularExpressions;
using MoonSharp.Interpreter;

namespace Dare.Arenas.Core.Scripting;

/// <summary>
/// Saved data: arena.data, pilot.data, top() and for_each_pilot_data(). The store (SQLite) is C# work outside the Lua budget,
/// so it is bounded here instead: the 64 KB / 4 KB caps, at most 10 top() calls a second, and for_each_pilot_data once an hour.
/// A store error never reaches the script's caller: it is logged and the script goes on with what it has.
/// </summary>
public sealed partial class ArenaScript
{
    public const long ForEachSteps = 1_000_000, ForEachAllocBytes = 64L << 20;
    public const int MaxForEachPilots = 2000, MaxTopPerSecond = 10;
    private static readonly TimeSpan ForEachEvery = TimeSpan.FromHours(1);

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,31}$")]
    private static partial Regex KeyName();

    /// <summary>One saved row loaded into a Lua table. Refused = the load failed: the table is empty and is never saved over the real row.</summary>
    private sealed class SavedData(long? person, string? name, DynValue table, int cap)
    {
        public long? Person { get; } = person;
        public string? Name { get; set; } = name;
        public DynValue Table { get; } = table;
        public int Cap { get; } = cap;
        public string? LastJson { get; set; }
        public string? LastName { get; set; }
        public bool HasRow { get; set; }
        public bool Refused { get; set; }
        public string? LastError { get; set; }
        public string What => Person == null ? "arena data" : $"data for {Name}";
    }

    private DateTime? _lastForEach;
    private long _topSecond = long.MinValue;
    private int _topCount;

    private static string Brief(Exception e) => e.GetType().Name;

    /// <summary>Loads one row. Never throws: a store error gives an empty table that is never saved, and one log line.</summary>
    private SavedData LoadSaved(State st, long? person, string? name)
    {
        var s = new SavedData(person, name, DynValue.Nil, person == null ? ScriptValues.MaxArenaBytes : ScriptValues.MaxPilotBytes);
        string? json = null;
        var refused = false;
        try { json = _data.Load(_arena, person); }
        catch (Exception e)
        {
            refused = true;
            AddLog($"couldn't load {s.What}: store error ({Brief(e)}); it starts empty and won't be saved");
        }
        var value = ScriptValues.FromJson(st.Script, json);
        if (value.Type != DataType.Table) value = DynValue.NewTable(st.Script);
        var saved = new SavedData(person, name, value, s.Cap) { Refused = refused, HasRow = json != null };
        // What a table that was just read would save as: unchanged data is then not written back (and unreadable JSON is not "repaired" unasked).
        saved.LastJson = ScriptValues.TryToJson(value, int.MaxValue, out var again, out _) ? again : json;
        saved.LastName = name;
        return saved;
    }

    private DynValue PilotData(State st, ScriptPilot p)
    {
        if (p.PersonId is { } person)
        {
            if (!st.People.TryGetValue(person, out var s)) st.People[person] = s = LoadSaved(st, person, p.Name);
            s.Name = p.Name;
            return s.Table;
        }
        if (!st.Unsaved.TryGetValue(p.Id, out var t)) st.Unsaved[p.Id] = t = DynValue.NewTable(st.Script);
        return t;
    }

    private void InstallData(State st)
    {
        st.ArenaData = LoadSaved(st, null, null);
        st.Script.Globals["arena"] = ReadOnly(st.Script, new Table(st.Script) { ["data"] = st.ArenaData.Table });

        st.Script.Globals["top"] = Fn(a =>
        {
            if (a.Count < 2 || a[0].Type != DataType.String) throw new ScriptRuntimeException("top: expects a key and a count, like top(\"wins\", 10)");
            if (!KeyName().IsMatch(a[0].String)) throw new ScriptRuntimeException("top: the key must be a plain name (letters, digits, underscore; at most 32)");
            var key = a[0].String;
            var n = (int)Whole(a, 1, "top", "n", 1, 50);
            if (st.Dead) return DynValue.NewTable(st.Script);
            var sec = Second(_clock());
            if (sec != _topSecond) (_topSecond, _topCount) = (sec, 0);
            if (++_topCount > MaxTopPerSecond) throw new ScriptRuntimeException($"top: at most {MaxTopPerSecond} a second");
            FlushState(st); // so the ladder includes what happened this session
            var rows = Host<IReadOnlyList<(string Name, double Value)>?>("Top", () => _data.Top(_arena, key, n), null) ?? [];
            return List(st.Script, rows.Take(n).Select(r =>
                ReadOnly(st.Script, new Table(st.Script) { ["name"] = r.Name, ["value"] = r.Value })));
        });

        st.Script.Globals["for_each_pilot_data"] = Fn(a =>
        {
            if (a.Count < 1 || !IsFunction(a[0])) throw new ScriptRuntimeException("for_each_pilot_data: expects a function, like for_each_pilot_data(function(data, name) data.wins = 0 end)");
            if (!st.Dead) ForEachPilotData(st, a[0]);
            return DynValue.Nil;
        });
    }

    /// <summary>
    /// Runs fn(data, name) for every saved person (not just those present), then saves them. The loop has its own budget
    /// (1,000,000 steps, 64 MB) lent to it through ScriptBudget.Extend, so the surrounding handler's 100,000 is not used up and
    /// not widened for the rest of the call. If fn errors or runs out of budget, nothing is saved for people who weren't loaded
    /// already (present pilots' tables are the live ones and are saved by the normal flush).
    /// </summary>
    private void ForEachPilotData(State st, DynValue fn)
    {
        var now = _clock();
        if (_lastForEach is { } last && now - last < ForEachEvery)
            throw new ScriptRuntimeException("for_each_pilot_data: once an hour only");
        _lastForEach = now;

        IReadOnlyList<long> persons;
        try { persons = _data.Persons(_arena); }
        catch (Exception e)
        {
            AddLog($"for_each_pilot_data: couldn't list the saved pilots: store error ({Brief(e)})");
            return;
        }
        if (persons.Count > MaxForEachPilots)
            throw new ScriptRuntimeException($"for_each_pilot_data: more than {MaxForEachPilots} saved pilots");

        var done = new List<SavedData>();
        var skipped = 0;
        using (st.Budget.Extend(ForEachSteps, ForEachAllocBytes))
        {
            foreach (var person in persons)
            {
                if (!st.People.TryGetValue(person, out var s))
                {
                    string? name = null;
                    try { name = _data.PersonName(_arena, person); }
                    catch (Exception) { /* the name is only a label */ }
                    s = LoadSaved(st, person, name);
                }
                if (s.Refused) { skipped++; continue; }
                st.Script.Call(fn, s.Table, DynValue.NewString(s.Name ?? ""));
                if (st.Dead) return;
                done.Add(s);
            }
        }
        if (skipped > 0) AddLog($"for_each_pilot_data: skipped {skipped} pilots whose data couldn't be loaded");
        foreach (var s in done) SaveOne(s);
    }

    /// <summary>Saves changed saved data now: arena data and every loaded pilot. No-op without a script. Never throws.</summary>
    private void Flush()
    {
        if (_state != null) FlushState(_state);
    }

    private void FlushState(State st)
    {
        if (st.ArenaData != null) SaveOne(st.ArenaData);
        foreach (var s in st.People.Values) SaveOne(s);
    }

    /// <summary>
    /// Writes one row if its JSON (or its pilot name) changed since it was loaded or last saved. A value that can't be saved
    /// (function, over the cap, ...) logs "couldn't save …" once and leaves the last saved row alone; a store error does the same and is retried.
    /// </summary>
    private void SaveOne(SavedData s)
    {
        if (s.Refused) return;
        try
        {
            if (!ScriptValues.TryToJson(s.Table, s.Cap, out var json, out var error))
            {
                Fail(s, error);
                return;
            }
            if (json == s.LastJson && (s.Person == null || !s.HasRow || s.Name == s.LastName)) { s.LastError = null; return; }
            try { _data.Save(_arena, s.Person, s.Name, json); }
            catch (Exception e)
            {
                Fail(s, $"store error ({Brief(e)}), will try again");
                return;
            }
            s.LastJson = json;
            s.LastName = s.Name;
            s.HasRow = true;
            s.LastError = null;
        }
        catch (Exception e)
        {
            Fail(s, $"unexpected error ({Brief(e)})");
        }
    }

    /// <summary>One log line per problem, not one per flush.</summary>
    private void Fail(SavedData s, string error)
    {
        if (s.LastError == error) return;
        s.LastError = error;
        AddLog($"couldn't save {s.What}: {error}");
    }
}
