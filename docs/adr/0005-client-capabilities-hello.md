# 5. Extended client features through a capability hello

Status: accepted (2026-11-28)

## Context
The zone serves Continuum, stock clients and our own client. Extra features (live HUD timers, zone
tables) must not break the others.

## Decision
Our client says hello on game packet type `0x3F` (unused by SubspaceServer and below the `0x40` limit it
accepts from clients); the zone replies on `0x3F` and only then sends extended data. Clients that never
say hello play as before.

## Consequences
Every extension is opt-in per client. A standard protocol-wide extension packet may replace this later;
until then new features use the same hello.
