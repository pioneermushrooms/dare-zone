#!/bin/bash
# Applies the Dare.Arenas deploy files to a SubspaceServer zone directory. Safe to re-run.
#
#   deploy/apply-local.sh <zoneDir> [pluginDir]
#   deploy/apply-local.sh --restore-authfile <zoneDir>   (undo the game-login switch below)
#
# - copies groupdef.dir/{arenaowner,arenamod,arenacaps,arenastaff,arenaadmin,arenabot} into <zone>/conf/groupdef.dir/
#   (overwrites: module-owned files)
# - adds "#include groupdef.dir/arenastaff" to the [mod], [smod] and [sysop] sections of
#   conf/groupdef.conf (once each), so only real staff can approve/decline requests
# - adds "#include groupdef.dir/arenaadmin" to [smod] and [sysop] (staff overrides, ?arenaadmin)
# - replaces the Dare.Arenas [arenaowner]/[arenamod] block in conf/groupdef.conf with
#   groupdef-sections.conf (also upgrades the old block that included groupdef.dir/mod)
# - removes the old staff caps that earlier versions appended to groupdef.dir/mod
# - appends default-caps.txt to groupdef.dir/default (missing lines only)
# - copies arenas/_template/ into <zone>/arenas/_template/ (existing files are kept, so local edits survive)
# - copies arenas/#training/ (the tutorial arena: conf, map, generated LVZ) into <zone>/arenas/#training/
#   (overwrites: module-owned files)
# - adds the Dare.Arenas <module> line to conf/Modules.config before </modules> (once)
# - game logins from Foundation accounts: comments out the SS.Core.Modules.AuthFile line in
#   conf/Modules.config and puts the Dare.Arenas.FoundationAuth line in its place (it must load
#   before AuthBan, which wraps whichever IAuth is registered when it loads); removes cmd_passwd
#   from groupdef.dir/default (players change passwords on the site). --restore-authfile undoes
#   exactly this (AuthFile line back, FoundationAuth line out, cmd_passwd back).
# - adds the Dare.Arenas.MatchmakingStats line right after SS.Matchmaking.Modules.MatchmakingQueues (once), so
#   queued matches are recorded and rated and the team balancer uses our ratings
# - adds the Dare.Arenas.TeamBalance line right after SS.Matchmaking.Modules.TeamVersusStats (once): fairer teams
# - comments out the core SS.Core.Modules.Quickfix line in conf/Modules.config: Dare.Arenas
#   answers ?quickfix / ?getsettings and the settings editor's changes itself
# - comments out the SS.Core.Modules.DirectoryPublisher line in conf/Modules.config: the Foundation zone is hidden,
#   so it is not announced to the directory servers (zone lists); it still answers on its address
# - if pluginDir is given (e.g. out/modules/Dare.Arenas), replaces <zone>/bin/modules/Dare.Arenas with it
set -euo pipefail

RESTORE_AUTHFILE=0
if [ "${1:-}" = "--restore-authfile" ]; then RESTORE_AUTHFILE=1; shift; fi

