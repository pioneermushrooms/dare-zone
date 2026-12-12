#!/bin/bash
# Deploys the Open SubSpace template test zone ("Wormhole") and its browser page to the Foundation
# server, beside the Dare zone, at https://<host>/play/. Run from your Mac. See deploy/README.md,
# "The Open SubSpace test zone".
#
#   deploy/deploy-test-zone.sh --by '<session or branch label>' [--dry-run] [--first-deploy]
#       [--host <name>] [--name <zone name>] [--ship-visual "<spec>"]... [--no-ship-visual]
#       [--server <oss-server checkout>] [--client <oss-client checkout>] [--open] [--central-biller]
#       [--unlisted] [--force-rollback]
#
#   --by              who deploys; published in /play/DEPLOYED.json on --host (required)
#   --dry-run         runs the local checks and prints exactly what the deploy would build, ship and
#                     install; builds nothing, downloads nothing, does not contact the server
#   --first-deploy    there is no live record yet: allowed only when the server has none
#   --host            the test zone's own host name (default wormhole.subspacefoundation.com); its DNS
#                     record must point at the server, DNS only (not proxied)
#   --name            the zone's name (default Wormhole; first install only)
#   --ship-visual     prepare-zone.sh's --ship-visual (default "Javelin 28 example.big-ship:1"; first
#                     install only); --no-ship-visual for none
#   --server DIR      oss-server checkout at the pushed tip of origin/main, with its oss-core beside
#                     it at oss-core.rev (default $OSS_SERVER_DIR or ~/open-subspace/deploy/oss-server)
#   --client DIR      oss-client checkout at the pushed tip of origin/main: the browser page (built
#                     with its web/build.sh), the example packs and the shipped packs (packs/), with an oss-core beside it at the
#                     same pin as oss-server's (default $OSS_CLIENT_DIR or ~/open-subspace/deploy/oss-client)
#   --open            open the zone: no zone password; any new name logs in and keeps the password it
#                     first uses; listed names (staff) keep theirs; no data is lost (oss-server's
#                     deploy/test-zone/open-zone.sh, run by the installer). It stays open on later
#                     deploys, and the page then says how to log in. Refused while staff.conf names
#                     someone with no password in passwd.conf.
#   --central-biller  logins through the Foundation site's central biller, and the zone linked to the site
#                     (SITE_HOST, default subspacefoundation.com): billing_ssc in place of auth_file, zonelink,
#                     [Billing] and [ZoneLink] (remote-install-test-zone.sh says what exactly). The site service's
#                     biller must be on, the zone's biller password in place (foundation-ops trust-zone-biller.sh),
#                     and every staff.conf name a confirmed site account's pilot name; the installer refuses otherwise.
#                     It stays on for later deploys. Not with --open.
#   --unlisted        take the zone off the public zone lists (its `directory` module commented out). Without it the
#                     zone is listed on the SubSpace directory servers, as --name, with a plain description and the
#                     page's address (remote-install-test-zone.sh --directory on says what exactly)
#   --force-rollback  deploy even if the live test zone has commits this one lacks (lists them first)
#
#   TEST_ZONE_LOOK_DIR  the dare-zone checkout the page's look comes from (default: the one this script is in);
#                    it must be clean and the pushed tip of main, like oss-server and oss-client
#
#   TEST_ZONE_PACKS  the example packs offered (folders of oss-client examples/; default
#                    "time-trial hill big-ship lighting arena-clock chimes kill-streak zone-commands skins name-fx shop";
#                    thirteen packs with the shipped ones, so older clients get the first that fit one CAPS_ACK, reported.
#                    shop is example.shop, the shop window for the items module: an oss-client without examples/shop.zip
#                    is refused, and so is an oss-server without the items and rewards modules)
#   TEST_ZONE_CLIENT_PACKS  the packs oss-client ships, offered too (zips in oss-client packs/; default
#                    "voice-menu bots": the real Voice Menu pack foundation.voice-menu, and the Bots pack
#                    foundation.bots; the example voice-menu is not offered beside the real one, so
#                    players don't get two voice menus)
#                    With an oss-server that grants pack_list, up to TEST_ZONE_PACK_LIST_MAX packs (default 64;
#                    older clients get the first that fit one CAPS_ACK, reported); with an older oss-server, all
#                    the packs offered must fit one CAPS_ACK datagram (about 7 packs; checked)
#   TEST_ZONE_EXTRA_ARENAS  another folder of arenas (default: none), installed
#                    beside the ones in deploy/test-zone/arenas/ (see the README there). Each <name>/ in
#                    either is an arena: its top-level files (arena.conf, its map; not *.md) go to the
#                    zone's arenas/<name>/; subfolders are not installed. An arena the zone already has
#                    is replaced file by file, and the install says which files and where it backed them up. An arena in both, a name that is not
#                    lower-case letters, digits, - and _, no arena.conf, or an arena.conf whose Map is
#                    not beside it is refused, and so are uncommitted changes when the folder is in git.
#   DEPLOY_HOST      ssh target (default root@5.161.238.245)
#
# Refuses: a checkout that is not clean and the pushed tip of main (oss-server, oss-client, and the dare-zone
# the look comes from); an oss-core that is not the pinned
# commit, or oss-server and oss-client pinning different ones; a commit whose CI did not pass
# (oss-server and oss-client: test on Linux and Windows, docs, deny; oss-client also wasm; macOS is reported but not required while GitHub's macOS runners keep cancelling jobs);
# a pack zip whose SHA-256 is not the one oss-client's examples/README.md lists; a shipped pack (packs/<p>.zip)
# that is not its source packs/<p>/ (manifest.toml the same, every file the hash its [files] lists, nothing else);
# the example voice-menu and the shipped one offered together; with an oss-server without pack_list, more packs than
# one CAPS_ACK datagram holds (the server would quietly leave the last ones out), and with one, more than
# TEST_ZONE_PACK_LIST_MAX packs or a pack id too long for a PACK_LIST frame; foundation.hill or foundation.bots offered by an oss-server without
# that module; example.skins or foundation.name-fx offered by an oss-server without the skins or nameeffects module (or grants);
# shop offered from an oss-client without examples/shop.zip, or example.shop by an oss-server without items and rewards; a deploy that drops
# live commits (server, client or look) or overwrites files changed by hand; a page whose build.json does not
# name the clean client commit; a deploy while another one runs (the same server lock as the Dare deploys).
# Builds oss-server for Linux x86-64 in Docker (rust:1-bookworm), and with foundation.bots offered also oss-client's
# oss-bot (the program the bots module starts, installed beside oss-server), and the browser page with oss-client's
# web/build.sh (wasm; needs Rust's wasm32-unknown-unknown target and the wasm-bindgen-cli version in
# oss-client's Cargo.lock; a web/build.sh that builds Lua, i.e. mentions WASI_SDK_PATH, also needs the
# WASI SDK 34: WASI_SDK_PATH, or ~/.local/wasi-sdk-34.0-arm64-macos if it exists; deploy.json records
# page_lua), takes the kit (oss-server deploy/test-zone) and the bundled zone files the installer may add to the zone
# (oss-server zone/conf/items.conf, the sample shop catalogue, and zone/conf/modules.conf, which says which modules
# this oss-server has), copies all of it to /root/test-zone-deploy-<utc ts>/ and runs
# deploy/remote-install-test-zone.sh there, which installs it beside the Dare zone without touching it,
# health-checks it and rolls back by itself on failure (see that script). Then writes the live record.
# Rollback by hand: the newest /root/backup-test-zone-* on the server holds what the install replaced
# (remote-install-test-zone.sh prints the restore commands); or deploy an older commit with
# --force-rollback.
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
# shellcheck source=deploy/live-guard.sh
. "$HERE/live-guard.sh"

