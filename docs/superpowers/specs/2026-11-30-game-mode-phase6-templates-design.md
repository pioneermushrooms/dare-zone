# Game mode — Phase 6: starting points, sharing and `?gamemode` (approved by Chris, 2026-11-30)

Date: 2026-11-30 · Branch `claude/gamemode-phase6-6cce68` · Parent: `2026-11-27-game-mode-wizard-design.md`
(approved). Builds on Phase 2 (wizard, `2026-11-28-game-mode-phase2-wizard-design.md`) and Phase 4 (rules,
`2026-11-29-game-mode-phase4-rules-design.md`), both live.

## Intent

Chris wants most owners to get a game going quickly, using easy toggles, with Lua later for advanced owners.
Templates are the quickest start. The parent design's measure of success: a first-time owner with a map flies a working
CTF or 4v4 lives duel within fifteen minutes. Phase 6 closes that gap and lets good game modes spread:

1. **Starting points**: Classic CTF, Rabbit, Turf, Powerball and 4v4 lives duel, each a ready set of rules
   and ships, saying what the map needs.
2. **Share to the Foundry**: anyone can browse shared game modes and keep a copy in their own account.
3. **`?gamemode` in game**: everyone can see what the arena is playing; owners and co-mods can list their
   modes and switch to one without leaving the game.

## Goals

- Making a new game mode offers the five starting points (or Blank) before the first-time question. A
  starting point fills in the same answers the wizard edits, so every value stays editable afterwards.
- Each starting point says what the map needs. The existing map check (labels, flag tiles, goal tiles) runs
  against the chosen arena, names anything missing, and links to the map editor.
- A game mode can be shared to the Foundry (`/foundry.html`) as a new kind, "Game modes". Its card shows the
  name, the maker and the plain summary, plus what the map needs. "Keep" copies it into the keeper's game
  modes, credited to the maker.
- `?gamemode` shows the arena's current mode (name, maker, summary). `?gamemode list` and
  `?gamemode <name|number>` let owners and co-mods apply one of their account's modes in game.
- Applying a game mode (from the site or in game) records which mode the arena now plays.

## Non-goals

- Ready-made maps that come with a starting point (Chris: rules only; check the map). Labelled maps can be
  shared in the Foundry as maps, as today.
- Private share links (Chris picked the Foundry for sharing).
- Starting points editable by staff without a deploy (Chris picked built into the site).
- Lua, the screen designer and LVZ timers (other phases/sessions).

## Anti-goals

