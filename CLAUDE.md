# dare-zone

The Foundation zone: a SubspaceServer plugin (player-owned arenas, accounts, game modes, scripting,
bots, tutorial, voice), its web tools and public site, and the scripts that deploy them. The browser
and desktop client is a separate repo, `subspace-foundation/dare-client`.

## This repo is public

Before anything is committed, or written in an issue or PR, ask: **does this expose a secret, a
private place or person, or narrow the search for something being kept private?** If it does, it does
not go in, however small. Secrets live only on the server and in ignored local files (`.local-zone/`).

## Map

| Path | What |
|---|---|
| `src/Dare.Arenas.Core/` | Pure logic, no server types: stores (accounts, arenas), game rules, bots director, tutorial, `Scripting/` (sandboxed Lua via MoonSharp). Test it here first. |
| `src/Dare.Arenas/` | The plugin: SubspaceServer modules and commands (`ArenaOwnership.*.cs` partials), web API + `Web/wwwroot/` (arena editor and tools, plain JS). |
| `tests/Dare.Arenas.Tests/` | xUnit tests for both projects. `tests/js/` node:test tests for the web tools. |
| `site/` | Static public site. Every file must be listed in `deploy/install-public-site.sh`. |
| `deploy/` | Guarded deploy scripts, zone config, arenas. See `deploy/README.md`. |
| `ships/`, `voice/` | Python generators (ship and tile art; voice clips). Own tests (`test_*.py`). |
| `tools/` | Site checks, tutorial LVZ build, game-mode art. |
| `vendor/SubspaceServer` | Upstream server (submodule). Do not edit; change behaviour from the plugin. |
| `docs/` | `architecture.md`, `requirements.md` (incl. must-not-regress), `testing.md`, `adr/`, specs and plans under `superpowers/`. |

## Build and test

```bash
git submodule update --init --recursive
dotnet test Dare.sln
node --test tests/js/*.test.js
bash deploy/test-live-guard.sh
bash deploy/test-apply-local.sh
bash deploy/test-test-zone.sh
bash tools/check-site.sh
bash tools/test-sync-tutorial-vectors.sh
cd ships && pip install -r requirements.txt && python3 -m unittest
```
All eight run in CI on every PR. Python, not yet in CI: `cd voice && python3 -m pytest`.
Details and conventions: `docs/testing.md`.

## How work is done

Work goes through issues and pull requests, never straight to `main` (protected: PR, CI `ci`, and the
`claude-review` status are required; squash merge only). Sessions use the `foundation-workflow` skill:
issue → claim → own worktree and branch `t/<n>-<slug>` → tests → PR → review → merge. Backlog: the
"Dare" GitHub Project. Never edit another session's worktree or the deploy checkouts.

## Conventions

- Logic goes in `Dare.Arenas.Core` with a test; the plugin layer stays thin.
- Follow the existing patterns in the file you touch. No new frameworks, no refactors beyond the task.
- A bug fix comes with a test that fails without it. Never weaken or skip a test to get green.
- Web tools are plain browser scripts, no build step: each IIFE attaches its API to `window`/`globalThis`
  so `tests/js` can `require` it. Keep logic in those exported objects, not in DOM handlers.
- New site file → add it to `deploy/install-public-site.sh` (CI checks).
- Behaviour the product owner asked to keep is listed in `docs/requirements.md`; keep its guards green.
- Architecture-shaping decisions get a short ADR in `docs/adr/`.

## Deploying

Merging does not deploy. Production releases happen only when the product owner asks, via the
`release` skill and `deploy/README.md`. Never copy files to the server by hand.
