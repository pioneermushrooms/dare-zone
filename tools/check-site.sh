#!/bin/bash
# Static checks on the public site that have broken before (run by CI and before any site deploy).
#   tools/check-site.sh        (exit 0 = all checks passed)
# 1. Every file in site/ is in deploy/install-public-site.sh's files=( … ) list; a missing one 404s live
#    even though the publish says ok.
# 2. Pages that use the Google Fonts styles still load them (the home page lost its link in a merge once).
# 3. The Foundation zone's play page (fly.html; the public front page points at Wormhole) loads the browser client with a ?v= cache buster (raise it with every client deploy).
set -uo pipefail
cd "$(dirname "$0")/.."
fail=0
bad() { echo "FAIL: $*" >&2; fail=1; }

listed=$(sed -n '/^files=(/,/^)/p' deploy/install-public-site.sh | sed 's/#.*//' | tr -s ' \t' '\n' | grep -v -e '^files=($' -e '^)$' -e '^$')
for f in $(cd site && git ls-files); do
  grep -qxF "$f" <<<"$listed" || bad "site/$f is not in deploy/install-public-site.sh files=( … )"
done
for f in $listed; do
  case $f in tutorial/*) continue ;; esac   # staged at deploy time by deploy/stage-tutorial.sh
  [ -f "site/$f" ] || bad "deploy/install-public-site.sh lists $f, which is not in site/"
done

for page in site/index.html site/fly.html site/features.html site/foundry.html; do
  grep -q 'https://fonts.googleapis.com/css2?' "$page" || bad "$page lost its Google Fonts stylesheet link"
done

grep -Eq '<script type="module" src="/play/start\.mjs\?v=[0-9]+"' site/fly.html \
  || bad 'site/fly.html must load /play/start.mjs?v=<number>'
# 4. The Foundation zone is hidden: the public front page sends players to Wormhole, not to the zone's play page.
grep -q 'https://wormhole.subspacefoundation.com/play/' site/index.html || bad 'site/index.html must send players to Wormhole'
if grep -Eq 'start\.mjs|fly\.html|5\.161\.238\.245' site/index.html; then bad 'site/index.html must not lead into the Foundation zone'; fi
grep -q 'name="robots" content="noindex' site/fly.html || bad "site/fly.html (the hidden zone's page) must keep its noindex"

[ "$fail" = 0 ] && echo "site checks passed"
exit "$fail"