SERVER=${OSS_SERVER_DIR:-$HOME/open-subspace/deploy/oss-server}
CLIENT=${OSS_CLIENT_DIR:-$HOME/open-subspace/deploy/oss-client}
TZ_HOST=wormhole.subspacefoundation.com
TZ_NAME=Wormhole
# the page's line about the zone (the kit's config.json has the template's; an open zone says how to log in instead)
TZ_BLURB="Wormhole runs SubSpace Foundation Server."
VISUALS=("Javelin 28 example.big-ship:1"); visuals_given=0
DRY=0 FIRST=0 OPEN=0 CB=0 LISTED=1
SITE_HOST=${SITE_HOST:-subspacefoundation.com}
PACKS=${TEST_ZONE_PACKS:-time-trial hill big-ship lighting arena-clock chimes kill-streak zone-commands skins name-fx shop}
CLIENT_PACKS=${TEST_ZONE_CLIENT_PACKS-voice-menu bots}
# CAPS_ACK (oss-core crates/oss-proto/src/ext.rs) lists every pack the zone offers, and the server sends it before
# any larger datagram is granted, so it must fit DEFAULT_FRAME_LIMIT (480 bytes, the 8-byte header included). Its
# size: 8 header + 1 ext_protocol + 17 for the most capabilities oss-server grants (cap_count, positions_ext 2,
# ship_visual 2, compress 3, max_datagram 4, position_rate 3, commands 2) + 1 pack_count, then per pack 1 + the
# pack id + 6 version + 32 SHA-256 + 1 required + 2 pack_idx. Seven packs with ids of 15-21 letters come to 444;
# an eighth never fits. Over the limit, the server drops packs from the end of the list without saying so to players.
# That limit is for an oss-server without pack_list; with it, the deploy allows up to PACK_LIST_MAX packs.
CAPS_ACK_LIMIT=480 CAPS_ACK_FIXED=27 CAPS_ACK_PER_PACK=42
PACK_LIST_EMPTY=11 PACK_LIST_MAX=${TEST_ZONE_PACK_LIST_MAX:-64}
PACK_LIST_SRC=crates/oss-server/src/modules/extension.rs PACK_LIST_GRANT='grant_pack_list = caps.caps.pack_list'
EXTRA_ARENAS=${TEST_ZONE_EXTRA_ARENAS:-}
PLAY_DIR=${TEST_ZONE_PLAY_DIR:-/var/www/oss-test-zone/play}
RECORD=$PLAY_DIR/DEPLOYED.json
CHECKS=("test (ubuntu-latest)" "test (windows-latest)" docs deny)
# Reported, not required: GitHub's macOS runners keep cancelling jobs, so macOS CI is non-blocking for
# now (product owner, 2026-12-03). The zone runs on Linux. Move it back into CHECKS once they are stable.
ADVISORY=("test (macos-latest)")
# oss-client also needs its browser build checked: the page is built from it
CLIENT_CHECKS=("${CHECKS[@]}" wasm)
BUILD_CMD=${TEST_ZONE_BUILD_CMD:-}   # test seam: replaces the Docker build; gets <server> <core> <out binary>
BOT_BUILD_CMD=${TEST_ZONE_BOT_BUILD_CMD:-}   # test seam: replaces the oss-bot Docker build; gets <client> <core> <out binary>
BOTS_PACK=foundation.bots
CMDLIST_PACK=example.zone-commands   # needs oss-server's cmdlist module (command discovery)
SKINS_PACK=example.skins NAMEFX_PACK=foundation.name-fx   # need the skins / nameeffects modules, and grants
SHOP_PACK=example.shop   # the shop window: needs the items module, and goes live with rewards (money to spend)
WEB_TARGET=${TEST_ZONE_WEB_TARGET:-$HOME/.cache/oss-web/target}   # cargo target of the page's wasm build
WASI_DEFAULT=$HOME/.local/wasi-sdk-34.0-arm64-macos   # the WASI SDK used when WASI_SDK_PATH is unset
WASI_VERSION=34   # the major version oss-client's web/build.sh asks for
PAGE_FILES=(index.html play.mjs transport.mjs pkg/oss_client.js pkg/oss_client_bg.wasm build.json)
# Wormhole's look: the Foundation front page for Wormhole, over oss-client's page. <source in dare-zone>:<name in the
# page>. The page's own files (deploy/test-zone/site) and the Foundation site's stylesheets, art and loading screen
# (site/, so the two pages look and load the same) replace oss-client's index.html and play.css and add the rest; play.mjs, setup.mjs,
# transport.mjs, pkg/, build.json, LICENSE.txt and ASSETS.md stay oss-client's.
LOOK=$(cd "${TEST_ZONE_LOOK_DIR:-$HERE/..}" && pwd)
SHELL_DIR=$LOOK/deploy/test-zone/site
SHELL_FILES=(deploy/test-zone/site/index.html:index.html deploy/test-zone/site/wormhole.css:wormhole.css
  deploy/test-zone/site/wormhole.mjs:wormhole.mjs deploy/test-zone/site/licenses.html:licenses.html
  deploy/test-zone/site/licenses.mjs:licenses.mjs deploy/test-zone/site/art/wormhole.css:art/wormhole.css
  deploy/test-zone/site/art/wormhole.png:art/wormhole.png deploy/test-zone/site/art/wormhole-still.png:art/wormhole-still.png
  site/play.css:play.css site/header.css:header.css site/chat.css:chat.css site/jump.webp:jump.webp
  site/loading.js:loading.js)
GUARD_BRANCHES=main
usage() { sed -n '6,8p' "$0" >&2; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --by) [ $# -ge 2 ] || usage; GUARD_BY=$2; shift 2 ;;
    --dry-run) DRY=1; shift ;;
    --first-deploy) FIRST=1; shift ;;
    --open) OPEN=1; shift ;;
    --central-biller) CB=1; shift ;;
    --unlisted) LISTED=0; shift ;;
    --host) [ $# -ge 2 ] || usage; TZ_HOST=$2; shift 2 ;;
    --name) [ $# -ge 2 ] || usage; TZ_NAME=$2; shift 2 ;;
    --ship-visual) [ $# -ge 2 ] || usage; [ "$visuals_given" = 1 ] || VISUALS=(); visuals_given=1; VISUALS+=("$2"); shift 2 ;;
    --no-ship-visual) VISUALS=(); visuals_given=1; shift ;;
    --server) [ $# -ge 2 ] || usage; SERVER=$2; shift 2 ;;
    --client) [ $# -ge 2 ] || usage; CLIENT=$2; shift 2 ;;
    --force-rollback) GUARD_FORCE_ROLLBACK=1; shift ;;
    *) echo "unknown option $1" >&2; usage ;;
  esac
done

STAGE=$(mktemp -d)
trap 'rm -rf "$STAGE"' EXIT
mkdir -p "$STAGE/packs" "$STAGE/bin" "$STAGE/deploy" "$STAGE/arenas"

# A dry run reports every refusal and goes on, so one run shows all that stands in the way.
REFUSALS=0
if [ "$DRY" = 1 ]; then
  guard_die() { echo "WOULD REFUSE: $*" >&2; REFUSALS=$((REFUSALS + 1)); return 0; }
