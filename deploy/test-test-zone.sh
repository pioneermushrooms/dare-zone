#!/bin/bash
# Test harness for deploy/deploy-test-zone.sh and deploy/remote-install-test-zone.sh. No server, no
# network, no root: throwaway git repos stand in for oss-server (with a fake test-zone kit), oss-core
# and oss-client (pack zips and a fake web/build.sh), temp dirs for the server, a fake ssh runs the
# server side locally, and stubs stand in for systemctl, ss, caddy, getent, ip, useradd, curl,
# wasm-bindgen, rustup and the server build.
#   deploy/test-test-zone.sh        (exit 0 = all cases passed)
set -uo pipefail
REPO=$(cd "$(dirname "$0")/.." && pwd)
H=$(mktemp -d "${TMPDIR:-/tmp}/test-zone-test.XXXXXX")
trap 'rm -rf "$H"' EXIT
SRV=$H/server
export FAKE=$H/fake
mkdir -p "$SRV"/{opt,varlib,www,units,caddy,root,lock,proc/4242,proc/777,proc/778,proc/999,etc} "$FAKE" "$H/stubs" "$H/lstubs"
fail=0 n=0

# ---- the server's Caddyfile: Dare's site block, which must never change
cat > "$SRV/etc/Caddyfile" <<'EOF'
{
	email ops@example.invalid
}

subspacefoundation.com {
	root * /var/www/foundation
	file_server
	handle_path /arena/* {
		reverse_proxy 127.0.0.1:8088
	}
}
EOF
cp "$SRV/etc/Caddyfile" "$H/Caddyfile.orig"
printf '0::/system.slice/subspace.service\n' > "$SRV/proc/4242/cgroup"
printf '0::/system.slice/oss-test-zone.service\n' > "$SRV/proc/777/cgroup"
printf '0::/system.slice/oss-test-zone-gateway.service\n' > "$SRV/proc/778/cgroup"
printf '0::/system.slice/something-else.service\n' > "$SRV/proc/999/cgroup"

# ---- stubs (server side)
cat > "$H/stubs/systemctl" <<'S'
#!/bin/bash
echo "systemctl $*" >> "$FAKE/calls"
st() { cat "$FAKE/state-$1" 2>/dev/null || echo inactive; }
case "$1" in
  is-active) for u in "${@:2}"; do st "$u"; done ;;
  show) # show -p MainPID --value <unit>
    u=${*: -1}
    case $u in subspace) cat "$FAKE/dare-pid" ;; oss-test-zone) [ "$(st oss-test-zone)" = active ] && echo 777 || echo 0 ;;
      oss-test-zone-gateway) [ "$(st oss-test-zone-gateway)" = active ] && echo 778 || echo 0 ;; *) echo 0 ;; esac ;;
  restart|start)
    for u in "${@:2}"; do
      if [ -e "$FAKE/break-$u" ]; then echo failed > "$FAKE/state-$u"; else echo active > "$FAKE/state-$u"; fi
      [ "$u" = oss-test-zone ] && [ -e "$FAKE/dare-restarts" ] && echo 5555 > "$FAKE/dare-pid"
      # a new server that migrates the persist database in place as it starts
      if [ "$u" = oss-test-zone ] && [ -e "$FAKE/migrate-db" ] && [ -f "${VARLIB:-}/zone/data/oss.db" ]; then echo migrated >> "$VARLIB/zone/data/oss.db"; rm -f "$VARLIB/zone/data/oss.db-wal" "$FAKE/migrate-db"; fi
    done ;;
  disable) for u in "${@:2}"; do [ "$u" = --now ] || echo inactive > "$FAKE/state-$u"; done ;;
  stop) for u in "${@:2}"; do echo inactive > "$FAKE/state-$u"; done ;;
  reload) [ "${2:-}" = caddy ] && [ ! -e "$FAKE/no-cert" ] && {
      d=$CADDY_DATA/.local/share/caddy/certificates/acme/$(cat "$FAKE/host")
      mkdir -p "$d"; echo crt > "$d/$(cat "$FAKE/host").crt"; echo key > "$d/$(cat "$FAKE/host").key"; } ;;
esac
exit 0
S
cat > "$H/stubs/ss" <<'S'
#!/bin/bash
# ss -Hlunp|-Hltnp "sport = :<port>"
p=${2##*:}
[ -f "$FAKE/busy-$p" ] && echo "UNCONN 0 0 0.0.0.0:$p 0.0.0.0:* users:((\"x\",pid=$(cat "$FAKE/busy-$p"),fd=3))"
[ "$1" = -Hlunp ] && [ "$p" = 4543 ] && [ "$(cat "$FAKE/state-oss-test-zone-gateway" 2>/dev/null)" = active ] &&
  echo "UNCONN 0 0 0.0.0.0:4543 0.0.0.0:* users:((\"python\",pid=778,fd=6))"
exit 0
S
cat > "$H/stubs/caddy" <<'S'
#!/bin/bash
[ -e "$FAKE/caddy-bad" ] && { echo "Error: bad config"; exit 1; }
echo "Valid configuration"
S
printf '#!/bin/bash\ncat "$FAKE/dns" 2>/dev/null | sed "s/$/ STREAM x/"\n' > "$H/stubs/getent"
printf '#!/bin/bash\necho "2: eth0    inet 10.0.0.1/24 brd 10.0.0.255 scope global eth0"\necho "1: lo    inet 127.0.0.1/8 scope host lo"\n' > "$H/stubs/ip"
printf '#!/bin/bash\n[ -e "$FAKE/user" ]\n' > "$H/stubs/id"
printf '#!/bin/bash\ntouch "$FAKE/user"; echo "useradd $*" >> "$FAKE/calls"\n' > "$H/stubs/useradd"
printf '#!/bin/bash\nexit 0\n' > "$H/stubs/chown"
printf '#!/bin/bash\nexit 0\n' > "$H/stubs/journalctl"
cat > "$H/stubs/curl" <<'S'
#!/bin/bash
for a; do [ "$a" = -w ] && { [ -e "$FAKE/page-down" ] && printf 502 || printf 200; exit 0; }; done
exit 0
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
if command -v sha256sum >/dev/null; then ln -s "$(command -v sha256sum)" "$H/stubs/sha256sum"
else printf '#!/bin/bash\nexec shasum -a 256 "$@"\n' > "$H/stubs/sha256sum"; fi
# local side: `file` says the fake build is a Linux executable unless $FAKE/bad-build ($FAKE/bad-bot: oss-bot only)
printf '#!/bin/bash\n{ [ -e "$FAKE/bad-build" ] || { [ -e "$FAKE/bad-bot" ] && [[ $2 == */oss-bot ]]; }; } && echo "Mach-O 64-bit executable arm64" || echo "ELF 64-bit LSB pie executable, x86-64, dynamically linked"\n' > "$H/lstubs/file"
# the page's build tools: wasm-bindgen 0.2.130 (or $FAKE/bindgen-version) and the wasm32 target
printf '#!/bin/bash\necho "wasm-bindgen $(cat "$FAKE/bindgen-version" 2>/dev/null || echo 0.2.130)"\n' > "$H/lstubs/wasm-bindgen"
printf '#!/bin/bash\necho aarch64-apple-darwin; echo wasm32-unknown-unknown\n' > "$H/lstubs/rustup"
chmod +x "$H/stubs/"* "$H/lstubs/"*

cat > "$H/fakessh" <<EOF
#!/bin/bash
shift   # host
export PATH="$H/stubs:\$PATH" TMPDIR="$H/srvtmp" DEPLOY_LOCK_FILE="$SRV/lock/deploy.lock" \
  OPT="$SRV/opt" VARLIB="$SRV/varlib" WWW="$SRV/www" UNIT_DIR="$SRV/units" CADDYFILE="$SRV/etc/Caddyfile" \
  CADDY_DATA="$SRV/caddy" BACKUP_ROOT="$SRV/root" PROC="$SRV/proc" HEALTH_TRIES=2 HEALTH_SLEEP=0 CERT_WAIT=4 \
  ZONE_PING_CMD='[ "\$(cat \$FAKE/state-oss-test-zone 2>/dev/null)" = active ] && echo 0 || echo unknown' \
  DARE_PING_CMD='echo 3' \
  SHOP_CHECK_CMD='if [ -e "\$FAKE/shop-silent" ]; then echo "[DeployCheck] entered the arena"; else echo "[DeployCheck] chat(arena) > You have 0."; fi' \
  GATEWAY_VENV_CMD='mkdir -p "\$1/bin" && printf "#!/bin/sh\n" > "\$1/bin/python" && chmod +x "\$1/bin/python"'
mkdir -p "\$TMPDIR"
exec bash -c "\$1"
EOF
chmod +x "$H/fakessh"
echo 4242 > "$FAKE/dare-pid"
echo 10.0.0.1 > "$FAKE/dns"
echo wormhole.example.org > "$FAKE/host"

# fake GitHub CI: every required check passed, unless $H/ci/<sha> says otherwise
mkdir -p "$H/ci"
printf '%s\tsuccess\n' "test (ubuntu-latest)" "test (macos-latest)" "test (windows-latest)" docs deny wasm > "$H/ci/default"
cat > "$H/fakegh" <<EOF
#!/bin/bash
p=\$2; sha=\${p#*/commits/}; sha=\${sha%%/*}
case \$p in */status) exit 0 ;; esac
f="$H/ci/\$sha"; [ -f "\$f" ] || f="$H/ci/default"; cat "\$f"
EOF
chmod +x "$H/fakegh"

export DEPLOY_SSH=$H/fakessh DEPLOY_HOST=fake DEPLOY_LOCK_FILE=$SRV/lock/deploy.lock DEPLOY_BACKUP_ROOT=$SRV/root \
  DEPLOY_LOCK_WAIT=5 DEPLOY_PUBLIC_CHECK=0 DEPLOY_GH=$H/fakegh TEST_ZONE_PLAY_DIR=$SRV/www/play \
  TEST_ZONE_PACKS="alpha big-ship" TEST_ZONE_CLIENT_PACKS="" \
  TEST_ZONE_BUILD_CMD='printf "oss-server %s\n" "$(git -C "$1" rev-parse HEAD)" > "$3"; chmod +x "$3"' \
  TEST_ZONE_WEB_TARGET=$H/webtarget \
  GIT_AUTHOR_NAME=t GIT_AUTHOR_EMAIL=t@example.invalid GIT_COMMITTER_NAME=t GIT_COMMITTER_EMAIL=t@example.invalid
export PATH="$H/lstubs:$PATH"
unset WASI_SDK_PATH   # the Lua cases set it themselves

