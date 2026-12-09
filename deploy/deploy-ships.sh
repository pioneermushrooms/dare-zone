#!/bin/bash
# Installs the ship service (ships/: the ship generator behind a loopback HTTP API) on the
# Foundation server, as systemd unit dare-ships. Run from your Mac. Safe to re-run.
#
#   deploy/deploy-ships.sh [--set-key | --key-stdin] [--set-tripo-key | --tripo-key-stdin]
#                          [--tripo-accounts "12, 34"] [--with-blender]
#
#   --set-key     also asks (without echo) for the PixelLab API key and stores it on the server in
#                 /etc/dare-ships.env (root, mode 600). Without a key, Random ships work and Prompt
#                 answers "not set up on this server yet".
#   --key-stdin   the same, reading the key from stdin (one line) instead of a prompt
#   --set-tripo-key, --tripo-key-stdin
#                 the same for the Tripo API key (3D ships, a test option). Each key replaces only its
#                 own line of /etc/dare-ships.env; the other is kept.
#   --tripo-accounts LIST
#                 the accounts (ids, comma-separated) offered 3D ships: written to the zone's
#                 conf/dare-tripo.conf ([Tripo] Accounts), read again by the zone when it changes.
#                 An empty LIST ("") offers them to no one.
#   --with-blender
#                 installs Blender $BLENDER_VERSION (official Linux build, SHA-256 checked) in
#                 /opt/blender, which renders 3D ships. Without Blender, 3D ships stay off.
#   DEPLOY_HOST   ssh target (default root@5.161.238.245)
#   ZONE_CONF     zone conf folder on the server (default /opt/subspace/zone/conf)
#   TRIPO_DAILY_CAP in /etc/dare-ships.env (optional, default 20): new 3D models a UTC day, zone-wide.
#
# On the server: /opt/dare-ships (code + venv with Pillow and requests), service user dare-ships,
# listening on 127.0.0.1:8089 only. The zone's web server (Dare.Arenas) calls it for
# /account/api/shipyard/generate; set DARE_SHIPS_URL in the zone's environment to move it.
# Keys go over ssh's stdin, never on a command line, and are never printed or logged.
set -euo pipefail

HOST=${DEPLOY_HOST:-root@5.161.238.245}
SSH=${SSH:-ssh}
ZONE_CONF=${ZONE_CONF:-/opt/subspace/zone/conf}
# Blender for 3D ships: the official Linux build, pinned. The SHA-256 is the linux-x64 line of the
# release's published blender-<version>.sha256 (https://download.blender.org/release/); change both
# together. Without a pin, --with-blender refuses to install anything.
BLENDER_VERSION=5.3.0
BLENDER_SHA256="dacb8264197a3f7fda6001285a5a506fc97ee943881261c2c3bd63c882f22e05"  # blender-5.3.0-linux-x64.tar.xz
cd "$(dirname "$0")/.."
# shellcheck source=deploy/ships-env.sh
. deploy/ships-env.sh

SET_KEY=0 SET_TRIPO=0 ACCOUNTS=- WITH_BLENDER=0
while [ $# -gt 0 ]; do
  case "$1" in
    --set-key) SET_KEY=1 ;;
    --key-stdin) SET_KEY=2 ;;
    --set-tripo-key) SET_TRIPO=1 ;;
    --tripo-key-stdin) SET_TRIPO=2 ;;
    --tripo-accounts) [ $# -ge 2 ] || { echo "--tripo-accounts needs a list of account ids" >&2; exit 2; }; ACCOUNTS=$2; shift ;;
    --with-blender) WITH_BLENDER=1 ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
  shift
done
if [ $SET_KEY = 2 ] && [ $SET_TRIPO = 2 ]; then
  echo "read one key from stdin at a time (--key-stdin or --tripo-key-stdin)" >&2; exit 2
fi
if [ $WITH_BLENDER = 1 ] && ! [[ $BLENDER_SHA256 =~ ^[0-9a-f]{64}$ ]]; then
  echo "BLENDER_SHA256 in deploy/deploy-ships.sh is not filled in; nothing was changed" >&2; exit 1
fi
if [ "$ACCOUNTS" != - ] && ! [[ $ACCOUNTS =~ ^[[:space:]]*([0-9]+[[:space:],;]*)*$ ]]; then
  echo "--tripo-accounts takes account ids (numbers) separated by commas; nothing was changed" >&2; exit 1
fi

# read_key <1 prompt | 2 stdin> <what>: one key, checked; printed for the caller to capture.
read_key() {
  local how=$1 what=$2 key=""
  if [ "$how" = 2 ]; then
    IFS= read -r key || true
  else
    [ -t 0 ] || { echo "run this in a terminal: it asks for the key without echoing it" >&2; exit 2; }
    read -rsp "$what API key (input hidden): " key; echo >&2
  fi
  if [ -z "$key" ] || [[ $key == *[[:space:]]* ]] || [[ $key == *[^[:print:]]* ]]; then
    echo "empty key, or whitespace/control characters in it; nothing was changed" >&2; exit 1
  fi
  printf '%s' "$key"
}

# What goes to the server on stdin: one NAME=value line per setting to change.
SETTINGS=""
if [ $SET_KEY != 0 ]; then KEY=$(read_key $SET_KEY PixelLab); SETTINGS+="PIXEL_LAB_API_KEY=$KEY"$'\n'; fi
if [ $SET_TRIPO != 0 ]; then KEY=$(read_key $SET_TRIPO Tripo); SETTINGS+="TRIPO_API_KEY=$KEY"$'\n'; fi
unset KEY
if [ "$ACCOUNTS" != - ]; then SETTINGS+="TRIPO_ACCOUNTS=$(tr -s ' ;,' ',' <<<"$ACCOUNTS" | sed 's/^,//; s/,$//; s/,/, /g')"$'\n'; fi

