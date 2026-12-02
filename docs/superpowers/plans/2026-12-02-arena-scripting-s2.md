# Arena scripting S2 (Script tab) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The Arena Editor gets a Script tab where an owner writes, saves, switches on/off and debugs an arena's `game.lua`, with examples and an API reference, using only the S1 owner API.

**Architecture:** Site-only front end (plain JS modules like `gamemode-timers.js`: a UMD-style file whose pure functions run in `node --test`, plus a `mount(host, { arena, api })` that draws). A home-made editor (textarea under a highlighted `<pre>` overlay with a line gutter). Example scripts are `.lua` files embedded with the site and loaded by the C# tests through the real engine. One small server change: the GET reply gains `role`, `staffLock` and `stats`.

**Tech Stack:** vanilla JS (no build step, CSP `script-src 'self'`), node:test, C#/.NET 9 + xunit, MoonSharp engine from S1.

**Spec:** `docs/superpowers/specs/2026-12-02-arena-scripting-s2-design.md` (mockup `2026-12-02-arena-scripting-s2-mockup.html`); parent `2026-11-28-arena-scripting-design.md`.

## Global Constraints

- No third-party code; every script is served by the site itself (`/arena/…`), loaded with `defer` like the others in `src/Dare.Arenas/Web/wwwroot/arena.html`.
- Text goes into the page with `textContent` only (never `innerHTML` with script/log/reference text), as `gamemode-timers.js` does.
- The site talks to the zone only through `/api/arena/script*` (S1). Existing replies: GET `{ok, arena, source, on, enabled, offReason, log}`; POST save `{ok, arena, on, message}` or `{ok:false, message, line}` (compile error, HTTP 200) or 4xx `{ok:false, message}`; POST `/state` `{arena, on}`; POST `/wipe` `{arena, confirm?}` (400 with `confirm` when the target is not a draft); GET `/reference` `{ok, functions:[{name, doc}]}`; 429 on save/state too fast.
- Script ≤ 64 KB (65,536 bytes UTF-8); log is the last 200 lines; the log refreshes every 5 s only while the Script view is shown and the page is visible.
- Owners edit/save/wipe; co-mods see the editor read-only and can switch on/off and read the log; a staff lock disables the switch with its reason.
- Drafts and private arenas only; a public arena shows: "Scripts run in drafts and private arenas. Make this arena private to test a script."
- Phone width: no horizontal page scroll; drawers stack under the editor below 860 px.

## Review Focus

1. A script containing `</script>`, `<img onerror>`, or a log line with HTML: shown as text, never run.
2. Unsaved edits survive closing the tab (localStorage per arena, wrapped in try/catch) and leaving the view with unsaved changes asks first; a successful save clears the stored draft.
3. Very long lines / 64 KB scripts: the overlay stays aligned with the textarea (same font, padding, wrapping off, scroll synced) and typing stays responsive (re-highlight at most once per animation frame).
4. A compile error on line N marks line N and scrolls it into view; clicking `game.lua line N` in the log jumps there; an error without a line shows only the message.
5. Switching arenas in the editor while a save or log refresh is in flight never writes one arena's reply into another arena's view (requests tagged with the arena they were for).

---

### Task 1: Example scripts and the GET reply

**Files:**
- Create: `src/Dare.Arenas/Web/wwwroot/script-examples/streak-bonus.lua`, `kill-credits.lua`, `season-ladder.lua`, `last-team-standing.lua`, `capture-bonus.lua`
- Modify: `src/Dare.Arenas/Dare.Arenas.csproj` (embed `Web/wwwroot/script-examples/*.lua` as `script-examples/%(Filename)%(Extension)`, served at `/arena/script-examples/<file>.lua` — check how the web server maps embedded names to URLs and serve `.lua` as `text/plain; charset=utf-8`)
- Modify: `tests/Dare.Arenas.Tests/Dare.Arenas.Tests.csproj` (copy the `.lua` files to the test output, like `tutorial-vectors`)
- Modify: `src/Dare.Arenas/Web/ScriptsApi.cs` (GET adds `role`: `"owner"`|`"comod"`, `staffLock`: `{by}` or null, `stats`: `{msLastSecond, memory}` or null)
- Test: `tests/Dare.Arenas.Tests/ScriptExamplesTests.cs`

