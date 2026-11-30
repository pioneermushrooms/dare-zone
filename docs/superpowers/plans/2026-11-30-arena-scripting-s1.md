# Arena scripting S1 (engine, API, saved data) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Draft arenas (`#name`) run their owner's `game.lua`: sandboxed, budgeted Lua that reacts to the zone's game events, calls the zone's actions, and keeps saved arena and pilot data by `person_id`; owners manage it through `?script` and an owner API that S2's Script tab will use without another restart.

**Architecture:** Everything that can be tested without the server lives in `src/Dare.Arenas.Core/Scripting/` (MoonSharp sandbox, budget hook, wrappers, memory walk, value/JSON bridge, `ArenaScript` engine behind an `IScriptHost` interface) and `ArenaStore.ScriptData.cs`. The plugin (`ArenaOwnership.Scripting.cs`) implements `IScriptHost` on the existing rule and HUD methods, feeds `GameEvent`s from `HudEvent` and the callbacks it already registers, and runs one `ArenaScript` per draft arena.

**Tech Stack:** C# / .NET 9, MoonSharp 2.0.0 (NuGet `MoonSharp`), SQLite (`Microsoft.Data.Sqlite`, JSON1), xunit.

**Spec:** `docs/superpowers/specs/2026-11-28-arena-scripting-design.md` (read its "S0 spike results"; the spike source is in the shared notes folder `arena-scripting-s0-spike/Program.cs` and is the reference for Tasks 1–3).

## Global Constraints

