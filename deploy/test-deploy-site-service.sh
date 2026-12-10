#!/bin/bash
# Test harness for deploy/deploy-site-service.sh and deploy/install-site-service.sh. No server, no
# network, no root, no Docker: throwaway git repos stand in for site-service, oss-server, oss-core and
# dare-zone's origin; temp dirs for the server; a fake ssh runs the server side locally; a fake gh
# answers the CI gate; stubs play systemctl, journalctl and curl; a real sqlite3 database is backed
# up, migrated and put back. The "binary" is a script the fake build writes, whose behaviour (its
# version, a migration, no health answer, no "admins loaded" line) comes from the commit it is
# built from, so each case deploys a real commit.
#   deploy/test-deploy-site-service.sh        (exit 0 = all cases passed; needs sqlite3)
set -uo pipefail
REPO=$(cd "$(dirname "$0")/.." && pwd)
command -v sqlite3 >/dev/null || { echo "test-deploy-site-service.sh needs sqlite3 on PATH" >&2; exit 1; }
H=$(mktemp -d "${TMPDIR:-/tmp}/ss-test.XXXXXX")
SRV=$H/server
export FAKE=$H/fake
SSD=$SRV/srv/site-service
mkdir -p "$SRV"/{etc,root,lock} "$SSD/data" "$FAKE" "$H/stubs" "$H/ci"
fail=0 n=0
HOLDER=""
trap '[ -z "$HOLDER" ] || kill "$HOLDER" 2>/dev/null; rm -rf "$H"' EXIT

# ---- the server: the service as installed by hand (invented values) --------------------------
DB=$SSD/data/site.db
sqlite3 "$DB" "CREATE TABLE accounts(id INTEGER PRIMARY KEY, name TEXT); INSERT INTO accounts(name) VALUES ('invented-pilot'); PRAGMA user_version = 8;"
chmod 640 "$DB"
printf 'SITE_LISTEN=127.0.0.1:8480\nSITE_DATABASE=%s\nSITE_ADMINS=%s\n' "$DB" "$SRV/etc/site-service.admins" > "$SRV/etc/site-service.env"
: > "$SRV/etc/site-service.admins"
# the fake site service: `<binary> fake-start` is what systemctl's stub runs
fake_binary() {  # fake_binary <out> <version> <behaviour> [built-with]
  cat > "$1" <<EOF
#!/bin/bash
# fake site-service $2 built-with: ${4:-by hand}
VERSION='$2' BEHAVIOUR='$3'
db=\$(sed -n 's/^SITE_DATABASE=//p' "\$SS_ENV_FILE" | tail -n 1)
case " \$BEHAVIOUR " in *" migrate "*) v=\${BEHAVIOUR#*migrate }; v=\${v%% *}; sqlite3 "\$db" "PRAGMA user_version = \$v; INSERT INTO accounts(name) VALUES ('written by \$VERSION');" ;; esac
case " \$BEHAVIOUR " in *" no-health "*) ;; *) printf '{"ok": true, "version": "%s"}' "\$VERSION" > "\$FAKE/health" ;; esac
case " \$BEHAVIOUR " in *" no-admins "*) echo "site-service \$VERSION listening" >> "\$FAKE/journal" ;;
  *) printf 'site-service %s listening\nadmins loaded (names resolved to these account ids until the file is next read)\n' "\$VERSION" >> "\$FAKE/journal" ;; esac
EOF
  chmod 755 "$1"
}
fake_binary "$SSD/site-service" 0.0.9 "" ; cp "$SSD/site-service" "$H/by-hand-binary"

# ---- stubs (server side) ------------------------------------------------------------------------
cat > "$H/stubs/systemctl" <<'S'
#!/bin/bash
echo "systemctl $*" >> "$FAKE/calls"
case "$1" in
  show) echo "ExecStart={ path=$(cat "$FAKE/exec-path" 2>/dev/null || echo "$SS_DIR/site-service") ; argv[]=x ; ignore_errors=no }" ;;
  is-active) echo active ;;
  stop) rm -f "$FAKE/health" ;;
  start|restart) rm -f "$FAKE/health"; echo "-- start" >> "$FAKE/journal"; "$SS_DIR/site-service" fake-start ;;
