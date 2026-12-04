# 6. Arena scripts run in public arenas only as a published, pinned copy

Status: proposed (2026-12-04)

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
unchanged. Details and phases: `docs/superpowers/specs/2026-12-04-public-scripts-design.md`.

## Consequences
Publishing a script is the same act as publishing a map or settings, so there is one path to learn.
A file changed outside the publish path stops running rather than running untested. Readable
scripts and the entry line make a scripted arena visible to players. The zone-wide switch gives
staff a single lever if a sandbox problem is ever found.
