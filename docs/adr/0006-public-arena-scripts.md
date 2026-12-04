# 6. Arena scripts run in public arenas only as a published, pinned copy

Status: proposed (2026-12-04; amended 2026-12-04: several scripts per arena, data kept when off)

## Context
Scripts (ADR 4) run only in drafts and private arenas. Owners want them in real public matches,
where the players didn't write or choose the script.

## Decision
A public arena runs `game.lua` only if it was published: `?publish` copies it from the draft (or
the owner publishes it from a private arena) after the same compile check as saving, and the zone
records its hash; any other text doesn't run. Players are told on entry, and anyone can read the
published script and see `?script`. The owner and co-mods can switch it off, staff can lock it off,
and a zone setting (`PublicScripts`) stops every public script at once. Public arenas get lower
message and `pay()` limits, and ranked-playlist arenas run no script. The sandbox and budgets are
unchanged.

An arena can run several scripts (up to 8), each with its own on/off toggle, its own sandbox, its own
saved data and its own published, pinned copy; events reach them in the arena's script order, and
messages, HUD, `pay()` and script time are one budget per arena. Switching a script off, by any path,
never deletes its saved data: switching it on again resumes with it. Deleting a script's data is a
separate action that warns what goes, needs `<arena>/<script>` typed when the data is the only copy or
large, offers a download first, and is backed by a 7-day copy staff can restore.
Details and phases: `docs/superpowers/specs/2026-12-04-public-scripts-design.md`.

## Consequences
Publishing a script is the same act as publishing a map or settings, so there is one path to learn.
A file changed outside the publish path stops running rather than running untested. Readable
scripts and the entry line make a scripted arena visible to players. The zone-wide switch gives
staff a single lever if a sandbox problem is ever found. Several scripts per arena means per-script
data and state in the store (today they are per arena) and a Script tab that lists scripts; an
arena's existing `game.lua` carries over as the script `game`. Owners can switch scripts off freely,
since that never costs them a season's data.
