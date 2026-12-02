# Tutorial step vectors

Shared test vectors for the tutorial's step machine. The zone's C# `TutorialRun` (`tests/Dare.Arenas.Tests/TutorialVectorTests.cs`) and the browser client's Rust port (dare-client `crates/oss-client/src/game/tutorial_run.rs`) both run every file here, so the offline browser tutorial and the zone tutorial can't drift apart.

**After changing a vector, `script.json` or `TutorialRun`:** run `dotnet test`, then `tools/sync-tutorial-vectors.sh <your dare-client worktree>` (or set `CLIENT_DIR`; there is no default). The target must be the top of a dare-client checkout on a task branch (`t/*`); `main`, detached deploy checkouts and old clones on other branches are refused. It copies these files and `src/Dare.Arenas/tutorial/script.json` into the client's `crates/oss-client/tests/fixtures/tutorial/`. Then run `cargo test -p oss-client` there and commit the copies in both repos. Don't name a vector `script.json`: that name is the shipped script's in the fixture folder.

## Run vectors

One file is one run of the machine:

```json
{
  "name": "flag-home",
  "about": "what it shows",
  "script": "shipped",
  "lean": false,
  "startStep": 0,
  "start": {"step": 0, "fx": ["EngineOn", "SetCast 0", "ShowObjective none", "SetWaypoint none", "Say 1/3 0"]},
  "events": [
    {"wait": 2.5, "event": "Tick", "step": 1, "done": false, "fx": ["..."]}
  ]
}
```

- `script`: `"shipped"` for `src/Dare.Arenas/tutorial/script.json`, or an inline script object. Inline scripts go through the parser like the real one.
- `lean` (default false) picks the lean casts. `startStep` (default 0) is where the run starts.
- `start` holds what `Start()` must return. Each `events` entry is fed to `Handle` in order.
- `wait` (seconds, may be fractional, default 0) moves the clock forward first. The clock starts at 0 and only moves by `wait`.
- `step` is the step index the run must be at afterwards. `done`, when given, is whether the run must be finished.
- `fx` (default `[]`) lists exactly the effects returned, in order. An entry with no space matches the effect's kind only (`"Say"`). Otherwise it must equal the full description:

| Effect | Description |
| --- | --- |
| Say | `Say <step>/<of> <line index>` |
| RevealPart, PointAt | `RevealPart <Part>`: Radar, Energy, StatBox, Items, Chat |
| Grant | `Grant <prize>` |
| EngineOff, EngineOn, ShowSkipPrompt, Finished | the name alone |
| Revoke | `Revoke <prize> <count>` |
| Warp | `Warp <x> <y>` |
| SetCast | `SetCast <number of cast lines>` |
| ShowObjective | `ShowObjective <objective index>`, or `ShowObjective none` |
| SetWaypoint | `SetWaypoint <spot> <x> <y>`; `-` for a bare tile with no spot; `SetWaypoint none` |
| BotSays | `BotSays <role>` |
| Countdown | `Countdown <seconds>` |

Events are written as a word plus space-separated arguments:
- `Rotated <0-39>`, `Moved <x> <y>`, `Fired <weapon>`;
- `Killed <role> [<bot index>]` (no index: an unknown bot, which always counts);
- `EnteredSafe`, `PickedGreen`, `SaidPublic`, `ChangedShip <ship>`;
- `GotFlag`, `LostFlag`, `FlagOnMap <x> <y>`, `ScoredGoal`, `Died`;
- `EnergyRead <energy> <max>`, `Skip`, `Tick`.

## Parse vectors

A file with `rejects` and `accepts` tests the script parser instead. Each entry's `script` (or `raw`, a string that may not be JSON at all) must fail to parse for `rejects`, and must parse for `accepts`. Each entry has a `why`.

The C# test also checks that the run vectors together cover every check kind.