fi
# check_ci: guard_check_ci, whose "CI passed" line is left out when a dry run noted a refusal
check_ci() {
  local before=$REFUSALS
  guard_check_ci "$@" > "$STAGE/ci.out"
  if [ "$REFUSALS" = "$before" ]; then cat "$STAGE/ci.out"; fi
}
# advisory_ci: each ADVISORY check's state on $GUARD_COMMIT, printed; it never refuses
advisory_ci() {
  local name out
  for name in ${ADVISORY[@]+"${ADVISORY[@]}"}; do
    out=$( guard_die() { echo "note (not required): ${*%%;*}"; }; guard_check_ci "$name" )
    if grep -q '^note' <<<"$out"; then grep '^note' <<<"$out"; else echo "note (not required): '$name' passed"; fi
  done
}
guard_need_by
[[ $TZ_HOST =~ ^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$ ]] || guard_die "--host '$TZ_HOST' is not a plain host name"
[[ $PACK_LIST_MAX =~ ^[1-9][0-9]{0,3}$ ]] || { guard_die "TEST_ZONE_PACK_LIST_MAX='$PACK_LIST_MAX' is not a number from 1 to 9999"; PACK_LIST_MAX=64; }
case $TZ_NAME in *[\;\[\]\\]* | '') guard_die "--name: not empty, and no ; [ ] or \\" ;; esac
[ -f "$SERVER/deploy/test-zone/prepare-zone.sh" ] || { echo "DEPLOY REFUSED: $SERVER is not an oss-server checkout with deploy/test-zone" >&2; exit 1; }
[ -d "$CLIENT/examples" ] && [ -f "$CLIENT/web/build.sh" ] || { echo "DEPLOY REFUSED: $CLIENT is not an oss-client checkout with examples/ and web/build.sh" >&2; exit 1; }
SERVER=$(cd "$SERVER" && pwd); CLIENT=$(cd "$CLIENT" && pwd)
CORE=$(cd "$SERVER/.." && pwd)/oss-core
sha256() { if command -v sha256sum >/dev/null; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi; }


# the page's look ships from dare-zone: the same rule as oss-server and oss-client (clean, the pushed tip of main), so
# no local edit, feature branch or old checkout reaches the public page
echo "== checks: dare-zone: the page's look ($LOOK)"
guard_check_tree "$LOOK" origin "${SHELL_FILES[@]%%:*}"
SHELL_COMMIT=$GUARD_COMMIT

echo "== checks: oss-client: the page and the packs ($CLIENT)"
guard_check_tree "$CLIENT" origin examples packs web crates assets Cargo.toml Cargo.lock
check_ci "${CLIENT_CHECKS[@]}"
advisory_ci
PACKS_COMMIT=$GUARD_COMMIT PACKS_URL=$GUARD_REPO_URL PACKS_CI=$GUARD_CI
CLIENT_CORE=$(cd "$CLIENT/.." && pwd)/oss-core
# the page's build tools: the wasm target and the wasm-bindgen-cli version oss-client's Cargo.lock names
want_bindgen=$(awk '/^name = "wasm-bindgen"$/ { getline; gsub(/version = |"/, ""); print; exit }' "$CLIENT/Cargo.lock")
have_bindgen=$(wasm-bindgen --version 2>/dev/null | awk '{ print $2 }' || true)
[ -n "$want_bindgen" ] && [ "$have_bindgen" = "$want_bindgen" ] ||
  guard_die "the page needs wasm-bindgen-cli ${want_bindgen:-?} (have ${have_bindgen:-none}): cargo install wasm-bindgen-cli --version ${want_bindgen:-?}"
rustup target list --installed 2>/dev/null | grep -qx wasm32-unknown-unknown ||
  guard_die "the page needs Rust's wasm32-unknown-unknown target: rustup target add wasm32-unknown-unknown"
# Lua in the page: a web/build.sh that mentions WASI_SDK_PATH builds it, and needs the WASI SDK. Never
# --no-scripts: a page without Lua is not deployed in place of one with it.
PAGE_LUA=false wasi_note=""
if git -C "$CLIENT" show "$PACKS_COMMIT:web/build.sh" 2>/dev/null | grep -q WASI_SDK_PATH; then
  PAGE_LUA=true
  if [ -z "${WASI_SDK_PATH:-}" ] && [ -d "$WASI_DEFAULT" ]; then WASI_SDK_PATH=$WASI_DEFAULT; fi
  if [ -z "${WASI_SDK_PATH:-}" ]; then
    guard_die "the page builds Lua, which needs the WASI SDK $WASI_VERSION: set WASI_SDK_PATH to it (or unpack it at $WASI_DEFAULT); the deploy never builds the page without Lua"
  elif [ ! -d "$WASI_SDK_PATH" ] || [ ! -x "$WASI_SDK_PATH/bin/clang++" ]; then
    guard_die "WASI_SDK_PATH=$WASI_SDK_PATH is not an unpacked WASI SDK (no bin/clang++); the page builds Lua and needs the WASI SDK $WASI_VERSION"
  else
    WASI_SDK_PATH=$(cd "$WASI_SDK_PATH" && pwd)
    wasi_have=$(head -1 "$WASI_SDK_PATH/VERSION" 2>/dev/null | tr -d '[:space:]' || true)
    if [ "${wasi_have%%.*}" != "$WASI_VERSION" ]; then
      guard_die "the page builds Lua with the WASI SDK $WASI_VERSION, but $WASI_SDK_PATH is version ${wasi_have:-unknown (no VERSION file)}: point WASI_SDK_PATH at a WASI SDK $WASI_VERSION"
    else
      export WASI_SDK_PATH
      echo "page: with Lua, WASI SDK $wasi_have at $WASI_SDK_PATH"
      wasi_note=" with Lua (WASI_SDK_PATH=$WASI_SDK_PATH, version $wasi_have)"
    fi
  fi
else
  echo "page: without Lua (this oss-client's web/build.sh does not build it)"
fi
offered=()
for p in $PACKS; do
  zip=$CLIENT/examples/$p.zip
  if [ "$p" = shop ] && [ ! -f "$zip" ]; then
    guard_die "no examples/shop.zip in $CLIENT: this oss-client has no Shop pack ($SHOP_PACK) yet. Deploy an oss-client that has it, or leave shop out of TEST_ZONE_PACKS"; continue
  fi
  [ -f "$zip" ] || { guard_die "no examples/$p.zip in $CLIENT"; continue; }
  want=$(sed -n "s#^| \[[^]]*\]($p) | \`[a-z0-9.-]*\` | [0-9.]* | \`\([0-9a-f]\{64\}\)\` |\$#\1#p" "$CLIENT/examples/README.md")
  have=$(sha256 "$zip")
  [ -n "$want" ] && [ "$want" = "$have" ] || { guard_die "examples/$p.zip is $have, but examples/README.md lists ${want:-no hash} for it"; continue; }
  cp "$zip" "$STAGE/packs/"
  offered+=("$p")
  echo "pack $p: $have"
