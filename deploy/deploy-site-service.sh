#!/usr/bin/env bash
# Deploys the site service (subspace-foundation/site-service: accounts, My zones, the zone link, the
# central biller) to the Foundation server, the guarded way. Run from your Mac. See deploy/README.md,
# "Deploying safely" and "The site service".
#
#   deploy/deploy-site-service.sh --by '<session or branch label>' [--dry-run] [--first-deploy] [--force-rollback] <site-service full sha>
#
#   --by              who deploys; written in /srv/site-service/DEPLOYED.json (required)
#   --dry-run         runs the checks below, reads the live record and prints it against the new commit
#                     with every site-service commit between them, and what the deploy would do; builds
#                     nothing, takes no lock and changes nothing on the server
#   --first-deploy    there is no record yet (the binary live now was installed by hand): allowed only
#                     when the server has none
#   --force-rollback  deploy even if the live service has commits this one lacks, or its binary was
#                     changed by hand (lists them first)
#
# Refuses: a commit that is not on site-service's main; one whose CI did not pass (`test` on Linux and
# Windows, `docs`, `deny`; macOS is reported, not required: GitHub's macOS runners keep cancelling
# jobs); an oss-server.rev or oss-core.rev that is not a full commit; a deploy that drops live
# commits or overwrites a binary changed by hand; a deploy while another one runs (the server's deploy
# lock, shared with every Foundation deploy: refused at once, naming who holds it, never waited for).
# Builds the release binary for Linux x86-64 in Docker (rust:1-bookworm) from clean exports of that
# exact commit, with oss-server at its oss-server.rev and oss-core at that commit's oss-core.rev beside
# it, as the site service's CI does. Takes deploy/install-site-service.sh from dare-zone's origin/main
# (what is merged, not this checkout), copies it and the binary to the server and runs it there:
# it backs up the database (sqlite .backup) and the running binary, installs, restarts, checks
# /api/health (the new version) and the "admins loaded" log line, and rolls back by itself on
# failure (the binary, and the database too if the new version migrated it). Then writes the live
# record: the commit, its oss-server and oss-core, the version, the schema before and after, the
# backup, and the binary's sha256 (so a later deploy refuses one changed by hand).
#
# Test seams: SS_SOURCE_URL (the site-service repo), SS_OSS_SERVER_URL, SS_OSS_CORE_URL (where the
# pinned commits are fetched), SS_DARE_DIR (the dare-zone repo whose origin/main ships the installer),
# SS_DIR (the service's folder on the server, /srv/site-service), SS_BUILD_CMD (replaces the Docker
# build; gets <folder holding site-service, oss-server, oss-core> <out binary>), SS_CACHE
# (~/.cache/oss-linux, the build's target and registry), DEPLOY_* (deploy/live-guard.sh).
set -euo pipefail
HERE=$(cd "$(dirname "$0")" && pwd)
# shellcheck source=deploy/live-guard.sh
. "$HERE/live-guard.sh"

