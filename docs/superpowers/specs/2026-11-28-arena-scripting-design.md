# Arena scripting (per-arena Lua): design

Date: 2026-11-28, updated 2026-11-30 · Repo: dare-zone · Status: **updated draft for Chris's approval**.
Builds on the live game-mode wizard (Phases 1–4): `2026-11-27-game-mode-wizard-design.md`,
`2026-11-29-game-mode-phase4-rules-design.md` (capture the flag, hold the base, lives, first to N,
map labels, the Dare HUD score line) and `2026-11-28-live-hud-timers-design.md` (HUD timers,
`timers.json`).

**What changed on 2026-11-30** (the first draft was written before Phase 4 was built):
the triggers and actions are now the ones the zone really has (dotted event names, as `HudEvent`
raises them; the rule and HUD methods in `ArenaOwnership.Rules.cs` / `.Hud.cs`); the "Continuum
rule" is replaced by **our clients first**; the limits are set from the S0 spike's numbers
(section "S0 spike results" at the end); there is no separate `Dare.GameRules` module, the
rules live in `ArenaOwnership.Rules.cs`, `CtfFlagBehavior.cs` and `ArenaOwnership.FlagHold.cs`.

## Why

Foundation exists to give players creative freedom. Arena owners can already change settings,
maps and graphics, and the wizard gives them game modes as switches (capture the flag, hold the
base, lives, first to N, timers). Switches can't hold everything an inventive owner wants: a
currency and a shop, unlocks that last between visits, seasons with a ladder, streak bonuses,
"the last team standing wins double", or a game nobody has thought of yet.

Chris: a **quick start with easy toggles** for most owners (the wizard), and for advanced owners
the ability to **dig in with Lua** and customise everything. Scripts use the same events and
actions as the wizard: one set of game logic, two ways to drive it.

Chris also wants owners to have the power a whole zone's operator has, without splitting
Foundation's 100–200 players across many small zones. One zone with many richly scripted arenas
keeps everyone together.

Success looks like this. An owner who has never programmed copies an example ("Streak bonus"),
changes two numbers, publishes, and sees it work in their draft arena within ten minutes. An
experienced owner builds a full economy (earn credits for kills, `?buy` items, a weekly season
ladder) in one script of a few hundred lines. Neither can slow the zone down or affect another
arena.

## What Lua is, for readers who don't program

Lua is a small programming language built to run inside other programs. Games use it so players
can add their own logic (Roblox's Luau, World of Warcraft addons, Garry's Mod). A script is a
plain text file. "Sandboxed" means the script can only call the functions we give it, inside
time and size limits. It can't touch files, the network, other arenas or the server itself.

## Goals

1. **One script per arena** (`game.lua`), written by the arena's owner. It reacts to the game
   events the zone already raises and calls the same actions the wizard's rules use, plus
   variables, conditions, loops and its own saved data.
2. **Saved data** (inside arenas only):
   - arena data: one store per arena (season number, jackpot, records);
   - pilot data: one store per account (`person_id`) per arena (credits, unlocks, wins this season).

   Seasons, economies, unlocks and ladders are written in the script on top of these. There is
   no built-in economy.
3. **Arena commands.** A script can add commands that work only in its own arena, such as
   `?buy rocket`, `?credits` or `?season` (S3).
4. **Live reload.** Publishing a new script reloads it in that arena with no zone restart.
   The draft arena `#name` and private arenas run the script, so owners test before going public.
   (Chris, 2026-12-01: drafts become private arenas at each zone start, so scripts run in private
   arenas too. A private arena has one copy of saved data. Public arenas: P1-P3, `2026-12-04-public-scripts-design.md`.)
5. **Safe by construction.** Every limit is enforced by the server, not by trusting the script.
   A bad script hurts only its own arena, and only until it is switched off automatically.
6. **Learnable.** The web editor has examples you can copy, a short API reference, and an error
   log that tells you the line, in plain words.

## Non-goals

- **WASM** or other compiled plugins. Owners would need programming tools.
- **Original Continuum.** Chris: "dont worry about og continuum. just worry about our clients."
  (See "Our clients first".)
