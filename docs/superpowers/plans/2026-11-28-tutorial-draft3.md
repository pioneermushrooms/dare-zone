# Tutorial Draft 3 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:subagent-driven-development. Steps use checkbox (`- [ ]`) syntax.

**Goal:** Build Chris's approved Draft 3:
- Act 2 becomes an ambush in the enemy base;
- waypoints and an objective tracker in both clients;
- a fight that is actually threatening;
- greens that matter, deaths handled, and a warning before the exit.

**Architecture:** Same split as before:
- the zone owns steps, checks and toggles (rules in `Dare.Arenas.Core`, wiring in `ArenaOwnership.Tutorial.cs`);
- `script.json` is the single source of words and data;
- the LVZ tool generates every Continuum image;
- the browser gets hint lines, which the Dare client turns into native drawing (Rust) and DOM (site).

**Spec:** Chris's Draft 3 tables in the doc "Foundation tutorial script — Vex" (https://claude.ai/artifact/EieU3KifGpRD3jYBNowDSw), section "Draft 3 (proposed, Nov 28): the ambush", approved as is on 2026-11-28. Base design: `docs/superpowers/specs/2026-11-27-ingame-tutorial-design.md`.

## Global Constraints

- Every Vex line, objective and prompt is Draft 3's words verbatim. `{action}` placeholders stay as they are: real keys in the browser, Continuum defaults in LVZ.
- Draft 3's 20 steps keep their order and their step ids: hello, turn, fly, energy, shoot, bomb, mission, ambush, shields, repel, shootswarm, super, flag, statbox, safezone, green, chat, ship, ball, end.
- Hint wire format, existing plus new (arena message to that player only, prefix `~tut~ `):
  - `say n/m text`
  - `reveal part`
  - `prompt skip|try`
  - `end list|none`
  - NEW `objective <text with placeholders>`; an empty text clears it
  - NEW `waypoint <tileX> <tileY>`, or `waypoint none`
  - NEW `point <part>`, where part is radar|energy|statbox|items|chat
  - NEW `countdown <seconds>`
- LVZ ids:
  - existing: covers 4000–4005, mentor 4100–4102, popups 4110/4111, beacon 4200, lines 5000+Index;
  - NEW: waypoint arrows 4300–4307 (N, NE, E, SE, S, SW, W, NW), screen objects around the screen centre;
  - NEW: waypoint map markers 4210–4219, one per named spot;
  - NEW: HUD pointer arrows 4320–4324 (radar, energy, statbox, items, chat);
  - NEW: objective lines 6000+objective index;
  - NEW: countdown digits 4400–4410;
  - all ServerControlled, none in 2000–2999.
- No deploy without asking Chris. Ship via merge to `main` in both repos.

## Review Focus

1. **A waypoint that is on screen:** no edge arrow when the target is within about 20 tiles of the player. The map marker alone shows it.
2. **Death during the ambush:** respawn in the safe zone with Shutdown not reapplied, so the player can fly back. The objective and waypoint stay up, and the death line plays.
3. **A swarm bot killed:** it is moved to spectator and stays out (no respawn). `KillAll` counts it once.
4. **Energy check:** it comes from C2S position packets. If no energy arrives in 20 s, the step moves on by timer, so it never hangs.
5. **Countdown ends while the player is mid-chat:** they are moved anyway. `?leave` during the countdown moves them at once.

---

### Task 1: Script model, script, map, arena settings (dare-zone)

**Files:**
- Modify: `src/Dare.Arenas.Core/TutorialScript.cs`, `src/Dare.Arenas/tutorial/script.json`
- Modify: `tools/tutorial-lvz/map.js` (and regenerate `training.lvl`)
- Modify: `deploy/arenas/#training/arena.conf`
- Test: `tests/Dare.Arenas.Tests/TutorialScriptTests.cs`, `tests/js/tutorial-lvz.test.js`