**Interfaces:**
- Produces: the five files above (names fixed; the tab lists them in this order with these titles: Streak bonus · Credits and kill rewards · Weekly season ladder · Last team standing · Capture bonus that grows). Each starts with a `--` comment block: first line is the title, then 1–3 lines of plain-words description, then "Change:" lines naming the numbers an owner would tweak.
- Produces: GET fields `role`, `staffLock`, `stats` (Task 3 reads them).

- [ ] **Step 1: Write the failing test** — `[Theory] Every_example_loads_and_its_handlers_run(string file)`: load each file into an `ArenaScript` with the test FakeScriptHost and an in-memory data store → `Load` returns null; then raise each event the example subscribes to (pilot.killed with two pilots that have PersonIds, flag.captured, team.out, round.won, timer.ended:<name>, and Tick past 60 s and past one week of the injected clock for the ladder) → no log line starts with "game.lua line" (no runtime errors) and the script is still On. Plus `Examples_fit_the_limits`: each file ≤ 8 KB and has the comment header.
- [ ] **Step 2: Run** `dotnet test tests/Dare.Arenas.Tests --filter ScriptExamplesTests` → FAIL (files missing).
- [ ] **Step 3: Write the five examples** using only the S1 API (`ScriptApi.Reference`), Lua 5.2 (no `//`), each under 60 lines, readable by a non-programmer (short names, comments on every block). Season ladder: `arena.data.season`, `pilot.data.wins`, `top("wins", 10)` on a HUD text every 60 s, weekly reset with `for_each_pilot_data` when `now()` passes `arena.data.season_ends`.
- [ ] **Step 4: Add the GET fields**; build the plugin (`dotnet build src/Dare.Arenas -c Release -nologo -v quiet` → 0 errors).
- [ ] **Step 5: Run** the focused test and the full suite → PASS. **Commit** `"Script tab: example scripts (tested through the engine); GET reports role, staff lock, stats"`.

### Task 2: The editor component

**Files:**
- Create: `src/Dare.Arenas/Web/wwwroot/script-editor.js`
- Test: `tests/js/script-editor.test.js`

**Interfaces:**
- Produces (pure, exported for node): `tokens(source) → [{t: "k"|"s"|"c"|"n"|"api"|"x", v: string}]` covering the whole input (concatenating `v` gives back `source`; handles `--` and `--[[ ]]`/`--[==[ ]==]` comments, `'…'`/`"…"` with escapes, `[[…]]` long strings, numbers incl. `0x1F` and `1e3`, Lua 5.2 keywords, and an `api` set passed in); `lineOf(source, offset) → number` (1-based); `offsetOfLine(source, line) → number`; `byteSize(source) → number` (UTF-8 bytes).
- Produces (DOM): `ScriptEditor.create(host, { api: string[], readOnly: bool, onChange(text), onSave() }) → { get value, set value, markLine(n|null), goToLine(n), focus(), setReadOnly(bool) }`. Tab inserts two spaces (Shift+Tab removes up to two at line start), Ctrl/Cmd+S calls `onSave`, the gutter shows line numbers and a red number on the marked line, the marked line gets a red background in the overlay.

- [ ] **Step 1: Write failing tests** in `tests/js/script-editor.test.js`: round-trip `tokens(src).map(x=>x.v).join("") === src` for a 2 KB sample with every construct; classification of `local x = "end" -- end` (k, x, s, c); long string `[[a]]` and comment `--[==[ ]] ]==]`; `0x1F`, `1e3`, `.5`; `api` names only when not followed by `.`/`:` member context is NOT required — any standalone identifier in the set counts; unterminated string runs to end of line; `lineOf`/`offsetOfLine` inverse on CRLF and LF input; `byteSize("é") === 2`.
- [ ] **Step 2: Run** `node --test tests/js/script-editor.test.js` → FAIL.
- [ ] **Step 3: Implement** the pure functions, then the DOM part (overlay `<pre aria-hidden="true">` built from spans with `textContent`; textarea on top with transparent text and visible caret; identical font/padding/`white-space: pre`/`tab-size: 2`; scroll sync; re-highlight in `requestAnimationFrame`; `spellcheck=false`, `autocapitalize=off`). Styles go in `style.css` under `.scripted` (Task 3 adds the rest).
- [ ] **Step 4: Run** → PASS; `node --test tests/js/*.test.js` all pass. **Commit** `"Script tab: a small Lua editor (highlighting, gutter, error line)"`.

### Task 3: The Script tab

