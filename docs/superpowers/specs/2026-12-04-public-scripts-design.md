# Arena scripts in public arenas (P1-P3)

Status: proposed (2026-12-04; amended the same day: several scripts per arena, and saved data is never
deleted by switching off; amended 2026-12-05: no player notice, public scripts on by default). Decision record: `docs/adr/0006-public-arena-scripts.md`.
Builds on `2026-11-28-arena-scripting-design.md` (S0-S2, the sandbox and limits) and
`2026-12-02-arena-scripting-s2-design.md` (the Script tab). "S3" there stays arena commands and
more actions; this is a separate track, named P so the two don't get confused.

## Why

Today a script runs only in a draft `#name` and in a private arena. Owners build game modes with
scripts (credits, streaks, ladders) and want them in real public matches. The sandbox (MoonSharp,
budgets, host calls that only *request* actions) already makes a bad script hurt only its own arena.
What public play adds is other people: pilots who didn't write the script and didn't choose to test
it. So the public rules are about **what** runs (only something that was tested) and **who can stop
it** (owner, staff, and staff for all at once). Players aren't told that a script runs (product owner,
2026-12-05: "players don't need to know a script is running or not; they should just be interested in
playing"). An owner drafts a script, works on it, publishes it and switches it on when it's ready; if
it breaks, they switch it off and fix it.

## The model

Everything below is **per script**: an arena has up to 8 (rule 6), and an arena that has only
`game.lua` today has one script, named `game`.

