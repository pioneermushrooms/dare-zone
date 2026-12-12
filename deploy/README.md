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
   - `deploy/deploy-test-zone.sh --by <label>`: the Open SubSpace test zone and its browser page on
     its own subdomain (see "The Open SubSpace test zone" below).
   - `deploy/deploy-hub.sh --by <label> <full website sha>`: the SubSpace Foundation Hub
     (subspace-foundation/website) as the front page (see "The Hub" below).
   - `deploy/deploy-site-service.sh --by <label> <full site-service sha>`: the site service
     (subspace-foundation/site-service: accounts, My zones, the zone link, the central biller; see
     "The site service" below).
   - `deploy/live-record.sh`: shows what is live (site, client, Hub, site service) and who holds the
     deploy lock.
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

**Database migrations and rollback.** The zone deploy backs up the store before it changes anything:
`remote-install.sh` writes a consistent copy (sqlite `.backup`) to
`/root/backup-arena-ownership-<timestamp>/data/dare-arenas.db` (`B=$(cat /root/backup-arena-ownership-latest)`).
Its automatic rollback puts back the previous plugin, config, Caddyfile and site, but **not** the
database. Some releases change table shapes at start, for example the multi-script release (#47:
`MigrateScriptRowsToGame` keys script data, state and locks by script). A rollback past such a release needs
that backup too: stop subspace, `cp $B/data/dare-arenas.db /opt/subspace/zone/data/dare-arenas.db`, then
start the previous build. Anything saved after the deploy is lost.

Tests: `deploy/test-live-guard.sh`.

### The Hub: subspacefoundation.com's front page

The Hub (repo subspace-foundation/website, `python3 build.py` → `dist/`) is the front page. Caddy serves
`/`, `/index.html`, `/404.html`, `/packs/*`, `/create/*`, `/docs/*`, `/static/*`, `/download/*` and the
account pages (`/sign-up/*`, `/sign-in/*`, `/settings/*` and My zones at `/zones/*`, whose forms call the
site service under `/api/`) the arena directory (`/arenas/*`, plural), the feature catalogue (`/features/*`), My Armory (`/armory/*`) and the Foundry
(`/foundry/*`) from `/var/www/hub`
with the Hub's own headers (`deploy/hub.caddy`, between `# BEGIN foundation-hub` / `# END foundation-hub`
markers at the top of the `subspacefoundation.com` block), and a missing static page gets the Hub's 404
page. Everything else stays on `/var/www/foundation` as before: `/fly.html`, `/play/`, `/arena/*`,
`/account/*`, `/pilot/*`, the editor and the Dare site's Foundry page (`/foundry.html`), `style.css` (and the zone's `/arenas.js`, and the site's `/features.html`, `.css` and `.js`). The Foundation site's `index.html`
is still published and is the front page again if the Hub's routes are taken out. Every top-level folder
the Hub build ships must be in `hub.caddy`'s `@hub` list: `deploy-hub.sh` and `install-hub.sh` refuse a
build with one that isn't, before anything changes.

```bash
deploy/deploy-hub.sh --by <label> [--dry-run] [--first-deploy] [--force-rollback] <full website sha>
```

- The commit must be on the website's `main` with its `ci` check passed, and its
  `deploy/Caddyfile.snippet` must set the same two Content-Security-Policies as `deploy/hub.caddy` here:
  the site's (`@site`) and the pack creator's (`@create`, `/create/*`, which adds `'wasm-unsafe-eval'` for
  the live stage's browser client). Change them through reviewed PRs on both sides.
- **oss-pack.** The build makes the feature bundles with oss-pack, so the deploy uses the one the website
  pins (`sources.toml` `[oss_pack] rev`, an oss-client commit, with oss-core at that commit's
  `oss-core.rev`), never one on the PATH or in `OSS_PACK`. It builds it from those two commits
  (`cargo build --release --locked -p oss-pack`, clean exports) into `~/.cache/oss-pack/<client>-<core>/`,
  reuses it for later deploys at the same pin, passes it to `build.py` with `--require-oss-pack`, and
  records the pins in the Hub's `deploy.json`. A website commit without the pin is refused.
- **Classic tilesets.** When the website's `sources.toml` pins the private
  `subspace-foundation/classic-tilesets` (`[classic_tilesets]` repo, rev, path), the machine you deploy from
  must be able to read that repository **without a prompt**: the GitHub account's git credentials (as for
  any private repo) or a read-only deploy key. The deploy checks this first (`git ls-remote`, prompts off)
  and stops with a sentence if it can't. It then fetches that commit, checks its originals against its
  `SHA256SUMS`, builds with `--classic-tilesets <path> --require-classic-tilesets`, checks the build has
  `create/tiles/classic/`, and records the pin in `deploy.json`. A website that pins none deploys without
  them.
- It builds `dist/` from that exact commit, takes `hub.caddy` and `install-hub.sh` from dare-zone's
  `origin/main`, and under the deploy lock checks the Hub's record (`/var/www/hub/DEPLOYED.json`:
  ancestry, files changed by hand; `--first-deploy` the first time).