done
# shipped packs: oss-client packs/<p>.zip must be its source packs/<p>/ (oss-client's CI checks the same by
# repacking); here: the zip's manifest.toml is packs/<p>/manifest.toml, and every other file in the zip is one
# its [files] lists, with that SHA-256, as is the same file in packs/<p>/
for p in $CLIENT_PACKS; do
  case " $PACKS " in *" $p "*) guard_die "$p is offered both as an example (TEST_ZONE_PACKS) and as a shipped pack (TEST_ZONE_CLIENT_PACKS): offer one"; continue ;; esac
  zip=$CLIENT/packs/$p.zip
  [ -f "$zip" ] && [ -f "$CLIENT/packs/$p/manifest.toml" ] || { guard_die "no packs/$p.zip and packs/$p/manifest.toml in $CLIENT"; continue; }
  said=$(python3 - "$zip" "$CLIENT/packs/$p" <<'PY'
import hashlib, os, re, sys, zipfile
zpath, src = sys.argv[1], sys.argv[2]
def sha(b): return hashlib.sha256(b).hexdigest()
def fail(msg):
    print(msg); sys.exit(1)
with zipfile.ZipFile(zpath) as z:
    names = [n for n in z.namelist() if not n.endswith("/")]
    if "manifest.toml" not in names:
        fail("the zip has no manifest.toml")
    man = z.read("manifest.toml")
    with open(os.path.join(src, "manifest.toml"), "rb") as f:
        if f.read() != man:
            fail("the zip's manifest.toml is not the source's packs/<p>/manifest.toml")
    text = man.decode("utf-8")
    pid = re.search(r'^pack_id = "([a-z0-9.-]+)"$', text, re.M)
    ver = re.search(r'^version = "([0-9]+\.[0-9]+\.[0-9]+)"$', text, re.M)
    if not pid or not ver:
        fail("the manifest has no pack_id or version")
    files = {}
    sec = None
    for line in text.splitlines():
        t = line.strip()
        if t.startswith("["):
            sec = t
            continue
        m = re.match(r'^"([^"]+)" = "([0-9a-f]{64})"$', t)
        if sec == "[files]" and m:
            files[m.group(1)] = m.group(2)
    if not files:
        fail("the manifest's [files] is empty")
    extra = sorted(set(names) - set(files) - {"manifest.toml"})
    if extra:
        fail("the zip holds files its manifest does not list: " + ", ".join(extra[:5]))
    for name, want in files.items():
        if name not in names:
            fail(f"the manifest lists {name}, which the zip lacks")
        if sha(z.read(name)) != want:
            fail(f"{name} in the zip is not the SHA-256 its manifest lists")
        try:
            with open(os.path.join(src, name), "rb") as f:
                if sha(f.read()) != want:
                    fail(f"packs/<p>/{name} is not the SHA-256 the manifest lists")
        except FileNotFoundError:
            fail(f"packs/<p>/{name} is missing")
print(f"{pid.group(1)} {ver.group(1)}, {len(files)} files")
PY
  ) || { guard_die "packs/$p.zip in $CLIENT is not its source packs/$p/: $said"; continue; }
  cp "$zip" "$STAGE/packs/$p.zip"
  offered+=("$p")
  echo "pack $p (oss-client packs/): $(sha256 "$zip"), $said"
done
# the pack ids offered (from the staged manifests): what CAPS_ACK lists, and which server sides the zone needs
staged_ids=()
for zip in "$STAGE/packs/"*.zip; do
  [ -f "$zip" ] || continue
  id=$(unzip -p "$zip" manifest.toml 2>/dev/null | sed -n 's/^pack_id = "\([a-z0-9._-]*\)"$/\1/p' || true)
  [ -n "$id" ] && staged_ids+=("$id")
