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
# (the Hub's headers are copied from it: change both through reviewed PRs); a build without the Hub's pages;
# a deploy that drops live website commits or overwrites Hub files changed by hand; a deploy while another
# one runs (the server's deploy lock, shared with every Foundation deploy).
# Builds dist/ from that exact commit (python3 build.py --out, in a clean export), takes deploy/hub.caddy
# and deploy/install-hub.sh from dare-zone's origin/main (what is merged, not this checkout), copies them
# to the server and runs install-hub.sh there, which installs, checks the routes and rolls back by itself
# on failure. Then writes the live record.
#
# Test seams: HUB_SOURCE_URL (the website repo), HUB_BUILD_CMD (replaces `python3 build.py --out`;
# gets <export dir> <out dir>), HUB_DARE_DIR (the dare-zone repo whose origin/main ships the routes),
# HUB_DIR (the Hub on the server), DEPLOY_* (deploy/live-guard.sh).
set -euo pipefail
HERE=$(cd "$(dirname "$0")" && pwd)
# shellcheck source=deploy/live-guard.sh
. "$HERE/live-guard.sh"

SOURCE_URL=${HUB_SOURCE_URL:-https://github.com/subspace-foundation/website.git}
DARE=${HUB_DARE_DIR:-$(cd "$HERE/.." && pwd)}
HUB_DIR=${HUB_DIR:-/var/www/hub}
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
OUR_CSP=$(sed -n 's/^[[:space:]]*Content-Security-Policy "\(.*\)"$/\1/p' "$scratch/stage/deploy/hub.caddy" | head -n 1)
[ -n "$OUR_CSP" ] || guard_die "deploy/hub.caddy on dare-zone main sets no Content-Security-Policy"

# ---- the website commit: on main, CI passed, the same CSP ------------------------------------
web=$scratch/website.git
git init -q --bare "$web"
git -C "$web" remote add origin "$SOURCE_URL"
git -C "$web" fetch -q origin "$revision" 2>/dev/null || guard_die "$revision is not in $SOURCE_URL"
guard_use_commit "$web" origin "$revision"
guard_check_ci ci
WEB_CSP=$(git -C "$web" show "$revision:deploy/Caddyfile.snippet" 2>/dev/null |
  sed -n 's/^[[:space:]]*Content-Security-Policy "\(.*\)"$/\1/p' | head -n 1)
[ "$WEB_CSP" = "$OUR_CSP" ] || guard_die "the website's deploy/Caddyfile.snippet at $revision sets
  Content-Security-Policy \"${WEB_CSP:-none}\"
  but dare-zone's deploy/hub.caddy (main $DARE_COMMIT) sets
  Content-Security-Policy \"$OUR_CSP\".
  The Hub is served with the latter: bring them together through reviewed PRs, then deploy."
echo "CSP: the Hub's, as in the website's snippet"

if [ "$DRY" = 1 ]; then
  cat <<EOF

== DRY RUN: nothing was built or copied; the server was not contacted.
website   $revision  ($SOURCE_URL, main; CI passed)
routes    dare-zone $DARE_COMMIT  (origin/main: deploy/hub.caddy, deploy/install-hub.sh)
by        $GUARD_BY

It would:
 1. build: python3 build.py --out <stage>/hub, in a clean export of $revision
 2. take the deploy lock; $([ "$FIRST" = 1 ] && echo "--first-deploy: refuse if $RECORD exists" || echo "refuse unless the commit contains the live one in $RECORD, and files changed by hand")
 3. copy the stage to /root/hub-deploy-<utc ts>/ and run deploy/install-hub.sh there: back up the
    Caddyfile and $HUB_DIR, install the Hub, route /, /index.html, /404.html, /packs/*, /create/*,
    /docs/*, /static/*, /sign-up/*, /sign-in/*, /settings/*, /download/* to it in the subspacefoundation.com block
    (nothing else changes), reload Caddy,
    check the routes (and /fly.html, /arena/, /account/signup), rolling back by itself on failure
 4. write $RECORD
DRY RUN: the checks pass; the deploy would go ahead as above.
EOF
  exit 0
fi

# ---- build, from that exact commit -----------------------------------------------------------
echo "== build $revision"
mkdir "$scratch/src"
git -C "$web" archive --format=tar "$revision" | tar -x -C "$scratch/src"
if [ -n "${HUB_BUILD_CMD:-}" ]; then
  bash -c "$HUB_BUILD_CMD" _ "$scratch/src" "$scratch/stage/hub"
else
  (cd "$scratch/src" && python3 build.py --out "$scratch/stage/hub")
fi
for f in index.html 404.html packs/index.html create/index.html docs/index.html static/site.css; do
  [ -f "$scratch/stage/hub/$f" ] || guard_die "the build has no $f"
done
python3 - "$revision" "$SOURCE_URL" "$DARE_COMMIT" > "$scratch/stage/hub/deploy.json" <<'PY'
import json, sys
rev, url, dare = sys.argv[1:4]
print(json.dumps({"website_repo": url, "website_commit": rev, "build": "python3 build.py",
                  "routes": {"from": "dare-zone deploy/hub.caddy", "commit": dare}}, indent=2))
PY
echo "built: $(cd "$scratch/stage/hub" && find . -type f | wc -l | tr -d ' ') files"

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
fi

REMOTE=$GUARD_BACKUP_ROOT/hub-deploy-$(date -u +%Y%m%d-%H%M%S)
echo "== copy to $GUARD_HOST:$REMOTE"
# shellcheck disable=SC2016  # runs on the server
COPYFILE_DISABLE=1 tar --no-xattrs -C "$scratch/stage" -cz hub deploy |
  guard_remote bash -c 'mkdir -p "$1" && tar -C "$1" -xz --no-same-owner' _ "$REMOTE"
echo "== install"
guard_remote bash "$REMOTE/deploy/install-hub.sh" "$REMOTE"
GUARD_SHIPPED_DIR=$scratch/stage/hub
guard_write_record "$RECORD" hub
guard_unlock
echo "Deployed the Hub: website $revision, routes from dare-zone $DARE_COMMIT"