SOURCE_URL=${SS_SOURCE_URL:-https://github.com/subspace-foundation/site-service.git}
SERVER_URL=${SS_OSS_SERVER_URL:-https://github.com/subspace-foundation/oss-server.git}
CORE_URL=${SS_OSS_CORE_URL:-https://github.com/subspace-foundation/oss-core.git}
DARE=${SS_DARE_DIR:-$(cd "$HERE/.." && pwd)}
SS_DIR=${SS_DIR:-/srv/site-service}
CACHE=${SS_CACHE:-$HOME/.cache/oss-linux}
RECORD=$SS_DIR/DEPLOYED.json
GUARD_BRANCHES=main
CHECKS=("test (ubuntu-latest)" "test (windows-latest)" docs deny)
ADVISORY=("test (macos-latest)")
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
  { echo "usage: deploy-site-service.sh --by LABEL [--dry-run] [--first-deploy] [--force-rollback] FULL_SITE_SERVICE_COMMIT_SHA" >&2; exit 2; }
guard_need_by

scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT
pin() { grep -v '^#' | head -n 1 | tr -d '[:space:]'; }

# ---- the installer: what dare-zone's main has ------------------------------------------------
git -C "$DARE" fetch -q origin main || guard_die "git fetch origin main failed in $DARE"
DARE_COMMIT=$(git -C "$DARE" rev-parse refs/remotes/origin/main)
mkdir -p "$scratch/stage/deploy" "$scratch/stage/bin"
git -C "$DARE" show "$DARE_COMMIT:deploy/install-site-service.sh" > "$scratch/stage/deploy/install-site-service.sh" 2>/dev/null ||
  guard_die "dare-zone's origin/main ($DARE_COMMIT) has no deploy/install-site-service.sh: merge the site service's deploy first"

# ---- the commit: on main, CI passed, its pins ------------------------------------------------
repo=$scratch/site-service.git
git init -q --bare "$repo"
git -C "$repo" remote add origin "$SOURCE_URL"
git -C "$repo" fetch -q origin "$revision" 2>/dev/null || guard_die "$revision is not in $SOURCE_URL"
guard_use_commit "$repo" origin "$revision"
guard_check_ci "${CHECKS[@]}"
for name in "${ADVISORY[@]}"; do
  # shellcheck disable=SC2329,SC2317  # a local guard_die: an advisory check only notes its result
  if out=$( guard_die() { echo "note (not required): ${*%%;*}"; exit 0; }; guard_check_ci "$name" ); then
    case $out in note*) echo "$out" ;; *) echo "CI passed on $revision: $name (not required)" ;; esac
  fi
done
GUARD_CI="passed: ${CHECKS[*]}"
VERSION=$(git -C "$repo" show "$revision:Cargo.toml" 2>/dev/null | python3 -c '
import sys, tomllib
t = tomllib.loads(sys.stdin.read())
print((t.get("workspace", {}).get("package", {}) or t.get("package", {})).get("version", ""))') || VERSION=""
[ -n "$VERSION" ] || guard_die "site-service's Cargo.toml at $revision has no version"
OSS_SERVER=$(git -C "$repo" show "$revision:oss-server.rev" 2>/dev/null | pin) || OSS_SERVER=""
[[ "$OSS_SERVER" =~ ^[a-f0-9]{40}$ ]] || guard_die "site-service's oss-server.rev at $revision names no full oss-server commit"
srv=$scratch/oss-server.git
git init -q --bare "$srv"
git -C "$srv" fetch -q "$SERVER_URL" "$OSS_SERVER" 2>/dev/null || guard_die "oss-server $OSS_SERVER (site-service's pin) is not in $SERVER_URL"
OSS_CORE=$(git -C "$srv" show "$OSS_SERVER:oss-core.rev" 2>/dev/null | pin) || OSS_CORE=""
[[ "$OSS_CORE" =~ ^[a-f0-9]{40}$ ]] || guard_die "oss-server $OSS_SERVER has no oss-core.rev naming a full commit"
GUARD_CORE=$OSS_CORE
echo "site-service $VERSION at $revision; oss-server $OSS_SERVER; oss-core $OSS_CORE"

if [ "$DRY" = 1 ]; then
  # the live record, read only: what this deploy would replace, and the commits it would add or drop
  guard_read_record "$RECORD"
  echo
  echo "== DRY RUN: nothing was built or copied; no lock was taken; the server was only read ($RECORD)."
  if [ -z "$GUARD_LIVE_JSON" ]; then
    echo "live      (no record at $GUARD_HOST:$RECORD: the first deploy needs --first-deploy)"
  else
    live=$(guard_field commit)
    echo "live      $live  site-service $(printf '%s' "$GUARD_LIVE_JSON" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("version", "?"))') (by $(guard_field by), $(guard_field deployed_at))"
    if [ "$FIRST" = 1 ]; then echo "          --first-deploy, but a record exists: the deploy would be refused"; fi
    git -C "$repo" cat-file -e "$live^{commit}" 2>/dev/null || git -C "$repo" fetch -q origin "$live" 2>/dev/null || true
    if ! git -C "$repo" cat-file -e "$live^{commit}" 2>/dev/null; then
      echo "          the live commit is not in $SOURCE_URL: the deploy would be refused"
    elif [ "$live" = "$revision" ]; then
      echo "          the same commit: the deploy would reinstall it"
    elif git -C "$repo" merge-base --is-ancestor "$live" "$revision"; then
      echo "commits   $(git -C "$repo" rev-list --count "$live..$revision") new since the live one:"
      git -C "$repo" log --oneline --no-decorate "$live..$revision" | sed 's/^/  + /'
    else
      echo "commits   it would DROP these live commits (refused without --force-rollback):"
      git -C "$repo" log --oneline --no-decorate "$revision..$live" | sed 's/^/  - /'
      git -C "$repo" log --oneline --no-decorate "$live..$revision" | sed 's/^/  + /'
    fi
  fi
  cat <<EOF
new       $revision  site-service $VERSION ($SOURCE_URL, main; CI passed)
pins      oss-server $OSS_SERVER, oss-core $OSS_CORE
installer dare-zone $DARE_COMMIT  (origin/main: deploy/install-site-service.sh)
by        $GUARD_BY

It would:
 1. build the release binary for Linux x86-64 in Docker (rust:1-bookworm) from clean exports of
    site-service $revision, oss-server $OSS_SERVER and oss-core $OSS_CORE
 2. take the deploy lock (refused at once if another deploy holds it); $([ "$FIRST" = 1 ] && echo "--first-deploy: refuse if $RECORD exists" || echo "refuse unless the commit contains the live one in $RECORD, and a binary changed by hand")
 3. copy the binary and the installer to /root/site-service-deploy-<utc ts>/ and run
    deploy/install-site-service.sh there: back up the database (sqlite .backup) and the running
    binary to /root/backup-site-service-<ts>/, install the binary at $SS_DIR/site-service, restart
    site-service, check /api/health answers version $VERSION and the log says "admins loaded"; on a
    failure put the binary back (and the database, if it was migrated) and restart the old one
 4. write $RECORD
DRY RUN: the checks pass; the deploy would go ahead as above.
EOF
  exit 0
fi

# ---- build, from those exact commits -----------------------------------------------------------
echo "== build site-service $revision"
src=$scratch/src
mkdir -p "$src/site-service" "$src/oss-server" "$src/oss-core"
cre=$scratch/oss-core.git
git init -q --bare "$cre"
git -C "$cre" fetch -q "$CORE_URL" "$OSS_CORE" 2>/dev/null || guard_die "oss-core $OSS_CORE (oss-server's pin) is not in $CORE_URL"
git -C "$repo" archive --format=tar "$revision" | tar -x -C "$src/site-service"
git -C "$srv" archive --format=tar "$OSS_SERVER" | tar -x -C "$src/oss-server"
git -C "$cre" archive --format=tar "$OSS_CORE" | tar -x -C "$src/oss-core"
bin=$scratch/stage/bin/site-service
if [ -n "${SS_BUILD_CMD:-}" ]; then
  bash -c "$SS_BUILD_CMD" _ "$src" "$bin" || guard_die "the build failed"
else
  command -v docker >/dev/null || guard_die "the build needs Docker (it builds for Linux x86-64)"
  mkdir -p "$CACHE/site-service-target" "$CACHE/cargo-registry"
  docker run --rm --platform linux/amd64 -v "$src:/src" -v "$CACHE/site-service-target:/target" \
    -v "$CACHE/cargo-registry:/usr/local/cargo/registry" -e CARGO_TARGET_DIR=/target -w /src/site-service \
    rust:1-bookworm cargo build --release --locked -p site-service || guard_die "the build failed"
  cp "$CACHE/site-service-target/release/site-service" "$bin"
  python3 - "$bin" <<'PY' || guard_die "the build is not a Linux x86-64 program"
import sys
h = open(sys.argv[1], "rb").read(20)
sys.exit(not (h[:4] == b"\x7fELF" and h[4] == 2 and int.from_bytes(h[18:20], "little") == 62))
PY
fi
[ -f "$bin" ] && [ -x "$bin" ] || guard_die "the build made no site-service binary"
echo "built: $(shasum -a 256 "$bin" | cut -d' ' -f1)  site-service $VERSION"

# ---- lock, re-check, ship ------------------------------------------------------------------------
echo "== lock and check what is live"
guard_lock "site service (deploy-site-service.sh)"
if [ "$FIRST" = 1 ]; then
  guard_read_record "$RECORD"
  [ -z "$GUARD_LIVE_JSON" ] || guard_die "--first-deploy, but $GUARD_HOST:$RECORD exists:
$GUARD_LIVE_JSON"
  echo "first deploy: no site-service record yet"
else
  guard_check_ancestry "$RECORD"
fi

REMOTE=$GUARD_BACKUP_ROOT/site-service-deploy-$(date -u +%Y%m%d-%H%M%S)
echo "== copy to $GUARD_HOST:$REMOTE"
# shellcheck disable=SC2016  # runs on the server
COPYFILE_DISABLE=1 tar --no-xattrs -C "$scratch/stage" -cz bin deploy |
  guard_remote bash -c 'mkdir -p "$1" && tar -C "$1" -xz --no-same-owner' _ "$REMOTE"
echo "== install"
guard_remote bash "$REMOTE/deploy/install-site-service.sh" "$REMOTE" "$VERSION"
GUARD_SHIPPED_DIR=$scratch/stage/bin
guard_write_record "$RECORD" site-service
# shellcheck disable=SC2016  # runs on the server: the record gains the pins and what the install saw
guard_remote python3 -c '
import json, os, sys
rec_path, inst_path, server, version = sys.argv[1:5]
rec = json.load(open(rec_path))
rec["oss_server_commit"] = server
rec["version"] = version
rec["install"] = json.load(open(inst_path))
tmp = rec_path + ".tmp"
with open(tmp, "w") as f:
    json.dump(rec, f, indent=2); f.write("\n")
os.chmod(tmp, 0o644); os.replace(tmp, rec_path)' "$RECORD" "$REMOTE/install.json" "$OSS_SERVER" "$VERSION" ||
  guard_die "the deploy went out but adding the install's details to $RECORD failed; add them by hand (deploy/live-record.sh)"
guard_unlock
echo "Deployed the site service: $VERSION at $revision (oss-server $OSS_SERVER, oss-core $OSS_CORE)"