- **Engine changes**: physics, netcode, the account system, server-wide modules.
- **Cross-arena state**, such as a zone-wide currency. Possible later as a separate design; every
  store here is keyed by arena.
- **Replacing the wizard.** Most owners will never script. The wizard stays the main path.
- **Scripts written by players who aren't the owner.**

## Anti-goals (failure even if it works)

- A second rules engine. Scripts raise and react to the zone's own events and call the zone's
  own actions (`RulesScore`, `RulesWin`, `HudBanner`, ...). They don't reimplement flags, lives,
  bases, timers or warps beside them.
- A script that can lag the zone, fill the disk or memory, spam players, or reach outside its arena.
- Errors that fail silently. The owner must always be able to see why a script stopped.

## Constraints

- **Server:** SubspaceServer v4 on .NET 9. Plugin code in `src/Dare.Arenas` (`ArenaOwnership`
  partial class) runs on the server's main loop; scripts run there too, so every call must be
  short. Pure logic and stores go in `src/Dare.Arenas.Core` (SQLite via `Microsoft.Data.Sqlite`),
  tested in `tests/Dare.Arenas.Tests`.
- **Files reach arenas through drafts → `?publish`** (`Drafts.cs`, `ArenaStore.Drafts.cs`), like
  settings, maps and `timers.json`.
- **Owners own files, co-mods don't upload** (`docs/arena-owners.md`).
- **Accounts:** per-account data keys on `person_id` (`AccountStore.PersonOf`,
  `ArenaStore.PersonOfName`); joining two accounts moves every row of any table with a
  `person_id` column, so the script data table is covered automatically.
- Server-code changes restart the zone, only via the guarded deploy with nobody online.
  Scripts themselves never need a restart.

## Approaches

- **A. Lua on top of the live rules (chosen by Chris, 2026-11-28).** Scripts subscribe to the
  zone's game events and call its actions, and add variables, saved data and commands. The
  wizard's switches and a script can run in the same arena: the zone's own rule handles the event
  first, then script handlers run, both through the same actions.
- B. Lua as the engine under the wizard (the wizard writes Lua). Rejected: wizard choices become
  harder to reopen, and it would rewrite the live Phase 4.
- C. WASM plugins. Strongest isolation, but owners need a compiler toolchain. Wrong audience.

## Our clients first

Replaces the first draft's "Continuum rule".

- Scripts may use the **Dare HUD** (packet 0x3F) freely: timers, banners and text lines that
  stay on screen (the `05` text message from Phase 4). Our clients (oss-client native and
  browser) draw them.
- **Arena messages are the fallback that comes for free**: `announce()` sends a banner to our
  clients and the same words as an arena message (as `RulesAnnounce` does today), so anyone on
  another client still gets the gist. Nothing is built for Continuum beyond that (no LVZ digits).
