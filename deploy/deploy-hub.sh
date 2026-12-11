#!/usr/bin/env bash
# Deploys the SubSpace Foundation Hub (subspace-foundation/website) as subspacefoundation.com's front
# page: /, /packs/, /create/, /docs/, /static/, /404.html, /download/ and the account pages (/sign-up/,
# /sign-in/, /settings/) come from /var/www/hub; everything else
# (/fly.html, /play/, /arena/, /account/, the editor and Foundry pages) stays on /var/www/foundation.
# Run from your Mac. See deploy/README.md, "Deploying safely".
#
#   deploy/deploy-hub.sh --by '<session or branch label>' [--dry-run] [--first-deploy] [--force-rollback] <website full sha>
#
#   --by              who deploys; published in /var/www/hub/DEPLOYED.json (required)
#   --dry-run         runs the checks below that need no server and prints what the deploy would do;
#                     builds nothing and does not contact the server
#   --first-deploy    there is no Hub record yet: allowed only when the server has none
#   --force-rollback  deploy even if the live Hub has website commits this one lacks (lists them first)
#
# Refuses: a commit that is not on subspace-foundation/website's main; one whose `ci` check did not pass;
# one whose deploy/Caddyfile.snippet sets another Content-Security-Policy than dare-zone's deploy/hub.caddy
# (for the site or for /create/*)
# (the Hub's headers are copied from it: change both through reviewed PRs); a build without the Hub's pages;
# a deploy that drops live website commits or overwrites Hub files changed by hand; a deploy while another
# one runs (the server's deploy lock, shared with every Foundation deploy).
# Builds dist/ from that exact commit (python3 build.py --out, in a clean export), takes deploy/hub.caddy
# and deploy/install-hub.sh from dare-zone's origin/main (what is merged, not this checkout), copies them
# to the server and runs install-hub.sh there, which installs, checks the routes and rolls back by itself
# on failure. Then writes the live record.
# The website's admin-pages/ (private admin-only pages, website#72), from the same commit, go with it:
# install-hub.sh puts them in the site service's SITE_ADMIN_PAGES folder, outside anything Caddy
# serves, and the record lists them ("admin_pages": the folder and each file's sha256), so a later
# deploy refuses when they were changed by hand, as it does for the Hub's files.
#
# oss-pack: the build makes the feature bundles with oss-pack, so it uses the one the website pins
# (sources.toml [oss_pack] rev: an oss-client commit, with oss-core at that commit's oss-core.rev),
# never an oss-pack on the PATH or in OSS_PACK. It is built from those two exact commits (cargo build
# --release --locked -p oss-pack, from clean exports) and kept in ~/.cache/oss-pack/<client>-<core>/,
# so a later deploy at the same pin reuses it. The pins go in the Hub's deploy.json.
#
# Classic tilesets: when the website's sources.toml pins the private classic-tilesets repository
# ([classic_tilesets] repo, rev, path), this machine must be able to read it without a prompt (its git
# credentials or a deploy key); the deploy fetches that commit, checks its originals against its
# SHA256SUMS, builds with --classic-tilesets <path> --require-classic-tilesets and checks the build has
# them. The pin goes in deploy.json too. A website that pins none builds without them.
#
# Test seams: HUB_SOURCE_URL (the website repo), HUB_BUILD_CMD (replaces `python3 build.py --out`;
# gets <export dir> <out dir>, and OSS_PACK in its environment), HUB_DARE_DIR (the dare-zone repo whose
# origin/main ships the routes), HUB_DIR (the Hub on the server), HUB_OSS_CLIENT_URL, HUB_OSS_CORE_URL
# (where the pinned commits are fetched), HUB_OSS_PACK_CACHE (~/.cache/oss-pack), HUB_OSS_PACK_BUILD_CMD
# (replaces the cargo build; gets <oss-client export> <out binary>, oss-core exported beside it),
# HUB_CLASSIC_TILESETS_URL (where the pinned classic tilesets are fetched; HUB_BUILD_CMD gets their
# folder as CLASSIC_TILESETS), DEPLOY_* (deploy/live-guard.sh).
set -euo pipefail
HERE=$(cd "$(dirname "$0")" && pwd)
# shellcheck source=deploy/live-guard.sh
. "$HERE/live-guard.sh"

