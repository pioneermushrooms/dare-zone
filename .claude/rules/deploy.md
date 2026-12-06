---
paths:
  - "deploy/**"
  - "site/**"
---
# Deploy and site rules

- Production changes only through the guarded scripts in `deploy/` (see `deploy/README.md`), run from the
  deploy checkouts at the pushed tip of `main`, with `--by '<session name>'`, and only after the product
  owner says to deploy. Never copy files to the server; never `--force-rollback` unless told to.
- `deploy/live-guard.sh` and its tests (`deploy/test-live-guard.sh`) protect against rolling back live work:
  change them only with tests, and never to make a deploy pass.
- `deploy/install-public-site.sh` installs a fixed `files=( … )` list: a new `site/` file not listed there
  404s live while the publish reports ok (`tools/check-site.sh` catches it).
- Don't name a site file `arenas.js`: the zone already serves an unrelated `/arenas.js`. A preview proxy for
  `/arena` must match `/arena/`, not the prefix.
- Bump `start.mjs?v=` in `site/fly.html` (the Foundation zone's play page; hidden, `/` points at Wormhole) with each client release so browsers fetch the new client.
- The zone's bot program (`oss-bot`) ships only with a zone deploy that bundles a Linux build
  (`OSS_BOT_LINUX=<path> deploy/deploy.sh`); a client deploy alone leaves the old bot running. Build it in
  Docker (`rust:1-bookworm`, linux/amd64) with oss-core mounted as the sibling `../oss-core`.
- No secrets, keys or private host details in this repo; server-side secrets are set on the server.