- Runtime MoonSharp **2.0.0**, Lua 5.2 dialect. Modules: `Basic | GlobalConsts | TableIterators | Metatables | String | Table | Math | ErrorHandling`. Removed by name: `collectgarbage load loadsafe loadfile loadfilesafe dofile require print _MOONSHARP package rawset rawget rawequal rawlen getmetatable`, and `string.dump`. No C# types registered as userdata.
- Per handler call: **100,000 instructions**, **8 MB allocated**. Per arena: **20 ms script time in any second**; **3 overruns within 60 s switch the script off** (a per-call budget stop counts as an overrun). Zone-wide over **100 ms** in a second: one staff log line naming the top arenas.
- Kept memory: **16 MB** per script = walk estimate × **4**; walk after a call that allocated over **1 MB**, at most once every **10 s**.
- Strings **1 MB** (`string.rep`, `table.concat`, `string.format`, `string.gsub`). Pattern functions (`find match gmatch gsub`): subject ≤ **2 KB** (2048 chars), pattern ≤ **32** chars. Script file ≤ **64 KB**.
- `every`: ≥ **1 s**, at most **8** per script. Messages: ≤ **10 a second per arena** (arena, team and private together), **200** characters; banners and HUD text **48** characters.
- Saved data: **64 KB** per arena store, **4 KB** per pilot per arena; flushed at most every **5 s** per arena and on unload. `top(key, n)`: n ≤ **50**. `for_each_pilot_data`: at most **once an hour**, budget **1,000,000** instructions.
- Script HUD ids **64–127**. Log: last **200** lines per arena.
- S1 runs scripts in **draft arenas only** (`DraftRules.IsDraft`). Rights: owner edits/saves and wipes draft data; owner and co-mods switch on/off and read the log; smod+ `?script off <arena>` and `?scriptinfo`.
- Errors shown to owners say the line (`chunk:(line,col)` from MoonSharp's `DecoratedMessage`, rewritten as `game.lua line N: …`).

## Review Focus

1. A pilot with no Foundation account (`PersonOfName` null) touches `pilot.data`: they get a working in-memory store that is never saved, no error.
2. A handler targets a pilot who left (view captured earlier): actions on them do nothing, no exception reaches the zone.
3. Arena destroyed or script reloaded while `after`/`every` callbacks and unsaved data are pending: no callback runs after unload; data is flushed once.
4. A handler's action raises another event (`end_round()` → `round.ended`): the event is queued and dispatched after the current handler, never re-entered; at most 16 queued, the rest dropped with one log line.
5. A script stores values JSON can't hold (functions, cycles, `0/0`, mixed array/object tables, non-string keys other than 1..n): the save fails with a clear log line and the last good saved data stays.

---

### Task 1: Sandbox and budget hook

**Files:**
- Modify: `src/Dare.Arenas.Core/Dare.Arenas.Core.csproj` (add `<PackageReference Include="MoonSharp" Version="2.0.0" />`)
- Create: `src/Dare.Arenas.Core/Scripting/ScriptSandbox.cs`, `src/Dare.Arenas.Core/Scripting/ScriptBudget.cs`
- Test: `tests/Dare.Arenas.Tests/ScriptSandboxTests.cs`

**Interfaces:**
- Produces: `public static class ScriptSandbox { public static Script Create(ScriptBudget budget); }` (wrappers from Task 2 are added inside `Create`).
- Produces: `public sealed class ScriptBudget : IDebugger { public ScriptBudget(long maxSteps = 100_000, long maxAllocBytes = 8L << 20); public void Begin(); public long Steps { get; } public long Allocated { get; } public void CheckAlloc(); }` — `Begin()` resets the step count and the allocation baseline (`GC.GetAllocatedBytesForCurrentThread()`); `IsPauseRequested()` increments steps and checks both limits on every call and returns false; `GetAction` returns `ActionType.Run`.
- Produces: `public sealed class ScriptBudgetException(string reason) : Exception(reason)` — not a `ScriptRuntimeException`, so `pcall` can't catch it.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData("io")] [InlineData("os")] [InlineData("debug")] [InlineData("package")] [InlineData("require")]
[InlineData("load")] [InlineData("loadstring")] [InlineData("dofile")] [InlineData("coroutine")] [InlineData("dynamic")]
[InlineData("json")] [InlineData("collectgarbage")] [InlineData("getmetatable")] [InlineData("rawset")] [InlineData("print")]
[InlineData("_MOONSHARP")] [InlineData("string.dump")]
public void Sandbox_hides(string name) => Assert.True(Run($"return {name} == nil").Boolean);

[Theory]
[InlineData("while true do end")] [InlineData("::a:: goto a")] [InlineData("local function f() return f() end return f()")]
[InlineData("local function f(n) return 1 + f(n+1) end return f(1)")]
[InlineData("while true do pcall(function() while true do end end) end")]
[InlineData("local t={3,2,1} table.sort(t, function(a,b) while true do end end)")]
[InlineData("return (('abc'):gsub('.', function() while true do end end))")]
[InlineData("local t = setmetatable({}, {__index=function() while true do end end}) return t.x")]
public void Budget_stops_every_loop(string code)
{
    var ex = Assert.Throws<ScriptBudgetException>(() => Run(code));
    Assert.Contains("too many steps", ex.Message);
}

[Fact] public void Budget_stops_growth() => Assert.Contains("allocated", Assert.Throws<ScriptBudgetException>(() =>
    Run("local s=('x'):rep(1024) for i=1,40 do s=s..s end")).Message);

[Fact] public void Script_still_works_after_a_stop()
// DoString "count=0 function spin() count=count+1 while true do end end function ok() return count end";
// three times: Begin(); spin() throws ScriptBudgetException; Begin(); ok() returns 1, 2, 3.

[Fact] public void Setmetatable_cannot_replace_a_protected_metatable()
// "local t = setmetatable({}, {__metatable='locked'}) return pcall(setmetatable, t, {})" → first result false.
```

`Run(code)` is a test helper: `var b = new ScriptBudget(); var s = ScriptSandbox.Create(b); b.Begin(); return s.DoString(code);`

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Dare.Arenas.Tests --filter ScriptSandboxTests`
Expected: FAIL (types don't exist).

- [ ] **Step 3: Implement `ScriptBudget` and `ScriptSandbox.Create`** as the spike's `Budget` and `NewScript` (Global Constraints list the modules and removals). `Create` attaches the budget with `script.AttachDebugger(budget)`. `setmetatable` is replaced by a C# callback that refuses when the current metatable has `__metatable`.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/Dare.Arenas.Tests --filter ScriptSandboxTests` → PASS.

- [ ] **Step 5: Check the plugin ships MoonSharp**

Run: `dotnet build src/Dare.Arenas -c Release && ls out/modules/Dare.Arenas/MoonSharp.Interpreter.dll`
Expected: the file exists (deploy copies `out/modules/Dare.Arenas/*`). If the server's plugin loader can't resolve it at runtime (seen in Task 10), add it beside `Dare.Arenas.Core.dll` the same way.

- [ ] **Step 6: Commit** — `git commit -m "Scripting: MoonSharp sandbox and instruction/allocation budget"`

### Task 2: Library wrappers and pattern caps

**Files:**
- Create: `src/Dare.Arenas.Core/Scripting/ScriptLibrary.cs`
- Modify: `src/Dare.Arenas.Core/Scripting/ScriptSandbox.cs` (call `ScriptLibrary.Install(script, budget)` in `Create`)
- Test: `tests/Dare.Arenas.Tests/ScriptLibraryTests.cs`

**Interfaces:**
- Consumes: `ScriptBudget.CheckAlloc()` (Task 1).
- Produces: `internal static class ScriptLibrary { public const int MaxString = 1 << 20, MaxPatternSubject = 2048, MaxPattern = 32; public static void Install(Script s, ScriptBudget b); }`

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData("return #('x'):rep(1e9)", "string.rep")]
[InlineData("local s=('x'):rep(1048576) local t={} for i=1,1000 do t[i]=s end return #table.concat(t)", "table.concat")]
[InlineData("local s=('x'):rep(1000) local r=('y'):rep(2000) return #s:gsub('.', r)", "string.gsub")]
[InlineData("local s=('x'):rep(600000) return #string.format('%s%s', s, s)", "string.format")]
public void Big_results_are_refused(string code, string fn) =>
    Assert.Contains(fn, Assert.Throws<ScriptRuntimeException>(() => Run(code)).Message);

[Theory]
[InlineData("return ('hello world'):gsub('(o)', '[%1%0]')", "hell[oo] w[oo]rld", 2)]
[InlineData("return ('$name has $n'):gsub('%$(%w+)', {name='Dare', n=5})", "Dare has 5", 2)]
[InlineData("return ('a b c'):gsub('%w', function(w) return w:upper() end)", "A B C", 3)]
[InlineData("return ('a b c'):gsub('%w', '-', 2)", "- - c", 2)]
[InlineData("return ('aaa'):gsub('^a', 'b')", "baa", 1)]
public void Gsub_keeps_lua_results(string code, string text, int n) { var r = Run(code).Tuple; Assert.Equal(text, r[0].String); Assert.Equal(n, (int)r[1].Number); }

[Theory]
[InlineData("return (('a'):rep(2049)):find('a')")]
[InlineData("return ('abc'):find(('[a]'):rep(33))")]
[InlineData("for _ in (('a'):rep(3000)):gmatch('a') do end")]
public void Pattern_caps(string code) => Assert.Contains("too long", Assert.Throws<ScriptRuntimeException>(() => Run(code)).Message);

[Fact] public void Plain_find_is_not_capped() => Assert.Equal(3000, (int)Run("return (('a'):rep(2999)..'b'):find('b', 1, true)").Number);
```

- [ ] **Step 2: Run to verify they fail** — `dotnet test tests/Dare.Arenas.Tests --filter ScriptLibraryTests` → FAIL.

- [ ] **Step 3: Implement `ScriptLibrary.Install`**: `rep`, `concat`, `format` pre-check result size (spike `AddWrappers`); `gsub` is the spike's find-based version (with `CheckAlloc()` after each match); `find`/`match`/`gmatch`/`gsub` wrap the originals and refuse subjects over 2048 or patterns over 32 characters with `"<fn>: pattern or text too long"`, except `find` with `plain == true`.

- [ ] **Step 4: Run tests** → PASS. Also rerun `ScriptSandboxTests`.

- [ ] **Step 5: Commit** — `"Scripting: size-checked string and table functions, pattern caps"`

### Task 3: Kept-memory estimate

**Files:**
- Create: `src/Dare.Arenas.Core/Scripting/ScriptMemory.cs`
- Test: `tests/Dare.Arenas.Tests/ScriptMemoryTests.cs`

**Interfaces:**
- Produces: `public static class ScriptMemory { public const int Calibration = 4; public static long Estimate(Script s, IEnumerable<DynValue>? extraRoots = null); }` — returns estimated real bytes (walk × 4). `extraRoots` are the engine's handler and timer closures.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Counts_data_hidden_in_closures()
// DoString "local h={} function add(n) for i=1,n do h[#h+1]={name='p'..i} end end"; e0 = Estimate; call add(5000);
// Assert.True(Estimate(s) - e0 > 5000 * 100);
[Fact] public void Shared_tables_count_once()
// "local t={} for i=1,1000 do t[i]=('x'):rep(100) end a=t b=t" vs the same with only a=t → equal estimates.
[Fact] public void Cycles_terminate() // "a={} a.self=a" → Estimate returns.
```

- [ ] **Step 2: Run** → FAIL. **Step 3:** implement the spike's `Walk` (globals, tables with keys and values and metatables, strings once by reference, closures' upvalues, `extraRoots`), multiplied by `Calibration`. **Step 4:** Run → PASS. **Step 5: Commit** — `"Scripting: kept-memory estimate"`

