---
paths:
  - "src/Dare.Arenas.Core/Scripting/**"
  - "src/Dare.Arenas/ArenaOwnership.Script*.cs"
---
# Arena scripting rules

- Owner scripts are untrusted. The sandbox limits (removed globals, instruction and memory budgets, per-call
  time budget, saved-data size caps) are security boundaries: never loosen one to make a feature or a test
  pass; add a test for every new host function, including the abuse case.
- Script tests must be deterministic: pass `ArenaScript`'s `clock` and its `callMs` test hook instead of wall
  time (measured call time once made the suite flaky on a busy machine).
- Design: `docs/superpowers/specs/2026-11-28-arena-scripting-design.md` and the S2 spec.