**Files:**
- Create: `src/Dare.Arenas/Web/wwwroot/script.js`
- Modify: `src/Dare.Arenas/Web/wwwroot/arena.html` (side link `<a href="#script" data-view="script" data-needs="arena">Script</a>` after Game mode; `<section data-view="script" hidden>` with kicker/h2/intro and `<div id="script" class="scripttab">`; `<script src="/arena/script-editor.js" defer>` and `/arena/script.js`), `app.js` (on showing the view: `ScriptTab.show(arenaInfo)`; on leaving: `ScriptTab.hide()`; give it the current arena name, whether it's a draft, private or public, and an `api` helper the same way the game-mode tab gets them), `style.css`
- Test: `tests/js/script-tab.test.js`

**Interfaces:**
- Consumes: Task 1 GET fields; Task 2 `ScriptEditor`, `byteSize`, `lineOf`.
- Produces (pure, exported): `statusOf(reply) → {kind: "running"|"off"|"staff"|"none", text}`; `errorLine(message) → number|null` (parses `game.lua line N`); `logLines(lines) → [{text, error: bool, line: number|null}]`; `sizeText(bytes) → "3.1 KB of 64 KB"`; `draftKey(arena) → "script-draft:" + arena`; `wipeNeedsConfirm(arena) → !arena.startsWith("#")`.
- DOM: the layout of the mockup. Save → POST `{arena, source}`: on `{ok:false, line}` mark the line + show the message; on 429 show its message; on ok show "Saved. Running." / the message, clear the stored draft, refresh GET. Switch on/off → POST `/state`; Reload → POST `/state` with `on:true` (check in `ScriptsApi`/`SetScriptOn` that on:true while on reloads; if not, call it "Switch on" only and say so in the report). Examples drawer: fetch `/arena/script-examples/<file>.lua`; "Use this" replaces the editor text (confirm when dirty). Reference drawer: `/reference` + a static events table (copy the spec's Events table names and fields into script.js as data) + limits list; filter box matches name or doc. Log: every 5 s while shown and `document.visibilityState === "visible"`; error lines clickable (go to line). Wipe: for non-drafts an input that must equal the arena name, sent as `confirm`. Co-mod: editor read-only, Save and Wipe hidden. Staff lock: switch disabled + reason. Public arena: only the note.
- Every request carries the arena it was for; a reply for an arena that's no longer shown is dropped.

- [ ] **Step 1: Write failing tests** for the pure functions (incl. `errorLine("game.lua line 12: x")===12`, `errorLine("busy")===null`, `statusOf({on:false, enabled:false, offReason:"switched off by staff (Dare)", staffLock:{by:"Dare"}}).kind==="staff"`, `sizeText(3174)==="3.1 KB of 64 KB"`, `wipeNeedsConfirm("#race")===false`).
- [ ] **Step 2: Run** `node --test tests/js/script-tab.test.js` → FAIL.
- [ ] **Step 3: Implement** script.js and the page wiring.
- [ ] **Step 4: Run** all node tests and the plugin build → PASS. **Commit** `"Script tab in the Arena Editor"`.

### Task 4: Browser check on a local zone, docs

**Files:**
- Modify: `docs/arena-owners.md` (Scripts section: use the Script tab; how to test; examples), and any fixes the browser check finds.

- [ ] **Step 1:** Copy `~/dare-zone/.local-zone/zone` to the scratchpad, set free ports (game 6420, web 8188) in `conf/global.conf` `[DareArenas]`, install the plugin with `deploy/apply-local.sh <zoneDir> out/modules/Dare.Arenas` after a Release build, run with `DOTNET_ROLL_FORWARD=Major` in the background. Make a test account and a draft (and a private arena). Never touch `~/dare-zone/.local-zone` itself or any live server.
- [ ] **Step 2:** In the built-in browser at `http://127.0.0.1:8188/arena/me#script` check, with screenshots: example → Save → Running; a syntax error → line marked + message; a runtime error in the log → click jumps to the line; switch off/on; reload; reference filter; wipe in the private arena needs the typed name; a co-mod account sees read-only; a public arena shows the note; 375 px width has no horizontal scroll; an HTML/`</script>` string in the script and log shows as text.
- [ ] **Step 3:** Fix what fails (with a test where the logic is pure), update the docs, run all tests, stop the server. **Commit** `"Script tab: browser-checked; owner docs"`.
