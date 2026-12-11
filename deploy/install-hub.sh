#!/usr/bin/env bash
# Installs the SubSpace Foundation Hub (subspace-foundation/website's dist/) as subspacefoundation.com's
# front page. Runs ON the server as root, under the deploy lock; deploy/deploy-hub.sh copies a staging
# folder there and calls this. Safe to re-run.
#
#   install-hub.sh <stageDir>      (stageDir/hub = the built dist, stageDir/deploy/hub.caddy = the routes,
#                                   stageDir/admin-pages = the website's private admin pages, maybe empty)
#
#  1. checks the staged Hub has its pages (/, 404, packs, a pack page and its zip, create, docs, static),
#     and that deploy/hub.caddy routes each of its top-level folders (as /<folder>/*),
#     and the Caddyfile has one `subspacefoundation.com {` block, with no handle_errors of its own
#     (the Hub's 404 page would clash with it); refuses otherwise, before anything changes
#  2. backs up the Caddyfile and the live Hub to /root/backup-hub-<utc timestamp>[-<n>]/ (a folder of its own)
#  3. puts the new Hub in place (built beside it, then two renames) and deploy/hub.caddy between its
#     markers right after the site block's first line (an older marked block is replaced; nothing
#     else in the Caddyfile changes, checked); validates, then reloads Caddy
#  4. checks the routes: /, /index.html, /packs/, a pack page, a pack zip, /create/, /docs/,
#     /static/site.css, /404.html, the account pages (/sign-up/, /sign-in/, /settings/ and their
#     sub-pages, and My zones at /zones/), /download/, the arena directory /arenas/, the feature catalogue /features/,
#     My Armory /armory/ and the Foundry /foundry/, when the build has them, are the Hub's files with the Hub's Content-Security-Policy (and nosniff, DENY);
#     a missing page gets the Hub's 404 page; /fly.html is still /var/www/foundation's; /arena/ and
#     /account/signup still answer. Any failure: the Caddyfile and the Hub are put back, Caddy reloaded.
#  The admin pages (website admin-pages/, subspace-foundation/website#72): the site service serves
#  them to signed-in admins only, from its SITE_ADMIN_PAGES folder (site-service#24). They go to
#  that folder (from /etc/site-service.env, else /srv/site-service/admin-pages), which must be
#  outside every folder Caddy serves; built beside it and renamed into place, root:site-service,
#  folder 750, files 640 (the site service reads them; Caddy, the web user and others cannot). The
#  old folder is backed up with the Hub and put back on any failure. If the env file lacks
#  SITE_ADMIN_PAGES or SITE_ADMINS they are added (SITE_ADMINS=/etc/site-service.admins, made empty
#  if missing: no admins. Its contents are the operator's, never this script's). The site service
#  reads its env at start, so a change there needs one `systemctl restart site-service`, which this
#  script never does: it says so. stageDir/admin-pages.json says what went where, for the record.
# The Dare zone, its plugin, /var/www/foundation and /play/ are not touched.
#
# Rollback by hand (prints the commands too): cat $B/Caddyfile > /etc/caddy/Caddyfile; caddy validate
# --config /etc/caddy/Caddyfile --adapter caddyfile && systemctl reload caddy; rm -rf /var/www/hub &&
# mv $B/hub /var/www/hub (or leave it out if $B has none: the Hub was not there before); the admin
# pages: rm -rf <SITE_ADMIN_PAGES> && mv $B/admin-pages <SITE_ADMIN_PAGES> (if $B has them); the site
# service's settings: cat $B/site-service.env > /etc/site-service.env (then systemctl restart site-service).
# Backups are root's only (folder 700, env copy 600); the newest HUB_KEEP_BACKUPS (5) are kept.
#
# Test seams (production defaults): DEPLOY_LOCK_CHECK, DEPLOY_LOCK_FILE, HUB, SITE, CADDYFILE,
# BACKUP_ROOT, SITE_HOST (the site block's address), HUB_URL (where the routes are checked),
# HUB_RESOLVE (curl --resolve; empty for none), SITE_ENV, ADMIN_PAGES (when the env file names
# none), ADMINS_FILE, ADMIN_OWNER (chown's user:group for the admin pages) and HUB_KEEP_BACKUPS.
set -Eeuo pipefail
stage=$(cd "${1:?usage: install-hub.sh STAGE_DIR}" && pwd)
HUB=${HUB:-/var/www/hub}
SITE=${SITE:-/var/www/foundation}
CADDYFILE=${CADDYFILE:-/etc/caddy/Caddyfile}
BACKUP_ROOT=${BACKUP_ROOT:-/root}
SITE_HOST=${SITE_HOST:-subspacefoundation.com}
HUB_URL=${HUB_URL:-https://subspacefoundation.com}
HUB_RESOLVE=${HUB_RESOLVE-subspacefoundation.com:443:127.0.0.1}
SITE_ENV=${SITE_ENV:-/etc/site-service.env}
ADMIN_PAGES=${ADMIN_PAGES:-/srv/site-service/admin-pages}
ADMINS_FILE=${ADMINS_FILE:-/etc/site-service.admins}
ADMIN_OWNER=${ADMIN_OWNER:-root:site-service}
BEGIN="	# BEGIN foundation-hub (dare-zone deploy/hub.caddy, installed by deploy/install-hub.sh; do not edit by hand)"
END="	# END foundation-hub"

die() { echo "install-hub: $*" >&2; exit 1; }
keep=${HUB_KEEP_BACKUPS:-5}
[[ $keep =~ ^[0-9]+$ ]] && [ "$((10#$keep))" -ge 1 ] || die "HUB_KEEP_BACKUPS must be a whole number of 1 or more, not '$keep'"
keep=$((10#$keep))
# backup folders, newest first: by their timestamp, then by the -<n> suffix as a number (-10 after -9)
newest_first() {
  awk '{ n = $0; sub(/.*\//, "", n); s = 0; if (match(n, /-[0-9]+$/)) { s = substr(n, RSTART + 1); n = substr(n, 1, RSTART - 1) }
         print n "\t" s "\t" $0 }' | sort -t "$(printf '\t')" -k1,1r -k2,2nr | cut -f 3-
}

# Only a guarded deploy may install (it holds the deploy lock: deploy/live-guard.sh).
DEPLOY_LOCK_FILE=${DEPLOY_LOCK_FILE:-/var/lock/foundation-deploy.lock}
if [ "${DEPLOY_LOCK_CHECK:-1}" = 1 ] && flock -n "$DEPLOY_LOCK_FILE" true; then
  die "refused: no deploy holds $DEPLOY_LOCK_FILE. Deploy from your Mac with deploy/deploy-hub.sh (see deploy/README.md)."
fi

# ---- 1. checks, before anything changes ---------------------------------------------------
new=$stage/hub
for f in index.html 404.html packs/index.html create/index.html docs/index.html static/site.css; do
  [[ -f "$new/$f" && ! -L "$new/$f" ]] || die "the staged Hub has no $f"
done
[ -z "$(find "$new" -type l -print -quit)" ] || die "the staged Hub has symlinks; refusing"
PACK_PAGE=$(cd "$new/packs" && find . -mindepth 2 -maxdepth 2 -name index.html | sort | head -n 1 | sed 's#^\./##; s#/index\.html$##')
PACK_ZIP=$(cd "$new/packs" && find files -maxdepth 1 -name '*.zip' 2>/dev/null | sort | head -n 1)
[ -n "$PACK_PAGE" ] || die "the staged Hub has no pack page (packs/<id>/index.html)"
[ -n "$PACK_ZIP" ] || die "the staged Hub has no pack zip (packs/files/*.zip)"
[ -f "$stage/deploy/hub.caddy" ] || die "no deploy/hub.caddy in the stage"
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
missing=$(unrouted "$stage/deploy/hub.caddy" "$new")
[ -z "$missing" ] || die "deploy/hub.caddy's @hub list does not route the Hub's folder(s)$missing (add /<folder> and /<folder>/* to it); nothing was changed"
[ -f "$SITE/fly.html" ] || die "$SITE/fly.html is missing: publish the Foundation site first"
systemctl is-active --quiet caddy || die "caddy is not running"

# the admin pages: only <page>.html files (the site service's page names), no folders or links
apnew=$stage/admin-pages
[ -d "$apnew" ] || die "no admin-pages folder in the stage (an empty one for a website without admin pages)"
[ -z "$(find "$apnew" -mindepth 1 \( -type l -o -type d \) -print -quit)" ] || die "the staged admin pages have folders or symlinks; refusing"
for f in "$apnew"/*; do
  [ -e "$f" ] || continue
  [[ "$(basename "$f")" =~ ^[a-z0-9-]{1,64}\.html$ ]] || die "the staged admin page $(basename "$f") is not named <a-z, 0-9, ->.html"
done
# where the site service reads them: its env file's SITE_ADMIN_PAGES, else ADMIN_PAGES
env_value() { [ -f "$SITE_ENV" ] && sed -n "s/^[[:space:]]*$1=//p" "$SITE_ENV" | tail -n 1 | sed 's/^"\(.*\)"$/\1/; s/^'"'"'\(.*\)'"'"'$/\1/'; }
# env_has KEY: the env file sets KEY, even to nothing (then it is not added again)
env_has() { [ -f "$SITE_ENV" ] && grep -qE "^[[:space:]]*$1=" "$SITE_ENV"; }
AP=$(env_value SITE_ADMIN_PAGES || true); AP=${AP:-$ADMIN_PAGES}
if env_has SITE_ADMIN_PAGES && [ -z "$(env_value SITE_ADMIN_PAGES || true)" ]; then
  echo "NOTE: $SITE_ENV sets SITE_ADMIN_PAGES empty, so the site service serves no admin pages; installing them in $AP anyway"
fi
[[ "$AP" == /*/* && "$AP" != *..* && "$AP" != */ ]] || die "the admin pages folder '$AP' is not an absolute path of two parts or more"
# never under a folder Caddy serves, nor holding one: the Hub, the Foundation site, and every `root` in
# the Caddyfile and the files it imports. Paths are compared resolved (symlinks, `//`, `.`), and a
# Caddyfile this cannot read fully (an import it cannot follow, a root it cannot resolve) is refused.
[ -f "$CADDYFILE" ] || die "no $CADDYFILE"
served_check=$(python3 - "$CADDYFILE" "$AP" "$HUB" "$SITE" <<'PY'
import glob, os, re, sys
caddyfile, ap, hub, site = sys.argv[1:5]
def refuse(msg):
    print(msg); sys.exit(1)
roots = [(hub, "the Hub"), (site, "the Foundation site")]
seen, snippets, unresolved = set(), set(), []
def read(path):
    path = os.path.realpath(path)
    if path in seen:
        return
    seen.add(path)
    try:
        text = open(path, encoding="utf-8").read()
    except OSError as e:
        refuse(f"cannot read {path}, which the Caddyfile imports: {e}")
    for line in text.splitlines():
        t = re.sub(r"(^|\s)#.*", "", line).split()
        if not t:
            continue
        m = re.fullmatch(r"\((\S+)\)", t[0])
        if m:
            snippets.add(m.group(1))
        elif t[0] == "root" and len(t) >= 2 and t[-1] != "{":
            r = t[-1].strip('"')
            if "{" in r or not r.startswith("/"):
                refuse(f"cannot tell what {path} serves: root {r}")
            roots.append((r, f"a root in {path}"))
        elif t[0] == "import" and len(t) >= 2:
            pat = t[1].strip('"')
            full = pat if pat.startswith("/") else os.path.join(os.path.dirname(path), pat)
            files = sorted(f for f in glob.glob(full) if os.path.isfile(f))
            for f in files:
                read(f)
            if not files and not glob.has_magic(pat):
                unresolved.append((pat, path))
read(caddyfile)
for pat, path in unresolved:
    if pat not in snippets:
        refuse(f"cannot follow `import {pat}` in {path} (no such file or snippet)")
a = os.path.realpath(ap)
for r, what in roots:
    rr = os.path.realpath(r)
    if a == rr or a.startswith(rr.rstrip("/") + "/"):
        refuse(f"the admin pages folder {ap} is inside {r} ({what}), which Caddy serves")
    if rr.startswith(a.rstrip("/") + "/"):
        refuse(f"the admin pages folder {ap} holds {r} ({what}), which Caddy serves")
PY
) || die "${served_check:-could not check the admin pages folder}; refusing"

