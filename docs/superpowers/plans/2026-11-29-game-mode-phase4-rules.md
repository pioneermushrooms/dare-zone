# Game mode Phase 4 (rules) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Capture the flag, hold the base, lives and first-to-N as wizard switches the zone enforces, shown in our client (Dare HUD) and on the site, plus a Timers panel.

**Architecture:** Pure state machines in `Dare.Arenas.Core` (labels, CTF flags, base holds, lives, round score, HUD text message), wired into the `ArenaOwnership` plugin in a new `ArenaOwnership.Rules.cs` partial and a `CtfFlagBehavior` (`ICarryFlagBehavior`). The wizard writes `GameMode:*` settings; the client draws one new HUD message kind.

**Tech Stack:** C# .NET 9 (SubspaceServer v4 plugin), xUnit; vanilla JS with `node --test`; Rust (oss-client, cargo).

**Spec:** `docs/superpowers/specs/2026-11-29-game-mode-phase4-rules-design.md`

## Global Constraints

- Settings are `GameMode:*` arena settings with `ConfigHelp` (owner-editable): values ≤ 64 chars, no `;` or `\`; ints with Min/Max.
- New settings and ranges: `GameMode:Rule` enum `None|Ctf|HoldBase` (default None); `GameMode:Lives` 0–999 (0 off); `GameMode:WinScore` 0–1000 (0 off); `GameMode:RoundReward` 0–1000000 (0); `GameMode:CaptureReward` 0–1000000 (1000); `GameMode:CtfNeedOwnFlag` bool (1); `GameMode:CtfReturnSec` 0–600 (30, 0 = never); `GameMode:HoldBaseSec` 5–3600 (30); `GameMode:HoldBaseReward` 0–1000000 (500).
- Arenas that set none of `Rule`, `Lives`, `WinScore` behave exactly as today.
- Teams: label team index 0–3 = freq 0–3, named Red, Blue, Green, Yellow; other freqs "Freq N".
- Events are dotted: `flag.captured`, `flag.returned`, `base.held`, `base.contested`, `pilot.out`, `team.out`, `score.reached`, `round.won` (plus the live ones).
- HUD message `05` text set: `3F 05 id anchor dx:i16 dy:i16 style rgba:u32 len text` (little-endian, text ≤ 64 UTF-8 bytes); `02` clears a timer or a text by id; built-in ids 3 score line, 4 your lives, 5–8 base holds.
- Arena messages at most one a second per arena, except the round result.
- Every "banner" in Tasks 7–9 means `RulesAnnounce(arena, text)` (Task 6): the HUD banner for our clients and the same text as an arena message, so Continuum players see it too.
- Mainloop only in the plugin. Work on `claude/game-mode-wizard-904376` (zone) and a client branch from `dare/main` in `~/oss-src/` worktree; ship by merging into `main` / `dare/main`; deploy only after Chris's OK, with `--by 'game-mode-wizard'`.
- Tests: `dotnet test tests/Dare.Arenas.Tests` ; `node --test tests/js/*.test.js` ; client `~/.cargo/bin/cargo test -p oss-client dare_hud`.

## Review Focus

1. A CTF arena whose map lacks a base or flag spot for a team: no flags spawn, the owner is told, no crash (test in Task 7).
2. A carrier who disconnects, changes ship or freq, or goes to spec: the flag drops where they were and returns after `CtfReturnSec` (Task 2 and Task 7).
3. Lives: a pilot who's out and leaves and rejoins, or changes freq, gets no fresh lives that round (Task 4).
4. A base hold when the holding team's last pilot dies inside it or specs (dead or spectating pilots don't count as inside) (Task 3 and Task 8).
5. A config change mid-round (owner applies new settings): state is rebuilt without double-registering callbacks or leaving a stale `ICarryFlagBehavior` (Task 6).

---

### Task 1: Map labels from the .lvl

**Files:**
- Create: `src/Dare.Arenas.Core/MapLabels.cs`
- Test: `tests/Dare.Arenas.Tests/MapLabelsTests.cs`

**Interfaces:**
- Produces: `public sealed record MapLabel(string Name, string Kind, short? Team, int? Index, int X, int Y);` and `public static class MapLabels { public static IReadOnlyList<MapLabel> Read(ReadOnlySpan<byte> lvl); public static string TeamName(short freq); }`. X/Y are the meta `x`,`y` (points, flag spots), −1 when absent (bases, areas).

- [ ] **Step 1: Write the failing tests**: `reads_our_labels_from_the_elvl` (a .lvl built in the test: "BM" bitmap header whose u32 at offset 6 points at an `elvl` block with two `REGN` chunks: `rNAM "Red base"` + `rDGM {"v":1,"kind":"base","team":0}`, and `rNAM "Blue flag"` + `rDGM {"v":1,"kind":"flagspot","team":1,"x":500,"y":512}`) → two labels with those fields; `skips_regions_without_our_chunk_or_bad_json`; `a_plain_lvl_has_no_labels` (no BM prefix, or BM with offset 0); `team_names` (`0`→"Red", `3`→"Yellow", `7`→"Freq 7").
- [ ] **Step 2: Run** `dotnet test tests/Dare.Arenas.Tests --filter MapLabelsTests`. Expected: FAIL (MapLabels not defined).
- [ ] **Step 3: Implement** `MapLabels.Read`: mirror `LvlFile.split` in `tiles.js` and `Elvl.regions` in `elvl.js` (same chunk walk: 4-char type, u32 size, data, pad to 4). Never throw on malformed input; return what parsed.
- [ ] **Step 4: Run** the filter again. Expected: PASS.
- [ ] **Step 5: Commit** `Game mode rules: read map labels (bases, flag spots) from the .lvl's eLVL regions`.

### Task 2: CTF flag state

**Files:** Create `src/Dare.Arenas.Core/CtfFlags.cs`; Test `tests/Dare.Arenas.Tests/CtfFlagsTests.cs`

**Interfaces:**
- Produces: `public enum CtfFlagState { Home, Carried, Dropped }`, `public enum CtfTouch { Ignore, PickUp, Return }`, and

```csharp
public sealed class CtfFlags(int teams, TimeSpan returnAfter, bool needOwnFlagHome)
{
    public CtfFlagState State(int flag);                 // flag index = owning team = server flag id
    public CtfTouch Touch(int flag, short playerTeam);   // own+Home→Ignore; own+Dropped→Return (→Home); enemy→PickUp (→Carried)
    public void Dropped(int flag, DateTime now);         // →Dropped
    public IReadOnlyList<int> TryCapture(short carrierTeam, IReadOnlyList<int> carried); // captured flags (→Home); empty if needOwnFlagHome and own flag not Home, or carried has none of the enemy's
    public IReadOnlyList<int> Tick(DateTime now);        // Dropped flags older than returnAfter (>0) → Home; returned
    public void Reset();                                 // all Home
}
```

- [ ] **Step 1: Failing tests**: `enemy_picks_up_and_own_team_returns`, `touching_your_own_flag_at_home_does_nothing`, `capture_needs_own_flag_home_when_set` (true and false variants), `dropped_flag_returns_after_the_delay_and_never_with_zero`, `capture_sends_the_flag_home`, `reset`.
- [ ] **Step 2: Run** `--filter CtfFlagsTests`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `Game mode rules: capture-the-flag flag state`.

### Task 3: Base holds

**Files:** Create `src/Dare.Arenas.Core/BaseHold.cs`; Test `tests/Dare.Arenas.Tests/BaseHoldTests.cs`

**Interfaces:**
- Produces: `public enum HoldKind { Started, Contested, Held }`, `public sealed record HoldEvent(string Base, HoldKind Kind, short Team, TimeSpan Left);`, `public sealed class BaseHold(TimeSpan holdFor) { public IReadOnlyList<HoldEvent> Update(string baseName, IReadOnlySet<short> teamsInside, DateTime now); public IEnumerable<(string Base, short Team, TimeSpan Left)> Running(DateTime now); public void Reset(); }`.
- Rules: exactly one team inside and no clock (or another team's) → Started; clock running and the inside set isn't exactly that team (empty included) → Contested (clock cleared); clock reached → Held and the clock restarts at once if still alone.

- [ ] **Step 1: Failing tests**: `a_team_alone_starts_a_hold`, `an_enemy_entering_contests_it`, `leaving_empty_contests_it`, `holding_for_the_time_scores_and_starts_again`, `two_bases_have_their_own_clocks`, `running_reports_time_left`.
- [ ] **Step 2–4:** run `--filter BaseHoldTests` (FAIL), implement, run (PASS).
- [ ] **Step 5: Commit** `Game mode rules: hold-the-base clocks`.

### Task 4: Lives and the round score

**Files:** Create `src/Dare.Arenas.Core/RoundRules.cs`; Test `tests/Dare.Arenas.Tests/RoundRulesTests.cs`

**Interfaces:**
- Produces:

```csharp
public enum GameRule { None, Ctf, HoldBase }
public sealed record RulesConfig(GameRule Rule, int Lives, int WinScore, int RoundReward, int CaptureReward,
    bool CtfNeedOwnFlag, int CtfReturnSec, int HoldBaseSec, int HoldBaseReward)
{ public bool Any => Rule != GameRule.None || Lives > 0 || WinScore > 0;
  public static GameRule ParseRule(string? s); }   // any case; unknown → None

public sealed class LivesLedger(int lives)
{
    public int Join(int playerId, short team);    // returns lives: kept if already in the round (even after leaving); a team that's out → 0;
                                                  // otherwise the fewest lives among the team's pilots with lives, or `lives` if none yet
    public int Died(int playerId);                // lives left (never below 0)
    public int LivesOf(int playerId);
    public void Moved(int playerId, short team);  // freq change keeps lives
    public bool TeamOut(short team);              // had pilots this round, none with lives
    public short? LastTeam();                     // one team with lives left after 2+ teams played; else null
    public void StartRound();
}

public sealed class RoundScore(int winScore)
{
    public int Add(short team, int n = 1);        // new total
    public short? Winner { get; }                 // first team to reach winScore (>0)
    public short? Leader();                       // unique highest, else null
    public IReadOnlyDictionary<short, int> Scores { get; }
    public string Line();                         // "Red 2 · Blue 1", teams in freq order, MapLabels.TeamName
    public void Reset();
}
```

- [ ] **Step 1: Failing tests**: `parse_rule`; lives: `deaths_take_lives_and_zero_is_out`, `leaving_and_rejoining_keeps_your_lives` (Review Focus 3), `freq_change_keeps_lives`, `a_late_joiner_gets_the_fewest_on_their_team`, `a_team_that_is_out_stays_out`, `last_team_needs_two_teams_to_have_played`, `start_round_resets`; score: `first_to_n_wins`, `leader_is_null_on_a_tie`, `line_names_teams`.
- [ ] **Step 2–4:** run `--filter RoundRulesTests` (FAIL), implement, run (PASS).
- [ ] **Step 5: Commit** `Game mode rules: lives, round score, rules config`.

### Task 5: HUD text message (zone and client)

**Files:**
- Modify: `src/Dare.Arenas.Core/DareHud.cs`; Test `tests/Dare.Arenas.Tests/DareHudTests.cs`
- Client (worktree `~/oss-src/rules-hud`, branch `rules-hud` from `dare/main`): Modify `crates/oss-client/src/game/dare_hud.rs`

**Interfaces:**
- Produces: `public static byte[] DareHud.Text(byte id, byte anchor, short dx, short dy, byte style, uint rgba, string text)` (layout in Global Constraints; 13 + text bytes); client `DareHud` handles kind 5 into a `texts: BTreeMap<u8, Text>`, `02` removes from timers and texts, `04` clears both, `draw` draws texts like a timer's label (scale 2 for style 1), and `pub fn texts(&self) -> Vec<(u8, String)>` for tests.

- [ ] **Step 1: Failing tests**: zone `text_bytes` (exact bytes for `Text(3, 6, -3, 20, 1, 0x11223344, "Red 2")`); client `a_text_stays_until_cleared` (same bytes as the zone test, then `02 03` removes it) and `short_text_packets_change_nothing`.
- [ ] **Step 2: Run** `dotnet test tests/Dare.Arenas.Tests --filter DareHudTests` and `~/.cargo/bin/cargo test -p oss-client dare_hud` in the client worktree. Expected: both FAIL.
- [ ] **Step 3: Implement** both sides.
- [ ] **Step 4: Run** both. Expected: PASS.
- [ ] **Step 5: Commit** in each repo: `Dare HUD: text lines that stay on screen (05)`.

### Task 6: Rules in the plugin: settings, labels, score line, first to N, round end

**Files:**
- Create: `src/Dare.Arenas/ArenaOwnership.Rules.cs`
- Modify: `ArenaOwnership.GameMode.cs` (arena action: call `ApplyRules(arena)` after `LoadHudTimers`; Start/Stop call `StartRules`/`StopRules`; Destroy calls `ForgetRules`), `ArenaOwnership.FlagHold.cs` (`RoundOver` calls `RulesRoundOver(arena)`), `ArenaOwnership.Hud.cs` (text built-ins stored per arena and per player, resent in `SendHudState`; `ShowText(arena, id, text, short? team = null)`, `ShowTextTo(player, id, text)`, `ClearText`)

**Interfaces:**
- Consumes: Tasks 1, 4, 5.
- Produces (private, used by Tasks 7–9): `sealed class RulesState { RulesConfig Config; IReadOnlyList<MapLabel> Labels; RoundScore Score; LivesLedger? Lives; CtfFlags? Ctf; BaseHold? Hold; }`, `Dictionary<Arena, RulesState> _rules`, `void RulesScore(Arena, short team, int n, string why)` (adds, updates text id 3, raises `score.reached` and calls `RulesWin` when Winner set), `void RulesWin(Arena, short? team, string message)` (banner, message, `GameMode:RoundReward` to the team's pilots, `round.won`, then `EndRoundNow` if the arena has rounds, else `RulesReset`), `void RulesReset(Arena)`, `void RulesSay(Arena, string)` (≤ 1/s), `void RulesAnnounce(Arena, string)` (HudBanner + RulesSay).
- ConfigHelp attributes for every setting in Global Constraints live on `ApplyRules`.
- Labels load: `IMapData.GetMapFilenameAsync(arena, null)`, read the file off the mainloop, `MapLabels.Read`, then queue the rest onto the mainloop. Rebuilding (ConfChanged) replaces the state; callbacks are registered once in `StartRules`, globally, and look up `_rules`.
- Kill points: with `WinScore > 0` and `Rule None`, `KillCallback` adds 1 for the killer's freq (not team kills).
- `RulesRoundOver`: with a WinScore and a `Leader()`, that team wins; equal → draw message; then `RulesReset`.

- [ ] **Step 1: Write the failing test**: a test in `tests/Dare.Arenas.Tests/RoundRulesTests.cs` named `config_any_is_false_for_an_arena_with_none_set` (RulesConfig defaults) — the plugin glue itself is checked in Task 10's zone run.
- [ ] **Step 2–4:** run (FAIL), implement, `dotnet build` clean and the full `dotnet test tests/Dare.Arenas.Tests` (PASS).
- [ ] **Step 5: Commit** `Game mode rules: plugin settings, map labels, score line, first to N`.

### Task 7: Capture the flag in the plugin

**Files:** Create `src/Dare.Arenas/CtfFlagBehavior.cs`; Modify `ArenaOwnership.Rules.cs`

**Interfaces:**
- Consumes: Task 2, Task 6.
- `CtfFlagBehavior : ICarryFlagBehavior`, registered on the arena (`arena.RegisterInterface<ICarryFlagBehavior>`) when `Rule == Ctf` and every team in `0..FlagCount-1` has a `base` and a `flagspot` label; unregistered when the rule goes away. First step of this task: read how `CarryFlags` picks the behaviour (`CarryFlags.cs` ~line 600: on its arena action) and make ours be picked up (register before, then reset the flag game via `ICarryFlagGame.ResetGame`, or replay the arena action as `ReplayCreate` does); ledger the ruling.
  - `StartGame`: `TryAddFlag` × teams. `SpawnFlags`: Home flags not on the map → `TrySetFlagOnMap(arena, id, spot, freq: team)`.
  - `TouchFlag`: per `CtfFlags.Touch`: PickUp → `TrySetFlagCarried`; Return → back on its spot, `flag.returned`, banner "Blue's flag is home".
  - `GetPlayerKillTransferCount` → 0; `PlayerKill` and `AdjustFlags` → each carried flag `TrySetFlagNeuted(arena, id, carrier tile)` and `CtfFlags.Dropped`.
  - Capture: on `MapRegionCallback` entering, and on the 1 s rules tick, a carrier inside a `base` label of their own team → `TryCapture`; captured flags back on their spots; `RulesScore(team, 1)`, `GameMode:CaptureReward` to the team, `flag.captured`, banner "Red captured Blue's flag!".
  - Tick: `CtfFlags.Tick` returns → back on spot, `flag.returned`.
- The wizard writes `Flag:CarryFlags 1`, `Flag:FlagCount` = teams, `Flag:FlagMode None`, and the server's carry timeout off (check the `Flag:FlagDropDelay` ConfigHelp for the "never drops" value).
- Missing labels: no behaviour registered, `Flag:FlagCount` flags not spawned by us, and `RulesSay` once per round: "Capture the flag needs a base and a flag spot for Blue (map editor, Game labels)."

- [ ] **Step 1:** Core tests already cover the decisions; add `CtfFlagsTests.flag_index_is_team` if any mapping helper is added. Otherwise go to the zone check in Task 10.
- [ ] **Step 2: Build** `dotnet build`. Expected: 0 errors, 0 warnings.
- [ ] **Step 3: Commit** `Game mode rules: capture the flag`.

### Task 8: Hold the base in the plugin

**Files:** Modify `ArenaOwnership.Rules.cs`

- Each 1 s tick with `Rule == HoldBase`: for every `base` label, the set of freqs of pilots in a ship, not dead, whose tile is in the region (`IMapData.FindRegionByName(arena, label.Name)?.ContainsCoordinate`). `BaseHold.Update` per base:
  - Started → HUD timer id 5+i, label "Red holding <base>", team null; banner on the first start only.
  - Contested → clear it, `base.contested`.
  - Held → `RulesScore(team, 1)`, `GameMode:HoldBaseReward` to the team, `base.held`, banner "Red holds <base>".
- No base labels: `RulesSay` once per round "Hold the base needs a base (map editor, Game labels)."

- [ ] **Step 1: Build** clean; full `dotnet test` PASS.
- [ ] **Step 2: Commit** `Game mode rules: hold the base`.

### Task 9: Lives in the plugin

**Files:** Modify `ArenaOwnership.Rules.cs`

- `Lives > 0`: `LivesLedger.Join` when a pilot enters a ship (ship/freq change callback) and on arena enter; `Died` on `KillCallback`; text id 4 "Lives N" to that pilot only (`ShowTextTo`).
- At 0: `IGame.SetShipAndFreq(p, ShipType.Spec, arena.SpecFreq)`, "You're out" banner to them, `pilot.out`. Re-entry refused for the round through an arena-registered `IFreqManagerEnforcerAdvisor` (read its interface in `SS.Core/ComponentAdvisors/IFreqManagerEnforcerAdvisor.cs`) with the message "You're out of lives until the next round."
- `TeamOut` newly true → `team.out`, banner "Blue is out". `LastTeam()` → `RulesWin(team, "Red wins the round: last team flying.")`.
- `RulesReset` calls `StartRound` and re-joins everyone in a ship.

- [ ] **Step 1: Build** clean; full `dotnet test` PASS.
- [ ] **Step 2: Commit** `Game mode rules: lives`.

### Task 10: The wizard: settings, summary, label check

**Files:** Modify `src/Dare.Arenas/Web/wwwroot/gamemode-rules.js`, `gamemode.js`; Test `tests/js/gamemode-rules.test.js`

**Interfaces:**
- Produces: defaults gain `ctf: { returnSec: 30, needOwnFlag: true, captureReward: 1000 }`, `hold: { seconds: 30, reward: 500 }`, `teams.lives: 0`, `scoring.winScore: 0`, `scoring.roundReward: 0`; objectives `ctf`, `holdbase`, `lives` lose `soon`; `R.labelCheck(game, labels) -> { ok: boolean, lines: string[] }`.
- Settings: `ctf` → the Flag settings in Task 7 plus `GameMode:Rule Ctf` and the CTF settings, and no `Flags` in `GameMode:Attach`; `holdbase` → no flags, no ball, `GameMode:Rule HoldBase`; `lives` → `fight` plus `GameMode:Lives` (default 10 when the card is picked); every objective writes `GameMode:Lives`, `GameMode:WinScore`, `GameMode:RoundReward` (0 when off) and `GameMode:Rule None` unless ctf/holdbase.
- Panels: CTF (return seconds, need own flag home, capture reward); Hold the base (seconds, reward); Teams & lives (Lives on/off and count, replacing the soon row); Scoring ("First to N points" on/off and N, round reward, replacing the soon row).
- The map check (`loadMap` already loads `labels`) shows `labelCheck` lines under CTF and Hold the base, with a link to `/arena/map`.

- [ ] **Step 1: Failing tests**: `ctf_writes_rule_flags_and_no_flag_hold_attach`, `holdbase_writes_rule_and_no_flags`, `lives_card_is_fight_with_ten_lives`, `every_objective_writes_lives_win_score_and_rule`, `summary_says_capture_the_flag_first_to_three`, `label_check_names_the_missing_team` ("Capture the flag needs a flag spot for Blue") and `label_check_ok_counts_bases_and_spots` ("Your map has 2 bases and 2 flag spots").
- [ ] **Step 2: Run** `node --test tests/js/gamemode-rules.test.js`. Expected: FAIL.
- [ ] **Step 3: Implement** settings, summary and `labelCheck`; then the panels and cards in `gamemode.js`.
- [ ] **Step 4: Run** `node --test tests/js/*.test.js`. Expected: PASS.
- [ ] **Step 5: Commit** `Game mode wizard: capture the flag, hold the base, lives, first to N`.

### Task 11: The Timers panel

**Files:** Create `src/Dare.Arenas/Web/wwwroot/gamemode-timers.js` (pure part plus panel, UMD like `gamemode-rules.js`); Modify `gamemode.js` (the Rules tab becomes "Timers", no longer `soon`), `WebServer.cs` (serve it with the other game mode files), the page's script list; Test `tests/js/gamemode-timers.test.js`

**Interfaces:**
- Produces: `GameModeTimers.EVENTS` (every dotted event: the live ones and Phase 4's; `timer.ended:<id>` offered per timer), `fromJson(text) -> timer[]`, `toJson(timers) -> string` (the shape `HudTimers.Parse` reads: id, label, seconds, anchor, dx, dy, style, colour, team, start, stop, restart, end), `validate(timers) -> string | null` (same rules as `HudTimers.Parse`: ids present and unique, at most 16, seconds 1–86400), `mount(host, { arena })` loading and saving through `GET/POST /api/gamemode/timers`.
- UI: a list; each timer: name, seconds, starts on / stops on / restarts on (event menus, several allowed), when it ends (message, banner, start another timer, end the round), shown to (everyone or a team), position (12-anchor picker). Text via textContent only.

- [ ] **Step 1: Failing tests**: `round_trips_the_hud_timers_shape` (the JSON in `HudTimersTests.Json` → fromJson → toJson parses equal), `validate_matches_the_zone` (missing id, duplicate id, 17 timers, seconds 0), `events_include_phase_4_and_timer_ends`.
- [ ] **Step 2–4:** `node --test tests/js/gamemode-timers.test.js` (FAIL), implement, all JS tests (PASS).
- [ ] **Step 5: Commit** `Game mode wizard: Timers panel`.

### Task 12: Local zone and browser check, then ship

- [ ] **Step 1:** Local zone (scratchpad `zone`, `restart.sh`; stop only by its own PID). A 2-team arena with a map holding Red/Blue bases and flag spots. With two bots (or a bot and the browser client):
  - CTF: pick up, return by a teammate, capture → score line `Red 1 · Blue 0`, banner, message; drop on death and return after the delay; missing-label message when a flag spot is removed;
  - Hold the base: alone → countdown, contested, held → score;
  - Lives 2: two deaths → spectator, can't re-enter, team out, last team wins, next round resets;
  - WinScore 2 ends the round; a config change mid-round leaves nothing doubled.
  Logged HUD packets (oss-bot logs "dare hud") match each step.
- [ ] **Step 2:** Browser on the local zone (`?weblogin` link from the bot): the cards, panels, label check, Timers panel save; the browser game draws the score line and lives.
- [ ] **Step 3:** Merge `origin/main` into the branch, full tests (dotnet, node, client), merge into `main` and push; client branch into `dare/main` and push.
- [ ] **Step 4:** Ask Chris before deploying the zone (`deploy/deploy.sh --by 'game-mode-wizard'`, restart only with nobody online) and the client (`deploy/deploy-client.sh --by 'game-mode-wizard'`).
