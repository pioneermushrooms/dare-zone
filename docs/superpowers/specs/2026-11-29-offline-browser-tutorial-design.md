# Offline browser tutorial

Date: 2026-11-29. Status: design. The direction ("rebuild the browser tutorial to run offline in the client, like Subspace Reloaded") was agreed by Chris; the design itself awaits his approval.

## Why

The live tutorial runs on the zone, and in the browser that makes it choppy:
- the game downloads the tutorial LVZ;
- the zone then toggles objects over the network and re-sends them until they stick;
- every line, arrow and check is a round trip.

Subspace Reloaded's tutorial (subspacereloaded.com/?tutorial) runs entirely in its client and feels instant. Chris wants the browser tutorial to feel like that, keeping the approved script, Vex, art and story.

## What we take from Subspace Reloaded

Notes from playing its opening on 2026-11-29:

- **A welcome card before anything else.** "WELCOME, PILOT", "Basic training takes about five minutes…", then **START TRAINING** and **Skip — I've played before**. It's an honest, low-pressure choice.
- **A clean screen.** The ship sits on a calm grid with no HUD clutter, and only what the step needs is shown.
- **One instruction at a time, in three layers:**
  - top centre: a row of **step dots** (progress), a small heading ("WELCOME, PILOT") and one line of flavour ("Let's make sure this thing flies — run an initial systems check.");
  - bottom centre: the action in **big keycaps** ("Use [←] and [→] to rotate your ship");
  - under that: a dim **Objective:** line ("Complete one full revolution in either direction").
- **"Skip tutorial →" always in the top-right corner.**
- **Instant:** nothing waits on a network.

What we keep that's better than theirs:
- **Vex:** a character with a voice beats anonymous captions.
- **The story:** the enemy-base ambush beats drills.
- **Our own map:** the real training map with the real tileset, not an empty grid, so the player learns what the game looks like.
- **The HUD reveal:** parts appear one by one, which Subspace Reloaded doesn't do.

## How it works

### Where it runs
- **In the Dare client, offline.** The browser build already has an offline sandbox: a local simulation with the same physics as online. The tutorial is a new client mode built on it. No zone connection is made until the player chooses to fly in Foundation at the end.
- **The map:** the same training map with its tileset (`deploy/arenas/#training/training.lvl`), served with the site.
- **Settings:** the same arena settings as the live tutorial (`arena.conf` values), shipped as data.
- **The script:** the same `script.json`, the single source for Continuum's zone tutorial and the browser one. It is published with the site (`/tutorial/script.json`), and the client parses it with a Rust mirror of the C# model. Wording changes stay one edit.

### Bots
- **The target, swarm and teammate** are local ships driven by the same brain the zone's bot program uses (`oss-bot`'s `Brain`: patrol, swarm with `firedelay`, idle). The brain moves into a shared crate, or is compiled into the client as a module, so both use one implementation.
- **No network:** killed swarm bots simply stop existing, and nothing respawns.
- **The teammate's chat** ("Hey rookie, welcome aboard!") is a local chat line.

### Presentation (Subspace Reloaded's layering, our style)
- **Before the game:** a newcomer pressing **Play** on the home page first sees a welcome card in the retro CRT style. Vex's portrait and "VEX — WING LEADER" sit above "Five minutes of training before you fly." It offers **START TRAINING** and **Skip, I've played before**. "Newcomer" means a guest whose browser hasn't finished or skipped training, or an account that has never played.
- **Top centre:** step dots and the current act's title ("CONTROLS", "THE AMBUSH", "OBJECTIVES").
- **Bottom left:** Vex's box, as approved, with typewriter lines and the talking eyes. Vex is the voice; the objective no longer competes with him.
- **Bottom centre:** the action in big retro keycaps when the step is about a key ("[Ctrl] fire your guns"), with the dim objective line under it. Steps without a key show only the objective.
- **Top right:** "Skip tutorial →" always available, and Leave in the menu.
- **HUD reveal:** each HUD part is simply not drawn until its step reveals it, then glows briefly. No covers, so the stars stay visible.
- **Waypoints:** the compass arrow ring around the ship plus the on-screen marker, as now.
- **Prize messages:** shown centred and brief.

### Ending
"You're ready, rookie." Then a card: **Fly in Foundation** (connects to the busiest public arena, or opens the arena list if nobody's on) and **Train again**.

### Records
The zone must not also put this player through the zone tutorial:
- **Guests:** the browser keeps its done flag and logs in with the `guest:done` password (already built).
- **Accounts:** finishing or skipping offline training calls a small site API (`POST /arena/api/tutorial/done`, signed-in web session) that marks the person done, before the client connects. If the player is signed out at that moment, the client sends `?tutorial done` right after connecting. The zone then records it and moves them out if it had already redirected them.

### Continuum
Continuum players keep the zone-run tutorial, with the fixes from Chris's 2026-11-29 review (no covers, beacon only on its step, no warp after the fight, flag home, objective joined to Vex's box).

### Replaying
- **Browser:** "Train again" on the end card, a **Training** entry in the Esc menu, and `?tutorial` typed in game. Online, `?tutorial` now opens the offline training in the browser instead of the zone version.
- **Continuum:** `?tutorial` as today.

## Goals
1. The browser tutorial starts instantly, with no visible loading or toggling once the game is open.
2. The same script, story and art as the approved Draft 3 plus the 2026-11-29 fixes.
3. One script file feeds both versions.
4. Nobody is put through both versions.

## Non-goals
- Rewriting the Continuum version beyond the 2026-11-29 fixes.
- New content or steps.

## Anti-goals
- A second copy of the dialogue that can drift from `script.json`.
- Local bots that behave differently from the zone's bots.
- A newcomer who skips the card being sent into the zone tutorial anyway.

## Open for Chris
- **The welcome card's wording:** I propose "Five minutes of training before you fly. Vex is waiting." He may want his own.
- **The keycap strip:** whether it shows for every key step (Subspace Reloaded style) or only the first time each key is taught.
