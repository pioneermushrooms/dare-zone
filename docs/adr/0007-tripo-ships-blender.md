# 7. Tripo (3D) ships: Blender on the server, the ship kit vendored, spending capped

Status: accepted (2026-12-09, product owner)

## Context
The shipyard draws ships with PixelLab. The product owner wants Tripo (text-to-3D) as a second option
for testing. Tripo returns a 3D model (GLB), not a sprite, so something has to render the model into
the ship sheet (360x144, 40 frames of 36 px). Open SubSpace's ship kit (oss-client `tools/ship-kit`)
already has a Tripo provider and a Blender renderer. Each new model is a paid call, about $0.10-0.20.

## Decision
- **Rendering:** the ship service renders on the server with headless Blender (CPU Cycles, no GPU).
  - `deploy/deploy-ships.sh --with-blender` installs a pinned official Linux build, checked against
    its SHA-256, into `/opt/blender`.
  - Each render runs as a subprocess: at `nice 10`, one at a time, with a time limit, and with no API
    key in its environment.
  - A renderer written in Python (no install) was turned down: it would be new code that looks worse
    and drifts from the kit.
- **Reusing the kit:** its provider and renderer files are vendored unchanged in
  `ships/vendor/ship_kit` at a pinned commit, and a test checks their hashes. Changes go to oss-client
  first. The dare-specific parts are in `ships/tripo_ship.py`.
- **Who can use it:** while this is a test, only accounts listed in the zone's `conf/dare-tripo.conf`
  (`[Tripo] Accounts`) see the option.
- **Spending:**
  - each listed account may start 3 models an hour, and these also count against the prompt limit
    per IP;
  - the service makes one model at a time, at most `TRIPO_DAILY_CAP` (default 20) a UTC day;
  - each call is recorded in a ledger before it is made, so a crash can't make an uncounted call. If
    the ledger can't be read or written, no call is made.
  - A failed download or render is retried from the same task or model for free, never with a new
    paid call.
- **The key:** `TRIPO_API_KEY` lives only in the server's `/etc/dare-ships.env`, set by the product
  owner with `--set-tripo-key`.

## Consequences
- The server holds a Blender install of about 350 MB. A render takes about 1-2 minutes of CPU at low
  priority.
- A ship takes 2-4 minutes. The zone's 450 s request time is enough: the service answers "still being
  made" before then, and the page asks again with the job's token (free).
- Opening Tripo to every signed-in pilot later means changing the allowlist check (and probably the
  caps), not the design.