esac
S
# journalctl: the lines since the last start (what --since the restart shows)
cat > "$H/stubs/journalctl" <<'S'
#!/bin/bash
awk '/^-- start$/ { n = NR } { l[NR] = $0 } END { for (i = n + 1; i <= NR; i++) print l[i] }' "$FAKE/journal" 2>/dev/null
S
cat > "$H/stubs/curl" <<'S'
#!/bin/bash
[ -f "$FAKE/health" ] || exit 7
cat "$FAKE/health"
S
cat > "$H/stubs/flock" <<'EOF'
#!/bin/bash
[ "$1" = -n ] && shift
if [[ "$1" =~ ^[0-9]+$ ]]; then
  exec python3 -c 'import fcntl,sys; fcntl.flock(int(sys.argv[1]), fcntl.LOCK_EX|fcntl.LOCK_NB)' "$1" 2>/dev/null
fi
f=$1; shift
exec python3 -c '
import fcntl,os,subprocess,sys
fd=os.open(sys.argv[1], os.O_WRONLY|os.O_CREAT|os.O_APPEND, 0o644)
try: fcntl.flock(fd, fcntl.LOCK_EX|fcntl.LOCK_NB)
except OSError: sys.exit(1)
sys.exit(subprocess.call(sys.argv[2:]))' "$f" "$@"
EOF
printf '#!/bin/bash\nexit 0\n' > "$H/stubs/sleep"   # the health and log waits, without waiting
if command -v sha256sum >/dev/null; then ln -s "$(command -v sha256sum)" "$H/stubs/sha256sum"
else printf '#!/bin/bash\nexec shasum -a 256 "$@"\n' > "$H/stubs/sha256sum"; fi
chmod +x "$H/stubs/"*
SRVENV="PATH=$H/stubs:\$PATH TMPDIR=$H/srvtmp FAKE=$FAKE DEPLOY_LOCK_FILE=$SRV/lock/deploy.lock SS_DIR=$SSD \
SS_ENV_FILE=$SRV/etc/site-service.env SS_BACKUP_ROOT=$SRV/root SS_HEALTH_WAIT=3 SS_BIN_OWNER=$(id -un):$(id -gn) SS_KEEP_BACKUPS=3"
cat > "$H/fakessh" <<EOF
#!/bin/bash
shift   # host
export $SRVENV
mkdir -p "\$TMPDIR"
exec bash -c "\$1"
EOF
chmod +x "$H/fakessh"

# fake GitHub: every check passed and macOS was cancelled, unless $H/ci/<sha> says otherwise
printf 'test (ubuntu-latest)\tsuccess\ntest (windows-latest)\tsuccess\ntest (macos-latest)\tcancelled\ndocs\tsuccess\ndeny\tsuccess\n' > "$H/ci/default"
cat > "$H/fakegh" <<EOF
#!/bin/bash
p=\$2; sha=\${p#*/commits/}; sha=\${sha%%/*}
case \$p in */status) exit 0 ;; esac
f="$H/ci/\$sha"; [ -f "\$f" ] || f="$H/ci/default"; cat "\$f"
EOF
chmod +x "$H/fakegh"

# ---- repos ----------------------------------------------------------------------------------------
mkrepo() { git init -q --bare "$H/origin/$1.git" && git clone -q "$H/origin/$1.git" "$H/src/$1" 2>/dev/null &&
  git -C "$H/src/$1" config user.email t@example.invalid && git -C "$H/src/$1" config user.name t &&
  git -C "$H/src/$1" checkout -q -b main; }