done
# an oss-server with pack_list (extension-packet 0.8.0; oss-server's extension module grants it to every client
# that offers it) sends the whole list in PACK_LIST frames after a CAPS_ACK that lists none, so the 480 bytes only
# bound what an older client gets: the first packs that fit, required first (the zone offers them all as
# Optional, in the order staged here, which is the order [Packs] Optional lists them)
PACK_LIST=0
if git -C "$SERVER" show "HEAD:$PACK_LIST_SRC" 2>/dev/null | grep -qF "$PACK_LIST_GRANT"; then PACK_LIST=1; fi
caps_ack=$CAPS_ACK_FIXED old_fit=0 old_ids=()
for id in ${staged_ids[@]+"${staged_ids[@]}"}; do
  caps_ack=$((caps_ack + CAPS_ACK_PER_PACK + ${#id}))
  if [ "$caps_ack" -le "$CAPS_ACK_LIMIT" ]; then old_fit=$((old_fit + 1)); old_ids+=("$id"); fi
done
if [ "$PACK_LIST" = 1 ]; then
  # PACK_LIST frames: 8 header + 2 total + 1 count, then the same entries as CAPS_ACK, as many as fit in one
  # datagram (480 bytes before max_datagram is granted), at most 255 a frame; the server sends them reliably
  frames=0 size=0 count=0 bad=""
  for id in ${staged_ids[@]+"${staged_ids[@]}"}; do
    n=$((CAPS_ACK_PER_PACK + ${#id}))
    if [ $((PACK_LIST_EMPTY + n)) -gt "$CAPS_ACK_LIMIT" ]; then bad="$bad $id"; continue; fi
    if [ "$frames" = 0 ] || [ $((size + n)) -gt "$CAPS_ACK_LIMIT" ] || [ "$count" -ge 255 ]; then
      frames=$((frames + 1)) size=$PACK_LIST_EMPTY count=0
    fi
    size=$((size + n)) count=$((count + 1))
  done
  [ "$frames" -gt 0 ] || frames=1
  if [ -n "$bad" ]; then
    guard_die "pack ids too long for one PACK_LIST frame:$bad"
  elif [ "${#staged_ids[@]}" -gt "$PACK_LIST_MAX" ]; then
    guard_die "${#staged_ids[@]} packs offered, over the $PACK_LIST_MAX this deploy allows (PACK_LIST_MAX: every client is sent the list, and fetches each pack it wants). Offer fewer (TEST_ZONE_PACKS, TEST_ZONE_CLIENT_PACKS)"
  else
    echo "PACK_LIST (oss-server grants pack_list): all ${#staged_ids[@]} packs, in $frames frame(s) of at most $CAPS_ACK_LIMIT bytes (limit $PACK_LIST_MAX packs)"
  fi
  if [ "$old_fit" -lt "${#staged_ids[@]}" ]; then
    echo "older clients (no pack_list): the first $old_fit of ${#staged_ids[@]} packs fit their CAPS_ACK (${old_ids[*]:-none}); the rest are left out for them"
  else
    echo "older clients (no pack_list): all ${#staged_ids[@]} packs fit their CAPS_ACK ($caps_ack of $CAPS_ACK_LIMIT bytes)"
  fi
elif [ "$caps_ack" -gt "$CAPS_ACK_LIMIT" ]; then
  guard_die "${#staged_ids[@]} packs offered: their CAPS_ACK is $caps_ack bytes, over the $CAPS_ACK_LIMIT one datagram holds, so the zone would quietly leave the last ones out (this oss-server has no pack_list). Offer fewer (TEST_ZONE_PACKS, TEST_ZONE_CLIENT_PACKS)"
else
  echo "CAPS_ACK with these ${#staged_ids[@]} packs: $caps_ack of $CAPS_ACK_LIMIT bytes"
fi
offers() { case " ${staged_ids[*]:-} " in *" $1 "*) return 0 ;; esac; return 1; }
BOTS=0; if offers "$BOTS_PACK"; then BOTS=1; fi

echo "== checks: oss-server ($SERVER)"
guard_check_tree "$SERVER" origin crates deploy zone Cargo.toml Cargo.lock
SERVER_COMMIT=$GUARD_COMMIT
want_core=$(head -1 "$SERVER/oss-core.rev" | tr -d '[:space:]')
have_core=$(git -C "$CORE" rev-parse HEAD 2>/dev/null || echo none)
if [ "$have_core" != "$want_core" ]; then
  guard_die "$CORE is at $have_core, but oss-server pins $want_core (oss-core.rev).
  Run: git -C $CORE fetch && git -C $CORE switch --detach $want_core"
elif [ -n "$(git -C "$CORE" status --porcelain --untracked-files=no)" ]; then
  guard_die "uncommitted changes in $CORE"
fi
GUARD_CORE=$want_core
check_ci "${CHECKS[@]}"
advisory_ci
GUARD_CI="oss-server $GUARD_CI; page and packs (oss-client $PACKS_COMMIT) $PACKS_CI"
# the bundled zone files the installer may add to the kept zone: the sample shop catalogue, and the bundled
# modules.conf, which says which modules this oss-server has (the installer turns on only those), and global.conf,
# whose commented sections say which settings it knows ([ZoneLink] for --central-biller), and groupdef.dir/default,
# whose capabilities for the shop's commands the installer adds to a kept zone that predates them; and for owned
# arenas, groupdef.dir/arenaowner and the template in arena-templates/default/, which it adds to a zone lacking them,
# and groupdef.conf, whose [arenaowner] group it appends to a zone's groupdef.conf that has none
mkdir -p "$STAGE/zone/conf/groupdef.dir" "$STAGE/zone/arena-templates/default"
for f in conf/modules.conf conf/items.conf conf/global.conf conf/groupdef.conf conf/groupdef.dir/default conf/groupdef.dir/arenaowner; do
  git -C "$SERVER" show "$SERVER_COMMIT:zone/$f" > "$STAGE/zone/$f" 2>/dev/null || rm -f "$STAGE/zone/$f"
done
while IFS= read -r f; do
  git -C "$SERVER" show "$SERVER_COMMIT:$f" > "$STAGE/zone/${f#zone/}"
done < <(git -C "$SERVER" ls-tree -r --name-only "$SERVER_COMMIT" -- zone/arena-templates/default/)
has_module() { [ -f "$STAGE/zone/conf/modules.conf" ] && grep -qx "$1" "$STAGE/zone/conf/modules.conf"; }
for m in "hill foundation.hill" "bots $BOTS_PACK" "cmdlist $CMDLIST_PACK" "items $SHOP_PACK" "rewards $SHOP_PACK"; do
  read -r mod pid <<<"$m"
  if offers "$pid" && ! has_module "$mod"; then
    guard_die "$pid is offered, but oss-server $SERVER_COMMIT has no $mod module (zone/conf/modules.conf): deploy an oss-server that has it"
  fi
done
# oss-server bundles grants, skins and nameeffects commented out: having them there is enough
knows_module() { [ -f "$STAGE/zone/conf/modules.conf" ] && grep -qxE "(;[[:space:]]*)?$1" "$STAGE/zone/conf/modules.conf"; }
for m in "skins $SKINS_PACK grants shipvisual" "nameeffects $NAMEFX_PACK grants"; do
  read -r mod pid needs <<<"$m"
  for need in $mod $needs; do
    if offers "$pid" && ! knows_module "$need"; then
      guard_die "$pid is offered, but oss-server $SERVER_COMMIT has no $need module (zone/conf/modules.conf), which $mod needs: deploy an oss-server that has it"
    fi
  done
done
if has_module items && [ ! -f "$STAGE/zone/conf/items.conf" ]; then
  guard_die "oss-server $SERVER_COMMIT has the items module but no zone/conf/items.conf (the sample catalogue)"
fi
echo "server modules: $(for m in items rewards hill bots cmdlist; do has_module "$m" && printf '%s ' "$m"; done; for m in grants skins nameeffects; do knows_module "$m" && printf '%s ' "$m"; done)(the installer turns on those the zone lacks)"
# the bot program: oss-client's oss-bot, from the same commit as the page and the packs
if [ "$BOTS" = 1 ]; then
  if [ -f "$CLIENT/crates/oss-bot/Cargo.toml" ]; then
    echo "bots: oss-bot from oss-client $PACKS_COMMIT (crates/oss-bot), installed beside oss-server"
    bot_server=$(head -1 "$CLIENT/oss-server.rev" 2>/dev/null | tr -d '[:space:]' || true)
    if [ -n "$bot_server" ] && [ "$bot_server" != "$SERVER_COMMIT" ]; then
      echo "note (not required): oss-client's CI runs its bots against oss-server $bot_server (oss-server.rev), not $SERVER_COMMIT"
    fi
  else
    guard_die "$BOTS_PACK is offered, but oss-client $PACKS_COMMIT has no crates/oss-bot (the program the bots module starts)"
  fi
fi
# the page builds against the oss-core beside oss-client: the same pin, clean
client_pin=$(head -1 "$CLIENT/oss-core.rev" 2>/dev/null | tr -d '[:space:]')
[ "$client_pin" = "$want_core" ] ||
  guard_die "oss-client pins oss-core ${client_pin:-(no oss-core.rev)}, but oss-server pins $want_core: deploy them once they agree"
if [ "$CLIENT_CORE" != "$CORE" ]; then
  { [ "$(git -C "$CLIENT_CORE" rev-parse HEAD 2>/dev/null || echo none)" = "$want_core" ] &&
    [ -z "$(git -C "$CLIENT_CORE" status --porcelain --untracked-files=no 2>/dev/null)" ]; } ||
    guard_die "$CLIENT_CORE (beside oss-client) is not a clean checkout of the pinned $want_core"
fi

# the page's look: every element play.mjs looks up ($("id")) must be in the shell's index.html, or the game
# would not start from it; checked against oss-client's play.mjs at this commit, before anything is built
echo "== checks: the page's look ($SHELL_DIR and the site's stylesheets, over oss-client's index.html and play.css)"
for f in "${SHELL_FILES[@]}"; do [ -s "$LOOK/${f%%:*}" ] || guard_die "the page's look has no ${f%%:*}"; done
if play_mjs=$(git -C "$CLIENT" show "$PACKS_COMMIT:web/play.mjs" 2>/dev/null); then
  ids=$(grep -oE '\$\("[A-Za-z0-9_-]+"\)' <<<"$play_mjs" | sed -E 's/^\$\("(.*)"\)$/\1/' | sort -u)
  missing=()
  for id in $ids; do grep -q "id=\"$id\"" "$SHELL_DIR/index.html" 2>/dev/null || missing+=("$id"); done
  if [ ${#missing[@]} -gt 0 ]; then
    guard_die "oss-client's play.mjs ($PACKS_COMMIT) looks up ${missing[*]}, which $SHELL_DIR/index.html lacks: add them there"
  else
    echo "the look has every element play.mjs uses: $(tr '\n' ' ' <<<"$ids")"
  fi
else
  guard_die "oss-client $PACKS_COMMIT has no web/play.mjs"
fi
SHELL_MODIFIED=false
[ -z "$(git -C "$LOOK" status --porcelain -- "${SHELL_FILES[@]%%:*}" 2>/dev/null)" ] || SHELL_MODIFIED=true
[ "$SHELL_MODIFIED" = false ] || guard_die "the page's look has local changes in $LOOK: $(git -C "$LOOK" status --porcelain -- "${SHELL_FILES[@]%%:*}" | tr '\n' ' ')"

# the arenas: dare-zone's deploy/test-zone/arenas/<name>/ and TEST_ZONE_EXTRA_ARENAS/<name>/, each to the zone's
# arenas/<name>/ (top-level files only)
echo "== checks: arenas"
ARENAS=()
# stage_arenas <folder> <label>: copies each <name>/'s top-level files to $STAGE/arenas/<name>/, but not *.md
# (an arena's README stays in the repository, not in the zone)
stage_arenas() {
  local src=$1 label=$2 d a f
  for d in "$src"/*/; do
    [ -d "$d" ] || continue
    a=$(basename "$d")
    [[ $a =~ ^[a-z0-9][a-z0-9_-]*$ ]] || { guard_die "$label: arena folder '$a' is not a plain name (lower-case letters, digits, - and _)"; continue; }
    [ ! -e "$STAGE/arenas/$a" ] || { guard_die "arena $a is in both deploy/test-zone/arenas and $EXTRA_ARENAS: keep one"; continue; }
    [ -f "$d/arena.conf" ] || { guard_die "$label/$a has no arena.conf"; continue; }
    mkdir -p "$STAGE/arenas/$a"
    for f in "$d"*; do
      case "$f" in *.md) continue ;; esac
      if [ -f "$f" ]; then cp "$f" "$STAGE/arenas/$a/"; fi
    done
    ARENAS+=("$a")
    echo "arena $a ($label): $(cd "$STAGE/arenas/$a" && for f in *; do printf '%s %s; ' "$f" "$(sha256 "$f" | cut -c1-12)"; done)"
  done
}
[ -z "$(git -C "$LOOK" status --porcelain -- deploy/test-zone/arenas 2>/dev/null)" ] ||
  guard_die "deploy/test-zone/arenas has local changes in $LOOK: $(git -C "$LOOK" status --porcelain -- deploy/test-zone/arenas | tr '\n' ' ')"
stage_arenas "$LOOK/deploy/test-zone/arenas" "dare-zone deploy/test-zone/arenas"
if [ -n "$EXTRA_ARENAS" ]; then
  if [ ! -d "$EXTRA_ARENAS" ]; then
    guard_die "TEST_ZONE_EXTRA_ARENAS=$EXTRA_ARENAS is not a folder"
  else
    EXTRA_ARENAS=$(cd "$EXTRA_ARENAS" && pwd)
    if git -C "$EXTRA_ARENAS" rev-parse --is-inside-work-tree >/dev/null 2>&1 &&
      [ -n "$(git -C "$EXTRA_ARENAS" status --porcelain -- . 2>/dev/null)" ]; then
      guard_die "TEST_ZONE_EXTRA_ARENAS has uncommitted changes: $(git -C "$EXTRA_ARENAS" status --porcelain -- . | tr '\n' ' ')"
    fi
    stage_arenas "$EXTRA_ARENAS" "$EXTRA_ARENAS"
  fi
fi
# an arena's map must come with it: a Map = that is not beside its arena.conf would leave the arena without one
for a in ${ARENAS[@]+"${ARENAS[@]}"}; do
  map=$(sed -n 's/^[[:space:]]*Map[[:space:]]*=[[:space:]]*\([^[:space:];]*\).*$/\1/p' "$STAGE/arenas/$a/arena.conf" | tail -1)
  [ -z "$map" ] || [ -f "$STAGE/arenas/$a/$map" ] ||
    guard_die "arena $a: arena.conf says Map = $map, which is not beside it$([ -z "$EXTRA_ARENAS" ] && echo " (is the arena in another folder? set TEST_ZONE_EXTRA_ARENAS)")"
done
[ ${#ARENAS[@]} -gt 0 ] || echo "no arenas to install"

# the kit at exactly this commit, and the remote installer
mkdir -p "$STAGE/kit"
git -C "$SERVER" archive "$SERVER_COMMIT" deploy/test-zone | tar -x -C "$STAGE/kit" --strip-components 2
cp "$HERE/remote-install-test-zone.sh" "$STAGE/deploy/"
[ "$OPEN" = 0 ] || [ -f "$STAGE/kit/open-zone.sh" ] ||
  guard_die "--open needs oss-server's deploy/test-zone/open-zone.sh, which $SERVER_COMMIT does not have"
[ "$OPEN" = 0 ] || [ "$CB" = 0 ] || guard_die "--open and --central-biller: a zone on the central biller is not open (its logins are the site's)"
[ "$CB" = 0 ] || { grep -q billing_ssc "$STAGE/zone/conf/modules.conf" 2>/dev/null && grep -q 'ZoneLink' "$STAGE/zone/conf/global.conf" 2>/dev/null; } ||
  guard_die "--central-biller needs an oss-server with billing_ssc and zonelink (its zone/conf names them), which $SERVER_COMMIT does not have"

# config.json for the page (oss-client's web/config.example.json, with what the kit's template says
# about the zone) and deploy.json (what this deploy is made of)
mkdir -p "$STAGE/play-config"
git -C "$CLIENT" show "$PACKS_COMMIT:web/config.example.json" > "$STAGE/config.example.json"
python3 - "$STAGE/config.example.json" "$STAGE/kit/play/config.json" "$TZ_HOST" "$TZ_NAME" "$TZ_BLURB" > "$STAGE/play-config/config.json" <<'PY'
import json, sys
c = json.load(open(sys.argv[1]))
kit = json.load(open(sys.argv[2]))
host, name, blurb = sys.argv[3], sys.argv[4], sys.argv[5]
for k in ("security", "arena", "links"):
    if k in c and k in kit:
        c[k] = kit[k]
c["name"] = name
c["blurb"] = blurb
c["zone"] = f"{host}:5400"
c["gateway"] = f"https://{host}:4543/play/transport"
c["certHash"] = ""
print(json.dumps(c, indent=2))
PY
python3 - "$SERVER_COMMIT" "$GUARD_CORE" "$PACKS_COMMIT" "$PACKS_URL" "$TZ_HOST" "${offered[*]:-}" "$SHELL_COMMIT" "$SHELL_MODIFIED" "$PAGE_LUA" ${VISUALS[@]+"${VISUALS[@]}"} > "$STAGE/play-config/deploy.json" <<'PY'
import json, sys
server, core, client, client_url, host, offered, shell, shell_modified, lua = sys.argv[1:10]
print(json.dumps({"oss_server_commit": server, "oss_core_commit": core,
                  "client_repo": client_url, "client_commit": client, "page": "oss-client web/build.sh",
                  "page_lua": lua == "true",
                  "page_look": {"from": "dare-zone deploy/test-zone/site and site/ (stylesheets, art)", "commit": shell, "modified": shell_modified == "true"},
                  "packs_repo": client_url, "packs_commit": client, "packs": offered.split(), "host": host,
                  "ship_visual": sys.argv[10:]}, indent=2))
PY

remote_args=(--host "$TZ_HOST" --name "$TZ_NAME")
for v in ${VISUALS[@]+"${VISUALS[@]}"}; do remote_args+=(--ship-visual "$v"); done
if [ "$OPEN" = 1 ]; then remote_args+=(--open); fi
if [ "$CB" = 1 ]; then remote_args+=(--central-biller "$SITE_HOST"); fi
if [ "$LISTED" = 1 ]; then remote_args+=(--directory on); else remote_args+=(--directory off); fi
open_note=""
[ "$OPEN" = 0 ] || open_note="    (--open: tries the kit's open-zone.sh on a copy of the zone's logins, then opens the zone)
"
[ "$CB" = 0 ] || open_note="    (--central-biller: logins through $SITE_HOST's biller and the zone linked to it; refused unless the
     site service's biller is on, the zone's biller password is in place and every staff name is held on the site;
     the page links the site's sign-up and forgotten-password pages and offers Fly as a guest, and Caddy sends
     /account/signup and /sign-up/ to the site's sign-up, back to /play/)
"
build_desc="docker run --rm --platform linux/amd64 rust:1-bookworm cargo build --release --locked -p oss-server  (oss-server and oss-core mounted read-only; target ${TEST_ZONE_LINUX_TARGET:-$HOME/.cache/oss-linux/target})"
bot_desc="no oss-bot ($BOTS_PACK is not offered)"
[ "$BOTS" = 0 ] || bot_desc="docker run --rm --platform linux/amd64 rust:1-bookworm cargo build --release --locked -p oss-bot  (oss-client $PACKS_COMMIT and oss-core mounted read-only; target ${TEST_ZONE_LINUX_CLIENT_TARGET:-$HOME/.cache/oss-linux/client-target})"

if [ "$DRY" = 1 ]; then
  cat <<EOF

== DRY RUN: nothing was built, downloaded, copied or installed; the server was not contacted.
oss-server  $SERVER_COMMIT  ($SERVER)
oss-core    $GUARD_CORE  (pinned; $CORE)
oss-client  $PACKS_COMMIT  ($CLIENT): the page, and the packs ${offered[*]:-none}
host        https://$TZ_HOST/play/   zone $TZ_HOST:5400 (UDP 5400/5401)   gateway UDP 4543
by          $GUARD_BY

It would:
 1. build: $build_desc
    then: $bot_desc
    and refuse a binary that is not Linux x86-64
 2. build the page: CARGO_TARGET_DIR=$WEB_TARGET $CLIENT/web/build.sh <stage>/play
    (wasm-bindgen ${have_bindgen:-none})${wasi_note}, and refuse it unless its build.json names oss-client
    $PACKS_COMMIT, unmodified, built $([ "$PAGE_LUA" = true ] && echo "with" || echo "without") Lua;
    then put Wormhole's look over it (${SHELL_FILES[*]##*:}, from dare-zone;
    oss-client's play.mjs, transport.mjs, pkg/ and build.json stay as built) and write config.json and
    deploy.json (below) into it
 3. read the live record $GUARD_HOST:$RECORD and refuse unless this deploy keeps what is live
    ($([ "$FIRST" = 1 ] && echo "--first-deploy: refuse if a record exists" || echo "server commit and client commit")); refuse files changed by hand
 4. take the deploy lock $GUARD_HOST:$GUARD_LOCK_FILE (shared with the Dare deploys), check again
 5. copy bin/ kit/ zone/ packs/ arenas/ play/ deploy/ to $GUARD_HOST:$GUARD_BACKUP_ROOT/test-zone-deploy-<utc ts>/
 6. run there: bash deploy/remote-install-test-zone.sh <that folder> $(printf '%q ' "${remote_args[@]}")
    (preflight: DNS, ports, Caddyfile, Dare zone noted, the zone's webstatus and voice settings checked on a copy;
     backup to /root/backup-test-zone-<ts>; zone ([Packs] Optional = the packs above; webstatus switched on when the kit serves /play/api/;
     $([ "$LISTED" = 1 ] && echo "listed on the SubSpace directory servers (the directory module, [Directory]);" || echo "unlisted (the directory module commented out);")
     the voice module on for foundation.voice-menu; the shop, the hill, the bots, command discovery (cmdlist), ship skins and name effects, and rewards on as below;
     the zone stopped and its wallet database (data/oss.db in the zone, or [Persist] Database) copied to <backup>/db/
     before the new server starts, which may migrate it; the install prints both paths;
     the arenas above: ${ARENAS[*]:-none}),
     page, gateway, Caddy block, units; health checks; rolls back by itself on failure)
${open_note}    (the page's config.json blurb becomes how to log in if the zone is open, by --open or before)
 7. write the live record $GUARD_HOST:$RECORD (commit $SERVER_COMMIT, by '$GUARD_BY'), release the lock
 8. public check: https://$TZ_HOST/play/ answers, /play/DEPLOYED.json names $SERVER_COMMIT,
    /play/build.json names $PACKS_COMMIT, and the wasm is served as application/wasm

---- play/config.json
$(cat "$STAGE/play-config/config.json")
---- play/deploy.json
$(cat "$STAGE/play-config/deploy.json")
EOF
  bash "$HERE/remote-install-test-zone.sh" "$STAGE" "${remote_args[@]}" --print-config
  echo
  if [ "$REFUSALS" -gt 0 ]; then echo "DRY RUN: the deploy would be REFUSED ($REFUSALS reason(s) above)."; exit 1; fi
  echo "DRY RUN: the checks pass; the deploy would go ahead as above."
  exit 0
fi

# the live record: the deploy must keep what is live (server commit and client commit)
check_live() {
  if [ "$FIRST" = 1 ]; then
    guard_read_record "$RECORD"
    [ -z "$GUARD_LIVE_JSON" ] || guard_die "--first-deploy, but $GUARD_HOST:$RECORD exists:
$GUARD_LIVE_JSON"
    echo "first deploy: no live record yet"
    return 0
  fi
  guard_check_ancestry "$RECORD"
  local live_packs live_json live_look
  # shellcheck disable=SC2016  # runs on the server
  live_json=$(guard_remote bash -c 'cat "$1" 2>/dev/null || true' _ "$PLAY_DIR/deploy.json")
  live_packs=$(python3 -c 'import json,sys; d = json.load(sys.stdin); print(d.get("client_commit") or d.get("packs_commit", ""))' <<<"$live_json" 2>/dev/null || true)
  live_look=$(python3 -c 'import json,sys; print((json.load(sys.stdin).get("page_look") or {}).get("commit", ""))' <<<"$live_json" 2>/dev/null || true)
  # the look (dare-zone): the deploy must contain the live look's commit, as for the server and the client
  if [[ ! $live_look =~ ^[0-9a-f]{40}$ ]]; then
    echo "look: no live dare-zone commit recorded"
  else
    git -C "$LOOK" cat-file -e "$live_look^{commit}" 2>/dev/null || git -C "$LOOK" fetch -q origin "$live_look" 2>/dev/null || true
    if git -C "$LOOK" merge-base --is-ancestor "$live_look" "$SHELL_COMMIT" 2>/dev/null; then
      echo "look: keep the live dare-zone $live_look"
    elif [ "$GUARD_FORCE_ROLLBACK" = 1 ]; then
      echo "WARNING: --force-rollback given; the page's look goes back from dare-zone $live_look to $SHELL_COMMIT" >&2
    else
      guard_die "the live page's look comes from dare-zone $live_look, which $SHELL_COMMIT does not contain.
  Deploy from a dare-zone main that has it, or pass --force-rollback if going back is intended."
    fi
  fi
  [ -n "$live_packs" ] || { echo "client: no live client commit recorded"; return 0; }
  git -C "$CLIENT" cat-file -e "$live_packs^{commit}" 2>/dev/null || git -C "$CLIENT" fetch -q origin "$live_packs" 2>/dev/null || true
  if git -C "$CLIENT" merge-base --is-ancestor "$live_packs" "$PACKS_COMMIT" 2>/dev/null; then
    echo "client: keep the live oss-client $live_packs"
  elif [ "$GUARD_FORCE_ROLLBACK" = 1 ]; then
    echo "WARNING: --force-rollback given; the page and packs go back from oss-client $live_packs to $PACKS_COMMIT" >&2
  else
    guard_die "the live page and packs come from oss-client $live_packs, which $PACKS_COMMIT does not contain.
  Deploy from an oss-client main that has it, or pass --force-rollback if going back is intended."
  fi
}
check_live   # early, so a refused deploy does not wait for a build

echo "== build oss-server $SERVER_COMMIT (Linux x86-64)"
if [ -n "$BUILD_CMD" ]; then bash -c "$BUILD_CMD" _ "$SERVER" "$CORE" "$STAGE/bin/oss-server"
else
  T=${TEST_ZONE_LINUX_TARGET:-$HOME/.cache/oss-linux/target} R=${TEST_ZONE_LINUX_REGISTRY:-$HOME/.cache/oss-linux/registry}
  mkdir -p "$T" "$R"
  docker run --rm --platform linux/amd64 -v "$SERVER:/w/oss-server:ro" -v "$CORE:/w/oss-core:ro" \
    -v "$T:/target" -v "$R:/usr/local/cargo/registry" -e CARGO_TARGET_DIR=/target -w /w/oss-server \
    rust:1-bookworm cargo build --release --locked -p oss-server
  install -m 0755 "$T/release/oss-server" "$STAGE/bin/oss-server"
fi
file -b "$STAGE/bin/oss-server" | grep -Eq '^ELF 64-bit.*x86-64' || guard_die "the build is not a Linux x86-64 executable: $(file -b "$STAGE/bin/oss-server")"
[ "$(git -C "$SERVER" rev-parse HEAD)" = "$SERVER_COMMIT" ] && [ -z "$(git -C "$SERVER" status --porcelain --untracked-files=no)" ] ||
  guard_die "$SERVER changed during the build"
[ "$(git -C "$CORE" rev-parse HEAD)" = "$GUARD_CORE" ] || guard_die "$CORE moved during the build"
if [ "$BOTS" = 1 ]; then
  echo "== build oss-bot from oss-client $PACKS_COMMIT (Linux x86-64)"
  if [ -n "$BOT_BUILD_CMD" ]; then bash -c "$BOT_BUILD_CMD" _ "$CLIENT" "$CLIENT_CORE" "$STAGE/bin/oss-bot"
  else
    T=${TEST_ZONE_LINUX_CLIENT_TARGET:-$HOME/.cache/oss-linux/client-target} R=${TEST_ZONE_LINUX_REGISTRY:-$HOME/.cache/oss-linux/registry}
    mkdir -p "$T" "$R"
    docker run --rm --platform linux/amd64 -v "$CLIENT:/w/oss-client:ro" -v "$CLIENT_CORE:/w/oss-core:ro" \
      -v "$T:/target" -v "$R:/usr/local/cargo/registry" -e CARGO_TARGET_DIR=/target -w /w/oss-client \
      rust:1-bookworm cargo build --release --locked -p oss-bot
    install -m 0755 "$T/release/oss-bot" "$STAGE/bin/oss-bot"
  fi
  file -b "$STAGE/bin/oss-bot" | grep -Eq '^ELF 64-bit.*x86-64' || guard_die "the oss-bot build is not a Linux x86-64 executable: $(file -b "$STAGE/bin/oss-bot")"
  { [ "$(git -C "$CLIENT" rev-parse HEAD)" = "$PACKS_COMMIT" ] && [ -z "$(git -C "$CLIENT" status --porcelain --untracked-files=no)" ]; } ||
    guard_die "$CLIENT changed during the oss-bot build"
  [ "$(git -C "$CLIENT_CORE" rev-parse HEAD)" = "$GUARD_CORE" ] || guard_die "$CLIENT_CORE moved during the oss-bot build"
fi

echo "== page: oss-client $PACKS_COMMIT web/build.sh"
mkdir -p "$STAGE/play"
CARGO_TARGET_DIR=$WEB_TARGET bash "$CLIENT/web/build.sh" "$STAGE/play"
for f in "${PAGE_FILES[@]}"; do [ -s "$STAGE/play/$f" ] || guard_die "the page has no $f"; done
python3 -c 'import json,sys; b = json.load(open(sys.argv[1])); sys.exit(0 if b.get("commit") == sys.argv[2] and b.get("modified") is False else 1)' \
  "$STAGE/play/build.json" "$PACKS_COMMIT" ||
  guard_die "the page's build.json does not name oss-client $PACKS_COMMIT, unmodified: $(cat "$STAGE/play/build.json")"
python3 -c 'import json,sys; sys.exit(0 if (json.load(open(sys.argv[1])).get("scripts") is True) == (sys.argv[2] == "true") else 1)' \
  "$STAGE/play/build.json" "$PAGE_LUA" ||
  guard_die "the page was to be built $([ "$PAGE_LUA" = true ] && echo with || echo without) Lua, but its build.json says otherwise: $(cat "$STAGE/play/build.json")"
{ [ "$(git -C "$CLIENT" rev-parse HEAD)" = "$PACKS_COMMIT" ] && [ -z "$(git -C "$CLIENT" status --porcelain --untracked-files=no)" ]; } ||
  guard_die "$CLIENT changed during the build"
{ [ "$(git -C "$LOOK" rev-parse HEAD)" = "$SHELL_COMMIT" ] && [ -z "$(git -C "$LOOK" status --porcelain -- "${SHELL_FILES[@]%%:*}")" ]; } ||
  guard_die "$LOOK changed during the build"
for f in "${SHELL_FILES[@]}"; do mkdir -p "$(dirname "$STAGE/play/${f##*:}")"; cp "$LOOK/${f%%:*}" "$STAGE/play/${f##*:}"; done
echo "the page's look: ${SHELL_FILES[*]##*:} from dare-zone $SHELL_COMMIT"
cp "$STAGE/play-config/config.json" "$STAGE/play-config/deploy.json" "$STAGE/play/"
rm -rf "$STAGE/play-config"

echo "== lock and re-check"
guard_lock "test zone $TZ_HOST"
check_live

TS=$(date -u +%Y%m%d-%H%M%S)
REMOTE=$GUARD_BACKUP_ROOT/test-zone-deploy-$TS
echo "== copy to $GUARD_HOST:$REMOTE"
# shellcheck disable=SC2016  # runs on the server
COPYFILE_DISABLE=1 tar --no-xattrs -C "$STAGE" -cz bin kit zone packs arenas play deploy |
  guard_remote bash -c 'mkdir -p "$1" && tar -C "$1" -xz --no-same-owner' _ "$REMOTE"

echo "== install"
guard_remote bash "$REMOTE/deploy/remote-install-test-zone.sh" "$REMOTE" "${remote_args[@]}"
GUARD_SHIPPED_DIR=$STAGE/play
guard_write_record "$RECORD" test-zone
guard_unlock

if [ "${DEPLOY_PUBLIC_CHECK:-1}" = 1 ]; then
  echo "== public check"
  base=https://$TZ_HOST/play
  unhealthy=""
  for f in "" config.json; do
    code=$(curl -s -o /dev/null -w '%{http_code}' "$base/$f")
    printf '%-60s %s\n' "$base/$f" "$code"
    case $code in 2??) ;; *) unhealthy="$unhealthy /play/$f=$code" ;; esac
  done
  live=$(curl -s "$base/DEPLOYED.json" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("commit",""))' 2>/dev/null || true)
  [ "$live" = "$SERVER_COMMIT" ] || unhealthy="$unhealthy DEPLOYED.json=${live:-unreadable}"
  page=$(curl -s "$base/build.json" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("commit",""))' 2>/dev/null || true)
  [ "$page" = "$PACKS_COMMIT" ] || unhealthy="$unhealthy build.json=${page:-unreadable}"
  wasm=$(curl -s -o /dev/null -w '%{http_code} %{content_type}' "$base/pkg/oss_client_bg.wasm")
  printf '%-60s %s\n' "$base/pkg/oss_client_bg.wasm" "$wasm"
  [ "$wasm" = "200 application/wasm" ] || unhealthy="$unhealthy oss_client_bg.wasm=$wasm"
  if [ -n "$unhealthy" ]; then
    echo "UNHEALTHY after deploy:$unhealthy" >&2
    echo "Tell the product owner now. What the install replaced is in the newest /root/backup-test-zone-*" >&2
    echo "on the server (remote-install-test-zone.sh printed the restore commands)." >&2
    exit 1
  fi
  echo "healthy: https://$TZ_HOST/play/ serves oss-server $SERVER_COMMIT and the page of oss-client $PACKS_COMMIT"
fi
echo
echo "Players: browser https://$TZ_HOST/play/ (desktop Chrome, Edge or Firefox); desktop clients $TZ_HOST:5400."
echo "Logins: the install printed them above (open, or the zone password: ssh $GUARD_HOST journalctl -u oss-test-zone | grep password=)."
