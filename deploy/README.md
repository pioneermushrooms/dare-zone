# Deploying to the Foundation zone

## Deploying safely

Many sessions work at once; whoever deploys last must never roll back anyone else. So:

1. **Work on your own branch** in your own worktree (`t/<issue>-<slug>`). Never commit into another
   session's branch or worktree; coordinate on the issue instead.
2. **Land changes through a pull request into `main`.** `main` is protected in this repo and in the
   browser client (dare-client): PR, passing CI and review are required, squash merge only, and direct
   pushes are refused. Merging does not deploy.
3. **Deploy only from the tip of `main`**, from a deploy checkout:
   ```bash
   git -C ~/dare-zone/.claude/worktrees/deploy fetch origin && git -C ~/dare-zone/.claude/worktrees/deploy switch --detach origin/main
   git -C ~/oss-src/deploy fetch dare && git -C ~/oss-src/deploy switch --detach dare/main
   ```
   then run one of:
   - `deploy/deploy.sh --by <label>`: plugin + site + zone config.
   - `deploy/publish-site-from-mac.sh --by <label> <full sha>`: static site only.
   - `deploy/deploy-client.sh --by <label>`: the browser game at `/play/` (builds `~/oss-src/deploy`).
   - `deploy/live-record.sh`: shows what is live and who holds the deploy lock.
4. **Never copy files to the server by hand**, and deploy only when the product owner asks for it.

What the scripts enforce:

- the checkout is clean and is exactly the tip of `main` on GitHub;
- the commit contains what is live, read from `/var/www/foundation/DEPLOYED.json` (site) or
  `/var/www/foundation/play/DEPLOYED.json` (client). If refused, get the live commit merged into `main` through a PR.
  `--force-rollback` overrides after listing the commits it would drop; only when the product owner says so;
- nothing was changed by hand: each record lists the sha256 of every file its deploy shipped, and
  the next deploy is refused when any of them differs on the server (someone copied files by hand,
  so the record no longer says what is live). Get that work merged into main and deployed;
- CI passed on that exact commit (read from GitHub): `ci` for the zone and site; the client's `test` jobs
  (Linux, macOS, Windows), `docs` and `deny`. Still running = wait; failed or missing = refused. No override:
  fix it through a pull request;
- client only: when the client pins oss-core (`oss-core.rev`), the `../oss-core` it builds against is
  exactly that commit and clean (before and after the build); the record names it (`core_commit`);
- one deploy at a time (`flock` on `/var/lock/foundation-deploy.lock`; a refused deploy is told
  who holds it). The server-side installers refuse to run outside a deploy;
- each deploy writes the new record: repo, branch, commit, UTC time and `--by` (public: use a
  session or branch label).
- afterwards a public check: site and arena pages answer, and `/play/` serves the deployed commit. A
  failure exits non-zero and prints how to roll back (the zone itself is checked and rolled back
  automatically by `remote-install.sh`).

Tests: `deploy/test-live-guard.sh`.

The zone's bot program (`oss-bot`, used by arena bots and the tutorial) is updated only by a zone deploy
that bundles a Linux build: `OSS_BOT_LINUX=<path> deploy/deploy.sh ...`. A client deploy alone leaves the
old bot running, so a client change that touches `oss-bot` ships in two steps: client, then zone.

## Shipping the in-game tutorial

The tutorial spans the zone (plugin and `arenas/#training`), the static site (`tutorial.js`,
`tutorial.css`, `tutorial-vex.svg`, `index.html`) and the browser client (its `?tutorialclient`
hints). Ship **the zone first, or together with the client and site**: a client or page that
arrives before the zone sends `?tutorialclient` to a zone that doesn't know it, and the page's
mentor box waits for hints that never come. `site/index.html` bumps the `start.mjs?v=` cache
buster with each client change, so browsers fetch the new client once it is deployed.

The browser's offline training also needs the site's `/tutorial/script.json`, `training.lvl` and
`settings.json`. Both site deploys stage them into `site/tutorial/` from the zone's script and
`deploy/arenas/#training` (`deploy/stage-tutorial.sh`); rerun `tools/tutorial-lvz/build.js` after
changing the map or `arena.conf`. Ship **the client first, then the site right after**:
- The site commit bumps `start.mjs?v=`. A site that goes first makes browsers fetch the old client
  and wasm under the new `?v=` URLs. Caddy sends no Cache-Control, so a browser may keep that stale
  client under those URLs after the new one ships.
- Client first is harmless. The old page (still loading `?v=` of the previous build, which the
  server answers with the new files) has no `foundationTrainingGate`, so Play flies as before, and
  nothing sets `dare.tutorial.unrecorded`, so no `?tutorial done` is sent. Its `tutorial.js` reads
  `~tut~ offline` as an unknown hint and ignores it. The only gap: until the site ships, a typed
  `?tutorial` from the new client gets `~tut~ offline` instead of a zone run, so nothing happens.

## Zone settings: the tutorial and bots

`[Tutorial]` in the zone's global config (`?tutorialstats` shows how many finished, left and are running):

| Setting | Default | Meaning |
| --- | --- | --- |
| `Enabled` | 1 | Newcomers are taken into the tutorial, and `?tutorial` works. |
| `FullCasts` | 10 | Tutorials running at once with the full bot cast (target, 5-bot swarm, teammate); each one beyond gets one bot that plays every part. |
| `MaxTutorials` | 30 | Most tutorials at once; beyond it a newcomer is only offered the tutorial. |

Each tutorial runs its own bot host (`oss-bot`). Measured 2026-11-28 on a local zone with a
release `oss-bot` and a full cast of 7 bots during the swarm: about **78 MB resident and 1% CPU
per full-cast host** (28 MB before the bots connect), so 10 full casts are about 780 MB on top of
the zone. Size `FullCasts` and `MaxTutorials` to the server's memory.

Tutorial bots are **separate from `[DareArenas] MaxBots`** (the zone-wide cap on arena owners'
bots, default 30): they are not counted against it, and `MaxBots = 0` does not stop them. Use
`[Tutorial] Enabled = 0` or `FullCasts`/`MaxTutorials` for those.
