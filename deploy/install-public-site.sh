#!/usr/bin/env bash
set -euo pipefail
stage="${1:?usage: install-public-site.sh SITE_SOURCE}"
site=${SITE:-/var/www/foundation}
# Only a guarded deploy may install (it holds the deploy lock: deploy/live-guard.sh).
DEPLOY_LOCK_FILE=${DEPLOY_LOCK_FILE:-/var/lock/foundation-deploy.lock}
if [ "${DEPLOY_LOCK_CHECK:-1}" = 1 ] && flock -n "$DEPLOY_LOCK_FILE" true; then
  echo "Refused: no deploy holds $DEPLOY_LOCK_FILE. Deploy from your Mac with deploy/publish-site-from-mac.sh (see deploy/README.md)." >&2
  exit 1
fi
host=subspacefoundation.com
# index.html is the fallback front page: once deploy/deploy-hub.sh has run, Caddy serves /, /index.html
# (and /packs/, /create/, /docs/, /static/, /404.html) from /var/www/hub instead, so the route check's
# / is the Hub's then; without the Hub's routes it is this one.
files=(
  style.css home.css play.css header.css chat.css chat.js arena-list.js header.js graphics.js graphics-other.js graphics-armory.js graphics-sets.js busy.js loading.js jump.webp sector.png
  arena-owner-reference.html arena-owners.html pilot.html
  arenas.html index.html fly.html build.html foundry.html foundry.css foundry.js foundry-banners.js
  features.html features.css features.js
  tutorial.js tutorial.css tutorial-vex.svg
  # the offline training's (deploy/stage-tutorial.sh puts them in the staged site)
  tutorial/script.json tutorial/training.lvl tutorial/settings.json
)
for name in "${files[@]}"; do
  [[ -f "$stage/$name" && ! -L "$stage/$name" ]] || { echo "Missing site file: $name" >&2; exit 1; }
done
systemctl is-active --quiet caddy
test -f "$site/index.html"
backup="$(mktemp -d "${BACKUP_ROOT:-/root}/foundation-site-backup.XXXXXXXX")"
work="$(mktemp -d "$site/.site-stage.XXXXXXXX")"
installed=()
cleanup() {
  result=$?
  trap - EXIT
  if (( result != 0 )); then
    for name in "${installed[@]}"; do
      if [[ -f "$backup/$name" ]]; then
        cp -p -- "$backup/$name" "$site/$name"
      else
        rm -f -- "$site/$name"
      fi
    done
    echo "Site update did not pass verification. Restored prior files from $backup." >&2
  fi
  rm -rf -- "$work"
  exit "$result"
}
trap cleanup EXIT
mkdir -p "$backup/tutorial" "$work/tutorial" "$site/tutorial"
for name in "${files[@]}"; do
  [[ ! -e "$site/$name" ]] || cp -p -- "$site/$name" "$backup/$name"
  install -m 0644 "$stage/$name" "$work/$name"
done
for name in "${files[@]}"; do
  mv -fT -- "$work/$name" "$site/$name"
  installed+=("$name")
done
for route in / /fly.html /header.css /header.js /chat.css /chat.js /arena-list.js /tutorial.js /tutorial-vex.svg /tutorial/script.json /tutorial/training.lvl /tutorial/settings.json /foundry.html /build.html /arenas.html /jump.webp /arena-owners.html /pilot.html /play/ /arena/ /account/signup /arena/api/public; do
  curl -fsS --max-time 10 --resolve "$host:443:127.0.0.1" "https://$host$route" -o /dev/null
done
echo "Published https://$host/ and https://$host/arenas.html"
echo "Previous static files: $backup"
