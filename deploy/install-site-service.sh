#!/usr/bin/env bash
# Installs a new site-service binary. Runs ON the server as root, under the deploy lock;
# deploy/deploy-site-service.sh copies a staging folder there and calls this. It refuses to run
# outside a deploy.
#
#   install-site-service.sh <stageDir> <version>     (stageDir/bin/site-service = the new binary;
#                                                     version = what its /api/health must answer)
#
#  1. checks, before anything changes: the staged binary is a plain executable file; the site-service
#     unit runs $SS_DIR/site-service; /etc/site-service.env names a SITE_DATABASE file that exists;
#     sqlite3 is there
#  2. backs up the database (sqlite3 .backup: a consistent copy while the service runs) and the
#     running binary to /root/backup-site-service-<utc timestamp>[-<n>]/ (700; the database copy
#     600: it holds email addresses and password hashes), and notes the schema (PRAGMA user_version)
#  3. installs the binary (built beside it, then one rename; the old one also kept as
#     site-service.prev, as the site service's RUNBOOK does) and restarts site-service
#  4. checks: the unit is active, /api/health answers {"ok": true, "version": <version>} (within
#     SS_HEALTH_WAIT seconds), and, when SITE_ADMINS is set, the log since the restart says "admins
#     loaded" (a bad admin file stops the service at start)
#  Any failure after step 2: the service is stopped, the old binary put back and, if the new one
#  migrated the database (its schema changed), the backup put back too (anything written since is
#  lost), then the old one is started and checked. stageDir/install.json says what happened, for the
#  record. After a good install only the newest SS_KEEP_BACKUPS (5) backups are kept.
#
# Rollback by hand (prints the commands too): systemctl stop site-service; cp $B/site-service
# /srv/site-service/site-service; if the schema changed: rm -f <db>-wal <db>-shm; cp $B/site.db <db>
# (keep its owner: chown site-service:site-service <db>); systemctl start site-service.
#
# Test seams (production defaults): DEPLOY_LOCK_CHECK, DEPLOY_LOCK_FILE, SS_DIR, SS_ENV_FILE,
# SS_UNIT, SS_BACKUP_ROOT, SS_HEALTH_URL (else http://<SITE_LISTEN>/api/health), SS_HEALTH_WAIT,
# SS_BIN_OWNER (chown's user:group for the binary) and SS_KEEP_BACKUPS.
set -Eeuo pipefail
stage=$(cd "${1:?usage: install-site-service.sh STAGE_DIR VERSION}" && pwd)
want=${2:?usage: install-site-service.sh STAGE_DIR VERSION}
SS_DIR=${SS_DIR:-/srv/site-service}
BIN=$SS_DIR/site-service
ENV_FILE=${SS_ENV_FILE:-/etc/site-service.env}
UNIT=${SS_UNIT:-site-service}
BACKUP_ROOT=${SS_BACKUP_ROOT:-/root}
WAIT=${SS_HEALTH_WAIT:-30}
OWNER=${SS_BIN_OWNER:-root:root}
keep=${SS_KEEP_BACKUPS:-5}

