---
paths:
  - "src/Dare.Arenas/Web/**"
  - "tests/js/**"
---
# Web tools rules

- Plain browser scripts, no bundler: each IIFE attaches its API to `window`/`globalThis`; `tests/js/*.test.js`
  load them with `require` and test that API. Put logic there, not in DOM handlers, and test it.
- Run `node --test tests/js/*.test.js` (CI uses Node 24; on Node 25 a bare directory argument fails, so pass the glob).
- Shared UI pieces (header, progress popup with Cancel, chat) are reused across pages; don't fork copies.
- Long-running generation or drawing shows the shared progress popup with Cancel.
- The editor never shows solid placeholder blocks for tiles: unknown tiles fall back to standard tiles
  and unused tileset slots are explained (see `docs/requirements.md`).
