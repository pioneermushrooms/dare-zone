# Game mode — Phase 4: the rules (approved by Chris, 2026-11-29)

Parent design: `2026-11-27-game-mode-wizard-design.md`. Builds on Phase 2 (wizard), Phase 3 (map labels)
and the live HUD timers (`2026-11-28-live-hud-timers-design.md`).

## Intent

Chris: a **quick start with easy toggles** to set up a game mode (the wizard), and for advanced owners the
ability to **dig in with Lua** to customise everything (`2026-11-28-arena-scripting-design.md`, a later
phase). "Just make sure our client and the site can show it."

So Phase 4 makes the wizard's remaining game types real, as switches, and shows them properly in our
client. It does **not** build a general "when X, do Y" rule builder: custom logic is what Lua is for.
Everything Phase 4 adds (events, actions) is the list Lua scripts will later use.

## Goals

1. **Capture the flag**, **Hold the base** and **Lives duel** are real wizard choices (no more "Coming with
   rules" badges). **First to N points** and **Lives** are switches any team game can use.
2. A **Timers** panel in the wizard edits the arena's timers (the `/api/gamemode/timers` list that is
   already live), with no JSON.
3. Our client shows the game: a score line, your lives, a countdown while a base is being held, and banners.
4. The site shows it: the wizard cards, a plain summary, and a check that the map has the labels the mode
   needs, with a link to the map editor.
5. Continuum players can still play (the zone enforces everything); they get arena messages instead of the
   score line.

Non-goals: a rule builder; Lua (its own phase); LVZ-drawn timers and the screen designer (Phase 5);
templates (Phase 6).

Anti-goals: a mode that silently does nothing (a CTF arena whose map has no flag spots must say so on
the site and in the arena); anything that changes arenas that don't use these modes.

## Approaches

- **A (picked):** wizard switches for the four game types plus the Timers panel; custom logic waits for
  Lua. Smaller, ships sooner, one way to do each thing.
- **B:** also build the original plan's rule builder (about 15 events × 12 actions). Rejected: it
  duplicates what Lua will do, and Chris wants toggles for quick start and Lua for depth.

## Decided

- **Event names** stay dotted, as already live (`round.started`, `flag.taken`, `timer.ended:<id>`). The
  scripting spec gets updated to match when its phase starts.
- **Our clients first**: score line, lives and banners use the Dare HUD (packet 0x3F). Continuum gets
  arena messages only, no LVZ fallback (Chris: "dont worry about og continuum").
- **Labels come from the map** (Phase 3): bases and flag spots are eLVL regions in the arena's `.lvl` with
  our `rDGM` JSON chunk (`v`, `kind`, `team`, ...). Team index 0–3 is freq 0–3 (Red, Blue, Green, Yellow).

## The game types

All settings are `GameMode:*` arena settings with ConfigHelp (owner-editable, in range), written by the
wizard. One new setting picks the rule: `GameMode:Rule` = `None` | `Ctf` | `HoldBase` (Lives and the win
score are separate so they combine).

### Capture the flag (`GameMode:Rule Ctf`)

- One flag per team (`Flag:CarryFlags 1`, `Flag:FlagCount` = teams, `Flag:FlagMode None`, no carry
  timeout). Each flag sits on its team's **flag spot**.
- Our own carry-flag behaviour (`ICarryFlagBehavior`, registered on the arena) decides:
  - an enemy touching a flag picks it up;
  - a teammate touching their own flag away from home sends it home (`flag.returned`);
  - touching your own flag at home does nothing.
- **Capture:** a carrier entering **their own base** with an enemy flag scores 1 capture for their team,
  pays `GameMode:CaptureReward` points to the team, and sends the flag home (`flag.captured`).
  `GameMode:CtfNeedOwnFlag` (default on): only while their own flag is home.
- A carrier who dies, leaves or changes ship drops the flag where they were. A dropped flag goes home
  after `GameMode:CtfReturnSec` (default 30; 0 = never) unless picked up.
- Needs: a base and a flag spot for each team. Missing ones: the site says which; the arena says so once
  per round to the owner and the mode falls back to plain fighting (no flags spawn).

### Hold the base (`GameMode:Rule HoldBase`)