### Task 4: Saved data — store and value bridge

**Files:**
- Create: `src/Dare.Arenas.Core/ArenaStore.ScriptData.cs`, `src/Dare.Arenas.Core/Scripting/ScriptValues.cs`
- Modify: `src/Dare.Arenas.Core/ArenaStore.cs` (call `EnsureScriptTables()` where the other `Ensure*Table()` calls are)
- Test: `tests/Dare.Arenas.Tests/ScriptDataStoreTests.cs`, `tests/Dare.Arenas.Tests/ScriptValuesTests.cs`

**Interfaces:**
- Produces (store, keyed by the arena name as written, `#name` for drafts):
  - `public string? ScriptData(string arena, long? person)` — JSON or null.
  - `public void SaveScriptData(string arena, long? person, string? name, string json)` — upsert; `name` is the pilot's last-seen name for ladders (null for the arena row).
  - `public IReadOnlyList<(string Name, double Value)> TopScriptData(string arena, string key, int n)` — `json_extract(value, '$.' || key)` numeric, descending, `n` clamped to 1..50; `key` must match `^[A-Za-z_][A-Za-z0-9_]{0,31}$` else empty.
  - `public IReadOnlyList<long> ScriptDataPersons(string arena)`
  - `public void WipeScriptData(string arena)`
  - `public ScriptState ScriptStateOf(string arena)` / `public void SetScriptState(string arena, bool on, string? offReason)` with `public sealed record ScriptState(bool On, string? OffReason, DateTimeOffset? Changed);` (default `On = true`).
  - Tables: `arena_script_data(arena TEXT NOT NULL, person_id INTEGER NULL, name TEXT NULL, value TEXT NOT NULL, updated_at TEXT NOT NULL)` with unique index on `(arena, IFNULL(person_id, 0))`; `arena_script_state(arena TEXT PRIMARY KEY, enabled INTEGER NOT NULL, off_reason TEXT NULL, changed TEXT NOT NULL)`.
