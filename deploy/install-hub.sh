#!/usr/bin/env bash
# Installs the SubSpace Foundation Hub (subspace-foundation/website's dist/) as subspacefoundation.com's
# front page. Runs ON the server as root, under the deploy lock; deploy/deploy-hub.sh copies a staging
# folder there and calls this. Safe to re-run.
#
#   install-hub.sh <stageDir>      (stageDir/hub = the built dist, stageDir/deploy/hub.caddy = the routes)
#
#  1. checks the staged Hub has its pages (/, 404, packs, a pack page and its zip, create, docs, static)
#     and the Caddyfile has one `subspacefoundation.com {` block, with no handle_errors of its own
#     (the Hub's 404 page would clash with it); refuses otherwise, before anything changes
#  2. backs up the Caddyfile and the live Hub to /root/backup-hub-<utc timestamp>[-<n>]/ (a folder of its own)
#  3. puts the new Hub in place (built beside it, then two renames) and deploy/hub.caddy between its
#     markers right after the site block's first line (an older marked block is replaced; nothing
#     else in the Caddyfile changes, checked); validates, then reloads Caddy
#  4. checks the routes: /, /index.html, /packs/, a pack page, a pack zip, /create/, /docs/,
#     /static/site.css, /404.html, the account pages (/sign-up/, /sign-in/, /settings/ and their
#     sub-pages, and My zones at /zones/) and /download/, when the build has them, are the Hub's files with the Hub's Content-Security-Policy (and nosniff, DENY);
#     a missing page gets the Hub's 404 page; /fly.html is still /var/www/foundation's; /arena/ and
#     /account/signup still answer. Any failure: the Caddyfile and the Hub are put back, Caddy reloaded.
# The Dare zone, its plugin, /var/www/foundation and /play/ are not touched.
#
# Rollback by hand (prints the commands too): cat $B/Caddyfile > /etc/caddy/Caddyfile; caddy validate
# --config /etc/caddy/Caddyfile --adapter caddyfile && systemctl reload caddy; rm -rf /var/www/hub &&
# mv $B/hub /var/www/hub (or leave it out if $B has none: the Hub was not there before).
#
# Test seams (production defaults): DEPLOY_LOCK_CHECK, DEPLOY_LOCK_FILE, HUB, SITE, CADDYFILE,
# BACKUP_ROOT, SITE_HOST (the site block's address), HUB_URL (where the routes are checked) and
# HUB_RESOLVE (curl --resolve; empty for none).
set -Eeuo pipefail
stage=$(cd "${1:?usage: install-hub.sh STAGE_DIR}" && pwd)
HUB=${HUB:-/var/www/hub}
SITE=${SITE:-/var/www/foundation}
CADDYFILE=${CADDYFILE:-/etc/caddy/Caddyfile}
BACKUP_ROOT=${BACKUP_ROOT:-/root}
SITE_HOST=${SITE_HOST:-subspacefoundation.com}
HUB_URL=${HUB_URL:-https://subspacefoundation.com}
HUB_RESOLVE=${HUB_RESOLVE-subspacefoundation.com:443:127.0.0.1}
BEGIN="	# BEGIN foundation-hub (dare-zone deploy/hub.caddy, installed by deploy/install-hub.sh; do not edit by hand)"
END="	# END foundation-hub"

die() { echo "install-hub: $*" >&2; exit 1; }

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
[ -f "$SITE/fly.html" ] || die "$SITE/fly.html is missing: publish the Foundation site first"
systemctl is-active --quiet caddy || die "caddy is not running"
[ -f "$CADDYFILE" ] || die "no $CADDYFILE"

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
while ! mkdir "$B" 2>/dev/null; do
  [ "$i" -lt 100 ] || die "can't make a backup folder $base"
  B=$base-$i i=$((i + 1))
done
cp -a "$CADDYFILE" "$B/Caddyfile"
HAD_HUB=0; [ -d "$HUB" ] && HAD_HUB=1
echo "$B" > "$BACKUP_ROOT/backup-hub-latest"
echo "backup: $B (Caddyfile$([ "$HAD_HUB" = 1 ] && echo ", and the live Hub once replaced"))"

rollback() {
  echo "!!!! $1; rolling back" >&2
  cat "$B/Caddyfile" > "$CADDYFILE"
  rm -rf "$HUB.new"
  if [ -d "$B/hub" ]; then rm -rf "$HUB" && mv "$B/hub" "$HUB"
  elif [ "$HAD_HUB" = 0 ]; then rm -rf "$HUB"; fi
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
cat "$tmp" > "$CADDYFILE"; rm -f "$tmp"
systemctl reload caddy || rollback "caddy did not reload"
echo "Hub in $HUB; Caddyfile routes it ($(grep -cxF "$BEGIN" "$CADDYFILE") marked block); caddy $(systemctl is-active caddy || true)"

# ---- 4. routes ----------------------------------------------------------------------------
CSP=$(sed -n 's/^[[:space:]]*Content-Security-Policy "\(.*\)"$/\1/p' "$stage/deploy/hub.caddy" | head -n 1)
[ -n "$CSP" ] || rollback "no Content-Security-Policy in deploy/hub.caddy"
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
  elif [ "$(csp_of)" != "$CSP" ]; then problems+=" $1:CSP=$(csp_of | cut -c1-40)"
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
for a in sign-up sign-up/confirm sign-in sign-in/forgot sign-in/reset settings zones download; do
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
echo "The Hub is the front page of $HUB_URL/ (backup: $B)"