# ---- fake repositories: oss-core, oss-server (with the kit), oss-client (packs), each with a bare origin
mkrepo() { git init -q --bare "$H/$1.git"; git init -q -b main "$H/src/$1"; git -C "$H/src/$1" remote add origin "$H/$1.git"; }
push() { git -C "$H/src/$1" add -A && git -C "$H/src/$1" commit -qm "$2" && git -C "$H/src/$1" push -q origin main; git -C "$H/src/$1" rev-parse HEAD; }
mkdir -p "$H/src"
mkrepo oss-core; echo core > "$H/src/oss-core/f"; CORE1=$(push oss-core core)
mkrepo oss-server; S=$H/src/oss-server; K=$S/deploy/test-zone
mkdir -p "$K/gateway" "$K/play" "$S/crates" "$S/zone"
# oss-server's bundled modules.conf knows the directory module (commented out, as oss-server ships it): every
# deploy lists the zone unless --unlisted
mkdir -p "$S/zone/conf"; printf '; directory\n' > "$S/zone/conf/modules.conf"
printf '%s\n# comment line\n' "$CORE1" > "$S/oss-core.rev"
echo 1 > "$S/crates/v"
cat > "$K/Caddyfile" <<'EOF'
# comment
test.example.org {
	handle_path /play/* {
		root * /var/www/oss-test-zone/play
		file_server
	}
	redir /play /play/ 308
}
EOF
cat > "$K/oss-test-zone.service" <<'EOF'
[Service]
ExecStart=/opt/oss-test-zone/bin/oss-server --zone /var/lib/oss-test-zone/zone
EOF
cat > "$K/gateway/oss-test-zone-gateway.service" <<'EOF'
[Service]
LoadCredential=cert.pem:/var/lib/caddy/x/test.example.org.crt
LoadCredential=key.pem:/var/lib/caddy/x/test.example.org.key
Environment=GATEWAY_ZONE=127.0.0.1:5400
Environment=GATEWAY_PORT=4543
Environment=GATEWAY_ORIGIN=https://test.example.org
ExecStart=/opt/oss-test-zone/gateway/.venv/bin/python -u /opt/oss-test-zone/gateway/gateway.py
EOF
echo 'print("gateway")' > "$K/gateway/gateway.py"; echo 'aioquic==1.3.0' > "$K/gateway/requirements.txt"
cat > "$K/prepare-zone.sh" <<'EOF'
#!/bin/bash
# fake: records its arguments, writes a zone
echo "$*" > "$FAKE/prepare-args"
zone=${*: -1}; [ -e "$zone/conf/global.conf" ] && { echo "already a zone" >&2; exit 1; }
mkdir -p "$zone/conf" "$zone/packs"; printf '[Listen]\nPort = 5400\n\n[Packs]\nDirectory = packs\nOptional = from-prepare\n' > "$zone/conf/global.conf"
printf '[General]\nAllowUnknown = yes\n[Users]\n' > "$zone/conf/passwd.conf"
printf 'chatnet\nchat\n' > "$zone/conf/modules.conf"
mkdir -p "$zone/arenas/(default)" "$zone/arenas/scf" "$zone/conf/groupdef.dir"
printf '[ General ]\nMap = smallmap.lvl\n\n[ Modules ]\nAttachModules = points_kill\n' > "$zone/arenas/(default)/arena.conf"
printf '#include arenas/(default)/arena.conf\n\n[ General ]\nMap = scf.lvl\n' > "$zone/arenas/scf/arena.conf"
printf '; conf/groups/smod\ncmd_aa\n' > "$zone/conf/groupdef.dir/smod"
printf '; conf/groups/mod\n' > "$zone/conf/groupdef.dir/mod"
case " $* " in *" --open "*) bash "$(dirname "$0")/open-zone.sh" "$zone" ;; esac
EOF
cat > "$K/open-zone.sh" <<'EOF'
#!/bin/bash
# fake: oss-server's open-zone.sh on the fake zone's conf/passwd.conf; refuses if $FAKE/open-refuses
check=0; [ "$1" = --check ] && { check=1; shift; }
p=$1/conf/passwd.conf
if [ "$check" = 1 ]; then grep -qx "RegisterUnknown = yes" "$p" 2>/dev/null && ! grep -q ZonePassword "$p"; exit; fi
[ -e "$FAKE/open-refuses" ] && { echo "open-zone: staff.conf names with no [Users] entry in passwd.conf: boss" >&2; exit 2; }
echo "$1" >> "$FAKE/open-calls"
grep -v ZonePassword "$p" > "$p.new" || true; mv "$p.new" "$p"
grep -qx "RegisterUnknown = yes" "$p" || echo "RegisterUnknown = yes" >> "$p"
echo "open-zone: $1 is open"
EOF
printf '#!/bin/bash\nexit 1\n' > "$K/fetch-play.sh"
echo '{"name": "x", "blurb": "kit blurb", "zone": "test.example.org:5400", "gateway": "", "certHash": "abc", "security": "vie", "checksum": "auto"}' > "$K/play/config.json"
SRV1=$(push oss-server s1)
ln -s "$H/src/oss-core" "$H/src/oss-core-link" 2>/dev/null   # oss-core is already the sibling ../oss-core
mkrepo oss-client; C=$H/src/oss-client; mkdir -p "$C/examples" "$C/web"
printf '%s\n' "$CORE1" > "$C/oss-core.rev"
printf '[[package]]\nname = "wasm-bindgen"\nversion = "0.2.130"\n' > "$C/Cargo.lock"
echo '{"name": "My zone", "blurb": "", "zone": "", "gateway": "", "certHash": "", "security": "", "arena": "", "links": {}}' > "$C/web/config.example.json"
# the page script's element lookups, which the Wormhole look (deploy/test-zone/site/index.html) must have
printf 'const $ = (id) => document.getElementById(id);\nconst entry = $("entry"), button = $("start");\n$("zone-name").textContent = "x";\n' > "$C/web/play.mjs"
cat > "$C/web/build.sh" <<'EOF'
#!/bin/bash
# fake: the page's files and its build.json, as oss-client's web/build.sh writes them
set -e
repo=$(cd "$(dirname "$0")/.." && pwd); out=$1
[ -e "$FAKE/page-dirties" ] && echo dirty >> "$repo/Cargo.lock"
echo "$CARGO_TARGET_DIR" > "$FAKE/web-target"
mkdir -p "$out/pkg"
echo page > "$out/index.html"; echo "oss css" > "$out/play.css"; for f in play.mjs transport.mjs pkg/oss_client.js; do echo js > "$out/$f"; done
echo wasm > "$out/pkg/oss_client_bg.wasm"
[ -f "$out/config.json" ] || cp "$repo/web/config.example.json" "$out/config.json"
dirty=false; [ -n "$(git -C "$repo" status --porcelain --untracked-files=no)" ] && dirty=true
printf '{"client": "oss-client", "commit": "%s", "modified": %s}\n' "$(git -C "$repo" rev-parse HEAD)" "$dirty" > "$out/build.json"
EOF
chmod +x "$C/web/build.sh"
mkzip() { python3 - "$C/examples/$1.zip" "$2" "$3" <<'PY'
import sys, zipfile
with zipfile.ZipFile(sys.argv[1], "w") as z:
    z.writestr("manifest.toml", f'pack_id = "{sys.argv[2]}"\nversion = "{sys.argv[3]}"\n')
PY
}
readme() { { echo '| Pack | pack_id | Version | SHA-256 |'; echo '|---|---|---|---|'
  for z in "$C/examples/"*.zip; do p=$(basename "$z" .zip)
    h=$(python3 -c 'import hashlib,sys; print(hashlib.sha256(open(sys.argv[1],"rb").read()).hexdigest())' "$C/examples/$p.zip")
    echo "| [${p}](${p}) | \`example.$p\` | 1.0.0 | \`$h\` |"; done; } > "$C/examples/README.md"; }
mkzip alpha example.alpha 1.0.0; mkzip big-ship example.big-ship 1.0.0; readme
P1=$(push oss-client p1)
# dare-zone, where the page's look comes from: its files as in this checkout
mkrepo dare-zone; L=$H/src/dare-zone; mkdir -p "$L/deploy/test-zone" "$L/site"
cp -R "$REPO/deploy/test-zone/site" "$L/deploy/test-zone/"
for f in play.css header.css chat.css jump.webp loading.js; do cp "$REPO/site/$f" "$L/site/"; done
echo other > "$L/README.md"
L1=$(push dare-zone l1)
export TEST_ZONE_LOOK_DIR=$L

# expect <ok|refused> <grep pattern or ""> <name> -- command...
expect() {
  local want=$1 pat=$2 name=$3; shift 4
  n=$((n + 1))
  local out rc
  out=$("$@" 2>&1); rc=$?
  local got=ok; [ $rc -eq 0 ] || got=refused
  if [ "$got" = "$want" ] && { [ -z "$pat" ] || grep -q -- "$pat" <<<"$out"; }; then
    echo "ok   $n $name"
  else
    echo "FAIL $n $name (wanted $want${pat:+ + /$pat/}, got $got rc=$rc)"; sed 's/^/     | /' <<<"$out"; fail=1
  fi
  LAST_OUT=$out
}
check() { n=$((n + 1)); if eval "$2"; then echo "ok   $n $1"; else echo "FAIL $n $1 ($2)"; fail=1; fi; }
field() { python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))[sys.argv[2]])' "$1" "$2"; }
# the Caddyfile without the test zone's block, trailing blank lines dropped, equals the original
dare_block_same() {
  diff <(awk '/^# BEGIN oss-test-zone/ { s = 1; next } s && /^# END oss-test-zone$/ { s = 0; next } !s' "$SRV/etc/Caddyfile" | awk 'NF { printf "%s", h; h = ""; print; next } { h = h $0 "\n" }') "$H/Caddyfile.orig" >/dev/null
}
srv_snapshot() { (cd "$SRV" && find . -type f -not -path './lock/*' | sort | xargs cat | shasum -a 256); }
DT=("$REPO/deploy/deploy-test-zone.sh" --server "$S" --client "$C" --host wormhole.example.org)

echo "## dry run and refusals before anything changes"
before=$(srv_snapshot)
expect refused "say who deploys" "no --by"                        -- "${DT[@]}"
expect ok "DRY RUN: the checks pass" "dry run passes"             -- "${DT[@]}" --by t1 --dry-run
check "dry run names both commits" 'grep -q "$SRV1" <<<"$LAST_OUT" && grep -q "$P1" <<<"$LAST_OUT"'
check "dry run prints the Caddy block for the host" 'grep -q "^wormhole.example.org {" <<<"$LAST_OUT" && grep -q "BEGIN oss-test-zone" <<<"$LAST_OUT"'
check "dry run prints the gateway origin" 'grep -q "GATEWAY_ORIGIN=https://wormhole.example.org$" <<<"$LAST_OUT"'
check "dry run prints config.json for the host" 'grep -q "\"zone\": \"wormhole.example.org:5400\"" <<<"$LAST_OUT" && grep -q "wormhole.example.org:4543/play/transport" <<<"$LAST_OUT"'
check "dry run carries the ship visual" 'grep -q "Javelin 28 example.big-ship:1" <<<"$LAST_OUT"'
check "dry run builds the page with oss-client's web/build.sh" 'grep -q "/oss-client/web/build.sh <stage>/play" <<<"$LAST_OUT" && grep -q "build.json names oss-client" <<<"$LAST_OUT"'
check "dry run config.json is oss-client's, with the kit's security and Wormhole's blurb" 'grep -q "\"security\": \"vie\"" <<<"$LAST_OUT" && grep -q "\"blurb\": \"Wormhole runs SubSpace Foundation Server.\"" <<<"$LAST_OUT" && ! grep -q "\"checksum\"" <<<"$LAST_OUT"'
check "dry run checks the look against play.mjs" 'grep -q "the look has every element play.mjs uses: entry start zone-name" <<<"$LAST_OUT"'
check "dry run says the look goes over oss-client's page" 'grep -q "put Wormhole.s look over it" <<<"$LAST_OUT" && grep -q "index.html wormhole.css wormhole.mjs licenses.html licenses.mjs art/wormhole.css art/wormhole.png art/wormhole-still.png play.css header.css chat.css jump.webp loading.js, from dare-zone" <<<"$LAST_OUT"'
check "dry run deploy.json names where the look comes from" 'grep -q "\"from\": \"dare-zone deploy/test-zone/site and site/" <<<"$LAST_OUT"'
check "dry run checks the look's dare-zone checkout" 'grep -q "checks: dare-zone: the page.s look (.*src/dare-zone)" <<<"$LAST_OUT"'
check "dry run built nothing" '[ ! -e "$FAKE/web-target" ]'
echo 0.2.99 > "$FAKE/bindgen-version"
expect refused "WOULD REFUSE: the page needs wasm-bindgen-cli 0.2.130 (have 0.2.99)" "dry run: wrong wasm-bindgen" -- "${DT[@]}" --by t1 --dry-run
rm "$FAKE/bindgen-version"
check "dry run changed nothing on the server" '[ "$(srv_snapshot)" = "$before" ] && [ ! -e "$FAKE/calls" ]'
printf '%s\tfailure\n' "test (ubuntu-latest)" > "$H/ci/$SRV1"
expect refused "WOULD REFUSE: CI check 'test (ubuntu-latest)' did not pass" "dry run reports a red CI" -- "${DT[@]}" --by t1 --dry-run
expect refused "did not pass" "red CI refused"                    -- "${DT[@]}" --by t1 --first-deploy
printf '%s\tsuccess\n' "test (ubuntu-latest)" "test (windows-latest)" docs deny > "$H/ci/$SRV1"; printf 'test (macos-latest)\tcancelled\n' >> "$H/ci/$SRV1"
expect ok "note (not required): CI check 'test (macos-latest)' did not pass" "a cancelled macOS job is reported, not required" -- "${DT[@]}" --by t1 --dry-run
check "and not also reported as passed" '! sed -n "/checks: oss-server/,/DRY RUN/p" <<<"$LAST_OUT" | grep -q "macos-latest.* passed"'
printf '%s\tsuccess\n' "test (ubuntu-latest)" "test (windows-latest)" docs > "$H/ci/$SRV1"
expect refused "WOULD REFUSE: CI check 'deny' has not run" "a missing required check still refuses" -- "${DT[@]}" --by t1 --dry-run
rm "$H/ci/$SRV1"
printf '%s\tsuccess\n' "test (ubuntu-latest)" "test (windows-latest)" docs deny > "$H/ci/$P1"; printf 'wasm\tfailure\n' >> "$H/ci/$P1"
expect refused "WOULD REFUSE: CI check 'wasm' did not pass" "a client whose browser build fails is refused" -- "${DT[@]}" --by t1 --dry-run
rm "$H/ci/$P1"
expect refused "no live record" "no record and no --first-deploy" -- "${DT[@]}" --by t1
echo 10.9.9.9 > "$FAKE/dns"
expect refused "not an address of this machine" "DNS elsewhere (or proxied)" -- "${DT[@]}" --by t1 --first-deploy
echo 10.0.0.1 > "$FAKE/dns"
echo 999 > "$FAKE/busy-5400"
expect refused "port 5400 is in use by pid 999" "port held by another service" -- "${DT[@]}" --by t1 --first-deploy
rm "$FAKE/busy-5400"
touch "$FAKE/bad-build"
expect refused "not a Linux x86-64" "a build for the wrong system"  -- "${DT[@]}" --by t1 --first-deploy
rm "$FAKE/bad-build"
check "refusals changed nothing on the server" 'dare_block_same && [ ! -e "$SRV/units/oss-test-zone.service" ] && [ ! -e "$SRV/www/play/DEPLOYED.json" ]'
check "lock released" '! [ -s "$SRV/lock/deploy.lock.who" ]'

echo "## first deploy"
expect ok "Dare zone untouched: subspace pid 4242" "first deploy" -- "${DT[@]}" --by t1 --first-deploy
check "Dare's Caddy block unchanged" dare_block_same
check "one test-zone block for the host" '[ "$(grep -c "^# BEGIN oss-test-zone" "$SRV/etc/Caddyfile")" = 1 ] && grep -q "^wormhole.example.org {" "$SRV/etc/Caddyfile" && grep -q "redir / /play/ 302" "$SRV/etc/Caddyfile"'
check "the block serves the page folder" 'grep -q "root \* $SRV/www/play" "$SRV/etc/Caddyfile"'
check "units installed with paths and certificate" 'grep -q "$SRV/opt/bin/oss-server --zone $SRV/varlib/zone" "$SRV/units/oss-test-zone.service" && grep -q "^LoadCredential=cert.pem:$SRV/caddy/.*/wormhole.example.org.crt$" "$SRV/units/oss-test-zone-gateway.service" && grep -q "^LoadCredential=key.pem:.*/wormhole.example.org.key$" "$SRV/units/oss-test-zone-gateway.service"'
check "gateway origin is the host" 'grep -qx "Environment=GATEWAY_ORIGIN=https://wormhole.example.org" "$SRV/units/oss-test-zone-gateway.service"'
check "prepare-zone got the packs, name, port and ship visual" 'grep -q -- "--name Wormhole --port 5400 --ship-visual Javelin 28 example.big-ship:1" "$FAKE/prepare-args"'
check "binary is the build of s1" 'grep -q "$SRV1" "$SRV/opt/bin/oss-server"'
check "page has config.json for the host" '[ "$(field "$SRV/www/play/config.json" zone)" = wormhole.example.org:5400 ] && [ -z "$(field "$SRV/www/play/config.json" certHash)" ] && [ "$(field "$SRV/www/play/config.json" gateway)" = https://wormhole.example.org:4543/play/transport ] && [ "$(field "$SRV/www/play/config.json" name)" = Wormhole ]'
check "the page is oss-client's build of p1" '[ "$(field "$SRV/www/play/build.json" commit)" = "$P1" ] && [ -s "$SRV/www/play/pkg/oss_client_bg.wasm" ] && [ "$(cat "$FAKE/web-target")" = "$H/webtarget" ]'
LOOK=$L/deploy/test-zone/site
check "the page wears the Wormhole look: its own page, script and styles" 'cmp -s "$SRV/www/play/index.html" "$LOOK/index.html" && cmp -s "$SRV/www/play/wormhole.css" "$LOOK/wormhole.css" && cmp -s "$SRV/www/play/wormhole.mjs" "$LOOK/wormhole.mjs" && cmp -s "$SRV/www/play/licenses.html" "$LOOK/licenses.html" && cmp -s "$SRV/www/play/art/wormhole.png" "$LOOK/art/wormhole.png"'
check "and the Foundation site's stylesheets, art and loading screen, replacing oss-client's play.css" '( for f in play.css header.css chat.css jump.webp loading.js; do cmp -s "$SRV/www/play/$f" "$L/site/$f" || exit 1; done )'
check "oss-client's game files are as built" '[ "$(cat "$SRV/www/play/play.mjs")" = js ] && [ "$(cat "$SRV/www/play/transport.mjs")" = js ] && [ "$(cat "$SRV/www/play/pkg/oss_client.js")" = js ] && [ "$(cat "$SRV/www/play/pkg/oss_client_bg.wasm")" = wasm ]'
check "deploy.json names the look's source" 'python3 -c "import json,sys; d = json.load(open(sys.argv[1]))[\"page_look\"]; sys.exit(0 if d[\"from\"].startswith(\"dare-zone deploy/test-zone/site\") and d[\"commit\"] == sys.argv[2] and d[\"modified\"] is False else 1)" "$SRV/www/play/deploy.json" "$L1"'
check "the record covers the look's files" 'grep -q "wormhole.mjs" "$SRV/www/play/DEPLOYED.json" && grep -q "chat.css" "$SRV/www/play/DEPLOYED.json"'
check "record names s1, the core pin and the client" '[ "$(field "$SRV/www/play/DEPLOYED.json" commit)" = "$SRV1" ] && [ "$(field "$SRV/www/play/DEPLOYED.json" core_commit)" = "$CORE1" ] && [ "$(field "$SRV/www/play/deploy.json" client_commit)" = "$P1" ] && [ "$(field "$SRV/www/play/deploy.json" packs_commit)" = "$P1" ] && grep -q "pkg/oss_client_bg.wasm" "$SRV/www/play/DEPLOYED.json"'
check "the page was built without Lua, as this oss-client's web/build.sh does, and deploy.json says so" '[ "$(field "$SRV/www/play/deploy.json" page_lua)" = False ]'
check "the record lists the page's CI" 'grep -q "page and packs (oss-client $P1)" "$SRV/www/play/DEPLOYED.json"'
check "the Dare unit was never restarted, stopped or changed" '! grep -Eq "systemctl (restart|start|stop|reload|enable|disable).* subspace( |$)" "$FAKE/calls" && grep -q "show -p MainPID --value subspace" "$FAKE/calls"'
check "the user was created" 'grep -q "useradd --system" "$FAKE/calls"'
expect refused "exists" "--first-deploy again"                    -- "${DT[@]}" --by t1 --first-deploy

echo "## redeploy"
echo 2 > "$S/crates/v"; SRV2=$(push oss-server s2)
expect ok "keeps everything live" "redeploy a newer commit"      -- "${DT[@]}" --by t2
check "still one block, Dare's unchanged" '[ "$(grep -c "^# BEGIN oss-test-zone" "$SRV/etc/Caddyfile")" = 1 ] && dare_block_same'
check "zone kept, packs offered from the deploy" 'grep -qx "Optional = example.alpha 1.0.0, example.big-ship 1.0.0" "$SRV/varlib/zone/conf/global.conf" && [ -f "$SRV/varlib/zone/packs/example.alpha-1.0.0.zip" ]'
check "binary is s2, record says s2 after s1" 'grep -q "$SRV2" "$SRV/opt/bin/oss-server" && [ "$(field "$SRV/www/play/DEPLOYED.json" previous_commit)" = "$SRV1" ]'

echo "## refusals on redeploy"
git -C "$S" switch -q --detach "$SRV1"
expect refused "is not the pushed tip" "an older oss-server checkout" -- "${DT[@]}" --by t3
git -C "$S" switch -q main
cp "$SRV/www/play/index.html" "$H/index.live"; echo changed > "$SRV/www/play/index.html"
expect refused "changed since the last recorded deploy" "page changed by hand" -- "${DT[@]}" --by t3
cp "$H/index.live" "$SRV/www/play/index.html"
mkzip alpha example.alpha 1.0.1; P2=$(push oss-client "alpha changed, README not updated")
expect refused "but examples/README.md lists" "pack hash not the listed one" -- "${DT[@]}" --by t3
readme; P3=$(push oss-client "README updated")
git -C "$C" switch -q --detach "$P1"
expect refused "is not the pushed tip" "an older oss-client checkout" -- "${DT[@]}" --by t3
git -C "$C" switch -q main
echo x > "$S/crates/v"
expect refused "uncommitted" "dirty oss-server"                   -- "${DT[@]}" --by t3
git -C "$S" checkout -q -- crates/v
echo 3 > "$H/src/oss-core/f"; git -C "$H/src/oss-core" commit -qam moved
expect refused "but oss-server pins" "oss-core not at the pin"   -- "${DT[@]}" --by t3
CORE2=$(git -C "$H/src/oss-core" rev-parse HEAD)
git -C "$H/src/oss-core" switch -q --detach "$CORE1"
printf '%s\n' "$CORE2" > "$C/oss-core.rev"; P4=$(push oss-client "pin another oss-core")
expect refused "oss-client pins oss-core $CORE2, but oss-server pins $CORE1" "client and server pin different oss-cores" -- "${DT[@]}" --by t3
printf '%s\n' "$CORE1" > "$C/oss-core.rev"; P5=$(push oss-client "pin back")
touch "$FAKE/page-dirties"
expect refused "changed during the build\|does not name oss-client" "a page build that changes the checkout" -- "${DT[@]}" --by t3
rm "$FAKE/page-dirties"; git -C "$C" checkout -q -- Cargo.lock
check "the refused builds changed nothing live" '[ "$(field "$SRV/www/play/build.json" commit)" = "$P1" ]'

echo "## failed install rolls back"
echo 4 > "$S/crates/v"; SRV4=$(push oss-server s4)
touch "$FAKE/break-oss-test-zone"
expect refused "rolling back" "the zone does not come up"        -- "${DT[@]}" --by t4
check "previous binary back" 'grep -q "$SRV2" "$SRV/opt/bin/oss-server"'
check "record still s2" '[ "$(field "$SRV/www/play/DEPLOYED.json" commit)" = "$SRV2" ]'
check "Caddyfile as before" 'dare_block_same && [ "$(grep -c "^# BEGIN oss-test-zone" "$SRV/etc/Caddyfile")" = 1 ]'
rm "$FAKE/break-oss-test-zone"
touch "$FAKE/dare-restarts"
expect refused "THE DARE ZONE CHANGED" "Dare zone restarted during the install" -- "${DT[@]}" --by t4
rm "$FAKE/dare-restarts"; echo 4242 > "$FAKE/dare-pid"
touch "$FAKE/caddy-bad"
expect refused "does not validate" "Caddyfile that does not validate" -- "${DT[@]}" --by t4
rm "$FAKE/caddy-bad"
check "Caddyfile still as before" 'dare_block_same && grep -q "^wormhole.example.org {" "$SRV/etc/Caddyfile"'
expect ok "healthy\|keeps everything live" "then it deploys"     -- "${DT[@]}" --by t4
check "record s4" '[ "$(field "$SRV/www/play/DEPLOYED.json" commit)" = "$SRV4" ]'
git -C "$C" switch -q --detach "$P1"; git -C "$C" push -q -f origin HEAD:main
expect refused "does not contain" "packs older than live"         -- "${DT[@]}" --by t5
git -C "$C" switch -q main; git -C "$C" push -q -f origin main

echo "## webstatus: the deploy switches it on in the kept zone, once"
ZC=$SRV/varlib/zone/conf
check "an older kit (no /play/api/ route) leaves the zone's settings alone" '! grep -qi webstatus "$ZC/global.conf" && ! grep -qx webstatus "$ZC/modules.conf"'
python3 - "$K/Caddyfile" <<'PY'
import sys
p = sys.argv[1]; s = open(p).read()
s = s.replace("test.example.org {\n", "test.example.org {\n\thandle_path /play/api/* {\n\t\treverse_proxy 127.0.0.1:5480\n\t}\n", 1)
open(p, "w").write(s)
PY
SRV5=$(push oss-server "the kit serves webstatus")
cp "$ZC/global.conf" "$H/g.before"; cp "$ZC/modules.conf" "$H/m.before"
nbackups() { find "$SRV/root" -maxdepth 1 -name 'backup-test-zone-2*' | wc -l | tr -d ' '; }
printf '\n[ WebStatus ]\nListen = 0.0.0.0:5480\n' >> "$ZC/global.conf"; cp "$ZC/global.conf" "$H/g.public"
b0=$(nbackups)
expect refused "not a loopback address" "a zone whose webstatus listens beyond loopback is refused" -- "${DT[@]}" --by t7
check "refused in the preflight: no backup, the settings and the record as they were" '[ "$(nbackups)" = "$b0" ] && cmp -s "$ZC/global.conf" "$H/g.public" && cmp -s "$ZC/modules.conf" "$H/m.before" && [ "$(field "$SRV/www/play/DEPLOYED.json" commit)" = "$SRV4" ]'
printf '\n[ WebStatus ]\nListen = 127.0.0.1:9999\n' > "$H/g.port"; cat "$H/g.before" "$H/g.port" > "$ZC/global.conf"
expect refused "the kit's Caddy route goes to 127.0.0.1:5480" "a loopback Listen on another port is refused too" -- "${DT[@]}" --by t7
cp "$H/g.before" "$ZC/global.conf"
expect ok "webstatus: added \[WebStatus\] Listen = 127.0.0.1:5480, \[WebStatus\] ChatBridge = 1, webstatus in modules.conf" "the deploy switches webstatus on" -- "${DT[@]}" --by t7
check "Listen and ChatBridge in [WebStatus], webstatus in modules.conf" 'sed -n "/^\[ WebStatus \]/,/^\[/p" "$ZC/global.conf" | grep -qx "Listen = 127.0.0.1:5480" && sed -n "/^\[ WebStatus \]/,/^\[/p" "$ZC/global.conf" | grep -qx "ChatBridge = 1" && grep -qx webstatus "$ZC/modules.conf"'
check "every line that was there is kept" '[ -z "$(diff "$H/g.before" "$ZC/global.conf" | grep "^<")" ] && [ -z "$(diff "$H/m.before" "$ZC/modules.conf" | grep "^<")" ]'
check "the backup holds both settings files as they were" 'b=$(cat "$SRV/root/backup-test-zone-latest"); cmp -s "$b/global.conf" "$H/g.before" && cmp -s "$b/modules.conf" "$H/m.before"'
check "and the zone was restarted with them" '[ "$(grep -c "systemctl restart oss-test-zone" "$FAKE/calls")" -ge 1 ] && [ "$(field "$SRV/www/play/DEPLOYED.json" commit)" = "$SRV5" ]'
cp "$ZC/global.conf" "$H/g.on"; cp "$ZC/modules.conf" "$H/m.on"
# the preflight's copy holds only global.conf and modules.conf: an unreadable passwd.conf (as the test's user) is never read
chmod 000 "$ZC/passwd.conf"
expect ok "webstatus: already on (nothing changed)" "deploying again (the preflight copies only the two settings files)" -- "${DT[@]}" --by t7
chmod 644 "$ZC/passwd.conf"
check "changes nothing" 'cmp -s "$ZC/global.conf" "$H/g.on" && cmp -s "$ZC/modules.conf" "$H/m.on"'
printf 'chatnet\nchat\n' > "$ZC/modules.conf"; sed -i.bak "/^\[ WebStatus \]/,\$d" "$ZC/global.conf"; rm -f "$ZC/global.conf.bak"
printf '\n[ WebStatus ]\nChatBridge = 0\n' >> "$ZC/global.conf"; cp "$ZC/global.conf" "$H/g.off"; cp "$ZC/modules.conf" "$H/m.off"
touch "$FAKE/break-oss-test-zone"
expect refused "rolling back" "the zone does not come up with webstatus on" -- "${DT[@]}" --by t7
check "the rollback restores both settings files" 'cmp -s "$ZC/global.conf" "$H/g.off" && cmp -s "$ZC/modules.conf" "$H/m.off"'
rm "$FAKE/break-oss-test-zone"
expect ok "webstatus: added \[WebStatus\] Listen = 127.0.0.1:5480, webstatus in modules.conf" "an operator's ChatBridge = 0 is kept" -- "${DT[@]}" --by t7
check "ChatBridge stays 0" 'grep -qx "ChatBridge = 0" "$ZC/global.conf" && ! grep -qx "ChatBridge = 1" "$ZC/global.conf"'

echo "## directory: the zone is on the public zone lists unless --unlisted"
dsec() { sed -n "/^\[ Directory \]/,/^\[/p" "$ZC/global.conf"; }
check "the deploys so far listed it: directory in modules.conf" 'grep -qx directory "$ZC/modules.conf"'
check "[Directory]: the four public directories, the zone's name, a plain description with the page" 'dsec | grep -qx "Server1 = sscentral.trenchwars.org" && dsec | grep -qx "Server2 = sscentral.sscuservers.net" && dsec | grep -qx "Server3 = directory.poid.be" && dsec | grep -qx "Server4 = subspace.gamespec.org" && dsec | grep -qx "Name = Wormhole" && dsec | grep -qx "Description = An open zone running SubSpace Foundation Server. Play in a browser at https://wormhole.example.org/play/"'
check "no directory password is written (oss-server's default)" '! grep -qi "^Password" <(dsec)'
expect ok "listed on the SubSpace directory servers" "the dry run says the zone will be listed" -- "${DT[@]}" --by t7 --dry-run
check "and prints the [Directory] it sets" 'grep -q "Server1-4 = sscentral.trenchwars.org sscentral.sscuservers.net directory.poid.be subspace.gamespec.org" <<<"$LAST_OUT"'
cp "$ZC/global.conf" "$H/g.dir-on"; cp "$ZC/modules.conf" "$H/m.dir-on"
expect ok "directory (listed): already so (nothing changed)" "deploying again changes nothing" -- "${DT[@]}" --by t7
check "both files as they were" 'cmp -s "$ZC/global.conf" "$H/g.dir-on" && cmp -s "$ZC/modules.conf" "$H/m.dir-on"'
expect ok "directory (unlisted): directory commented out in modules.conf" "--unlisted takes it off the lists" -- "${DT[@]}" --by t7 --unlisted
check "the module line commented out, [Directory] kept" '! grep -qx directory "$ZC/modules.conf" && grep -q "^; directory  ;; remote-install-test-zone.sh --directory off" "$ZC/modules.conf" && cmp -s "$ZC/global.conf" "$H/g.dir-on"'
expect ok "directory (unlisted): already so (nothing changed)" "--unlisted again changes nothing" -- "${DT[@]}" --by t7 --unlisted
expect ok "directory (listed): directory in modules.conf" "listing it again uncomments the line where it is" -- "${DT[@]}" --by t7
check "back to the listed files" 'cmp -s "$ZC/modules.conf" "$H/m.dir-on" && cmp -s "$ZC/global.conf" "$H/g.dir-on"'
# a zone's own directories and name are kept; oss-server's bundled placeholders are replaced
sed -i.bak "/^\[ Directory \]/,\$d" "$ZC/global.conf"; rm -f "$ZC/global.conf.bak"
printf '\n[ Directory ]\nName = My Own Zone\nDescription = An oss-server zone running its bundled default configuration.\n; Server1 = sscentral.sscuservers.net\nServer5 = dir.example.org\n' >> "$ZC/global.conf"
expect ok "directory (listed): \[Directory\] Description (was oss-server's placeholder)" "an operator's Name and server are kept, the placeholder description replaced" -- "${DT[@]}" --by t7
check "Name and Server5 kept; no ServerN added; the description is Wormhole's" 'dsec | grep -qx "Name = My Own Zone" && dsec | grep -qx "Server5 = dir.example.org" && ! dsec | grep -q "^Server1 =" && dsec | grep -q "^Description = An open zone running SubSpace Foundation Server"'
sed -i.bak "/^\[ Directory \]/,\$d" "$ZC/global.conf"; rm -f "$ZC/global.conf.bak"
printf '\n[ Directory ]\nName = Open SubSpace test zone\n' >> "$ZC/global.conf"
expect ok "\[Directory\] Name (was oss-server's placeholder)" "the bundled placeholder name becomes --name" -- "${DT[@]}" --by t7
check "Name = Wormhole, the servers added" 'dsec | grep -qx "Name = Wormhole" && dsec | grep -qx "Server1 = sscentral.trenchwars.org"'
# an oss-server without the directory module can't list the zone
cp "$S/zone/conf/modules.conf" "$H/bundled-modules"; printf 'chatnet\nchat\n' > "$S/zone/conf/modules.conf"; push oss-server "no directory module" >/dev/null
cp "$ZC/global.conf" "$H/g.dir-last"; cp "$ZC/modules.conf" "$H/m.dir-last"
expect refused "this oss-server has no directory module" "listing needs oss-server's directory module" -- "${DT[@]}" --by t7
check "refused before anything changed" 'cmp -s "$ZC/global.conf" "$H/g.dir-last" && cmp -s "$ZC/modules.conf" "$H/m.dir-last"'
# (the oss-server the later sections expect live: the same files as SRV5, so it takes its name)
cp "$H/bundled-modules" "$S/zone/conf/modules.conf"; SRV5=$(push oss-server "the directory module back")
expect ok "" "with it back the deploy goes ahead" -- "${DT[@]}" --by t7

echo "## the look ships only from a clean, pushed dare-zone main"
before=$(srv_snapshot)
echo "/* local edit */" >> "$L/deploy/test-zone/site/wormhole.css"
expect refused "WOULD REFUSE: uncommitted changes in .*src/dare-zone" "dry run: a local edit to the look" -- "${DT[@]}" --by t6 --dry-run
expect refused "uncommitted changes in .*src/dare-zone" "a local edit to the look is refused" -- "${DT[@]}" --by t6
git -C "$L" checkout -q -- deploy/test-zone/site/wormhole.css
git -C "$L" switch -q -c feature; echo "/* feature */" >> "$L/site/chat.css"; git -C "$L" commit -qam feature
expect refused "is on 'feature'" "a feature branch of dare-zone" -- "${DT[@]}" --by t6
git -C "$L" switch -q main
echo "/* unpushed */" >> "$L/site/chat.css"; git -C "$L" commit -qam unpushed
expect refused "is not origin/main" "an unpushed dare-zone commit" -- "${DT[@]}" --by t6
git -C "$L" reset -q --hard origin/main
check "nothing changed live" '[ "$(srv_snapshot)" = "$before" ]'
echo "/* newer look */" >> "$L/deploy/test-zone/site/wormhole.css"; L2=$(push dare-zone "newer look")
expect ok "look: keep the live dare-zone $L1" "a newer look deploys" -- "${DT[@]}" --by t6
check "deploy.json names the newer look" '[ "$(python3 -c "import json,sys; print(json.load(open(sys.argv[1]))[\"page_look\"][\"commit\"])" "$SRV/www/play/deploy.json")" = "$L2" ] && cmp -s "$SRV/www/play/wormhole.css" "$L/deploy/test-zone/site/wormhole.css"'
git -C "$L" switch -q --detach "$L1"; git -C "$L" push -q -f origin HEAD:main
expect refused "the live page's look comes from dare-zone $L2, which $L1 does not contain" "a look older than live" -- "${DT[@]}" --by t6
git -C "$L" switch -q main; git -C "$L" push -q -f origin main

echo "## the look must fit oss-client's page script"
printf '$("rank-board").hidden = false;\n' >> "$C/web/play.mjs"; P6=$(push oss-client "play.mjs looks up a new element")
expect refused "WOULD REFUSE: oss-client's play.mjs ($P6) looks up rank-board, which" "dry run: play.mjs needs an element the look lacks" -- "${DT[@]}" --by t6 --dry-run
before=$(srv_snapshot)
expect refused "looks up rank-board" "a look without play.mjs's element is refused" -- "${DT[@]}" --by t6
check "nothing changed live" '[ "$(srv_snapshot)" = "$before" ] && [ "$(field "$SRV/www/play/DEPLOYED.json" commit)" = "$SRV5" ]'
git -C "$C" rm -q web/play.mjs; P7=$(push oss-client "no page script")
expect refused "WOULD REFUSE: oss-client $P7 has no web/play.mjs" "an oss-client without web/play.mjs" -- "${DT[@]}" --by t6 --dry-run
printf 'const $ = (id) => document.getElementById(id);\nconst entry = $("entry"), button = $("start");\n' > "$C/web/play.mjs"; P8=$(push oss-client "page script back")
expect ok "DRY RUN: the checks pass" "and passes once it fits" -- "${DT[@]}" --by t6 --dry-run

echo "## open the zone"
ZP=$SRV/varlib/zone/conf/passwd.conf
printf '; zone password: any name may log in with this\nGeneral:ZonePassword = generated\n' >> "$ZP"
check "before --open: the zone has its zone password and the page Wormhole's blurb" 'grep -q ZonePassword "$ZP" && [ "$(field "$SRV/www/play/config.json" blurb)" = "Wormhole runs SubSpace Foundation Server." ]'
expect ok "(--open: tries the kit's open-zone.sh" "dry run --open says what it would do" -- "${DT[@]}" --by t6 --open --dry-run
check "dry run --open passes --open to the installer and opens nothing" 'grep -q "remote-install-test-zone.sh <that folder> .*--open" <<<"$LAST_OUT" && grep -q ZonePassword "$ZP" && [ ! -e "$FAKE/open-calls" ]'
cp "$ZP" "$H/passwd-before"; live_bin=$(shasum -a 256 < "$SRV/opt/bin/oss-server"); live_by=$(field "$SRV/www/play/DEPLOYED.json" by)
touch "$FAKE/open-refuses"
expect refused "--open: open-zone: staff.conf names with no \[Users\] entry" "--open refused for unregistered staff names" -- "${DT[@]}" --by t6 --open
rm "$FAKE/open-refuses"
check "the refusal changed nothing: logins, binary, record" 'cmp -s "$ZP" "$H/passwd-before" && [ "$(shasum -a 256 < "$SRV/opt/bin/oss-server")" = "$live_bin" ] && [ "$(field "$SRV/www/play/DEPLOYED.json" by)" = "$live_by" ] && [ ! -e "$FAKE/open-calls" ]'
expect ok "logins: open (a new name logs in with any password" "deploy --open opens the zone" -- "${DT[@]}" --by t6 --open
check "the zone password is gone, RegisterUnknown is set, the zone kept" '! grep -q ZonePassword "$ZP" && grep -qx "RegisterUnknown = yes" "$ZP" && grep -q "^Optional = example.alpha 1.0.1, example.big-ship 1.0.0$" "$SRV/varlib/zone/conf/global.conf" && [ -f "$SRV/varlib/zone/packs/example.alpha-1.0.0.zip" ] && [ "$(grep -cx "$SRV/varlib/zone" "$FAKE/open-calls")" = 1 ]'
check "the page tells players how to log in" '[ "$(field "$SRV/www/play/config.json" blurb)" = "Pick any name and a password, and play. The first time you use a name, that password becomes its own." ]'
check "the backup holds the logins as they were" 'cmp -s "$(cat "$SRV/root/backup-test-zone-latest")/passwd.conf" "$H/passwd-before"'
check "the record is t6, and nothing was flagged as changed by hand" '[ "$(field "$SRV/www/play/DEPLOYED.json" by)" = t6 ]'
expect ok "logins: open" "a later deploy without --open keeps the zone open" -- "${DT[@]}" --by t7
check "and the page still says how to log in, the zone opened only once" '[ "$(field "$SRV/www/play/config.json" blurb)" = "Pick any name and a password, and play. The first time you use a name, that password becomes its own." ] && grep -qx "RegisterUnknown = yes" "$ZP" && [ "$(grep -cx "$SRV/varlib/zone" "$FAKE/open-calls")" = 1 ]'
touch "$FAKE/break-oss-test-zone"; cp "$ZP" "$H/passwd-open"
printf 'users:Registered Meanwhile = 0123\n' >> "$ZP"; cp "$ZP" "$H/passwd-registered"
expect refused "rolling back" "a failed deploy of an open zone" -- "${DT[@]}" --by t8
check "it keeps the names players registered (passwd.conf neither backed up nor restored)" 'cmp -s "$ZP" "$H/passwd-registered" && [ ! -e "$(cat "$SRV/root/backup-test-zone-latest")/passwd.conf" ]'
expect refused "rolling back" "a failed --open deploy of a zone already open" -- "${DT[@]}" --by t8 --open
check "it says the zone is already open and leaves the logins alone" 'grep -q "already open" <<<"$LAST_OUT" && cmp -s "$ZP" "$H/passwd-registered" && [ ! -e "$(cat "$SRV/root/backup-test-zone-latest")/passwd.conf" ]'
cp "$H/passwd-before" "$ZP"
expect refused "rolling back" "--open on a closed zone that then fails to come up" -- "${DT[@]}" --by t8 --open
rm "$FAKE/break-oss-test-zone"
check "the rollback puts the closed zone's logins back" 'cmp -s "$ZP" "$H/passwd-before"'
cp "$H/passwd-open" "$ZP"
mv "$K/open-zone.sh" "$H/open-zone.sh.kept"; SRV7=$(push oss-server "kit without open-zone.sh")
expect refused "WOULD REFUSE: --open needs oss-server's deploy/test-zone/open-zone.sh, which $SRV7 does not have" "--open with a kit too old for it" -- "${DT[@]}" --by t9 --open --dry-run
mv "$H/open-zone.sh.kept" "$K/open-zone.sh"; SRV8=$(push oss-server "open-zone.sh back")

echo "## the shipped Voice Menu pack (oss-client packs/voice-menu.zip) and the voice module"
# mkpack [<name> <pack id>]: oss-client's packs/<name>/ source and the zip oss-pack makes of it (manifest [files] =
# SHA-256s of every file in the folder); default the Voice Menu pack
mkpack() { python3 - "$C/packs" "${1:-voice-menu}" "${2:-foundation.voice-menu}" <<'PY'
import hashlib, os, sys, zipfile
root, name, pid = sys.argv[1:4]; src = os.path.join(root, name)
files = {}
for d, _, fs in os.walk(src):
    for f in fs:
        rel = os.path.relpath(os.path.join(d, f), src)
        if rel != "manifest.toml":
            with open(os.path.join(src, rel), "rb") as fh:
                files[rel] = hashlib.sha256(fh.read()).hexdigest()
man = f'pack_id = "{pid}"\nversion = "1.0.0"\n\n[files]\n' + "".join(f'"{k}" = "{v}"\n' for k, v in sorted(files.items()))
with open(os.path.join(src, "manifest.toml"), "w") as fh:
    fh.write(man)
with zipfile.ZipFile(os.path.join(root, name + ".zip"), "w") as z:
    z.writestr("manifest.toml", man)
    for f in sorted(files):
        z.write(os.path.join(src, f), f)
PY
}
mkdir -p "$C/packs/voice-menu/assets/voice" "$C/packs/voice-menu/sounds/voice1"
printf 'voice\t1\tVet Pilot\nmenu\tg\tGlobal\nsay\tgh\tglobal\tHi\tHi!\n' > "$C/packs/voice-menu/assets/voice/phrases.txt"
printf 'RIFF' > "$C/packs/voice-menu/sounds/voice1/gh.wav"
mkpack; push oss-client "the shipped voice-menu pack" >/dev/null
DTV=(env TEST_ZONE_CLIENT_PACKS=voice-menu "${DT[@]}")
expect ok "pack voice-menu (oss-client packs/): .*foundation.voice-menu 1.0.0, 2 files" "the dry run offers the shipped voice-menu" -- "${DTV[@]}" --by t9 --dry-run
check "and the dry run says the voice module serves it" 'grep -q "zone conf: the voice module serves foundation.voice-menu" <<<"$LAST_OUT" && grep -q "the packs alpha big-ship voice-menu" <<<"$LAST_OUT"'
expect refused "offered both as an example" "the example voice-menu and the shipped one together" -- env TEST_ZONE_PACKS="alpha big-ship voice-menu" "${DTV[@]}" --by t9 --dry-run
printf 'voice\t1\tVet Pilot\nmenu\tg\tGlobal\nsay\tgh\tglobal\tHi\tHello!\n' > "$C/packs/voice-menu/assets/voice/phrases.txt"
push oss-client "phrases changed, pack not rebuilt" >/dev/null
expect refused "packs/voice-menu.zip in .* is not its source packs/voice-menu/: packs/<p>/assets/voice/phrases.txt is not the SHA-256" "a shipped zip that is not its source" -- "${DTV[@]}" --by t9 --dry-run
mkpack; python3 - "$C/packs/voice-menu.zip" <<'PY'
import sys, zipfile
with zipfile.ZipFile(sys.argv[1], "a") as z:
    z.writestr("scripts/extra.lua", "print(1)")
PY
push oss-client "a file the manifest does not list" >/dev/null
expect refused "holds files its manifest does not list: scripts/extra.lua" "a shipped zip with an unlisted file" -- "${DTV[@]}" --by t9 --dry-run
mkpack; push oss-client "pack rebuilt" >/dev/null
printf 'chatnet\nchat\nwebstatus\n' > "$ZC/modules.conf"
printf '\n[VoiceMenu]\n; Packs = foundation.voice-menu example.voice-menu\nPacks = example.voice-menu\nBurst = 3\n' >> "$ZC/global.conf"
cp "$ZC/global.conf" "$H/g.voice-before"; cp "$ZC/modules.conf" "$H/m.voice-before"
expect ok "voice: added foundation.voice-menu in \[VoiceMenu\] Packs, voice in modules.conf" "the deploy offers the shipped pack and turns the voice module on" -- "${DTV[@]}" --by t9
check "[Packs] Optional offers foundation.voice-menu, its zip is in the zone" 'grep -qx "Optional = example.alpha 1.0.1, example.big-ship 1.0.0, foundation.voice-menu 1.0.0" "$ZC/global.conf" && cmp -s "$SRV/varlib/zone/packs/foundation.voice-menu-1.0.0.zip" "$C/packs/voice-menu.zip"'
check "voice in modules.conf, the zone's own Packs line extended, every other line kept" 'grep -qx voice "$ZC/modules.conf" && grep -qx "Packs = example.voice-menu foundation.voice-menu" "$ZC/global.conf" && grep -qx "; Packs = foundation.voice-menu example.voice-menu" "$ZC/global.conf" && [ -z "$(diff "$H/m.voice-before" "$ZC/modules.conf" | grep "^<")" ] && [ -z "$(diff "$H/g.voice-before" "$ZC/global.conf" | grep "^<" | grep -v "^< \(Optional\|Packs\) = ")" ]'
check "the record lists the shipped pack" 'python3 -c "import json,sys; sys.exit(0 if \"voice-menu\" in json.load(open(sys.argv[1]))[\"packs\"] else 1)" "$SRV/www/play/deploy.json"'
cp "$ZC/global.conf" "$H/g.voice-on"; cp "$ZC/modules.conf" "$H/m.voice-on"
expect ok "voice: already on (nothing changed)" "deploying it again" -- "${DTV[@]}" --by t9
check "changes nothing" 'cmp -s "$ZC/global.conf" "$H/g.voice-on" && cmp -s "$ZC/modules.conf" "$H/m.voice-on"'
expect ok "" "a deploy without the shipped pack" -- "${DT[@]}" --by t9
check "leaves the voice settings alone and offers only the examples" 'grep -qx voice "$ZC/modules.conf" && grep -qx "Optional = example.alpha 1.0.1, example.big-ship 1.0.0" "$ZC/global.conf" && ! grep -q "voice: " <<<"$LAST_OUT"'

echo "## the page with Lua (a web/build.sh that needs the WASI SDK)"
cat > "$C/web/build.sh" <<'EOF'
#!/bin/bash
# fake: builds Lua, so needs WASI_SDK_PATH (as oss-client's does), and says so in build.json
set -e
repo=$(cd "$(dirname "$0")/.." && pwd); out=$1
[ -n "${WASI_SDK_PATH:-}" ] || { echo "build: Lua needs the WASI SDK: set WASI_SDK_PATH, or pass --no-scripts" >&2; exit 1; }
echo "$WASI_SDK_PATH" > "$FAKE/wasi-path"
mkdir -p "$out/pkg"
echo page > "$out/index.html"; for f in play.mjs transport.mjs pkg/oss_client.js; do echo js > "$out/$f"; done
echo wasm > "$out/pkg/oss_client_bg.wasm"
[ -f "$out/config.json" ] || cp "$repo/web/config.example.json" "$out/config.json"
scripts=true; [ -e "$FAKE/lua-lies" ] && scripts=false
printf '{"client": "oss-client", "commit": "%s", "modified": false, "scripts": %s}\n' "$(git -C "$repo" rev-parse HEAD)" "$scripts" > "$out/build.json"
EOF
P_LUA=$(push oss-client "page with Lua")
HP=$(cd "$H" && pwd)   # $H as the deploy prints it (no doubled /)
mksdk() { mkdir -p "$1/bin"; printf '#!/bin/sh\n' > "$1/bin/clang++"; chmod +x "$1/bin/clang++"; printf '%s\nwasi-libc: x\n' "$2" > "$1/VERSION"; }
mksdk "$HP/wasi34" 34.0; mksdk "$HP/wasi33" 33.0; mksdk "$HP/home/.local/wasi-sdk-34.0-arm64-macos" 34.0
mkdir -p "$HP/nohome"
NOHOME=(env HOME="$HP/nohome"); WHOME=(env HOME="$H/home")
expect refused "WOULD REFUSE: the page builds Lua, which needs the WASI SDK 34: set WASI_SDK_PATH" "dry run: Lua and no WASI SDK" -- "${NOHOME[@]}" "${DT[@]}" --by t10 --dry-run
check "it never offers to build without Lua instead" '! grep -q "no-scripts" <<<"$LAST_OUT" && grep -q "never builds the page without Lua" <<<"$LAST_OUT"'
expect refused "WOULD REFUSE: the page builds Lua with the WASI SDK 34, but $HP/wasi33 is version 33.0" "dry run: a WASI SDK 33" -- "${NOHOME[@]}" WASI_SDK_PATH="$HP/wasi33" "${DT[@]}" --by t10 --dry-run
expect refused "WOULD REFUSE: WASI_SDK_PATH=$HP/nowhere is not an unpacked WASI SDK" "dry run: WASI_SDK_PATH names no SDK" -- "${NOHOME[@]}" WASI_SDK_PATH="$HP/nowhere" "${DT[@]}" --by t10 --dry-run
rm "$H/wasi34/VERSION"
expect refused "is version unknown (no VERSION file)" "dry run: a WASI SDK with no VERSION" -- "${NOHOME[@]}" WASI_SDK_PATH="$HP/wasi34" "${DT[@]}" --by t10 --dry-run
printf '34.0\n' > "$H/wasi34/VERSION"
expect ok "page: with Lua, WASI SDK 34.0 at $HP/home/.local/wasi-sdk-34.0-arm64-macos" "dry run: WASI_SDK_PATH unset, the SDK at ~/.local is used" -- "${WHOME[@]}" "${DT[@]}" --by t10 --dry-run
check "dry run says the page is built with Lua and deploy.json records it" 'grep -q "with Lua (WASI_SDK_PATH=$HP/home/.local/wasi-sdk-34.0-arm64-macos, version 34.0)" <<<"$LAST_OUT" && grep -q "built with Lua" <<<"$LAST_OUT" && grep -q "\"page_lua\": true" <<<"$LAST_OUT"'
expect refused "WOULD REFUSE: the page builds Lua with the WASI SDK 34, but $HP/wasi33" "a WASI_SDK_PATH that is set wins over ~/.local" -- "${WHOME[@]}" WASI_SDK_PATH="$HP/wasi33" "${DT[@]}" --by t10 --dry-run
touch "$FAKE/lua-lies"
expect refused "built with Lua, but its build.json says otherwise" "a page whose build.json says no Lua is refused" -- "${NOHOME[@]}" WASI_SDK_PATH="$HP/wasi34" "${DT[@]}" --by t10
rm "$FAKE/lua-lies"
check "and nothing was deployed (the record is still the last deploy, t9)" '[ "$(field "$SRV/www/play/DEPLOYED.json" by)" = t9 ]'
expect ok "live record: .*(main, by t10)" "deploy the page with Lua" -- "${NOHOME[@]}" WASI_SDK_PATH="$HP/wasi34" "${DT[@]}" --by t10
check "the build got the WASI SDK; build.json and deploy.json say Lua" '[ "$(cat "$FAKE/wasi-path")" = "$HP/wasi34" ] && [ "$(field "$SRV/www/play/build.json" scripts)" = True ] && [ "$(field "$SRV/www/play/deploy.json" page_lua)" = True ] && [ "$(field "$SRV/www/play/deploy.json" client_commit)" = "$P_LUA" ]'

echo "## the shop, the hill and the bots (oss-server's items, hill and bots modules; foundation.hill and foundation.bots)"
# oss-server bundles the modules (zone/conf/modules.conf) and the sample catalogue (zone/conf/items.conf)
mkdir -p "$S/zone/conf"
printf 'chatnet\nchat\nscoring:persist\nauth_file\nextension\nvoice\nhill\nbots\nitems\n; webstatus\n; directory\n' > "$S/zone/conf/modules.conf"
printf ';; the sample catalogue\n[ Items ]\nCategory1 = Power\n\n[ Item1 ]\nName = Capacitor Bank\nBuy = 400\nSell = 200\nShips = all\nMax = 4\nProps = energy:150\n' > "$S/zone/conf/items.conf"
SRV_F=$(push oss-server "the bundled zone has items, hill and bots")
# oss-client: Time Trial and Hill (examples/), the Bots pack (packs/bots), and the bot program's crate
mkzip time-trial foundation.time-trial 1.0.0; mkzip hill foundation.hill 1.0.0; readme
mkdir -p "$C/packs/bots/scripts" "$C/crates/oss-bot"
printf 'print("bots")\n' > "$C/packs/bots/scripts/main.lua"
mkpack bots foundation.bots
printf '[package]\nname = "oss-bot"\n' > "$C/crates/oss-bot/Cargo.toml"
printf '%s\n' "$SRV_F" > "$C/oss-server.rev"
P_F=$(push oss-client "time-trial, hill, the Bots pack and oss-bot")
# the live zone, as an older oss-server's --init-zone made it: arenas, groups, no shop, hill or bots
mkdir -p "$SRV/varlib/zone/arenas/(default)" "$SRV/varlib/zone/arenas/scf" "$ZC/groupdef.dir"
printf '[ General ]\nMap = smallmap.lvl\n\n[ Modules ]\n; this key holds the names of the modules\nAttachModules = points_kill points_flag\n;; oss-server: add `items` to run the shop\n\n[ Packs ]\n' > "$SRV/varlib/zone/arenas/(default)/arena.conf"
printf '#include arenas/(default)/arena.conf\n\n[ General ]\n\nMap = scf.lvl\nLevelFiles = scf-demo.lvz\n' > "$SRV/varlib/zone/arenas/scf/arena.conf"
printf '; conf/groups/smod\n\nseesysoplogarena\ncmd_aa\n' > "$ZC/groupdef.dir/smod"
printf '; conf/groups/mod\nseemodchat\n' > "$ZC/groupdef.dir/mod"
DEFA="$SRV/varlib/zone/arenas/(default)/arena.conf" SCFA=$SRV/varlib/zone/arenas/scf/arena.conf SMOD=$ZC/groupdef.dir/smod
snap_feat() { mkdir -p "$H/$1"; for f in global.conf modules.conf; do cp "$ZC/$f" "$H/$1/$f"; done; cp "$DEFA" "$H/$1/default.conf"; cp "$SCFA" "$H/$1/scf.conf"; cp "$SMOD" "$H/$1/smod"; }
same_feat() { for f in global.conf modules.conf; do cmp -s "$ZC/$f" "$H/$1/$f" || return 1; done; cmp -s "$DEFA" "$H/$1/default.conf" && cmp -s "$SCFA" "$H/$1/scf.conf" && cmp -s "$SMOD" "$H/$1/smod"; }
kept_lines() { [ -z "$(diff "$H/$1/$2" "$3" | grep "^<")" ]; }
snap_feat feat-before
BOTB='printf "oss-bot %s\n" "$(git -C "$1" rev-parse HEAD)" > "$3"; chmod +x "$3"; echo "$2" > "$FAKE/bot-core"'
DTF=(env HOME="$HP/nohome" WASI_SDK_PATH="$HP/wasi34" TEST_ZONE_PACKS="alpha big-ship time-trial hill" TEST_ZONE_CLIENT_PACKS="voice-menu bots"
  TEST_ZONE_BOT_BUILD_CMD="$BOTB" "${DT[@]}")
before=$(srv_snapshot)
expect ok "DRY RUN: the checks pass" "dry run: the shop, the hill and the bots" -- "${DTF[@]}" --by t11 --dry-run
check "it counts the CAPS_ACK" 'grep -q "CAPS_ACK with these 6 packs: 380 of 480 bytes" <<<"$LAST_OUT"'
check "it would build oss-bot from the same oss-client" 'grep -q "then: docker run .* cargo build --release --locked -p oss-bot  (oss-client $P_F" <<<"$LAST_OUT" && grep -q "bots: oss-bot from oss-client $P_F" <<<"$LAST_OUT"'
check "it names the modules and what the installer turns on" 'grep -q "server modules: items hill bots" <<<"$LAST_OUT" && grep -q "zone conf: turned on where missing (every other line kept): items hill bots" <<<"$LAST_OUT" && grep -q "\[Hill\] X 498 Y 388 Radius 10 in arenas/scf/arena.conf" <<<"$LAST_OUT"'
check "it ships the bundled zone files" 'grep -q "copy bin/ kit/ zone/ packs/ arenas/ play/ deploy/" <<<"$LAST_OUT"'
check "and changed nothing (nothing built, nothing on the server)" '[ "$(srv_snapshot)" = "$before" ] && [ ! -e "$FAKE/bot-core" ]'
expect ok "pack bots (oss-client packs/): .*foundation.bots 1.0.0, 1 files" "by default it offers the shipped voice-menu and bots" -- env -u TEST_ZONE_CLIENT_PACKS HOME="$HP/nohome" WASI_SDK_PATH="$HP/wasi34" "${DT[@]}" --by t11 --dry-run
check "both of them" 'grep -q "pack voice-menu (oss-client packs/)" <<<"$LAST_OUT"'

echo "## more packs than one CAPS_ACK holds"
mkzip c1 example.c1 1.0.0; mkzip c2 example.c2 1.0.0; readme; push oss-client "two more examples" >/dev/null
expect ok "CAPS_ACK with these 7 packs: 432 of 480 bytes" "seven packs fit" -- "${DTF[@]/#TEST_ZONE_PACKS=*/TEST_ZONE_PACKS=alpha big-ship time-trial hill c1}" --by t11 --dry-run
expect refused "WOULD REFUSE: 8 packs offered: their CAPS_ACK is 484 bytes, over the 480 one datagram holds" "dry run: eight packs are refused" -- "${DTF[@]/#TEST_ZONE_PACKS=*/TEST_ZONE_PACKS=alpha big-ship time-trial hill c1 c2}" --by t11 --dry-run
expect refused "8 packs offered: their CAPS_ACK is 484 bytes" "a deploy of eight packs is refused" -- "${DTF[@]/#TEST_ZONE_PACKS=*/TEST_ZONE_PACKS=alpha big-ship time-trial hill c1 c2}" --by t11
check "before anything was built or changed" '[ "$(srv_snapshot)" = "$before" ] && [ ! -e "$FAKE/bot-core" ]'

echo "## an oss-server with pack_list: the whole list in PACK_LIST frames"
mkzip c3 example.c3 1.0.0; mkzip c4 example.c4 1.0.0; mkzip c5 example.c5 1.0.0; mkzip c6 example.c6 1.0.0; readme
push oss-client "four more examples" >/dev/null
TWELVE="TEST_ZONE_PACKS=alpha big-ship time-trial hill c1 c2 c3 c4 c5 c6"
expect refused "WOULD REFUSE: 12 packs offered: their CAPS_ACK is 692 bytes, .*(this oss-server has no pack_list)" "an oss-server without pack_list: twelve packs are refused" -- "${DTF[@]/#TEST_ZONE_PACKS=*/$TWELVE}" --by t11 --dry-run
mkdir -p "$S/crates/oss-server/src/modules"
printf 'fn caps_ack() {\n    let grant_pack_list = caps.caps.pack_list;\n}\n' > "$S/crates/oss-server/src/modules/extension.rs"
push oss-server "extension grants pack_list" >/dev/null
expect ok "PACK_LIST (oss-server grants pack_list): all 12 packs, in 2 frame(s) of at most 480 bytes (limit 64 packs)" "dry run: twelve packs with pack_list" -- "${DTF[@]/#TEST_ZONE_PACKS=*/$TWELVE}" --by t11 --dry-run
check "it says what older clients get: the first eight, in the order the zone lists them" 'grep -q "older clients (no pack_list): the first 8 of 12 packs fit their CAPS_ACK (example.alpha example.big-ship foundation.bots example.c1 example.c2 example.c3 example.c4 example.c5); the rest are left out for them" <<<"$LAST_OUT"'
check "no 480-byte refusal" '! grep -q "REFUSE" <<<"$LAST_OUT"'
expect ok "older clients (no pack_list): all 6 packs fit their CAPS_ACK (380 of 480 bytes)" "six packs: older clients get them all" -- "${DTF[@]}" --by t11 --dry-run
check "in one frame" 'grep -q "PACK_LIST (oss-server grants pack_list): all 6 packs, in 1 frame(s)" <<<"$LAST_OUT"'
expect refused "12 packs offered, over the 10 this deploy allows" "a deploy over TEST_ZONE_PACK_LIST_MAX is refused" -- env TEST_ZONE_PACK_LIST_MAX=10 "${DTF[@]/#TEST_ZONE_PACKS=*/$TWELVE}" --by t11
expect refused "WOULD REFUSE: TEST_ZONE_PACK_LIST_MAX='lots' is not a number" "a TEST_ZONE_PACK_LIST_MAX that is not a number" -- env TEST_ZONE_PACK_LIST_MAX=lots "${DTF[@]}" --by t11 --dry-run
check "before anything was built or changed" '[ "$(srv_snapshot)" = "$before" ] && [ ! -e "$FAKE/bot-core" ]'
git -C "$S" rm -rq crates/oss-server; push oss-server "no pack_list again" >/dev/null

echo "## refusals for the shop, the hill and the bots"
printf 'chatnet\nchat\nitems\nvoice\n; directory\n' > "$S/zone/conf/modules.conf"; push oss-server "no hill or bots module" >/dev/null
expect refused "WOULD REFUSE: foundation.hill is offered, but oss-server .* has no hill module" "dry run: the hill pack on an oss-server without the module" -- "${DTF[@]}" --by t11 --dry-run
check "and the bots pack too" 'grep -q "WOULD REFUSE: foundation.bots is offered, but oss-server .* has no bots module" <<<"$LAST_OUT" && grep -q "WOULD REFUSE: foundation.bots is staged, but this oss-server has no bots module" <<<"$LAST_OUT"'
printf 'chatnet\nchat\nscoring:persist\nauth_file\nextension\nvoice\nhill\nbots\nitems\n; webstatus\n; directory\n' > "$S/zone/conf/modules.conf"; push oss-server "the modules back" >/dev/null
git -C "$C" rm -rq crates/oss-bot; push oss-client "no oss-bot" >/dev/null
expect refused "WOULD REFUSE: foundation.bots is offered, but oss-client .* has no crates/oss-bot" "dry run: the bots pack from an oss-client without oss-bot" -- "${DTF[@]}" --by t11 --dry-run
mkdir -p "$C/crates/oss-bot"; printf '[package]\nname = "oss-bot"\n' > "$C/crates/oss-bot/Cargo.toml"; push oss-client "oss-bot back" >/dev/null
touch "$FAKE/bad-bot"
expect refused "the oss-bot build is not a Linux x86-64 executable" "an oss-bot built for the wrong system" -- "${DTF[@]}" --by t11
rm "$FAKE/bad-bot"
nb_f=$(nbackups)
sed -i.bak 's/^AttachModules = points_kill points_flag$/AttachModules = points_kill buy/' "$DEFA"; rm -f "$DEFA.bak"; cp "$DEFA" "$H/default.buy"
expect refused "arenas/(default)/arena.conf attaches buy, which also answers ?buy" "a public arena that attaches buy is refused" -- "${DTF[@]}" --by t11
check "in the preflight: no backup, the zone and the record as they were" '[ "$(nbackups)" = "$nb_f" ] && cmp -s "$DEFA" "$H/default.buy" && cmp -s "$ZC/modules.conf" "$H/feat-before/modules.conf" && [ ! -e "$SRV/opt/bin/oss-bot" ] && [ "$(field "$SRV/www/play/DEPLOYED.json" by)" = t10 ]'
cp "$H/feat-before/default.conf" "$DEFA"
sed -i.bak 's/^Map = scf.lvl$/Map = other.lvl/' "$SCFA"; rm -f "$SCFA.bak"
expect refused "arenas/scf/arena.conf uses the map other.lvl, not scf.lvl" "an scf arena on another map is refused" -- "${DTF[@]}" --by t11
check "in the preflight too" '[ "$(nbackups)" = "$nb_f" ] && cmp -s "$ZC/modules.conf" "$H/feat-before/modules.conf" && [ ! -e "$ZC/items.conf" ]'
cp "$H/feat-before/scf.conf" "$SCFA"

echo "## the deploy turns them on, keeping every other line"
expect ok "shop/hill/bots (items hill bots): added items in modules.conf, \[Items\] with the sample catalogue in global.conf, conf/items.conf (the sample catalogue), items in arenas/(default)/arena.conf AttachModules, hill in modules.conf, \[Hill\] in arenas/scf/arena.conf, bots in modules.conf, managebots in conf/groupdef.dir/smod (checked on a copy" "the deploy turns on the shop, the hill and the bots" -- "${DTF[@]}" --by t11
check "items, hill and bots in modules.conf, after everything that was there" 'tail -n 12 "$ZC/modules.conf" | grep -qx items && tail -n 8 "$ZC/modules.conf" | grep -qx hill && tail -n 3 "$ZC/modules.conf" | grep -qx bots && kept_lines feat-before modules.conf "$ZC/modules.conf"'
check "[Items] includes the bundled sample catalogue; only [Packs] Optional changed among the lines there" 'sed -n "/^\[ Items \]/,\$p" "$ZC/global.conf" | grep -qx "#include conf/items.conf" && cmp -s "$ZC/items.conf" "$S/zone/conf/items.conf" && [ -z "$(diff "$H/feat-before/global.conf" "$ZC/global.conf" | grep "^<" | grep -v "^< Optional = ")" ]'
check "items attached in the public arenas, the arena's other lines kept" 'grep -qx "AttachModules = points_kill points_flag items" "$DEFA" && [ "$(diff "$H/feat-before/default.conf" "$DEFA" | grep -c "^<")" = 1 ] && grep -q ";; oss-server: add .items. to run the shop" "$DEFA"'
check "the hill in scf, at the great hall's pod" 'sed -n "/^\[ Hill \]/,\$p" "$SCFA" | grep -qx "X = 498" && sed -n "/^\[ Hill \]/,\$p" "$SCFA" | grep -qx "Y = 388" && sed -n "/^\[ Hill \]/,\$p" "$SCFA" | grep -qx "Radius = 10" && kept_lines feat-before scf.conf "$SCFA"'
check "managebots for smod" 'grep -qx managebots "$SMOD" && kept_lines feat-before smod "$SMOD"'
check "oss-bot is the build of the same oss-client, beside oss-server, on the pinned oss-core" 'grep -q "^oss-bot $(git -C "$C" rev-parse HEAD)$" "$SRV/opt/bin/oss-bot" && [ -x "$SRV/opt/bin/oss-bot" ] && [ "$(cat "$FAKE/bot-core")" = "$(cd "$H/src/oss-core" && pwd)" ]'
check "the zone offers the six packs" 'grep -qx "Optional = example.alpha 1.0.1, example.big-ship 1.0.0, foundation.bots 1.0.0, foundation.hill 1.0.0, foundation.time-trial 1.0.0, foundation.voice-menu 1.0.0" "$ZC/global.conf"'
B=$(cat "$SRV/root/backup-test-zone-latest")
check "the backup holds the files as they were, and lists the catalogue it had none of" 'cmp -s "$B/zone/arenas/(default)/arena.conf" "$H/feat-before/default.conf" && cmp -s "$B/zone/arenas/scf/arena.conf" "$H/feat-before/scf.conf" && cmp -s "$B/zone/conf/groupdef.dir/smod" "$H/feat-before/smod" && grep -qx conf/items.conf "$B/zone-absent" && cmp -s "$B/modules.conf" "$H/feat-before/modules.conf"'
snap_feat feat-on; cp "$ZC/items.conf" "$H/feat-on/items.conf"
expect ok "shop/hill/bots (items hill bots): already on (nothing changed); kept the zone's own \[Items\], items attached in arenas/(default)/arena.conf, the arena's own \[Hill\] in arenas/scf/arena.conf, managebots in conf/groupdef.dir/smod" "deploying again" -- "${DTF[@]}" --by t11
check "changes nothing" 'same_feat feat-on && cmp -s "$ZC/items.conf" "$H/feat-on/items.conf"'

echo "## a failed deploy puts them back"
for f in global.conf modules.conf; do cp "$H/feat-before/$f" "$ZC/$f"; done
cp "$H/feat-before/default.conf" "$DEFA"; cp "$H/feat-before/scf.conf" "$SCFA"; cp "$H/feat-before/smod" "$SMOD"; rm "$ZC/items.conf"
echo "oss-bot old" > "$SRV/opt/bin/oss-bot"
snap_feat feat-off
touch "$FAKE/break-oss-test-zone"
expect refused "rolling back" "the zone does not come up with them on" -- "${DTF[@]}" --by t12
rm "$FAKE/break-oss-test-zone"
check "the restore commands name the zone files and oss-bot" 'grep -q "cp -a .*/backup-test-zone-[^ ]*/zone/\. .*/varlib/zone/" <<<"$LAST_OUT" && grep -q "zone-absent" <<<"$LAST_OUT" && grep -q "install -m 0755 .*/oss-bot .*/opt/bin/oss-bot" <<<"$LAST_OUT"'
check "every file as it was, the catalogue it added removed, the old oss-bot back" 'same_feat feat-off && [ ! -e "$ZC/items.conf" ] && [ "$(cat "$SRV/opt/bin/oss-bot")" = "oss-bot old" ] && [ "$(field "$SRV/www/play/DEPLOYED.json" by)" = t11 ]'

echo "## a zone's own catalogue and hill are kept"
printf '\n[ Items ]\nStartMoney = 50\n' >> "$ZC/global.conf"
printf '\n[ Hill ]\nX = 100\nY = 100\nRadius = 5\n' >> "$SCFA"
printf '[ Item9 ]\nName = Mine\n' > "$ZC/items.conf"; cp "$ZC/items.conf" "$H/items.own"
snap_feat feat-own
expect ok "kept the zone's own \[Items\], the arena's own \[Hill\] in arenas/scf/arena.conf" "a deploy over the zone's own [Items] and [Hill]" -- "${DTF[@]}" --by t12
check "they stay as the zone set them" '! grep -q "#include conf/items.conf" "$ZC/global.conf" && cmp -s "$ZC/items.conf" "$H/items.own" && [ "$(grep -c "^\[ Hill \]" "$SCFA")" = 1 ] && grep -qx "Radius = 5" "$SCFA" && cmp -s "$SCFA" "$H/feat-own/scf.conf"'
check "while the modules, the attachment and managebots are added" 'grep -qx items "$ZC/modules.conf" && grep -qx bots "$ZC/modules.conf" && grep -qx "AttachModules = points_kill points_flag items" "$DEFA" && grep -qx managebots "$SMOD" && grep -q "^oss-bot " "$SRV/opt/bin/oss-bot" && ! grep -q old "$SRV/opt/bin/oss-bot"'
expect ok "" "a deploy without the hill and bots packs" -- env HOME="$HP/nohome" WASI_SDK_PATH="$HP/wasi34" "${DT[@]}" --by t13
check "keeps the shop on and leaves the hill and bots settings alone" 'grep -q "shop/hill/bots (items): already on (nothing changed)" <<<"$LAST_OUT" && grep -qx hill "$ZC/modules.conf" && grep -qx bots "$ZC/modules.conf" && grep -q "^oss-bot " "$SRV/opt/bin/oss-bot"'

echo "## Zone Commands turns on command discovery (oss-server's cmdlist module; example.zone-commands)"
mkzip zone-commands example.zone-commands 1.0.0; readme; push oss-client "zone-commands" >/dev/null
DTZ=("${DTF[@]/#TEST_ZONE_PACKS=*/TEST_ZONE_PACKS=alpha big-ship time-trial hill zone-commands}")
expect refused "WOULD REFUSE: example.zone-commands is offered, but oss-server .* has no cmdlist module" "dry run: Zone Commands on an oss-server without cmdlist" -- "${DTZ[@]}" --by t13 --dry-run
check "and the installer would refuse too" 'grep -q "WOULD REFUSE: example.zone-commands is staged, but this oss-server has no cmdlist module" <<<"$LAST_OUT"'
printf 'chatnet\nchat\nscoring:persist\nauth_file\nextension\ncmdman\nvoice\nhill\nbots\ncmdlist\nitems\n; webstatus\n; directory\n' > "$S/zone/conf/modules.conf"
push oss-server "the bundled zone has cmdlist" >/dev/null
expect ok "cmdlist: command discovery, in modules.conf (after extension and cmdman)" "dry run: it says it would turn cmdlist on" -- "${DTZ[@]}" --by t13 --dry-run
check "among the server modules and the ones turned on" 'grep -q "server modules: items hill bots cmdlist" <<<"$LAST_OUT" && grep -q "zone conf: turned on where missing (every other line kept): items hill bots cmdlist" <<<"$LAST_OUT"'
cp "$ZC/modules.conf" "$H/m.cmd-before"
expect ok "shop/hill/bots (items hill bots cmdlist): added cmdlist in modules.conf" "the deploy turns cmdlist on" -- "${DTZ[@]}" --by t13
check "cmdlist last in modules.conf, every line kept, the pack offered" '[ "$(grep -v "^\(;.*\)\?$" "$ZC/modules.conf" | tail -n 1)" = cmdlist ] && [ -z "$(diff "$H/m.cmd-before" "$ZC/modules.conf" | grep "^<")" ] && grep -q "example.zone-commands 1.0.0" "$ZC/global.conf"'
cp "$ZC/modules.conf" "$H/m.cmd-on"
expect ok "shop/hill/bots (items hill bots cmdlist): already on (nothing changed)" "deploying it again" -- "${DTZ[@]}" --by t13
check "changes nothing" 'cmp -s "$ZC/modules.conf" "$H/m.cmd-on"'
expect ok "" "a deploy without Zone Commands" -- env HOME="$HP/nohome" WASI_SDK_PATH="$HP/wasi34" "${DT[@]}" --by t13
check "leaves cmdlist on" '! grep -q "cmdlist in modules.conf" <<<"$LAST_OUT" && grep -qx cmdlist "$ZC/modules.conf"'

echo "## ship skins and name effects (oss-server's grants, skins and nameeffects modules; example.skins and foundation.name-fx)"
mkzip skins example.skins 1.0.0; mkzip name-fx foundation.name-fx 1.1.0; readme; push oss-client "skins and name-fx" >/dev/null
DTS=("${DTF[@]/#TEST_ZONE_PACKS=*/TEST_ZONE_PACKS=alpha skins name-fx}")
expect refused "WOULD REFUSE: example.skins is offered, but oss-server .* has no skins module" "dry run: the skins pack on an oss-server without the skins module" -- "${DTS[@]}" --by t14 --dry-run
check "the name effects pack too, and the installer would refuse" 'grep -q "WOULD REFUSE: foundation.name-fx is offered, but oss-server .* has no nameeffects module" <<<"$LAST_OUT" && grep -q "WOULD REFUSE: foundation.name-fx is staged, but this oss-server has no nameeffects module (with grants)" <<<"$LAST_OUT"'
# as oss-server bundles them: grants, skins and nameeffects commented out, shipvisual on
printf 'chatnet\nchat\nscoring:persist\nauth_file\nextension\ncmdman\nvoice\nhill\nbots\ncmdlist\nshipvisual\n; grants\n; nameeffects\nitems\n; webstatus\n; directory\n' > "$S/zone/conf/modules.conf"
push oss-server "the bundled zone has grants and nameeffects, no skins" >/dev/null
expect refused "WOULD REFUSE: example.skins is offered, but oss-server .* has no skins module (zone/conf/modules.conf), which skins needs" "dry run: still no skins module" -- "${DTS[@]}" --by t14 --dry-run
check "but name effects would do" '! grep -q "foundation.name-fx is offered" <<<"$LAST_OUT"'
printf 'chatnet\nchat\nscoring:persist\nauth_file\nextension\ncmdman\nvoice\nhill\nbots\ncmdlist\nshipvisual\n; grants\n; skins\n; nameeffects\nitems\n; webstatus\n; directory\n' > "$S/zone/conf/modules.conf"
push oss-server "the bundled zone has grants, skins and nameeffects" >/dev/null
expect ok "skins: grants, shipvisual and skins in modules.conf; \[Skins\] Pack example.skins, Free 1 2 (Ember, Glacier: everyone), Staff 3 (Gold)" "dry run: it says it would turn skins and name effects on" -- "${DTS[@]}" --by t14 --dry-run
check "with who may wear what, among the modules turned on" 'grep -q "server modules: items hill bots cmdlist grants skins nameeffects" <<<"$LAST_OUT" && grep -q "zone conf: turned on where missing (every other line kept): items bots skins nameeffects" <<<"$LAST_OUT" && grep -q "Free 1 2 3 (Flames, Sparkles, Smoke: everyone), Staff 4 5 6 (Electric, Frost, Orbit)" <<<"$LAST_OUT"'
# the kept zone: a default group, and a [Skins] with only comments, as oss-server's bundled global.conf has it
GDEF=$ZC/groupdef.dir/default
printf '; conf/groups/default\n\ncmd_help\ncmd_go\n' > "$GDEF"
printf '\n;; Ship skins (the skins module)\n[Skins]\n;; The pack with the skin sheets\n; Pack = example.skins\n; Free = 1\n\n[SkinSquads]\n; Vanguard = 2\n' >> "$ZC/global.conf"
sk_snap() { mkdir -p "$H/$1/groupdef.dir"; for f in global.conf modules.conf groupdef.dir/default groupdef.dir/smod; do cp "$ZC/$f" "$H/$1/$f"; done; }
sk_same() { for f in global.conf modules.conf groupdef.dir/default groupdef.dir/smod; do cmp -s "$ZC/$f" "$H/$1/$f" || return 1; done; }
sk_snap sk-before
expect ok "shop/hill/bots (items bots skins nameeffects): added grants in modules.conf, shipvisual in modules.conf, skins in modules.conf, \[Skins\] settings in global.conf, cmd_skin in conf/groupdef.dir/default, nameeffects in modules.conf, \[NameEffects\] in global.conf, cmd_nameeffect in conf/groupdef.dir/default, cmd_grant cmd_revoke cmd_grants in conf/groupdef.dir/smod" "the deploy turns skins and name effects on" -- "${DTS[@]}" --by t14
check "grants, shipvisual, skins and nameeffects last in modules.conf, in that order; every line kept" '[ "$(grep -vx "\(;.*\)\?" "$ZC/modules.conf" | tail -n 4 | tr "\n" " ")" = "grants shipvisual skins nameeffects " ] && kept_lines sk-before modules.conf "$ZC/modules.conf"'
check "the skins settings go in the zone's [Skins], before [SkinSquads]" '[ "$(grep -c "^\[Skins\]" "$ZC/global.conf")" = 1 ] && sed -n "/^\[Skins\]/,/^\[SkinSquads\]/p" "$ZC/global.conf" > "$H/sk.sec" && grep -qx "Pack = example.skins" "$H/sk.sec" && grep -qx "Skin3 = Warbird, Gold" "$H/sk.sec" && grep -qx "Free = 1 2" "$H/sk.sec" && grep -qx "Staff = 3" "$H/sk.sec" && grep -qx "; Free = 1" "$H/sk.sec"'
check "a [NameEffects]: Flames, Sparkles and Smoke for everyone, the rest for staff" 'sed -n "/^\[ NameEffects \]/,\$p" "$ZC/global.conf" > "$H/nfx.sec" && grep -qx "Pack = foundation.name-fx" "$H/nfx.sec" && grep -qx "Effect6 = Orbit" "$H/nfx.sec" && grep -qx "Free = 1 2 3" "$H/nfx.sec" && grep -qx "Staff = 4 5 6" "$H/nfx.sec"'
check "global.conf: only [Packs] Optional changed among the lines there; both packs offered" '[ -z "$(diff "$H/sk-before/global.conf" "$ZC/global.conf" | grep "^<" | grep -v "^< Optional = ")" ] && grep "^Optional = " "$ZC/global.conf" | grep -q "example.skins 1.0.0" && grep "^Optional = " "$ZC/global.conf" | grep -q "foundation.name-fx 1.1.0"'
check "?skin and ?nameeffect for everyone, the grant commands for smod; the groups' other lines kept" 'grep -qx cmd_skin "$GDEF" && grep -qx cmd_nameeffect "$GDEF" && kept_lines sk-before groupdef.dir/default "$GDEF" && grep -qx cmd_grant "$SMOD" && grep -qx cmd_revoke "$SMOD" && grep -qx cmd_grants "$SMOD" && kept_lines sk-before groupdef.dir/smod "$SMOD"'
B=$(cat "$SRV/root/backup-test-zone-latest")
check "the backup holds the default group as it was" 'cmp -s "$B/zone/conf/groupdef.dir/default" "$H/sk-before/groupdef.dir/default"'
sk_snap sk-on
expect ok "shop/hill/bots (items bots skins nameeffects): already on (nothing changed); .*the zone's own \[Skins\], cmd_skin in conf/groupdef.dir/default, the zone's own \[NameEffects\]" "deploying it again" -- "${DTS[@]}" --by t14
check "changes nothing" 'sk_same sk-on'
for f in global.conf modules.conf groupdef.dir/default groupdef.dir/smod; do cp "$H/sk-before/$f" "$ZC/$f"; done
touch "$FAKE/break-oss-test-zone"
expect refused "rolling back" "a failed deploy with skins and name effects" -- "${DTS[@]}" --by t15
rm "$FAKE/break-oss-test-zone"
check "puts every file back as it was" 'sk_same sk-before'
printf '\n[ NameEffects ]\nPack = foundation.name-fx\nEffect6 = Orbit\nFree = 6\n' >> "$ZC/global.conf"
expect ok "kept .*the zone's own \[NameEffects\]" "a zone with its own [NameEffects]" -- "${DTS[@]}" --by t15
check "keeps it as the zone set it, and adds the skins" '[ "$(grep -c "NameEffects \]" "$ZC/global.conf")" = 1 ] && grep -qx "Free = 6" "$ZC/global.conf" && ! grep -qx "Free = 1 2 3" "$ZC/global.conf" && grep -qx "Free = 1 2" "$ZC/global.conf" && grep -qx nameeffects "$ZC/modules.conf"'
expect ok "" "a deploy without the skins and name effects packs" -- "${DTF[@]}" --by t15
check "leaves them on and their settings alone" '! grep -q "skins in modules.conf" <<<"$LAST_OUT" && grep -qx skins "$ZC/modules.conf" && grep -qx "Free = 6" "$ZC/global.conf" && grep -qx cmd_skin "$GDEF"'

echo "## the Shop pack and rewards (example.shop; oss-server's items and rewards modules)"
DTP=("${DTF[@]/#TEST_ZONE_PACKS=*/TEST_ZONE_PACKS=alpha shop}")
expect refused "WOULD REFUSE: no examples/shop.zip in .*: this oss-client has no Shop pack (example.shop) yet" "dry run: shop offered from an oss-client without examples/shop.zip" -- "${DTP[@]}" --by t16 --dry-run
mkzip shop example.shop 1.0.0; readme; push oss-client "the Shop pack" >/dev/null
expect refused "WOULD REFUSE: example.shop is offered, but oss-server .* has no rewards module" "dry run: the Shop pack on an oss-server without rewards" -- "${DTP[@]}" --by t16 --dry-run
check "and the installer would refuse it too" 'grep -q "WOULD REFUSE: example.shop is staged, but this oss-server has no items and rewards modules" <<<"$LAST_OUT"'
printf 'chatnet\nchat\nscoring:persist\nauth_file\nextension\ncmdman\nvoice\nhill\nbots\ncmdlist\nshipvisual\n; grants\n; skins\n; nameeffects\nitems\nrewards\n; webstatus\n; directory\n' > "$S/zone/conf/modules.conf"
mkdir -p "$S/zone/conf/groupdef.dir"; printf '; conf/groups/default\ncmd_help\ncmd_buy\ncmd_sell\ncmd_shop\ncmd_money\ncmd_iteminfo\ncmd_shipitems\ncmd_use\n' > "$S/zone/conf/groupdef.dir/default"
push oss-server "the bundled zone has rewards, and the shop's capabilities" >/dev/null
expect ok "rewards: in modules.conf (after items); attached where items is; \[Rewards\] in that arena.conf: KillMoney 50, KillExp 5," "dry run: the rewards settings" -- "${DTP[@]}" --by t16 --dry-run
check "the shop pack offered, rewards among the modules, the wallet database named" 'grep -q "^pack shop: " <<<"$LAST_OUT" && grep -q "server modules: items rewards hill bots cmdlist" <<<"$LAST_OUT" && grep -q "FlagPickupMoney 20, FlagWinMoney 500, FlagWinExp 50, GoalMoney 100, GoalTeamMoney 25, OnlineMoney 10," <<<"$LAST_OUT" && grep -q "the zone stopped and its wallet database (data/oss.db in the zone, or \[Persist\] Database) copied to <backup>/db/" <<<"$LAST_OUT"'
# the kept zone: wallets in data/oss.db (with a -wal), a mod group, and staff lines added by hand
GMOD=$ZC/groupdef.dir/mod DB=$SRV/varlib/zone/data/oss.db
printf '\n; added by hand\ncmd_give\n' >> "$SMOD"
printf '[(global)]\nBoss = sysop\nHelper = smod ; by hand\n' > "$ZC/staff.conf"
mkdir -p "$SRV/varlib/zone/data"; printf 'wallets v1\n' > "$DB"; printf 'wal v1\n' > "$DB-wal"
# an arena of the zone's own that sets its own AttachModules (so (default)'s does not reach it), and a
# groupdef.dir/default from before the items module (cmd_buy only, as the ASSS sample)
XA="$SRV/varlib/zone/arenas/duel/arena.conf"; mkdir -p "${XA%/*}"
printf '#include arenas/(default)/arena.conf\n\n[ Modules ]\nAttachModules = points_kill\n' > "$XA"
printf '; conf/groups/default\ncmd_help\ncmd_buy\ncmd_skin\n; by hand\ncmd_where\n' > "$GDEF"
rw_snap() { mkdir -p "$H/$1"; cp "$ZC/modules.conf" "$GMOD" "$SMOD" "$ZC/staff.conf" "$DEFA" "$H/$1/"; cp "$XA" "$H/$1/duel.conf"; cp "$GDEF" "$H/$1/default"; }
rw_same() { cmp -s "$ZC/modules.conf" "$H/$1/modules.conf" && cmp -s "$GMOD" "$H/$1/mod" && cmp -s "$SMOD" "$H/$1/smod" && cmp -s "$ZC/staff.conf" "$H/$1/staff.conf" && cmp -s "$DEFA" "$H/$1/arena.conf" && cmp -s "$XA" "$H/$1/duel.conf" && cmp -s "$GDEF" "$H/$1/default"; }
rw_snap rw-before
: > "$FAKE/calls"
expect ok "shop/hill/bots (items bots rewards): added items in arenas/duel/arena.conf AttachModules, cmd_sell cmd_shop cmd_money cmd_iteminfo cmd_shipitems cmd_use in conf/groupdef.dir/default, rewards in modules.conf, rewards in arenas/(default)/arena.conf AttachModules, rewards in arenas/duel/arena.conf AttachModules, \[Rewards\] in arenas/(default)/arena.conf, cmd_showmoney privcmd_showmoney in conf/groupdef.dir/mod, privcmd_give cmd_giveexp privcmd_giveexp cmd_setmoney privcmd_setmoney in conf/groupdef.dir/smod" "the deploy turns rewards on" -- "${DTP[@]}" --by t16
check "rewards after items in modules.conf; every line kept" '[ "$(grep -nx rewards "$ZC/modules.conf" | cut -d: -f1)" -gt "$(grep -nx items "$ZC/modules.conf" | cut -d: -f1)" ] && kept_lines rw-before modules.conf "$ZC/modules.conf"'
check "attached beside items, with Wormhole's amounts; MinPlayers left alone" 'grep -q "^AttachModules = .*items rewards$" "$DEFA" && sed -n "/^\[ Rewards \]/,\$p" "$DEFA" > "$H/rw.sec" && [ "$(grep -cxE "KillMoney = 50|KillExp = 5|FlagPickupMoney = 20|FlagWinMoney = 500|FlagWinExp = 50|GoalMoney = 100|GoalTeamMoney = 25|OnlineMoney = 10|OnlineInterval = 60" "$H/rw.sec")" = 9 ] && ! grep -q "^MinPlayers" "$H/rw.sec" && [ -z "$(diff "$H/rw-before/arena.conf" "$DEFA" | grep "^<" | grep -v "^< AttachModules = ")" ]'
check "showmoney for mod, the rest for smod; the hand-added cmd_give and every other line kept" 'grep -qx cmd_showmoney "$GMOD" && grep -qx privcmd_showmoney "$GMOD" && kept_lines rw-before mod "$GMOD" && [ "$(grep -cx cmd_give "$SMOD")" = 1 ] && grep -qx privcmd_setmoney "$SMOD" && kept_lines rw-before smod "$SMOD"'
check "the arena with its own AttachModules gets items and rewards too" 'grep -qx "AttachModules = points_kill items rewards" "$XA" && grep -q "items in arenas/duel/arena.conf AttachModules" <<<"$LAST_OUT"'
check "the shop's capabilities (cmd_use too, as the bundled zone has it) added to an old groupdef.dir/default, every line kept" '[ "$(grep -cxE "cmd_sell|cmd_shop|cmd_money|cmd_iteminfo|cmd_shipitems|cmd_use" "$GDEF")" = 6 ] && [ "$(grep -cx cmd_buy "$GDEF")" = 1 ] && kept_lines rw-before default "$GDEF"'
check "the shop check: ?money answered in the public arena" 'grep -q "shop check (public arena): ?money answered: You have 0." <<<"$LAST_OUT"'
check "staff.conf and its hand-added [(global)] entry untouched" 'cmp -s "$ZC/staff.conf" "$H/rw-before/staff.conf"'
B=$(cat "$SRV/root/backup-test-zone-latest")
check "the wallet database copied whole into the backup, with the zone stopped before the new server started" 'grep -q "persist database (wallets): $DB, copied to $B/db/ with the zone stopped" <<<"$LAST_OUT" && [ "$(cat "$B/db/oss.db")" = "wallets v1" ] && [ "$(cat "$B/db/oss.db-wal")" = "wal v1" ] && [ "$(grep -n "systemctl stop oss-test-zone$" "$FAKE/calls" | head -1 | cut -d: -f1)" -lt "$(grep -n "systemctl restart oss-test-zone$" "$FAKE/calls" | head -1 | cut -d: -f1)" ]'
rw_snap rw-on
touch "$FAKE/shop-silent"
expect ok "shop/hill/bots (items bots rewards): already on (nothing changed)" "deploying it again" -- "${DTP[@]}" --by t16
rm "$FAKE/shop-silent"
check "changes nothing" 'rw_same rw-on'
check "a silent ?money is reported loudly, with what to look at, and rolls nothing back" 'grep -q "SHOP CHECK FAILED (the zone is up; nothing rolled back)" <<<"$LAST_OUT" && grep -q "no answer to ?money from DeployCheck" <<<"$LAST_OUT" && grep -q "grep -H AttachModules" <<<"$LAST_OUT"'
# a failed deploy whose new server migrated the database: everything back, the database as it was
for f in modules.conf staff.conf; do cp "$H/rw-before/$f" "$ZC/$f"; done; cp "$H/rw-before/mod" "$GMOD"; cp "$H/rw-before/smod" "$SMOD"; cp "$H/rw-before/arena.conf" "$DEFA"; cp "$H/rw-before/duel.conf" "$XA"; cp "$H/rw-before/default" "$GDEF"
touch "$FAKE/break-oss-test-zone" "$FAKE/migrate-db"
expect refused "rolling back" "a failed deploy after the new server migrated the wallets" -- "${DTP[@]}" --by t17
rm -f "$FAKE/break-oss-test-zone" "$FAKE/migrate-db"
check "the database put back as it was, and the settings" '[ "$(cat "$DB")" = "wallets v1" ] && [ "$(cat "$DB-wal")" = "wal v1" ] && rw_same rw-before && grep -q "restored the persist database $DB" <<<"$LAST_OUT"'
printf '\n[ Rewards ]\nKillMoney = 1\n' >> "$DEFA"
expect ok "kept .*the arena's own \[Rewards\] in arenas/(default)/arena.conf" "an arena with its own [Rewards]" -- "${DTP[@]}" --by t17
check "keeps it as it was" 'grep -qx "KillMoney = 1" "$DEFA" && ! grep -qx "KillMoney = 50" "$DEFA" && [ "$(grep -c "Rewards \]" "$DEFA")" = 1 ]'
check "the deploy checks the installed config: every arena has items and rewards, the group the shop's commands" 'grep -q "^shop config: items and rewards attached in (default), duel, scf" <<<"$LAST_OUT" && grep -q "^shop config: groupdef.dir/default has cmd_buy cmd_sell cmd_shop cmd_money cmd_iteminfo cmd_shipitems cmd_use$" <<<"$LAST_OUT" && ! grep -q "SHOP CONFIG INCOMPLETE" <<<"$LAST_OUT"'
# a zone that isn't open: a new name can't log in, so no probe; the config check still runs
cp "$ZC/passwd.conf" "$H/pw.open"; grep -vx "RegisterUnknown = yes" "$H/pw.open" > "$ZC/passwd.conf" || true
expect ok "shop check (?money as a player): not run: logins are the zone password, so a new name can't log in" "a zone that isn't open" -- "${DTP[@]}" --by t18
cp "$H/pw.open" "$ZC/passwd.conf"
check "no probe ran; the config check did" '! grep -q "shop check (public arena)" <<<"$LAST_OUT" && grep -q "^shop config: items and rewards attached in" <<<"$LAST_OUT" && ! grep -q "SHOP CHECK FAILED" <<<"$LAST_OUT"'
# a zone with a (public) arena, and an arena that includes no (default): the amounts go in each of them too
PUB="$SRV/varlib/zone/arenas/(public)/arena.conf" SOLO="$SRV/varlib/zone/arenas/solo/arena.conf"
mkdir -p "${PUB%/*}" "${SOLO%/*}"
printf '#include arenas/(default)/arena.conf\n\n[ Misc ]\nX = 1\n' > "$PUB"
printf '[ General ]\nMap = solo.lvl\n' > "$SOLO"
expect ok "\[Rewards\] in arenas/(public)/arena.conf, \[Rewards\] in arenas/solo/arena.conf" "a zone with (public), and an arena without (default)" -- "${DTP[@]}" --by t19
check "Wormhole's amounts in (public) and in solo; (default)'s own [Rewards] kept" '[ "$(grep -cxE "KillMoney = 50|KillExp = 5|FlagPickupMoney = 20|FlagWinMoney = 500|FlagWinExp = 50|GoalMoney = 100|GoalTeamMoney = 25|OnlineMoney = 10|OnlineInterval = 60" "$PUB")" = 9 ] && [ "$(grep -cxE "KillMoney = 50|KillExp = 5|FlagPickupMoney = 20|FlagWinMoney = 500|FlagWinExp = 50|GoalMoney = 100|GoalTeamMoney = 25|OnlineMoney = 10|OnlineInterval = 60" "$SOLO")" = 9 ] && grep -qx "KillMoney = 1" "$DEFA"'
check "solo gets items and rewards attached; (public) keeps (default)'s modules (no AttachModules of its own)" 'grep -qx "AttachModules = items rewards" "$SOLO" && ! grep -q AttachModules "$PUB" && grep -q "^shop config: items and rewards attached in (default), (public), duel, scf, solo" <<<"$LAST_OUT"'
# a capability staff commented out stays off
perl -pi -e 's/^cmd_give$/; cmd_give/' "$SMOD"
expect ok "cmd_give commented out in conf/groupdef.dir/smod (left off)" "smod with cmd_give commented out" -- "${DTP[@]}" --by t20
check "it is not added again" '! grep -qx cmd_give "$SMOD" && [ "$(grep -cx "; cmd_give" "$SMOD")" = 1 ]'
rm -rf "${PUB%/*}" "${SOLO%/*}"

echo "## arenas: deploy/test-zone/arenas and TEST_ZONE_EXTRA_ARENAS"
# a dummy arena only: never a real map. The extra folder is a git repo of its own, as a private one would be.
LUA=("${NOHOME[@]}" WASI_SDK_PATH="$HP/wasi34")
check "so far no arenas staged: the deploys said so" 'grep -q "no arenas to install" <<<"$LAST_OUT"'
X=$H/extra; mkdir -p "$X/dummy/source"; git init -q -b main "$X"
printf '#include arenas/(default)/arena.conf\n\n[ General ]\nMap = dummy.lvl ; the map\n' > "$X/dummy/arena.conf"
printf 'lvl-1' > "$X/dummy/dummy.lvl"; echo notes > "$X/dummy/source/notes.txt"; echo '# dummy' > "$X/dummy/README.md"
git -C "$X" add -A; git -C "$X" commit -qm dummy
XA=(TEST_ZONE_EXTRA_ARENAS="$X")
before=$(srv_snapshot)
expect ok "arena dummy ($HP/extra): arena.conf [0-9a-f]\{12\}; dummy.lvl [0-9a-f]\{12\}; " "dry run with an extra arena" -- "${LUA[@]}" "${XA[@]}" "${DT[@]}" --by t11 --dry-run
check "it says what the install does with it, and changes nothing" 'grep -q "the arenas above: dummy)" <<<"$LAST_OUT" && grep -q "^---- arena dummy: arena.conf, dummy.lvl into the zone.s arenas/dummy/" <<<"$LAST_OUT" && [ "$(srv_snapshot)" = "$before" ]'
check "the README in the arena folder is not staged" '! grep -q "README.md" <<<"$(grep "arena dummy" <<<"$LAST_OUT")"'
check "the dry run, which cannot see the server, says the install will name what it replaces" 'grep -q "no zone at .* to look at here: if the zone has arena dummy already, the install says which" <<<"$LAST_OUT"'
mkdir -p "$SRV/varlib/zone/arenas/dummy"; echo kept > "$SRV/varlib/zone/arenas/dummy/scores.dat"
expect ok "arena dummy: arena.conf, dummy.lvl installed in" "deploy with an extra arena" -- "${LUA[@]}" "${XA[@]}" "${DT[@]}" --by t11
A=$SRV/varlib/zone/arenas
check "an arena the zone has: it says so, and where it backed it up" 'grep -q "^arena dummy exists: replacing none of its files, adding arena.conf, dummy.lvl (backed up to $SRV/root/backup-test-zone-[0-9-]*/arenas/dummy)$" <<<"$LAST_OUT"'
check "no README.md in the zone's arena" '[ ! -e "$A/dummy/README.md" ]'
check "its top-level files are the zone's arenas/dummy/, its subfolder is not, other files there are kept" 'cmp -s "$A/dummy/arena.conf" "$X/dummy/arena.conf" && cmp -s "$A/dummy/dummy.lvl" "$X/dummy/dummy.lvl" && [ ! -e "$A/dummy/source" ] && [ "$(cat "$A/dummy/scores.dat")" = kept ]'
check "the backup holds the arena as it was" 'b=$(cat "$SRV/root/backup-test-zone-latest"); [ "$(cat "$b/arenas/dummy/scores.dat")" = kept ] && [ ! -e "$b/arenas/dummy/dummy.lvl" ]'
mkdir -p "$L/deploy/test-zone/arenas/local1"; printf '[ Misc ]\nTimedGame = 0\n' > "$L/deploy/test-zone/arenas/local1/arena.conf"
cp "$REPO/deploy/test-zone/arenas/README.md" "$L/deploy/test-zone/arenas/"; push dare-zone "an arena in dare-zone" >/dev/null
expect ok "arena local1: arena.conf installed in" "an arena from deploy/test-zone/arenas, beside the extra one" -- "${LUA[@]}" "${XA[@]}" "${DT[@]}" --by t12
check "it names the files of the existing arena it replaces and the backup; the new arena as new" 'grep -q "^arena dummy exists: replacing arena.conf, dummy.lvl (backed up to $SRV/root/backup-test-zone-[0-9-]*/arenas/dummy)$" <<<"$LAST_OUT" && grep -q "^arena local1 is new: adding arena.conf$" <<<"$LAST_OUT" && b=$(cat "$SRV/root/backup-test-zone-latest") && cmp -s "$b/arenas/dummy/dummy.lvl" "$A/dummy/dummy.lvl"'
check "both are installed; the README beside the arenas is not one" 'cmp -s "$A/local1/arena.conf" "$L/deploy/test-zone/arenas/local1/arena.conf" && [ -f "$A/dummy/dummy.lvl" ] && [ ! -e "$A/README.md" ] && ! grep -q "arena README" <<<"$LAST_OUT"'
echo x >> "$L/deploy/test-zone/arenas/local1/arena.conf"
expect refused "WOULD REFUSE: deploy/test-zone/arenas has local changes" "local changes in deploy/test-zone/arenas" -- "${LUA[@]}" "${XA[@]}" "${DT[@]}" --by t13 --dry-run
git -C "$L" checkout -q -- deploy/test-zone/arenas
mkdir -p "$L/deploy/test-zone/arenas/dummy"; cp "$X/dummy/arena.conf" "$L/deploy/test-zone/arenas/dummy/"; L_BOTH=$(push dare-zone "dummy in both")
expect refused "WOULD REFUSE: arena dummy is in both deploy/test-zone/arenas and $HP/extra" "an arena in both places" -- "${LUA[@]}" "${XA[@]}" "${DT[@]}" --by t13 --dry-run
expect refused "WOULD REFUSE: arena dummy: arena.conf says Map = dummy.lvl, which is not beside it (is the arena in another folder? set TEST_ZONE_EXTRA_ARENAS)" "an arena whose map is kept elsewhere, without TEST_ZONE_EXTRA_ARENAS" -- "${LUA[@]}" "${DT[@]}" --by t13 --dry-run
git -C "$L" rm -rq deploy/test-zone/arenas/dummy; push dare-zone "dummy only in the extra folder" >/dev/null
printf 'lvl-2' > "$X/dummy/dummy.lvl"
expect refused "WOULD REFUSE: TEST_ZONE_EXTRA_ARENAS has uncommitted changes: *M dummy/dummy.lvl" "uncommitted changes in a git extra folder" -- "${LUA[@]}" "${XA[@]}" "${DT[@]}" --by t13 --dry-run
git -C "$X" commit -qam "map 2"
expect refused "WOULD REFUSE: TEST_ZONE_EXTRA_ARENAS=$H/none is not a folder" "an extra folder that is not there" -- "${LUA[@]}" TEST_ZONE_EXTRA_ARENAS="$H/none" "${DT[@]}" --by t13 --dry-run
B=$H/extra-bad; mkdir -p "$B/Bad.Name" "$B/noconf" "$B/nomap"; echo '[ General ]' > "$B/Bad.Name/arena.conf"; echo x > "$B/noconf/x.lvl"
printf '[ General ]\nMap = gone.lvl\n' > "$B/nomap/arena.conf"
expect refused "WOULD REFUSE: .*arena folder 'Bad.Name' is not a plain name" "a folder name that is not a plain arena name" -- "${LUA[@]}" TEST_ZONE_EXTRA_ARENAS="$B" "${DT[@]}" --by t13 --dry-run
check "an arena without arena.conf, and an arena.conf whose map is missing, refused in the same run" 'grep -q "WOULD REFUSE: $HP/extra-bad/noconf has no arena.conf" <<<"$LAST_OUT" && grep -q "WOULD REFUSE: arena nomap: arena.conf says Map = gone.lvl, which is not beside it$" <<<"$LAST_OUT"'
mkdir -p "$X/new2"; echo '[ Misc ]' > "$X/new2/arena.conf"; git -C "$X" add -A; git -C "$X" commit -qm new2
touch "$FAKE/break-oss-test-zone"
expect refused "restored the zone's arenas as they were: dummy local1 new2\|restored the zone's arenas as they were: local1 dummy new2" "a failed install with a changed map and a new arena" -- "${LUA[@]}" "${XA[@]}" "${DT[@]}" --by t14
rm "$FAKE/break-oss-test-zone"
check "the rollback put the old map back and removed the arena it added" '[ "$(cat "$A/dummy/dummy.lvl")" = lvl-1 ] && [ "$(cat "$A/dummy/scores.dat")" = kept ] && [ ! -e "$A/new2" ] && [ -f "$A/local1/arena.conf" ]'
expect ok "arena new2: arena.conf installed in" "then it deploys" -- "${LUA[@]}" "${XA[@]}" "${DT[@]}" --by t14
check "the new map and the new arena are in the zone" '[ "$(cat "$A/dummy/dummy.lvl")" = lvl-2 ] && [ -f "$A/new2/arena.conf" ]'
# the committed race arena (deploy/test-zone/arenas/race) and its sources (deploy/test-zone/race-source), as in
# this checkout: race passes the checks; nothing from race-source, and not its README, is ever staged
cp -R "$REPO/deploy/test-zone/arenas/race" "$L/deploy/test-zone/arenas/"; cp -R "$REPO/deploy/test-zone/race-source" "$L/deploy/test-zone/"
push dare-zone "the race arena and its sources" >/dev/null
expect ok "arena race (dare-zone deploy/test-zone/arenas): arena.conf [0-9a-f]\{12\}; race.lvl [0-9a-f]\{12\}; $" "dry run: the committed race arena passes the staging checks" -- "${LUA[@]}" "${XA[@]}" "${DT[@]}" --by t15 --dry-run
check "no refusal about it" '! grep -q "WOULD REFUSE.*race" <<<"$LAST_OUT" && grep -q "^---- arena race: arena.conf, race.lvl into" <<<"$LAST_OUT"'
expect ok "arena race is new: adding arena.conf, race.lvl$" "deploy the committed race arena" -- "${LUA[@]}" "${XA[@]}" "${DT[@]}" --by t15
check "the zone's race arena is exactly arena.conf and race.lvl, as committed" '[ "$(cd "$A/race" && ls | tr "\n" " ")" = "arena.conf race.lvl " ] && cmp -s "$A/race/race.lvl" "$REPO/deploy/test-zone/arenas/race/race.lvl" && cmp -s "$A/race/arena.conf" "$REPO/deploy/test-zone/arenas/race/arena.conf"'
check "nothing from race-source was staged or installed anywhere" '! ls "$REPO/deploy/test-zone/race-source" | while read -r f; do find "$SRV/varlib/zone" "$SRV/root" -name "$f" | grep -q . && echo "$f"; done | grep -q . && [ ! -e "$A/race-source" ] && ! grep -q "race-source" <<<"$LAST_OUT"'

echo "## server side alone"
expect refused "no deploy holds" "install without the deploy lock" -- \
  env DEPLOY_LOCK_CHECK=1 DEPLOY_LOCK_FILE="$SRV/lock/other.lock" PATH="$H/stubs:$PATH" bash "$REPO/deploy/remote-install-test-zone.sh" "$H" --host wormhole.example.org
expect refused "not a plain host name" "host with a space"      -- bash "$REPO/deploy/remote-install-test-zone.sh" "$H" --host 'a b.org'
P=$H/nowasm; mkdir -p "$P/bin" "$P/packs" "$P/play"; printf 'x\n' > "$P/bin/oss-server"; chmod +x "$P/bin/oss-server"
echo page > "$P/play/index.html"; echo '{}' > "$P/play/config.json"; cp "$C/examples/alpha.zip" "$P/packs/"; cp -R "$K" "$P/kit"
expect refused "is incomplete (no build.json)" "a page without the wasm build" -- \
  env DEPLOY_LOCK_CHECK=0 PATH="$H/stubs:$PATH" bash "$REPO/deploy/remote-install-test-zone.sh" "$P" --host wormhole.example.org
# a first install that fails leaves no unit, no block, no page (the zone dir is kept)
F=$H/first; mkdir -p "$F"/{opt,varlib,www,units,caddy,root,etc,stage/bin,stage/packs}
cp "$H/Caddyfile.orig" "$F/etc/Caddyfile"; cp -R "$K" "$F/stage/kit"
printf 'x\n' > "$F/stage/bin/oss-server"; chmod +x "$F/stage/bin/oss-server"; cp "$C/examples/alpha.zip" "$F/stage/packs/"
mkdir -p "$F/stage/play/pkg"; echo page > "$F/stage/play/index.html"; echo '{}' > "$F/stage/play/config.json"
echo '{}' > "$F/stage/play/build.json"; echo wasm > "$F/stage/play/pkg/oss_client_bg.wasm"
touch "$FAKE/break-oss-test-zone-gateway"; rm -f "$FAKE/state-oss-test-zone" "$FAKE/state-oss-test-zone-gateway"
expect refused "first install: stopped and removed both units" "failed first install" -- \
  env DEPLOY_LOCK_CHECK=0 PATH="$H/stubs:$PATH" OPT="$F/opt" VARLIB="$F/varlib" WWW="$F/www" UNIT_DIR="$F/units" \
  CADDYFILE="$F/etc/Caddyfile" CADDY_DATA="$F/caddy" BACKUP_ROOT="$F/root" PROC="$SRV/proc" HEALTH_TRIES=1 HEALTH_SLEEP=0 CERT_WAIT=4 \
  ZONE_PING_CMD='echo 0' DARE_PING_CMD='echo 3' GATEWAY_VENV_CMD='mkdir -p "$1/bin"' \
  bash "$REPO/deploy/remote-install-test-zone.sh" "$F/stage" --host wormhole.example.org
check "no units, no page, no binary, Caddyfile as it was" '[ -z "$(ls "$F/units")" ] && [ ! -e "$F/www/play" ] && [ ! -e "$F/opt/bin/oss-server" ] && cmp -s "$F/etc/Caddyfile" "$H/Caddyfile.orig"'
check "the zone directory is kept" '[ -f "$F/varlib/zone/conf/global.conf" ]'
rm "$FAKE/break-oss-test-zone-gateway"
# a first install with --open: prepare-zone.sh makes the zone open, and the page says so
O=$H/firstopen; mkdir -p "$O"/{opt,varlib,www,units,caddy,root,etc}
cp "$H/Caddyfile.orig" "$O/etc/Caddyfile"; cp -R "$F/stage" "$O/stage"; rm -f "$FAKE/state-oss-test-zone" "$FAKE/state-oss-test-zone-gateway"
expect ok "logins: open" "first install with --open" -- \
  env DEPLOY_LOCK_CHECK=0 PATH="$H/stubs:$PATH" OPT="$O/opt" VARLIB="$O/varlib" WWW="$O/www" UNIT_DIR="$O/units" \
  CADDYFILE="$O/etc/Caddyfile" CADDY_DATA="$O/caddy" BACKUP_ROOT="$O/root" PROC="$SRV/proc" HEALTH_TRIES=1 HEALTH_SLEEP=0 CERT_WAIT=4 \
  ZONE_PING_CMD='echo 0' DARE_PING_CMD='echo 3' GATEWAY_VENV_CMD='mkdir -p "$1/bin"' \
  bash "$REPO/deploy/remote-install-test-zone.sh" "$O/stage" --host wormhole.example.org --open
check "prepare-zone got --open; the zone is open; the page says how to log in" 'grep -q -- " --open " "$FAKE/prepare-args" && grep -qx "RegisterUnknown = yes" "$O/varlib/zone/conf/passwd.conf" && grep -q "first time you use a name" "$O/www/play/config.json"'
check "an open zone: no site links, no sign-up redirects" '! grep -q "\"logins\"" "$O/www/play/config.json" && ! grep -q "@signup" "$O/etc/Caddyfile"'
rm -rf "$O/stage/kit/open-zone.sh"
expect refused "--open, but the staged kit has no open-zone.sh" "installer --open with a kit too old for it" -- \
  env DEPLOY_LOCK_CHECK=0 PATH="$H/stubs:$PATH" bash "$REPO/deploy/remote-install-test-zone.sh" "$O/stage" --host wormhole.example.org --open
# a first install turns the shop, the hill and the bots on in the zone prepare-zone.sh writes
FI=$H/firstfeat; mkdir -p "$FI"/{opt,varlib,www,units,caddy,root,etc}; cp "$H/Caddyfile.orig" "$FI/etc/Caddyfile"
cp -R "$F/stage" "$FI/stage"; mkdir -p "$FI/stage/zone/conf"; cp "$S/zone/conf/modules.conf" "$S/zone/conf/items.conf" "$FI/stage/zone/conf/"
cp "$C/examples/hill.zip" "$C/packs/bots.zip" "$FI/stage/packs/"; printf 'bot\n' > "$FI/stage/bin/oss-bot"; chmod +x "$FI/stage/bin/oss-bot"
rm -f "$FAKE/state-oss-test-zone" "$FAKE/state-oss-test-zone-gateway"
RIF=(env DEPLOY_LOCK_CHECK=0 PATH="$H/stubs:$PATH" OPT="$FI/opt" VARLIB="$FI/varlib" WWW="$FI/www" UNIT_DIR="$FI/units"
  CADDYFILE="$FI/etc/Caddyfile" CADDY_DATA="$FI/caddy" BACKUP_ROOT="$FI/root" PROC="$SRV/proc" HEALTH_TRIES=1 HEALTH_SLEEP=0 CERT_WAIT=4
  ZONE_PING_CMD='echo 0' DARE_PING_CMD='echo 3' GATEWAY_VENV_CMD='mkdir -p "$1/bin"' bash "$REPO/deploy/remote-install-test-zone.sh")
cp -R "$FI/stage" "$FI/nobot"; rm "$FI/nobot/bin/oss-bot"
expect refused "foundation.bots is staged, but .*/bin/oss-bot (the bot program) is missing" "a stage with the bots pack and no oss-bot is refused" -- "${RIF[@]}" "$FI/nobot" --host wormhole.example.org
check "before anything was installed" '[ ! -e "$FI/opt/bin/oss-server" ] && [ ! -e "$FI/varlib/zone" ]'
expect ok "shop/hill/bots (items hill bots rewards): added items in modules.conf" "a first install with the shop, the hill and the bots" -- "${RIF[@]}" "$FI/stage" --host wormhole.example.org
FZ=$FI/varlib/zone
check "they are on in the new zone, and oss-bot is beside oss-server" 'grep -qx items "$FZ/conf/modules.conf" && grep -qx hill "$FZ/conf/modules.conf" && grep -qx bots "$FZ/conf/modules.conf" && grep -qx "AttachModules = points_kill items rewards" "$FZ/arenas/(default)/arena.conf" && grep -qx "X = 498" "$FZ/arenas/scf/arena.conf" && grep -qx managebots "$FZ/conf/groupdef.dir/smod" && cmp -s "$FZ/conf/items.conf" "$S/zone/conf/items.conf" && [ "$(cat "$FI/opt/bin/oss-bot")" = bot ]'
expect ok "zone conf: turned on where missing (every other line kept): items hill bots" "--print-config says what it would turn on" -- "${RIF[@]}" "$FI/stage" --host wormhole.example.org --print-config
echo "## --central-biller: the site's biller and the zone link"
expect refused "--central-biller needs an oss-server with billing_ssc and zonelink" "deploy: --central-biller with an oss-server without the modules" -- env HOME="$HP/nohome" WASI_SDK_PATH="$HP/wasi34" "${DT[@]}" --by t20 --central-biller --dry-run
printf '%s\n' '; billing_ssc' >> "$S/zone/conf/modules.conf"; printf '; [ZoneLink]\n; Site = wss://site.example/link/v1\n' >> "$S/zone/conf/global.conf"
push oss-server "billing_ssc and zonelink" >/dev/null
DTW=(env HOME="$HP/nohome" WASI_SDK_PATH="$HP/wasi34" "${DT[@]}")
expect ok "(--central-biller: logins through subspacefoundation.com's biller" "deploy: the dry run says what --central-biller does" -- "${DTW[@]}" --by t20 --central-biller --dry-run
check "and passes the site to the installer" 'grep -q "remote-install-test-zone.sh <that folder> .*--central-biller subspacefoundation.com" <<<"$LAST_OUT"'
expect ok "--central-biller site.example.org" "SITE_HOST names another site" -- env SITE_HOST=site.example.org "${DTW[@]}" --by t20 --central-biller --dry-run
expect refused "--open and --central-biller" "deploy: not with --open" -- "${DT[@]}" --by t20 --central-biller --open --dry-run

CBD=$H/cb; mkdir -p "$CBD"/{opt,varlib,www,units,caddy,root,etc}; cp "$H/Caddyfile.orig" "$CBD/etc/Caddyfile"
cp -R "$F/stage" "$CBD/stage"; mkdir -p "$CBD/stage/zone/conf"
printf 'chatnet\nchat\nauth_file\n; billing_ssc\n; zonelink\n' > "$CBD/stage/zone/conf/modules.conf"
printf '[Packs]\nOptional =\n; [ZoneLink]\n; Site = wss://site.example/link/v1\n' > "$CBD/stage/zone/conf/global.conf"
mkdir -p "$SRV/proc/888"; printf '0::/system.slice/site-service.service\n' > "$SRV/proc/888/cgroup"
printf 'WORMHOLE_BILLER_PASSWORD=Zq8-not-a-real-password-x\n' > "$CBD/wormhole.env"; chmod 600 "$CBD/wormhole.env"
# the site holds Boss; anyone else is free
printf '#!/bin/bash\nfor n; do if [ "$n" = Boss ]; then echo "taken $n"; else echo "free $n"; fi; done\n' > "$H/names"; chmod +x "$H/names"
rm -f "$FAKE/state-oss-test-zone" "$FAKE/state-oss-test-zone-gateway"
RCB=(env DEPLOY_LOCK_CHECK=0 PATH="$H/stubs:$PATH" OPT="$CBD/opt" VARLIB="$CBD/varlib" WWW="$CBD/www" UNIT_DIR="$CBD/units"
  CADDYFILE="$CBD/etc/Caddyfile" CADDY_DATA="$CBD/caddy" BACKUP_ROOT="$CBD/root" PROC="$SRV/proc" HEALTH_TRIES=1 HEALTH_SLEEP=0 CERT_WAIT=4
  ZONE_PING_CMD='echo 0' DARE_PING_CMD='echo 3' GATEWAY_VENV_CMD='mkdir -p "$1/bin"' BILLER_ENV="$CBD/wormhole.env" SITE_NAMES_CMD="$H/names"
  bash "$REPO/deploy/remote-install-test-zone.sh")
expect ok "" "a zone to switch (first install, its own logins)" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
CZ=$CBD/varlib/zone/conf
printf 'chatnet\nchat\nauth_file\nextension\n' > "$CZ/modules.conf"
printf '[Users]\n' > "$CZ/passwd.conf"; cp "$CZ/passwd.conf" "$H/cb-passwd"
printf '[GroupPasswords]\nsysop = secretgroup\n\n[(global)]\nBoss = sysop\n' > "$CZ/staff.conf"
mkdir -p "$CZ/groupdef.dir"; printf '; sysop\ncmd_aa\n' > "$CZ/groupdef.dir/sysop"; printf '; default\ncmd_help\ncmd_go\n' > "$CZ/groupdef.dir/default"
cbsnap() { mkdir -p "$H/$1"; cp "$CZ/global.conf" "$CZ/modules.conf" "$CZ/groupdef.dir/sysop" "$H/$1/"; cp "$CZ/groupdef.dir/default" "$H/$1/default"; }
cbsame() { cmp -s "$CZ/global.conf" "$H/$1/global.conf" && cmp -s "$CZ/modules.conf" "$H/$1/modules.conf" && cmp -s "$CZ/groupdef.dir/sysop" "$H/$1/sysop" && cmp -s "$CZ/groupdef.dir/default" "$H/$1/default"; }
cbsnap cb-before
nb_cb=$(find "$CBD/root" -maxdepth 1 -name 'backup-test-zone-2*' | wc -l | tr -d ' ')
cbn() { find "$CBD/root" -maxdepth 1 -name 'backup-test-zone-2*' | wc -l | tr -d ' '; }
expect ok "logins: the central biller (127.0.0.1:1855, the site service); the zone links to wss://site.example.org/link/v1" "--print-config says what --central-biller does" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org --print-config
expect refused "--open and --central-biller" "not with --open" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org --open
expect refused "is not a plain host name" "the site host is checked" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller 'x;y'
expect refused "nothing listens on UDP 1855" "refused while the site's biller is off" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
echo 999 > "$FAKE/busy-1855"
expect refused "UDP 1855 is held by pid 999 (something-else.service), not by site-service" "refused when another program holds the port" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
echo 888 > "$FAKE/busy-1855"
chmod 644 "$CBD/wormhole.env"
expect refused "is readable by others (mode 644)" "refused with a password file others can read" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
chmod 600 "$CBD/wormhole.env"; mv "$CBD/wormhole.env" "$CBD/wormhole.env.kept"
expect refused "run foundation-ops scripts/trust-zone-biller.sh for this zone first" "refused with no password file" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
printf 'WORMHOLE_BILLER_PASSWORD=%s\n' "$(printf 'x%.0s' $(seq 32))" > "$CBD/wormhole.env"; chmod 600 "$CBD/wormhole.env"
expect refused "does not fit the biller protocol" "refused with a password over 31 bytes" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
mv "$CBD/wormhole.env.kept" "$CBD/wormhole.env"
printf '[GroupPasswords]\nsysop = secretgroup\n\n[(global)]\nBoss = sysop\nHelper = smod\n' > "$CZ/staff.conf"
expect refused "staff.conf names no confirmed site account holds yet, .*: Helper" "refused while a staff name is free on the site" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
check "and the group password is not taken for a name" '! grep -q "secretgroup\|sysop = " <<<"$LAST_OUT" && ! grep -q "GroupPasswords" <<<"$LAST_OUT"'
check "every refusal in the preflight: no backup, the zone as it was" '[ "$(cbn)" = "$nb_cb" ] && cbsame cb-before'
check "and the password never printed" '! grep -q "Zq8-not-a-real" <<<"$LAST_OUT"'
printf '[GroupPasswords]\nsysop = secretgroup\n\n[(global)]\nBoss = sysop\n' > "$CZ/staff.conf"
expect ok "central biller: billing_ssc in place of auth_file; zonelink in modules.conf; \[Billing\] IP, Port, Password, ServerName; \[ZoneLink\] Site, Scopes; zonelink_link, zonelink_zone, cmd_unlink in conf/groupdef.dir/sysop; cmd_link in conf/groupdef.dir/default (checked on a copy" "the switch" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
CB_OUT=$LAST_OUT
check "the password is not in the output" '! grep -q "Zq8-not-a-real" <<<"$CB_OUT"'
check "billing_ssc where auth_file was, zonelink added, the other modules kept" 'grep -qx billing_ssc "$CZ/modules.conf" && ! grep -qx auth_file "$CZ/modules.conf" && grep -qx zonelink "$CZ/modules.conf" && grep -qx extension "$CZ/modules.conf" && [ "$(grep -nx billing_ssc "$CZ/modules.conf" | cut -d: -f1)" -lt "$(grep -nx extension "$CZ/modules.conf" | cut -d: -f1)" ]'
check "[Billing] points at the site's biller with the zone's password" 'sed -n "/^\[Billing\]/,/^\[/p" "$CZ/global.conf" | grep -qx "IP = 127.0.0.1" && sed -n "/^\[Billing\]/,/^\[/p" "$CZ/global.conf" | grep -qx "Port = 1855" && grep -qx "Password = Zq8-not-a-real-password-x" "$CZ/global.conf" && grep -qx "ServerName = Wormhole" "$CZ/global.conf"'
check "[ZoneLink] links to the site" 'grep -qx "Site = wss://site.example.org/link/v1" "$CZ/global.conf" && grep -qx "Scopes = read" "$CZ/global.conf" && grep -qx "Optional = example.alpha 1.0.1, example.big-ship 1.0.0" "$CZ/global.conf" || grep -q "^Optional = " "$CZ/global.conf"'
check "sysop may link and unlink; its other lines kept" 'grep -qx zonelink_link "$CZ/groupdef.dir/sysop" && grep -qx zonelink_zone "$CZ/groupdef.dir/sysop" && grep -qx cmd_unlink "$CZ/groupdef.dir/sysop" && grep -qx cmd_aa "$CZ/groupdef.dir/sysop"'
check "every player may ?link (cmd_link in default); its other lines kept" 'grep -qx cmd_link "$CZ/groupdef.dir/default" && [ -z "$(diff "$H/cb-before/default" "$CZ/groupdef.dir/default" | grep "^<")" ]'
check "passwd.conf kept as it was (the way back)" 'cmp -s "$CZ/passwd.conf" "$H/cb-passwd"'
check "the page tells players to log in with their site account" 'grep -q "Log in with your Foundation name and password. No account yet? Sign up at https://site.example.org/sign-up/" "$CBD/www/play/config.json" && grep -q "logins: the central biller" <<<"$CB_OUT"'
check "config.json: logins site, and the links to the site's sign-up (back to /play/) and forgotten password" 'python3 -c "import json,sys; c=json.load(open(sys.argv[1])); assert c[\"logins\"]==\"site\"; assert c[\"links\"][\"register\"]==\"https://site.example.org/sign-up/?return=https://wormhole.example.org/play/\", c; assert c[\"links\"][\"forgot\"]==\"https://site.example.org/sign-in/forgot/\", c" "$CBD/www/play/config.json"'
check "Caddy: /account/signup and /sign-up/ go to the site's sign-up, back to /play/" 'grep -qx "$(printf "\t")@signup path /account/signup /account/signup/ /sign-up /sign-up/\*" "$CBD/etc/Caddyfile" && grep -qxF "$(printf "\t")redir @signup https://site.example.org/sign-up/?return=https://wormhole.example.org/play/ 302" "$CBD/etc/Caddyfile"'
B=$(cat "$CBD/root/backup-test-zone-latest")
check "the backup holds the zone's files as they were" 'cmp -s "$B/global.conf" "$H/cb-before/global.conf" && cmp -s "$B/modules.conf" "$H/cb-before/modules.conf" && cmp -s "$B/zone/conf/groupdef.dir/sysop" "$H/cb-before/sysop" && cmp -s "$B/zone/conf/groupdef.dir/default" "$H/cb-before/default"'
cbsnap cb-on
expect ok "central biller: already on (nothing changed)" "the same switch again changes nothing" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
check "nothing changed" 'cbsame cb-on'
expect ok "logins: the central biller" "a later deploy without the flag keeps it on" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "and still tells players how to log in" 'grep -q "Sign up at https://site.example.org/sign-up/" "$CBD/www/play/config.json" && cbsame cb-on && grep -q "@signup" "$CBD/etc/Caddyfile" && grep -q "\"logins\": \"site\"" "$CBD/www/play/config.json"'
cp "$H/cb-before/global.conf" "$H/cb-before/modules.conf" "$CZ/"; cp "$H/cb-before/sysop" "$CZ/groupdef.dir/sysop"; cp "$H/cb-before/default" "$CZ/groupdef.dir/default"
touch "$FAKE/break-oss-test-zone"
expect refused "rolling back" "a switch whose zone does not come up" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
rm "$FAKE/break-oss-test-zone"
check "is put back: the zone's own logins again" 'cbsame cb-before && cmp -s "$CZ/passwd.conf" "$H/cb-passwd"'
printf 'chatnet\nchat\n' > "$CZ/modules.conf"
expect refused "no single auth_file line" "a zone with no auth_file line is refused" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
cp "$H/cb-before/modules.conf" "$CZ/modules.conf"
printf 'chatnet\nchat\nauth_file\n' > "$CBD/stage/zone/conf/modules.conf"
expect refused "this oss-server has no billing_ssc or zonelink module" "an oss-server without the modules" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
# owned arenas and site features (#101): on a linked zone, with an oss-server that has arenaown
printf 'chatnet\nchat\nauth_file\n; billing_ssc\n; arenaown\n; zonelink\nlua\n' > "$CBD/stage/zone/conf/modules.conf"
# and the features module (#115), which the installer finds by its capability name in the binary
printf 'x\nfeatures_unblock\n' > "$CBD/stage/bin/oss-server"
mkdir -p "$CBD/stage/zone/conf/groupdef.dir"; printf '; what an owner may do\nmanagebots\n' > "$CBD/stage/zone/conf/groupdef.dir/arenaowner"
mkdir -p "$CBD/stage/zone/arena-templates/default"; printf '#include arenas/(default)/arena.conf\n' > "$CBD/stage/zone/arena-templates/default/arena.conf"
# oss-server's groupdef.conf (as it has the group), and a zone's that predates [arenaowner], with a group of its own
printf '; conf/groupdef.conf\n\n[default]\n#include groupdef.dir/default\n\n; the owner of an owned arena, in that arena only (module arenaown). Never\n; give it zonelink_features or zonelink_arenas.\n[arenaowner]\n#include groupdef.dir/default\n#include groupdef.dir/arenaowner\n\n[mod]\n#include groupdef.dir/default\n#include groupdef.dir/mod\n' > "$H/kit-groupdef.conf"
printf '; conf/groupdef.conf\n\n[default]\n#include groupdef.dir/default\n\n[mod]\n#include groupdef.dir/default\n#include groupdef.dir/mod\n\n[helper]\n#include groupdef.dir/default\nhelper_only_cap\n\n' > "$CZ/groupdef.conf"
cp "$CZ/groupdef.conf" "$H/zone-groupdef.conf"
printf '[Packs]\nOptional =\n\n[Arenas]\nPerDay = 2\n\n[Features]\nKeys = 1111111111111111111111111111111111111111111111111111111111111111\n' > "$CZ/global.conf"
cbsnap own-before; nb_own=$(cbn)
expect ok "owned arenas and site features (the zone links to site.example.org)" "--print-config says what the owned-arenas step does" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org --print-config
check "it lists the policy, and on this zone the refusal (no [arenaowner] group, none in the kit)" 'grep -q "Mode auto, PerPlayer 1, PerDay 5" <<<"$LAST_OUT" && grep -q "OwnerList foundation.ctf, foundation.hold-base, foundation.escort," <<<"$LAST_OUT" && grep -q "WOULD REFUSE: owned arenas: conf/groupdef.conf has no \[arenaowner\] group, and this oss-server.s zone/conf/groupdef.conf has none to copy" <<<"$LAST_OUT"'
expect refused "conf/groupdef.conf has no \[arenaowner\] group, and this oss-server.s zone/conf/groupdef.conf has none to copy" "a zone with no [arenaowner], and an oss-server with no groupdef.conf to copy it from" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
check "refused in the preflight: no backup, the zone as it was" '[ "$(cbn)" = "$nb_own" ] && cbsame own-before && [ ! -e "$CZ/groupdef.dir/arenaowner" ] && cmp -s "$CZ/groupdef.conf" "$H/zone-groupdef.conf"'
mv "$CZ/groupdef.conf" "$H/gd-held"
expect refused "owned arenas: the zone has no conf/groupdef.conf" "a zone with no groupdef.conf at all" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
mv "$H/gd-held" "$CZ/groupdef.conf"
cp "$H/kit-groupdef.conf" "$CBD/stage/zone/conf/groupdef.conf"
expect ok "an \[arenaowner\] group (oss-server's, with" "--print-config: the step appends a missing [arenaowner] group" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org --print-config
check "and on this zone it lists the addition" 'grep -q "on this zone: .*\[arenaowner\] in conf/groupdef.conf from the kit" <<<"$LAST_OUT" && ! grep -q "WOULD REFUSE" <<<"$LAST_OUT" && cmp -s "$CZ/groupdef.conf" "$H/zone-groupdef.conf"'
expect ok "owned arenas: arenaown in modules.conf; features and lua in modules.conf; \[ZoneLink\] Scopes + features, arenas; \[Arenas\] Mode, PerPlayer, Templates, ArchiveAfterDays, OwnerWrites, OwnerSettings, Sources, OwnerControls; \[Features\] OwnerMay, OwnerList; \[arenaowner\] in conf/groupdef.conf from the kit; zonelink_arenas, zonelink_features in conf/groupdef.dir/sysop; conf/groupdef.dir/arenaowner from the kit; arena-templates/default/ from the kit (checked on a copy" "the zone is linked and owned arenas turned on" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
check "groupdef.conf: the zone's lines first, unchanged, then oss-server's [arenaowner] group with its comment" '[ "$(head -c "$(wc -c < "$H/zone-groupdef.conf" | tr -d " ")" "$CZ/groupdef.conf" | sed -e :a -e "/^\n*\$/{\$d;N;ba" -e "}")" = "$(sed -e :a -e "/^\n*\$/{\$d;N;ba" -e "}" "$H/zone-groupdef.conf")" ] && diff <(sed -n "/^; the owner of an owned arena/,/^#include groupdef.dir\/arenaowner/p" "$CZ/groupdef.conf") <(sed -n "/^; the owner of an owned arena/,/^#include groupdef.dir\/arenaowner/p" "$H/kit-groupdef.conf") >/dev/null && [ "$(grep -c "^\[arenaowner\]" "$CZ/groupdef.conf")" = 1 ] && grep -qx helper_only_cap "$CZ/groupdef.conf" && ! grep -q "^\[mod\]" <(sed -n "/^\[arenaowner\]/,\$p" "$CZ/groupdef.conf")'
OWN_OUT=$LAST_OUT
check "the dry run said so too (on a copy, before the change)" 'grep -q "checked on a copy; applied in step 2" <<<"$OWN_OUT"'
check "arenaown right after zonelink; the other modules kept" '[ "$(grep -nx arenaown "$CZ/modules.conf" | cut -d: -f1)" -gt "$(grep -nx zonelink "$CZ/modules.conf" | cut -d: -f1)" ] && grep -qx billing_ssc "$CZ/modules.conf" && grep -qx extension "$CZ/modules.conf"'
mods() { grep -v "^[;#]" "$CZ/modules.conf" | grep -v "^[[:space:]]*\$"; }
check "a fresh zone: features then lua, once each, right after arenaown; the other modules kept" '[ "$(mods | grep -A2 -x arenaown | tr "\n" " ")" = "arenaown features lua " ] && [ "$(grep -cx features "$CZ/modules.conf")" = 1 ] && [ "$(grep -cx lua "$CZ/modules.conf")" = 1 ] && grep -qx extension "$CZ/modules.conf"'
check "no [Lua] settings, and none of oss-server's example Lua modules" '! grep -q "^\[Lua\]" "$CZ/global.conf" && [ ! -e "$CBD/varlib/zone/lua" ]'
check "[ZoneLink] Scopes = read, features, arenas" 'sed -n "/^\[ZoneLink\]/,/^\[/p" "$CZ/global.conf" | grep -qx "Scopes = read, features, arenas"'
arenas() { sed -n "/^\[Arenas\]/,/^\[/p" "$CZ/global.conf"; }
check "[Arenas]: the policy, with the zone's own PerDay kept" 'arenas | grep -qx "Mode = auto" && arenas | grep -qx "PerPlayer = 1" && arenas | grep -qx "PerDay = 2" && ! arenas | grep -q "PerDay = 5" && arenas | grep -qx "Templates = default" && arenas | grep -qx "ArchiveAfterDays = 30"'
check "[Arenas]: the site's arena controls" 'arenas | grep -qx "OwnerControls = privacy, restart, messages"'
check "[Arenas]: owner writes, owner settings with bounds, files from the site" 'arenas | grep -qx "OwnerWrites = settings, map, files, pack, bots" && arenas | grep "^OwnerSettings = " | grep -q "Warbird:InitialSpeed int 0 6000, " && arenas | grep "^OwnerSettings = " | grep -q "Shark:InitialBounty int 0 1000" && arenas | grep "^OwnerSettings = " | grep -q "PrizeWeight:Portal int 0 1000" && arenas | grep -q "^OwnerSettings = .*, Door:DoorMode int -2 255, Spawn:Team0-X int 0 1023, Spawn:Team0-Y int 0 1023, Spawn:Team0-Radius int 0 50, .*, Spawn:Team3-Radius int 0 50$" && arenas | grep -qx "Sources = https://site.example.org"'
check "every OwnerSettings entry is Section:Key int <min> <max>, and the line fits the zone's 4096" '[ -n "$(arenas | sed -n "s/^OwnerSettings = //p")" ] && ! arenas | sed -n "s/^OwnerSettings = //p" | tr "," "\n" | sed "s/^ //" | grep -qvE "^[A-Za-z]+:[A-Za-z][A-Za-z0-9-]* int -?[0-9]+ [0-9]+$" && [ "$(arenas | grep "^OwnerSettings" | wc -c)" -lt 4096 ]'
feats() { sed -n "/^\[Features\]/,/^\[/p" "$CZ/global.conf"; }
check "[Features]: owners may install the listed catalogue features; the zone's own Keys kept" 'feats | grep -qx "OwnerMay = listed" && feats | grep -qx "OwnerList = foundation.ctf, foundation.hold-base, foundation.escort, foundation.time-trial, foundation.duel, foundation.base-duel" && feats | grep -qx "Keys = 1111111111111111111111111111111111111111111111111111111111111111" && [ "$(grep -c "^Keys" "$CZ/global.conf")" = 1 ]'
check "sysop decides on owned arenas and features; its other lines kept" 'grep -qx zonelink_arenas "$CZ/groupdef.dir/sysop" && grep -qx zonelink_features "$CZ/groupdef.dir/sysop" && grep -qx zonelink_link "$CZ/groupdef.dir/sysop" && grep -qx cmd_aa "$CZ/groupdef.dir/sysop"'
check "the owner's group and the template from the kit" 'grep -qx managebots "$CZ/groupdef.dir/arenaowner" && cmp -s "$CZ/../arena-templates/default/arena.conf" "$CBD/stage/zone/arena-templates/default/arena.conf"'
B=$(cat "$CBD/root/backup-test-zone-latest")
check "the backup holds global.conf, modules.conf (which a rollback restores) and groupdef.conf as they were, and lists the files the step added" 'cmp -s "$B/global.conf" "$H/own-before/global.conf" && cmp -s "$B/modules.conf" "$H/own-before/modules.conf" && cmp -s "$B/zone/conf/groupdef.conf" "$H/zone-groupdef.conf" && grep -qx conf/groupdef.dir/arenaowner "$B/zone-absent" && grep -qx arena-templates/default/arena.conf "$B/zone-absent"'
cbsnap own-on; cp "$CZ/groupdef.dir/arenaowner" "$H/own-on/arenaowner"; cp "$CZ/groupdef.conf" "$H/own-on/groupdef.conf"
expect ok "owned arenas: already on (nothing changed)" "the same deploy again changes nothing (the group is there now)" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
check "nothing changed (Scopes kept: the link step no longer resets it to read)" 'cbsame own-on && cmp -s "$CZ/groupdef.dir/arenaowner" "$H/own-on/arenaowner" && cmp -s "$CZ/groupdef.conf" "$H/own-on/groupdef.conf" && grep -qx "Scopes = read, features, arenas" "$CZ/global.conf"'
expect ok "owned arenas: already on (nothing changed)" "a later deploy without --central-biller keeps it on (the zone is linked)" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "still nothing changed" 'cbsame own-on'
sed -i.bak 's/^Scopes = read, features, arenas$/Scopes = read, extra/' "$CZ/global.conf"; rm -f "$CZ/global.conf.bak"
expect ok "owned arenas: \[ZoneLink\] Scopes + features, arenas" "a Scopes missing some gains them, keeping the zone's own" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "Scopes = read, extra, features, arenas" 'grep -qx "Scopes = read, extra, features, arenas" "$CZ/global.conf"'
sed -i.bak 's/^OwnerSettings = .*$/OwnerSettings = Warbird:InitialSpeed int 0 100, Spawn:team1-x int 0 500/' "$CZ/global.conf"; rm -f "$CZ/global.conf.bak"
expect ok "owned arenas: \[Arenas\] OwnerSettings + team spawns" "a zone's own OwnerSettings gains the team spawns it lacks" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "its own entries kept first, Spawn:Team1-X not added twice (any case), the other eleven after" 'arenas | grep -qx "OwnerSettings = Warbird:InitialSpeed int 0 100, Spawn:team1-x int 0 500, Spawn:Team0-X int 0 1023, Spawn:Team0-Y int 0 1023, Spawn:Team0-Radius int 0 50, Spawn:Team1-Y int 0 1023, Spawn:Team1-Radius int 0 50, Spawn:Team2-X int 0 1023, Spawn:Team2-Y int 0 1023, Spawn:Team2-Radius int 0 50, Spawn:Team3-X int 0 1023, Spawn:Team3-Y int 0 1023, Spawn:Team3-Radius int 0 50"'
expect ok "owned arenas: already on (nothing changed)" "and once it has them, nothing changes" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
sed -i.bak 's/^OwnerList = .*$/OwnerList = foundation.ctf, example.mine/' "$CZ/global.conf"; rm -f "$CZ/global.conf.bak"
expect ok "owned arenas: \[Features\] OwnerList + foundation.time-trial, foundation.duel, foundation.base-duel" "a zone's own OwnerList gains Time Trial, Duel and Base duel, the rest kept" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "OwnerList = foundation.ctf, example.mine, foundation.time-trial, foundation.duel, foundation.base-duel" 'feats | grep -qx "OwnerList = foundation.ctf, example.mine, foundation.time-trial, foundation.duel, foundation.base-duel" && [ "$(feats | grep -c "^OwnerList")" = 1 ]'
expect ok "owned arenas: already on (nothing changed)" "and once it lists them, nothing changes" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
sed -i.bak 's/^OwnerList = .*$/OwnerList = Foundation.Time-Trial, Foundation.Duel, example.mine, FOUNDATION.BASE-DUEL/' "$CZ/global.conf"; rm -f "$CZ/global.conf.bak"
expect ok "owned arenas: already on (nothing changed)" "a list that has them in another case is kept as it is" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "OwnerList as the zone wrote it" 'feats | grep -qx "OwnerList = Foundation.Time-Trial, Foundation.Duel, example.mine, FOUNDATION.BASE-DUEL"'
# features and lua (#115): a zone's own lines stay where they are; a missing one goes next to the other
printf 'chatnet\nfeatures\nchat\n' > "$H/m-own"; grep -vx -e chatnet -e chat -e features "$CZ/modules.conf" >> "$H/m-own"; cp "$H/m-own" "$CZ/modules.conf"
printf '\n[Lua]\nDirectory = zone-lua\n' >> "$CZ/global.conf"; cp "$CZ/global.conf" "$H/g-lua"
expect ok "owned arenas: already on (nothing changed)" "a zone that loads features elsewhere, with its own [Lua], keeps both" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "modules.conf and its [Lua] as the zone wrote them" 'cmp -s "$CZ/modules.conf" "$H/m-own" && cmp -s "$CZ/global.conf" "$H/g-lua"'
grep -vx features "$CZ/modules.conf" > "$H/m-nofeat"; cp "$H/m-nofeat" "$CZ/modules.conf"
expect ok "owned arenas: features in modules.conf" "a zone with its own lua but no features gains it, just before lua" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "features once, just before the zone's lua" '[ "$(mods | grep -B1 -x lua | head -1)" = features ] && [ "$(grep -cx features "$CZ/modules.conf")" = 1 ]'
check "the backup holds modules.conf without it, for a rollback" 'cmp -s "$(cat "$CBD/root/backup-test-zone-latest")/modules.conf" "$H/m-nofeat"'
grep -vx lua "$CZ/modules.conf" > "$H/m-nolua"; printf 'features\nchatnet\n' > "$H/m-x"; grep -vx -e features -e chatnet "$H/m-nolua" >> "$H/m-x"; cp "$H/m-x" "$CZ/modules.conf"
expect ok "owned arenas: lua in modules.conf" "a zone with its own features but no lua gains it, just after features" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "lua once, just after the zone's features, which stays first" '[ "$(mods | head -2 | tr "\n" " ")" = "features lua " ] && [ "$(grep -cx lua "$CZ/modules.conf")" = 1 ]'
grep -vx -e features -e lua "$CZ/modules.conf" > "$H/m-neither"; cp "$H/m-neither" "$CZ/modules.conf"
expect ok "owned arenas: features and lua in modules.conf" "a zone with neither gains both, after arenaown" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "features then lua, right after arenaown" '[ "$(mods | grep -A2 -x arenaown | tr "\n" " ")" = "arenaown features lua " ]'
cp "$H/m-neither" "$CZ/modules.conf"; printf 'x\n' > "$CBD/stage/bin/oss-server"; nb_old=$(cbn)
expect refused "this oss-server has no features module" "an oss-server without the features module is refused" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "refused in the preflight: no backup, modules.conf as it was" '[ "$(cbn)" = "$nb_old" ] && cmp -s "$CZ/modules.conf" "$H/m-neither"'
printf 'x\nfeatures_unblock\n' > "$CBD/stage/bin/oss-server"; cp "$CBD/stage/zone/conf/modules.conf" "$H/kit-modules"; grep -vx lua "$H/kit-modules" > "$CBD/stage/zone/conf/modules.conf"
expect refused "this oss-server has no lua module" "an oss-server without the lua module is refused" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "refused in the preflight: no backup, modules.conf as it was" '[ "$(cbn)" = "$nb_old" ] && cmp -s "$CZ/modules.conf" "$H/m-neither"'
cp "$H/kit-modules" "$CBD/stage/zone/conf/modules.conf"
expect ok "owned arenas: features and lua in modules.conf" "with both modules back, the zone gains them" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
sed -i.bak 's/^OwnerControls = .*$/OwnerControls = privacy/' "$CZ/global.conf"; rm -f "$CZ/global.conf.bak"
expect ok "owned arenas: already on (nothing changed)" "a zone's own OwnerControls is kept" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "OwnerControls = privacy, as the zone set it" 'arenas | grep -qx "OwnerControls = privacy" && [ "$(arenas | grep -c "^OwnerControls")" = 1 ]'
sed -i.bak '/^OwnerControls = /d' "$CZ/global.conf"; rm -f "$CZ/global.conf.bak"
expect ok "owned arenas: \[Arenas\] OwnerControls" "a zone without OwnerControls gains it" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "OwnerControls = privacy, restart, messages" 'arenas | grep -qx "OwnerControls = privacy, restart, messages"'
printf '[default]\n#include groupdef.dir/default\n[ArenaOwner]\n#include groupdef.dir/default\nzone_own_owner_cap\n' > "$CZ/groupdef.conf"; cp "$CZ/groupdef.conf" "$H/own-group.conf"
expect ok "owned arenas: already on (nothing changed)" "a zone with its own [arenaowner] group (other lines, other case) keeps it" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org
check "groupdef.conf untouched" 'cmp -s "$CZ/groupdef.conf" "$H/own-group.conf"'
cp "$H/zone-groupdef.conf" "$CZ/groupdef.conf"
cp "$H/own-before/global.conf" "$H/own-before/modules.conf" "$CZ/"; cp "$H/own-before/sysop" "$CZ/groupdef.dir/sysop"; cp "$H/own-before/default" "$CZ/groupdef.dir/default"
rm -rf "$CZ/groupdef.dir/arenaowner" "$CZ/../arena-templates"
touch "$FAKE/break-oss-test-zone"
expect refused "rolling back" "a switch with owned arenas whose zone does not come up" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org
rm "$FAKE/break-oss-test-zone"
check "is put back: the zone's files as they were (groupdef.conf without the group), the added ones gone" 'cbsame own-before && cmp -s "$CZ/groupdef.conf" "$H/zone-groupdef.conf" && [ ! -e "$CZ/groupdef.dir/arenaowner" ] && [ ! -e "$CZ/../arena-templates/default/arena.conf" ]'
printf 'chatnet\nchat\nauth_file\n; billing_ssc\n; zonelink\n' > "$CBD/stage/zone/conf/modules.conf"
expect ok "owned arenas: this oss-server has no arenaown module" "an oss-server without arenaown: the step is left off, and says so" -- "${RCB[@]}" "$CBD/stage" --host wormhole.example.org --central-biller site.example.org --print-config
cp "$H/cb-before/global.conf" "$H/cb-before/modules.conf" "$CZ/"; cp "$H/cb-before/sysop" "$CZ/groupdef.dir/sysop"; cp "$H/cb-before/default" "$CZ/groupdef.dir/default"; rm -f "$CZ/groupdef.conf"
rm -f "$FAKE/busy-1855"

# hand-edited markers in the wrong order, a kit with a second site, a listener without a pid: refused, nothing changed
G=$H/guard; mkdir -p "$G"; cp -R "$F/stage" "$G/stage"; rm -rf "$F/varlib/zone"
RI=(env DEPLOY_LOCK_CHECK=0 PATH="$H/stubs:$PATH" OPT="$F/opt" VARLIB="$F/varlib" WWW="$F/www" UNIT_DIR="$F/units"
  CADDYFILE="$F/etc/Caddyfile" CADDY_DATA="$F/caddy" BACKUP_ROOT="$F/root" PROC="$SRV/proc" HEALTH_TRIES=1 HEALTH_SLEEP=0 CERT_WAIT=4
  ZONE_PING_CMD='echo 0' DARE_PING_CMD='echo 3' GATEWAY_VENV_CMD='mkdir -p "$1/bin"' bash "$REPO/deploy/remote-install-test-zone.sh")
{ echo "# END oss-test-zone"; cat "$H/Caddyfile.orig"; echo "# BEGIN oss-test-zone (dare-zone deploy/remote-install-test-zone.sh; do not edit by hand)"; } > "$F/etc/Caddyfile"
cp "$F/etc/Caddyfile" "$G/Caddyfile.swapped"
expect refused "before" "markers in the wrong order"            -- "${RI[@]}" "$G/stage" --host wormhole.example.org
check "Caddyfile untouched" 'cmp -s "$F/etc/Caddyfile" "$G/Caddyfile.swapped"'
cp "$H/Caddyfile.orig" "$F/etc/Caddyfile"
printf 'other.example.org {\n\tfile_server\n}\n' >> "$G/stage/kit/Caddyfile"
expect refused "exactly one site" "kit Caddyfile with a second site" -- "${RI[@]}" "$G/stage" --host wormhole.example.org
cp "$K/Caddyfile" "$G/stage/kit/Caddyfile"
cat > "$H/stubs/ss" <<'S2'
#!/bin/bash
p=${2##*:}; [ "$p" = 4543 ] && echo "UNCONN 0 0 0.0.0.0:4543 0.0.0.0:*"
exit 0
S2
expect refused "port 4543 is in use by pid unknown" "listener without a pid" -- "${RI[@]}" "$G/stage" --host wormhole.example.org
check "nothing installed" '[ -z "$(ls "$F/units")" ] && [ ! -e "$F/opt/bin/oss-server" ] && cmp -s "$F/etc/Caddyfile" "$H/Caddyfile.orig"'

echo
if [ "$fail" = 0 ]; then echo "all $n cases passed"; else echo "FAILED"; fi
exit "$fail"
