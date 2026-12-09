#!/bin/bash
# Tests deploy-ships.sh's local side and its server helpers (deploy/ships-env.sh), with a fake ssh:
# nothing reaches a server.   bash deploy/test-deploy-ships.sh
set -euo pipefail
cd "$(dirname "$0")/.."
# shellcheck source=deploy/ships-env.sh
. deploy/ships-env.sh

T=$(mktemp -d)
trap 'rm -rf "$T"' EXIT
fails=0
check() { # check <description> <command...>
  local what=$1; shift
  if "$@"; then echo "ok   $what"; else echo "FAIL $what"; fails=$((fails + 1)); fi
}
mode() { stat -c %a "$1" 2>/dev/null || stat -f %Lp "$1"; }

# --- set_env_line: each key replaces only its own line --------------------------------------------
env=$T/dare-ships.env
set_env_line "$env" PIXEL_LAB_API_KEY pl-1
check "a new env file has the key" grep -qx 'PIXEL_LAB_API_KEY=pl-1' "$env"
check "a new env file is mode 600" [ "$(mode "$env")" = 600 ]
printf 'TRIPO_DAILY_CAP=5\n' >> "$env"
set_env_line "$env" TRIPO_API_KEY tr-1
set_env_line "$env" PIXEL_LAB_API_KEY pl-2
check "setting one key keeps the other" grep -qx 'TRIPO_API_KEY=tr-1' "$env"
check "the key set again is replaced" [ "$(grep -c '^PIXEL_LAB_API_KEY=' "$env")" = 1 ]
check "the key set again has its new value" grep -qx 'PIXEL_LAB_API_KEY=pl-2' "$env"
check "other settings are kept" grep -qx 'TRIPO_DAILY_CAP=5' "$env"
check "the env file stays mode 600" [ "$(mode "$env")" = 600 ]
check "no temp file is left" [ "$(find "$T" -name 'dare-ships.env.*' | wc -l | tr -d ' ')" = 0 ]

# --- set_ini_section: the [Tripo] list, the rest of the file kept --------------------------------
conf=$T/dare-tripo.conf
set_ini_section "$conf" Tripo Accounts "12, 34"
check "a new list file has the section" [ "$(cat "$conf")" = $'[Tripo]\nAccounts = 12, 34' ]
check "a new list file is mode 644" [ "$(mode "$conf")" = 644 ]
printf '; notes\n[Other]\nKeep = yes\n' > "$conf.2"
cat "$conf" >> "$conf.2"
printf '[Later]\nAlso = kept\n' >> "$conf.2"
chmod 640 "$conf.2"
set_ini_section "$conf.2" Tripo Accounts ""
check "the old section goes" [ "$(grep -c 'Accounts' "$conf.2")" = 1 ]
check "the new value is there" grep -qx 'Accounts = ' "$conf.2"
check "other sections are kept" grep -qx 'Also = kept' "$conf.2"
check "notes and other keys are kept" grep -qx 'Keep = yes' "$conf.2"
check "an existing file keeps its mode" [ "$(mode "$conf.2")" = 640 ]

# --- deploy-ships.sh with a fake ssh --------------------------------------------------------------
fake=$T/fake-ssh
cat > "$fake" <<EOF
#!/bin/bash
n=\$(ls "$T"/call-*.args 2>/dev/null | wc -l | tr -d ' ')
printf '%s\n' "\$@" > "$T/call-\$n.args"
cat > "$T/call-\$n.stdin"
EOF
chmod +x "$fake"
run() { rm -f "$T"/call-*; SSH=$fake DEPLOY_HOST=test@host bash deploy/deploy-ships.sh "$@"; }

echo "tr-secret" | run --tripo-key-stdin --tripo-accounts " 12 ;34,56" > "$T/out" 2>&1
last=$(ls "$T"/call-*.stdin | sort | tail -1)
check "the Tripo key goes on stdin" grep -qx 'TRIPO_API_KEY=tr-secret' "$last"
check "the account list goes on stdin, tidied" grep -qx 'TRIPO_ACCOUNTS=12, 34, 56' "$last"
check "no PixelLab key is sent when none was asked for" bash -c "! grep -q PIXEL_LAB_API_KEY '$last'"
check "the key is in no ssh argument" bash -c "! grep -rq tr-secret '$T'/call-*.args"
check "the key is not printed" bash -c "! grep -q tr-secret '$T/out'"
check "the ship service gets a state folder" grep -q 'StateDirectory=dare-ships' "${last%.stdin}.args"
check "the ship service's memory and tasks are capped" bash -c "grep -qx 'MemoryMax=3G' '${last%.stdin}.args' && grep -qx 'TasksMax=512' '${last%.stdin}.args'"
check "tripo_ship.py and the kit are copied" bash -c "tar -tzf '$T/call-0.stdin' | grep -qx 'tripo_ship.py' && tar -tzf '$T/call-0.stdin' | grep -q '^vendor/ship_kit/shipkit.py$'"

echo "pl-secret" | run --key-stdin > "$T/out" 2>&1
last=$(ls "$T"/call-*.stdin | sort | tail -1)
check "--key-stdin sends only the PixelLab key" [ "$(cat "$last")" = 'PIXEL_LAB_API_KEY=pl-secret' ]

if run --with-blender > "$T/out" 2>&1; then blender_ok=1; else blender_ok=0; fi
sha=$(sed -n 's/^BLENDER_SHA256="\(.*\)"$/\1/p' deploy/deploy-ships.sh)
if [ -z "$sha" ]; then
  check "--with-blender refuses while the SHA-256 isn't pinned" [ $blender_ok = 0 ]
  check "and nothing was sent" [ "$(ls "$T"/call-* 2>/dev/null | wc -l | tr -d ' ')" = 0 ]
else
  check "the pinned SHA-256 is 64 hex digits" bash -c "[[ '$sha' =~ ^[0-9a-f]{64}$ ]]"
fi

if run --tripo-accounts "12, x" > "$T/out" 2>&1; then ok=1; else ok=0; fi
check "an account list with words is refused before anything is sent" [ $ok = 0 ] && [ ! -e "$T/call-0.args" ]
if printf 'a b\n' | run --tripo-key-stdin > "$T/out" 2>&1; then ok=1; else ok=0; fi
check "a key with a space is refused" [ $ok = 0 ]
check "and no settings were sent" bash -c "! grep -qs TRIPO_API_KEY '$T'/call-*.stdin"

[ $fails = 0 ] && echo "all deploy-ships tests passed" || { echo "$fails failed"; exit 1; }
