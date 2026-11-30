# Game mode — Phase 5: screen designer, looks, timers on the map (approved by Chris, 2026-11-30)

Parent design: `2026-11-27-game-mode-wizard-design.md` (Phase 5 row, "Map editor" Screen toggle, "Canned timer
designs"). Builds on the live HUD (`2026-11-28-live-hud-timers-design.md`) and Phase 4
(`2026-11-29-game-mode-phase4-rules-design.md`). Mockup shown to Chris on 2026-11-30:
`docs/design/game-mode-phase5-mockup.html` (he liked the concepts; the panel arrangement is a sketch, not signed off
pixel for pixel).

## Intent

Owners should see and arrange what pilots see in a game: where the timers, score line, lives and banners sit on a
player's screen, how they look, and timers or boards placed in the world (a countdown over the base being held).
Chris: "dont worry about og continuum. just worry about our clients." So everything here is drawn natively by our
clients through the Dare HUD (packet 0x3F). No LVZ is generated for game modes.

Chris on 2026-11-30: the concepts are right and **the core game-mode implementation is what matters now**. The looks
need far more artistic value later so the game doesn't look low budget; "if the core sticks, we can revisit redesign
later". He also floated owners designing their own looks per item in the Armory's creative suite, later.

## Goals

1. **Screen designer** in the map editor: a Screen toggle shows a player's screen (640×480, 1024×768, 1920×1080, or
   the owner's window) with a faint HUD. Every HUD item the arena shows is listed and dragged onto it. Guides line
   items up with the screen's centre and edges and the HUD's parts; each item is saved as one of the 12 anchors plus an
   offset, so it stays put at other sizes. A side box edits the selected item's look, size, colour and (for timers)
   who sees it.
2. **The built-in items become placeable and styleable**: round clock, flag hold, score line, your lives, base holds,
   banners. Today they are fixed at top centre in the zone code.
3. **Ready-made looks drawn by our client**: Plain (today), Digital, Big centre countdown, Bar, Ring for timers; Plain,
   Pop, Strip for banners.
4. **Timers and boards on the map**: an owner drops a timer or a board onto a map spot or onto a label (a base); pilots
   see it in the world, moving with the map.

## Non-goals

- LVZ for game modes (`gamemode.lvz`, ids 2000–2999 stay reserved and unused). The stock LVZ images and the map
  editor's LVZ panel stay as they are, for decoration.
- Continuum: it keeps getting arena messages only.
- Final art. Phase 5's looks are a working first pass, built so redrawing them later touches only the client.
- Custom looks from the Armory (later; see "Later").
- Timer logic (events, end actions): unchanged, still the Timers panel.

## Anti-goals

- Breaking live arenas: an arena without `hud.json` must look exactly as it does today, and an existing
  `timers.json` must keep working unchanged.
- An older client drawing something wrong: new looks must fall back to Plain, new message kinds must be ignored.
- A designer that lies: where the designer puts an item must be where our client draws it (same anchors, same box
  sizes within a few pixels at the preset sizes).

## Approaches (Chris picked A, 2026-11-30)

- **A (picked): keep each part where it lives, plus one new layout file.** Owner timers keep position and look in
  `timers.json`; the designer edits those fields through the existing API. A new per-arena `hud.json` holds the
  built-in items' placement and looks and the map objects. The protocol's style byte carries the look; map objects get
  two new message kinds. Two files to keep in step, but no migration and the Timers panel keeps working.
- **B: one file for all placement.** Move position and look out of `timers.json` into `hud.json`. Tidier for Phase 6
  sharing, but migrates live arenas' timers and changes the Timers panel the Phase 6 session also edits.
- **C: map objects through the existing messages with a special "map" anchor.** Fewer message kinds, but an older
  client would draw them at a screen anchor with a huge offset instead of ignoring them.

## Protocol (Dare HUD, version stays 1)

Zone: `src/Dare.Arenas.Core/DareHud.cs`. Client: oss-client `crates/oss-client/src/game/dare_hud.rs`.

**Style byte = look × 2 + large.** Today 0 = small, 1 = large; that stays exactly true (Plain). Older clients read
"1 = large, anything else small", so a new look shows as Plain on them.

| Look | Timer styles | Banner styles |
|---|---|---|
| 0 Plain | 0 / 1 | 0 / 1 |
| 1 Digital | 2 / 3 | — |
| 2 Big centre countdown | 4 / 5 | — |
| 3 Bar | 6 / 7 | — |
| 4 Ring | 8 / 9 | — |
| 5 Pop (banner) | — | 10 / 11 |
| 6 Strip (banner) | — | 12 / 13 |

Text lines (`05`, score line, lives, boards) use Plain or Digital.

**Full length for Bar and Ring.** `01` timer set gets a u32 `total ms` appended after the label (older clients stop
reading after the label, so it's safe). 0 = unknown: the client uses the time left when it first saw the timer.

**New message kinds** (sharing the id space; `02` clears any id):
- `06` **map timer set**: id u8, flags u8 (as `01`), ms u32, x u16, y u16 (map pixels, the item's centre),
  style u8, rgba u32, label, total ms u32.
- `07` **map board set**: id u8, x u16, y u16, style u8, title (u8 length + UTF-8, may be empty), line count u8
  (≤ 4), then per line rgba u32 + text. Each line has its own colour, so a score board shows each team in its colour.
- `03` **banner** gets an optional tail: anchor u8, dx i16, dy i16. Without it (older zones) the client draws it where
  it does today (centre, 30 % down); older clients ignore the tail.

Team colours (my call): freq 0–3 use `labels-layer.js` `TEAM_COLORS` (Red, Blue, Green, Yellow), copied into Core;
freq 4 and up are white.

Ids: built-ins 1–8 (as today), owner timers 16–31 (as today, `HudTimerSet.HudId`), map objects 128–191.

The hello's capability bits gain `CapMap = 8`; the zone sends `06`/`07` only to clients that set it, and sends the
`total` tail always.

## Looks (client)

All in one place on the client (a `looks` module next to `dare_hud.rs`), one function per look, given the box, value,
total, colour and size. That's the piece the later redesign replaces.

- **Plain**: today's drawing (label over time, HUD font).
- **Digital**: seven-segment digits drawn from line segments with a soft glow, in the item's colour; `m:ss`.
- **Big centre countdown**: draws nothing until the last 10 s, then a huge whole-second number at its place (default
  screen centre) that pops in each second; "GO!" for one second at zero.
- **Bar**: label and time above a bar that empties from full (`total`) to zero.
- **Ring**: a circle that empties clockwise, time in the middle.
- **Pop** banner: scales in over 0.2 s, holds, fades. **Strip** banner: a full-width band in the colour, sliding in
  from the left, text centred.
- The last-10-seconds red stays for Plain and Digital.

Map objects draw the same looks at their world position (converted to screen the way `lvz.rs` places map objects),
only when on screen.

## Zone

- **`hud.json`** in `arenas/<arena>/`, read on Create, ConfChanged and after the API writes it (like `timers.json`).
  Missing or broken: today's layout (a broken file logs a warning, as timers do).
  ```json
  { "v": 1,
    "items": {
      "round":    { "show": true, "anchor": 6, "dx": 0, "dy": 0,  "style": 0, "colour": "#ffffff" },
      "flaghold": { ... }, "score": { ... }, "lives": { ... },
      "bases":    { ... },             // the first base hold; others stack 30 px below
      "banner":   { "anchor": 1, "dx": 0, "dy": -96, "style": 1, "colour": "#ffd84a" },
      "timer:hold": { "show": false } },          // hide an owner timer from the screen (map only)
    "map": [
      { "id": "m1", "show": "bases", "at": { "label": "Base 1" }, "style": 8, "colour": "team" },
      { "id": "m2", "show": "score", "at": { "x": 8192, "y": 8192 }, "style": 0, "colour": "#ffffff" },
      { "id": "m3", "show": "timer:hold", "at": { "label": "Base 1" }, "style": 8 } ] }
  ```
  - `items` keys missing = today's defaults. `colour` may be `"team"` (the team the item is about, else white).
    Fixed colours are kept where they mean something today (the flag-hold gold) unless the owner sets one.
  - `map` (at most 16): `show` is `round`, `score` (a board, one line per team), `bases` (the hold countdown of the
    base at that label, shown only while it runs), or `timer:<id>` (an owner timer, shown while it runs).
    `at` is a label name (resolved to its centre from the map's labels, `MapLabels`) or map pixels. A label that
    doesn't exist: the object is skipped and the API save says so. `bases` needs `at.label` naming a `base` label
    that gets a hold (today the first four, `MaxHolds`); the API refuses anything else.
  - An item shown on the map **also stays on the screen** unless the owner hides it there (my call: the mockup
    showed both). Built-ins hide with `show: false`; an owner timer hides with an `items` entry `"timer:<id>":
    { "show": false }`, so `timers.json` gains no field. The screen-side `bases` entry styles all stacked holds.
- **Built-ins read their place from `hud.json`**: `ShowBuiltIn`, `ShowText`, `ShowTextTo` and `HudBanner` take
  anchor/offset/style/colour from the arena's layout instead of the constants (`TopCentre`, `ScoreDy`, `HoldDy`, ...).
  `show: false` hides the item on our clients only; arena messages are unchanged.
- **Map objects** are sent with the item they mirror (start, update, clear), and in `SendHudState` to a client that
  just said hello. Team-only timers stay team-only on the map too.
- **`timers.json`** style range grows from 0–1 to 0–9 (`HudTimers.Parse`) and `total` is sent.
- **API**: `GET/POST /api/gamemode/hud?arena=` in `GameModesApi.cs`, same rights and checks as
  `/api/gamemode/timers` (owner or co-mod), validates and writes `hud.json`, then `ReloadHud(arena)`.
- Core (pure, tested): `HudLayout.Parse` (defaults, ranges, label resolution given a label list), the style byte
  helpers, the new `DareHud` messages.

## Site

- **Map editor, new "HUD" panel** (`hud-layer.js`, mounted from `editor.js` like `labels-layer.js`, a section in
  `map.html` next to `#labelspanel`):
  - **Screen** toggle: a player's screen over the map with the faint HUD and the size picker. Uses `lvz-screen.js`'s
    pure geometry (`hud`, `anchors`, `guides`, `snapBox`) rather than its image-object view. A Dare HUD item has one
    anchor (its box's top-centre sits at anchor + offset, as the client draws it), so the panel picks the anchor the
    guides lined it up with, else the nearest of the 12.
  - The list: the built-in items and the arena's owner timers. Drag to place; arrows nudge; the side box edits look,
    size, colour, shown/hidden (built-ins), team (timers, as in the Timers panel).
  - **Map view** (toggle off): drop a timer or board onto the map or onto a label; drag to move; Del removes.
  - **Save** writes `hud.json` (`/api/gamemode/hud`) and, when owner timers moved or changed look,
    `timers.json` (`/api/gamemode/timers`). To not lose someone else's edit, it re-fetches the list just before saving
    and changes only anchor, dx, dy, style and colour of the timers it moved, by id (a timer deleted meanwhile is
    skipped and the panel says so). They save live like the Timers panel today (no publish step), and the panel
    says so.
  - Banners are an item too: dragged to a place, with a look and colour.
  - Item box sizes in the designer come from the client's font and look sizes, written down once in `hud-layer.js`
    and tested against the client's numbers.
- **Timers panel** (`gamemode-timers.js`): the Large/Small picker becomes Look + Size (style 0–9), and a "Place it on
  the screen" link opens the map editor's HUD panel. Position dropdown stays.

## Coordination

- `auto-tiler` owns the map editor's rail; `tile-editor` owns `lvz-screen.js` and the LVZ panel. Message both before
  touching their files; the plan is to add a new panel and only read `lvz-screen.js`'s exports. If a geometry helper
  is missing there, ask tile-editor to add it or add it with their OK.
- `gamemode-phase6` also edits `gamemode.js`/`gamemode-rules.js`; Phase 5 stays out of those except, if needed, one
  line linking to the HUD panel. Merge `main` often.
- Phase 6 sharing: a shared game mode will need to carry `hud.json` and the timers; noted for that session.

## Testing

- Core: `HudLayout.Parse` (defaults when missing, ranges, labels, map cap), `DareHud` byte layouts for `01` with
  total, `06`, `07`; built-ins using the layout.
- JS (`node --test tests/js/*.test.js`): hud-layer pure part (anchor choice, offsets round trip, box sizes, save
  payloads), the Timers panel's style mapping.
- Client (`cargo test`): parsing `06`/`07` and the total tail, older-style fallback, each look's geometry where it's
  pure (bar fill, ring angle, big-centre visibility, digital segments).
- Local zone: an arena with a moved score line, a Digital round clock, a ring over a base during a hold and a score
  board; checked in the browser client and with oss-bot's `dare hud` log.

## Shipping

One zone restart (plugin change; only with nobody online, after Chris's OK) and one client deploy, both through the
guarded scripts. Arenas without `hud.json` behave exactly as today.

## Later

- Redesign the looks with far more artistic value (Chris), in the client's looks module.
- Owner-designed looks per item in the Armory's creative suite: a look becomes "one of the stock list or an Armory
  item", sent to the client as an id it fetches like other Armory art.

## Left to the builder

Exact pixel sizes, glow, animation timings and colours of each look (first pass only); the panel's layout following
`labels-layer.js`; how map-view drag works (following the labels and LVZ map placement); message wording.