SOURCE_URL=${HUB_SOURCE_URL:-https://github.com/subspace-foundation/website.git}
DARE=${HUB_DARE_DIR:-$(cd "$HERE/.." && pwd)}
HUB_DIR=${HUB_DIR:-/var/www/hub}
OSS_CLIENT_URL=${HUB_OSS_CLIENT_URL:-https://github.com/subspace-foundation/oss-client.git}
OSS_CORE_URL=${HUB_OSS_CORE_URL:-https://github.com/subspace-foundation/oss-core.git}
OSS_PACK_CACHE=${HUB_OSS_PACK_CACHE:-$HOME/.cache/oss-pack}
RECORD=$HUB_DIR/DEPLOYED.json
GUARD_BRANCHES=main
DRY=0 FIRST=0 revision=""
while [ $# -gt 0 ]; do
  case "$1" in
    --by) [ $# -ge 2 ] || { echo "--by needs a value" >&2; exit 2; }; GUARD_BY=$2; shift 2 ;;
    --dry-run) DRY=1; shift ;;
    --first-deploy) FIRST=1; shift ;;
    --force-rollback) GUARD_FORCE_ROLLBACK=1; shift ;;
    -*) echo "unknown option $1" >&2; exit 2 ;;
    *) [ -z "$revision" ] || { echo "one commit only" >&2; exit 2; }; revision=$1; shift ;;
  esac
done
[[ "$revision" =~ ^[a-f0-9]{40}$ ]] ||
  { echo "usage: deploy-hub.sh --by LABEL [--dry-run] [--first-deploy] [--force-rollback] FULL_WEBSITE_COMMIT_SHA" >&2; exit 2; }
guard_need_by

scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT

# ---- the routes and the installer: what dare-zone's main has --------------------------------
git -C "$DARE" fetch -q origin main || guard_die "git fetch origin main failed in $DARE"
DARE_COMMIT=$(git -C "$DARE" rev-parse refs/remotes/origin/main)
mkdir -p "$scratch/stage/deploy"
for f in hub.caddy install-hub.sh; do
  git -C "$DARE" show "$DARE_COMMIT:deploy/$f" > "$scratch/stage/deploy/$f" 2>/dev/null ||
    guard_die "dare-zone's origin/main ($DARE_COMMIT) has no deploy/$f: merge the Hub's deploy first"
done
# The Content-Security-Policy a Caddyfile sets with `header @<matcher> Content-Security-Policy "..."`.
# A website snippet from before /create/* had its own (website#213) sets the site's in a header block;
# hub.caddy is read strictly (no fallback), since it is what the Hub is served with.
csp_for() {  # csp_for <matcher> <file> [strict]
  local v
  v=$(sed -n "s/^[[:space:]]*header @$1 Content-Security-Policy \"\(.*\)\"\$/\1/p" "$2" | head -n 1)
  if [ -z "$v" ] && [ "$1" = site ] && [ "${3:-}" != strict ]; then
    v=$(sed -n 's/^[[:space:]]*Content-Security-Policy "\(.*\)"$/\1/p' "$2" | head -n 1)
  fi
  printf '%s' "$v"
}
OUR_CSP=$(csp_for site "$scratch/stage/deploy/hub.caddy" strict)
OUR_CREATE_CSP=$(csp_for create "$scratch/stage/deploy/hub.caddy" strict)
[ -n "$OUR_CSP" ] || guard_die "deploy/hub.caddy on dare-zone main sets no Content-Security-Policy for the site (@site)"
[ -n "$OUR_CREATE_CSP" ] || guard_die "deploy/hub.caddy on dare-zone main sets no Content-Security-Policy for /create/* (@create)"
# Every other bare Content-Security-Policy line in it (the 404 page's) must be the site's.
while IFS= read -r other; do
  [ "$other" = "$OUR_CSP" ] || guard_die "deploy/hub.caddy on dare-zone main sets a Content-Security-Policy that is neither the site's nor /create/*'s: \"$other\""
done < <(sed -n 's/^[[:space:]]*Content-Security-Policy "\(.*\)"$/\1/p' "$scratch/stage/deploy/hub.caddy")