push() { git -C "$H/src/$1" add -A && git -C "$H/src/$1" commit -qm "$2" && git -C "$H/src/$1" push -q origin "${3:-main}"; git -C "$H/src/$1" rev-parse HEAD; }
mkdir -p "$H/origin" "$H/src"
mkrepo dare-zone; D=$H/src/dare-zone; mkdir -p "$D/deploy"
echo "no installer yet" > "$D/README"; DZ0=$(push dare-zone "before the installer")
mkrepo oss-core; echo "core one" > "$H/src/oss-core/MARK"; CORE1=$(push oss-core core)
mkrepo oss-server; echo "server one" > "$H/src/oss-server/MARK"; printf '# the oss-core commit\n%s\n' "$CORE1" > "$H/src/oss-server/oss-core.rev"; SERVER1=$(push oss-server server)
mkrepo site-service; S=$H/src/site-service
release() {  # release <version> <behaviour> <message>: a site-service commit on main
  printf '[workspace]\nmembers = ["crates/*"]\n\n[workspace.package]\nversion = "%s"\nedition = "2024"\n' "$1" > "$S/Cargo.toml"
  printf '%s\n# the oss-server commit\n' "$SERVER1" > "$S/oss-server.rev"
  echo "$2" > "$S/fake.conf"
  push site-service "$3"
}
SS1=$(release 0.1.0 "" "site-service 0.1.0")
cat > "$H/fakebuild" <<EOF
#!/bin/bash
# gets <folder with site-service, oss-server, oss-core> <out>
src=\$1
v=\$(sed -n 's/^version = "\(.*\)"/\1/p' "\$src/site-service/Cargo.toml")
$(declare -f fake_binary)
fake_binary "\$2" "\$v" "\$(cat "\$src/site-service/fake.conf")" "\$(cat "\$src/oss-server/MARK") + \$(cat "\$src/oss-core/MARK")"
echo built >> "\$FAKE/builds"
EOF
chmod +x "$H/fakebuild"

export DEPLOY_SSH=$H/fakessh DEPLOY_HOST=fake DEPLOY_LOCK_FILE=$SRV/lock/deploy.lock DEPLOY_BACKUP_ROOT=$SRV/root \
  DEPLOY_LOCK_WAIT=5 DEPLOY_GH=$H/fakegh SS_SOURCE_URL=$H/origin/site-service.git SS_OSS_SERVER_URL=$H/origin/oss-server.git \
  SS_OSS_CORE_URL=$H/origin/oss-core.git SS_DARE_DIR=$D SS_DIR=$SSD SS_BUILD_CMD="bash $H/fakebuild \"\$1\" \"\$2\""
DS=(bash "$REPO/deploy/deploy-site-service.sh")
REC=$SSD/DEPLOYED.json

LAST_OUT=""
expect() {
  local want=$1 pat=$2 name=$3; shift 4
  n=$((n + 1))
  local out rc
  out=$("$@" 2>&1); rc=$?
  LAST_OUT=$out
  local got=ok; [ $rc -eq 0 ] || got=refused
  if [ "$got" = "$want" ] && { [ -z "$pat" ] || grep -q -- "$pat" <<<"$out"; }; then
    echo "ok   $n $name"
  else
    echo "FAIL $n $name (wanted $want${pat:+ + /$pat/}, got $got rc=$rc)"; sed 's/^/     | /' <<<"$out"; fail=1
  fi
}
check() {
  n=$((n + 1))
  if eval "$2" 2>/dev/null; then echo "ok   $n $1"; else echo "FAIL $n $1 ($2)"; sed 's/^/     | /' <<<"$LAST_OUT" | tail -n 15; fail=1; fi
}
field() { python3 -c 'import json,sys; v=json.load(open(sys.argv[1])); [v := v[k] for k in sys.argv[2].split("|")]; print(v)' "$1" "$2" 2>/dev/null; }
schema() { sqlite3 "$DB" 'PRAGMA user_version;'; }
sum() { shasum -a 256 "$1" | cut -d' ' -f1; }
srv_snapshot() { (cd "$SRV" && find . -type f ! -path './lock/*' | sort | xargs shasum -a 256); }

