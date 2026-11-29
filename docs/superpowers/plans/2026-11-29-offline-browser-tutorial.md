# Offline Browser Tutorial Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:subagent-driven-development. Steps use checkbox (`- [ ]`) syntax.

**Goal:** In the browser, the tutorial runs offline inside the Dare client:
- it starts instantly from a welcome card;
- it uses the approved script, Vex box, art and story;
- it reveals the HUD by not drawing parts yet;
- the target, swarm and teammate are local bots;
- it hands over to Foundation at the end.

Continuum keeps the zone version.

**Architecture:**
- **Client (dare-client):** a new offline mode built on the existing sandbox. It runs the local simulation on the training map with the training settings, plus local bots driven by the same `Brain` as `oss-bot`, now moved to a shared crate. A Rust step machine is driven by the same `script.json`.
- **Page (dare-zone `site/tutorial.js`):** it draws Vex, the objective, the countdown and the new welcome and end cards, fed by the same `~tut~` hint lines the zone sends. The offline mode emits them locally, so the page code is shared by both paths.
- **Zone:** gains a "done" record path, so nobody is put through both versions.

**Tech Stack:** Rust (oss-client wasm + desktop, oss-bot), C#/.NET plugin, vanilla JS site, Node tools.

**Spec:** `docs/superpowers/specs/2026-11-29-offline-browser-tutorial-design.md`, approved by Chris 2026-11-29.

## Global Constraints

- **One script:** `src/Dare.Arenas/tutorial/script.json` is the only source of words and step data. The site publishes it at `/tutorial/script.json`, with the training map at `/tutorial/training.lvl` and the settings at `/tutorial/settings.json`.
- **Step logic must not drift:** shared JSON test vectors (event sequence → expected effect kinds and step indexes) live in `tests/tutorial-vectors/*.json` in dare-zone. They are copied into dare-client test fixtures by a script, and both the C# `TutorialRun` and the Rust port must pass them.
- **The same hint wire format** (`~tut~ say|reveal|point|objective|waypoint|prompt|countdown|end …`) is fed to the page by the offline mode. NEW hints:
  - `steps <n> <of> <actTitle>` for the step dots and act title;
  - `keys <action> [<action>…]` for the big keycap strip, shown on every key step;
  - `welcome` / `finished` for the cards.
- **Welcome card wording:** "WELCOME, PILOT" / "Five minutes of training before you fly. Vex is waiting." / **START TRAINING** / **Skip, I've played before**. Vex's portrait sits on the card, with "VEX — WING LEADER".
- **End card:** "You're ready, rookie." / **Fly in Foundation** / **Train again**.
- **"Skip tutorial →"** is always shown top-right during offline training.
- **No HUD covers:** a HUD part isn't drawn until revealed, then glows.
- **Records:**
  - guests get the browser done flag and the `guest:done` password (exists);
  - accounts: `POST /arena/api/tutorial/done` with a signed-in web session marks the person done. Otherwise the client sends `?tutorial done` after connecting. The zone records it, and if it had redirected the player into `#training`, moves them out.
- **No deploy without asking Chris.** Ship via merges to `main` in both repos.

## Review Focus

1. **Offline mode never opens a network connection** until Fly in Foundation.
2. **Skip at any moment works:** from the welcome card, mid-step, or mid-countdown.
3. **A swarm bot's behaviour matches the zone bot's** for the same inputs (shared Brain, shared settings).
4. **An account that finished offline** and then connects is never redirected into `#training`. A redirect that races the record is undone by `?tutorial done`.
5. **Desktop build:** the offline mode works there too, with no page, or degrades cleanly (falls back to the zone tutorial).

---

### Task 1: Shared bot brain crate (dare-client)
**Files:** new `crates/oss-brain` (moved from `crates/oss-bot/src/brain.rs` and `nav.rs`, plus what they need); `oss-bot` depends on it; workspace `Cargo.toml`.
- [ ] Move `Brain`, `View`, `Contact` and `Nav` (and their tests) into `oss-brain`, with no behaviour change. `oss-bot` uses it.
- [ ] `cargo test` (the whole workspace) passes. `cargo check -p oss-brain --target wasm32-unknown-unknown` passes: no threads or std I/O in the brain.
- [ ] Commit.