# ---- the website commit: on main, CI passed, the same CSP ------------------------------------
web=$scratch/website.git
git init -q --bare "$web"
git -C "$web" remote add origin "$SOURCE_URL"
git -C "$web" fetch -q origin "$revision" 2>/dev/null || guard_die "$revision is not in $SOURCE_URL"
guard_use_commit "$web" origin "$revision"
guard_check_ci ci
git -C "$web" show "$revision:deploy/Caddyfile.snippet" > "$scratch/snippet" 2>/dev/null || : > "$scratch/snippet"
WEB_CSP=$(csp_for site "$scratch/snippet")
WEB_CREATE_CSP=$(csp_for create "$scratch/snippet")
for which in site create; do
  if [ "$which" = site ]; then web_v=$WEB_CSP our_v=$OUR_CSP where="the site"; else web_v=$WEB_CREATE_CSP our_v=$OUR_CREATE_CSP where="/create/*"; fi
  [ "$web_v" = "$our_v" ] || guard_die "the website's deploy/Caddyfile.snippet at $revision sets, for $where,
  Content-Security-Policy \"${web_v:-none}\"
  but dare-zone's deploy/hub.caddy (main $DARE_COMMIT) sets
  Content-Security-Policy \"$our_v\".
  The Hub is served with the latter: bring them together through reviewed PRs, then deploy."
done
echo "CSP: the Hub's, as in the website's snippet (the site's, and /create/*'s)"

# ---- oss-pack: the website's pin, and the oss-core that commit pins -----------------------------
pin() {  # pin <file contents on stdin>: the first line that is not a comment, if it is a full sha
  grep -v '^#' | head -n 1 | tr -d '[:space:]'
}
PACK_CLIENT=$(git -C "$web" show "$revision:sources.toml" 2>/dev/null |
  python3 -c 'import sys, tomllib; print(tomllib.loads(sys.stdin.read()).get("oss_pack", {}).get("rev", ""))' 2>/dev/null) || PACK_CLIENT=""
[[ "$PACK_CLIENT" =~ ^[a-f0-9]{40}$ ]] || guard_die "the website's sources.toml at $revision pins no oss-pack ([oss_pack] rev, a full oss-client commit); the build needs it"
pack_src=$scratch/oss-pack
git init -q --bare "$pack_src/client.git"
git -C "$pack_src/client.git" fetch -q "$OSS_CLIENT_URL" "$PACK_CLIENT" 2>/dev/null ||
  guard_die "the pinned oss-pack commit $PACK_CLIENT is not in $OSS_CLIENT_URL"
PACK_CORE=$(git -C "$pack_src/client.git" show "$PACK_CLIENT:oss-core.rev" 2>/dev/null | pin) || PACK_CORE=""
[[ "$PACK_CORE" =~ ^[a-f0-9]{40}$ ]] || guard_die "oss-client $PACK_CLIENT has no oss-core.rev naming a full commit"
PACK_BIN=$OSS_PACK_CACHE/$PACK_CLIENT-$PACK_CORE/oss-pack
if [ -x "$PACK_BIN" ]; then PACK_STATE="built before, reused: $PACK_BIN"
else PACK_STATE="to build into $PACK_BIN"; fi
[ -z "${OSS_PACK:-}" ] || echo "note: OSS_PACK is set but not used; the deploy uses the website's pinned oss-pack"
echo "oss-pack: oss-client $PACK_CLIENT, oss-core $PACK_CORE (the website's pin); $PACK_STATE"

