# Arena scripting S2: the Script tab (design, for Chris's approval)

Date: 2026-12-02 · Parent: `2026-11-28-arena-scripting-design.md` (S1 live since 2026-12-02, main d6fb77e).
Mockup: `2026-12-02-arena-scripting-s2-mockup.html` (open it in a browser).

## Goal

An owner writes, tests and fixes an arena script on the site, without anyone touching files:
open the arena in the Arena Editor, go to **Script**, paste an example, change a number, **Save**,
walk into the arena and see it work, read the log if it doesn't.

## Principle: the site is only a window

The Script tab uses the S1 owner API and nothing else (`GET/POST /api/arena/script`,
`POST /api/arena/script/state`, `POST /api/arena/script/wipe`, `GET /api/arena/script/reference`).
No new server logic. If the zone or client is ever rebuilt, a server that answers the same
endpoints gets this page for free, and the Lua engine (Core) carries over as it is.

## Where it lives

- A new **Script** entry in the Arena Editor's side list (after Game mode), for an arena you
  own or co-mod. Same section style as the other views.
- Drafts and private arenas: the full tab. A public arena: a short note, "Scripts run in drafts
  and private arenas. Make this arena private to test a script," with the existing visibility
  switch's link.

## What's on it (see the mockup)

1. **Status bar**: Running / Off (with the reason, e.g. "switched off: used too much time") /
   "Switched off by staff (name)" / "Not saved yet". Buttons: **Switch on/off**, **Reload**.
2. **Editor**: line numbers, Lua colours (keywords, strings, comments, numbers, our API names),
   Tab indents 2 spaces, Ctrl/Cmd+S saves. A compile error from Save marks its line red and
   shows the message under the editor ("game.lua line 12: '=' expected near 'end'"). Size counter
   "3.1 KB of 64 KB".
3. **Save** checks and saves in one step (the server compiles first; nothing is saved if it
   doesn't compile), then the arena reloads the script. "Saved. Running." or the error.
   Unsaved changes are kept in the browser (per arena) so a closed tab doesn't lose work, and
   leaving with unsaved changes asks first.
4. **Examples** (a drawer): Streak bonus · Credits and kill rewards · Weekly season ladder ·
   Last team standing · Capture bonus that grows. "Use this" puts it in the editor (asks first
   if the editor has changes). Each example is a `.lua` file that the C# tests load through the
   real engine, so an example that stops compiling fails the build.
5. **Reference** (a drawer): every function from `/api/arena/script/reference`, with a filter
   box, plus the event list with their fields (from the spec's Events table) and the limits in
   plain words. Generated from the engine, so it can't drift.
6. **Log**: the script's last 200 lines (errors in red, with their line number clickable to jump
   the editor there), refreshed every 5 s while the tab is open. A "Copy log" button.
7. **Saved data**: "Wipe saved data" behind a confirmation. In a private arena you type the
   arena's name (it's the only copy). Drafts: one click + confirm.

Co-mods see the same tab read-only (editor locked, Save hidden); they can switch on/off and
read the log. Staff lock: the switch is disabled with the reason.

## How it's built

- `script.js` (new): the tab. Pure parts (highlighting tokens, line/offset maths, error-line
  parsing, size counting, example list) are exported and tested with `node --test`.
- `script-editor.js` (new): a small editor of our own — a `<textarea>` under a highlighted `<pre>`
  overlay with a line-number gutter. Native undo/redo and text input stay the browser's. No
  third-party library: the site only loads scripts from itself, and it has no build step.
  (Alternative if you prefer: vendor CodeMirror 5 (MIT, ~400 KB, one file + Lua mode) — more
  editing features like bracket matching, bigger download.)
- `script-examples/*.lua` (new): the five examples, embedded like the other site files.
- `arena.html`, `app.js`, `style.css`: the side entry, the section, styles.
- `docs/arena-owners.md`: the Scripts section points at the tab.

## Shipping

The Arena Editor's files are built into the plugin, so S2 ships with a plugin deploy (a short
zone restart), not a site-only publish. (The S1 spec said "no restart" for S2; that was wrong.)

## Not in S2

Arena commands (`command()`), `warp`/`prize`/`set_ship`/`set_team`, LVZ show/hide: S3.
Running scripts in public arenas: after S2 is used for a while (your call).

## Testing

node tests for the pure parts; C# test that every example compiles and runs its top level
through the real engine; a browser check on a local zone copy (save, error line, on/off, log,
examples, reference, wipe confirm, co-mod read-only); a mobile-width check.