die() { echo "install-site-service: $*" >&2; exit 1; }
# backup folders, newest first: by their timestamp, then by the -<n> suffix as a number (-10 after -9)
newest_first() {
  awk '{ n = $0; sub(/.*\//, "", n); s = 0; if (match(n, /-[0-9]+$/)) { s = substr(n, RSTART + 1); n = substr(n, 1, RSTART - 1) }
         print n "\t" s "\t" $0 }' | sort -t "$(printf '\t')" -k1,1r -k2,2nr | cut -f 3-
}
[[ $keep =~ ^[0-9]+$ ]] && [ "$((10#$keep))" -ge 1 ] || die "SS_KEEP_BACKUPS must be a whole number of 1 or more, not '$keep'"
keep=$((10#$keep))
[[ $WAIT =~ ^[0-9]+$ ]] || die "SS_HEALTH_WAIT must be a whole number of seconds"

# Only a guarded deploy may install (it holds the deploy lock: deploy/live-guard.sh).
DEPLOY_LOCK_FILE=${DEPLOY_LOCK_FILE:-/var/lock/foundation-deploy.lock}
if [ "${DEPLOY_LOCK_CHECK:-1}" = 1 ] && flock -n "$DEPLOY_LOCK_FILE" true; then
  die "refused: no deploy holds $DEPLOY_LOCK_FILE. Deploy from your Mac with deploy/deploy-site-service.sh (see deploy/README.md)."
fi

# ---- 1. checks, before anything changes ---------------------------------------------------
new=$stage/bin/site-service
[[ -f "$new" && ! -L "$new" && -x "$new" ]] || die "the stage has no executable bin/site-service"
# the unit's program: the deploy replaces that file, so it must be ours
exec_path=$(systemctl show -p ExecStart "$UNIT" 2>/dev/null | sed -n 's/.*path=\([^ ;]*\).*/\1/p' | head -n 1)
[ "$exec_path" = "$BIN" ] || die "the $UNIT unit runs '${exec_path:-nothing}', not $BIN; refusing (set the unit to $BIN first)"
[ -f "$ENV_FILE" ] || die "no $ENV_FILE"
# the settings, read as text (never sourced): the last line for a key wins, as systemd's does
setting() { sed -n "s/^[[:space:]]*$1=//p" "$ENV_FILE" | tail -n 1 | sed "s/^[\"']//; s/[\"']\$//"; }
DB=$(setting SITE_DATABASE)
LISTEN=$(setting SITE_LISTEN); LISTEN=${LISTEN:-127.0.0.1:8480}
ADMINS=$(setting SITE_ADMINS)
case $DB in /*) ;; *) die "SITE_DATABASE in $ENV_FILE is '${DB}', not a file path; refusing" ;; esac
[ -f "$DB" ] || die "the database $DB does not exist; refusing"
command -v sqlite3 >/dev/null || die "sqlite3 is not installed (the backup needs it)"
HEALTH_URL=${SS_HEALTH_URL:-http://$LISTEN/api/health}
schema() { sqlite3 "$DB" 'PRAGMA user_version;'; }
before=$(schema) || die "could not read the schema of $DB"
db_owner=$(python3 -c 'import os,sys; s=os.stat(sys.argv[1]); print(f"{s.st_uid}:{s.st_gid}:{s.st_mode & 0o7777:o}")' "$DB")

# ---- 2. backup ------------------------------------------------------------------------------
ts=$(date -u +%Y%m%d-%H%M%S)
B=$BACKUP_ROOT/backup-site-service-$ts n=1
while [ -e "$B" ]; do B=$BACKUP_ROOT/backup-site-service-$ts-$n; n=$((n + 1)); done
mkdir -m 700 "$B"
sqlite3 "$DB" ".backup '$B/site.db'" || die "the database backup failed; nothing changed"
chmod 600 "$B/site.db"
[ "$(sqlite3 "$B/site.db" 'PRAGMA user_version;')" = "$before" ] || die "the backup at $B/site.db is not at schema $before; nothing changed"
had_bin=0
if [ -f "$BIN" ]; then cp -p "$BIN" "$B/site-service"; had_bin=1; fi
echo "$B" > "$BACKUP_ROOT/backup-site-service-latest"
echo "backup: $B (database at schema $before$([ "$had_bin" = 1 ] && echo ", and the running binary"))"

since=""
rollback() {
  trap - ERR
  echo "!!!! $1; rolling back" >&2
  systemctl stop "$UNIT" || true
  if [ "$had_bin" = 1 ]; then cp -p "$B/site-service" "$BIN.back" && mv -f "$BIN.back" "$BIN"; fi
  local now; now=$(schema 2>/dev/null || echo "?")
  local restored=no
  if [ "$now" != "$before" ]; then
    rm -f "$DB-wal" "$DB-shm"
    cp "$B/site.db" "$DB.back" &&
      python3 -c 'import os,sys; u,g,m=sys.argv[2].split(":"); os.chown(sys.argv[1], int(u), int(g)); os.chmod(sys.argv[1], int(m, 8))' "$DB.back" "$db_owner" &&
      mv -f "$DB.back" "$DB"
    restored=yes
    echo "the new version had migrated the database (schema $before -> $now): put back the backup" >&2
  fi
  systemctl start "$UNIT" || true
  local i ok=0
  for ((i = 0; i <= WAIT; i++)); do
    if curl -fsS --max-time 3 "$HEALTH_URL" 2>/dev/null | grep -q '"ok":[[:space:]]*true'; then ok=1; break; fi
    sleep 1
  done
  python3 -c 'import json,sys; json.dump({"result": "rolled back", "reason": sys.argv[1], "backup": sys.argv[2], "database_restored": sys.argv[3] == "yes"}, open(sys.argv[4], "w"), indent=2)' \
    "$1" "$B" "$restored" "$stage/install.json" || true
  if [ "$ok" = 1 ]; then echo "rolled back: the previous site service answers $HEALTH_URL again" >&2
  else echo "ROLLBACK INCOMPLETE: the previous site service does not answer $HEALTH_URL. By hand:
  systemctl stop $UNIT; cp $B/site-service $BIN; cp $B/site.db $DB (if the schema changed); systemctl start $UNIT
  journalctl -u $UNIT -n 50" >&2; fi
  exit 1
}
trap 'rollback "a step failed (line $LINENO)"' ERR

# ---- 3. install and restart -----------------------------------------------------------------
cp "$new" "$BIN.new"
chown "$OWNER" "$BIN.new"
chmod 755 "$BIN.new"
if [ "$had_bin" = 1 ]; then cp -p "$BIN" "$BIN.prev"; fi
mv -f "$BIN.new" "$BIN"
since=$(date -u '+%Y-%m-%d %H:%M:%S')
systemctl restart "$UNIT"

# ---- 4. checks ------------------------------------------------------------------------------
health=""
for ((i = 0; i <= WAIT; i++)); do
  health=$(curl -fsS --max-time 3 "$HEALTH_URL" 2>/dev/null) || health=""
  if [ -n "$health" ] && python3 -c 'import json,sys; h=json.loads(sys.argv[1]); sys.exit(not (h.get("ok") is True and h.get("version") == sys.argv[2]))' "$health" "$want" 2>/dev/null; then
    break
  fi
  health=""
  sleep 1
done
[ -n "$health" ] || rollback "$HEALTH_URL did not answer ok with version $want within ${WAIT}s"
echo "health: $health"
[ "$(systemctl is-active "$UNIT" 2>/dev/null)" = active ] || rollback "$UNIT is not active"
admins="not set (SITE_ADMINS is unset: no admins), not checked"
if [ -n "$ADMINS" ]; then
  admins=""
  for ((i = 0; i <= WAIT; i++)); do
    if journalctl -u "$UNIT" --since "$since" --no-pager -o cat 2>/dev/null | grep -q "admins loaded"; then admins="loaded"; break; fi
    sleep 1
  done
  [ -n "$admins" ] || rollback "the log since the restart has no \"admins loaded\" line ($ADMINS)"
fi
echo "admins: $admins"
after=$(schema)
migrated=no; [ "$after" = "$before" ] || migrated=yes
echo "schema: $before -> $after$([ "$migrated" = yes ] && echo " (migrated; a rollback past this deploy needs the backup's database)")"
trap - ERR
python3 -c 'import json,sys; json.dump({"result": "installed", "backup": sys.argv[1], "schema_before": int(sys.argv[2]), "schema_after": int(sys.argv[3]), "migrated": sys.argv[4] == "yes", "admins": sys.argv[5]}, open(sys.argv[6], "w"), indent=2)' \
  "$B" "$before" "$after" "$migrated" "$admins" "$stage/install.json"

# keep the newest backups (they hold the database: email addresses, password hashes); never this one
pruned=0
while IFS= read -r o; do
  [ "$o" = "$B" ] || { rm -rf -- "$o"; pruned=$((pruned + 1)); }
done < <(find "$BACKUP_ROOT" -maxdepth 1 -type d -name 'backup-site-service-[0-9]*' | newest_first | tail -n +"$((keep + 1))")
[ "$pruned" = 0 ] || echo "pruned $pruned older site-service backup(s); kept the newest $keep"
echo "The site service runs $want (backup: $B)"