- `install-hub.sh`, on the server, backs up the Caddyfile and the live Hub to `/root/backup-hub-<ts>/`,
  installs, reloads Caddy and checks the routes: the Hub's pages (a pack page and its zip too) are the
  installed files with the Hub's CSP (`/create/` with the `@create` one; and `nosniff`, `DENY`), a missing page gets the Hub's 404 with all the Hub's headers, `/fly.html` is still the
  Foundation site's, and `/arena/` and `/account/signup` answer. Any failure puts both back.
- **The admin pages.** The website's private `admin-pages/` (the admin-only guide, website#72) are never in
  `dist/`, and the deploy refuses a build that holds their text. From the same website commit,
  `install-hub.sh` puts them where the site service serves them to signed-in admins only (site-service#24):
  - the folder is `SITE_ADMIN_PAGES` from `/etc/site-service.env`, else `/srv/site-service/admin-pages`;
  - it is refused if it is under, or holds, `/var/www/hub`, the Foundation site or any `root` in the Caddyfile
    or the files it imports. Paths are compared resolved (symlinks, `//`, `.`). A Caddyfile it cannot read
    fully (an `import` that is neither a file nor a snippet, a `root` it cannot resolve) is refused;
  - it is built beside the live folder and renamed into place, owned `root:site-service`, folder 750 and files 640;
  - it is backed up with the Hub and put back on any failure.

  The record lists them (`admin_pages`: the folder and each file's sha256). The next deploy refuses if one
  was changed by hand, as it does for the Hub's files.
- **The site service's settings.** When `/etc/site-service.env` lacks `SITE_ADMIN_PAGES` or `SITE_ADMINS`,
  the deploy adds them. A key that is there, even set to nothing, is left alone. `SITE_ADMINS=/etc/site-service.admins` is made empty if missing, which means no admins.
  The admin list is the operator's to write (account ids, one per line; site-service `deploy/RUNBOOK.md`,
  "Changing the admins"), never the script's. The service reads its settings at start, so after a deploy
  that adds them, the deploy says so: run `systemctl restart site-service` once. The deploy never restarts
  it. Later changes to the list take effect with `systemctl kill -s HUP site-service`.
- **Backups hold secrets.** Each `/root/backup-hub-<ts>/` holds a copy of `/etc/site-service.env`, so it is
  root's only: the folder is 700 and the copy 600. After a good install only the newest 5 are kept, and
  older ones are deleted. Rolling back by hand also covers the admin pages and the env file: see the
  header of `install-hub.sh`.
- It refuses a `subspacefoundation.com` site block that has its own `handle_errors` (it would clash
  with the Hub's 404 page). Other sites' `handle_errors` are left alone.
  If the site block sets a Content-Security-Policy with `defer`, that one wins over the Hub's, so the
  route check fails and the deploy rolls back: exclude the Hub's paths from it first, in a reviewed change.

Tests: `deploy/test-deploy-hub.sh` (a real Caddy on loopback; needs `caddy` on PATH).

### The site service

The site service (repo subspace-foundation/site-service; its `deploy/RUNBOOK.md` describes the host)
answers the Hub's account pages, My zones, the zone link and the central biller from
`/srv/site-service/site-service` (unit `site-service`, settings in `/etc/site-service.env`). It is
deployed only with:

```bash
deploy/deploy-site-service.sh --by <label> [--dry-run] [--first-deploy] [--force-rollback] <full site-service sha>
```

- The commit must be on site-service's `main` with CI passed: `test (ubuntu-latest)`,
  `test (windows-latest)`, `docs` and `deny`. macOS is reported, not required (GitHub's macOS runners keep
  cancelling jobs).
- It builds the release binary for Linux x86-64 in Docker (`rust:1-bookworm`, target and registry kept
  in `~/.cache/oss-linux/`) from clean exports of that exact commit, with oss-server at its
  `oss-server.rev` and oss-core at that commit's `oss-core.rev` beside it, as site-service's CI does.
- `--dry-run` reads the live record (and nothing else on the server), prints it against the new commit
  with every site-service commit between them (or the ones it would drop), and what the deploy would do.
  It builds nothing and takes no lock.
- Under the deploy lock (a held lock refuses at once, naming who holds it) it checks the record,
  `/srv/site-service/DEPLOYED.json` (ancestry, and the binary's sha256: a binary changed by hand is
  refused; `--first-deploy` the first time, when the live binary was installed by hand), and runs
  `install-site-service.sh` from dare-zone's `origin/main` on the server, which refuses to run outside
  a deploy and:
  - refuses before changing anything unless the unit runs `/srv/site-service/site-service` and
    `SITE_DATABASE` is a database file that exists;
  - backs up the database (`sqlite3 .backup`, a consistent copy while it runs) and the running binary
    to `/root/backup-site-service-<ts>/` (700; the database copy 600: it holds email addresses and
    password hashes; the newest 5 are kept), and notes the schema (`PRAGMA user_version`);
  - installs the binary (the old one also as `site-service.prev`) and restarts `site-service`;
  - checks the unit is active, `/api/health` answers `ok` with the commit's version, and, when
    `SITE_ADMINS` is set, the log since the restart says "admins loaded" (a bad admin file stops the
    service at start);
  - on any failure stops the service, puts the old binary back and, if the new one migrated the
    database, the backup too (anything written since is lost), then starts and checks the old one.
- The record names the commit, its oss-server and oss-core, the version, the schema before and after,
  whether it migrated, and the backup. `deploy/live-record.sh` shows it.

**Before the first deploy:** the live binary was installed by hand, so there is no record:
`--first-deploy` once. Run `--dry-run` first, as always.

Tests: `deploy/test-deploy-site-service.sh` (fake ssh and systemd, a real `sqlite3` database).

The zone's bot program (`oss-bot`, used by arena bots and the tutorial) is updated only by a zone deploy
that bundles a Linux build: `OSS_BOT_LINUX=<path> deploy/deploy.sh ...`. A client deploy alone leaves the
old bot running, so a client change that touches `oss-bot` ships in two steps: client, then zone.

## The Open SubSpace test zone

`deploy/deploy-test-zone.sh` runs the Open SubSpace template zone ("Wormhole") beside the Dare zone
on the same server, so the template can be played through the browser. It is built from the
organisation's repositories, not from this one: oss-server (the zone and its kit,
`deploy/test-zone/`, runbook `docs/test-zone.md`), its pinned oss-core, and oss-client (its browser
build, `web/build.sh`, its example packs and the packs it ships in `packs/`). This repository only
holds the guarded deploy.

| | Dare zone | Test zone |
|---|---|---|
| units | `subspace`, `foundation-browser-public` | `oss-test-zone`, `oss-test-zone-gateway` |
| game, ping | UDP 5000, 5001 | UDP 5400, 5401 (TCP 5400 chat: keep closed) |
| browser gateway | UDP 4443 | UDP 4543 |
| page | `https://subspacefoundation.com/play/` | `https://<host>/play/` (default host `wormhole.subspacefoundation.com`) |
| files | `/opt/subspace`, `/var/www/foundation` | `/opt/oss-test-zone`, `/var/lib/oss-test-zone`, `/var/www/oss-test-zone` |
| Caddy | the `subspacefoundation.com` block | its own block between `# BEGIN oss-test-zone` and `# END oss-test-zone` |
| live record | `/DEPLOYED.json`, `/play/DEPLOYED.json` | `https://<host>/play/DEPLOYED.json` (+ `deploy.json`: core, client, packs; `build.json`: the page's commit) |

The install never touches the Dare zone: it refuses a port another service holds, changes no line of
the Caddyfile outside its own block (checked before installing), and at the end requires the Dare
zone to be the same process as before and still answering, or it rolls itself back. Both kinds of
deploy share the one deploy lock.

**Before the first deploy** (once, by the product owner):
- DNS: an `A` record for the host (default `wormhole`) pointing at the server, **DNS only**: a
  proxied record carries no UDP and the gateway needs the real certificate. There is no wildcard
  record; the install refuses until the name resolves to the server.
- Firewall (host and provider): open **UDP 5400, 5401 and 4543** inbound. TCP 80/443 are already open
  for Caddy. Leave TCP 5400 closed.

**Checkouts.** Like the client's, the deploy builds from checkouts at the pushed tip of `main`, kept
apart from anyone's working tree (oss-core beside oss-server and oss-client, at the commit in
`oss-core.rev`; both must pin the same one):
```bash
git -C ~/open-subspace/oss-server worktree add --detach ~/open-subspace/deploy/oss-server origin/main
git -C ~/open-subspace/oss-core worktree add --detach ~/open-subspace/deploy/oss-core "$(head -1 ~/open-subspace/deploy/oss-server/oss-core.rev)"
git -C ~/open-subspace/oss-client worktree add --detach ~/open-subspace/deploy/oss-client origin/main
```
Later: `git fetch origin && git switch --detach origin/main` in each (oss-core: the pinned commit).

**Deploy:** always look first, then deploy the same commits:
```bash
deploy/deploy-test-zone.sh --by '<label>' --dry-run
deploy/deploy-test-zone.sh --by '<label>' --first-deploy     # the first time only; afterwards without it
```
`--dry-run` runs every local check (checkouts, pins, CI, pack hashes, the page's build tools) and prints what it would build,
the `config.json`, the Caddy block and both units; it builds and downloads nothing and does not
contact the server. The deploy refuses the same things as the others (not the pushed tip of main,
CI not green on that exact commit for oss-server and for oss-client (oss-client also its `wasm` job; macOS is reported but not
required for now: GitHub's macOS runners keep cancelling jobs), a pack zip whose SHA-256 is not
the one in oss-client's `examples/README.md`, a shipped pack zip that is not its `packs/<name>/`
source, more packs than one `CAPS_ACK` holds (an oss-server without `pack_list`) or than
`TEST_ZONE_PACK_LIST_MAX` (one with it), the Hill or Bots pack from an oss-server without that
module, dropping live commits or files changed by hand). It
builds oss-server for Linux x86-64 in Docker (`rust:1-bookworm`; target kept in
`~/.cache/oss-linux/`), builds the browser page with oss-client's `web/build.sh` (wasm; needs
`rustup target add wasm32-unknown-unknown` and the `wasm-bindgen-cli` version in oss-client's
`Cargo.lock`; target kept in `~/.cache/oss-web/`) and refuses it unless its `build.json` names that
clean oss-client commit. When that `web/build.sh` builds Lua (it mentions `WASI_SDK_PATH`), the page
needs the WASI SDK 34: set `WASI_SDK_PATH`, or unpack it at `~/.local/wasi-sdk-34.0-arm64-macos`. The
deploy, dry run included, refuses a missing SDK or another version rather than build without Lua, and
`deploy.json` records `page_lua`. It offers ten packs: the examples Time Trial, Hill, Big Ship,
Lighting, Arena Clock, Chimes, Kill Streak and Zone Commands (`TEST_ZONE_PACKS`), and the real Voice Menu and Bots packs
(`foundation.voice-menu` and `foundation.bots`, oss-client `packs/`; `TEST_ZONE_CLIENT_PACKS`; the
example voice menu is not offered beside the real one). How many packs the zone may offer depends on
the oss-server: one whose extension module grants `pack_list` (extension-packet 0.8.0; the deploy
looks for the grant in `crates/oss-server/src/modules/extension.rs`) sends clients that offer it the
whole list in `PACK_LIST` frames after `CAPS_ACK`, so the deploy allows up to `TEST_ZONE_PACK_LIST_MAX`
packs (default 64) and prints how many frames they take. Older clients still get the list in
`CAPS_ACK`, which must fit one 480-byte datagram, so they get only the first packs that fit (required
first; the zone offers them all as `Optional`, in the order the deploy prints them): the deploy and the
dry run say how many and which. With an oss-server without `pack_list`, every client gets the cut list,
so the deploy, dry run included, refuses more packs than one `CAPS_ACK` holds: seven packs with ids
like these take 444 bytes and an eighth never fits (the server would quietly leave the last ones out). The first
install also sets `--ship-visual "Javelin 28 example.big-ship:1"` and `--name Wormhole`; later
deploys keep the zone's settings, passwords and data and only update the binary, page, gateway and
offered packs (`[Packs] Optional`). When the Voice Menu pack is offered, the zone's `voice` module is
switched on if missing (`voice` in `modules.conf`, and `foundation.voice-menu` added to a
`[VoiceMenu] Packs` the zone set without it); the module reads the phrase table from the pack.

**The shop, the hill, the bots and command discovery** (oss-server's `items`, `hill`, `bots` and
`cmdlist` modules) are switched on the same way, each only if the deployed oss-server bundles the module
(its `zone/conf/modules.conf`, shipped with the deploy) and, for the hill, the bots and command
discovery, their pack is offered (`foundation.hill`, `foundation.bots`, `example.zone-commands`). Only what is missing is
added; every other line stays:
- **items** (the shop: `?shop`, `?buy`, `?sell`, `?money`): `items` in `modules.conf`; an `[Items]`
  section that `#include`s `conf/items.conf`, oss-server's bundled sample catalogue (written only if the
  zone has none), unless the zone has its own `[Items]`; and `items` added to `AttachModules` in the
  public arenas' `arena.conf` (`arenas/(public)/` if the zone has one, else `arenas/(default)/`, which
  `scf` includes too). An arena that attaches `buy` (which also answers `?buy`) is refused.