if [ $# -lt 1 ]; then
  echo "usage: $0 <zoneDir> [pluginDir]  |  $0 --restore-authfile <zoneDir>" >&2
  exit 2
fi

HERE=$(cd "$(dirname "$0")" && pwd)
ZONE=$(cd "$1" && pwd)
CONF="$ZONE/conf"
MODULE_LINE='	<module type="Dare.Arenas.ArenaOwnership" path="bin/modules/Dare.Arenas/Dare.Arenas.dll"/>'

AUTH_TYPE='Dare.Arenas.FoundationAuth'
AUTH_LINE='	<module type="Dare.Arenas.FoundationAuth" path="bin/modules/Dare.Arenas/Dare.Arenas.dll"/>'
AUTHFILE_LINE='	<module type="SS.Core.Modules.AuthFile, SS.Core" />'
AUTHFILE_OFF='	<!--<module type="SS.Core.Modules.AuthFile, SS.Core" />--><!-- Dare.Arenas: game logins come from FoundationAuth -->'
# the live AuthFile module line (any spacing); the commented-out one this script writes
AUTHFILE_RE='^[[:space:]]*<module[[:space:]]+type="SS\.Core\.Modules\.AuthFile,[[:space:]]*SS\.Core"[[:space:]]*/>[[:space:]]*$'
AUTHFILE_OFF_RE='^[[:space:]]*<!--<module type="SS\.Core\.Modules\.AuthFile, SS\.Core" />--><!-- Dare\.Arenas: game logins come from FoundationAuth -->[[:space:]]*$'

for f in "$CONF/groupdef.conf" "$CONF/groupdef.dir/default" "$CONF/groupdef.dir/mod" "$CONF/Modules.config"; do
  [ -f "$f" ] || { echo "missing $f - is $ZONE a zone directory?" >&2; exit 1; }
done

# ensure a file ends with a newline before appending to it
ensure_nl() { [ -s "$1" ] && [ "$(tail -c1 "$1")" != "" ] && printf '\n' >> "$1" || true; }

if [ "$RESTORE_AUTHFILE" = 1 ]; then
  tmp=$(mktemp)
  RE="$AUTHFILE_OFF_RE" awk -v live="$AUTHFILE_LINE" -v auth="$AUTH_TYPE" '
    BEGIN { re = ENVIRON["RE"] }
    $0 ~ re { print live; next }
    index($0, "type=\"" auth "\"") { next }
    { print }
  ' "$CONF/Modules.config" > "$tmp"
  if ! grep -Eq "$AUTHFILE_RE" "$tmp"; then
    # no commented line to bring back: put AuthFile before AuthBan
    awk -v live="$AUTHFILE_LINE" '/SS\.Core\.Modules\.AuthBan/ && !done { print live; done=1 } { print }' "$tmp" > "$tmp.2"
    cat "$tmp.2" > "$tmp"; rm -f "$tmp.2"
  fi
  cat "$tmp" > "$CONF/Modules.config"; rm -f "$tmp"
  echo "Modules.config: AuthFile restored, FoundationAuth line removed"
  if ! grep -qxF 'cmd_passwd' "$CONF/groupdef.dir/default"; then
    ensure_nl "$CONF/groupdef.dir/default"; printf 'cmd_passwd\n' >> "$CONF/groupdef.dir/default"
    echo "groupdef.dir/default: cmd_passwd restored"
  fi
  exit 0
fi

append_missing() { # <capsFile> <target>
  local line
  while IFS= read -r line || [ -n "$line" ]; do
    [ -z "$line" ] && continue
    if ! grep -qxF "$line" "$2"; then
      ensure_nl "$2"
      printf '%s\n' "$line" >> "$2"
      echo "  + $line -> ${2#"$ZONE"/}"
    fi
  done < "$1"
}

for f in arenaowner arenamod arenacaps arenastaff arenaadmin arenabot; do
  cp "$HERE/groupdef.dir/$f" "$CONF/groupdef.dir/"
done
echo "groupdef.dir/arenaowner, arenamod, arenacaps, arenastaff, arenaadmin, arenabot copied"

GD="$CONF/groupdef.conf"
tmp=$(mktemp)

# 1. drop any existing Dare.Arenas block (new format ends with the end marker; the old one,
#    written by the first version of this script, ended with "#include groupdef.dir/arenamod")
awk '
  $0 == "; ---- Dare.Arenas: player-owned arenas (granted arena-scoped by the module) ----" { skip=1; next }
  skip && $0 == "; ---- end Dare.Arenas ----" { skip=0; next }
  skip && $0 == "#include groupdef.dir/arenamod" { skip=2; next }
  skip == 2 && $0 == "; ---- end Dare.Arenas ----" { skip=0; next }
  skip == 2 { skip=0 }
  skip { next }
  { print }
' "$GD" > "$tmp"
# trim trailing blank lines left behind
awk '{ lines[NR]=$0 } END { n=NR; while (n>0 && lines[n] ~ /^[ \t]*$/) n--; for (i=1;i<=n;i++) print lines[i] }' "$tmp" > "$tmp.2"

# 2. make sure [mod], [smod], [sysop] include arenastaff and [smod], [sysop] include arenaadmin
#    (added at the end of each section; blank lines at the end of a section are held back so the
#    includes stay inside it)
awk '
  function flush() {
    if (want && !seen) print "#include groupdef.dir/arenastaff"
    if (wantadm && !seenadm) print "#include groupdef.dir/arenaadmin"
    printf "%s", blanks; blanks=""
  }
  /^[ \t]*$/ { blanks = blanks $0 "\n"; next }
  /^\[.*\][ \t]*$/ { flush(); sec=tolower($0); want=(sec=="[mod]" || sec=="[smod]" || sec=="[sysop]"); wantadm=(sec=="[smod]" || sec=="[sysop]"); seen=0; seenadm=0 }
  want && $0 == "#include groupdef.dir/arenastaff" { seen=1 }
  wantadm && $0 == "#include groupdef.dir/arenaadmin" { seenadm=1 }
  { printf "%s", blanks; blanks=""; print }
  END { flush() }
' "$tmp.2" > "$tmp"

# 3. append the current Dare.Arenas block
printf '\n' >> "$tmp"
cat "$HERE/groupdef-sections.conf" >> "$tmp"
if cmp -s "$tmp" "$GD"; then
  echo "groupdef.conf already up to date"
else
  cat "$tmp" > "$GD"
  echo "groupdef.conf: arenastaff/arenaadmin includes + [arenaowner]/[arenamod] block written"
fi
rm -f "$tmp" "$tmp.2"

if ! grep -qx '; Dare.Arenas' "$CONF/groupdef.dir/default"; then
  ensure_nl "$CONF/groupdef.dir/default"; printf '\n; Dare.Arenas\n' >> "$CONF/groupdef.dir/default"
fi
append_missing "$HERE/default-caps.txt" "$CONF/groupdef.dir/default"

# undo what earlier versions appended to groupdef.dir/mod (staff caps now live in arenastaff)
if grep -qxE 'cmd_approvearena|cmd_declinearena|; Dare.Arenas' "$CONF/groupdef.dir/mod"; then
  grep -vxE 'cmd_approvearena|cmd_declinearena|; Dare.Arenas' "$CONF/groupdef.dir/mod" \
    | awk '{ l[NR]=$0 } END { n=NR; while (n>0 && l[n] ~ /^[ \t]*$/) n--; for (i=1;i<=n;i++) print l[i] }' > "$tmp" || true
  cat "$tmp" > "$CONF/groupdef.dir/mod"; rm -f "$tmp"
  echo "groupdef.dir/mod: old Dare.Arenas staff caps removed"
fi

mkdir -p "$ZONE/arenas/_template"
cp -Rn "$HERE/arenas/_template/." "$ZONE/arenas/_template/" 2>/dev/null || true
echo "arenas/_template present"

mkdir -p "$ZONE/arenas/#training"
cp -R "$HERE/arenas/#training/." "$ZONE/arenas/#training/"
echo "arenas/#training copied"

if grep -qF 'Dare.Arenas.ArenaOwnership' "$CONF/Modules.config"; then
  echo "Modules.config already loads Dare.Arenas"
else
  tmp=$(mktemp)
  awk -v line="$MODULE_LINE" '/<\/modules>/ && !done { print line; done=1 } { print }' "$CONF/Modules.config" > "$tmp"
  grep -qF 'Dare.Arenas.ArenaOwnership' "$tmp" || { rm -f "$tmp"; echo "no </modules> in Modules.config" >&2; exit 1; }
  cat "$tmp" > "$CONF/Modules.config"; rm -f "$tmp"
  echo "Modules.config: Dare.Arenas module line added"
fi

# game logins: FoundationAuth replaces AuthFile, at AuthFile's place (before AuthBan)
tmp=$(mktemp)
RE="$AUTHFILE_RE" awk -v off="$AUTHFILE_OFF" -v line="$AUTH_LINE" -v auth="$AUTH_TYPE" '
  BEGIN { has = 0; re = ENVIRON["RE"] }
  { lines[NR] = $0; if (index($0, "type=\"" auth "\"")) has = 1 }
  END {
    for (i = 1; i <= NR; i++) {
      if (lines[i] ~ re) { print off; if (!has) { print line; has = 1 }; continue }
      if (!has && lines[i] ~ /SS\.Core\.Modules\.AuthBan/) { print line; has = 1 }
      if (!has && lines[i] ~ /Dare\.Arenas\.ArenaOwnership/) { print line; has = 1 }
      print lines[i]
    }
  }
' "$CONF/Modules.config" > "$tmp"
fa=$(grep -nF "type=\"$AUTH_TYPE\"" "$tmp" | head -1 | cut -d: -f1)
ab=$(grep -nE '^[[:space:]]*<module[[:space:]]+type="SS\.Core\.Modules\.AuthBan' "$tmp" | head -1 | cut -d: -f1)
[ -n "$fa" ] || { rm -f "$tmp"; echo "could not place the FoundationAuth line in Modules.config" >&2; exit 1; }
if [ -n "$ab" ] && [ "$fa" -gt "$ab" ]; then
  rm -f "$tmp"; echo "Modules.config: the FoundationAuth line must come before AuthBan - fix it by hand" >&2; exit 1
fi
if grep -Eq "$AUTHFILE_RE" "$tmp"; then
  rm -f "$tmp"; echo "Modules.config still loads AuthFile - fix it by hand" >&2; exit 1
fi
if cmp -s "$tmp" "$CONF/Modules.config"; then
  echo "Modules.config already uses FoundationAuth (AuthFile off)"
else
  cat "$tmp" > "$CONF/Modules.config"
  echo "Modules.config: AuthFile commented out, FoundationAuth line in its place"
fi
rm -f "$tmp"

# matchmaking stats: Dare.Arenas.MatchmakingStats records and rates queued matches (?next) and gives the team
# balancer our ratings. The stats modules look it up when they load, so it goes right after MatchmakingQueues.
MM_TYPE='Dare.Arenas.MatchmakingStats'
MM_LINE='	<module type="Dare.Arenas.MatchmakingStats" path="bin/modules/Dare.Arenas/Dare.Arenas.dll"/>'
MM_AFTER_RE='^[[:space:]]*<module[[:space:]]+type="SS\.Matchmaking\.Modules\.MatchmakingQueues"'
if grep -qF "$MM_TYPE" "$CONF/Modules.config"; then
  echo "Modules.config already loads MatchmakingStats"
elif grep -Eq "$MM_AFTER_RE" "$CONF/Modules.config"; then
  tmp=$(mktemp)
  RE="$MM_AFTER_RE" awk -v line="$MM_LINE" 'BEGIN { re = ENVIRON["RE"] } { print } $0 ~ re && !done { print line; done=1 }' "$CONF/Modules.config" > "$tmp"
  cat "$tmp" > "$CONF/Modules.config"; rm -f "$tmp"
  echo "Modules.config: MatchmakingStats line added after MatchmakingQueues"
else
  echo "Modules.config: no MatchmakingQueues module, so no MatchmakingStats line"
fi

# team balancing: Dare.Arenas.TeamBalance wraps TeamVersusStats so team-versus matches are split on our ratings
# (smallest gap between team averages). It must load after TeamVersusStats and before TeamVersusMatch.
TB_TYPE='Dare.Arenas.TeamBalance'
TB_LINE='	<module type="Dare.Arenas.TeamBalance" path="bin/modules/Dare.Arenas/Dare.Arenas.dll"/>'
TB_AFTER_RE='^[[:space:]]*<module[[:space:]]+type="SS\.Matchmaking\.Modules\.TeamVersusStats"'
if grep -qF "$TB_TYPE" "$CONF/Modules.config"; then
  echo "Modules.config already loads TeamBalance"
elif grep -Eq "$TB_AFTER_RE" "$CONF/Modules.config"; then
  tmp=$(mktemp)
  RE="$TB_AFTER_RE" awk -v line="$TB_LINE" 'BEGIN { re = ENVIRON["RE"] } { print } $0 ~ re && !done { print line; done=1 }' "$CONF/Modules.config" > "$tmp"
  cat "$tmp" > "$CONF/Modules.config"; rm -f "$tmp"
  echo "Modules.config: TeamBalance line added after TeamVersusStats"
else
  echo "Modules.config: no TeamVersusStats module, so no TeamBalance line"
fi

# the in-game settings editor: Dare.Arenas answers ?quickfix/?getsettings and the editor's setting
# changes itself (owner allow-list, arena's own file), so the core Quickfix module must not load too
QF_RE='^[[:space:]]*<module[[:space:]]+type="SS\.Core\.Modules\.Quickfix,[[:space:]]*SS\.Core"[[:space:]]*/>[[:space:]]*$'
QF_OFF='	<!--<module type="SS.Core.Modules.Quickfix, SS.Core" />--><!-- Dare.Arenas: ?quickfix and settings changes are answered by Dare.Arenas -->'
if grep -Eq "$QF_RE" "$CONF/Modules.config"; then
  tmp=$(mktemp)
  RE="$QF_RE" awk -v off="$QF_OFF" 'BEGIN { re = ENVIRON["RE"] } $0 ~ re { print off; next } { print }' "$CONF/Modules.config" > "$tmp"
  cat "$tmp" > "$CONF/Modules.config"; rm -f "$tmp"
  echo "Modules.config: core Quickfix commented out (Dare.Arenas answers ?quickfix)"
else
  echo "Modules.config: core Quickfix already off"
fi

# the Foundation zone is hidden (Chris's test zone since 2026-12-05; Wormhole is the public zone): it is not
# announced to the directory servers, so it drops off every zone list. It keeps running and answers on its address.
DP_RE='^[[:space:]]*<module[[:space:]]+type="SS\.Core\.Modules\.DirectoryPublisher,[[:space:]]*SS\.Core"[[:space:]]*/>[[:space:]]*$'
DP_OFF='	<!--<module type="SS.Core.Modules.DirectoryPublisher, SS.Core" />--><!-- Dare: the Foundation zone is hidden, not on the zone lists -->'
if grep -Eq "$DP_RE" "$CONF/Modules.config"; then
  tmp=$(mktemp)
  RE="$DP_RE" awk -v off="$DP_OFF" 'BEGIN { re = ENVIRON["RE"] } $0 ~ re { print off; next } { print }' "$CONF/Modules.config" > "$tmp"
  cat "$tmp" > "$CONF/Modules.config"; rm -f "$tmp"
  echo "Modules.config: DirectoryPublisher commented out (the zone is not listed on the directory servers)"
  DP_CHANGED=1
fi
# anything else that still loads it (another spelling, an open/close tag pair): outside XML comments, the name
# must not appear at all; never report "off" for a zone that is still listed
if perl -0777 -ne 's/<!--.*?-->//gs; exit(/DirectoryPublisher/ ? 0 : 1)' "$CONF/Modules.config"; then
  echo "Modules.config still loads DirectoryPublisher in a form this script does not recognise; comment it out by hand (the zone must not be listed)" >&2
  exit 1
fi
[ "${DP_CHANGED:-0}" = 1 ] || echo "Modules.config: DirectoryPublisher already off (the zone is not listed)"

if grep -qxF 'cmd_passwd' "$CONF/groupdef.dir/default"; then
  tmp=$(mktemp)
  grep -vxF 'cmd_passwd' "$CONF/groupdef.dir/default" > "$tmp" || true
  cat "$tmp" > "$CONF/groupdef.dir/default"; rm -f "$tmp"
  echo "groupdef.dir/default: cmd_passwd removed (passwords change on the site)"
fi

if [ $# -ge 2 ]; then
  SRC=$(cd "$2" && pwd)
  [ -f "$SRC/Dare.Arenas.dll" ] || { echo "$SRC has no Dare.Arenas.dll" >&2; exit 1; }
  rm -rf "$ZONE/bin/modules/Dare.Arenas"
  mkdir -p "$ZONE/bin/modules/Dare.Arenas"
  cp -R "$SRC/." "$ZONE/bin/modules/Dare.Arenas/"
  echo "plugin copied to bin/modules/Dare.Arenas"
fi
