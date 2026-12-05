# 6. Arena scripts run in public arenas only as a published, pinned copy

Status: proposed (2026-12-04; amended 2026-12-04: several scripts per arena, data kept when off;
amended 2026-12-05: no player notice, public scripts on by default)

## Context
Scripts (ADR 4) run only in drafts and private arenas. Owners want them in real public matches,
where the players didn't write or choose the script.

## Decision
A public arena runs `game.lua` only if it was published: `?publish` copies it from the draft (or
the owner publishes it from a private arena) after the same compile check as saving, and the zone
records its hash; any other text doesn't run. Players are not told that a script runs (see the
2026-12-05 amendment below). The owner and co-mods can switch it off, staff can lock it off,
and a zone setting (`PublicScripts`, on by default) stops every public script at once. Public arenas get lower
message and `pay()` limits, and ranked-playlist arenas run no script. The sandbox and budgets are
unchanged.

An arena can run several scripts (up to 8), each with its own on/off toggle, its own sandbox, its own
saved data and its own published, pinned copy; events reach them in the arena's script order, and
messages, HUD, `pay()` and script time are one budget per arena. Switching a script off, by any path,
never deletes its saved data: switching it on again resumes with it. Deleting a script's data is a
separate action that warns what goes, needs `<arena>/<script>` typed when the data is the only copy or
large, offers a download first, and is backed by a 7-day copy staff can restore.
Details and phases: `docs/superpowers/specs/2026-12-04-public-scripts-design.md`.

**Amendment, 2026-12-05 (product owner).** No player notice: players aren't told on entry that an
arena runs a script, and nothing player-facing is a requirement for public scripts. "Players don't
need to know a script is running or not; they should just be interested in playing." Public scripts
are on as the zone's staff choose (`PublicScripts` stays on by default), and an owner runs one the
same way they build anything else: draft it, work on it, publish it and switch it on when it's ready;
if it breaks, switch it off and fix it. P2 (#48) is no longer a prerequisite for public scripts.

**Amendment, 2026-12-05, Script tab.** The product owner found the tab's arena privacy switch read as the script's
power switch. The Script tab therefore lists the arena's scripts, each with one On/Off switch meaning "this script
runs in this arena"; the arena's public/private setting stays on Overview only. In a public arena the owner's On
publishes the copy the arena has (the same compile check as Save) and runs it, so "only a published copy runs"
still holds: switching on is one more way to publish. A co-mod can switch on only a copy that is already published.

## Consequences
Publishing a script is the same act as publishing a map or settings, so there is one path to learn.
A file changed outside the publish path stops until the owner switches it on again, which re-checks
and re-pins it (that copy is then the published one). Players get
no notice, so whether a script runs is the owner's and staff's business (2026-12-05). The zone-wide switch gives
staff a single lever if a sandbox problem is ever found. Several scripts per arena means per-script
data and state in the store (today they are per arena) and a Script tab that lists scripts; an
arena's existing `game.lua` carries over as the script `game`. Owners can switch scripts off freely,
since that never costs them a season's data.
