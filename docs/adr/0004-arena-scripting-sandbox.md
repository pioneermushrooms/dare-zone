# 4. Arena scripting in sandboxed Lua (MoonSharp)

Status: accepted (2026-11-28)

## Context
Arena owners want game modes beyond the wizard's toggles, but owner code runs inside the zone.

## Decision
Owners write Lua, run by MoonSharp inside the plugin with a restricted global set, instruction and
memory budgets, a per-call time budget, size-capped saved data, and host functions that only *request*
actions the server validates. Details: `docs/superpowers/specs/2026-11-28-arena-scripting-design.md`.

## Consequences
The sandbox limits are security boundaries and are tested; a script that exceeds them is switched off
and the arena keeps running. The same design and tests are the reference for any client-side script host.