- HUD ids for scripts: **64–127** (1–15 are the zone's built-ins: round 1, flag hold 2, score 3,
  lives 4, bases 5–8; the arena's `timers.json` timers are 16–31). A script names its timers and
  text lines; the zone maps names to ids.

## Design

### Engine

- **Lua runtime: MoonSharp 2.0** (pure C#, MIT, no native code). The S0 spike shows it runs on
  .NET 9 and can enforce every limit below, with the wrappers listed. It speaks **Lua 5.2**: no
  `//` or `<<` (use `math.floor`), which the API reference says. MoonSharp is no longer
  maintained (last release 2017); if we ever need a fix, we vendor its source (MIT) into the repo.
- One script instance per running arena (public and draft separately). Created when the arena is
  created or its script is published, thrown away on arena destroy or reload.
- **Sandbox:** MoonSharp modules `Basic`, `GlobalConsts`, `TableIterators`, `Metatables`,
  `String`, `Table`, `Math`, `ErrorHandling` only, then removed: `load*`, `dofile`, `require`,
  `collectgarbage`, `print` (replaced by `log()`), `raw*`, `getmetatable`, `package`,
  `_MOONSHARP`, `string.dump`. Not loaded at all: `io`, `os` (`now()` instead), `debug`,
  `coroutine`, `dynamic`, `json`, CLR interop (no C# types are registered as userdata; scripts
  only see plain Lua tables we build). `setmetatable` stays, guarded (can't replace a protected
  metatable).
- **Budget hook:** a MoonSharp debugger object whose per-instruction check counts instructions
  and the thread's allocated bytes (`GC.GetAllocatedBytesForCurrentThread`). Over a limit it
  throws a plain C# exception, which `pcall` can't catch, so the handler stops at once; the
  script itself stays usable (spike: globals intact, next call fine). It sees every instruction,
  including Lua functions called back from `table.sort`, `gsub`, metamethods and `pcall`.
- **Library wrappers** (the hook can't see inside one C# library call, so these check sizes
  first): `string.rep`, `table.concat`, `string.format` refuse results over 1 MB; `string.gsub`
  is rebuilt on `string.find` so each match is checked (size and budget); `find`, `match`,
  `gmatch` and `gsub` refuse subjects over 2 KB or patterns over 32 characters (MoonSharp's
  matcher costs ~25 ms on 4 KB × 64 in one call, 4 s on 1 MB). Chat lines and command
  arguments are far below that.
- **Limits (server-enforced; starting values, tuned in S1):**
  - Per handler call: **100,000 instructions** (~2.5 ms worst case) and **8 MB allocated**.
    Over: the call stops and the log says which handler and line.
  - Per arena: **20 ms of script time in any second** (stopwatch around every call). Three
    overruns within a minute switch the script off, and the owner and staff are told.
  - Zone-wide: if all scripts together pass 100 ms in a second, staff get a log line naming the
    top arenas (no automatic action beyond the per-arena rule).
  - Memory kept between calls: **16 MB per script**, measured by walking everything the script
    can reach (globals, tables, strings, closures' upvalues) with a calibration factor of 4 (the
    spike's estimate vs the real heap). The walk runs after a call that allocated over 1 MB and
    at most once every 10 s; over the cap switches the script off.
  - Strings: 1 MB. Script file: 64 KB (compiles in ~5 ms).
  - Repeating timers (`every`): at least 1 s apart, at most 8 per script.
  - Messages: at most 10 a second per arena, 200 characters each (arena messages are Latin-1;
    banners and HUD text 48 characters, as the rules use today). Private messages to one pilot
    count against the same budget.
  - HUD updates (`text`, `timer` start/stop/restart): at most 20 a second per arena.
  - `pay()`: at most 10 calls a second and 100,000 points a minute per arena.
  - `?script reload` / switching on (in game or on the site): at most once every 2 seconds per
    arena; saving from the site at most once every 2 seconds per account, two checks at a time.
  - Memory is measured once a script has allocated 1 MB since the last check (not only after one
    big call), and the walk includes saved arena and pilot data.
- **Load failure:** if a new script doesn't compile, the arena keeps running the previous one
  (or none), and the owner sees the error with its line. A runtime error in one handler logs and
  skips that call. It doesn't stop the script unless the overrun rule above fires.

### Events (what a script can react to)

The zone already raises these through `HudEvent(arena, name)` for the arena's timers
(`gamemode-timers.js` `EVENTS` is the list the site shows). Today they carry a name only; **S1
adds a payload** (a small C# record, turned into a read-only Lua table) and passes it to both the
timers (which keep matching on the name) and the script.

| Event | Raised in | Payload |
|---|---|---|
| `round.started` | `FlagHold.cs` round clock | `round` (seconds) |
| `round.ended` | `FlagHold.cs` `RoundOver` | — |
| `round.won` | `Rules.cs` `RulesWin` | `team`, `score` (the line) |
| `score.reached` | `Rules.cs` `RulesScore` | `team`, `score` |
| `flag.taken` | `CtfFlagBehavior.cs`, `FlagHold.cs` | `pilot`, `team`, `flag` (team whose flag, or flag id) |
| `flag.dropped` | same | `pilot`, `flag` |
| `flag.captured` | `CtfFlagBehavior.cs` | `pilot`, `team`, `flags` (list), `label` (base) |
| `flag.returned` | `CtfFlagBehavior.cs` | `flag`, `pilot` (nil when it timed out) |
| `flag.hold.started` / `.cancelled` / `.won` | `FlagHold.cs` | `team` |
| `base.started` / `base.contested` / `base.held` | `Rules.cs` `TickHold` | `team`, `label` |
| `pilot.out` | `Rules.cs` `LivesDied` | `pilot`, `team` |
| `team.out` | same | `team` |
| `king.started` / `king.ended` | `Hud.cs`, `KingReward.cs` | `pilots` (crowned) / — |
| `goal.scored` | `Hud.cs` | `pilot`, `team`, `ball` |
| `timer.ended:<id>` | `HudTimerSet` (arena or script timer) | `timer` |

New events for scripts only (callbacks the plugin already registers, dotted like the rest; the
wizard's timer menu may offer them later):

| Event | From | Payload |
|---|---|---|
| `pilot.killed` | `KillCallback` (`Callback_RulesKill`) | `killer`, `killed`, `bounty`, `flags` |
| `pilot.entered` / `pilot.left` | `PlayerActionCallback` | `pilot` |
| `pilot.ship` | `ShipFreqChangeCallback` | `pilot`, `ship`, `old_ship`, `team`, `old_team` |
| `label.entered` / `label.left` | `MapRegionCallback` (`Callback_RulesRegion`) | `pilot`, `label` |
| `chat.command` | the script's own commands (S3) | `pilot`, `args` |

A `pilot` in a payload is a read-only view (`name`, `ship`, `team`, `x`, `y`, `bounty`, `flags`,
`kills`, `deaths`, and `data`, the saved pilot store), never a live server object. A `team` is a
number 0–3 (Red, Blue, Green, Yellow, as `MapLabels.TeamName`) or higher for private freqs. A
`label` is the map label's name (`MapLabels`, eLVL `rDGM` regions).

### Actions (what a script can do)

Each is a thin wrapper on a method the zone already has; the wrapper adds the per-arena rate
limits and checks that the target is in this arena.

| Lua | Calls | Notes |
|---|---|---|
| `announce(text)` | `RulesAnnounce` | banner for our clients + arena message |
| `message(text)`, `message(pilot, text)`, `message(team, text)` | `IChat` arena / private / freq message | |
| `banner(text [, colour])`, `banner(pilot, ...)` | `HudBanner` | HUD only |
| `text(name, line [, pilot])`, `text(name, nil)` clears | `ShowText` / `ShowTextTo` / `ClearText` | stays on screen; ids 64–127 |
| `timer(name):start(sec [, label])`, `:stop()`, `:restart()` | a script `HudTimerSet` | ends raise `timer.ended:<name>` |
| `score(team, n [, why])` | `RulesScore` | counts to `GameMode:WinScore` like captures |
| `win(team_or_nil, text)` | `RulesWin` | pays `RoundReward`, ends the round |
| `end_round()` | `EndRoundNow` | |
| `pay(team, points)`, `pay(pilot, points)` | `PayTeam`, the same stat for one pilot | flag points, as rewards use today |
| `every(sec, fn)`, `after(sec, fn)` | the plugin's main-loop timer | |
| `log(...)` | the script's log | shown on the web page |

`score` and `win` need the arena's rules state; S1 creates a score ledger for scripted arenas
even when `GameMode:Rule` is `None` and `WinScore` is 0 (no win check then; the script decides).

Later (S3, with commands): `warp(target, label)`, `prize(pilot, item, n)`, `set_ship`,
`set_team`, `reset_flags()`, LVZ `show`/`hide`. They need new thin wrappers on SS interfaces
(`IGame`), so they wait until the core is proven.

### Script API (first version)

```lua
on("pilot.killed", function(e)                  -- e.killer, e.killed: pilot views
  local d = e.killer.data
  d.credits = (d.credits or 0) + 5
  d.streak = (d.streak or 0) + 1
  if d.streak % 5 == 0 then announce(e.killer.name .. " is on a " .. d.streak .. " streak!") end
end)
on("pilot.killed", function(e) e.killed.data.streak = 0 end)
on("flag.captured", function(e) pay(e.team, 50) end)
on("timer.ended:bonus", function() announce("Bonus round over") end)

every(60, function() ... end)    after(10, function() ... end)
timer("bonus"):start(30, "Bonus")      text("jackpot", "Jackpot " .. arena.data.jackpot)

-- reading (read-only views)
players()   pilot_named("x")   team_score(team)   labels()   now()   setting("GameMode", "Lives")

-- saved data (numbers, strings, booleans, small tables; JSON-encodable)
arena.data.season = 3
top("wins", 10)              -- names + values of the 10 highest pilot data.wins in this arena,
                             -- offline pilots included (read-only, at most 50 rows)
for_each_pilot_data(fn)      -- season reset: every pilot store in this arena; larger one-off
                             -- budget, at most once an hour

command("buy", "Buy an item: ?buy <item>", function(pilot, args) ... end)   -- S3
```

- `pilot.data` is keyed by **account** (`person_id`), not pilot name, so renames and other names
  on one account share it. A pilot without a `person_id` (not logged in to a Foundation
  account) gets a store that isn't saved.
- Saved data is written to SQLite in batches (on change, at most once every 5 seconds per arena,
  and on unload), so a crash loses at most a few seconds.
- Size caps: 64 KB per arena store, 4 KB per pilot per arena. Writes over a cap fail with a
  clear error.

### Storage

- `game.lua` lives in the arena folder (`arenas/<arena>/game.lua`, beside `timers.json`), with a
  draft copy in the draft folder; `?publish` copies it with everything else.
- New table `arena_script_data(arena TEXT, person_id INTEGER NULL, value TEXT /*json*/,
  updated_at)`, one row per arena (`person_id` NULL) and one per account per arena. The draft
  arena has its own rows (`#name`), so testing never touches live credits. Owners can wipe draft
  data from the web page.
- Script on/off and the last 200 log lines per arena are kept for the web page.

### Who can do what (proposed; Chris to confirm)

- **Owner:** edit and publish the script, switch it on or off, wipe draft data, reset live data
  (with a typed confirmation).
- **Co-mods:** switch it on or off and read the log. They can't edit it ("co-mods don't upload").
- **Staff (smod+/sysop):** read any script, `?script off <arena>` as a kill switch, and
  `?scriptinfo` for budgets and errors.
- **Everyone:** can read any public arena's script, in the spirit of "everything is public".

### Web: Script tab in `/arena/me` (S2)

- A code editor with Lua highlighting, line numbers, and errors marked on their line (library
  loaded from the site's allowed sources; builder's call, with a mockup for Chris).
- **Examples** to copy: Streak bonus; Credits and `?buy`; Weekly season ladder; Last team
  standing; Capture bonus that grows.
- **API reference** on one page, generated from the C# bridge so it can't drift.
- **Log:** compile errors, runtime errors with the line, budget warnings, and "switched off
  because …".
- Buttons: Save draft, Test in `#name` (reloads the draft arena), Publish (the existing drafts flow).
- In game: `?script` shows on/off and the last error to the owner and co-mods.

## Phases (each: build → test → merge to main)

| # | Phase | Server restart? |
|---|---|---|
| S0 | **Spike** (throwaway): done 2026-11-30, results below. Runtime: MoonSharp 2.0. | no |
| S1 | **Engine + API + saved data**, drafts and private arenas only: sandbox, budgets, wrappers, event payloads, the actions above, `arena.data` / `pilot.data` by `person_id`, live reload from `game.lua`, `?script` and staff commands. | **yes** (once) |
| S2 | **Web Script tab**: editor, examples, reference, log (design: `2026-12-02-arena-scripting-s2-design.md`). | yes: the Arena Editor files are built into the plugin |
| S3 | **Arena commands + more actions** (`warp`, `prize`, ...) and examples (economy, seasons). | yes, small |
| P1-P3 | **Scripts in public arenas**: only a published, pinned copy; players see and can read it; owner, staff and zone-wide off switches; tighter public limits. Design: `2026-12-04-public-scripts-design.md`, ADR 6. | yes |

## Left to the builder

- Exact budgets, tuned from S1's tests on top of the S0 numbers.
- How payloads map to Lua tables; the editor library; the page layout (mockup for Chris).
- Example scripts' exact content; log retention details.

## Out of scope here, coming later

- **Steam release** of the Dare client (Workshop, Steam login, Steam Datagram Relay): own spec.
- **Community zones** (federated servers sharing Foundation accounts).

## S0 spike results (2026-11-30)

A throwaway console app (MoonSharp 2.0.0 from NuGet, `net9.0`) ran on **.NET 9.0.23 on Linux**
(Docker `mcr.microsoft.com/dotnet/runtime:9.0`, 2 GB memory limit) and on macOS. Numbers below
are from the Linux run; the Mac run agreed within noise.

**Sandbox.** With the module list above, `io`, `os`, `debug`, `package`, `require`, `load`,
`loadstring`, `dofile`, `string.dump`, `dynamic`, `json`, `coroutine`, `collectgarbage`,
`getmetatable`, `setfenv` and the string metatable are all `nil` from a script. The globals left
are `_G _VERSION assert error ipairs math next pack pairs pcall select setmetatable string table
tonumber tostring type unpack xpcall`. (`package` comes in with the basic modules and must be
removed by name; it was.)

**CPU budget (100,000 instructions).** Every one of these stops at exactly the budget, in
2.6–17 ms: `while true do end`, `repeat until false`, `goto` loop, endless tail calls, deep
recursion, `pcall` around a loop (and a loop of `pcall`s), an endless `table.sort` comparator,
an endless `gsub` callback, endless `__index` and `__tostring` metamethods. `pcall` can't catch
the stop. After three stops in a row the same script still runs its other functions with its
globals intact.

**Cost.** The hook adds under 30% to tight loops (50k loop iterations: 6.6 → 8.6 ms on the Mac;
within noise on Linux). A typical kill handler (update a pilot's credits and streak, sometimes
announce) costs **2.6 µs per call**: 50 arenas × 20 events a second = 2.6 ms of main loop per
second. A 64 KB script compiles in 4–5 ms.

**Memory.** Per-call allocation (checked every instruction) stops runaway growth near the 8 MB
cap: doubling a string (8.2 MB), 16 concatenations in one statement (10 MB), growing a table,
`upper()` in a loop, 200 one-MB strings. **Without wrappers, four single library calls blew
through any per-instruction check and threw OutOfMemoryException inside the process** on .NET 9:
`table.concat` of one 1 MB string × 1000, `gsub` with a 100 KB replacement, `string.format`
with 50 × `%s` of 1 MB, and `string.rep(1e9)`. With the wrappers all four stop with a clear
error at 2–7 MB, and `gsub` still gives Lua's results (`%0`–`%9`, table and function
replacements). Kept memory: the reachability walk finds data hidden in closures; for a state of
22,000 small tables it estimated 10.8 MB against a real heap of 41 MB (factor ~4) in 8–13 ms.

**Patterns.** MoonSharp's matcher refuses deep backtracking (`pattern too complex`; it also
refuses `(.-),` on strings longer than ~200 characters, a MoonSharp quirk to note in the
reference), so the classic backtracking blow-ups can't run. But a long plain pattern on a long
string runs in one C# call the hook can't interrupt: 190 classes on 1 MB took **4.0 s**; 64
classes on 4 KB 24 ms, on 16 KB 82 ms. Hence the 2 KB subject / 32-character pattern caps
(worst case a few ms, which also counts against the arena's 20 ms a second).

**Verdict: safe to build S1 on MoonSharp**, provided S1 ships the budget hook, the five library
wrappers and the pattern caps, each with a test from the spike's list.