- Produces (bridge): `public static class ScriptValues { public const int MaxArenaBytes = 64 * 1024, MaxPilotBytes = 4 * 1024; public static bool TryToJson(DynValue v, int maxBytes, out string json, out string error); public static DynValue FromJson(Script s, string? json); }` — numbers, strings, booleans, nested tables; a table with keys exactly 1..n is a JSON array, one with only string keys an object; anything else is an error.

- [ ] **Step 1: Write the failing tests**

```csharp
// ScriptDataStoreTests (use the store fixture the other ArenaStore tests use)
[Fact] public void Arena_and_pilot_rows_are_separate()   // save (#a,null) and (#a,7); read both back; (a,7) is null (draft and live apart)
[Fact] public void Save_replaces()                        // save twice for (#a,7) → one row, second value
[Fact] public void Top_orders_by_key()                    // persons 1..3 with {"wins":5},{"wins":9},{"x":1} → [("p2",9),("p1",5)]
[Fact] public void Top_refuses_bad_keys()                 // key "wins'); DROP" → empty
[Fact] public void State_defaults_on_and_remembers_reason() // SetScriptState("#a", false, "too slow") → On false, OffReason "too slow"
[Fact] public void Wipe_removes_only_that_arena()

// ScriptValuesTests
[Theory]
[InlineData("return {credits=5, unlocks={'a','b'}, vip=true}", "{\"credits\":5,\"unlocks\":[\"a\",\"b\"],\"vip\":true}")]
[InlineData("return {}", "{}")]
public void To_json(string lua, string json)
[Theory]
[InlineData("return {f=function() end}", "function")]
[InlineData("local t={} t.t=t return t", "loop")]
[InlineData("return {x=0/0}", "number")]
[InlineData("return {1,2,x=3}", "mixed")]
public void Refuses(string lua, string word)               // TryToJson false, error contains word
[Fact] public void Over_the_cap_is_refused()               // {s=('x'):rep(5000)} with MaxPilotBytes → false, error mentions "4 KB"
[Fact] public void Round_trips()                           // FromJson(ToJson(v)) deep-equals v for the To_json cases
```

- [ ] **Step 2: Run** `dotnet test tests/Dare.Arenas.Tests --filter "ScriptDataStoreTests|ScriptValuesTests"` → FAIL.
- [ ] **Step 3: Implement** the two files (follow `ArenaStore.GameModes.cs` for table creation and `Exec`/query helpers).
- [ ] **Step 4: Run** → PASS. Also run `PersonTests` (the account-join moves every `person_id` table; check `arena_script_data` rows move too — add one assertion there).
- [ ] **Step 5: Commit** — `"Scripting: saved arena and pilot data store"`

### Task 5: ArenaScript engine — load, events, budgets, switch-off, log

**Files:**
- Create: `src/Dare.Arenas.Core/Scripting/ArenaScript.cs`, `src/Dare.Arenas.Core/Scripting/IScriptHost.cs`, `src/Dare.Arenas.Core/Scripting/GameEvent.cs`
- Test: `tests/Dare.Arenas.Tests/ArenaScriptTests.cs` (with a `FakeHost : IScriptHost` recording calls, and a settable clock)