**Interfaces (produces):**
- `TutorialStep` gains these optional fields:
  - `Objective` (string);
  - `Waypoint` (spot name, from the script's new top-level `spots` map of name → "x y");
  - `Point` (HudPart?);
  - `WarpOnSkip` ("x y"): applied when the step is skipped;
  - `BotSay` (`{role, text}`): said by that cast bot as the step starts;
  - `CountdownSeconds` (int).
- `CheckKind.EnergyBelow` (`Count` = percent, `OrAfterSeconds` fallback) and `CheckKind.Reach` using a spot (`"spot": "base"` instead of X/Y/Radius).
- New prompt `death`, with the line "Got yourself killed? Shake it off and get back out there."
- `TutorialScript.Spots`.

- [ ] **Step 1:** Write the tests:
  - Draft 3's 20 step ids in order;
  - every line and objective ≤90 chars;
  - every waypoint names a spot;
  - every spot is an open tile on the map (JS test);
  - `EnergyBelow` parses;
  - the `death` prompt exists.
- [ ] **Step 2:** Run them and see them fail.
- [ ] **Step 3:** Implement the model and parser.
- [ ] **Step 4:** Rewrite `script.json` to Draft 3. Mapping steps to old checks and casts:
  - fly → Reach beacon;
  - shoot → Kills 1, target cast at the target spot near the beacon;
  - mission → Reach `base`, WarpOnSkip the base door;
  - ambush → EnergyBelow 30 (orAfterSeconds 25), EngineOff, swarm cast `in` with `at` round the flag inside the base, reveal radar, point radar;
  - shields → none (pause 4), grant Shield and Repel, reveal and point items;
  - repel → Weapon repel;
  - shootswarm → EnergyBelow 15 (orAfterSeconds 15);
  - super → KillAll, grant Super;
  - flag → Flag, engines on;
  - statbox → reveal and point statbox;
  - safezone → SafeZone;
  - green → Green;
  - chat → PublicChat, BotSay teammate "Hey rookie, welcome aboard!";
  - ship → ShipChange;
  - ball → BallGoal;
  - end → CountdownSeconds 10.
- [ ] **Step 5:** Rebuild the map in `map.js`:
  - an **enemy base**: a walled room about 50×36 tiles with a door facing the start, the flag inside it, and Spawn:Team1 inside it;
  - the beacon stays in open space between the start and the base;
  - safe zone, greens field, ball and goal kept.

  Use the editor's own auto-tiler (`src/Dare.Arenas/Web/wwwroot/autotile.js` with the standard tile layout, as `lvlgen.js` uses it) so walls join correctly. This fixes Chris's "tileset not aligned". Update `SPOTS` and `script.json` `spots`. Regenerate with `node tools/tutorial-lvz/build.js`.
- [ ] **Step 6:** Rewrite `arena.conf` for the fight:
  - **Warbird:** low starting stats and no items; `InitialGuns 1`, `InitialBombs 1`. Energy about 1200 max, recharge slow (about a third of standard). Bullet fire energy high enough that sustained fire drains a full bar in about 8 s.
  - **Javelin swarm:** bullets strong enough that 5 bots firing nonstop take a full Warbird to red (30%) in about 8–12 s. The Javelin itself has low energy.
  - **Prizes:** weights favouring guns, bombs, thrust, speed, energy and recharge, each upgrade a big noticeable step.
  - **Flag** spawns inside the base.

  Document the values in comments.
- [ ] **Step 7:** Run all tests (`dotnet test`, `node --test tests/js/*.test.js`) and commit.

### Task 2: Zone wiring (dare-zone)

**Files:**
- Modify: `src/Dare.Arenas/ArenaOwnership.Tutorial.cs`, `src/Dare.Arenas.Core/TutorialRun.cs` (new effects), `TutorialHint.cs`
- Test: Core tests

**Interfaces:**
- New effects: `ShowObjective(text)`, `SetWaypoint(spot|null)`, `PointAt(part)`, `BotLine(role, text)`, `Countdown(seconds)`, `WarpOnSkip`.
- `TutorialWaypoint.ArrowFor(playerTile, targetTile) -> int?`: the 0–7 direction, or null within 20 tiles. Pure, unit-tested.

- [ ] **Step 1:** Write the Core tests: the effect order including the new effects; `ArrowFor` in all 8 directions and the near case; `EnergyBelow` done on the threshold or the timer; a skip with `WarpOnSkip` emits a `Warp`.
- [ ] **Step 2:** Implement Core.
- [ ] **Step 3:** Zone wiring:
  - **Objective:** a capable client gets a hint. Continuum toggles the LVZ objective line (6000+idx) and the previous one off.
  - **Waypoint:**
    - a capable client gets a hint;
    - Continuum gets the map marker 4210+spotIndex on, plus the arrow 4300+dir;
    - on each position packet, recompute the arrow, throttled to direction changes;
    - turn all off on `none`.
  - **Point:** a capable client gets a hint. Continuum toggles 4320+part on for 4 s.
  - **Energy:** read from C2S position packets.
  - **BotLine:** sent through the existing bot chat sender (`SendBotLine` in ArenaOwnership.Bots.cs) as that cast bot.
  - **Countdown:** a capable client gets a hint. Continuum gets the digits 4400+n ticking each second. At 0 the run ends as today; `?leave` during it ends at once.
  - **Deaths:**
    - the player respawning (not by the zone's own ship reset) is warped to the safe zone, gets the death prompt, and has the objective, waypoint and screen re-sent;
    - Shutdown is NOT re-applied, and the act's grants other than Shutdown are re-given;
    - this replaces the "respawn in the ring" rule.
  - **Bots die off:** a run bot killed during the swarm is set to spectator (`_game.SetShip(bot, Spec)`) and kept out of the cast for the rest of the act.
- [ ] **Step 4:** `dotnet test` green. Commit.

### Task 3: LVZ generation (dare-zone)

**Files:** `tools/tutorial-lvz/build.js` (+ tests), regenerated `tutorial.lvz`

- [ ] **Step 1:** Tests for:
  - an object for each new id range;
  - the objective images, which use the Continuum keys;
  - arrows placed round the centre at about 120 px;
  - HUD pointers next to their parts, using the calibrated HUD model already in the tests;
  - countdown digits.
- [ ] **Step 2:** Implement in the retro CRT style:
  - objective box: amber on dark, top centre under the energy bar, "OBJECTIVE" label plus text;
  - arrows: amber chevrons with a red outline;
  - markers: a pulsing-style ring (2 frames not needed; one image);
  - pointer arrows;
  - digits.

  Regenerate, run `node --test tests/js/*.test.js`, and commit.

### Task 4: oss-bot swarm fires nonstop (dare-client + dare-zone lineup)

**Files:** dare-client `crates/oss-bot/src/script.rs`, `brain.rs` (+ tests); dare-zone `BotLineup.cs` HostProblem, `script.json` swarm cast lines

- [ ] **Step 1:** Add a script line `firedelay <ms>` (100–5000; default 1500 keeps today's swarm). The swarm uses it as its cooldown. Test it.
- [ ] **Step 2:** The zone's HostProblem accepts `firedelay`. The swarm cast lines get `firedelay 250`.
- [ ] **Step 3:** `cargo test -p oss-bot`, then commit both repos.

### Task 5: Browser client and page (dare-client + dare-zone site)

**Files:**
- dare-client: `crates/oss-client/src/game/tutorial.rs` (parse the new hints), `hud.rs` (waypoint arrow at the screen edge plus a radar dot; a point glow), sandbox wiring
- dare-zone: `site/tutorial.js` and `.css` (objective tracker box, countdown with a "Go now" button that sends `?leave`)

- [ ] **Step 1:** Tests: `parse_hint` for objective, waypoint, point and countdown; JS for objective text filling and the countdown button command.
- [ ] **Step 2:** Implement:
  - **The page:** the objective tracker sits top centre in the retro CRT style, with the real keys filled in.
  - **The game, waypoint:** an arrow at the screen edge pointing at the tile when it is off screen, a marker when it is on screen, and a dot on the radar.
  - **The game, point:** the reveal glow, repeated.
- [ ] **Step 3:** Run tests for both repos and commit.

### Task 6: Local play-through, merge, push

- [ ] **Step 1:** On the local zone, play through with the desktop client (the Continuum path) and a capable-client check where possible. Confirm:
  - the energy really drops into the red in the ambush;
  - the swarm dies off;
  - a death warps the player to the safe zone;
  - the countdown moves the player out.
- [ ] **Step 2:** Merge `main` into both branches, run the tests, push to `main`, and tell the arena-editor session (`local_6be85e27-…`) that both repos need deploying: the zone with `OSS_BOT_LINUX`, plus the client. Ask Chris before any deploy.
