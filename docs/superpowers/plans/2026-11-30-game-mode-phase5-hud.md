# Game mode Phase 5 (screen designer, looks, timers on the map) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Owners place and style every Dare HUD item on a mock player screen, pick ready-made looks our client draws, and put timers and boards on the map.

**Architecture:** Zone reads a new per-arena `hud.json` (placement and looks of built-ins, map objects) next to `timers.json`; the Dare HUD protocol carries the look in the style byte, a `total` tail for bars and rings, a banner place tail, and two new kinds (`06` map timer, `07` map board). The client draws each look in one `looks.rs` module. The site gets a HUD panel in the map editor (`hud-layer.js`) using `lvz-screen.js` geometry.

**Tech Stack:** C# (.NET, SubspaceServer plugin, xUnit), vanilla JS UMD modules (`node --test`), Rust (oss-client, `cargo test`).

**Spec:** `docs/superpowers/specs/2026-11-30-game-mode-phase5-hud-design.md` (read it first; this plan argues from it).

## Global Constraints

- Arenas without `hud.json` look exactly as today: same anchors (6), dy (round 0, flag hold 18, score 40, lives 56, holds 74 + 30·i), styles and colours.
- Style byte = look × 2 + large. Looks: 0 Plain, 1 Digital, 2 Big centre, 3 Bar, 4 Ring, 5 Pop (banner), 6 Strip (banner). Timers 0–9, banners 0–1 and 10–13, texts/boards 0–3.
- Ids: built-ins 1–8, owner timers 16–31 (unchanged), map objects 128–191 (`128 + index` in `hud.json` `map`).
- Strings ≤ 64 UTF-8 bytes (existing `Utf8` cut). Board ≤ 4 lines.
- `CapMap = 8`; `06`/`07` only to clients whose hello set it. The `total` tail and banner tail go to every client.
- Team colours freq 0–3 (from `labels-layer.js` `TEAM_COLORS`): `#f87171`, `#60a5fa`, `#4ade80`, `#facc15`; freq ≥ 4 white.
- `hud.json` `map` at most 16 objects; `bases` map objects must name a `base` label among the first four (`MaxHolds`).
- No LVZ generation. Don't edit `lvz-screen.js`, `lvz-layer.js` or the rail without the owning session's OK (tile-editor `local_fede0c63-145d-4f5a-8de4-ea21f21e7f48`, auto-tiler `local_55a9a3ec-715a-4fa5-9637-90da1b09e72b`). Stay out of `gamemode.js`/`gamemode-rules.js` (gamemode-phase6).
- Text into the DOM with `textContent` only.
- Client repo: worktree `~/oss-src/gamemode-hud` on branch `gamemode-phase5` from `dare/main`; builds against `~/oss-src/oss-core` (on `dare/netcode-precision-dev9`, don't switch it).

## Review Focus

1. A `hud.json` naming a label that a later map edit removed — the arena must still load, skip that object, log once; test in Task 3 (`Parse_SkipsMissingLabel`).
2. An owner timer hidden from screen (`timer:<id>` show false) that's also on the map — the map copy must still start/stop with it; test in Task 4 is the local-zone check line, and in Task 3 (`Parse_TimerHide`).
3. A client that joins mid-hold must get the map ring and board too (`SendHudState`); Task 4 step "hello state".
4. Bar/Ring when `total` is 0 or smaller than ms left (older zone, or timer restarted) — fill clamps to 0..1, uses first-seen ms; test in Task 7 (`bar_fill_clamps`).
5. The designer saving owner timers after someone deleted one in the Timers panel — skip it and say so, never resurrect it; test in Task 8 (`mergeTimers skips deleted`).

---

### Task 1: Core protocol additions (`DareHud`)

**Files:**
- Modify: `src/Dare.Arenas.Core/DareHud.cs`
- Test: `tests/Dare.Arenas.Tests/DareHudTests.cs`

**Interfaces:**
- Produces:
  - `const ushort CapMap = 8;`
  - `enum HudLook : byte { Plain, Digital, BigCentre, Bar, Ring, Pop, Strip }`
  - `static byte Style(HudLook look, bool large)` → `(byte)((byte)look * 2 + (large ? 1 : 0))`
  - `TimerSet(byte id, bool paused, bool countsUp, uint ms, byte anchor, short dx, short dy, byte style, uint rgba, string label, uint totalMs = 0)` — appends u32 `totalMs` after the label.
  - `Banner(ushort ms, byte style, uint rgba, string text, (byte Anchor, short Dx, short Dy)? place = null)` — appends anchor u8, dx i16, dy i16 when `place` is set.
  - `MapTimerSet(byte id, bool paused, bool countsUp, uint ms, ushort x, ushort y, byte style, uint rgba, string label, uint totalMs)` — kind 6, layout per spec.
  - `MapBoard(byte id, ushort x, ushort y, byte style, string title, IReadOnlyList<(uint Rgba, string Text)> lines)` — kind 7; at most 4 lines (extra dropped); each text through `Utf8`.
  - `static uint TeamRgba(int freq)` — the four team colours, else `0xFFFFFFFF`.

- [ ] **Step 1: Write failing tests** in `DareHudTests.cs`: `TimerSet_AppendsTotal` (bytes after the label = `totalMs` LE; length = 23 + label); `Style_LookTimesTwoPlusLarge` (`Style(Ring, true) == 9`, `Style(Plain, true) == 1`); `Banner_PlaceTail` (no place → length 10 + text, as today; place → +5 bytes, anchor then dx/dy LE); `MapTimerSet_Layout` (b[1]==6, x/y LE at offsets 8 and 10, style at 12, total at the end); `MapBoard_Layout` (b[1]==7, title, count, per-line rgba then text; 5 lines in → count 4); `TeamRgba_FourThenWhite`.
- [ ] **Step 2: Run** `dotnet test tests/Dare.Arenas.Tests --filter DareHudTests` — expect the new ones to FAIL (compile errors).
- [ ] **Step 3: Implement** the members above; keep existing call sites compiling via defaults. Update the class doc comment with `06`, `07` and the tails.
- [ ] **Step 4: Run** the same filter — PASS, and the old DareHud tests still pass.
- [ ] **Step 5: Commit** `Dare HUD: looks in the style byte, total tail, banner place, map timer (06) and board (07)`.

### Task 2: Timer looks in `timers.json`

**Files:**
- Modify: `src/Dare.Arenas.Core/HudTimers.cs` (style clamp `0, 1` → `0, 9`; doc comment)
- Test: `tests/Dare.Arenas.Tests/HudTimersTests.cs`

**Interfaces:**
- Produces: `TimerDef.Style` in 0–9; `HudChange.Left` unchanged. Callers send `totalMs = Seconds * 1000`.

- [ ] **Step 1: Failing test** `Parse_KeepsLookStyles`: `"style": 8` parses to 8; `"style": 42` clamps to 9; missing → 1.
- [ ] **Step 2: Run** `dotnet test tests/Dare.Arenas.Tests --filter HudTimersTests` — FAIL.
- [ ] **Step 3: Change the clamp.**
- [ ] **Step 4: Run** — PASS.
- [ ] **Step 5: Commit** `Game mode timers: any look (style 0-9)`.

### Task 3: `HudLayout` (parse `hud.json`)

**Files:**
- Create: `src/Dare.Arenas.Core/HudLayout.cs`
- Test: `tests/Dare.Arenas.Tests/HudLayoutTests.cs`

**Interfaces:**
- Consumes: `MapLabel(string Name, string Kind, short? Team, int? Index, int X, int Y)` — X/Y are -1 for bases and areas, so Parse also takes `Func<string, (int X, int Y)?> centreOf` (label name → its centre in map pixels; Task 4 supplies it). Point labels use `X*16+8, Y*16+8` when X ≥ 0.
- Produces:
  - `sealed record HudPlace(bool Show, byte Anchor, short Dx, short Dy, byte Style, uint? Rgba, bool TeamColour)` (`Rgba` null = the item's built-in colour).
  - `enum HudMapShow { Round, Score, Bases, Timer }`
  - `sealed record HudMapObject(byte HudId, string Id, HudMapShow Show, string? TimerId, string? BaseLabel, ushort X, ushort Y, byte Style, uint? Rgba, bool TeamColour)`
  - `sealed class HudLayout { IReadOnlyDictionary<string, HudPlace> Items; IReadOnlyList<HudMapObject> Map; HudPlace Place(string key, HudPlace builtIn); bool ShowsTimer(string timerId); static HudLayout Default; static HudLayout Parse(string? json, IReadOnlyList<MapLabel> labels, Func<string, (int X, int Y)?> centreOf, out IReadOnlyList<string> problems); }`
  - Item keys: `round`, `flaghold`, `score`, `lives`, `bases`, `banner`, `timer:<id>`. `Place(key, builtIn)` returns the parsed entry with missing fields taken from `builtIn`.
  - `colour`: `"#rrggbb"` → `0xRRGGBBFF`; `"team"` → `TeamColour = true`.
  - Style clamps: items `round`/`flaghold`/`bases`/`timer:*` 0–9, `score`/`lives` 0–3, `banner` 0–1 or 10–13 (else 1), map timers 0–9, boards 0–3.

- [ ] **Step 1: Failing tests:** `Parse_NullIsDefault` (Map empty, `Place("score", b) == b`); `Parse_MergesItemFields` (`{"items":{"score":{"anchor":1,"dy":-20}}}` keeps builtIn style/colour); `Parse_TeamColour`; `Parse_TimerHide` (`ShowsTimer("hold") == false` when `"timer:hold":{"show":false}`, true otherwise); `Parse_MapByLabelAndPixels` (label centre resolved; pixels kept; HudIds 128, 129); `Parse_SkipsMissingLabel` (object dropped, problem text names the label); `Parse_BasesNeedsBaseLabel` (pixels or a `flag` label → dropped with a problem; fifth base → dropped); `Parse_MapCap16`; `Parse_BrokenJson` (Default + one problem).
- [ ] **Step 2: Run** `dotnet test tests/Dare.Arenas.Tests --filter HudLayoutTests` — FAIL.
- [ ] **Step 3: Implement** with `System.Text.Json` like `HudTimers.Parse`; reuse its colour parsing (make `HudTimers.Colour` internal if needed).
- [ ] **Step 4: Run** — PASS.
- [ ] **Step 5: Commit** `Game mode HUD layout: hud.json (places, looks, map objects)`.

### Task 4: Zone uses the layout and sends map objects

**Files:**
- Modify: `src/Dare.Arenas/ArenaOwnership.Hud.cs`, `ArenaOwnership.Rules.cs` (score, lives, holds), `ArenaOwnership.FlagHold.cs` (round, flag hold, banners), `ArenaOwnership.KingReward.cs` (banner), and wherever `LoadHudTimers` is called on Create/ConfChanged (add `LoadHudLayout`).

**Interfaces:**
- Consumes: Task 1–3 members.
- Produces: `internal const string HudFile = "hud.json";` `private void LoadHudLayout(Arena arena)`; `internal void ReloadHudLayout(string arenaName)`; `private HudLayout LayoutOf(Arena arena)` (Default when none). The arena's labels: `RulesState.Labels` (reload the layout at the end of `LoadRuleLabels`). `centreOf(name)`: `_rulesMap.FindRegionByName(arena, name)`, then the mean of the tiles where `ContainsCoordinate` is true (scan 1024×1024 once per load, cached per arena and name; `MapRegion` exposes no rectangles), ×16 + 8.

- [ ] **Step 1: Built-ins read their place.** `ShowBuiltIn`, `ShowText`, `ShowTextTo`, `HudBanner` take an item key; each call site passes its key and today's values as the built-in `HudPlace` (`round`: anchor 6, dy 0, style 0, white; `flaghold`: dy 18, style 1, gold `0xFFD84AFF`; `score`: dy 40, style 0; `lives`: dy 56, style 0; `bases`: dy 74 + 30·i applied after the place, style 0, gold; `banner`: style 1, gold, no place → no tail). `Show == false` → don't send to our clients (and clear if shown). `TeamColour` → `DareHud.TeamRgba` of the team the item is about (holder for holds/flag hold, else white). Store the resolved anchor/dx in `HudTimer`/`HudText` (add `Dx`, use `Anchor` instead of `TopCentre`).
- [ ] **Step 2: Owner timers.** Send `totalMs = Seconds*1000`; skip the screen send when `!LayoutOf(arena).ShowsTimer(d.Id)`.
- [ ] **Step 3: Map objects.** One helper `SyncMapObjects(Arena arena)` that, for each `HudMapObject`, decides what should show now (round clock running; score line text present → board lines per team with `TeamRgba`; the hold of `BaseLabel` running; owner timer running) and sends `06`/`07`/`02` only on change, only to `_hudPlayers` with `CapMap` (keep caps per player: change `_hudPlayers` to `Dictionary<Player, ushort>`). Team-only timers stay team-only. Call it wherever the mirrored item changes (`ShowBuiltIn`, `ClearBuiltIn`, `ShowText`, `ClearText`, `ApplyHudChanges`) and when the layout loads.
- [ ] **Step 4: Hello state.** `SendHudState` also sends the map objects showing now (and respects `ShowsTimer`).
- [ ] **Step 5: Build and run all zone tests** `dotnet build src/Dare.Arenas && dotnet test tests/Dare.Arenas.Tests` — PASS, no new warnings. RoundRules/Rules tests that assert default HUD output still pass unchanged (anti-goal: no `hud.json` = today).
- [ ] **Step 6: Commit** `Game mode HUD: built-ins placed and styled by hud.json; timers and boards on the map`.

### Task 5: `/api/gamemode/hud`

**Files:**
- Modify: `src/Dare.Arenas/Web/GameModesApi.cs` (route next to `/api/gamemode/timers`; `HudPath(arena)` beside `TimersPath`)
- Test: the existing API tests pattern if `GameModesApi` has one (`grep -l "gamemode/timers" tests/`); otherwise covered by Task 11.

**Interfaces:**
- Produces: `GET /api/gamemode/hud?arena=` → `{ ok, arena, hud: <raw json object or {}>, labels: [{name, kind, team}] , problems: [] }`; `POST {arena, hud:{...}}` → validates with `HudLayout.Parse` against the arena's published map labels (`MapLabels.Read` of the arena's `.lvl`; `centreOf` returns (0,0) for any known label here, since the API only needs to know the label exists), writes atomically (tmp + move; `{}`/empty → delete), calls `_m.Ownership.ReloadHudLayout`, replies `{ ok, message: "Saved." | "Saved; skipped: …", problems }`. Rights and size limit exactly as the timers routes. Labels come from the arena's `.lvl` via `MapLabels` (same reader the zone uses).

- [ ] **Step 1:** Implement both handlers mirroring `ArenaTimersGet`/`ArenaTimersSaveAsync`.
- [ ] **Step 2:** `dotnet build` and `dotnet test tests/Dare.Arenas.Tests` — PASS.
- [ ] **Step 3: Commit** `Game mode HUD API: GET/POST /api/gamemode/hud`.

### Task 6: Client parses the new messages

**Files (oss-client, `~/oss-src/gamemode-hud`):**
- Modify: `crates/oss-client/src/game/dare_hud.rs`, `crates/oss-session/src/lib.rs` (`dare_hello_bytes` caps 7 → 15; its test)

**Interfaces:**
- Produces in `DareHud`: `Timer { …, total: f32, look: u8 }` (`look = style / 2`, `large = style & 1 == 1`; total from tail, else the first-seen ms); `Banner { …, look, place: Option<(u8, i16, i16)> }`; `Text { …, look }`; `MapTimer { label, at, counts_up, paused, x: f32, y: f32, look, large, rgba, total }`; `MapBoard { x, y, look, large, title, lines: Vec<([f32;4], String)> }`; maps `map_timers: BTreeMap<u8, MapTimer>`, `boards: BTreeMap<u8, MapBoard>`; `02` removes the id from all four maps; `04` clears all. Test accessors `#[cfg(test)] fn map_lines(&self, now) -> Vec<(u8, String, String)>` and `fn boards(&self) -> Vec<(u8, Vec<String>)>`.

- [ ] **Step 1: Failing tests:** `total_tail_is_read_and_optional`; `style_gives_look_and_size` (9 → Ring large; 1 → Plain large); `banner_place_tail`; `map_timer_counts_down`; `map_board_lines_and_colours`; `clear_removes_map_items`; `short_06_07_change_nothing`; `hello_says_map` (`dare_hello_bytes() == [DARE_HUD, 1, 15, 0]`).
- [ ] **Step 2: Run** `cargo test -p oss-client dare_hud` and `cargo test -p oss-session hello` — FAIL.
- [ ] **Step 3: Implement** parsing (`Rd` gains `fn rest_u32(&mut self) -> Option<u32>` returning None at end for the optional tails).
- [ ] **Step 4: Run** — PASS; whole `cargo test -p oss-client` still passes.
- [ ] **Step 5: Commit** `Dare HUD: looks, totals, banner places, map timers and boards (06, 07)`.

### Task 7: Client draws the looks

**Files:**
- Create: `crates/oss-client/src/game/hud_looks.rs` (register in `game/mod.rs`)
- Modify: `dare_hud.rs` (draw through the looks), `view.rs` `draw_world` (call `s.dare_hud.draw_map(c, ui, r, s.clock)` after the map LVZ layer)

**Interfaces:**
- Produces (pure, tested): `pub fn bar_fill(value: f32, total: f32) -> f32` (clamped 0..1); `pub fn ring_dots(cx, cy, radius, fill, n: usize) -> Vec<(f32, f32, bool)>` (clockwise from 12 o'clock, `bool` = still full); `pub fn big_centre(value: f32) -> Option<String>` (None above 10 s, `"GO!"` for value ≤ 0 within 1 s after zero, else whole seconds rounded up); `pub fn segments(ch: char) -> u8` (7-segment bits a..g for 0–9, colon handled by caller); `pub fn pop_scale(age: f32) -> f32` (0.6→1.0 over 0.2 s); `pub fn strip_x(age: f32, view_w: f32) -> f32` (slides in over 0.25 s).
- Produces (drawing): `pub fn draw_timer(c: &Canvas, r: &mut Renderer, cx: f32, y: f32, look: u8, large: bool, rgba: [f32;4], label: &str, value: f32, total: f32, counts_up: bool)`; `pub fn draw_text(...)`; `pub fn draw_banner(c, r, look, large, rgba, text, age, until, place: Option<(f32, f32)>)`; `pub fn draw_board(c, r, cx, y, look, large, title, lines)`. Shapes from `Canvas::rect` and `glyph`; the colour-blind palette (`access::palette_rgba`) applied as today. Unknown look → Plain.
- `DareHud::draw_map(&self, c: &Canvas, ui: &Canvas, r, now)`: `c.world_to_ui(x, y)`, skip if off screen, draw with `ui` at that point (centred).

- [ ] **Step 1: Failing tests** in `hud_looks.rs`: `bar_fill_clamps` (total 0 → 1.0 at start; value > total → 1.0; negative → 0); `ring_dots_start_at_top_clockwise`; `big_centre_only_last_ten` (10.5 → None, 3.2 → "4", 0.0 → "GO!", -1.5 → None); `segments_of_digits` (8 → 0x7F, 1 → b|c); `pop_and_strip_settle`.
- [ ] **Step 2: Run** `cargo test -p oss-client hud_looks` — FAIL.
- [ ] **Step 3: Implement** the pure functions, then the drawing, then switch `DareHud::draw` to the looks and add `draw_map`. Big centre's default place stays the item's anchor (the zone defaults it to screen centre only if the owner chose it).
- [ ] **Step 4: Run** `cargo test -p oss-client` and `cargo build -p oss-client --target wasm32-unknown-unknown` (or the repo's usual web build check) — PASS.
- [ ] **Step 5: Commit** `Dare HUD looks: digital, big centre, bar, ring, pop and strip banners; map timers and boards drawn in the world`.

### Task 8: `hud-layer.js` pure part

**Files:**
- Create: `src/Dare.Arenas/Web/wwwroot/hud-layer.js` (UMD as `gamemode-timers.js`; global `HudLayer`)
- Test: `tests/js/hud-layer.test.js`

**Interfaces:**
- Consumes: `LvzScreen.anchors(w, h)`, `LvzScreen.hud(w, h)`, `LvzScreen.guides`, `LvzScreen.snapBox` (read only), `GameModeTimers.fromApi`.
- Produces:
  - `LOOKS` = `[[0,"Plain"],[1,"Digital"],[2,"Big centre countdown"],[3,"Bar"],[4,"Ring"]]`, `BANNER_LOOKS` = `[[0,"Plain"],[5,"Pop"],[6,"Strip"]]`; `style(look, large)`, `lookOf(style)`, `largeOf(style)`.
  - `BUILT_INS`: `[{key, name, def: {anchor, dx, dy, style, colour}}]` for round, flaghold, score, lives, bases, banner — defaults exactly as Global Constraints (banner: anchor 1, dy computed so it matches 30 % down at 1024×768).
  - `boxOf(item, sample)` → `{w, h}` from the client's sizes: glyph 8×12 × scale (large timers ×2, banners ×2/×3), label line 12 px, bar 120×10, ring 56; sample text `"12:40"`, `"Red 2 · Blue 1"`.
  - `placeAt(item, x, y, refs)` → `{anchor, dx, dy}`: item box's top-centre `(x + w/2, y)`; anchor = the one the snap lined up with, else the nearest of the 12 by distance; dx/dy clamped −2048..2047. `positionOf(item, refs)` the inverse (top-left of the box).
  - `fromApi(hud)` / `toJson(state)` round trip of `hud.json` (only changed fields written; `show` false kept; `timer:<id>` hide entries).
  - `mergeTimers(fresh, edits)` → `{ list, skipped: [ids] }`: copy only anchor/dx/dy/style/colour from `edits` onto `fresh` by id (case-insensitive); ids missing from `fresh` go to `skipped`.

- [ ] **Step 1: Failing tests:** `style round trip`; `defaults match the zone` (round dy 0 anchor 6 style 0 … holds dy 74); `placeAt/positionOf round trip at 640x480, 1024x768, 1920x1080`; `placeAt picks the nearest anchor when nothing snapped` (box at the bottom-right → anchor 2); `offsets clamp`; `toJson writes only what changed`; `mergeTimers copies only placement`; `mergeTimers skips deleted`.
- [ ] **Step 2: Run** `node --test tests/js/hud-layer.test.js` — FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `node --test tests/js/*.test.js` — PASS.
- [ ] **Step 5: Commit** `Map editor HUD panel: layout model (anchors, boxes, hud.json, timer merge)`.

### Task 9: HUD panel in the map editor

**Before starting:** message tile-editor and auto-tiler (ids in Global Constraints) that a new `#hudpanel` section is added next to `#labelspanel` and `lvz-screen.js` is only read. Wait for no objection only if they reply with one; otherwise go ahead.

**Files:**
- Modify: `hud-layer.js` (`mount(host, { arena, api, mapView })`), `map.html` (section `#hudpanel` after `#labelspanel`; `<script src="/arena/hud-layer.js" defer>` after labels-layer), `editor.js` (mount next to `GameLabels.mount`, line ~489), `Web/WebServer.cs` (route `/hud-layer.js`, add to `GameModeFiles`), `style.css` (a `/* Map editor: HUD panel (hud-layer.js) */` block), `deploy/install-public-site.sh` only if map editor files are listed there (check).

- [ ] **Step 1: Panel:** loads `/api/gamemode/hud` and `/api/gamemode/timers`; lists built-ins and owner timers; Screen toggle draws a canvas over the map with `LvzScreen.drawHud` at the size picker's choice (640×480, 1024×768, 1920×1080, my window), items as boxes with sample text in their look's shape; drag with guides (`guides`/`snapBox`), arrows nudge, Shift no guides; side box: Look, Size, Colour (Team / pick), Shown (built-ins and timers: on/off), Shown to (timers, as Timers panel). Map view: "Add to the map" (Round clock, Score board, Base hold over…, a timer) then click a label or the map; drag moves; Del removes; labels highlighted while placing (read them from the API's `labels`).
- [ ] **Step 2: Save:** POST `hud.json`; if owner timers changed, GET timers fresh, `mergeTimers`, POST; show `problems` and `skipped` in the panel; "Saved; live for pilots now."
- [ ] **Step 3: Check in the browser** against a local site (Task 11 setup): drag score line to top-left, switch 640×480 ↔ 1920×1080, item stays at the same anchor side; save; reload shows the same.
- [ ] **Step 4: Run** `node --test tests/js/*.test.js` and `dotnet build` — PASS.
- [ ] **Step 5: Commit** `Map editor: HUD panel (screen designer for timers, score line, lives, banners; timers and boards on the map)`.

### Task 10: Timers panel looks

**Files:**
- Modify: `src/Dare.Arenas/Web/wwwroot/gamemode-timers.js` (`normal`: style clamp 0–9; the Large/Small select → Look select (`HudLayer`-independent copy of the five timer looks) + Size select; a link "Place it on the screen" → `/arena/map?arena=<arena>#hud`), `tests/js/gamemode-timers.test.js`

- [ ] **Step 1: Failing test:** `keeps look styles` (`normal({style: 8}).style === 8`; 12 → 9); update the existing round-trip expectation only if it fixed style 1.
- [ ] **Step 2: Run** `node --test tests/js/gamemode-timers.test.js` — FAIL.
- [ ] **Step 3: Implement**; `#hud` in the map editor's URL opens the HUD panel (Task 9 handles the hash).
- [ ] **Step 4: Run** `node --test tests/js/*.test.js` — PASS.
- [ ] **Step 5: Commit** `Timers panel: pick a timer's look; link to the screen designer`.

### Task 11: Local zone check

- [ ] **Step 1:** Merge `origin/main` into the zone branch and `dare/main` into the client branch; rerun all three test suites.
- [ ] **Step 2:** Run the local zone the way earlier phases did (see `docs/` local zone notes / Phase 4 plan's local run), with a test arena: CTF or Hold the base, `hud.json` with score at anchor 0, round clock Digital, a Ring over Base 1 (`bases`), a score board at a pixel spot, an owner timer hidden from the screen but on the map, banner Strip.
- [ ] **Step 3:** Connect the browser client (local build of `~/oss-src/gamemode-hud`) and oss-bot; check: items where the designer put them at two window sizes; ring appears over the base only while held and for a pilot entering mid-hold; board colours per team; hidden timer only on the map; arena with no `hud.json` unchanged (compare a screenshot with main). Screenshot results into the notes folder.
- [ ] **Step 4:** Fix anything found (with tests), commit.

### Task 12: Ship to main

- [ ] **Step 1:** Zone: merge `origin/main` into the branch, full tests, `git switch` nothing — merge the branch into `main` from a checkout of main you own (or `git push origin HEAD:main` after a fast-forward check), push.
- [ ] **Step 2:** Client: same with `dare/main`.
- [ ] **Step 3:** Write a hand-over note in the shared notes folder (what's on main, not deployed, needs zone restart + client deploy).
- [ ] **Step 4:** Ask Chris before any deploy.
