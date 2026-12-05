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
    public const int MaxTopPerSecond = 10;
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
        /// <summary>True when the store holds exactly what the table holds (as of the last flush).</summary>
        public bool Clean { get; set; }
        public string? LastError { get; set; }
        public string What => Person == null ? "arena data" : $"data for {Name}";
    }

    private DateTime? _lastForEach;
    private bool _inForEach;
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
        var saved = new SavedData(person, name, value, s.Cap) { Refused = refused, HasRow = json != null, Clean = !refused };
        // What a table that was just read would save as: unchanged data is then not written back (and unreadable JSON is not "repaired" unasked).
        saved.LastJson = ScriptValues.TryToJson(value, int.MaxValue, out var again, out _) ? again : json;
        saved.LastName = name;
        return saved;
    }

    private DynValue PilotData(State st, ScriptPilot p)
    {
        if (st.Dead) return DynValue.NewTable(st.Script);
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
        st.ArenaRoot = new Table(st.Script) { ["data"] = st.ArenaData.Table };
        st.Script.Globals["arena"] = ReadOnly(st.Script, st.ArenaRoot);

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
            st.Budget.Uncharged(() => { FlushState(st); return 0; }); // so the ladder includes what happened this session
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
    /// Runs fn(data, name) for every saved person (not just those present), then saves them all in one transaction. The loop has
    /// its own budget (1,000,000 steps, 64 MB of Lua allocation; store reads are not charged) lent through ScriptBudget.Extend, so
    /// the surrounding handler's 100,000 is not used up and not widened. If fn errors or runs out of budget, the people it had finished
    /// are saved and the one it stopped in is not (a present pilot's live table keeps its partial change and flushes normally). The once-an-hour stamp is set when the
    /// call completes or is stopped by the budget, not by a Lua error or a failed Persons list.
    /// </summary>
    private void ForEachPilotData(State st, DynValue fn)
    {
        var now = _clock();
        if (_inForEach || (_lastForEach is { } last && now - last < ForEachEvery))
            throw new ScriptRuntimeException("for_each_pilot_data: once an hour only");

        IReadOnlyList<(long Person, string? Name)> people;
        try { people = _data.People(_arena); }
        catch (Exception e)
        {
            AddLog($"for_each_pilot_data: couldn't list the saved pilots: store error ({Brief(e)})");
            return;
        }

        var rows = new List<(SavedData? Live, long? Person, string? Name, string Json)>();
        var skipped = 0;
        _othersKeep = null;
        _inForEach = true;
        try
        {
            using (st.Budget.Extend(ForEachSteps, ForEachAllocBytes))
            {
                foreach (var (person, savedName) in people)
                {
                    var live = st.People.TryGetValue(person, out var cached);
                    var s = live ? cached! : st.Budget.Uncharged(() => LoadSaved(st, person, savedName));
                    if (s.Refused) { skipped++; continue; }
                    st.Script.Call(fn, s.Table, DynValue.NewString(s.Name ?? ""));
                    if (st.Dead) return;
                    // Serialized now so a person who wasn't loaded before can be let go (only the JSON is kept).
                    // Store and serializer work is C#, not script: not charged to the script's allocation limit.
                    var (ok, json) = st.Budget.Uncharged(() => (Prepare(s, out var j), j));
                    if (ok && json != null) rows.Add((live ? s : null, person, s.Name, json));
                }
            }
            _lastForEach = now;
        }
        catch (ScriptBudgetException)
        {
            _lastForEach = now;
            throw;
        }
        finally
        {
            _inForEach = false;
            // Also when fn failed or ran out of budget: the people it finished are saved, the one it stopped in is not.
            if (skipped > 0) AddLog($"for_each_pilot_data: skipped {skipped} pilots whose data couldn't be loaded");
            st.Budget.Uncharged(() => { Write(rows); return 0; }); // store work, not script work
            // A pilot done from the store may have been loaded again by fn afterwards (players(), pilot_named), from the row
            // as it was before the reset: drop that copy, or its next save would put the old values back. It reloads on next touch.
            foreach (var (live, person, _, _) in rows)
                if (live == null && person is { } p) st.People.Remove(p);
        }
    }

    /// <summary>Saves changed saved data now: arena data and every loaded pilot. No-op without a script. Never throws.</summary>
    private void Flush()
    {
        if (_state != null) FlushState(_state);
    }

    /// <summary>Whether the arena's other scripts keep any data (the per-arena caps), asked once per flush; null: not asked yet.</summary>
    private bool? _othersKeep;

    private void FlushState(State st)
    {
        _othersKeep = null;
        var rows = new List<(SavedData? Live, long? Person, string? Name, string Json)>();
        foreach (var s in st.People.Values.Prepend(st.ArenaData!))
            if (s != null && Prepare(s, out var json) && json != null) rows.Add((s, s.Person, s.Name, json));
        Write(rows);
    }

    /// <summary>After a flush: forget clean stores of people no longer in the arena (they reload on next touch), and guests' unsaved tables.</summary>
    private void Evict(State st)
    {
        if (st.People.Count == 0 && st.Unsaved.Count == 0) return;
        var players = Host<IReadOnlyList<ScriptPilot>?>("Players", () => _host.Players(), null);
        if (players == null) return;
        var persons = players.Where(p => p.PersonId != null).Select(p => p.PersonId!.Value).ToHashSet();
        var ids = players.Select(p => p.Id).ToHashSet();
        foreach (var k in st.People.Where(kv => !persons.Contains(kv.Key) && (kv.Value.Clean || kv.Value.Refused)).Select(kv => kv.Key).ToList())
            st.People.Remove(k);
        foreach (var k in st.Unsaved.Keys.Where(k => !ids.Contains(k)).ToList()) st.Unsaved.Remove(k);
    }

    /// <summary>
    /// For a wipe of the arena's saved data: forgets every loaded table WITHOUT saving it (or the wiped rows would come back),
    /// and loads arena.data again from the store. Pilot data reloads on the next touch. Call after the store's wipe, on the main loop.
    /// </summary>
    public void DiscardSavedData()
    {
        var st = _state;
        if (st == null) return;
        st.People.Clear();
        st.Unsaved.Clear();
        st.ArenaData = LoadSaved(st, null, null);
        st.ArenaRoot!["data"] = st.ArenaData.Table;
    }

    /// <summary>
    /// Decides whether a row needs writing: its JSON (or, for a pilot with a row, its name) changed since it was loaded or last saved.
    /// Returns false when it can't be saved (function, over the cap, ...): logs "couldn't save …" once and leaves the last saved row alone.
    /// <paramref name="json"/> is null when there is nothing to write.
    /// </summary>
    private bool Prepare(SavedData s, out string? json)
    {
        json = null;
        if (s.Refused) return false;
        try
        {
            if (!ScriptValues.TryToJson(s.Table, s.Cap, out var j, out var error))
            {
                s.Clean = false;
                Fail(s, error);
                return false;
            }
            if (j == s.LastJson && (s.Person == null || !s.HasRow || s.Name == s.LastName))
            {
                s.Clean = true;
                s.LastError = null;
                return true;
            }
            // the arena's other scripts count too: 256 KB of arena data and 16 KB per pilot over all of them (ADR 6)
            // Asked once per flush whether any other script keeps data here; with none (one script) the check is skipped.
            var total = s.Person == null ? ScriptValues.MaxArenaTotalBytes : ScriptValues.MaxPilotTotalBytes;
            _othersKeep ??= _data.HasOtherScripts(_arena);
            var others = _othersKeep == true ? _data.OtherScriptsBytes(_arena, s.Person) : 0;
            if (others > 0 && others + System.Text.Encoding.UTF8.GetByteCount(j) > total)
            {
                s.Clean = false;
                Fail(s, $"the arena's scripts together would keep more than {total / 1024} KB {(s.Person == null ? "of arena data" : "for this pilot")} (the others keep {(others + 1023) / 1024} KB)");
                return false;
            }
            json = j;
            return true;
        }
        catch (Exception e)
        {
            s.Clean = false;
            Fail(s, $"unexpected error ({Brief(e)})");
            return false;
        }
    }

    /// <summary>Writes the prepared rows: one Save for one, one transaction for several. A store error leaves every row as it was and is retried at the next flush.</summary>
    private void Write(List<(SavedData? Live, long? Person, string? Name, string Json)> rows)
    {
        if (rows.Count == 0) return;
        try
        {
            if (rows.Count == 1) _data.Save(_arena, rows[0].Person, rows[0].Name, rows[0].Json);
            else _data.SaveMany(_arena, rows.Select(r => (r.Person, r.Name, r.Json)).ToList());
        }
        catch (Exception e)
        {
            foreach (var (live, _, _, _) in rows)
                if (live != null)
                {
                    live.Clean = false;
                    Fail(live, $"store error ({Brief(e)}), will try again");
                }
            if (rows.Any(r => r.Live == null)) AddLog($"couldn't save pilot data: store error ({Brief(e)})");
            return;
        }
        foreach (var (live, _, name, json) in rows)
            if (live != null)
            {
                live.LastJson = json;
                live.LastName = name;
                live.HasRow = true;
                live.Clean = true;
                live.LastError = null;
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