### Task 2: Shared step vectors and the Rust script and step machine (both repos)
**Files:**
- dare-zone: `tests/tutorial-vectors/*.json`, plus a C# test that runs them against `TutorialRun`;
- dare-client: `crates/oss-client/src/game/tutorial_script.rs` (serde model of `script.json`, the placeholder fill), `tutorial_run.rs` (the port of `TutorialRun`: events, effects, checks including EnergyBelow, KillAll per act, Rotate, Reach, FlagHome), fixtures copied from dare-zone, tests running every vector.
- [ ] C#: write 8–12 vectors covering every check kind, skip, death, the per-act kill count, the flag-home step, and countdown. The C# test must pass first.
- [ ] Rust: port, parse the shipped `script.json` fixture, run the vectors, `cargo test -p oss-client`.
- [ ] Commit both repos.

### Task 3: Offline mode in the client (dare-client)
**Files:** `crates/oss-client/src/game/offline_tutorial.rs` (new), sandbox wiring, `web.rs` (JS bridge: `start_offline_tutorial(scriptJson, lvlBytes, settingsJson)`, `tutorial_command` accepts `skip`, `leave`, `again`, `fly`), `hud.rs` (draw a HUD part only once revealed while in offline mode).
- [ ] The sandbox loads the training map and settings from the provided bytes.
- [ ] It spawns local ships for the cast:
  - teams as the zone does: the player is freq 0, the target and swarm freq 1, the teammate freq 0;
  - each driven by `oss_brain::Brain` with the cast line's script (behaviour, point, range, firedelay);
  - placed at the cast line's `at` spots;
  - killed bots are removed, never respawned.
- [ ] The step machine is driven by local events: rotation, position, fired weapons, kills, safe zone, greens, chat typed by the player, ship change, flag carry, energy.
- [ ] Effects:
  - `say`, objective, keys, steps, countdown and prompts go out as hint lines to the page (`foundationTutorial`);
  - reveal and point go to the HUD;
  - waypoints use the existing compass ring;
  - grants, revokes and engine-off apply local prizes;
  - warps move the local ship;
  - the death respawn goes to the safe zone;
  - the teammate's BotSay is a local chat line from that ship.
- [ ] Tests: offline start emits the first `say` and `steps`; skip advances; the swarm spawns at its `at` spots; no network session is created.
- [ ] Commit.

### Task 4: Page cards, step dots and keycap strip (dare-zone site)
**Files:** `site/tutorial.js` and `.css` (cards, dots, keycap strip, Skip tutorial), `site/index.html` (newcomer Play shows the welcome card first), `tests/js/tutorial.test.js`.
- [ ] Newcomer detection on Play:
  - a guest without the done flag;
  - an account whose profile API says it never played (add `tutorialDone` to the existing signed-in profile JSON the page already fetches; if absent, treat as done).
- [ ] START fetches the three tutorial files and calls `start_offline_tutorial`. Skip marks done (flag or API) and connects as today.
- [ ] Cards, dots and the keycap strip in the retro CRT style:
  - keycaps use the player's real keys via `keyFor`;
  - the Fly button marks done, then connects to the busiest arena (or the arena list);
  - Train again restarts.
- [ ] `install-public-site.sh` installs `/tutorial/script.json`, `training.lvl` and `settings.json`. The LVZ tool writes `settings.json` from `arena.conf`.
- [ ] JS tests: card flow, keycap fill, skip marks done.
- [ ] Commit.

### Task 5: Zone records (dare-zone)
**Files:** `src/Dare.Arenas/Web/*` (new `POST /arena/api/tutorial/done`, the profile `tutorialDone` field), `ArenaOwnership.Tutorial.cs` (`?tutorial done`; `?tutorial` from a capable browser client sends hint `~tut~ offline` so the page starts offline training instead of a zone run), tests.
- [ ] Tests: the API marks the person done (store test); `?tutorial done` records it and ends or undoes a `#training` redirect; the profile field.
- [ ] Commit.

### Task 6: Play-through, merge, ask to deploy
- [ ] Build the browser client (`web/build-client.sh`) and serve the site plus the build locally if possible, or run the desktop offline mode. Play the whole offline tutorial: instant start, every step, skip, death, flag home, end card.
- [ ] Merge `main` into both branches, run all tests, push both. Ask Chris before deploying: zone, site and client together.