- **hill**: `hill` in `modules.conf` and a `[Hill]` in `arenas/scf/arena.conf`: X 498, Y 388, Radius
  10 (tiles), the open pod in the middle of `scf.lvl`'s great hall, oss-server's own suggested spot
  (CaptureSecs 4, Target 120, PauseSecs 6). An scf arena with its own `[Hill]` is kept; one on another
  map is refused. Time Trial's bundled course is for `scf` too, so both showcase packs play there.
- **bots**: `bots` in `modules.conf` and `managebots` in `conf/groupdef.dir/smod` (smod and sysop add
  and remove bots); oss-client's `oss-bot`, built in Docker from the same oss-client commit as the page
  (target `~/.cache/oss-linux/client-target`), is installed as `/opt/oss-test-zone/bin/oss-bot`, where
  the module looks by default.
- **cmdlist** (command discovery, for Zone Commands): `cmdlist` in `modules.conf`, at the end, after
  `extension` and `cmdman` as the module asks; it has no settings. Offering Zone Commands from an
  oss-server without the module is refused.
- **skins** and **nameeffects** (ship skins and name effects, when `example.skins` / `foundation.name-fx`
  are offered; both are in the default `TEST_ZONE_PACKS`): `grants`, `shipvisual` and `skins`, and
  `nameeffects`, in `modules.conf` where missing (oss-server bundles them commented out, which is enough).
  Who gets what, with the modules' `Free` / `Staff` rules: everyone may wear the skins Ember and Glacier
  and the effects Flames, Sparkles and Smoke; staff (any group but `default`: mod, smod, sysop) may also
  wear the skin Gold and the effects Electric, Frost and Orbit, so all of them. `cmd_skin` and
  `cmd_nameeffect` go in `groupdef.dir/default`; `cmd_grant`, `cmd_revoke`, `cmd_grants` in `smod`. A
  `[Skins]` or `[NameEffects]` with a setting of the zone's own is kept; one with only comments gets the
  settings at its end. Offering either pack from an oss-server without the module is refused.