nhost=$(grep -cxF "$SITE_HOST {" "$CADDYFILE" || true)
[ "$nhost" = 1 ] || die "$CADDYFILE has $nhost '$SITE_HOST {' lines; expected exactly one"
nb=$(grep -cxF "$BEGIN" "$CADDYFILE" || true); ne=$(grep -cxF "$END" "$CADDYFILE" || true)
[ "$nb" = "$ne" ] && [ "$nb" -le 1 ] || die "$CADDYFILE has $nb BEGIN and $ne END foundation-hub markers; fix it by hand"
without_block() { awk -v b="$BEGIN" -v e="$END" '$0 == b { skip = 1; next } skip && $0 == e { skip = 0; next } !skip' "$1"; }
# the site block (its `host {` line to the brace that closes it), outside the Hub's own block;
# braces in comments don't count. Other sites' handle_errors are theirs.
site_block() {
  without_block "$CADDYFILE" | awk -v host="$SITE_HOST {" '
    $0 == host { on = 1; d = 0 }
    on { l = $0; sub(/(^|[[:space:]])#.*/, "", l); d += gsub(/\{/, "{", l) - gsub(/\}/, "}", l); print; if (d <= 0) on = 0 }'
}
if site_block | grep -qE '^[[:space:]]*handle_errors'; then
  die "the $SITE_HOST site block in $CADDYFILE already has a handle_errors; the Hub's 404 page would clash with it. Merge them by hand through a reviewed change."
fi

# the routes, indented one tab, with the Hub's root filled in
block() {
  echo "$BEGIN"
  grep -v '^#' "$stage/deploy/hub.caddy" | sed "s#@HUB_ROOT@#$HUB#g; s/^/	/; s/^	$//"
  echo "$END"
}
tmp=$(mktemp) blk=$(mktemp)
block > "$blk"
without_block "$CADDYFILE" | awk -v host="$SITE_HOST {" -v f="$blk" '{ print } $0 == host { while ((getline l < f) > 0) print l }' > "$tmp"
rm -f "$blk"
# nothing outside the block may change
cmp -s <(without_block "$CADDYFILE") <(without_block "$tmp") ||
  { rm -f "$tmp"; die "the new Caddyfile changes lines outside the Hub's block; not installed"; }
if ! caddy validate --config "$tmp" --adapter caddyfile >/dev/null 2>&1; then
  caddy validate --config "$tmp" --adapter caddyfile || true; rm -f "$tmp"
  die "the new Caddyfile does not validate; nothing was changed"
fi

# ---- 2. backup ----------------------------------------------------------------------------
# a folder of its own, even for a second deploy in the same second (reusing the last one's would put the live
# Hub inside that backup's hub/, and a rollback would restore the older Hub)
mkdir -p "$BACKUP_ROOT"
base=$BACKUP_ROOT/backup-hub-$(date -u +%Y%m%dT%H%M%SZ) B=$base i=1
while ! mkdir -m 700 "$B" 2>/dev/null; do
  [ "$i" -lt 100 ] || die "can't make a backup folder $base"
  B=$base-$i i=$((i + 1))
done
cp -a "$CADDYFILE" "$B/Caddyfile"
HAD_HUB=0; [ -d "$HUB" ] && HAD_HUB=1
HAD_AP=0; [ -d "$AP" ] && HAD_AP=1
# the env file holds the site service's secrets: its copy is root's only (the folder is 700 too)
HAD_ENV=0; if [ -f "$SITE_ENV" ]; then HAD_ENV=1; install -m 600 "$SITE_ENV" "$B/site-service.env"; fi
MADE_ADMINS=0
echo "$B" > "$BACKUP_ROOT/backup-hub-latest"
echo "backup: $B (Caddyfile$([ "$HAD_HUB" = 1 ] && echo ", and the live Hub once replaced"))"

rollback() {
  echo "!!!! $1; rolling back" >&2
  cat "$B/Caddyfile" > "$CADDYFILE"
  rm -rf "$HUB.new" "$AP.new"
  if [ -d "$B/hub" ]; then rm -rf "$HUB" && mv "$B/hub" "$HUB"
  elif [ "$HAD_HUB" = 0 ]; then rm -rf "$HUB"; fi
  if [ -d "$B/admin-pages" ]; then rm -rf "$AP" && mv "$B/admin-pages" "$AP"
  elif [ "$HAD_AP" = 0 ]; then rm -rf "$AP"; fi
  if [ "$HAD_ENV" = 1 ]; then cat "$B/site-service.env" > "$SITE_ENV"; fi
  if [ "$MADE_ADMINS" = 1 ]; then rm -f "$ADMINS_FILE"; fi
  if caddy validate --config "$CADDYFILE" --adapter caddyfile >/dev/null 2>&1 && systemctl reload caddy; then
    echo "restored the Caddyfile and the Hub; caddy reloaded" >&2
  else
    echo "!!!! could not validate/reload the restored Caddyfile: check $CADDYFILE by hand" >&2
  fi
  exit 1
}
trap 'rollback "install-hub.sh failed at line $LINENO"' ERR

# ---- 3. install ---------------------------------------------------------------------------
rm -rf "$HUB.new"
mkdir -p "$(dirname "$HUB")"
cp -R "$new" "$HUB.new"
chmod -R a+rX,go-w "$HUB.new"
if [ "$HAD_HUB" = 1 ]; then mv "$HUB" "$B/hub"; fi
mv "$HUB.new" "$HUB"
# the admin pages: built beside the live folder, then two renames
rm -rf "$AP.new"
mkdir -p "$(dirname "$AP")"
mkdir -m 750 "$AP.new"
for f in "$apnew"/*; do [ ! -e "$f" ] || install -m 640 "$f" "$AP.new/"; done
chown -R "$ADMIN_OWNER" "$AP.new"
if [ "$HAD_AP" = 1 ]; then mv "$AP" "$B/admin-pages"; fi
mv "$AP.new" "$AP"
napages=$(find "$AP" -type f | wc -l | tr -d ' ')
echo "admin pages: $napages in $AP (only the site service's group can read them)"
# the site service's settings for them, added when missing (never changed when set)
if [ "$HAD_ENV" = 1 ]; then
  add=()
  env_has SITE_ADMIN_PAGES || add+=("SITE_ADMIN_PAGES=$AP")
  if ! env_has SITE_ADMINS; then
    add+=("SITE_ADMINS=$ADMINS_FILE")
    if [ ! -e "$ADMINS_FILE" ]; then
      install -m 640 /dev/null "$ADMINS_FILE"; chown "$ADMIN_OWNER" "$ADMINS_FILE"; MADE_ADMINS=1
      echo "made $ADMINS_FILE, empty (no admins): list account ids in it, one per line"
    fi
  fi
  if [ ${#add[@]} -gt 0 ]; then
    cp -p "$SITE_ENV" "$SITE_ENV.new"
    # a file without a final newline would join our first line to its last one
    [ ! -s "$SITE_ENV.new" ] || [ -z "$(tail -c 1 "$SITE_ENV.new")" ] || echo >> "$SITE_ENV.new"
    { echo "# added by dare-zone deploy/install-hub.sh: the admin pages (site-service docs/api.md, Admins)"; printf '%s\n' "${add[@]}"; } >> "$SITE_ENV.new"
    mv "$SITE_ENV.new" "$SITE_ENV"
    echo "added to $SITE_ENV: ${add[*]}"
    echo "NOTE: the site service reads $SITE_ENV at start; run 'systemctl restart site-service' once to use them"
  fi
else
  echo "NOTE: no $SITE_ENV (is the site service installed here?): SITE_ADMIN_PAGES and SITE_ADMINS not set"
fi
python3 - "$AP" "$stage/admin-pages.json" <<'PY'
import hashlib, json, os, sys
d, out = sys.argv[1:3]
files = {}
for n in sorted(os.listdir(d)):
    with open(os.path.join(d, n), "rb") as f:
        files[n] = hashlib.sha256(f.read()).hexdigest()
json.dump({"dir": d, "files": files}, open(out, "w"), indent=2)
PY
cat "$tmp" > "$CADDYFILE"; rm -f "$tmp"
systemctl reload caddy || rollback "caddy did not reload"
echo "Hub in $HUB; Caddyfile routes it ($(grep -cxF "$BEGIN" "$CADDYFILE") marked block); caddy $(systemctl is-active caddy || true)"

# ---- 4. routes ----------------------------------------------------------------------------
CSP=$(sed -n 's/^[[:space:]]*header @site Content-Security-Policy "\(.*\)"$/\1/p' "$stage/deploy/hub.caddy" | head -n 1)
CREATE_CSP=$(sed -n 's/^[[:space:]]*header @create Content-Security-Policy "\(.*\)"$/\1/p' "$stage/deploy/hub.caddy" | head -n 1)
[ -n "$CSP" ] && [ -n "$CREATE_CSP" ] || rollback "deploy/hub.caddy has no Content-Security-Policy for the site (@site) or for /create/* (@create)"
work=$(mktemp -d)
fetch() {  # fetch <path>: sets CODE, BODY (file), HDRS (file)
  local args=(-sS --max-time 10 -D "$work/h" -o "$work/b" -w '%{http_code}')
  [ -z "$HUB_RESOLVE" ] || args+=(--resolve "$HUB_RESOLVE")
  CODE=$(curl "${args[@]}" "$HUB_URL$1" 2>/dev/null) || CODE=000
  BODY=$work/b HDRS=$work/h
}
hdr_of() { tr -d '\r' < "$HDRS" | awk -v n="$(printf '%s' "$1" | tr 'A-Z' 'a-z')" 'index(tolower($0), n ": ") == 1 { print substr($0, length(n) + 3); exit }'; }
csp_of() { hdr_of Content-Security-Policy; }
problems=""
hub_file() {  # hub_file <path> <file in the Hub> [status]
  fetch "$1"
  local want=${3:-200}
  if [ "$CODE" != "$want" ]; then problems+=" $1=$CODE"
  elif ! cmp -s "$BODY" "$HUB/$2"; then problems+=" $1:not-the-Hub's-$2"
  elif [ "$(csp_of)" != "$(case $1 in /create/*) echo "$CREATE_CSP" ;; *) echo "$CSP" ;; esac)" ]; then problems+=" $1:CSP=$(csp_of | cut -c1-40)"
  elif [ "$(hdr_of X-Content-Type-Options)" != nosniff ] || [ "$(hdr_of X-Frame-Options)" != DENY ]; then problems+=" $1:no-nosniff/DENY"
  else printf '  %-34s %s  Hub %s\n' "$1" "$CODE" "$2"; fi
}
hub_file / index.html
hub_file /index.html index.html
hub_file /packs/ packs/index.html
hub_file "/packs/$PACK_PAGE/" "packs/$PACK_PAGE/index.html"
hub_file "/packs/$PACK_ZIP" "packs/$PACK_ZIP"
hub_file /create/ create/index.html
hub_file /docs/ docs/index.html
hub_file /static/site.css static/site.css
hub_file /404.html 404.html
# the account and download pages, when this build has them (older builds do not; their paths then get the Hub's 404)
for a in sign-up sign-up/confirm sign-in sign-in/forgot sign-in/reset settings zones download arenas features armory foundry; do
  [ ! -f "$new/$a/index.html" ] || hub_file "/$a/" "$a/index.html"
done
hub_file "/no-such-page-$$.html" 404.html 404
fetch /fly.html
if [ "$CODE" = 200 ] && cmp -s "$BODY" "$SITE/fly.html"; then printf '  %-34s %s  %s\n' /fly.html "$CODE" "$SITE"
else problems+=" /fly.html=$CODE(not $SITE's)"; fi
for r in /arena/ /account/signup; do
  fetch "$r"
  case $CODE in 2??) printf '  %-34s %s\n' "$r" "$CODE" ;; *) problems+=" $r=$CODE" ;; esac
done
rm -rf "$work"
[ -z "$problems" ] || rollback "route check failed:$problems"
trap - ERR
# keep the newest HUB_KEEP_BACKUPS backups (they hold copies of the site service's env file); never this one
pruned=0
while IFS= read -r o; do
  [ "$o" = "$B" ] || { rm -rf -- "$o"; pruned=$((pruned + 1)); }
done < <(find "$BACKUP_ROOT" -maxdepth 1 -type d -name 'backup-hub-[0-9]*' | newest_first | tail -n +"$((keep + 1))")
[ "$pruned" = 0 ] || echo "pruned $pruned older Hub backup(s); kept the newest $keep"
echo "The Hub is the front page of $HUB_URL/ (backup: $B)"
