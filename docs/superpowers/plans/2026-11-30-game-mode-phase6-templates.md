# Game mode Phase 6 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Five built-in starting points, game modes shared and kept through the Foundry, `?gamemode` in game (summary for everyone, list/switch for owners), and Powerball goals counting toward "first to N".

**Architecture:** Starting points are a pure JS module of partial wizard answers merged over the existing defaults. Sharing is one more Foundry file kind (`gamemode`): a JSON snapshot in `gallery_items`, kept into `pilot_game_modes` by person. Applying a mode records `arenas/<arena>/gamemode-applied.json`, which `?gamemode` reads. The in-game switch applies the saved settings through the existing `ApplySettings`.

**Tech Stack:** C# (.NET, SubspaceServer v4 plugin `src/Dare.Arenas`, pure logic `src/Dare.Arenas.Core`, xUnit `tests/Dare.Arenas.Tests`), vanilla JS (UMD modules in `src/Dare.Arenas/Web/wwwroot`, `node --test tests/js/*.test.js`), site `site/foundry.js`.

**Spec:** `docs/superpowers/specs/2026-11-30-game-mode-phase6-templates-design.md`

## Global Constraints

- Everything is keyed by **person** (`ArenaStore.PersonOfName(name)` / `Accounts.PersonOf(accountId)`), never by name; credit by `made_by`.
- Don't touch: `people`, `accounts.person_id`, `EnsurePeople`, `persons_v1`, `JoinPersons`, `arena_limits*`. No new tables expected; any new table has `person_id` and is on no join list.
- Game-mode cap: `ArenaStore.MaxPilotGameModes` (25); data cap `ArenaStore.MaxGameModeDataBytes` (64 KB).
- The in-game switch goes through `ApplySettings` (allow-list, value checks, `SettingBatchesPerMinute` 3, `SettingChangesPerMinute`, `LiveEditRefusal`); never a second settings writer.
- `gamemode.js` is also edited by `gamemode-phase5`: keep changes local (new functions, small call sites), and run `git fetch origin && git merge origin/main` before each task that touches it.
- Copy: plain words, as the wizard already writes them. Team names Red, Blue, Green, Yellow.

## Review Focus

1. A mode saved before Phase 6 (no `data.summary`), shared or `?gamemode`'d: shows name and maker only, never "undefined" or an empty line. Test in Tasks 4 and 5.
2. `?gamemode <name>` matching two modes ("ctf" vs "CTF 2v2"): an exact (case-insensitive) name wins; otherwise a unique prefix; otherwise "Which one? 1. … 2. …". Test in Task 5.
3. Keep when the keeper already has 25 game modes: refused with the cap message, the Foundry save count not increased. Test in Task 6.
4. A Foundry snapshot whose settings include a key off the owner allow-list (hand-made upload): refused at share, not at keep. Test in Task 6.
5. A non-owner typing `?gamemode 1` or `?gamemode list`: gets the summary plus "Only the arena's owners and co-mods can switch game modes.", nothing applied. Test in Task 5 (the role branch is tested through the pure picker returning `Need: Owner`).

---

### Task 1: Starting points module and the map-needs sentence

**Files:**
- Create: `src/Dare.Arenas/Web/wwwroot/gamemode-templates.js`
- Modify: `src/Dare.Arenas/Web/wwwroot/gamemode-rules.js` (add `needs`, Powerball "goals" wording)
- Modify: `src/Dare.Arenas/Web/wwwroot/arena.html` (script tag after `gamemode-rules.js`)
- Test: `tests/js/gamemode-templates.test.js`, `tests/js/gamemode-rules.test.js`

**Interfaces:**
- Consumes: `GameModeRules.defaults/withDefaults/settings/summary/attach`, `GameModeShips.defaults/settings`.
- Produces: `GameModeTemplates.list() → [{ id, name, blurb, needs, game, ships }]` (ids `ctf`, `rabbit`, `turf`, `powerball`, `duel`; `game`/`ships` fully merged, so callers use them as is); `GameModeTemplates.find(id) → template | null`; `GameModeRules.needs(game) → string` ("" when the map needs nothing).