**Interfaces:**
- Produces:
  ```csharp
  public sealed record ScriptPilot(int Id, string Name, int Ship, short Team, int X, int Y, int Bounty, int Flags, int Kills, int Deaths, long? PersonId);
  public sealed record GameEvent(string Name, IReadOnlyList<KeyValuePair<string, object?>> Fields)
  { public static GameEvent Of(string name, params (string Key, object? Value)[] fields); }
  // Field values: ScriptPilot, short (team), int, string, IReadOnlyList<ScriptPilot>, IReadOnlyList<short>, or null.
  public interface IScriptHost { }   // empty here; Task 6 fills in the actions and reads
  public sealed class ArenaScript : IDisposable
  {
      public ArenaScript(string arena, IScriptHost host, IScriptDataStore data, Func<DateTime> clock);
      public string? Load(string source);          // null = ok; else "game.lua line N: …"; on error keeps the previous script
      public void Raise(GameEvent e);              // queued if a handler is running (max 16)
      public void Tick();                          // after/every timers, script timers, 5 s flush, memory check
      public void Unload();                        // flush, drop handlers and timers; later Raise/Tick do nothing
      public bool On { get; }  public string? OffReason { get; }
      public event Action<string>? SwitchedOff;    // reason; the plugin tells owner/staff and saves state
      public IReadOnlyList<string> Log { get; }    // last 200 lines, "hh:mm:ss text"
      public ScriptStats Stats { get; }            // record ScriptStats(double MsLastSecond, int Overruns, long MemoryEstimate, int Handlers)
  }
  public interface IScriptDataStore   // ArenaStore adapter in Task 7
  { string? Load(string arena, long? person); void Save(string arena, long? person, string? name, string json);
    IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n); IReadOnlyList<long> Persons(string arena); }
  ```
- Lua globals made here: `on(name, fn)`, `every(sec, fn)`, `after(sec, fn)`, `log(...)`, `now()` (Unix seconds, from the clock). Event payloads reach handlers as fresh read-only tables (`__newindex` errors); a `ScriptPilot` becomes `{id, name, ship, team, x, y, bounty, flags, kills, deaths, data}` (`data` in Task 7).
- Every Lua call (load chunk, handler, timer) goes through one `Invoke` that: `budget.Begin()`, stopwatch, catch `ScriptBudgetException` (log "stopped: …", counts as overrun) and `ScriptRuntimeException` (log the line), adds elapsed ms to the current one-second window; a window over 20 ms is an overrun; 3 overruns within 60 s → `SwitchOff("used too much time")`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Handler_gets_payload()        // on("flag.captured", function(e) log(e.pilot.name, e.team) end); Raise(Of("flag.captured", ("pilot", P("Ann")), ("team", (short)1))) → Log ends "Ann 1"
[Fact] public void Compile_error_keeps_old_script() // Load(good) ok; Load("on(") returns "game.lua line 1: …"; Raise still runs good's handler
[Fact] public void Runtime_error_logs_line_and_continues() // handler "local x = nil + 1" on line 3 → Log has "line 3"; next Raise still runs
[Fact] public void Payload_is_read_only()         // handler "e.team = 5" → Log has error, no exception escapes
[Fact] public void Three_overruns_switch_off()    // handler "while true do end"; Raise ×3 → On false, SwitchedOff raised once, OffReason set; 4th Raise does nothing
[Fact] public void Overruns_age_out()             // two overruns, clock +61 s, one more → still On
[Fact] public void Slow_handlers_add_up()         // a handler spinning ~5 ms (counted loop) raised 5× in one second → one overrun
[Fact] public void After_and_every()              // after(2, f) runs once at Tick when clock ≥ +2 s; every(1, g) runs each Tick ≥ 1 s apart; every(0.5) → error "at least 1 second"; 9th every → error "at most 8"
[Fact] public void Unload_stops_everything()      // Review Focus 3: after(1, f), Unload(), Tick at +2 s → f never ran
[Fact] public void Memory_cap_switches_off()      // handler fills a global table with 5 MB of strings per call (under 8 MB per call); raise until estimate > 16 MB → SwitchedOff("uses too much memory") (clock advanced 10 s between raises)
[Fact] public void Log_keeps_200_lines()
[Fact] public void Script_over_64_KB_is_refused()  // Load(new string('-', 65537)) → error mentions "64 KB"
```

- [ ] **Step 2: Run** `--filter ArenaScriptTests` → FAIL.
- [ ] **Step 3: Implement `ArenaScript`** as described in Interfaces. Error text: take `DecoratedMessage`, replace the `chunk_N:(L,C-C):` prefix with `game.lua line L:`.
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** — `"Scripting: ArenaScript engine with budgets, switch-off and log"`

### Task 6: Actions and reads

**Files:**
- Modify: `src/Dare.Arenas.Core/Scripting/IScriptHost.cs`, `src/Dare.Arenas.Core/Scripting/ArenaScript.cs`
- Create: `src/Dare.Arenas.Core/Scripting/ScriptApi.cs` (the Lua function table and its one-line docs)
- Test: `tests/Dare.Arenas.Tests/ScriptApiTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public interface IScriptHost
  {
      void Announce(string text);                 // banner + arena message (RulesAnnounce)
      void Message(string text); void MessageTeam(short team, string text); void MessageTo(int pilotId, string text);
      void Banner(int? pilotId, string text, uint rgba);
      void Text(byte hudId, string? line, int? pilotId);        // null line clears
      void TimerShow(byte hudId, string label, int seconds); void TimerClear(byte hudId);
      void Score(short team, int n, string why); void Win(short? team, string text); void EndRound();
      void PayTeam(short team, int points); void PayPilot(int pilotId, int points);
      IReadOnlyList<ScriptPilot> Players(); ScriptPilot? Pilot(int id);
      int TeamScore(short team); IReadOnlyList<string> Labels(); string? Setting(string section, string key);
  }
  public static class ScriptApi { public static IReadOnlyList<(string Name, string Doc)> Reference { get; } }  // S2 renders this
  ```
- Lua surface (spec "Actions" and "Script API" tables): `announce message banner text timer(name):start/stop/restart score win end_round pay players pilot_named team_score labels setting`. The engine owns names → HUD ids 64–127 (texts and timers share the range, first come first served, error "too many HUD lines" past 64), runs script timers itself and raises `timer.ended:<name>` on expiry; the host only draws.
- Limits enforced here, not in the host: ≤ 10 messages a second per arena (`announce`, `message*` and banners count; over → dropped, one log line per second), text truncated to 200 (messages) / 48 (banner, HUD text, timer label) characters; team 0–9999; a pilot argument is a pilot view table (by `id`) and `host.Pilot(id) == null` → the action does nothing (Review Focus 2); `pay` points 1–100000.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Announce_and_message_reach_the_host()   // announce("hi"); message(e.pilot, "you") → FakeHost.Calls ["Announce hi", "MessageTo 3 you"]
[Fact] public void Messages_are_rate_limited()             // 15 announces in one handler → 10 reach the host, log mentions "10 a second"
[Fact] public void Long_text_is_cut()                      // banner(('x'):rep(100)) → host got 48 chars
[Fact] public void Gone_pilot_is_ignored()                 // FakeHost.Pilot returns null → message(p, "x") makes no call, no log error
[Fact] public void Timer_raises_ended()                    // timer("bonus"):start(3); host TimerShow(64, "bonus", 3); clock +3, Tick → handler for "timer.ended:bonus" ran, TimerClear(64)
[Fact] public void Hud_names_keep_their_ids()              // text("a","1") → 64; text("b","2") → 65; text("a",nil) clears 64
[Fact] public void Score_win_end_round_pay_pass_through()  // score(1, 2, "held the hill"); win(1, "Blue!"); pay(0, 50); end_round()
[Fact] public void Reads_are_snapshots()                   // players() returns tables; changing one doesn't change the next players() result
[Fact] public void Events_inside_handlers_are_queued() // Review Focus 4: FakeHost.EndRound calls script.Raise("round.ended"); that handler runs after the first returns, never nested (assert by log order)
[Fact] public void Queue_overflow_is_dropped_with_one_line() // a handler whose actions make the host raise 20 events → 16 run, one log line "events dropped"
[Fact] public void Reference_lists_every_global()          // every function in ScriptApi.Reference exists in the script's globals and vice versa (minus Lua's own)
```