1. **Only a published script runs in public.** Publishing is the path settings and maps already take:
   `?publish` (or Publish on the web) copies the draft `#foo` to the live arena `foo`. P1 adds the
   draft's scripts to what is copied, each with a check first:
   - the script compiles (the same check as Save), and it is switched on and not staff-locked in the
     draft, so it has run there. A script that fails the check isn't published (the live copy, if
     any, stays as it was) and the owner is told which one and why; the others publish;
   - the zone records each published copy: arena, script name, SHA-256 of the text, who, when.
   The live arena runs a script only when its file's hash is the recorded one for that name. A file
   changed any other way (by hand on the server, an old copy) stops until the owner switches it on
   again, which re-checks and re-pins it; the owner is told why it stopped.
   The web Script tab never saves a public arena's scripts (read-only there once #44 lands; P3 builds
   on it).
   - A script that is in the live arena but no longer in the draft is removed by the publish and
     stops; **its saved data is kept** (rule 7). A draft with no scripts publishes "no scripts".
   - Switching a script On in a public arena (its owner, on the Script tab or `?script on`) publishes the copy
     the arena has, after the same check, and runs it (2026-12-05: the Script tab's one switch per script).
   - An arena with no draft (made private and tested in place): its owner publishes from the Script
     tab while it is private ("Publish scripts for public play"), the same check and hash record per
     script; those scripts then keep running when the arena goes public. Without that, going public
     stops them, as now (their data is kept).
   - The hash is checked whenever a script loads (arena start, recycle, reload, switch on). A running
     script keeps the text it loaded: a file changed by hand is noticed at the next load and then
     stops until the owner switches it on again (re-checked and re-pinned). A re-publish recycles the live arena (as publishing does today), so the new copies
     load with the new hashes; the old scripts stop first and their saved data is flushed and kept.
2. **No player notice** (product owner, 2026-12-05). Players aren't told on entry that an arena runs a
   script, and no player-facing view is required for public scripts to run. The ideas first planned
   for P2 (an entry line, `?script` for anyone, a public read page, a marker on the site's arena list)
   are optional extras, not requirements; any of them can be built later if wanted.
3. **Kill switches.**
   - Owner (and co-mods, as now): each script's toggle on the Script tab, or `?script off <name>`
     (`?script off` alone switches off all of them); it stops at once and its data is kept. Switching
     back on runs that script's published copy again.
   - Staff: the existing staff lock works in public arenas too, per script (`?script off <arena>
     <name>`) or for all of an arena's scripts (`?script off <arena>`); only staff can lift it.
   - Staff, all at once: `[DareArenas] PublicScripts = 0` in the zone config (it is on by default:
     staff decide), and a staff command to flip it while the zone runs. Off means no public arena runs a script; drafts and private
     arenas are untouched.
4. **Tighter limits in public** (on top of every S1 limit, which stay as they are):
   - messages: 3 a second for the whole arena (10 in drafts and private arenas); banners and HUD as
     now;
   - `pay()`: 25,000 points a minute for the whole arena (100,000 elsewhere);
   - no script in an arena that is part of a ranked playlist (`ranked_arenas`): ratings stay fair.
   The step and memory budgets stay per call; three overruns in a minute still switch a script off,
   in public too, with a message to the owner.
5. **Saved data stays per arena and per script.** The draft `#foo` and the live `foo` keep separate
   data: `?publish` copies scripts, never data. One case moves data today and keeps doing so: when a
   draft **becomes** its arena (leftover drafts turn into private arenas at zone start,
   `ArenaStore.MoveScriptRows`), its saved data, on/off state and staff lock move with it so nothing is
   lost; P1 does that per script. Discarding or archiving an arena keeps its scripts' data (staff can
   bring the arena back); no path deletes it except *Delete saved data* (rule 7).
6. **Several scripts per arena, each with its own toggle** (product owner, 2026-12-04). An arena can run, for
   example, a streak bonus, a credits economy and a season ladder side by side, and switch each one
   on or off on its own, instead of one `game.lua` with one switch.
   - **Files and names.** Each script is `scripts/<name>.lua` in the arena's folder; a name is 1-24
     lowercase letters, digits and `-`. An arena's existing `game.lua` becomes the script `game`, its
     saved data and on/off state with it, so nothing running today changes. At most **8 scripts** per
     arena.
   - **Published and pinned per script.** `?publish` carries every script in the draft; each gets its
     own hash record, and each is checked and pinned on its own. A script left out of the draft is
     removed from the live arena on publish, but **its saved data stays** (see 7) and the Script tab
     lists it as "data of a removed script" until it is deleted.
   - **Each script runs in its own sandbox** (its own MoonSharp engine and globals). One script can't
     read or change another's variables, and a script that breaks a limit is switched off alone;
     the others keep running.
   - **Order.** An event goes to every running script, one after another, in the arena's script order
     (the order they were added; the owner can reorder them on the Script tab). No script can change
     or cancel an event for the next one: each gets the same event fields. Actions are requests the
     server validates in the order they arrive, so the order only decides which message is sent
     first, whose `pay()` is counted first against the shared limit, and which HUD write lands last.
   - **Saved data is per script.** `arena.data` and `pilot.data` are keyed by (arena, script, pilot):
     the ladder's data can't be overwritten by the economy script. Each script keeps today's caps
     (64 KB for the arena, 4 KB per pilot), with an arena total of 256 KB and 16 KB per pilot across
     its scripts. Scripts don't share data in P1; if owners need it, a later phase adds an explicit,
     read-only way for one script to read another's arena data.
   - **Limits are shared per arena where players feel them**: messages (10 a second, 3 in public),
     HUD updates (20 a second), `pay()` (100,000 points a minute, 25,000 in public) and banners are
     one budget for all of an arena's scripts, so adding scripts never multiplies the spam or the
     payouts. Script time: 20 ms a second for the whole arena; the script that runs over is the one
     counted (three overruns in a minute switch **that** script off). Memory: 16 MB per script and
     32 MB per arena. Timers: 8 `every()` per script.
7. **Switching a script off never deletes its saved data** (product owner, 2026-12-04).
   - Off means: its handlers and timers stop and its HUD lines go; its arena and pilot data are kept
     exactly as they were. Switching it back on resumes with that data (a season ladder picks up
     where it stopped). This holds for every way a script stops: the owner's toggle, a co-mod, a staff
     lock, the zone switch, an overrun, the arena going public without a published copy, or the
     script being removed by a publish.
   - Switching off a script that holds saved data shows a short note first: "Its saved data (12 KB,
     340 pilots) is kept. Switching it on again picks up where it left off." One click to go on.
   - **Deleting a script's data is its own action**, never a side effect: *Delete saved data* on that
     script, with a warning saying what goes (size, number of pilots). In a draft that is one confirm.
     In a live or private arena (the only copy), or whenever the data is large (more than 4 KB or more
     than 10 pilots), the owner types `<arena>/<script>` (for example `skyrace/ladder`) to confirm, so the arena's name is
     always in it, as for deleting an arena.
     Co-mods can't delete data.
   - **Export first.** The Script tab offers *Download saved data* (one JSON file: the arena data and
     every pilot's) for each script, and the delete dialog links to it.
   - **A safety net.** The zone keeps the deleted data for 7 days, and once a day keeps a copy of each
     script's data for 7 days, so staff can restore it after a mistaken delete, or after a script that
     reset its own data by accident (a season reset with a bug). Restoring is a staff action.
   - Deleting the script itself (its file) is separate from deleting its data, and keeps the data.

## What doesn't change

The sandbox, the host API, the event list, the per-call budgets, the staff lock (now per script, with
"all scripts" as well), drafts and private arenas. Each script is still one file of at most 64 KB.

## Phases (each its own issue and PR)

| # | What | Where |
|---|---|---|
| P1 (#47) | Several scripts per arena (`scripts/<name>.lua`, `game.lua` becomes `game`), each its own sandbox, toggle, order and saved data; shared per-arena limits; publish carries every script (compile check, hash record per script); the public run rule (published hash, the script's toggle, staff lock, zone switch, not ranked); public limits; switching off keeps data; deleting data is its own action with a typed name, export and a 7-day safety net; `?publicscripts` for staff. | Core (`ScriptRules`, `DraftRules`, `ArenaScript`, store) + plugin |
| P2 (#48) | Optional since 2026-12-05 (no player notice): `?script` for anyone in a public arena, a public read page, the site's marker. Not a prerequisite for public scripts. | plugin, web, site |
| P3 (#49) | Owners: the Script tab lists the arena's scripts, each with its toggle (and the "data is kept" note), order, *Download saved data* and *Delete saved data* (typed name); on a public arena it shows each published copy and whether it runs; "Publish scripts" from a private arena; the draft's tab shows which scripts differ from what's published. | web |

P1 is the safety core: public scripts can run once it lands, without P2 (2026-12-05). P1 is big enough to split
when it is built (for example: several scripts and per-script data first, then publish and the public
run rule); each part keeps today's single-`game.lua` arenas working.

### P1 acceptance criteria (amended; the source for #47)

- [ ] An arena runs up to 8 scripts (`scripts/<name>.lua`); an existing `game.lua` runs as `game` with
  its data and state; each script has its own engine, toggle, staff lock and log.
- [ ] Events reach running scripts in the arena's order; tests show one script can't change the event
  another sees, and an overrun switches off only the script that overran.
- [ ] Saved data is keyed by (arena, script, pilot), with per-script and per-arena caps; tests show two
  scripts can't read or overwrite each other's data. Existing rows (data, state, lock) migrate to the
  script `game` (idempotent: safe to run at every start), and the draft-becomes-arena move
  (`MoveScriptRows`) works per script.
- [ ] Messages, HUD, banners, `pay()` and script time are one budget per arena, held by a shared object
  (today each `ArenaScript` counts its own); tested with two scripts. An overrun is charged to the
  script whose own call went over its per-call budget, or, for the per-second total, to the script
  that used the most time in that second, never simply to the one that ran last.
- [ ] Switching a script off, by any path, keeps its saved data; switching on resumes with it (tested
  for the toggle, staff lock, zone switch, overrun, going public, removal by publish, and the arena
  being discarded, archived or joining a ranked playlist).
- [ ] Deleting a script's data is a separate, owner-only request (co-mods can't wipe today either)
  that needs a typed confirmation when the arena isn't a draft or the data is over 4 KB or 10 pilots:
  `<arena>/<script>` (for example `skyrace/game`), so the arena's name is always part of it.
- [ ] Deleted data and a daily copy of each script's data are kept 7 days; a staff command restores
  either into the script (tested); a restore that would go over the script's or the arena's cap is
  refused with the sizes, never cut short.
- [ ] Data export: one JSON per script (arena data and every pilot's).
- [ ] Publish carries every script with the Save compile check and a hash record per script; the public
  run rule, public limits, `PublicScripts` and the ranked-arena rule as above.

## Must not regress (add to `docs/requirements.md` with P1)

- A script runs in a public arena only if its exact text was published (hash match).
- Turning off `PublicScripts` stops every public arena's script and none starts until it is on.
- A staff lock can't be lifted by the owner, in public as elsewhere.
- Switching a script off never deletes its saved data; only *Delete saved data* does, and it needs
  `<arena>/<script>` typed when the data is the only copy or large.
- One script can't read or overwrite another script's saved data, and adding scripts never raises an
  arena's message, HUD or `pay()` limits.
