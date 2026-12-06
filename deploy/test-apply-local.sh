#!/bin/bash
# Tests for deploy/apply-local.sh's zone-config edits that hide or change what the public sees.
# No server, no network: a throwaway zone made from the vendor's sample conf.
#   deploy/test-apply-local.sh        (exit 0 = all cases passed)
set -uo pipefail
REPO=$(cd "$(dirname "$0")/.." && pwd)
H=$(mktemp -d "${TMPDIR:-/tmp}/apply-local-test.XXXXXX")
trap 'rm -rf "$H"' EXIT
fail=0 n=0
check() { n=$((n + 1)); if eval "$2"; then echo "ok   $1"; else echo "FAIL $1" >&2; fail=1; fi; }

# a zone like the live one: the sample conf with DirectoryPublisher switched on (it lists the zone)
zone() {
  rm -rf "$H/zone"; mkdir -p "$H/zone"
  cp -R "$REPO/vendor/SubspaceServer/src/SubspaceServer/Zone/conf" "$H/zone/conf"
  M=$H/zone/conf/Modules.config
}
LIVE_RE='^[[:space:]]*<module[[:space:]]+type="SS\.Core\.Modules\.DirectoryPublisher,[[:space:]]*SS\.Core"[[:space:]]*/>'
live_lines() { grep -cE "$LIVE_RE" "$M"; }

zone
sed -i.bak -E 's#<!--(<module type="SS\.Core\.Modules\.DirectoryPublisher, SS\.Core" />)-->#\1#' "$M"; rm -f "$M.bak"
check "the fake zone starts with DirectoryPublisher loaded" '[ "$(live_lines)" = 1 ]'
out=$(bash "$REPO/deploy/apply-local.sh" "$H/zone" 2>&1); code=$?
check "apply-local succeeds" '[ $code = 0 ]'
check "DirectoryPublisher is no longer loaded (the zone is off the directory servers)" '[ "$(live_lines)" = 0 ]'
check "the line stays, commented out with the reason" 'grep -qF "<!--<module type=\"SS.Core.Modules.DirectoryPublisher, SS.Core\" />--><!-- Dare: the Foundation zone is hidden" "$M"'
check "it says so" 'grep -q "DirectoryPublisher commented out" <<<"$out"'
cp "$M" "$H/Modules.1"
bash "$REPO/deploy/apply-local.sh" "$H/zone" >/dev/null 2>&1
check "a re-run changes nothing" 'cmp -s "$M" "$H/Modules.1"'

# spacing variants of the live line are caught too
zone
sed -i.bak -E 's#<!--<module type="SS\.Core\.Modules\.DirectoryPublisher, SS\.Core" />-->#  <module  type="SS.Core.Modules.DirectoryPublisher,SS.Core"/>#' "$M"; rm -f "$M.bak"
bash "$REPO/deploy/apply-local.sh" "$H/zone" >/dev/null 2>&1
check "a differently spaced DirectoryPublisher line is switched off too" '[ "$(live_lines)" = 0 ]'

# the sample conf (module already commented out) is left alone
zone
cp "$M" "$H/Modules.sample"
out=$(bash "$REPO/deploy/apply-local.sh" "$H/zone" 2>&1)
check "an unlisted zone stays unlisted" '[ "$(live_lines)" = 0 ]'
check "and says it is already off" 'grep -q "DirectoryPublisher already off" <<<"$out"'
check "its sample DirectoryPublisher comment is untouched" 'grep -qF "<!--<module type=\"SS.Core.Modules.DirectoryPublisher, SS.Core\" />-->" "$M"'

# a form the script doesn't recognise (an open/close tag pair): it fails loudly, never "already off"
zone
sed -i.bak -E 's#<!--<module type="SS\.Core\.Modules\.DirectoryPublisher, SS\.Core" />-->#<module type="SS.Core.Modules.DirectoryPublisher, SS.Core"></module>#' "$M"; rm -f "$M.bak"
check "the fake zone loads DirectoryPublisher as a tag pair" 'grep -qF "<module type=\"SS.Core.Modules.DirectoryPublisher, SS.Core\"></module>" "$M"'
out=$(bash "$REPO/deploy/apply-local.sh" "$H/zone" 2>&1); code=$?
check "an unrecognised DirectoryPublisher line fails the run" '[ $code != 0 ]'
check "and says to fix it by hand" 'grep -q "still loads DirectoryPublisher in a form this script does not recognise" <<<"$out"'
check "and never claims it is off" '! grep -q "DirectoryPublisher already off" <<<"$out"'

[ "$fail" = 0 ] && echo "all $n apply-local checks passed"
exit "$fail"