- A starting point that silently doesn't work on the owner's map: missing labels or tiles must be named
  before Apply and in the arena (Phase 4's once-per-round note already covers the arena).
- Sharing that changes or exposes the maker's own copy: a kept game mode is the keeper's copy; editing it
  never touches the original, and the Foundry item is a snapshot taken at share time.
- An in-game switch that skips the site's checks: it uses the same allow-list, value checks and rate limit
  as Apply on the site.
- Keying anything by pilot name: game modes and kept copies belong to the account's person.

## Approaches (picked in conversation)

- **Starting points: built into the site (picked).** A pure module `gamemode-templates.js` holds the five
  as partial wizard answers merged over the defaults. Quick to build, covered by node tests, and it can't
  drift out of step with the wizard's code. The alternative was staff-made game modes marked "Starter" in
  the Foundry: editable without a deploy, but they need seeding on the live zone and go stale when the
  wizard's settings change.
- **Sharing: Foundry (picked)** over a private link: it reaches every owner, and the Foundry already has
  file kinds (maps, tilesets, banners) with Keep-into-library. The `tie-saved-items-and-aren` session
  (account-person) confirmed this fits its model.
- **`?gamemode`: summary plus owner switch (picked)** over summary only: trying modes back to back with
  pilots in the arena shouldn't need a trip to the site between rounds.
- **Maps: rules only with the map check (picked)** over bringing a labelled map with each starting point.

## Starting points

`GameModeTemplates.list()` → `[{ id, name, blurb, needs, game, ships }]`. `game` and `ships` are partial
objects merged over `GameModeRules.defaults()` and `GameModeShips.defaults()`. `needs` is the sentence shown
on the card. Values below are **my proposal** (Chris can change them while reading):

| Starting point | Game | Ships | Map needs |
|---|---|---|---|
| **Classic CTF** | `ctf`, 2 teams × 8, even; first to 3 captures; 20-minute rounds; flag home after 30 s; need own flag home; capture reward 1000 | default roles, Spider as flag runner | a base and a flag spot for each team |
| **Rabbit** | `rabbit`, free for all; hold the flag 60 s to win; carrier on radar; kills score bounty; 15-minute rounds | default roles | nothing (the flag appears in the middle) |
| **Turf** | `turf`, 2 teams × 10; 100 points per flag every 60 s; 30-minute rounds | default roles | flag tiles on the map |
| **Powerball** | `powerball`, 2 teams × 8; 1 ball, left vs right goals; goal reward 1000; first to 5 goals; 20-minute rounds | default roles | goal tiles on the left and right |
| **4v4 lives duel** | `lives`, 2 teams × 4, even, no private teams; 10 lives each; ship change cooldown 10 s; 30-minute cap | all ships Standard, pace standard | nothing |

- The new-mode dialog shows a row of six cards: the five, plus **Blank** (today's defaults). Picking one names
  the mode after it ("Classic CTF"). The first-time question (Yes / No / I know what I'm doing) follows as
  today.
- The game mode remembers its starting point (`data.wizard.template = "ctf"`) so the summary can say
  "Started from Classic CTF".
- The Review step and the top summary show the map check for the arena chosen to apply to. The check has the
  same wording as today, with a **Fix the map** button that opens `/arena/map` for that arena.
- **Powerball's "first to 5 goals"** (Chris: count goals to win): in Powerball, `GameMode:WinScore` counts
  **goals** instead of kills. A goal adds 1 to the scoring team's round score (the score line shows it) and
  reaching N wins the round through the existing round end. Powerball also sets `Soccer:CapturePoints` to −N (absolute scoring, 1 point a goal; −1000 with no target): the server's default 1 is "steal" scoring, which ended its soccer game on the first goal of a two-goal map (found in the final review). This is a
  small plugin change, shipped with the same zone restart as `?gamemode`. The wizard's Scoring panel says
  "First to N goals" for Powerball, and the summary does too.
- The map check reads the arena the page has selected (`current.arena`), as today. It counts goal tiles but
  can't tell left goals from right, so Powerball's need reads "goal tiles on the map".

## Sharing to the Foundry

- **New Foundry file kind `gamemode`** (label "Game modes", group "Game modes"), plugged into
  `AccountStore.GalleryFileKinds` like maps and tilesets. The shared file is the snapshot JSON
  `{ v:1, name, data, settings, summary, needs }`, at most the existing game-mode size limit. `Fits`/`Validate`
  check it parses, `v` is 1, `data` passes `TryCheckGameModeData` (which checks `data.version`), and that the settings pass `ArenaStore.TryCheckSettingSet`. No preview
  PNG: the card shows a small objective icon (from the wizard's card art) and the summary text.
- **Share button** on the game mode toolbar (next to Duplicate): "Share to the Foundry…" confirms the name,
  then the web layer reads the mode from `pilot_game_modes` (it's in `ArenaStore`, not `AccountStore`, so
  `AddGalleryFromSaved` can't reach it), builds the snapshot and calls `AddGalleryItem` with a new source
  `"gamemode"` added to `GallerySources`. It's credited to the signed-in name. The Foundry refuses a file
  whose hash is already shared, so sharing an unchanged mode again says "Already in the Foundry" (my call).
  The Foundry's own remove takes one down.
- **Foundry page**: the kind appears in the filter. Cards show name, "by <name>", summary, "Map needs: …" and
  **Keep**.
- **Keep** (web layer; maps are kept by pilot name, but game modes go by person): copies the snapshot into `pilot_game_modes` for the keeper's person
  (`PersonOf(cur.Account.Id)`), name as shared, `made_by` = the snapshot's own `made_by`, so a mode kept and re-shared still credits whoever made it (my
  call; the Foundry card credits the sharer, as for every kind), then
  `CountGallerySave(itemId)`. Over the 25-mode cap it refuses with "You have 25 game modes; remove one
  first." Then it opens the new copy on the Game mode tab.
- **Saved-items rules** (from account-person): everything keyed by person; credit by `made_by`; no new
  table is expected; any that is added has a `person_id` column and is not added to any join list. Don't
  touch `people`, `accounts.person_id`, `EnsurePeople`, `persons_v1`, `JoinPersons`, `arena_limits*`.

## `?gamemode` in game

**What the arena plays.** Applying a game mode writes `arenas/<arena>/gamemode-applied.json`:
`{ name, madeBy, summary, template?, modeId, person, appliedBy, at }`. It's written next to `timers.json` (same write-to-tmp-then-move code), from the
site's apply and from the in-game switch. On the site, Apply first flushes the autosave, then sends
`gameModeId` with the apply. The server writes the record only when that mode belongs to the signed-in
person and the apply succeeds. The posted settings are the saved ones because the save happened first (my
call). The shared `openDiff` in `app.js` gains only an optional extra field passed through to `/apply`. Applying a plain settings set, or changing settings by hand, leaves it alone. The summary
is therefore "the last game mode applied", and says so.

- **`?gamemode`** (anyone): `Game mode: Classic CTF (by Chris) — Capture the flag: take the enemy flag to
  your base. First to 3 captures wins. 20-minute rounds.` With nothing applied: `This arena has no game
  mode.` Long summaries are split over several arena-message lines (at most 4).
- **`?gamemode list`** (owner or co-mod): their account's modes, numbered, `1. Classic CTF  2. My rabbit …`.
- **`?gamemode <number|name>`** (owner or co-mod): applies that mode's saved `settings` through the same
  `ApplySettings` path the in-game quick-fix commands use (allow-list, value checks, 3 applies a minute
  per arena plus the per-minute change limit, and `LiveEditRefusal`). The reply says `Applied Classic CTF: 42 settings changed, 1 skipped (…)`, and passes on `ApplySettings`' own note when a
  change needs `?recyclearena`.
  It also writes `gamemode-applied.json` and announces `Game mode is now Classic CTF` to the arena.
- The saved record's summary is needed server-side, so **saving a game mode stores its summary and needs
  sentences in `data.summary` / `data.needs`** (computed by the page). Modes saved before this phase have
  none; for them `?gamemode` shows the name and maker only, until they're next saved.
- The in-game apply does not write timers (`timers.json`) or LVZ. If Phase 5 makes those part of a game
  mode's apply, that session adds them here. This phase notes the hook.

This is a plugin change: **one zone restart** when deployed (only with nobody online, after Chris's OK).

## Where the code goes

- Web, pure: `gamemode-templates.js` (the five, `list()`, `apply(template)` → `{ game, ships }`).
  `gamemode-rules.js` gains `needs(game)` (the map-needs sentence, sharing `labelCheck`'s wording).
- Web, page: `gamemode.js` changes stay local: the new-mode dialog, the Share button, the Fix-the-map button,
  `data.summary/needs` on save, `gameModeId` on apply. Merge main often (the `gamemode-phase5` session also
  edits this file).
- Site: `site/foundry.js` renders game mode cards and Keep (as for maps).
- Core: `AccountStore.GalleryGameModes.cs` (the file kind and its checks); a tested `GameModeApplied` record
  (read/write/parse, size cap); the `?gamemode` argument parsing (list / number / name, case-insensitive,
  ambiguous names refused).
- Plugin: goals feed the round score when the objective is Powerball (a goal callback in
  `ArenaOwnership.Rules.cs` calling the same scoring as captures); `GalleryApi` Keep branch for `gamemode`; settings apply accepts `gameModeId` and writes the record;
  `Commands.cs` registers `?gamemode` (help text included); the switch runs on the main thread like
  quick-fix.

## Testing

- `node --test tests/js/*.test.js`: every starting point's settings stay within spec; each template's
  `attach`, objective and summary are what the table says; `needs` per template; merging a template over
  defaults leaves unknown fields alone.
- `dotnet test tests/Dare.Arenas.Tests`: the file kind accepts a good snapshot and refuses a bad one
  (unparsable, over size, a setting off the allow-list); Keep makes a copy for the keeper's person with
  `made_by` kept and respects the cap; `gamemode-applied.json` round trip; `?gamemode` argument parsing and
  the owner check; in Powerball a goal adds to the team score and the N-th goal wins (Core score test).
- Local zone: make each starting point, apply it to a test arena, and check the map warnings. Share one,
  keep it from a second account, and see it open. In game: `?gamemode`, `?gamemode list`, `?gamemode 2`,
  checking the settings changed and the rate limit holds; a non-owner gets the summary only. Fly Classic CTF
  briefly with a bot.

## Shipping

Merge main into the branch, test, merge into `main`, push. The deploy needs the plugin (`deploy.sh`,
zone restart, nobody online) and the site (`publish-site-from-mac.sh` for `foundry.*` and the game-mode
JS). Only with Chris's OK, from the deploy checkouts, `--by 'gamemode-phase6'`.

## Left to the builder

Card art for the six starting cards (reuse the objective cards' pictures); exact message wording; where
the Share button sits; how the Foundry card lays out a text-only item.