echo "## refusals before anything changes"
before=$(srv_snapshot)
expect refused "say who deploys" "no --by"                                     -- "${DS[@]}" "$SS1"
expect refused "usage:" "a short sha"                                          -- "${DS[@]}" --by t1 "${SS1:0:7}"
expect refused "has no deploy/install-site-service.sh" "dare-zone main without the installer" -- "${DS[@]}" --by t1 --dry-run "$SS1"
cp "$REPO/deploy/install-site-service.sh" "$D/deploy/"; DZ1=$(push dare-zone installer)
expect ok "DRY RUN: the checks pass" "dry run passes"                          -- "${DS[@]}" --by t1 --dry-run "$SS1"
check "dry run names the commit, its version and pins, and the installer's dare-zone commit" 'grep -q "$SS1" <<<"$LAST_OUT" && grep -q "site-service 0.1.0" <<<"$LAST_OUT" && grep -q "$SERVER1" <<<"$LAST_OUT" && grep -q "$CORE1" <<<"$LAST_OUT" && grep -q "$DZ1" <<<"$LAST_OUT"'
check "dry run says there is no live record yet" 'grep -q "no record at .*--first-deploy" <<<"$LAST_OUT"'
check "macOS cancelled is noted, not required" 'grep -q "note (not required).*test (macos-latest)" <<<"$LAST_OUT"'
check "dry run built nothing and changed nothing on the server" '[ ! -e "$FAKE/builds" ] && [ "$before" = "$(cd "$SRV" && find . -type f ! -path "./lock/*" | sort | xargs shasum -a 256)" ]'
git -C "$S" switch -q -c side; echo side > "$S/side"; SIDE=$(push site-service side side); git -C "$S" switch -q main
expect refused "is not on origin's integration branch" "a commit not on site-service main" -- "${DS[@]}" --by t1 --dry-run "$SIDE"
printf 'test (ubuntu-latest)\tfailure\ntest (windows-latest)\tsuccess\ndocs\tsuccess\ndeny\tsuccess\n' > "$H/ci/$SS1"
expect refused "CI check 'test (ubuntu-latest)' did not pass" "a commit whose Linux tests failed" -- "${DS[@]}" --by t1 --dry-run "$SS1"
printf 'test (ubuntu-latest)\tsuccess\ntest (windows-latest)\tsuccess\ndocs\tpending\ndeny\tsuccess\n' > "$H/ci/$SS1"
expect refused "CI check 'docs' is still running" "a commit whose docs check is still running" -- "${DS[@]}" --by t1 --dry-run "$SS1"
printf 'test (ubuntu-latest)\tsuccess\ntest (windows-latest)\tsuccess\ndocs\tsuccess\n' > "$H/ci/$SS1"
expect refused "CI check 'deny' has not run" "a commit whose deny check never ran" -- "${DS[@]}" --by t1 --dry-run "$SS1"
rm "$H/ci/$SS1"
echo "not a commit" > "$S/oss-server.rev"; git -C "$S" add -A; git -C "$S" commit -qm "a bad pin"; git -C "$S" push -q origin main; BADPIN=$(git -C "$S" rev-parse HEAD)
expect refused "names no full oss-server commit" "an oss-server.rev that is not a commit" -- "${DS[@]}" --by t1 --dry-run "$BADPIN"
printf '%040d\n' 0 > "$S/oss-server.rev"; git -C "$S" add -A; git -C "$S" commit -qm "a pin oss-server lacks"; git -C "$S" push -q origin main; NOSERVER=$(git -C "$S" rev-parse HEAD)
expect refused "is not in" "an oss-server pin oss-server doesn't have"          -- "${DS[@]}" --by t1 --dry-run "$NOSERVER"
SS2=$(release 0.2.0 "" "site-service 0.2.0")
expect refused "no live record at" "no record and no --first-deploy"           -- "${DS[@]}" --by t1 "$SS2"
check "a refused deploy changed nothing on the server" '[ "$(cat "$SSD/site-service")" = "$(cat "$H/by-hand-binary")" ] && [ ! -e "$REC" ] && [ "$(schema)" = 8 ]'

echo "## the deploy lock: refused at once, never waited for"
python3 -c '
import fcntl, os, sys, time
p = sys.argv[1]
fd = os.open(p, os.O_WRONLY | os.O_CREAT | os.O_APPEND, 0o644)
fcntl.flock(fd, fcntl.LOCK_EX)
open(p + ".who", "w").write("another-session | Hub (deploy-hub.sh) | main abc | since now\n")
time.sleep(60)' "$SRV/lock/deploy.lock" &
HOLDER=$!
for _ in 1 2 3 4 5 6 7 8 9 10; do [ -s "$SRV/lock/deploy.lock.who" ] && break; sleep 0.2; done
t0=$(date +%s)
expect refused "another deploy is running.*" "a held lock refuses"           -- "${DS[@]}" --by t1 --first-deploy "$SS2"
check "it names who holds it" 'grep -q "another-session | Hub (deploy-hub.sh)" <<<"$LAST_OUT"'
t1=$(date +%s)
check "and refuses at once (no waiting)" '[ $(('"$t1"' - '"$t0"')) -le 4 ]'
kill "$HOLDER" 2>/dev/null; wait "$HOLDER" 2>/dev/null; HOLDER=""; rm -f "$SRV/lock/deploy.lock.who"
check "nothing changed while it was held" '[ "$(cat "$SSD/site-service")" = "$(cat "$H/by-hand-binary")" ] && [ ! -e "$REC" ]'