- [ ] **Step 2: Run** `--filter ScriptApiTests` → FAIL. **Step 3:** implement. **Step 4:** Run → PASS (and `ArenaScriptTests`). **Step 5: Commit** — `"Scripting: actions and reads with per-arena limits"`

### Task 7: Saved data in the engine

**Files:**
- Modify: `src/Dare.Arenas.Core/Scripting/ArenaScript.cs`
- Create: `src/Dare.Arenas.Core/Scripting/ArenaStoreScriptData.cs` (`IScriptDataStore` over `ArenaStore`)
- Test: `tests/Dare.Arenas.Tests/ScriptSavedDataTests.cs` (in-memory `IScriptDataStore` fake, plus one test on the real `ArenaStore`)

**Interfaces:**
- Consumes: `ScriptValues` (Task 4), `IScriptDataStore` (Task 5).
- Produces Lua: `arena.data` (loaded at `Load`), `pilot.data` on every pilot view (loaded on first touch per person and cached while the arena runs; same table for every name on one account), `top(key, n)` → `{ {name=, value=}, … }`, `for_each_pilot_data(fn)` (fn(data, name) for every saved person; then saves them; budget 1,000,000 instructions; at most once an hour, else error "once an hour").
- Flush: in `Tick` every 5 s and in `Unload`; for each loaded store, `TryToJson` and save only when the JSON differs from the last saved; a failure logs "couldn't save … : <error>" and keeps the last saved row (Review Focus 5). A pilot view with `PersonId == null` gets a plain table that is never saved (Review Focus 1).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Pilot_data_survives_reload()      // handler adds 5 credits to e.pilot.data; Unload; new ArenaScript on same store; credits == 5
[Fact] public void Same_account_shares_data()        // two ScriptPilot names with PersonId 7 → one table
[Fact] public void No_account_works_but_is_not_saved() // PersonId null → credits work in-session; store has no row
[Fact] public void Flush_waits_5_seconds()           // change at t=0; Tick at +4 s → no save; +5 s → one save; no change → no further save
[Fact] public void Bad_value_keeps_last_save()       // data.f = function() end → log "couldn't save"; stored JSON unchanged
[Fact] public void Pilot_cap()                       // data.s = ('x'):rep(5000) → log mentions 4 KB
[Fact] public void Top_and_for_each()                // 3 persons with wins; top("wins", 2) order; for_each_pilot_data resets wins to 0; second call within an hour errors
[Fact] public void Draft_and_live_rows_apart()       // real ArenaStore: script for "#a" saves; ScriptData("a", 7) is null
```

- [ ] **Step 2: Run** `--filter ScriptSavedDataTests` → FAIL. **Step 3:** implement. **Step 4:** Run → PASS. **Step 5: Commit** — `"Scripting: arena and pilot saved data, ladders, season reset"`

### Task 8: Event payloads in the plugin

**Files:**
- Modify: `src/Dare.Arenas/ArenaOwnership.Hud.cs` (`HudEvent`), `src/Dare.Arenas/ArenaOwnership.Rules.cs`, `src/Dare.Arenas/CtfFlagBehavior.cs`, `src/Dare.Arenas/ArenaOwnership.FlagHold.cs`, `src/Dare.Arenas/ArenaOwnership.KingReward.cs`
- Create: `src/Dare.Arenas/ArenaOwnership.Scripting.cs` (this task: only `ScriptPilotOf(Player)` and `ScriptEvent(Arena, GameEvent)`, a no-op until Task 9)

**Interfaces:**
- Consumes: `GameEvent`, `ScriptPilot` (Task 5).
- Produces: `private void HudEvent(Arena arena, string ev, params (string Key, object? Value)[] fields)` — timers still match on `ev`; then `ScriptEvent(arena, GameEvent.Of(ev, fields))`. `private ScriptPilot ScriptPilotOf(Player p)` (person from `Store.PersonOfName(p.Name)`, cached per player while in the arena; kills/deaths from the arena stats).
- Payloads: exactly the spec's "Events" table (`round.started` round seconds as `round`; `flag.taken` `pilot`, `team`, `flag`; `flag.captured` `pilot`, `team`, `flags`, `label`; `base.*` `team`, `label`; `pilot.out` `pilot`, `team`; `goal.scored` `pilot`, `team`, `ball`; …).
- New script-only events, raised with `ScriptEvent` directly (not timers): `pilot.killed` (`killer`, `killed`, `bounty`, `flags`) from `Callback_RulesKill` before its early return; `pilot.entered`/`pilot.left` from `Callback_RulesPlayerAction`; `pilot.ship` from `Callback_RulesShipFreq`; `label.entered`/`label.left` from `Callback_RulesRegion` (label = the region's `MapLabels` name, skip unlabeled regions).

- [ ] **Step 1:** Change `HudEvent`'s signature and every call site (grep `HudEvent(` — 25 sites) to pass the payload fields. Build: `dotnet build src/Dare.Arenas` → 0 errors.
- [ ] **Step 2:** Add the new script-only raises.
- [ ] **Step 3:** Run all tests: `dotnet test tests/Dare.Arenas.Tests` and `node --test tests/js/*.test.js` → all pass (no behaviour change yet).
- [ ] **Step 4: Commit** — `"Game events carry payloads (pilot, team, flag, label) for scripts"`

### Task 9: Running scripts in draft arenas

**Files:**
- Modify: `src/Dare.Arenas/ArenaOwnership.Scripting.cs`, `src/Dare.Arenas/ArenaOwnership.GameMode.cs` (Start/Stop and the arena actions), `src/Dare.Arenas/ArenaOwnership.Rules.cs` (score ledger for scripted arenas), `src/Dare.Arenas.Core/DraftRules.cs` (`PublishFiles` adds `"game.lua"`)
- Test: `tests/Dare.Arenas.Tests/DraftRulesTests.cs` (publish list), plus Task 10's local run

**Interfaces:**
- Consumes: `ArenaScript`, `IScriptHost`, `ArenaStoreScriptData`, `ScriptPilotOf`.
- Produces: `internal const string ScriptFile = "game.lua";` `internal void ReloadScript(string arenaName)` (queues onto the main loop, like `ReloadHudTimers`); `internal (bool Running, ScriptState State, IReadOnlyList<string> Log, ScriptStats? Stats) ScriptInfo(string arenaName)`; `internal void SetScriptOn(string arenaName, bool on, string by)`.
- Lifecycle: on `Create`/`ConfChanged`, for `DraftRules.IsDraft(arena.Name)` only, if `arenas/<arena>/game.lua` exists and `Store.ScriptStateOf(arena).On`, load it into a new `ArenaScript` (reuse the running one on `ConfChanged` unless the file changed); on `Destroy`, `Unload()`. A 250 ms main-loop timer calls `Tick()` on every running script and adds up the zone-wide ms (over 100 ms in a second → one `LogLevel.Warn` line naming the top three arenas). `SwitchedOff` → `Store.SetScriptState(arena, false, reason)`, arena message to the owner and co-mods present, `LogLevel.Warn`.
- Host: `ArenaScriptHost : IScriptHost` (nested class) maps to `RulesAnnounce`, `_chat` arena/freq/private messages, `HudBanner` / `Send(p, DareHud.Banner…)`, `ShowText`/`ShowTextTo`/`ClearText`/`ClearTextTo` and `DareHud.TimerSet`/`TimerClear` with ids 64–127 (extend `ShowText` with an optional `byte anchor` only if needed), `RulesScore`, `RulesWin`, `EndRoundNow`, `PayTeam`, `_allPlayerStats.IncrementStat(p, StatCodes.FlagPoints, …)`, `PlayersIn`, `MapLabels`, `_configManager.GetStr`. Every call stays on the main loop.
- Score ledger: `ApplyRules` creates the arena's `RulesState` when a script is running even if `GameMode:Rule` is `None` and `WinScore` is 0, so `score()` and `team_score()` work (no win check when `WinScore` is 0).

- [ ] **Step 1: Write the failing test** in `DraftRulesTests`: `PublishFiles("x.lvl", null)` contains `"game.lua"`. Run → FAIL; add it; run → PASS.
- [ ] **Step 2:** Implement the lifecycle, tick and host. Build → 0 errors; `dotnet test tests/Dare.Arenas.Tests` → pass.
- [ ] **Step 3: Commit** — `"Scripting: run game.lua in draft arenas"`

### Task 10: `?script`, staff commands, owner API

**Files:**
- Modify: `src/Dare.Arenas/Commands.cs` (register), `src/Dare.Arenas/ArenaOwnership.Scripting.cs` (handlers), `src/Dare.Arenas/StaffCommandList.cs` (list `?scriptinfo` and `?script off <arena>`)
- Create: `src/Dare.Arenas/Web/ScriptApi.cs` (route `ScriptRouteAsync`, wired where `GameModesRouteAsync` is)
- Modify: `docs/arena-owners.md` (a short "Scripts (testing)" section)

**Interfaces:**
- Commands: `?script` (owner/co-mod in the arena or its draft: on/off, last error, ms last second, memory); `?script on|off|reload` (owner/co-mod; `reload` re-reads `game.lua`); smod+: `?script off <arena>` (kill switch, any arena) and `?scriptinfo [arena]` (stats and the last 10 log lines).
- API (owner/co-mod via `Pick(_m.WebRolesFor(player), arena)`; the draft is `#<arena>`):
  - `GET /api/arena/script?arena=` → `{ ok, arena, source, on, offReason, log }`
  - `POST /api/arena/script` `{ arena, source }` — **owner only**; ≤ 64 KB; compiles in a throwaway `ArenaScript` (fake host) first and returns `{ ok:false, message:"game.lua line N: …", line:N }` on error; else writes `arenas/#<arena>/game.lua` atomically (tmp + move, as timers) and calls `ReloadScript("#<arena>")`.
  - `POST /api/arena/script/state` `{ arena, on }` — owner or co-mod.
  - `POST /api/arena/script/wipe` `{ arena }` — owner only, draft data only (`WipeScriptData("#<arena>")`).
  - `GET /api/arena/script/reference` → `ScriptApi.Reference` (public).

- [ ] **Step 1:** Implement the commands and endpoints. Build → 0 errors; all tests pass.
- [ ] **Step 2: Local zone run** (the repo's local-zone instructions in `deploy/README.md` / the `run` skill): create a draft, `POST` this script, then in game (or with the test bot) check each line of the expected column:

```lua
on("pilot.killed", function(e)
  local d = e.killer.data
  d.credits = (d.credits or 0) + 5
  message(e.killer, "Credits: " .. d.credits)
end)
on("flag.captured", function(e) announce(e.pilot.name .. " capped for " .. e.team) end)
every(10, function() text("clock", "Script alive " .. now()) end)
```
  Expected: a kill messages the killer with rising credits, which survive `?script reload` and a zone restart; the HUD line updates every 10 s in our client; `?script` shows on; a `while true do end` handler pushed via the API switches the script off within three events with a message to the owner; the live arena (no `#`) runs nothing.
- [ ] **Step 3: Commit** — `"Scripting: ?script, staff kill switch, owner script API"`

### Task 11: Ship S1

- [ ] Merge `origin/main` into the branch, run `dotnet test tests/Dare.Arenas.Tests` and `node --test tests/js/*.test.js` → all pass.
- [ ] Ask Chris for the deploy (zone restart, nobody online), then follow `deploy/README.md` "Deploying safely" with `--by '<session name>'`.