Template values (verbatim from the spec table; my-call values in brackets):
- `ctf`: objective `ctf`, teams `{count:2, perTeam:8, even:true}`, scoring `{winScore:3}`, time `{minutes:20}`, ctf `{returnSec:30, needOwnFlag:true, captureReward:1000}`; ships: defaults with `roles.Spider = "flagrunner"`.
- `rabbit`: objective `rabbit`, teams `{count:0}` (free for all), flags `{holdSec:60, carrierOnRadar:true}`, scoring `{kill:"bounty"}`, time `{minutes:15}`.
- `turf`: objective `turf`, teams `{count:2, perTeam:10}`, scoring `{turfPoints:100, turfEverySec:60}`, time `{minutes:30}`.
- `powerball`: objective `powerball`, teams `{count:2, perTeam:8}`, ball `{count:1, layout:"LeftRight"}`, scoring `{goalReward:1000, winScore:5}`, time `{minutes:20}`.
- `duel`: objective `lives`, teams `{count:2, perTeam:4, even:true, private:false, lives:10, shipChangeSec:10}`, time `{minutes:30}`; ships: defaults with every role `"standard"`, pace `"standard"`.

- [ ] **Step 1: Write failing tests** in `tests/js/gamemode-templates.test.js` (reuse the `specs()` helper by copying it from `gamemode-rules.test.js` into a shared `tests/js/fixtures/gamemode-specs.js` and requiring it from both):
  - `list has the five in order`: ids `["ctf","rabbit","turf","powerball","duel"]`.
  - `every template's settings stay within spec`: for each, every value of `R.settings(t.game, specs())` and `G.settings(t.ships, shipSpecs)` passes min/max/choices (same check the rules test already uses).
  - `classic ctf`: `R.settings(t.game, specs())["GameMode:Rule"] === "Ctf"`, `"GameMode:WinScore" == 3`, `"Misc:TimedGame" == 120000`; `t.ships.roles.Spider === "flagrunner"`.
  - `powerball counts goals`: `"GameMode:WinScore" == 5`, `R.attach(t.game)` includes `"Balls"`, `R.summary(t.game)` contains `"First to 5 goals"`.
  - `duel`: `"GameMode:Lives" == 10`, `"Team:MaxPerTeam" == 4`, every `t.ships.roles[x] === "standard"`.
  - `needs`: ctf → `"A base and a flag spot for each team."`, turf → `"Flag tiles on the map."`, powerball → `"Goal tiles on the map."`, rabbit and duel → `""`; also `R.needs({objective:"holdbase"}) === "A base."`.
  - `find("nope") === null`; mutating a returned template doesn't change the next `list()` (fresh objects).
- [ ] **Step 2: Run** `node --test tests/js/gamemode-templates.test.js` → FAIL (module missing).
- [ ] **Step 3: Implement** `gamemode-templates.js` (UMD like `gamemode-rules.js`; requires `./gamemode-rules.js`/`./gamemode-ships.js` under node, `root.GameModeRules/GameModeShips` in the browser) and `needs(game)` in `gamemode-rules.js`; change the summary's win-score word to `"goals"` when the objective is `powerball` (line ~246) and the Scoring panel's default/unit in `gamemode.js` line 377–378 to `5` / `"goals"` for powerball.
- [ ] **Step 4: Run** `node --test tests/js/*.test.js` → all PASS.
- [ ] **Step 5: Commit** `Game mode: five starting points and the map-needs sentence`.

### Task 2: Powerball goals count toward "first to N" (plugin)

**Files:**
- Modify: `src/Dare.Arenas.Core/RoundRules.cs` (`RulesConfig` gains trailing `bool Goals = false`)
- Modify: `src/Dare.Arenas/ArenaOwnership.Rules.cs` (read `Soccer:BallCount`, kill callback, new goal callback, score-line word)
- Test: `tests/Dare.Arenas.Tests/RoundRulesTests.cs`