- **rewards** (money and experience for playing, paid into the shop's wallet), wherever `items` is
  turned on and the oss-server bundles `rewards`: `rewards` in `modules.conf` after `items`, attached in
  every arena as below, and a `[Rewards]` in `(default)` (which `scf` and the race arena include), in
  `(public)` if the zone has one, and in every arena.conf that includes no `(default)` (the module reads
  the amounts per arena, 0 where unset): kill 50 money and 5 exp, flag pickup 20 money, flag
  win 500 money and 50 exp, goal 100 money, goal team 25 money, and 10 money every 60 seconds online
  (`KillMoney`, `KillExp`, `FlagPickupMoney`, `FlagWinMoney`, `FlagWinExp`, `GoalMoney`, `GoalTeamMoney`,
  `OnlineMoney`, `OnlineInterval`; `MinPlayers` stays at the module's default). An arena.conf with a
  `[Rewards]` setting of its own is kept, and so is a capability line staff commented out (`; cmd_give`). The staff wallet commands (`?give`, `?giveexp`, `?setmoney`,
  `?showmoney`): `cmd_showmoney` and `privcmd_showmoney` for mod, the rest (and their `privcmd_` forms)
  for smod, only where missing. They also need the staff member in `staff.conf`'s `[(global)]`, which
  the deploy never writes. The **Shop pack** (`shop`, `example.shop`, in the default `TEST_ZONE_PACKS`)
  needs both modules: an oss-client without `examples/shop.zip`, or an oss-server without `items` and
  `rewards`, is refused.

They are checked on a copy in the preflight; the files they change and `oss-bot` are backed up, and a
rollback puts them back (and removes a catalogue the deploy added).

**The shop in every arena:** `items` and `rewards` are attached in `(default)` (which `scf` and the race
arena include), in `(public)` if the zone has one, and in every other arena.conf of the zone that sets its own
`AttachModules` (which hides `(default)`'s). An arena of the zone's own that attaches `buy` (points for
prizes, which also answers `?buy`) keeps it and gets no shop; `buy` in `(public)`, or `(default)` without
one, is refused as before. The shop's commands are arena commands and need `cmd_<name>`
in the player's group; without either, the zone ignores `?money` without a word. A zone prepared before
oss-server had the items module keeps a `groupdef.dir/default` without `cmd_shop`, `cmd_money` and the
rest, so the deploy adds those the bundled `groupdef.dir/default` has (`cmd_use` too, once oss-server has
it), only where missing. After the restart the deploy checks the installed config: every arena's
effective `AttachModules` has `items` and `rewards`, and `groupdef.dir/default` has the shop's commands
(`shop config: ...`, or `SHOP CONFIG INCOMPLETE` naming what is missing). On an open zone only, a probe
player, `DeployCheck`, also logs in with oss-bot and sends `?money` in the public arena and each installed
arena (`shop check (<arena>): ?money answered: ...`). Its account and empty wallet stay in the zone and are
reused by the next deploy; its password is in `deploy-check.pw` in the zone's folder, readable by root only.
On a zone with other logins (the central biller, a zone password) a new name can't log in, so the probe is
not run, and the output says so. A failure prints `SHOP CHECK FAILED` with the commands to look on the
server, and rolls nothing back.

**The wallets:** a new oss-server may migrate the persist database (`data/oss.db` in the zone, or
`[Persist] Database`), where `items` keeps money and experience, as it starts. So on a kept zone the
deploy stops the zone, copies the database (with any `-wal` and `-shm`) to the backup's `db/`, and only
then starts the new server; the output says where. A rollback stops the zone and puts it back.

**Arenas:** each `deploy/test-zone/arenas/<name>/` here, and each `<name>/` in the folder that
`TEST_ZONE_EXTRA_ARENAS` names (another folder of arenas, if one is wanted), is installed as the
zone's `arenas/<name>/`: its top-level files (`arena.conf`, its map) are copied in, other files
already there are kept, and subfolders (sources) and `*.md` files are not installed. The
deploy refuses an arena in both places, a name other than lower-case letters, digits, `-` and
`_`, an arena without `arena.conf`, an `arena.conf` whose `Map =` file is not beside it, local
changes in `deploy/test-zone/arenas`, and uncommitted changes in an extra folder that is in git.
The install backs up the arenas it replaces, says which files of which arena it replaces and
where the backup is, and a rollback puts them back. The dry run cannot see the server, so it says
the install will report this. Wormhole's `race`
arena (the Witch Doom race map by ZiGNoTZaG) is `deploy/test-zone/arenas/race/`.

**Open the zone (`--open`):** `deploy/deploy-test-zone.sh --by '<label>' --open` (dry run first)
makes it a zone anyone can join: no zone password; any new name logs in, and the password it first
uses becomes that name's password; names already in `passwd.conf` (staff) keep theirs; nothing
else in the zone changes. The installer runs oss-server's `deploy/test-zone/open-zone.sh` (the
server's `RegisterUnknown` setting), tries it on a copy first, and refuses while `staff.conf` names
someone with no password in `passwd.conf`: an open zone never registers a staff name, so they could
not log in. Give them one first: oss-server's `deploy/test-zone/passwd-hash.sh <name>` prints the
`passwd.conf` line (`?passwd` can't: it needs an authenticated player); or take the name out of
`staff.conf`. Avoid `?set_local_password` here: it stores the password the player logged in with,
which before opening is the zone password.
The zone also refuses empty passwords and names ending in a space. If the deploy that opens the
zone fails, the rollback puts the old logins back; other deploys never touch `passwd.conf`. Once open, the zone stays open on later deploys, and
the page's text says how to log in. Needs an oss-server with `open-zone.sh`.

**The central biller (`--central-biller`):** `deploy/deploy-test-zone.sh --by '<label>'
--central-biller` (dry run first) moves the zone's logins to the Foundation site's central biller, so
a site account's pilot name and password log in here, in the browser and in Continuum alike. It also
links the zone to the site (`wss://$SITE_HOST/link/v1`; `SITE_HOST` defaults to
subspacefoundation.com), so its sysop can type `?link <code>` from the site's My zones. In the zone:
`billing_ssc` in place of `auth_file` and `zonelink` in `modules.conf`; `[Billing]` `IP =
127.0.0.1`, `Port = 1855`, `Password` and `ServerName`, and `[ZoneLink]` `Site` and `Scopes` in
`global.conf`; `zonelink_link`, `zonelink_zone` and `cmd_unlink` for sysop; and `cmd_link` for every
player (`groupdef.dir/default`), so players can bind their name with `?link` (oss-server's
`docs/zone-link.md`). Every other line stays as it is.
The page follows: `config.json` gets `"logins": "site"` and links to the site's sign-up (`https://$SITE_HOST/sign-up/?return=https://<host>/play/`)
and forgotten-password page (`/sign-in/forgot/`); the sign-in window then says to make an account on the site or
fly as a guest, and its **Fly as a guest** button logs in as `guest` with no password (if the zone refuses it,
the page says guests aren't on yet). Caddy redirects the old sign-up paths on the zone's host, `/account/signup`
and `/sign-up/`, to the same sign-up link.
Before it changes anything, the installer refuses unless:

- the site service's central biller holds UDP 1855 on this server (`SITE_BILLER_LISTEN`);
- the zone's own biller password is in `/etc/oss-test-zone.env` (mode 600, as
  `WORMHOLE_BILLER_PASSWORD`, put there by foundation-ops `scripts/trust-zone-biller.sh`). It is
  never printed;
- **every `staff.conf` name is already a pilot name of a confirmed site account**, asked of the site
  service with `site-service names`. Whoever holds a name on the site *is* that player here, staff
  rights included, so add the staff names to the right site accounts first.

`passwd.conf` is left alone, so the zone's own logins come back if `modules.conf` and `global.conf`
are restored from a backup. A failed deploy does that by itself. Once on, it stays on for later
deploys. The page then tells players to log in with their Foundation account. Not with `--open`.

**Owned arenas and site features:** every deploy of a zone linked to the site (`--central-biller`, or
`zonelink` already in its `modules.conf`), with an oss-server that has the `arenaown` module, turns
on owned arenas ("Start an arena" on the Hub) and feature installs from the site (oss-server's
`docs/arenaown.md` and `docs/zone-link.md`), by the maintainer's policy of 2026-12-09. Only what is
missing is added; a key the zone already sets keeps its value, and the dry run shows each change:

- `arenaown` in `modules.conf`, right after `zonelink`;
- `features` (oss-server's features store, which installs the site's features) and `lua` (which
  runs the installed features' modules in their arenas) in `modules.conf`, `features` first. Without
  them every install from the Hub fails with "the features module is not loaded", and no Lua game
  mode can run. Each is added only if missing: both right after `arenaown` when the zone has
  neither, a missing `features` just before the zone's own `lua`, a missing `lua` just after its own
  `features`. `lua` needs no `[Lua]` settings: its defaults (`Directory = lua`,
  `StoreDirectory = data/lua`) are where the features store installs modules, and it makes `lua/`
  on the first install; a zone's own `[Lua]` lines are kept. None of oss-server's example Lua
  modules are copied in (as `--init-zone` would): their folders would take the official bundles'
  module names (`module_taken`). The step is refused, before any change, if this oss-server has no
  `features` module (found by its capability name, `features_unblock`, in `bin/oss-server`: the
  module is always built in but not in the bundled `modules.conf`) or no `lua` (the bundled
  `modules.conf`);
- `[ZoneLink] Scopes` gains `read`, `features` and `arenas` (any other scope is kept);
- `[Arenas]`: `Mode = auto`, `PerPlayer = 1`, `PerDay = 5`, `Templates = default`,
  `ArchiveAfterDays = 30`, `OwnerWrites = settings, map, files, pack, bots`, `OwnerSettings` (each
  ship's speeds, energy and starting bounty, every prize weight, `Door:DoorMode`, and each team's
  spawn for Team0 to Team3, `Spawn:TeamN-X` and `-Y` (0–1023) and `-Radius` (0–50), each with a
  min and max), `Sources = https://$SITE_HOST` (where owners' files are fetched from), and
  `OwnerControls = privacy, restart, messages` (the site's arena controls, zone-link 0.16.0; they
  take effect with an oss-server that has oss-server#246, and `InvitesMax`, `MessagesMax`,
  `MessageMinSecs` and `RestartsPerHour` stay at their defaults). A zone's own value of any of
  these is kept; a zone that already has an `OwnerSettings` line keeps it, and gains just the spawn
  entries it lacks;
- `[Features]`: `OwnerMay = listed` and `OwnerList = foundation.ctf, foundation.hold-base,
  foundation.escort, foundation.time-trial, foundation.duel, foundation.base-duel` (the site
  catalogue's features), and `Keys` (the Foundation key) if missing; a zone that already has an
  `OwnerList` keeps it, and gains whichever of `foundation.time-trial`, `foundation.duel` and
  `foundation.base-duel` it lacks;
- `zonelink_arenas` and `zonelink_features` for sysop;
- `groupdef.dir/arenaowner` (with `managebots`) and `arena-templates/default/` from the oss-server
  kit, if the zone lacks them;
- an `[arenaowner]` group in `groupdef.conf`, if the zone's has none: appended exactly as oss-server's
  `zone/conf/groupdef.conf` has it (with its comment), every other group kept, and the backup holding
  the file as it was. An `[arenaowner]` group the zone already has is left as it is. The dry run lists
  the addition; a zone with no `groupdef.conf`, or an oss-server with no such group to copy, is refused
  before anything changes.

**After a new biller password** (`trust-zone-biller.sh wormhole --rotate`): deploy with
`--central-biller` again right away. Only that step writes the password from the env file into
`global.conf`; a deploy without it keeps the old password there, and the zone stays shut out of the
biller (no logins) until a `--central-biller` deploy.

**The zone lists (`--unlisted` to opt out):** every deploy lists the zone on the public SubSpace
directory servers, so it shows in Continuum's zone list and other clients' (approved for Wormhole,
2026-12-09). In the zone: oss-server's `directory` module in `modules.conf` (the bundled
`; directory` line uncommented where it is); in `global.conf`'s `[Directory]`, `Server1`-`4` the
four directories the Dare site's zone list reads (`sscentral.trenchwars.org`,
`sscentral.sscuservers.net`, `directory.poid.be`, `subspace.gamespec.org`) unless the zone names a
server of its own, `Name` the zone's `--name`, and `Description` a plain line with the page's
address (`Name` and `Description` only where missing or still oss-server's placeholder). No
directory password is written: oss-server's default is used. The directories ping the zone on UDP
5401, which the zone already answers. `--unlisted` comments the `directory` line out, so the zone
drops off the lists within minutes (`[Directory]` is kept); the next deploy without it lists the
zone again.

**Players:** browser `https://<host>/play/` (desktop Chrome, Edge or Firefox); desktop clients
`<host>:5400`. On an open zone, players pick a name and a password and play. Otherwise everyone logs in
with the zone password: `journalctl -u oss-test-zone | grep password=` on the server (the install
prints which). The browser page is oss-client's own build: it loads the packs but not their scripts
and has no sound yet, so in the browser only packs without a script (Big Ship, Lighting) show.

**The page's look:** the game, its page script and its build are oss-client's (`web/build.sh`), but the
page is Wormhole's own: the animated Wormhole mark and name, a Foundation link home, the jump art, Enter,
the arena list with pilot counts, the pilots and the arena's public chat, and a quiet "SubSpace Foundation ·
Source · Licenses" footer. The deploy puts `deploy/test-zone/site/` (`index.html`, `wormhole.css`, `wormhole.mjs`,
`licenses.html` and `licenses.mjs`: the GPL source offer for the exact client commit from `build.json`, and the
graphics notice; `art/`: the mark, a copy of website `static/art/`, shared with the Hub) and the Foundation site's own `site/play.css`, `header.css`, `chat.css` and
`jump.webp` (so the two pages look the same) over oss-client's `index.html` and `play.css`; `play.mjs`,
`setup.mjs`, `transport.mjs`, `pkg/`, `build.json`, `LICENSE.txt` and `ASSETS.md` stay as built, so the GPL
source link and the build checks hold. The look stays in dare-zone: oss-client's `web/` stays neutral. The
look ships from the dare-zone checkout the script runs from (`TEST_ZONE_LOOK_DIR` overrides it), under the
same rule as oss-server and oss-client: clean, and the pushed tip of `main`. No local edit, feature branch or
old checkout reaches the public page, and a deploy whose dare-zone lacks the live look's commit is refused
(`--force-rollback` overrides). The deploy also refuses an oss-client whose `play.mjs` looks up an element
(`$("id")`) the look's `index.html` lacks, and `deploy.json` records `page_look` (the dare-zone commit). Enter opens a sign-in window (play.mjs's
form): the pilot name and password, into the arena picked in the list. The live panels read the zone's
`webstatus` module (oss-server) at `/play/api/`: `arenas` (`[{name, players}]`), `players?arena=`
(`[{name, ship, freq}]`) and `chat?arena=&after=` (`{lines: [{id, kind, name, text, at}], next}`; `id` a
number, `kind` optional; the main public arena is `arena=0`), every 5 seconds, one round at a time. Without
it they say "Not available", nothing else is shown (no made-up numbers), and the page asks again only once
a minute. With no `?arena=` in the URL the page starts at `config.json`'s `arena`, as `play.mjs` does. The deploy switches
webstatus on in the kept zone (once; `remote-install-test-zone.sh` adds `webstatus` to `conf/modules.conf` and
`[WebStatus] Listen = 127.0.0.1:5480`, `ChatBridge = 1` to `conf/global.conf` where missing, checked first on a
copy, backed up and restored on rollback) when the oss-server kit's Caddyfile serves `/play/api/`; a zone
whose `[WebStatus] Listen` is anything else (above all not loopback) is refused. **Chat** joins the
picked arena's chat from the page through webstatus's `api/chat/ws` (the zone's own chat protocol: the same
name and password as in the game, checked by the zone; the zone needs `[WebStatus] ChatBridge = 1`). While
joined the chat comes live from it; on leaving the page reads `api/chat` again. Without the bridge, Chat
says "Talking from the page isn't available here."
`https://<host>/` redirects to `/play/` (the Caddy block). `node --test tests/js/wormhole-page.test.js`
covers the panels' helpers and the ids.

**Rollback:** a failed install rolls itself back (previous binary, page, gateway, units, Caddyfile;
on a first install it removes both units and the block and keeps only `/var/lib/oss-test-zone`). By
hand: the newest `/root/backup-test-zone-*` holds what an install replaced, and the install prints
the restore commands; or deploy an older commit with `--force-rollback` (only when the product owner
says so). To remove it: `systemctl disable --now oss-test-zone-gateway oss-test-zone`, delete the two
units and the marked Caddy block, reload Caddy; keep `/var/lib/oss-test-zone` until it is surely
unneeded.

**Certificates:** the gateway reads Caddy's certificate for the host when it starts; restart
`oss-test-zone-gateway` after Caddy renews it (about every 60 days), as with the Dare gateway.

Tests: `deploy/test-test-zone.sh`.

## Shipping the in-game tutorial

The tutorial spans the zone (plugin and `arenas/#training`), the static site (`tutorial.js`,
`tutorial.css`, `tutorial-vex.svg`, `fly.html`) and the browser client (its `?tutorialclient`
hints). Ship **the zone first, or together with the client and site**: a client or page that
arrives before the zone sends `?tutorialclient` to a zone that doesn't know it, and the page's
mentor box waits for hints that never come. `site/fly.html` bumps the `start.mjs?v=` cache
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

## Zone settings: the arena settings assistant

The assistant turns an owner's plain words into setting changes (dare-zone#131; the in-game bot is
dare-zone#132). It is **off until a key is placed** on the server, by hand, in
`conf/assistant-secrets.conf` (never in the repo, never copied by a script, never printed):

```ini
[Assistant]
ApiKey = <the provider key>
Model = <a small model; default gpt-4.1-mini>
```

The zone logs only whether the assistant is on and which model. Every call is written to
`data/assistant-ledger.jsonl` **before** it is made, and the caps below are counted from that file,
so a restart does not reset them. Caps are `[Assistant]` keys of the zone's global config, read on
each request (no restart). The defaults were delegated by the product owner and can be changed:

| Setting | Default | Meaning |
| --- | --- | --- |
| `DailyCapUsd` | 2 | Zone-wide spend per UTC day. 0 turns the assistant off. |
| `MonthlyCapUsd` | 20 | Zone-wide spend per UTC month. 0 turns it off. |
| `PerOwnerPerHour` | 20 | Requests per owner in the last hour. |
| `PerOwnerPerDay` | 60 | Requests per owner per UTC day. |
| `InFlightPerOwner` | 1 | Requests one owner may have waiting at once. |
| `InFlightZone` | 2 | Requests the zone may have waiting at once. |
| `InputUsdPerMTok`, `OutputUsdPerMTok` | the model's | The model's price per million tokens, for the ledger. Known for gpt-4.1-mini (0.40, 1.60), gpt-4.1-nano and gpt-4o-mini; for any other `Model` set both, or the assistant stays off. A retry after a timeout counts as a second call. |
| `MaxOutputTokens` | 500 | The longest answer (64 to 2000). |

**The Assistant bot.** In each owned arena (or draft) with the assistant on, a spectator named
`Assistant` sits in the player list while real pilots are there. It is a server-side fake player: no
process, no login, never in a ship, and left out of population, idle and activity counts. Owners
private-message it in plain words (`:Assistant:make bombs bounce twice`); it answers by private message
with the before and after, and `yes`, `no`, `undo`, `more`, `log` and `help` work as the whole message.
`?ai <text>` does the same. Applied changes and undos are public in `?arenalog`; the request text goes
only to the zone log. Undo keeps the arena's last 10 change sets in `arenas/<name>/assistant.json`. The assistant never changes a setting that has no value in the arena yet (it says how to set it once with `?arenaset`): putting it back would mean removing the key, which the vendored config manager can't do, so undo could not be exact.
More `[Assistant]` keys of the global config:

| Setting | Default | Meaning |
| --- | --- | --- |
| `BotName` | Assistant | The bot's name, reserved: nobody can sign up, log in or be a guest under it. If an account already holds it, no bot is made (`?ai` still works). Read at zone start. |
| `ShowBot` | 1 | 0: no bot in the arenas, only `?ai`. |
| `ShortcutCommand` | 1 | 0: `?ai` is off. |
| `CoModsMayAsk` | 0 | 1: co-mods may ask too, as well as the owner and staff with settings rights. |

An arena's own `[Assistant] Enabled = 0` (in its arena.conf, set by staff) turns it off in that arena.