echo "== copying ships/ to $HOST:/opt/dare-ships"
COPYFILE_DISABLE=1 tar -C ships --exclude __pycache__ -czf - foundation_ships shipgen.py graphics.py relief.py digits.py palettes.py service.py tripo_ship.py vendor requirements.txt pyproject.toml | $SSH "$HOST" 'set -e
  id -u dare-ships >/dev/null 2>&1 || useradd --system --home /opt/dare-ships --shell /usr/sbin/nologin dare-ships
  mkdir -p /opt/dare-ships && rm -f /opt/dare-ships/._* /opt/dare-ships/stylegen.py /opt/dare-ships/style-refs.png && tar -C /opt/dare-ships -xzf - && chown -R root:root /opt/dare-ships'

if [ $WITH_BLENDER = 1 ]; then
  echo "== Blender $BLENDER_VERSION in /opt/blender"
  # shellcheck disable=SC2016  # the $-expressions are meant for the remote shell
  $SSH "$HOST" "BV=$BLENDER_VERSION SHA=$BLENDER_SHA256 bash -s" <<'BLENDER'
set -euo pipefail
dir=/opt/blender/$BV
if [ ! -x "$dir/blender" ]; then
  # the libraries Blender loads even headless (-b); no display or GPU is needed
  DEBIAN_FRONTEND=noninteractive apt-get install -y -q --no-install-recommends \
    libxi6 libxxf86vm1 libxfixes3 libxrender1 libgl1 libegl1 libxkbcommon0 libsm6 libice6 xz-utils curl >/dev/null
  tmp=$(mktemp -d)
  trap 'rm -rf "$tmp"' EXIT
  curl -fsSL -o "$tmp/blender.tar.xz" "https://download.blender.org/release/Blender${BV%.*}/blender-$BV-linux-x64.tar.xz"
  echo "$SHA  $tmp/blender.tar.xz" | sha256sum -c --quiet - || { echo "Blender download failed its SHA-256 check; nothing installed" >&2; exit 1; }
  mkdir -p "$dir.new"
  tar -xJf "$tmp/blender.tar.xz" --strip-components=1 -C "$dir.new"
  mv "$dir.new" "$dir"
fi
ln -sfn "$dir/blender" /opt/blender/blender
/opt/blender/blender -b --factory-startup --version 2>/dev/null | head -1
BLENDER
fi

echo "== venv, unit, start"
# shellcheck disable=SC2016  # the $-expressions are meant for the remote shell
REMOTE="$(declare -f set_env_line set_ini_section)"'
set -euo pipefail
[ -f /etc/dare-ships.env ] || (umask 077; : > /etc/dare-ships.env)
while IFS= read -r line; do
  name=${line%%=*} value=${line#*=}
  case "$name" in
    PIXEL_LAB_API_KEY|TRIPO_API_KEY)
      set_env_line /etc/dare-ships.env "$name" "$value"; echo "$name stored in /etc/dare-ships.env" ;;
    TRIPO_ACCOUNTS)
      new=0; [ -f "'"$ZONE_CONF"'/dare-tripo.conf" ] || new=1
      set_ini_section "'"$ZONE_CONF"'/dare-tripo.conf" Tripo Accounts "$value"
      [ $new = 0 ] || chown subspace:subspace "'"$ZONE_CONF"'/dare-tripo.conf"
      echo "3D ships offered to accounts: ${value:-none}" ;;
  esac
done
unset line value
umask 022'
# shellcheck disable=SC2016  # the rest of the remote script, single-quoted for the remote shell
printf '%s' "$SETTINGS" | $SSH "$HOST" "$REMOTE"'

chmod -R a+rX /opt/dare-ships
command -v python3 >/dev/null || { echo "python3 is missing" >&2; exit 1; }
[ -x /opt/dare-ships/venv/bin/python ] || python3 -m venv /opt/dare-ships/venv \
  || { echo "python3 -m venv failed: apt-get install python3-venv, then re-run" >&2; exit 1; }
/opt/dare-ships/venv/bin/pip install -q --upgrade -r /opt/dare-ships/requirements.txt
cat > /etc/systemd/system/dare-ships.service <<UNIT
[Unit]
Description=Foundation ship generator (loopback only)
After=network.target

[Service]
User=dare-ships
WorkingDirectory=/opt/dare-ships
EnvironmentFile=/etc/dare-ships.env
StateDirectory=dare-ships
ExecStart=/opt/dare-ships/venv/bin/python /opt/dare-ships/service.py --host 127.0.0.1 --port 8089
Restart=on-failure
NoNewPrivileges=yes
# Blender renders 3D ships in this unit: a runaway render cannot take the server with it.
MemoryMax=3G
TasksMax=512
ProtectSystem=strict
ProtectHome=yes
PrivateTmp=yes

[Install]
WantedBy=multi-user.target
UNIT
systemctl daemon-reload
systemctl enable --now dare-ships >/dev/null
systemctl restart dare-ships
for i in $(seq 1 20); do
  if out=$(curl -fsS http://127.0.0.1:8089/health 2>/dev/null); then echo "dare-ships healthy: $out"; exit 0; fi
  sleep 1
done
echo "dare-ships did not answer on 127.0.0.1:8089; journalctl -u dare-ships -n 50" >&2; exit 1'