**Interfaces:**
- Produces: `RulesConfig.Goals` (true when `Rule == None` and the arena's `Soccer:BallCount > 0`); `RulesConfig.ScoreWord → "captures" | "base holds" | "goals" | "kills"`.

- [ ] **Step 1: Failing tests**: `ScoreWord_IsGoals_WhenGoals` (`new RulesConfig(GameRule.None, 0, 5, 0, 1000, true, 30, 30, 500, Goals: true).ScoreWord == "goals"`); `ScoreWord_Ctf_Captures`; `RoundScore_FifthGoalWins` (a `RoundScore(5)` with teams 0 and 1: four `Add(0,1)` don't win, the fifth reports the win, as the existing kill test does).
- [ ] **Step 2: Run** `dotnet test tests/Dare.Arenas.Tests --filter RoundRules` → FAIL.
- [ ] **Step 3: Implement.** In `ApplyRules`, pass `Goals: rule == None && _configManager.GetInt(cfg, "Soccer", "BallCount", 0) > 0`. In `Callback_RulesKill` score kills only when `!s.Config.Goals`. Register `BallGoalCallback` in the rules' register/unregister (next to the kill callback) with a handler that, when `s.Config.Goals && s.Config.WinScore > 0`, calls `RulesScore(arena, player.Freq, 1, $"reaches {WinScore} goals")`. Use `ScoreWord` in the score-line and messages instead of the inline words.
- [ ] **Step 4: Run** `dotnet test tests/Dare.Arenas.Tests` → PASS.
- [ ] **Step 5: Commit** `Rules: in Powerball, first to N counts goals`.

### Task 3: The applied record (Core) and Apply sending the mode

**Files:**
- Create: `src/Dare.Arenas.Core/GameModeApplied.cs`
- Modify: `src/Dare.Arenas/Web/SettingSetsApi.cs` (apply accepts optional `gameModeId`)
- Modify: `src/Dare.Arenas/ArenaOwnership.Hud.cs` or a new `ArenaOwnership.GameMode.cs` (path constant `AppliedFile = "gamemode-applied.json"`, `WriteGameModeApplied(arena, record)`, `ReadGameModeApplied(arena)`)
- Modify: `src/Dare.Arenas/Web/wwwroot/app.js` (`applyDiff` passes `diff.source.gameModeId` when present)
- Modify: `src/Dare.Arenas/Web/wwwroot/gamemode.js` `apply()` (flush, then `openDiff({ settings, gameModeId: st.id }, …)`)
- Test: `tests/Dare.Arenas.Tests/GameModeAppliedTests.cs`

**Interfaces:**
- Produces: `public sealed record GameModeApplied(string Name, string MadeBy, string Summary, string? Template, long ModeId, long Person, string AppliedBy, DateTimeOffset At)` with `static string ToJson(GameModeApplied)` and `static GameModeApplied? Parse(string? json)` (null on bad/missing JSON; strings trimmed to 200 chars name/by, 1000 summary); `static GameModeApplied From(long modeId, long person, string appliedBy, DateTimeOffset at, string name, string madeBy, string dataJson)` reads `data.summary` (string, may be missing → "") and `data.wizard.template`.
- `ArenaOwnership.RecordGameModeApplied(string arena, GameModeApplied rec)` (write tmp then move, like `ArenaTimersSaveAsync`) and `GameModeApplied? GameModeAppliedOf(string arena)`.

- [ ] **Step 1: Failing tests**: round trip `Parse(ToJson(r)) == r`; `Parse("not json") == null`; `Parse(null) == null`; `From(...)` with data lacking `summary` gives `Summary == ""`; with `{"version":1,"summary":"Capture the flag…","wizard":{"template":"ctf"}}` gives that summary and `Template == "ctf"`; a 5000-char summary is cut to 1000.
- [ ] **Step 2: Run** `dotnet test tests/Dare.Arenas.Tests --filter GameModeApplied` → FAIL.
- [ ] **Step 3: Implement** the record. In the apply handler (`/settings/apply`): after a successful apply, if `Num(body,"gameModeId") > 0` and `WebStore.GameModeOf(PersonKey(req), id)` exists, write the record (`AppliedBy` = signed-in name). Otherwise write nothing. `app.js`: in `applyDiff`, `const extra = diff.source?.gameModeId ? { gameModeId: diff.source.gameModeId } : {}` spread into the post body. `gamemode.js` `apply()`: `await flush()` first.
- [ ] **Step 4: Run** `dotnet test tests/Dare.Arenas.Tests` and `node --test tests/js/*.test.js` → PASS.
- [ ] **Step 5: Commit** `Game mode: an arena records the mode applied to it`.

### Task 4: Wizard: start from a template, summary saved, Fix the map

**Files:**
- Modify: `src/Dare.Arenas/Web/wwwroot/gamemode.js` (`create()`, `save()`, `mapNote()`, review summary)
- Modify: the Game mode tab CSS where the objective cards are styled (reuse the `.gmcards` classes)

**Interfaces:**
- Consumes: `GameModeTemplates.list/find`, `GameModeRules.summary/needs`.
- Produces: saved `data.summary` (the `R.summary(game, ships)` string), `data.needs` (`R.needs(game)`), `data.wizard.template` (id or absent).

- [ ] **Step 1: `create()`**: before the experience question, a dialog `"Start from"` with six cards (five templates + Blank, each name + blurb + needs as a dim line). Picking one sets `data.game`/`data.ships` from the template, the default name to the template's name, and `data.wizard.template`. Cancel aborts as today. Then the existing experience question.
- [ ] **Step 2: `save()`**: put `summary` and `needs` into the posted `data` every save. Starting from a template, the summary's first sentence is preceded by `Started from Classic CTF.`. Keep it in `summary()`'s output only on the page, not in the saved summary.
- [ ] **Step 3: `mapNote()`**: every warning gets a **Fix the map** button (`/arena/map?arena=<arena>`, the existing editor link target). When the map passes and `needs` isn't empty, show `needs` as a dim line.
- [ ] **Step 4: Verify in the browser** against the local zone (see Task 8 for starting it): create each of the five starting points; each opens with the right objective, the summary matches the table, the Review step shows the map check, and reloading the page keeps `template`. `node --test tests/js/*.test.js` still passes.
- [ ] **Step 5: Commit** `Game mode wizard: start from Classic CTF, Rabbit, Turf, Powerball or a 4v4 duel`.

### Task 5: `?gamemode` in game

**Files:**
- Create: `src/Dare.Arenas.Core/GameModeCommand.cs`
- Create: `src/Dare.Arenas/ArenaOwnership.GameMode.cs` (command handler; may hold Task 3's read/write too)
- Modify: `src/Dare.Arenas/Commands.cs` (`Add("gamemode", Command_gamemode)` under owners and co-mods, with help text in the same style)
- Test: `tests/Dare.Arenas.Tests/GameModeCommandTests.cs`

**Interfaces:**
- Produces: `public static class GameModeCommand` with
  - `enum Verb { Show, List, Switch }`, `static (Verb Verb, string Arg) Parse(ReadOnlySpan<char> parameters)` ("" → Show, "list" → List case-insensitive, anything else → Switch with trimmed arg);
  - `static PickResult Pick(IReadOnlyList<PilotGameMode> modes, string arg)` → `record PickResult(PilotGameMode? Mode, string? Message)`: a number 1..N picks by list position (list order = `ArenaStore.GameModes` order); exact name (case-insensitive) wins; else a unique prefix; several → Message `"Which one? 1. A  2. B"`; none → `"You have no game mode called “x”. ?gamemode list shows yours."`;
  - `static IReadOnlyList<string> ShowLines(GameModeApplied? rec)` → `["This arena has no game mode."]` or `"Game mode: <Name> (by <MadeBy>)"` followed by the summary wrapped at 200 characters into at most 3 more lines (no summary → only the first line);
  - `static IReadOnlyList<string> ListLines(IReadOnlyList<PilotGameMode> modes)` → `"Your game modes: 1. A  2. B …"` wrapped at 200 chars, or `"You have no game modes yet. Make one on the site: Arena Editor → Game mode."`.

- [ ] **Step 1: Failing tests**: `Parse("")`→Show; `Parse(" LIST ")`→List; `Parse("Classic CTF")`→(Switch,"Classic CTF"); `Pick` by `"2"`; by exact `"ctf"` when `"ctf"` and `"CTF 2v2"` exist → `"ctf"`; `"ct"` with those two → Message starting `"Which one?"`; `"0"` and `"99"` → no mode, message; `ShowLines(null)`; `ShowLines` with empty summary → one line; a 700-char summary → 4 lines total; `ListLines([])`.
- [ ] **Step 2: Run** `dotnet test tests/Dare.Arenas.Tests --filter GameModeCommand` → FAIL.
- [ ] **Step 3: Implement** the Core class, then `Command_gamemode`: Show replies `ShowLines(GameModeAppliedOf(arena))` to anyone. List/Switch: anyone without a role in the current arena gets the Show lines plus `"Only the arena's owners and co-mods can switch game modes."` (use `TryArenaRole(player, ownerOnly:false, …)` without its own error reply, or its role check directly). Person: `WebStore.PersonOfName(player.Name)`; none → `"Sign in with your account to use your game modes."`. Switch: `GameModeOf(person, mode.Id)` → `WithOwnConfig(player, arenaName, ownerOnly:false, cfg => { var r = ApplySettings(cfg, arenaName, player.Name, settings); if ok: RecordGameModeApplied(...From(...)); arena message "Game mode is now <Name>."; return r via ReportBatch })`. Reply `Applied <Name>: <ApplySettings' message>`.
- [ ] **Step 4: Run** `dotnet test tests/Dare.Arenas.Tests` → PASS.
- [ ] **Step 5: Commit** `?gamemode: the arena's game mode; owners list and switch`.

### Task 6: Foundry kind `gamemode`: share and keep (server)

**Files:**
- Create: `src/Dare.Arenas.Core/AccountStore.GalleryGameModes.cs`
- Modify: `src/Dare.Arenas.Core/AccountStore.Gallery.cs` (`GalleryFileKinds` adds `GameModeGalleryKinds()`, `GallerySources` adds `"gamemode"`)
- Modify: `src/Dare.Arenas/Web/GameModesApi.cs` (`POST /api/gamemodes/share`), `src/Dare.Arenas/Web/GalleryApi.cs` (Keep branch)
- Test: `tests/Dare.Arenas.Tests/GalleryGameModesTests.cs`

**Interfaces:**
- Produces:
  - `public static class GameModeSnapshot { const int Version = 1; static byte[] Build(string name, string madeBy, string data, IReadOnlyDictionary<string,string> settings); static string? Check(ReadOnlySpan<byte> file); static bool Looks(ReadOnlySpan<byte> file); static (string Name, string MadeBy, string Data, IReadOnlyDictionary<string,string> Settings)? Read(byte[] file); }`. The JSON is `{ "v":1, "name", "madeBy", "data":{…}, "settings":{…} }`. `Looks`: UTF-8 JSON object starting `{` with `"v":1` and a `data` object. `Check`: `ArenaStore.TryCheckGameModeData(data)` and `ArenaStore.TryCheckSettingSet(settings)` pass, size ≤ `MaxGameModeDataBytes + 16 KB`.
  - Kind: `new GalleryFileKind(new GalleryKind("gamemode", "Game mode", "Game modes", 0, 0, "gamemodes"), max, GameModeSnapshot.Looks, GameModeSnapshot.Check, Extension: "json", ContentType: "application/json")`. Check that `DetectGalleryKinds` reaches file kinds before the picture-size check for a 0×0 kind (it does for maps; confirm and adjust if 0×0 trips it).
  - `ArenaStore.KeepGameMode(long person, byte[] snapshot, out long id) → Result`: `Read` it; save through `SaveGameMode(person, madeBy, null, name, data, settings, out id)` (so the cap and checks apply).
  - `POST /api/gamemodes/share {"id"}`: reads `GameModeOf(person, id)`, `Build(...)` with `madeBy` = the record's `MadeBy`, then `_m.Accounts.AddGalleryItem(cur.Account.Id, "gamemode", 0, name, keywords: objective name, prompt: null, "gamemode", bytes)`. A duplicate-hash refusal returns `"Already in the Foundry."`.
  - Keep in `GalleryApi` `/gallery/save`: before `KeepInLibrary`, if the item's kind is `gamemode`: person from `Accounts.PersonOf(cur.Account.Id)`; `WebStore.KeepGameMode`; on success `Accounts.CountGallerySave(itemId)`; reply `{ ok, message, kept:"gamemodes", keptId }`.

- [ ] **Step 1: Failing tests**: `Build` → `Looks` true and `Check` null; `Check` refuses bad JSON, a missing `data.version`, and a settings key off the allow-list (e.g. `"Modules:AttachModules"`); `AddGalleryItem(…"gamemode"…)` stores it with kind `gamemode`; sharing the same bytes twice → second fails; `KeepGameMode` for person B makes a mode with `MadeBy` = the snapshot's `madeBy`; with B already at 25 modes → refused with the cap message and no new row (and the caller does not count a save).
- [ ] **Step 2: Run** `dotnet test tests/Dare.Arenas.Tests --filter GalleryGameModes` → FAIL.
- [ ] **Step 3: Implement** as in Interfaces.
- [ ] **Step 4: Run** `dotnet test tests/Dare.Arenas.Tests` → PASS (all existing Gallery tests too).
- [ ] **Step 5: Commit** `Foundry: game modes can be shared and kept`.

### Task 7: Share button and Foundry cards (pages)

**Files:**
- Modify: `src/Dare.Arenas/Web/wwwroot/gamemode.js` (toolbar: `Share to the Foundry…` next to Duplicate)
- Modify: `site/foundry.js`, `site/foundry.css` (game mode cards and Keep)

**Interfaces:**
- Consumes: `POST /arena/api/gamemodes/share {id}`, `/account/api/gallery` list (kind `gamemode`), `GET /account/api/gallery/image?id=` (the snapshot JSON), `/gallery/save` reply `kept:"gamemodes"`.

- [ ] **Step 1: Share button**: `Dlg.confirm("Share “<name>” to the Foundry? Anyone can keep a copy.")`, flush, post, show the message in `#gmmsg` with a link to `/foundry.html?kind=gamemode`.
- [ ] **Step 2: Foundry card** for kind `gamemode`: no picture. Fetch the snapshot JSON once per card (lazy, when visible) and show the name, `by <sharer>`, `data.summary` (or nothing when missing), `Map needs: <data.needs>` when not empty. `KEEP.gamemodes = "Add to my game modes"`; after keep, the message links to `/arena/me#gamemode=<keptId>` (use whatever the Game mode tab already accepts to open a mode, or add `open(id)` from that hash in `gamemode.js` `show()`).
- [ ] **Step 3: Verify in the browser** (local zone): share a mode as account A; it appears in the Foundry under "Game modes" with its summary; as account B Keep → it opens in B's Game mode tab with "by A"; sharing it again says "Already in the Foundry."; desktop and 375 px widths.
- [ ] **Step 4: Commit** `Foundry: game mode cards; Share to the Foundry on the Game mode tab`.

### Task 8: Whole-branch check, local zone, merge

- [ ] **Step 1:** `git fetch origin && git merge origin/main`; resolve `gamemode.js` conflicts keeping both sides.
- [ ] **Step 2:** `dotnet test tests/Dare.Arenas.Tests` and `node --test tests/js/*.test.js` → all PASS.
- [ ] **Step 3: Local zone** (as earlier phases ran it; see `deploy/README.md` local section): apply Classic CTF from the site to a test arena; `?gamemode` shows it; `?gamemode list`; `?gamemode 2` switches and the arena message appears; a fourth switch inside a minute is refused by the rate limit; a non-owner gets the summary and the owners-only line; Powerball with a bot: goals raise the score line and goal 5 ends the round.
- [ ] **Step 4:** Merge into `main`, push `origin main`. **No deploy without Chris's OK** (plugin: `deploy.sh`, zone restart with nobody online; site: `publish-site-from-mac.sh`; both `--by 'gamemode-phase6'`).