- A team **alone** in a base area (pilots of theirs in it, none of anyone else's) starts a hold countdown
  of `GameMode:HoldBaseSec` (default 30). Someone else entering cancels it.
- When it runs out the team scores 1 point, gets `GameMode:HoldBaseReward`, and the countdown starts again
  while they stay alone (`base.held`).
- Any base label counts, owned by a team or not; one countdown per base.

### Lives (`GameMode:Lives`, 0 = off)

- Each pilot starts the round with N lives; each death takes one. At 0 they're moved to spectator until the
  round ends (`pilot.out`) and can't re-enter (a ship change back is refused with a message).
- A team with no pilots left with lives is out (`team.out`). When one team (or, without teams, one pilot)
  is left, it wins the round.
- Pilots joining mid-round get the lives the fewest-lives pilot on their team has (so joining doesn't
  revive a team that's out: a team that's out stays out).
- The **Lives duel** card = Just fight + Lives on + teams.

### First to N points (`GameMode:WinScore`, 0 = off)

- The round's team score is: captures (CTF), base holds (Hold the base), or kills (anything else with
  teams). The first team to reach N wins the round (`score.reached`, then `round.won`).
- At the round's time limit the higher score wins; equal is a draw (the existing round clock).

### Round end

All of these end the round through the existing round code (`EndRoundNow` / `RoundOver`): a banner, an
arena message, scores and lives reset, flags home, the round clock and timers restart. A winner gets
`GameMode:RoundReward` per pilot (default 0).

## What our client shows (Dare HUD)

One new HUD message, so text can stay on screen:

- `05` **text set**: id u8, anchor u8, dx i16, dy i16, style u8, rgba u32, text. It shares ids with timers;
  `02` clears either. Clients that don't know `05` ignore it (the client already drops unknown kinds).

Built-in ids (1 round, 2 flag hold already exist):

| id | What | Where |
|---|---|---|
| 3 | Score line: `Red 2 · Blue 1` (captures, holds or kills), per team in a mode with a win score or a rule | top centre, above the round timer |
| 4 | Your lives: `Lives 3` (each pilot gets their own) | below the score line |
| 5–8 | A base being held: label `Red holding Base 1`, countdown | under the round timer |

Banners: "Red captured Blue's flag!", "Blue's flag is home", "Red holds Base 1", "You're out", "Blue is
out", "Red wins the round". Continuum and everyone else get the same as arena messages (short, at most one
a second per arena).

Client change: `dare_hud.rs` handles `05` (draws like a timer's label, no countdown); tests for it.

## What the site shows

- **Objective cards**: Capture the flag, Hold the base and Lives duel become choosable.
- **Panels**: CTF (return time, need own flag home, capture reward), Hold the base (seconds, reward),
  Teams & lives (Lives on/off and count), Scoring ("First to N points" on/off and N, round reward).
- **Label check**: the wizard reads the arena's map labels (`labels-layer.js fromRegions` on the published
  map) and shows "Your map has 2 bases and 2 flag spots" or "Capture the flag needs a flag spot for Blue",
  with a link to the map editor.
- **Timers panel**: list of timers; each has a name, seconds, start / stop / restart events chosen from a
  menu of the dotted events, end actions (message, banner, start another timer, end the round), team or
  everyone, and position (the 12 screen anchors as a small picker). Saves through `/api/gamemode/timers`.
- **Summary** sentences for each new mode ("Capture the flag: take the enemy flag to your base. First to 3
  captures wins.").

## Events added (for timers now, Lua later)

`flag.captured`, `flag.returned`, `base.held`, `base.contested`, `pilot.out`, `team.out`,
`score.reached`, `round.won`. Payloads (pilot, team, flag, label) are kept in the C# event so Lua can use
them later; the timers only match the name.

## Where the code goes

- Core (pure, tested): the CTF flag state machine (home / carried / dropped, touch and capture decisions),
  base hold clocks, lives ledger, team scores and win check, label parsing from `rDGM` JSON, HUD `05`.
- Plugin: `ArenaOwnership.Rules.cs` (settings, round hooks, events, HUD), `CtfFlagBehavior` (the arena's
  `ICarryFlagBehavior`), region enter/leave via `MapRegionCallback`, labels read from the arena's `.lvl`
  regions when the arena is created and when its map changes.
- Web: `gamemode-rules.js` (settings, summary), `gamemode.js` (cards, panels, label check, Timers panel).
- Client: `dare_hud.rs`.

## Testing

Core unit tests for each state machine; JS tests for settings and summary; a local zone run with a bot
covering capture, return, hold, lives out and first-to-N; the client's HUD tests; the browser wizard on the
local zone.

## Shipping

One zone restart (deploy only with nobody online, after Chris's OK) and one client deploy. Arenas that
don't set `GameMode:Rule`, `GameMode:Lives` or `GameMode:WinScore` behave as today.

## Left to the builder

Message wording; exact defaults within the ranges above; panel layout (following the existing panels);
how the label check loads the published map (an existing endpoint if there is one).
