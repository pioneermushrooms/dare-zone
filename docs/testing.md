# Testing

## What CI runs (every pull request, and every push to `main`)

| Command | Covers |
|---|---|
| `dotnet test Dare.sln` | xUnit tests in `tests/Dare.Arenas.Tests` for the plugin and `Dare.Arenas.Core` |
| `node --test tests/js/*.test.js` | Web tools (editor, tiles, LVZ, timers, tutorial page, ...) |
| `bash deploy/test-live-guard.sh` | The deploy guard: no rollback of live commits, hand-changed files, lock |
| `bash deploy/test-apply-local.sh` | Zone config edits: DirectoryPublisher off, so the hidden Foundation zone stays off the zone lists |
| `bash deploy/test-test-zone.sh` | The Open SubSpace test zone deploy: dry run, refusals, install beside the Dare zone, rollback |
| `bash tools/check-site.sh` | Site install list, font links, client cache buster, front page sends players to Wormhole |
| `bash tools/test-sync-tutorial-vectors.sh` | `tools/sync-tutorial-vectors.sh` only copies into a dare-client task worktree |
| `cd ships && python -m unittest` | Ship, tile and graphics generators (`pip install -r requirements.txt`) |

Checkout needs the submodule: `git submodule update --init --recursive`. CI uses .NET 9, Node 24 and Python 3.12.

Not yet in CI (run it when you touch that folder): `cd voice && python3 -m pytest`.

## Writing tests

- Put logic in `Dare.Arenas.Core` and test it there; plugin code that needs the server stays thin.
- Web tools: test the API object each script attaches to `globalThis` (see existing `tests/js/*.test.js`).
- A bug fix needs a test that fails before the fix.
- Deterministic only: inject clocks and timing hooks (e.g. `ArenaScript`'s `clock` and `callMs`); no
  sleeps, no network, no real wall-clock budgets.
- Tests that guard a line in `requirements.md` are named on that line; keep the two in step.
- Never weaken, skip or delete a test to make a change pass. If a test is wrong, fix it in its own commit
  and say why in the PR.
