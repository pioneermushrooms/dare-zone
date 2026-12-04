# Arena scripts in public arenas (P1-P3)

Status: proposed (2026-12-04). Decision record: `docs/adr/0006-public-arena-scripts.md`.
Builds on `2026-11-28-arena-scripting-design.md` (S0-S2, the sandbox and limits) and
`2026-12-02-arena-scripting-s2-design.md` (the Script tab). "S3" there stays arena commands and
more actions; this is a separate track, named P so the two don't get confused.

## Why

Today a script runs only in a draft `#name` and in a private arena. Owners build game modes with
scripts (credits, streaks, ladders) and want them in real public matches. The sandbox (MoonSharp,
budgets, host calls that only *request* actions) already makes a bad script hurt only its own arena.
What public play adds is other people: pilots who didn't write the script and didn't choose to test
it. So the public rules are about **what** runs (only something that was tested), **who knows**
(players can see it and read it), and **who can stop it** (owner, staff, and staff for all at once).

## The model

1. **Only a published script runs in public.** Publishing is the path settings and maps already take:
   `?publish` (or Publish on the web) copies the draft `#foo` to the live arena `foo`. P1 adds
   `game.lua` to what is copied, with a check first:
   - the draft's script compiles (the same check as Save), and it is switched on and not staff-locked
     in the draft, so it has run there;
   - the zone records the published copy: arena, SHA-256 of the text, who, when.
   The live arena runs `game.lua` only when the file's hash is the recorded one. A file changed any
   other way (by hand on the server, an old copy) doesn't run, and the owner is told why. The web
   Script tab never saves a public arena's script (it is read-only there once #44 lands; P3 builds on it).
   - A draft with no `game.lua` publishes "no script": the live one is removed and stops.
   - An arena with no draft (made private and tested in place): its owner publishes from the
     Script tab while it is private ("Publish script for public play"), which records the hash; the
     script then keeps running when the arena goes public. Without that, going public stops it, as now.
   - The hash is checked whenever the script loads (arena start, recycle, reload, switch on). A running
     script keeps the text it loaded: a file changed by hand is noticed at the next load and then
     doesn't run. A re-publish recycles the live arena (as publishing does today), so the new copy
     loads with the new hash; the old script stops first and its saved data is flushed.
2. **Players can see it and read it.**
   - Entering an arena whose script runs: one line, "This arena runs a script by Ann. ?script to
     read about it."
   - `?script` in a public arena, for anyone: who published it, when, whether it runs, and a link to
     read it.
   - A read-only page anyone can open, signed in or not, showing the published `game.lua` (never a
     draft's). The design always said "everyone can read any public arena's script".
   - The arena list on the site marks arenas that run a script.
3. **Kill switches.**
   - Owner (and co-mods, as now): *Switch off* on the Script tab or `?script off`; it stops at once.
     Switching back on runs the published copy again.
   - Staff: the existing staff lock (`?script off <arena>` by staff) works in public arenas too; only
     staff can lift it.
   - Staff, all at once: `[DareArenas] PublicScripts = 0` in the zone config, and a staff command
     to flip it while the zone runs. Off means no public arena runs a script; drafts and private
     arenas are untouched.
4. **Tighter limits in public** (on top of every S1 limit, which stay as they are):
   - messages: 3 a second (10 in drafts and private arenas); banners and HUD as now;
   - `pay()`: 25,000 points a minute (100,000 elsewhere);
   - no script in an arena that is part of a ranked playlist (`ranked_arenas`): ratings stay fair.
   The time, memory and step budgets are already per call and per second; three overruns in a minute
   still switch the script off, in public too, with a message to the owner.
5. **Saved data stays per arena.** The draft `#foo` and the live `foo` keep separate data, as now;
   publishing copies the script, never the data. Wiping the live arena's data needs its name typed
   (already so for private arenas, the only-copy case).

## What doesn't change

The sandbox, the host API, the event list, the per-call budgets, the staff lock, drafts, private
arenas, and the web Script tab's editing. A script is still one file of at most 64 KB.

## Phases (each its own issue and PR)

| # | What | Where |
|---|---|---|
| P1 (#47) | Publish carries `game.lua` (compile check, hash record); the public run rule (published hash, owner switch, staff lock, zone switch, not ranked); public limits; `?publicscripts` for staff. | Core (`ScriptRules`, `DraftRules`, store) + plugin |
| P2 (#48) | Players: the entry line, `?script` for anyone in a public arena, the public read page, the site's marker. | plugin, web, site |
| P3 (#49) | Owners: the Script tab on a public arena shows the published copy and whether it runs, Switch off/on, and "Publish script" from a private arena; the draft's tab shows whether it differs from what's published. | web |

P1 is the safety core and must land before P2 and P3 make anything visible.

## Must not regress (add to `docs/requirements.md` with P1)

- A script runs in a public arena only if its exact text was published (hash match).
- Turning off `PublicScripts` stops every public arena's script and none starts until it is on.
- A staff lock can't be lifted by the owner, in public as elsewhere.