echo "## installer refusals"
mkdir -p "$H/stage/bin"; fake_binary "$H/stage/bin/site-service" 0.2.0 ""
expect refused "no deploy holds" "the installer refuses outside a deploy"     -- env FAKE="$FAKE" PATH="$H/stubs:$PATH" DEPLOY_LOCK_FILE="$SRV/lock/deploy.lock" SS_DIR="$SSD" SS_ENV_FILE="$SRV/etc/site-service.env" SS_BACKUP_ROOT="$SRV/root" bash "$REPO/deploy/install-site-service.sh" "$H/stage" 0.2.0
check "and changed nothing" '[ "$(cat "$SSD/site-service")" = "$(cat "$H/by-hand-binary")" ] && [ -z "$(ls "$SRV/root")" ]'
echo /usr/local/bin/someone-elses > "$FAKE/exec-path"
expect refused "runs '/usr/local/bin/someone-elses', not" "a unit that runs another binary" -- "${DS[@]}" --by t1 --first-deploy "$SS2"
rm "$FAKE/exec-path"
check "and nothing changed (no backup either)" '[ "$(cat "$SSD/site-service")" = "$(cat "$H/by-hand-binary")" ] && [ -z "$(find "$SRV/root" -name "backup-site-service-*")" ] && [ ! -e "$REC" ]'
cp "$SRV/etc/site-service.env" "$H/env.keep"; sed -i.bak 's#^SITE_DATABASE=.*#SITE_DATABASE=:memory:#' "$SRV/etc/site-service.env"; rm -f "$SRV/etc/site-service.env.bak"
expect refused "not a file path" "a database that isn't a file"              -- "${DS[@]}" --by t1 --first-deploy "$SS2"
cp "$H/env.keep" "$SRV/etc/site-service.env"

echo "## first deploy"
expect ok "The site service runs 0.2.0" "--first-deploy installs the new binary" -- "${DS[@]}" --by t2 --first-deploy "$SS2"
check "the binary is the build of that commit, with oss-server and oss-core at their pins" 'grep -q "fake site-service 0.2.0 built-with: server one + core one" "$SSD/site-service"'
check "it was restarted, and the health check saw the new version" 'grep -q "systemctl restart site-service" "$FAKE/calls" && grep -q "health: .*0.2.0" <<<"$LAST_OUT"'
check "the admins check saw \"admins loaded\"" 'grep -q "admins: loaded" <<<"$LAST_OUT"'
B1=$(cat "$SRV/root/backup-site-service-latest")
check "the backup holds the database and the binary as they were" '[ "$(sqlite3 "$B1/site.db" "PRAGMA user_version;")" = 8 ] && [ "$(sqlite3 "$B1/site.db" "SELECT name FROM accounts;")" = invented-pilot ] && cmp -s "$B1/site-service" "$H/by-hand-binary"'
mode() { stat -c %a "$1" 2>/dev/null || stat -f %Lp "$1"; }
check "only root can read the backup: folder 700, database 600" '[ "$(mode "$B1")" = 700 ] && [ "$(mode "$B1/site.db")" = 600 ]'
check "the old binary is kept as site-service.prev, as the RUNBOOK does" 'cmp -s "$SSD/site-service.prev" "$H/by-hand-binary"'
check "the record: commit, by, version, pins, the binary hash, the schema" '[ "$(field "$REC" commit)" = "$SS2" ] && [ "$(field "$REC" by)" = t2 ] && [ "$(field "$REC" version)" = 0.2.0 ] && [ "$(field "$REC" oss_server_commit)" = "$SERVER1" ] && [ "$(field "$REC" core_commit)" = "$CORE1" ] && [ "$(field "$REC" "files|./site-service")" = "$(sum "$SSD/site-service")" ] && [ "$(field "$REC" "install|schema_before")" = 8 ] && [ "$(field "$REC" "install|migrated")" = False ]'
check "the record names the CI it required" 'grep -q "passed: test (ubuntu-latest) test (windows-latest) docs deny" "$REC"'
expect refused "--first-deploy, but" "--first-deploy again"                    -- "${DS[@]}" --by t2 --first-deploy "$SS2"