# ---- classic tilesets: the website's pin of the private classic-tilesets repository, if it has one ----
# (website#262) The deploy fetches the pinned commit itself, after checking that this machine can read
# the private repository without a prompt, verifies its originals against its SHA256SUMS, and builds with
# --classic-tilesets <its folder of made sheets> --require-classic-tilesets, so the sheets can never drop
# out of the live Hub unnoticed. A website that pins none builds without them, as before.
CT_PIN=$(git -C "$web" show "$revision:sources.toml" 2>/dev/null | python3 -c '
import sys, tomllib
c = tomllib.loads(sys.stdin.read()).get("classic_tilesets")
if c is not None:
    print(" ".join(str(c.get(k) or "-").replace(" ", "_") for k in ("repo", "rev", "path")))' 2>/dev/null) ||
  guard_die "the website's sources.toml at $revision can't be read"
CT_DIR="" CT_REPO="" CT_REV="" CT_PATH="" CT_STATE="none (the website pins no classic tilesets)"
if [ -n "$CT_PIN" ]; then
  read -r CT_REPO CT_REV CT_PATH <<<"$CT_PIN"
  [ "$CT_REPO" != - ] || guard_die "the website's sources.toml at $revision pins classic tilesets with no repo"
  [[ "$CT_REV" =~ ^[a-f0-9]{40}$ ]] ||
    guard_die "the website's sources.toml at $revision pins classic tilesets with no full commit ([classic_tilesets] rev)"
  case "$CT_PATH" in -|/*|..|../*|*/..|*/../*) guard_die "the website's [classic_tilesets] path ($CT_PATH) must be a folder inside that repository" ;; esac
  CT_URL=${HUB_CLASSIC_TILESETS_URL:-$CT_REPO}
  # never a password prompt or a host-key question: a deploy must fail plainly instead
  ct_git() { GIT_TERMINAL_PROMPT=0 GIT_SSH_COMMAND="ssh -o BatchMode=yes" git "$@"; }
  ct_git ls-remote "$CT_URL" >/dev/null 2>&1 ||
    guard_die "this machine can't read $CT_REPO (the private classic tilesets the website pins) without a prompt.
  Give it read access (the GitHub account's git credentials, or a deploy key), or take the pin out of the website."
  git init -q --bare "$scratch/classic.git"
  ct_git -C "$scratch/classic.git" fetch -q "$CT_URL" "$CT_REV" 2>/dev/null ||
    guard_die "the pinned classic tilesets commit $CT_REV is not in $CT_REPO"
  mkdir "$scratch/classic"
  git -C "$scratch/classic.git" archive --format=tar "$CT_REV" | tar -x -C "$scratch/classic"
  bad=$(python3 - "$scratch/classic" <<'PY'
import hashlib, os, sys
root = sys.argv[1]
try:
    lines = open(os.path.join(root, "SHA256SUMS"), encoding="utf-8").read().splitlines()
except OSError:
    sys.exit(print("no SHA256SUMS"))
for line in lines:
    digest, name = line.split(None, 1)
    p = os.path.join(root, name.lstrip("*"))
    if not os.path.isfile(p) or hashlib.sha256(open(p, "rb").read()).hexdigest() != digest:
        print(name.lstrip("*"))
PY
)
  [ -z "$bad" ] || guard_die "classic tilesets $CT_REV: these originals don't match its SHA256SUMS: $(printf '%s' "$bad" | paste -sd' ' -)"
  [ -f "$scratch/classic/$CT_PATH/index.json" ] ||
    guard_die "classic tilesets $CT_REV has no $CT_PATH/index.json (are the made sheets committed there?)"
  CT_N=$(python3 -c 'import json, sys; print(len(json.load(open(sys.argv[1])).get("sheets") or []))' "$scratch/classic/$CT_PATH/index.json" 2>/dev/null) ||
    guard_die "classic tilesets $CT_REV: $CT_PATH/index.json is not readable JSON"
  CT_DIR=$scratch/classic/$CT_PATH
  CT_STATE="classic-tilesets $CT_REV, $CT_N sheet(s) in $CT_PATH (the website's pin; originals match SHA256SUMS)"
fi
echo "classic tilesets: $CT_STATE"

ADMIN_LIST=$(git -C "$web" ls-tree --name-only "$revision" admin-pages/ 2>/dev/null | sed 's#^admin-pages/##' | paste -sd' ' -)
if [ "$DRY" = 1 ]; then
  cat <<EOF

== DRY RUN: nothing was built or copied; the server was not contacted.
website   $revision  ($SOURCE_URL, main; CI passed)
routes    dare-zone $DARE_COMMIT  (origin/main: deploy/hub.caddy, deploy/install-hub.sh)
by        $GUARD_BY
classic   $CT_STATE

It would:
 1. build: python3 build.py --out <stage>/hub --oss-pack <pinned> --require-oss-pack$([ -z "$CT_DIR" ] || echo " --classic-tilesets <its $CT_PATH> --require-classic-tilesets"), in a clean
    export of $revision; oss-pack from oss-client $PACK_CLIENT and oss-core $PACK_CORE ($PACK_STATE)
 2. take the deploy lock; $([ "$FIRST" = 1 ] && echo "--first-deploy: refuse if $RECORD exists" || echo "refuse unless the commit contains the live one in $RECORD, and files changed by hand")
 3. copy the stage to /root/hub-deploy-<utc ts>/ and run deploy/install-hub.sh there: back up the
    Caddyfile and $HUB_DIR, install the Hub, route /, /index.html, /404.html, /packs/*, /create/*,
    /docs/*, /static/*, /sign-up/*, /sign-in/*, /settings/*, /zones/*, /download/*, /arenas/*, /features/*,
    /armory/*, /foundry/* (every path in hub.caddy's @hub list) to it in the subspacefoundation.com block
    (nothing else changes), reload Caddy,
    check the routes (and /fly.html, /arena/, /account/signup), rolling back by itself on failure;
    with it, the admin pages of $revision (${ADMIN_LIST:-none}) into the site service's
    SITE_ADMIN_PAGES folder (from /etc/site-service.env, else /srv/site-service/admin-pages; never
    under a folder Caddy serves), root:site-service 750/640, adding SITE_ADMIN_PAGES and
    SITE_ADMINS to that env file if missing (the admin list itself is never written)
 4. write $RECORD, with the admin pages' folder and hashes
DRY RUN: the checks pass; the deploy would go ahead as above.
EOF
  exit 0
fi

# ---- oss-pack, from the pinned commits (once per pin) ---------------------------------------------
if [ ! -x "$PACK_BIN" ]; then
  echo "== build oss-pack: oss-client $PACK_CLIENT, oss-core $PACK_CORE"
  git init -q --bare "$pack_src/core.git"
  git -C "$pack_src/core.git" fetch -q "$OSS_CORE_URL" "$PACK_CORE" 2>/dev/null ||
    guard_die "oss-core $PACK_CORE (pinned by oss-client $PACK_CLIENT) is not in $OSS_CORE_URL"
  mkdir -p "$pack_src/tree/oss-client" "$pack_src/tree/oss-core" "$OSS_PACK_CACHE"
  git -C "$pack_src/client.git" archive --format=tar "$PACK_CLIENT" | tar -x -C "$pack_src/tree/oss-client"
  git -C "$pack_src/core.git" archive --format=tar "$PACK_CORE" | tar -x -C "$pack_src/tree/oss-core"
  out=$pack_src/oss-pack
  if [ -n "${HUB_OSS_PACK_BUILD_CMD:-}" ]; then
    bash -c "$HUB_OSS_PACK_BUILD_CMD" _ "$pack_src/tree/oss-client" "$out"
  else
    (cd "$pack_src/tree/oss-client" && CARGO_TARGET_DIR=$OSS_PACK_CACHE/target cargo build -q --release --locked -p oss-pack) &&
      cp "$OSS_PACK_CACHE/target/release/oss-pack" "$out"
  fi || guard_die "building oss-pack from oss-client $PACK_CLIENT failed"
  [ -x "$out" ] || guard_die "the oss-pack build made no binary"
  mkdir -p "$(dirname "$PACK_BIN")"
  cp "$out" "$PACK_BIN.tmp" && mv -f "$PACK_BIN.tmp" "$PACK_BIN"
  echo "oss-pack: built $PACK_BIN"
fi

# ---- build, from that exact commit -----------------------------------------------------------
echo "== build $revision"
mkdir "$scratch/src"
git -C "$web" archive --format=tar "$revision" | tar -x -C "$scratch/src"
CT_ARGS=()
[ -z "$CT_DIR" ] || CT_ARGS=(--classic-tilesets "$CT_DIR" --require-classic-tilesets)
if [ -n "${HUB_BUILD_CMD:-}" ]; then
  CLASSIC_TILESETS=$CT_DIR OSS_PACK=$PACK_BIN bash -c "$HUB_BUILD_CMD" _ "$scratch/src" "$scratch/stage/hub"
else
  # (${a[@]+...}: an empty array under set -u, in macOS's bash 3.2)
  (cd "$scratch/src" && OSS_PACK=$PACK_BIN python3 build.py --out "$scratch/stage/hub" --oss-pack "$PACK_BIN" --require-oss-pack \
    ${CT_ARGS[@]+"${CT_ARGS[@]}"})
fi
for f in index.html 404.html packs/index.html create/index.html docs/index.html static/site.css; do
  [ -f "$scratch/stage/hub/$f" ] || guard_die "the build has no $f"
done
[ -z "$CT_DIR" ] || [ -f "$scratch/stage/hub/create/tiles/classic/index.json" ] ||
  guard_die "the website pins classic tilesets, but the build has no create/tiles/classic/index.json"
# unrouted <hub.caddy> <built Hub>: the build's top-level folders that @hub does not route as /<folder>/*
# (they would be the Foundation site's, so a 404), each as " <folder>/"
unrouted() {
  local paths d
  paths=" $(sed -n 's/^@hub path //p' "$1" | head -n 1) "
  for d in "$2"/*/; do
    [ -d "$d" ] || continue
    d=$(basename "$d")
    case $paths in *" /$d/* "*) ;; *) printf ' %s/' "$d" ;; esac
  done
}
missing=$(unrouted "$scratch/stage/deploy/hub.caddy" "$scratch/stage/hub")
[ -z "$missing" ] || guard_die "the build ships folder(s)$missing that dare-zone's deploy/hub.caddy (main $DARE_COMMIT)
  does not route: they would be 404s. Add /<folder> and /<folder>/* to its @hub list through a reviewed PR, then deploy."
# the private admin pages, from the same commit (an empty folder for a website without them)
mkdir "$scratch/stage/admin-pages"
# a symlinked folder would be followed on this machine, and its plain files would pass the check below
[ ! -L "$scratch/src/admin-pages" ] || guard_die "admin-pages at $revision is a symlink, not a folder; refusing"
if [ -d "$scratch/src/admin-pages" ]; then
  for f in "$scratch/src/admin-pages"/*; do
    [ -e "$f" ] || [ -L "$f" ] || continue
    # a symlink would ship whatever it points at on this machine
    [ ! -L "$f" ] && [ -f "$f" ] || guard_die "admin-pages/$(basename "$f") at $revision is not a plain file (a symlink or folder); refusing"
    cp "$f" "$scratch/stage/admin-pages/"
  done
fi
# and none of them, nor a line of their text, is in the public build (the website's build checks this
# too: check_no_admin_text)
leak=$(python3 - "$scratch/stage/admin-pages" "$scratch/stage/hub" <<'PY'
import os, sys
ap, hub = sys.argv[1:3]
lines, names = set(), set(os.listdir(ap))
for n in names:
    for l in open(os.path.join(ap, n), encoding="utf-8", errors="replace"):
        if len(l.strip()) >= 40:
            lines.add(l.strip())
for root, _, files in os.walk(hub):
    for f in files:
        p = os.path.join(root, f)
        text = open(p, encoding="utf-8", errors="replace").read() if f.endswith((".html", ".js", ".json", ".css", ".txt", ".md", ".xml")) else ""
        if f in names or any(l in text for l in lines):
            print(os.path.relpath(p, hub))
PY
)
[ -z "$leak" ] || guard_die "the build holds admin page text, which must never be public: $leak"
echo "admin pages: $(find "$scratch/stage/admin-pages" -type f -exec basename {} \; | sort | paste -sd' ' -)"
python3 - "$revision" "$SOURCE_URL" "$DARE_COMMIT" "$PACK_CLIENT" "$PACK_CORE" "$CT_REPO" "$CT_REV" "$CT_PATH" > "$scratch/stage/hub/deploy.json" <<'PY'
import json, sys
rev, url, dare, client, core, ct_repo, ct_rev, ct_path = sys.argv[1:9]
print(json.dumps({"website_repo": url, "website_commit": rev, "build": "python3 build.py",
                  "oss_pack": {"oss_client_commit": client, "oss_core_commit": core},
                  "classic_tilesets": {"repo": ct_repo, "commit": ct_rev, "path": ct_path} if ct_rev else None,
                  "routes": {"from": "dare-zone deploy/hub.caddy", "commit": dare}}, indent=2))
PY
echo "built: $(cd "$scratch/stage/hub" && find . -type f | wc -l | tr -d ' ') files"

# check_admin_pages: refuses when an admin page the live record lists differs on the server (a hand
# change), unless --force-rollback; an older record without "admin_pages" has nothing to check.
check_admin_pages() {
  local dir sums out
  dir=$(printf '%s' "$GUARD_LIVE_JSON" | python3 -c 'import json,sys; print((json.load(sys.stdin).get("admin_pages") or {}).get("dir", ""))')
  [ -n "$dir" ] || { echo "admin pages: the live record lists none"; return 0; }
  sums=$(printf '%s' "$GUARD_LIVE_JSON" | python3 -c '
import json, sys
for n, sha in sorted(json.load(sys.stdin)["admin_pages"].get("files", {}).items()):
    print(f"{sha}  {n}")')
  [ -n "$sums" ] || { echo "admin pages: none were live"; return 0; }
  # shellcheck disable=SC2016  # runs on the server
  if out=$(printf '%s\n' "$sums" | guard_remote bash -c 'cd "$1" && sha256sum -c - 2>&1 | grep -v ": OK$"; exit "${PIPESTATUS[0]}"' _ "$dir"); then
    echo "admin pages: all $(printf '%s\n' "$sums" | wc -l | tr -d ' ') are as deployed"
    return 0
  fi
  echo "These admin pages in $GUARD_HOST:$dir changed since the last recorded deploy (by hand?):" >&2
  printf '%s\n' "$out" | sed 's/^/  /' >&2
  [ "$GUARD_FORCE_ROLLBACK" = 1 ] && { echo "WARNING: --force-rollback given; overwriting them" >&2; return 0; }
  guard_die "the admin pages live are not what the record says. Get that change merged into the website and
  deployed through this script, or pass --force-rollback if overwriting it is intended."
}

# ---- lock, re-check, ship ------------------------------------------------------------------------
echo "== lock and check what is live"
guard_lock "Hub (deploy-hub.sh)"
if [ "$FIRST" = 1 ]; then
  guard_read_record "$RECORD"
  [ -z "$GUARD_LIVE_JSON" ] || guard_die "--first-deploy, but $GUARD_HOST:$RECORD exists:
$GUARD_LIVE_JSON"
  echo "first deploy: no Hub record yet"
else
  guard_check_ancestry "$RECORD"
  check_admin_pages
fi

REMOTE=$GUARD_BACKUP_ROOT/hub-deploy-$(date -u +%Y%m%d-%H%M%S)
echo "== copy to $GUARD_HOST:$REMOTE"
# shellcheck disable=SC2016  # runs on the server
COPYFILE_DISABLE=1 tar --no-xattrs -C "$scratch/stage" -cz hub deploy admin-pages |
  guard_remote bash -c 'mkdir -p "$1" && tar -C "$1" -xz --no-same-owner' _ "$REMOTE"
echo "== install"
guard_remote bash "$REMOTE/deploy/install-hub.sh" "$REMOTE"
GUARD_SHIPPED_DIR=$scratch/stage/hub
guard_write_record "$RECORD" hub
# shellcheck disable=SC2016  # runs on the server: the record gains the admin pages install-hub.sh put in place
guard_remote python3 -c '
import json, os, sys
rec_path, ap_path = sys.argv[1:3]
rec = json.load(open(rec_path))
rec["admin_pages"] = json.load(open(ap_path))
tmp = rec_path + ".tmp"
with open(tmp, "w") as f:
    json.dump(rec, f, indent=2); f.write("\n")
os.chmod(tmp, 0o644); os.replace(tmp, rec_path)' "$RECORD" "$REMOTE/admin-pages.json" ||
  guard_die "the deploy went out but adding the admin pages to $RECORD failed; add them by hand (deploy/live-record.sh)"
guard_unlock
echo "Deployed the Hub: website $revision, routes from dare-zone $DARE_COMMIT"