echo "## a deploy that migrates"
SS3=$(release 0.3.0 "migrate 9" "site-service 0.3.0: schema 9")
expect ok "DRY RUN: the checks pass" "dry run of the next commit"              -- "${DS[@]}" --by t3 --dry-run "$SS3"
check "dry run shows the live record against the new commit, and the commits between" 'grep -q "^live      $SS2  site-service 0.2.0 (by t2" <<<"$LAST_OUT" && grep -q "^new       $SS3  site-service 0.3.0" <<<"$LAST_OUT" && grep -q "new since the live one" <<<"$LAST_OUT" && grep -q "+ .* site-service 0.3.0: schema 9" <<<"$LAST_OUT" && ! grep -q "+ .* site-service 0.2.0$" <<<"$LAST_OUT"'
expect ok "The site service runs 0.3.0" "a newer commit deploys"              -- "${DS[@]}" --by t3 "$SS3"
check "it migrated, and the record says so" '[ "$(schema)" = 9 ] && [ "$(field "$REC" "install|migrated")" = True ] && [ "$(field "$REC" "install|schema_after")" = 9 ] && [ "$(field "$REC" previous_commit)" = "$SS2" ]'
check "its backup holds the database before the migration" '[ "$(sqlite3 "$(cat "$SRV/root/backup-site-service-latest")/site.db" "PRAGMA user_version;")" = 8 ]'
expect refused "DROP these live commits" "an older commit"                     -- "${DS[@]}" --by t3 "$SS2"
expect ok "it would DROP these live commits" "a dry run of an older commit lists what it would drop" -- "${DS[@]}" --by t3 --dry-run "$SS2"
check "the dry run lists the dropped commit" 'grep -q "  - .* site-service 0.3.0: schema 9" <<<"$LAST_OUT"'
cp "$SSD/site-service" "$H/live3"; echo "# by hand" >> "$SSD/site-service"
expect refused "changed since the last recorded deploy" "a binary changed by hand" -- "${DS[@]}" --by t3 "$SS3"
cp "$H/live3" "$SSD/site-service"

echo "## failures roll back"
SS4=$(release 0.4.0 "migrate 10 no-health" "site-service 0.4.0: migrates, never answers")
rec_before=$(cat "$REC")
expect refused "did not answer ok with version 0.4.0" "a version that never answers health" -- "${DS[@]}" --by t4 "$SS4"
check "the old binary is back, and answers again" 'cmp -s "$SSD/site-service" "$H/live3" && grep -q "rolled back: the previous site service answers" <<<"$LAST_OUT" && grep -q "0.3.0" "$FAKE/health"'
check "the database is put back: schema 9 again, and the row the new version wrote is gone" '[ "$(schema)" = 9 ] && ! sqlite3 "$DB" "SELECT name FROM accounts;" | grep -q "0.4.0" && sqlite3 "$DB" "SELECT name FROM accounts;" | grep -q invented-pilot'
check "with its owner and mode as before" '[ "$(mode "$DB")" = 640 ]'
check "the record still says 0.3.0" '[ "$(cat "$REC")" = "$rec_before" ]'
SS5=$(release 0.5.0 "no-admins" "site-service 0.5.0: no admins line")
expect refused "no \"admins loaded\" line" "a version whose log has no \"admins loaded\" line" -- "${DS[@]}" --by t5 "$SS5"
check "rolled back: the binary is 0.3.0's, the database untouched (it was not migrated)" 'cmp -s "$SSD/site-service" "$H/live3" && [ "$(schema)" = 9 ] && grep -q "0.3.0" "$FAKE/health" && ! grep -q "migrated the database" <<<"$LAST_OUT"'
sed -i.bak '/^SITE_ADMINS=/d' "$SRV/etc/site-service.env"; rm -f "$SRV/etc/site-service.env.bak"
expect ok "admins: not set" "without SITE_ADMINS the admins line is not required" -- "${DS[@]}" --by t5 "$SS5"
cp "$H/env.keep" "$SRV/etc/site-service.env"
check "only the newest 3 backups are kept" '[ "$(find "$SRV/root" -maxdepth 1 -type d -name "backup-site-service-*" | wc -l | tr -d " ")" = 3 ]'

echo
if [ "$fail" = 0 ]; then echo "all $n cases passed"; else echo "FAILED"; exit 1; fi
