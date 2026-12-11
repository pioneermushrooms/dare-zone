#!/bin/bash
# Installs the Open SubSpace template test zone ("Wormhole") and its browser page on the Foundation
# server, beside the Dare zone. Runs ON the server as root; deploy/deploy-test-zone.sh copies a staging
# folder there and calls this script. Safe to re-run.
#
#   remote-install-test-zone.sh <stageDir> --host <name> [--name <zone name>] [--ship-visual "<spec>"]... [--open]
#       [--central-biller <site host>] [--directory on|off]
#   remote-install-test-zone.sh <stageDir> --host <name> --print-config
#       prints the Caddy block and the units it would install, and changes nothing (any machine)
#
# <stageDir> holds bin/oss-server (Linux x86-64 release build; with the Bots pack also bin/oss-bot), kit/
# (oss-server's deploy/test-zone at the deployed commit), zone/ (files of oss-server's bundled zone at that commit:
# conf/modules.conf, which says which modules it has, and conf/items.conf, the sample shop catalogue), packs/ (the
# pack zips to offer), arenas/ (optional: arenas/<name>/ with each arena's arena.conf and map), play/ (the browser
# page with its config.json) and deploy/ (this folder).
#
# It owns only these, and touches nothing of the Dare zone (unit subspace, UDP 5000/5001, its gateway
# on UDP 4443, 127.0.0.1:8088, /opt/subspace, /var/www/foundation):
#   /opt/oss-test-zone/bin/oss-server, /opt/oss-test-zone/gateway/   the binary, the gateway and its venv
#   /opt/oss-test-zone/bin/oss-bot                                     the bot program the bots module starts
#   /var/lib/oss-test-zone/zone                                        the zone (settings, scores, keys)
#   /var/www/oss-test-zone/play                                        the page (and the live record)
#   /etc/systemd/system/oss-test-zone{,-gateway}.service               the two units
#   the block between "# BEGIN oss-test-zone ..." and "# END oss-test-zone" in the Caddyfile
#
# What it does, in order:
#  0. preflight: --host resolves only to addresses of this machine (DNS first, DNS-only: a proxied
#     record carries no UDP, and Caddy gets no certificate); UDP 5400, 5401, 4543 and TCP 5400 are free
#     or held by the test zone's own units; no other Caddy site block for --host; python3 3.10+; the
#     staged files are complete; notes the Dare zone's process (unit subspace) and whether it answers
#  1. backs up everything it may change to /root/backup-test-zone-<utc timestamp>/
#  2. the binary, the user oss-test-zone, the zone: on first install the kit's prepare-zone.sh writes
#     it (port 5400, the packs offered, --name, --ship-visual); afterwards only the pack zips are added
#     and [Packs] Optional is set to the staged packs (settings, passwords, data, ship visuals kept).
#     --open: the kit's open-zone.sh opens the zone (no zone password; a new name keeps the password it
#     first uses; listed names keep theirs; nothing else in the zone changes). It is tried on a copy of
#     conf/ during preflight first, so a zone it refuses (staff names nobody registered) is never touched.
#     The staged arenas: each arenas/<name>/'s files are copied into the zone's arenas/<name>/ (other
#     files there, and arenas not staged, are kept); what was there is backed up and put back by a
#     rollback, and an arena folder this run created is removed by it.
#     Without --open the zone's logins stay as they are: an open zone stays open. passwd.conf is backed
#     up (and put back by a rollback) only when this run opens the zone, so a failed deploy never takes
#     back the names players registered.
#     When the kit serves webstatus (its Caddyfile routes /play/api/), webstatus is switched on in the
#     zone: `webstatus` in conf/modules.conf, [WebStatus] Listen = 127.0.0.1:5480 and ChatBridge = 1 in
#     conf/global.conf, each only if missing (an existing ChatBridge is kept). Checked on a copy of those
#     two files in the preflight: a [WebStatus] Listen other than 127.0.0.1:5480 (above all a
#     non-loopback one) is refused.
#     The shop, the hill and the bots (oss-server's items, hill and bots modules), each only if the deployed
#     oss-server bundles the module (zone/conf/modules.conf) and, for the hill and the bots, the staged packs
#     hold foundation.hill / foundation.bots. Only what is missing is added; every other line stays:
#       items: `items` in modules.conf; an [Items] section that #includes conf/items.conf (the bundled sample
#              catalogue, written only if the zone has none) in global.conf, unless the zone has its own [Items];
#              `items` added to AttachModules in [Modules] of the public arenas' arena.conf (arenas/(public)/
#              if the zone has one, else arenas/(default)/, which scf includes too). An arena.conf that attaches
#              `buy` (which also answers ?buy) is refused.
#       hill:  `hill` in modules.conf; a [Hill] section in arenas/scf/arena.conf (scf.lvl: the ring in the middle
#              of the great hall's pod, X 498 Y 388 Radius 10, oss-server's own suggested spot), unless the
#              arena has its own [Hill]. An scf arena on another map is refused.
#       bots:  `bots` in modules.conf (at the end: after the auth modules, which it wraps); managebots in
#              conf/groupdef.dir/smod; bin/oss-bot installed as $OPT/bin/oss-bot, where the module looks.
#       cmdlist: when the staged packs hold example.zone-commands (Zone Commands, which lists the zone's commands),
#              `cmdlist` in modules.conf (at the end: after extension and cmdman, as the module asks); no settings.
#       skins: when the staged packs hold example.skins (oss-client's three Warbird skins) and the oss-server bundles
#              the skins, grants and shipvisual modules (commented out is enough): `grants`, `shipvisual` and
#              `skins` in modules.conf, in that order, each only if missing; a [Skins] in global.conf: Pack
#              example.skins, Skin1-3 Ember, Glacier, Gold (Warbird), Free = 1 2 (everyone), Staff = 3 (any group
#              but default, who may wear the free ones too); cmd_skin for everyone (conf/groupdef.dir/default);
#              cmd_grant, cmd_revoke and cmd_grants for smod (and sysop, which includes smod).
#       nameeffects: when the staged packs hold foundation.name-fx and the oss-server bundles nameeffects and grants:
#              `grants` and `nameeffects` in modules.conf; a [NameEffects] in global.conf: Pack foundation.name-fx,
#              Effect1-6 Flames, Sparkles, Smoke, Electric, Frost, Orbit, Free = 1 2 3, Staff = 4 5 6;
#              cmd_nameeffect for everyone; the grant commands for smod as above.
#              A [Skins] or [NameEffects] with a setting of the zone's own is kept as it is; one with only
#              comments (as oss-server's bundled global.conf has) gets the settings at its end.
#       rewards: wherever items is turned on and the oss-server bundles rewards (money and experience for playing,
#              into the items wallet): `rewards` in modules.conf (after items); `rewards` added to AttachModules in
#              the same arena.conf as items; a [Rewards] there: KillMoney 50, KillExp 5, FlagPickupMoney 20,
#              FlagWinMoney 500, FlagWinExp 50, GoalMoney 100, GoalTeamMoney 25, OnlineMoney 10 every
#              OnlineInterval 60 seconds (MinPlayers left at the module's default), unless that arena.conf has a
#              [Rewards] with a setting of its own. Staff wallet commands: cmd_showmoney and privcmd_showmoney for
#              mod; cmd_give, cmd_giveexp, cmd_setmoney and their privcmd_ forms for smod (and sysop), each only if
#              missing. They also need the staff member in staff.conf's [(global)], which this script never writes.
#              Staging example.shop (the Shop pack) from an oss-server without items and rewards is refused.
#     On a kept zone this is checked on a copy in the preflight like the webstatus and voice steps; the files
#     are backed up and put back by a rollback (a file the step created is removed).
#     --directory on: the zone is listed on the public SubSpace directory servers (the zone lists in Continuum
#     and other clients): oss-server's `directory` module in modules.conf (the bundled "; directory" line
#     uncommented where it is, else added at the end); in global.conf's [Directory], Server1-4 = the four public
#     directories the Dare site's zone list reads (only if the zone names no server of its own), Name = --name
#     and Description = a plain line with --host's page (each only if missing or still oss-server's bundled
#     placeholder). The directory password stays unset (oss-server's default). --directory off: the `directory`
#     line is commented out, so the zone drops off the lists ([Directory] kept). Without --directory nothing of
#     this changes. Checked on a copy in the preflight like the voice step.
#  3. the page (on an open zone its config.json blurb says how to log in; on the central biller the blurb, "logins":
#     "site" and links.register / links.forgot to the site's sign-up, back to /play/, and forgotten-password pages),
#     the gateway files (a new venv only when requirements.txt changed)
#  4. Caddy: the marked block for --host (from the kit's Caddyfile; on the central biller /account/signup and /sign-up/
#     redirect to the site's sign-up, back to /play/) added or replaced; nothing else in
#     the Caddyfile changes (checked); validated before it is installed, then caddy reloaded; waits for
#     Caddy's certificate for --host (the gateway serves WebTransport with it)
#  5. the units (the gateway's with that certificate and https://<host> filled in). On a kept zone, the zone is
#     stopped first and its persist database (the wallets, scores and grants: [Persist] Database in global.conf,
#     default data/oss.db in the zone, with any -wal and -shm beside it) copied to <backup>/db/, so the copy is
#     whole and is taken before the new server starts (a new server may migrate it in place); a rollback stops
#     the zone and puts it back. Then it restarts both and
#     requires: both active, the zone answering pings on 5401, the gateway on UDP 4543, the page and
#     config.json served; and the Dare zone still the same process, answering as before.
#     Otherwise (or on any error from step 2 on) it rolls everything back.
#
# --central-biller <site host>: logins go to the Foundation site's central biller (the site service on this
#     server, UDP $BILLER_PORT on loopback) and the zone links to the site (wss://<site host>/link/v1). In the
#     zone: billing_ssc in place of auth_file and zonelink in modules.conf; [Billing] IP, Port, Password and
#     ServerName, and [ZoneLink] Site and Scopes, in global.conf; zonelink_link, zonelink_zone and cmd_unlink for
#     sysop, and cmd_link for every player (conf/groupdef.dir/default), as oss-server's docs/zone-link.md asks.
#     The password is the zone's own on the biller (foundation-ops trust-zone-biller.sh puts it in $BILLER_ENV
#     as WORMHOLE_BILLER_PASSWORD; it is never printed). Preflight refuses unless: the password is there and fits
#     the protocol (1-31 bytes, no spaces at either end, no line breaks), the site service holds UDP
#     $BILLER_PORT, and every staff.conf name is a pilot name of a confirmed site account (whoever owns a
#     name on the site is that player here, staff rights included). Checked on a copy first, like webstatus.
#     passwd.conf is kept as it is, so the zone's own logins come back if billing_ssc is swapped back for
#     auth_file (restore conf/modules.conf and conf/global.conf from a backup). Later deploys keep it on.
#
# Owned arenas and site features (owned_conf), on a zone linked to the site (--central-biller, or zonelink already in
#     its modules.conf) when this oss-server has arenaown: arenaown in modules.conf after zonelink; features (the
#     features store, which installs the site's features) and lua (which runs their modules), features first, each
#     only if missing (both after arenaown when the zone has neither; else next to the one it has), refused if this
#     oss-server lacks either module; no [Lua] settings and none of oss-server's example Lua modules; [ZoneLink] Scopes
#     gains read, features, arenas; [Arenas] (Mode, PerPlayer, PerDay, Templates, ArchiveAfterDays, OwnerWrites,
#     OwnerSettings, Sources, OwnerControls) and [Features] (OwnerMay, OwnerList, Keys), each only where missing, except that an
#     OwnerSettings line the zone has gains the team spawn entries (Spawn:Team0-X .. Spawn:Team3-Radius) it lacks;
#     zonelink_arenas and zonelink_features for sysop; groupdef.dir/arenaowner and arena-templates/default/ from the
#     kit if missing; an [arenaowner] group appended to groupdef.conf, as oss-server's zone/conf/groupdef.conf has it
#     (its comment included), if the zone's has none: every other group, and an [arenaowner] the zone already has,
#     kept as they are. Refused (before any change) if the zone has no groupdef.conf, or lacks the group and this
#     oss-server's groupdef.conf has none to copy. Checked on a copy first.
#
# Never deletes the zone directory. Keeps the 3 newest staging folders (test-zone-deploy-*).
#
# Test seams (production defaults): DEPLOY_LOCK_CHECK, OPT, VARLIB, WWW, UNIT_DIR, CADDYFILE, CADDY_DATA,
# BACKUP_ROOT, ZONE_PING_CMD, DARE_PING_CMD, GATEWAY_VENV_CMD, HEALTH_TRIES, HEALTH_SLEEP, CERT_WAIT,
# ZONE_USER, PROC, SHOP_CHECK_CMD (stands in for the oss-bot run of the shop check; $ARENA names the arena).
set -Eeuo pipefail

usage() { sed -n '6,8p' "$0" >&2; exit 2; }
[ $# -ge 1 ] || usage
STAGE=$(cd "$1" && pwd); shift
HOST="" NAME="Wormhole" PRINT=0 OPEN=0 CB_SITE="" DIRECTORY=""
VISUALS=()
while [ $# -gt 0 ]; do
  case "$1" in
    --host) [ $# -ge 2 ] || usage; HOST=$2; shift 2 ;;
    --name) [ $# -ge 2 ] || usage; NAME=$2; shift 2 ;;
    --ship-visual) [ $# -ge 2 ] || usage; VISUALS+=("$2"); shift 2 ;;
    --print-config) PRINT=1; shift ;;
    --open) OPEN=1; shift ;;
    --central-biller) [ $# -ge 2 ] || usage; CB_SITE=$2; shift 2 ;;
    --directory) [ $# -ge 2 ] || usage; DIRECTORY=$2; shift 2 ;;
    *) echo "unknown option $1" >&2; usage ;;
  esac
done
die() { echo "ERROR: $*" >&2; exit 1; }
step() { echo; echo "== $*"; }
# a plain DNS name, lower case: it goes into the Caddyfile and a unit file
[[ $HOST =~ ^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$ ]] || die "--host '$HOST' is not a plain host name"
[ -z "$CB_SITE" ] || [[ $CB_SITE =~ ^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$ ]] || die "--central-biller '$CB_SITE' is not a plain host name"
[ "$OPEN" = 0 ] || [ -z "$CB_SITE" ] || die "--open and --central-biller: a zone on the central biller is not open (its logins are the site's)"
case "$DIRECTORY" in ""|on|off) ;; *) die "--directory '$DIRECTORY': on or off" ;; esac

# Only a guarded deploy may install (it holds the deploy lock: deploy/live-guard.sh).
DEPLOY_LOCK_FILE=${DEPLOY_LOCK_FILE:-/var/lock/foundation-deploy.lock}
if [ "$PRINT" = 0 ] && [ "${DEPLOY_LOCK_CHECK:-1}" = 1 ] && flock -n "$DEPLOY_LOCK_FILE" true; then
  echo "Refused: no deploy holds $DEPLOY_LOCK_FILE. Deploy from your Mac with deploy/deploy-test-zone.sh (see deploy/README.md)." >&2
  exit 1
fi

OPT=${OPT:-/opt/oss-test-zone}
VARLIB=${VARLIB:-/var/lib/oss-test-zone}
WWW=${WWW:-/var/www/oss-test-zone}
UNIT_DIR=${UNIT_DIR:-/etc/systemd/system}
CADDYFILE=${CADDYFILE:-/etc/caddy/Caddyfile}
CADDY_DATA=${CADDY_DATA:-/var/lib/caddy}
BACKUP_ROOT=${BACKUP_ROOT:-/root}
ZONE_USER=${ZONE_USER:-oss-test-zone}
PROC=${PROC:-/proc}
BILLER_ENV=${BILLER_ENV:-/etc/oss-test-zone.env}   # WORMHOLE_BILLER_PASSWORD, from foundation-ops trust-zone-biller.sh
BILLER_PORT=${BILLER_PORT:-1855}                    # the site service's SITE_BILLER_LISTEN (127.0.0.1)
SITE_UNIT=${SITE_UNIT:-site-service}
SITE_DIR=${SITE_DIR:-/srv/site-service}
SITE_ENV=${SITE_ENV:-/etc/site-service.env}
HEALTH_TRIES=${HEALTH_TRIES:-30}
HEALTH_SLEEP=${HEALTH_SLEEP:-2}
CERT_WAIT=${CERT_WAIT:-120}
GAME_PORT=5400 PING_PORT=5401 GATEWAY_PORT=4543
UNIT=oss-test-zone GW_UNIT=oss-test-zone-gateway
DARE_UNIT=subspace
BEGIN="# BEGIN oss-test-zone (dare-zone deploy/remote-install-test-zone.sh; do not edit by hand)"
END="# END oss-test-zone"
KIT=$STAGE/kit
# the staged arenas (arenas/<name>/)
STAGED_ARENAS=()
for d in "$STAGE/arenas"/*/; do if [ -d "$d" ]; then STAGED_ARENAS+=("$(basename "$d")"); fi; done
# arena_files <arena>: the staged arena's files; arena_replacing <arena>: those of them the zone has already
arena_files() { (cd "$STAGE/arenas/$1" && ls) | paste -sd, - | sed 's/,/, /g'; }
arena_replacing() {
  local f out=()
  for f in "$STAGE/arenas/$1"/*; do if [ -e "$VARLIB/zone/arenas/$1/$(basename "$f")" ]; then out+=("$(basename "$f")"); fi; done
  if [ ${#out[@]} -gt 0 ]; then printf '%s\n' "${out[@]}" | paste -sd, - | sed 's/,/, /g'; fi
}

# biller_conf <zone dir> <out dir>: writes conf/global.conf, conf/modules.conf, conf/groupdef.dir/sysop and default with the
# central biller and the zone link on into <out dir> (only what differs changes) and says what it did, never the
# password, which it reads from CB_PASSWORD in its environment. Exit 3: refused; the reason is on stderr.
biller_conf() {
  python3 - "$1" "$2" "$BILLER_PORT" "wss://$CB_SITE/link/v1" "$NAME" <<'PY'
import os, re, sys
src, out, port, site, name = sys.argv[1:6]
pw = os.environ.get("CB_PASSWORD", "")
def refuse(msg):
    print(msg, file=sys.stderr); sys.exit(3)
def read(rel, need=True):
    path = os.path.join(src, rel)
    if not os.path.isfile(path):
        if need:
            refuse(f"the zone has no {rel}")
        return None
    with open(path, encoding="latin-1", newline="") as f:
        return f.read()
def write(rel, text):
    path = os.path.join(out, rel)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="latin-1", newline="") as f:
        f.write(text)
done = []
# modules.conf: billing_ssc where auth_file was (the biller is then the zone's password check), and zonelink
m = read("conf/modules.conf").split("\n")
active = [l.strip() for l in m if l.strip() and l.strip()[0] not in ";#"]
if "billing_ssc" not in active:
    at = [i for i, l in enumerate(m) if l.strip() == "auth_file"]
    if len(at) != 1:
        refuse("conf/modules.conf has no single auth_file line to put billing_ssc in place of; set it by hand first")
    m[at[0]] = "billing_ssc"
    m[at[0]:at[0]] = [";; remote-install-test-zone.sh --central-biller: the site's biller checks passwords (was auth_file)"]
    done.append("billing_ssc in place of auth_file")
if "zonelink" not in active:
    while m and m[-1] == "":
        m.pop()
    m += ["", ";; remote-install-test-zone.sh --central-biller: the link to the site (My zones)", "zonelink", ""]
    done.append("zonelink in modules.conf")
# global.conf: set keys in [Billing] and [ZoneLink] (other keys there kept)
g = read("conf/global.conf").split("\n")
def set_keys(section, want, only_missing=()):
    global g
    start = end = None
    sec = None
    for i, line in enumerate(g):
        mm = re.match(r"^\s*\[\s*([^\]]*?)\s*\]", line)
        if mm:
            if sec == section and end is None:
                end = i
            sec = mm.group(1).strip().lower()
            if sec == section and start is None:
                start = i
    if start is not None and end is None:
        end = len(g)
    if start is None:
        while g and g[-1] == "":
            g.pop()
        g += ["", "[ZoneLink]" if section == "zonelink" else f"[{section.title()}]", ";; remote-install-test-zone.sh --central-biller", ""]
        start, end = len(g) - 3, len(g) - 1
    changed = []
    for key, value in want:
        hit = None
        for i in range(start + 1, end):
            t = g[i].strip()
            if t and t[0] not in ";#" and "=" in t and t.split("=", 1)[0].strip().lower() == key.lower():
                hit = i
                break
        line = f"{key} = {value}"
        if hit is None:
            at = end
            while at > start + 1 and g[at - 1].strip() == "":
                at -= 1
            g[at:at] = [line]
            end += 1
            changed.append(key)
        elif g[hit].strip() != line and key not in only_missing:
            g[hit] = line
            changed.append(key)
    return changed
c = set_keys("billing", [("IP", "127.0.0.1"), ("Port", port), ("Password", pw), ("ServerName", name)])
if c:
    done.append("[Billing] " + ", ".join(c))
# Scopes only when it is missing: the owned-arenas step (owned_conf) widens it, and that is kept
c = set_keys("zonelink", [("Site", site), ("Scopes", "read")], only_missing=("Scopes",))
if c:
    done.append("[ZoneLink] " + ", ".join(c))
# the groups (oss-server docs/zone-link.md): sysop may link the zone, link any arena and unlink a player; every
# player may bind their own name with ?link. Only missing lines are added.
groups = []
for rel, caps, why in (("conf/groupdef.dir/sysop", ("zonelink_link", "zonelink_zone", "cmd_unlink"), "link the zone and its arenas to the site, and unlink a player"),
                       ("conf/groupdef.dir/default", ("cmd_link",), "?link <code>: a player binds their name to their site account")):
    text = read(rel, need=False)
    lines = [] if text is None else text.rstrip("\n").split("\n")
    add = [cap for cap in caps if not any(l.strip() == cap for l in lines)]
    if add:
        lines += [f"; {why} (remote-install-test-zone.sh --central-biller)"] + add
        done.append(f"{', '.join(add)} in {rel}")
        groups.append((rel, lines))
write("conf/modules.conf", "\n".join(m))
if g and g[-1] != "":
    g.append("")
write("conf/global.conf", "\n".join(g))
for rel, lines in groups:
    write(rel, "\n".join(lines) + "\n")
print("central biller: " + ("; ".join(done) if done else "already on (nothing changed)"))
PY
}
# owned_conf <zone dir> <out dir>: owned arenas and site features on a linked zone (oss-server docs/arenaown.md and
# docs/zone-link.md), by the maintainer's policy of 2026-12-09. Writes each zone file it changes (or creates), at its
# path relative to the zone, into <out dir>, and says what it did. Only what is missing is added: a key the zone
# already sets keeps its value (Scopes gains the scopes it lacks, keeping the rest). Exit 3: refused; the reason is
# on stderr.
owned_conf() {
  local fm=0 lm=0
  bundled_features && fm=1
  bundled_has lua && lm=1
  python3 - "$1" "$2" "$STAGE/zone" "$SITE_ORIGIN" "$fm" "$lm" <<'PY'
import os, re, shutil, sys
src, out, bundled, origin, features_module, lua_module = sys.argv[1:7]
def refuse(msg):
    print(msg, file=sys.stderr); sys.exit(3)
files, done = {}, []
def load(rel, need=True):
    if rel not in files:
        path = os.path.join(src, rel)
        if not os.path.isfile(path):
            if need:
                refuse(f"the zone has no {rel}")
            files[rel] = None
        else:
            with open(path, encoding="latin-1", newline="") as f:
                files[rel] = f.read().split("\n")
    return files[rel]
changed = set()
def active(lines):
    return [l.strip() for l in lines if l.strip() and l.strip()[0] not in ";#"]
# modules.conf: arenaown right after zonelink (the link it serves); a zone that is not linked is refused
m = load("conf/modules.conf")
if "zonelink" not in active(m):
    refuse("owned arenas: conf/modules.conf has no zonelink (the zone is not linked to the site)")
if "arenaown" not in active(m):
    at = max(i for i, l in enumerate(m) if l.strip() == "zonelink")
    m[at + 1:at + 1] = [";; remote-install-test-zone.sh: owned arenas, asked for on the site (docs/arenaown.md)", "arenaown"]
    changed.add("conf/modules.conf")
    done.append("arenaown in modules.conf")
# modules.conf: features (the features store, which installs the site's features; without it every install fails
# with "the features module is not loaded") and lua (which runs the installed features' modules in their arenas),
# features before lua. A zone's own lines stay where they are: a missing features goes just before its lua, a
# missing lua just after its features, and both, when it has neither, after arenaown. lua needs no [Lua] settings:
# its defaults (Directory = lua, StoreDirectory = data/lua) are where the features store installs modules, and it
# makes lua/ on the first install. Nothing is copied from oss-server's examples/lua (as --init-zone would): those
# folders would take the official bundles' module names (module_taken).
FEAT_NOTE = ";; remote-install-test-zone.sh: the features store, for features from the site (docs/zone-link.md)"
LUA_NOTE = ";; remote-install-test-zone.sh: Lua modules, for the installed features' game modes (docs/lua.md)"
act = active(m)
need_f, need_l = "features" not in act, "lua" not in act
if need_f and features_module != "1":
    refuse("owned arenas: this oss-server has no features module (bin/oss-server), which installs the site's features; deploy a newer one")
if need_l and lua_module != "1":
    refuse("owned arenas: this oss-server has no lua module (zone/conf/modules.conf), which runs the installed features' modules; deploy a newer one")
first = lambda name: next(i for i, l in enumerate(m) if l.strip() == name)
if need_f and not need_l:
    at = first("lua")
    m[at:at] = [FEAT_NOTE, "features"]
elif need_l and not need_f:
    at = first("features") + 1
    m[at:at] = [LUA_NOTE, "lua"]
elif need_f and need_l:
    at = max(i for i, l in enumerate(m) if l.strip() == "arenaown") + 1
    m[at:at] = [FEAT_NOTE, "features", LUA_NOTE, "lua"]
if need_f or need_l:
    changed.add("conf/modules.conf")
    done.append(" and ".join(x for x, n in (("features", need_f), ("lua", need_l)) if n) + " in modules.conf")
# global.conf
g = load("conf/global.conf")
def header(line):
    mm = re.match(r"^\s*\[\s*([^\]]*?)\s*\]", line)
    return mm.group(1).strip().lower() if mm else None
def section(name, title):
    """(start, end) of the last [name] section, made at the end if there is none."""
    start = end = None
    for i, l in enumerate(g):
        h = header(l)
        if h is not None:
            if start is not None and end is None:
                end = i
            if h == name:
                start, end = i, None
    if start is None:
        while g and g[-1].strip() == "":
            g.pop()
        g.extend(["", f"[{title}]", ";; remote-install-test-zone.sh: owned arenas and site features (docs/arenaown.md)", ""])
        return len(g) - 3, len(g) - 1
    return start, len(g) if end is None else end
def find(start, end, key):
    for i in range(start + 1, end):
        t = g[i].strip()
        if t and t[0] not in ";#" and "=" in t and t.split("=", 1)[0].strip().lower() == key.lower():
            return i
    return None
def put(name, title, want):
    added = []
    for key, value in want:
        start, end = section(name, title)
        if find(start, end, key) is None:
            at = end
            while at > start + 1 and g[at - 1].strip() == "":
                at -= 1
            g[at:at] = [f"{key} = {value}"]
            added.append(key)
    if added:
        changed.add("conf/global.conf")
        done.append(f"[{title}] " + ", ".join(added))
# [ZoneLink] Scopes: read, features and arenas, keeping any other scope the zone gives
start, end = section("zonelink", "ZoneLink")
i = find(start, end, "Scopes")
want = ["read", "features", "arenas"]
if i is None:
    put("zonelink", "ZoneLink", [("Scopes", ", ".join(want))])
else:
    have = [x.strip() for x in g[i].split("=", 1)[1].split(",") if x.strip()]
    lack = [x for x in want if x not in have]
    if lack:
        g[i] = "Scopes = " + ", ".join(have + lack)
        changed.add("conf/global.conf")
        done.append("[ZoneLink] Scopes + " + ", ".join(lack))
# [Arenas]: the policy, and owner writes
ships = ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"]
prizes = ["QuickCharge", "Energy", "Rotation", "Stealth", "Cloak", "XRadar", "Warp", "Gun", "Bomb", "BouncingBullets",
          "Thruster", "TopSpeed", "Recharge", "Glue", "MultiFire", "Proximity", "AllWeapons", "Shields", "Shrapnel",
          "AntiWarp", "Repel", "Burst", "Decoy", "Thor", "MultiPrize", "Brick", "Rocket", "Portal"]
settings = [f"{s}:{k} int {lo} {hi}" for s in ships for k, lo, hi in (
    ("InitialSpeed", 0, 6000), ("MaximumSpeed", 0, 8000), ("InitialEnergy", 100, 5000),
    ("MaximumEnergy", 100, 5000), ("InitialBounty", 0, 1000))]
settings += [f"PrizeWeight:{p} int 0 1000" for p in prizes]
settings += ["Door:DoorMode int -2 255"]
# each team's spawn spot and spread (Team0 to Team3), which the site's Settings editor places on the arena's map
spawns = [f"Spawn:Team{t}-{k} int 0 {hi}" for t in range(4) for k, hi in (("X", 1023), ("Y", 1023), ("Radius", 50))]
settings += spawns
put("arenas", "Arenas", [("Mode", "auto"), ("PerPlayer", "1"), ("PerDay", "5"), ("Templates", "default"),
                         ("ArchiveAfterDays", "30"), ("OwnerWrites", "settings, map, files, pack, bots"),
                         ("OwnerSettings", ", ".join(settings)), ("Sources", origin),
                         # zone-link 0.16.0 arena controls (oss-server#246); an older oss-server ignores the key
                         ("OwnerControls", "privacy, restart, messages")])
# an OwnerSettings line the zone already has gains the spawn entries it lacks (by Section:Key); the rest is kept
start, end = section("arenas", "Arenas")
i = find(start, end, "OwnerSettings")
have = [x.strip() for x in g[i].split("=", 1)[1].split(",") if x.strip()]
names = {x.split()[0].lower() for x in have}
lack = [x for x in spawns if x.split()[0].lower() not in names]
if lack:
    g[i] = "OwnerSettings = " + ", ".join(have + lack)
    if len(g[i]) + 1 >= 4096:
        refuse("owned arenas: [Arenas] OwnerSettings would be longer than the zone's 4096-byte line with the team spawns; shorten it by hand first")
    changed.add("conf/global.conf")
    done.append("[Arenas] OwnerSettings + team spawns")
# [Features]: owners may install the catalogue's features in their arena; the Foundation key (also the default)
owner_list = ["foundation.ctf", "foundation.hold-base", "foundation.escort", "foundation.time-trial",
              "foundation.duel", "foundation.base-duel"]
put("features", "Features", [("OwnerMay", "listed"),
                             ("OwnerList", ", ".join(owner_list)),
                             ("Keys", "acdb59af9c06a1dff83ebb60cc0e84ea889315a8454078b15c985de3b0d80aad")])
# an OwnerList the zone already has gains the features added since (Time Trial, website#132; Duel and Base duel,
# #115) that it lacks; the rest of the zone's list is kept as it is
start, end = section("features", "Features")
i = find(start, end, "OwnerList")
have = [x.strip() for x in g[i].split("=", 1)[1].split(",") if x.strip()]
lack = [x for x in ["foundation.time-trial", "foundation.duel", "foundation.base-duel"] if x.lower() not in {h.lower() for h in have}]
if lack:
    g[i] = "OwnerList = " + ", ".join(have + lack)
    changed.add("conf/global.conf")
    done.append("[Features] OwnerList + " + ", ".join(lack))
# groups: sysop decides on owned arenas and manages features; the owner's group, from the kit if the zone lacks it
gd = load("conf/groupdef.conf", need=False)
if gd is None:
    refuse("owned arenas: the zone has no conf/groupdef.conf")
if not any(header(l) == "arenaowner" for l in gd):
    # the group as oss-server's zone/conf/groupdef.conf has it: its header and lines, and the comment just above it
    kit = os.path.join(bundled, "conf/groupdef.conf")
    kl = []
    if os.path.isfile(kit):
        with open(kit, encoding="latin-1", newline="") as f:
            kl = f.read().replace("\r\n", "\n").split("\n")
    at = next((i for i, l in enumerate(kl) if header(l) == "arenaowner"), None)
    if at is None:
        refuse("owned arenas: conf/groupdef.conf has no [arenaowner] group, and this oss-server's zone/conf/groupdef.conf has none to copy; add it by hand first")
    first = at
    while first > 0 and kl[first - 1].strip()[:1] in (";", "#") and kl[first - 1].strip():
        first -= 1
    end = next((i for i in range(at + 1, len(kl)) if header(kl[i]) is not None), len(kl))
    block = kl[first:end]
    while block and block[-1].strip() == "":
        block.pop()
    lines = list(gd)
    while lines and lines[-1].strip() == "":
        lines.pop()
    nl = "\r" if gd and gd[0].endswith("\r") else ""
    files["conf/groupdef.conf"] = lines + [nl, f"; remote-install-test-zone.sh: added from oss-server's zone/conf/groupdef.conf{nl}"] + [l + nl for l in block] + [""]
    changed.add("conf/groupdef.conf")
    done.append("[arenaowner] in conf/groupdef.conf from the kit")
def caps(rel, names, why):
    gl = load(rel, need=False)
    lines = [] if gl is None else [l for l in gl]
    while lines and lines[-1].strip() == "":
        lines.pop()
    off = [n for n in names if not any(l.strip() == n for l in lines) and any(re.match(rf"^[;#]+\s*{re.escape(n)}\s*$", l.strip()) for l in lines)]
    add = [n for n in names if not any(l.strip() == n for l in lines) and n not in off]
    if add:
        files[rel] = lines + [f"; {why} (remote-install-test-zone.sh)"] + add + [""]
        changed.add(rel)
        done.append(f"{', '.join(add)} in {rel}")
caps("conf/groupdef.dir/sysop", ["zonelink_arenas", "zonelink_features"], "decide on owned arenas and manage feature bundles from the site")
if load("conf/groupdef.dir/arenaowner", need=False) is None:
    kit = os.path.join(bundled, "conf/groupdef.dir/arenaowner")
    if not os.path.isfile(kit):
        refuse("owned arenas: the zone has no conf/groupdef.dir/arenaowner, and this oss-server's zone has none to copy")
    with open(kit, encoding="latin-1", newline="") as f:
        files["conf/groupdef.dir/arenaowner"] = f.read().split("\n")
    changed.add("conf/groupdef.dir/arenaowner")
    done.append("conf/groupdef.dir/arenaowner from the kit")
caps("conf/groupdef.dir/arenaowner", ["managebots"], "an owner manages bots in their own arena")
for rel in sorted(changed):
    path = os.path.join(out, rel)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    text = "\n".join(files[rel])
    if rel == "conf/global.conf" and not text.endswith("\n"):
        text += "\n"
    with open(path, "w", encoding="latin-1", newline="") as f:
        f.write(text)
# the template owned arenas are made from, from the kit, if the zone has none
tdir = os.path.join(src, "arena-templates/default")
if not os.path.isdir(tdir):
    kit = os.path.join(bundled, "arena-templates/default")
    if not os.path.isfile(os.path.join(kit, "arena.conf")):
        refuse("owned arenas: the zone has no arena-templates/default/, and this oss-server's zone has none to copy")
    shutil.copytree(kit, os.path.join(out, "arena-templates/default"))
    done.append("arena-templates/default/ from the kit")
print("owned arenas: " + ("; ".join(done) if done else "already on (nothing changed)"))
PY
}
# owned_try <tmp dir>: owned_conf on a copy of the zone's files, after --central-biller's edit when that is on (so a
# zone being linked now is checked as it will be); prints what it would do. Exit 3: refused.
owned_try() {
  local f
  for f in conf/global.conf conf/modules.conf conf/groupdef.conf conf/groupdef.dir/sysop conf/groupdef.dir/default conf/groupdef.dir/arenaowner; do
    if [ -f "$VARLIB/zone/$f" ]; then mkdir -p "$(dirname "$1/zone/$f")"; cp -a "$VARLIB/zone/$f" "$1/zone/$f"; fi
  done
  if [ -d "$VARLIB/zone/arena-templates/default" ]; then mkdir -p "$1/zone/arena-templates/default"; fi
  if [ -n "$CB_SITE" ]; then
    CB_PASSWORD=${CB_PASSWORD:-x} biller_conf "$1/zone" "$1/cb" > /dev/null || return
    (cd "$1/cb" && find . -type f) | while IFS= read -r f; do cp "$1/cb/$f" "$1/zone/$f"; done
  fi
  owned_conf "$1/zone" "$1/out"
}

# biller_password: WORMHOLE_BILLER_PASSWORD from $BILLER_ENV on stdout, or refuses (exit 3) with the reason on stderr
biller_password() {
  python3 - "$BILLER_ENV" <<'PY'
import os, stat, sys
path = sys.argv[1]
def refuse(msg):
    print(msg, file=sys.stderr); sys.exit(3)
if not os.path.isfile(path):
    refuse(f"{path} is missing: run foundation-ops scripts/trust-zone-biller.sh for this zone first")
st = os.stat(path)
if st.st_mode & 0o077:
    refuse(f"{path} is readable by others (mode {stat.S_IMODE(st.st_mode):o}); it must be 600")
vals = [l[len("WORMHOLE_BILLER_PASSWORD="):] for l in open(path, encoding="latin-1").read().split("\n") if l.startswith("WORMHOLE_BILLER_PASSWORD=")]
pw = vals[-1] if vals else ""
if not pw:
    refuse(f"{path} has no WORMHOLE_BILLER_PASSWORD: run foundation-ops scripts/trust-zone-biller.sh for this zone first")
if pw != pw.strip() or len(pw.encode("latin-1", "replace")) > 31 or "\0" in pw or "\r" in pw:
    refuse(f"WORMHOLE_BILLER_PASSWORD in {path} does not fit the biller protocol (1-31 bytes, no spaces at either end)")
sys.stdout.write(pw)
PY
}
# staff_names <staff.conf>: the player names it gives a group, one per line ([GroupPasswords] is not names)
staff_names() {
  [ -f "$1" ] || return 0
  awk '/^[ \t]*\[/ { s = $0; gsub(/^[ \t]*\[[ \t]*|[ \t]*\].*$/, "", s); sec = tolower(s); next }
    /^[ \t]*[;#]/ || !/=/ || sec == "grouppasswords" { next }
    { k = $0; sub(/[ \t]*=.*$/, "", k); sub(/^[ \t]+/, "", k); if (k != "") print k }' "$1" | sort -u
}
# site_names <name>...: asks the site service, as its user with its settings, which pilot names are taken
# ("taken <name>" / "free <name>" per line). SITE_NAMES_CMD replaces it in tests.
site_names() {
  if [ -n "${SITE_NAMES_CMD:-}" ]; then bash -c "$SITE_NAMES_CMD"' "$@"' _ "$@"; return; fi
  runuser -u "$SITE_UNIT" -- bash -c 'set -a; . "$1"; set +a; shift; exec "$0" names "$@"' "$SITE_DIR/site-service" "$SITE_ENV" "$@"
}

# ---- what it installs (also printed by --print-config, and so by the deploy's --dry-run) --
# signup_site: the Foundation site's host when the zone's logins are its central biller (--central-biller, or a zone
# already on billing_ssc, whose [ZoneLink] Site names it); nothing otherwise
signup_site() {
  if [ -n "$CB_SITE" ]; then echo "$CB_SITE"
  elif grep -qx 'billing_ssc' "$VARLIB/zone/conf/modules.conf" 2>/dev/null; then
    sed -n 's#^Site = wss://\([^/]*\)/.*#\1#p' "$VARLIB/zone/conf/global.conf" 2>/dev/null | head -1
  fi
}
# caddy_block: the kit's Caddyfile for --host, between the markers; / goes to /play/. On the central biller the old
# sign-up paths (the Dare zone's /account/signup, and /sign-up/) go to the site's sign-up, which comes back to /play/.
caddy_block() {
  local site; site=$(signup_site)
  echo "$BEGIN"
  awk -v host="$HOST" -v www="$WWW/play" -v site="$site" '
    /^[ \t]*#/ || /^[ \t]*$/ { next }
    { gsub(/test\.example\.org/, host); gsub(/\/var\/www\/oss-test-zone\/play/, www) }
    !opened && $1 == host && $2 == "{" {
      print; print "\tredir / /play/ 302"; opened = 1
      if (site != "") {
        print "\t@signup path /account/signup /account/signup/ /sign-up /sign-up/*"
        print "\tredir @signup https://" site "/sign-up/?return=https://" host "/play/ 302"
      }
      next
    }
    { print }' "$KIT/Caddyfile"
  echo "$END"
}
# gateway_unit <cert path>: the kit's unit with the certificate and the page's origin filled in
gateway_unit() {
  local crt=$1
  awk -v crt="$crt" -v key="${crt%.crt}.key" -v origin="https://$HOST" -v opt="$OPT" '
    /^LoadCredential=cert\.pem:/ { print "LoadCredential=cert.pem:" crt; next }
    /^LoadCredential=key\.pem:/ { print "LoadCredential=key.pem:" key; next }
    /^Environment=GATEWAY_ORIGIN=/ { print "Environment=GATEWAY_ORIGIN=" origin; next }
    { gsub(/\/opt\/oss-test-zone/, opt); print }' "$KIT/gateway/oss-test-zone-gateway.service"
}
zone_unit() { sed -e "s#/opt/oss-test-zone#$OPT#g" -e "s#/var/lib/oss-test-zone#$VARLIB#g" "$KIT/oss-test-zone.service"; }
# The zone's webstatus (oss-server; arenas, players and chat for the page): on when the kit's Caddyfile serves
# /play/api/ (an older oss-server has no such module, and loading an unknown one would be wrong), at the
# address that route proxies to.
WEB_LISTEN=127.0.0.1:5480
WEBSTATUS=0; grep -q 'handle_path /play/api/\*' "$KIT/Caddyfile" && WEBSTATUS=1
# webstatus_conf <zone conf dir> <out dir>: writes global.conf and modules.conf with webstatus on into <out dir>
# (each line kept as it was; only what is missing is added) and says what it added. Exit 3: refused (a Listen that
# is not $WEB_LISTEN, or no modules.conf); the reason is on stderr.
webstatus_conf() {
  python3 - "$1" "$2" "$WEB_LISTEN" <<'PY'
import ipaddress, os, re, sys
src, out, want = sys.argv[1], sys.argv[2], sys.argv[3]
def refuse(msg):
    print(msg, file=sys.stderr); sys.exit(3)
def read(name):
    path = os.path.join(src, name)
    if not os.path.isfile(path):
        refuse(f"the zone has no conf/{name}")
    with open(path, encoding="latin-1", newline="") as f:
        return f.read()
g = read("global.conf").split("\n")
start = end = None
sec = None
found = {}
for i, line in enumerate(g):
    t = line.strip()
    m = re.match(r"^\[\s*([^\]]*?)\s*\]", t)
    if m:
        if sec == "webstatus" and end is None:
            end = i
        sec = m.group(1).strip().lower()
        if sec == "webstatus" and start is None:
            start = i
        continue
    if sec == "webstatus" and start is not None and end is None and t and t[0] not in ";#":
        k, _, v = t.partition("=")
        found.setdefault(k.strip().lower(), v.strip())
if start is not None and end is None:
    end = len(g)
listen = found.get("listen")
if listen is not None:
    host = listen.rsplit(":", 1)[0].strip("[]")
    try:
        loopback = ipaddress.ip_address(host).is_loopback
    except ValueError:
        loopback = False
    if not loopback:
        refuse(f"the zone's [WebStatus] Listen is {listen}, not a loopback address: webstatus must only listen on loopback (Caddy serves it). Fix conf/global.conf by hand first")
    if listen != want:
        refuse(f"the zone's [WebStatus] Listen is {listen}, but the kit's Caddy route goes to {want}. Set it to {want} by hand first")
add = []
if listen is None:
    add.append(f"Listen = {want}")
if "chatbridge" not in found:
    add.append("ChatBridge = 1")
if add:
    if start is None:
        while g and g[-1] == "":
            g.pop()
        g += ["", "[ WebStatus ]", ";; remote-install-test-zone.sh: the page's arenas, players and chat (/play/api/)"] + add + [""]
    else:
        at = end
        while at > start + 1 and g[at - 1].strip() == "":
            at -= 1
        g[at:at] = add
m = read("modules.conf")
lines = m.split("\n")
mod_added = not any(l.strip() == "webstatus" for l in lines)
if mod_added:
    m = m.rstrip("\n") + "\n\n;; remote-install-test-zone.sh: the page's arenas, players and chat (/play/api/)\nwebstatus\n"
os.makedirs(out, exist_ok=True)
with open(os.path.join(out, "global.conf"), "w", encoding="latin-1", newline="") as f:
    f.write("\n".join(g))
with open(os.path.join(out, "modules.conf"), "w", encoding="latin-1", newline="") as f:
    f.write(m)
done = [f"[WebStatus] {a}" for a in add] + (["webstatus in modules.conf"] if mod_added else [])
print("webstatus: " + ("added " + ", ".join(done) if done else "already on (nothing changed)"))
PY
}
# The Voice Menu (oss-server's `voice` module, voice-menu 0.2): on when the staged packs hold foundation.voice-menu.
# The module reads each player's phrase table (assets/voice/phrases.txt) from the pack zip they hold, so nothing
# else is placed; [VoiceMenu] Packs left unset serves foundation.voice-menu (the module's default).
VOICE_PACK=foundation.voice-menu
VOICE=0
for zip in "$STAGE/packs/"*.zip; do
  [ -f "$zip" ] || continue
  if unzip -p "$zip" manifest.toml 2>/dev/null | grep -qx "pack_id = \"$VOICE_PACK\""; then VOICE=1; fi
done
# voice_conf <zone conf dir> <out dir>: writes global.conf and modules.conf with the voice module on for
# $VOICE_PACK into <out dir> (each line kept as it was; only what is missing is added: `voice` in modules.conf,
# and $VOICE_PACK in a [VoiceMenu] Packs the zone set without it) and says what it added. Exit 3: refused (no
# modules.conf or global.conf); the reason is on stderr.
voice_conf() {
  python3 - "$1" "$2" "$VOICE_PACK" <<'PY'
import os, re, sys
src, out, pack = sys.argv[1], sys.argv[2], sys.argv[3]
def refuse(msg):
    print(msg, file=sys.stderr); sys.exit(3)
def read(name):
    path = os.path.join(src, name)
    if not os.path.isfile(path):
        refuse(f"the zone has no conf/{name}")
    with open(path, encoding="latin-1", newline="") as f:
        return f.read()
g = read("global.conf").split("\n")
sec = None
done = []
for i, line in enumerate(g):
    t = line.strip()
    m = re.match(r"^\[\s*([^\]]*?)\s*\]", t)
    if m:
        sec = m.group(1).strip().lower()
        continue
    if sec == "voicemenu" and t and t[0] not in ";#":
        k, _, v = t.partition("=")
        if k.strip().lower() == "packs" and pack not in v.split():
            g[i] = f"Packs = {(v.strip() + ' ' + pack).strip()}"
            done.append(f"{pack} in [VoiceMenu] Packs")
m = read("modules.conf")
if not any(l.strip() == "voice" for l in m.split("\n")):
    m = m.rstrip("\n") + "\n\n;; remote-install-test-zone.sh: the Voice Menu pack's server side ([VoiceMenu] in global.conf)\nvoice\n"
    done.append("voice in modules.conf")
os.makedirs(out, exist_ok=True)
with open(os.path.join(out, "global.conf"), "w", encoding="latin-1", newline="") as f:
    f.write("\n".join(g))
with open(os.path.join(out, "modules.conf"), "w", encoding="latin-1", newline="") as f:
    f.write(m)
print("voice: " + ("added " + ", ".join(done) if done else "already on (nothing changed)"))
PY
}
# The zone directory (oss-server's `directory` module): --directory on lists the zone, off unlists it; see the header.
# The directories the Dare site's zone list reads (src/Dare.Arenas/ZoneList.cs), on the zones' registration port.
DIRECTORY_SERVERS="sscentral.trenchwars.org sscentral.sscuservers.net directory.poid.be subspace.gamespec.org"
DIRECTORY_DESCRIPTION="An open zone running SubSpace Foundation Server. Play in a browser at https://$HOST/play/"
# directory_conf <zone conf dir> <out dir> <on|off>: writes global.conf and modules.conf with the zone listed (on) or
# unlisted (off) into <out dir> (each other line kept as it was) and says what it changed. Exit 3: refused (no
# modules.conf or global.conf, a name or description too long for the directories); the reason is on stderr.
directory_conf() {
  python3 - "$1" "$2" "$3" "$NAME" "$DIRECTORY_DESCRIPTION" "$DIRECTORY_SERVERS" <<'PY'
import os, re, sys
src, out, mode, name, desc, servers = sys.argv[1:7]
servers = servers.split()
# oss-server's bundled [Directory] placeholders, replaced; any other value is the zone's own and kept
BUNDLED = {"name": "Open SubSpace test zone",
           "description": "An oss-server zone running its bundled default configuration."}
def refuse(msg):
    print(msg, file=sys.stderr); sys.exit(3)
def read(name_):
    path = os.path.join(src, name_)
    if not os.path.isfile(path):
        refuse(f"the zone has no conf/{name_}")
    with open(path, encoding="latin-1", newline="") as f:
        return f.read()
# the directories keep 32 bytes of the name (with its NUL) and 386 of the description
if not 0 < len(name.encode("latin-1", "replace")) <= 31:
    refuse(f"--name '{name}' does not fit a directory listing (1-31 bytes)")
if len(desc.encode("latin-1", "replace")) > 385:
    refuse("the zone's description does not fit a directory listing (at most 385 bytes)")
g = read("global.conf").split("\n")
m = read("modules.conf").split("\n")
done = []
MOD = re.compile(r"^\s*directory\s*$")
OFF = re.compile(r"^\s*;+\s*directory\s*(;.*)?$")
TAG = ";; remote-install-test-zone.sh --directory"
if mode == "on":
    if not any(MOD.match(l) for l in m):
        at = next((i for i, l in enumerate(m) if OFF.match(l)), None)
        if at is not None:
            m[at] = "directory"
        else:
            while m and m[-1] == "":
                m.pop()
            m += ["", f"{TAG} on: the zone on the public zone lists ([Directory] in global.conf)", "directory", ""]
        done.append("directory in modules.conf")
    start = end = None
    sec = None
    found = {}
    for i, line in enumerate(g):
        t = line.strip()
        mm = re.match(r"^\[\s*([^\]]*?)\s*\]", t)
        if mm:
            if sec == "directory" and end is None:
                end = i
            sec = mm.group(1).strip().lower()
            if sec == "directory" and start is None:
                start = i
            continue
        if sec == "directory" and start is not None and end is None and t and t[0] not in ";#":
            k, _, v = t.partition("=")
            found.setdefault(k.strip().lower(), (i, v.strip()))
    if start is not None and end is None:
        end = len(g)
    want = {"name": name, "description": desc}
    add = []
    for key, value in want.items():
        have = found.get(key)
        if have is None:
            add.append(f"{key.title()} = {value}")
            done.append(f"[Directory] {key.title()}")
        elif have[1] == BUNDLED[key] and value != have[1]:
            g[have[0]] = f"{key.title()} = {value}"
            done.append(f"[Directory] {key.title()} (was oss-server's placeholder)")
    if not any(re.fullmatch(r"server[1-9]", k) for k in found):
        add += [f"Server{n} = {h}" for n, h in enumerate(servers, 1)]
        done.append("[Directory] Server1-%d" % len(servers))
    if add:
        if start is None:
            while g and g[-1] == "":
                g.pop()
            g += ["", "[ Directory ]", f"{TAG} on: the public zone lists"] + add + [""]
        else:
            at = end
            while at > start + 1 and g[at - 1].strip() == "":
                at -= 1
            g[at:at] = [f"{TAG} on: the public zone lists"] + add
elif mode == "off":
    for i, l in enumerate(m):
        if MOD.match(l):
            m[i] = f"; directory  {TAG} off: not on the zone lists"
            done.append("directory commented out in modules.conf")
else:
    refuse(f"--directory {mode}: on or off")
os.makedirs(out, exist_ok=True)
with open(os.path.join(out, "global.conf"), "w", encoding="latin-1", newline="") as f:
    f.write("\n".join(g))
with open(os.path.join(out, "modules.conf"), "w", encoding="latin-1", newline="") as f:
    f.write("\n".join(m))
what = "listed" if mode == "on" else "unlisted"
print(f"directory ({what}): " + (", ".join(done) if done else "already so (nothing changed)"))
PY
}
# The shop, the hill and the bots (oss-server's items, hill and bots modules): see 2. in the header. FEATURES says
# which; FEATURE_ERR why one that is asked for (its pack is staged) can't be (refused, except by --print-config).
HILL_PACK=foundation.hill BOTS_PACK=foundation.bots CMDLIST_PACK=example.zone-commands
SKINS_PACK=example.skins NAMEFX_PACK=foundation.name-fx SHOP_PACK=example.shop
staged_pack() {
  local zip
  for zip in "$STAGE/packs/"*.zip; do
    [ -f "$zip" ] || continue
    if unzip -p "$zip" manifest.toml 2>/dev/null | grep -qx "pack_id = \"$1\""; then return 0; fi
  done
  return 1
}
bundled_has() { [ -f "$STAGE/zone/conf/modules.conf" ] && grep -qx "$1" "$STAGE/zone/conf/modules.conf"; }
# bundled_knows <module>: the bundled modules.conf has it, on or commented out (oss-server ships grants, skins and
# nameeffects commented out)
bundled_knows() { [ -f "$STAGE/zone/conf/modules.conf" ] && grep -qxE "(;[[:space:]]*)?$1" "$STAGE/zone/conf/modules.conf"; }
# bundled_features: this oss-server has the features module. It is always built in but not in the bundled
# modules.conf, so the binary is asked: the module's own capability name, features_unblock, is in no other.
bundled_features() { [ -f "$STAGE/bin/oss-server" ] && grep -qa 'features_unblock' "$STAGE/bin/oss-server"; }
FEATURES=() FEATURE_ERR=""
if bundled_has items && [ -f "$STAGE/zone/conf/items.conf" ]; then FEATURES+=(items); fi
if staged_pack "$HILL_PACK"; then
  if bundled_has hill; then FEATURES+=(hill); else FEATURE_ERR="$HILL_PACK is staged, but this oss-server has no hill module"; fi
fi
if staged_pack "$BOTS_PACK"; then
  if bundled_has bots; then FEATURES+=(bots); else FEATURE_ERR="$BOTS_PACK is staged, but this oss-server has no bots module"; fi
fi
if staged_pack "$CMDLIST_PACK"; then
  if bundled_has cmdlist; then FEATURES+=(cmdlist); else FEATURE_ERR="$CMDLIST_PACK is staged, but this oss-server has no cmdlist module"; fi
fi
if staged_pack "$SKINS_PACK"; then
  if bundled_knows skins && bundled_knows grants && bundled_knows shipvisual; then FEATURES+=(skins)
  else FEATURE_ERR="$SKINS_PACK is staged, but this oss-server has no skins module (with grants and shipvisual)"; fi
fi
if staged_pack "$NAMEFX_PACK"; then
  if bundled_knows nameeffects && bundled_knows grants; then FEATURES+=(nameeffects)
  else FEATURE_ERR="$NAMEFX_PACK is staged, but this oss-server has no nameeffects module (with grants)"; fi
fi
# owned arenas and site features (owned_conf): on a zone linked to the site (--central-biller, or zonelink already in
# its modules.conf), when this oss-server has the arenaown module. Files go to the site the zone links to.
OWNED=0 OWNED_NOTE="" OWNED_SITE=""
if [ -n "$CB_SITE" ]; then OWNED_SITE=$CB_SITE
elif grep -qx 'zonelink' "$VARLIB/zone/conf/modules.conf" 2>/dev/null; then
  OWNED_SITE=$(sed -n 's#^[[:space:]]*Site[[:space:]]*=[[:space:]]*wss://\([^/]*\)/.*#\1#p' "$VARLIB/zone/conf/global.conf" 2>/dev/null | head -1)
fi
if [ -n "$OWNED_SITE" ]; then
  if bundled_knows arenaown; then OWNED=1
  else OWNED_NOTE="this oss-server has no arenaown module (zone/conf/modules.conf): owned arenas are left off"; fi
fi
SITE_ORIGIN="https://$OWNED_SITE"
has_feature() { case " ${FEATURES[*]:-} " in *" $1 "*) return 0 ;; esac; return 1; }
if has_feature items && bundled_has rewards; then FEATURES+=(rewards); fi
if staged_pack "$SHOP_PACK" && ! { has_feature items && has_feature rewards; }; then
  FEATURE_ERR="$SHOP_PACK is staged, but this oss-server has no items and rewards modules (zone/conf/modules.conf)"
fi
# the zone files the step reads (relative to the zone), besides conf/global.conf and conf/modules.conf
FEATURE_FILES=(conf/items.conf "arenas/(public)/arena.conf" "arenas/(default)/arena.conf" arenas/scf/arena.conf conf/groupdef.dir/smod conf/groupdef.dir/sysop conf/groupdef.dir/default conf/groupdef.dir/mod)
# the owned-arenas step's files that the steps above don't list (owned_conf; it may add the owner's group and the template)
if [ "$OWNED" = 1 ]; then
  FEATURE_FILES+=(conf/groupdef.conf conf/groupdef.dir/arenaowner)
  if [ -d "$STAGE/zone/arena-templates/default" ]; then
    while IFS= read -r f; do FEATURE_FILES+=("arena-templates/default/${f#./}"); done < <(cd "$STAGE/zone/arena-templates/default" && find . -type f | sort)
  fi
fi
# and every other arena.conf of the zone (items and rewards are attached in each that sets AttachModules itself)
if [ -d "$VARLIB/zone/arenas" ]; then
  while IFS= read -r f; do
    case " ${FEATURE_FILES[*]} " in *" $f "*) ;; *) FEATURE_FILES+=("$f") ;; esac
  done < <(cd "$VARLIB/zone" && find arenas -mindepth 2 -maxdepth 2 -name arena.conf | sort)
fi
# features_conf <zone dir> <out dir>: writes each zone file the step changes (or creates), at its path relative to
# the zone, into <out dir>, and says what it added. Exit 3: refused; the reason is on stderr.
features_conf() {
  python3 - "$1" "$2" "$STAGE/zone" ${FEATURES[@]+"${FEATURES[@]}"} <<'PY'
import os, re, sys
src, out, bundled = sys.argv[1:4]
steps = sys.argv[4:]
def refuse(msg):
    print(msg, file=sys.stderr); sys.exit(3)
files, orig = {}, {}
def load(rel, need=True):
    if rel not in files:
        path = os.path.join(src, rel)
        if not os.path.isfile(path):
            if need:
                refuse(f"the zone has no {rel}")
            files[rel] = orig[rel] = None
        else:
            with open(path, encoding="latin-1", newline="") as f:
                orig[rel] = f.read()
            files[rel] = orig[rel].split("\n")
    return files[rel]
def header(line):
    m = re.match(r"^\[\s*([^\]]*?)\s*\]", line.strip())
    return m.group(1).strip().lower() if m else None
def sections(lines, name):
    res, cur = [], None
    for i, l in enumerate(lines):
        h = header(l)
        if h is not None:
            if cur is not None:
                res.append((cur, i)); cur = None
            if h == name:
                cur = i
    if cur is not None:
        res.append((cur, len(lines)))
    return res
def key(lines, a, b, name):
    for i in range(a + 1, b):
        t = lines[i].strip()
        if t and t[0] not in ";#":
            k, _, v = t.partition("=")
            if k.strip().lower() == name:
                return i, v.strip()
    return None, None
def append(lines, block):
    while lines and lines[-1].strip() == "":
        lines.pop()
    lines += [""] + block + [""]
done, kept = [], []
def module(name, why):
    m = load("conf/modules.conf")
    if not any(l.strip() == name for l in m):
        append(m, [f";; remote-install-test-zone.sh: {why}", name])
        done.append(f"{name} in modules.conf")
def include(l):
    return re.match(r"^#include\s+conf/items\.conf\s*$", l.strip()) is not None
def caps(rel, names, why):
    g = load(rel)
    # a line commented out (`; cmd_give`) is the zone's choice to leave that capability off: it is not added again
    off = [n for n in names if not any(l.strip() == n for l in g) and any(re.match(rf"^[;#]+\s*{re.escape(n)}\s*$", l.strip()) for l in g)]
    missing = [n for n in names if not any(l.strip() == n for l in g) and n not in off]
    if missing:
        append(g, [f"; {why} (remote-install-test-zone.sh)"] + missing)
        done.append(f"{' '.join(missing)} in {rel}")
    elif len(off) < len(names):
        kept.append(f"{' '.join(n for n in names if n not in off)} in {rel}")
    if off:
        kept.append(f"{' '.join(off)} commented out in {rel} (left off)")
ITEM_CAPS = ["cmd_buy", "cmd_sell", "cmd_shop", "cmd_money", "cmd_iteminfo", "cmd_shipitems", "cmd_use"]
def own_attach(rel):
    """The arena.conf's own AttachModules line (index, value), in its last [Modules] that sets one, or None."""
    a = load(rel)
    for s0, e0 in reversed(sections(a, "modules")):
        i, v = key(a, s0, e0, "attachmodules")
        if i is not None:
            return i, v
    return None
def includes_default(rel):
    return any(re.match(r'^#include\s+"?arenas/\(default\)/arena\.conf"?\s*$', l.strip()) for l in load(rel))
def serving_arenas():
    """Every arena.conf whose AttachModules the zone's arenas use: (default), which the others include; (public)
    if the zone has one; and every other arena.conf that sets AttachModules itself, or includes no (default)."""
    out = ["arenas/(default)/arena.conf"]
    adir = os.path.join(src, "arenas")
    for name in sorted(os.listdir(adir)) if os.path.isdir(adir) else []:
        rel = f"arenas/{name}/arena.conf"
        if name != "(default)" and os.path.isfile(os.path.join(src, rel)) and (own_attach(rel) or not includes_default(rel)):
            out.append(rel)
    return out
def reward_arenas():
    """The arena.confs [Rewards] goes in: (default); (public) if the zone has one; every other that includes no (default)."""
    out = ["arenas/(default)/arena.conf"]
    adir = os.path.join(src, "arenas")
    for name in sorted(os.listdir(adir)) if os.path.isdir(adir) else []:
        rel = f"arenas/{name}/arena.conf"
        if name != "(default)" and os.path.isfile(os.path.join(src, rel)) and (name == "(public)" or not includes_default(rel)):
            out.append(rel)
    return out
# the arena the buy refusal has always covered: (public) if the zone has one, else (default)
PRIMARY = "arenas/(public)/arena.conf" if os.path.isfile(os.path.join(src, "arenas/(public)/arena.conf")) else "arenas/(default)/arena.conf"
def attach(rel, mod, why):
    a = load(rel)
    own = own_attach(rel)
    if own is not None:
        i, v = own
        mods = (v or "").split()
        if mod == "items" and "buy" in mods:
            if rel == PRIMARY:
                refuse(f"{rel} attaches buy, which also answers ?buy: take it out of AttachModules there first")
            # another arena of the zone's own that runs buy (points for prizes) keeps it, without the shop
            kept.append(f"no items in {rel}, which attaches buy (both answer ?buy)")
            return
        if mod in mods:
            kept.append(f"{mod} attached in {rel}")
            return
        a[i] = f"AttachModules = {(v + ' ' + mod).strip()}"
    else:
        secs = sections(a, "modules")
        if secs:
            s0, e0 = secs[-1]
            at = e0
            while at > s0 + 1 and a[at - 1].strip() == "":
                at -= 1
            a[at:at] = [f"AttachModules = {mod}"]
        else:
            append(a, ["[ Modules ]", f";; remote-install-test-zone.sh: {why}", f"AttachModules = {mod}"])
    done.append(f"{mod} in {rel} AttachModules")
if "items" in steps:
    module("items", "the shop: money, items per ship hull, ?shop ?buy ?sell ([Items] in global.conf; attached in the public arenas)")
    g = load("conf/global.conf")
    if sections(g, "items") or any(include(l) for l in g):
        kept.append("the zone's own [Items]")
    else:
        append(g, ["[ Items ]", ";; remote-install-test-zone.sh: the items module's sample catalogue (oss-server zone/conf/items.conf)", "#include conf/items.conf"])
        done.append("[Items] with the sample catalogue in global.conf")
    if any(include(l) for l in g) and load("conf/items.conf", need=False) is None:
        with open(os.path.join(bundled, "conf/items.conf"), encoding="latin-1", newline="") as f:
            files["conf/items.conf"] = f.read().split("\n")
        done.append("conf/items.conf (the sample catalogue)")
    for rel in serving_arenas():
        attach(rel, "items", "the shop runs in every arena")
    # the shop's commands answer only a group with their capability (cmdman ignores the rest, silently): a zone
    # prepared before the items module came keeps a groupdef.dir/default without them, so add those the bundled
    # one has (cmd_use too, once the bundled zone has it)
    bdef = os.path.join(bundled, "conf/groupdef.dir/default")
    have = {l.strip() for l in open(bdef, encoding="latin-1")} if os.path.isfile(bdef) else set()
    if any(c in have for c in ITEM_CAPS):
        caps("conf/groupdef.dir/default", [c for c in ITEM_CAPS if c in have], "the items module's shop: ?buy ?sell ?shop ?money ?iteminfo ?shipitems (and ?use)")
if "hill" in steps:
    module("hill", "the hill game mode ([Hill] in arenas/scf/arena.conf; foundation.hill draws it)")
    rel = "arenas/scf/arena.conf"
    a = load(rel)
    mp = None
    for s0, e0 in sections(a, "general"):
        i, v = key(a, s0, e0, "map")
        if v is not None:
            mp = v
    if (mp or "").lower() != "scf.lvl":
        refuse(f"{rel} uses the map {mp or '(none)'}, not scf.lvl, where the hill's spot is: set its [Hill] by hand")
    if sections(a, "hill"):
        kept.append(f"the arena's own [Hill] in {rel}")
    else:
        append(a, ["[ Hill ]", ";; remote-install-test-zone.sh: the ring in the middle of the great hall's pod (oss-server's spot; tiles). Radius 0 turns it off.",
                   "X = 498", "Y = 388", "Radius = 10", "CaptureSecs = 4", "Target = 120", "PauseSecs = 6"])
        done.append(f"[Hill] in {rel}")
if "bots" in steps:
    module("bots", "the Bots pack's server side: staff with managebots add and remove bots, each an oss-bot beside oss-server ([Bots] in global.conf)")
    rel = "conf/groupdef.dir/smod"
    m = load(rel)
    if any(l.strip() == "managebots" for l in m):
        kept.append(f"managebots in {rel}")
    else:
        append(m, ["; add and remove bots with the Bots pack (remote-install-test-zone.sh)", "managebots"])
        done.append(f"managebots in {rel}")
if "cmdlist" in steps:
    module("cmdlist", "command discovery for clients that offer `commands` (example.zone-commands lists them); after extension and cmdman")
def settings(name, block):
    g = load("conf/global.conf")
    secs = sections(g, name.lower())
    own = any(lines_set(g, a, b) for a, b in secs)
    if own:
        kept.append(f"the zone's own [{name}]")
    elif secs:
        a, b = secs[-1]
        at = b
        while at > a + 1 and g[at - 1].strip() == "":
            at -= 1
        g[at:at] = block
        done.append(f"[{name}] settings in global.conf")
    else:
        append(g, [f"[ {name} ]"] + block)
        done.append(f"[{name}] in global.conf")
def lines_set(g, a, b):
    return any(g[i].strip() and g[i].strip()[0] not in ";#" for i in range(a + 1, b))
if "skins" in steps or "nameeffects" in steps:
    module("grants", "things players keep by name, such as ship skins and name effects (?grant, ?revoke, ?grants); after persist")
if "skins" in steps:
    module("shipvisual", "ship visuals, which the skins module hands its skins to (inert in an arena with no [ShipVisual])")
    module("skins", "ship skins players wear ([Skins] in global.conf; example.skins draws them); after persist, grants, extension and shipvisual")
    settings("Skins", [";; remote-install-test-zone.sh: oss-client's example.skins. Everyone may wear Ember and Glacier; staff",
                       ";; (any group but default) Gold too. ?skin to wear one; ?grant skin <name>:<skin> gives one to keep.",
                       "Pack = example.skins", "Skin1 = Warbird, Ember", "Skin2 = Warbird, Glacier", "Skin3 = Warbird, Gold",
                       "Free = 1 2", "Staff = 3"])
    caps("conf/groupdef.dir/default", ["cmd_skin"], "the skins module: list, wear and take off ship skins")
if "nameeffects" in steps:
    module("nameeffects", "name effects players wear ([NameEffects] in global.conf; foundation.name-fx draws them); after persist, grants and extension")
    settings("NameEffects", [";; remote-install-test-zone.sh: foundation.name-fx's six effects. Everyone may wear Flames, Sparkles and",
                             ";; Smoke; staff (any group but default) all six. ?nameeffect to wear one.",
                             "Pack = foundation.name-fx", "Effect1 = Flames", "Effect2 = Sparkles", "Effect3 = Smoke",
                             "Effect4 = Electric", "Effect5 = Frost", "Effect6 = Orbit", "Free = 1 2 3", "Staff = 4 5 6"])
    caps("conf/groupdef.dir/default", ["cmd_nameeffect"], "the nameeffects module: list, wear and take off name effects")
if "skins" in steps or "nameeffects" in steps:
    caps("conf/groupdef.dir/smod", ["cmd_grant", "cmd_revoke", "cmd_grants"], "give and take back ship skins and name effects, and list a player's (the grants module)")
REWARDS = [("KillMoney", "50"), ("KillExp", "5"), ("FlagPickupMoney", "20"), ("FlagWinMoney", "500"), ("FlagWinExp", "50"),
           ("GoalMoney", "100"), ("GoalTeamMoney", "25"), ("OnlineMoney", "10"), ("OnlineInterval", "60")]
if "rewards" in steps:
    module("rewards", "money and experience for kills, flags, goals and time online, into the items wallet ([Rewards] where items is attached); after items")
    for r in serving_arenas():
        attach(r, "rewards", "rewards pays where the shop runs")
    # the module reads the amounts per arena (0 if unset): they go in (default), which the other arenas include, in
    # (public) if the zone has one, and in every arena.conf that includes no (default)
    block = [";; remote-install-test-zone.sh: what playing pays into the items wallet (money, experience). MinPlayers is the",
             ";; module's default; every reward needs that many players in ships."] + [f"{k} = {v}" for k, v in REWARDS]
    for rel in reward_arenas():
        a = load(rel)
        rs = sections(a, "rewards")
        if any(lines_set(a, s0, e0) for s0, e0 in rs):
            kept.append(f"the arena's own [Rewards] in {rel}")
        elif rs:
            s0, e0 = rs[-1]
            at = e0
            while at > s0 + 1 and a[at - 1].strip() == "":
                at -= 1
            a[at:at] = block
            done.append(f"[Rewards] settings in {rel}")
        else:
            append(a, ["[ Rewards ]"] + block)
            done.append(f"[Rewards] in {rel}")
    caps("conf/groupdef.dir/mod", ["cmd_showmoney", "privcmd_showmoney"], "rewards: see a player's money, experience and ledger")
    caps("conf/groupdef.dir/smod", ["cmd_give", "privcmd_give", "cmd_giveexp", "privcmd_giveexp", "cmd_setmoney", "privcmd_setmoney"], "rewards: change a player's wallet")
for rel, lines in files.items():
    if lines is None:
        continue
    text = "\n".join(lines)
    if text != orig[rel]:
        path = os.path.join(out, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="latin-1", newline="") as f:
            f.write(text)
said = "added " + ", ".join(done) if done else "already on (nothing changed)"
print(f"shop/hill/bots ({' '.join(steps)}): {said}" + (f"; kept {', '.join(kept)}" if kept else ""))
PY
}
# persist_db: the zone's persist database ([Persist] Database in global.conf, relative to the zone; default
# data/oss.db), where the items module keeps the wallets
persist_db() {
  python3 - "$VARLIB/zone" <<'PY'
import os, re, sys
zone = sys.argv[1]; db = "data/oss.db"; sec = None
try:
    for line in open(os.path.join(zone, "conf/global.conf"), encoding="latin-1"):
        t = line.strip()
        m = re.match(r"^\[\s*([^\]]*?)\s*\]", t)
        if m:
            sec = m.group(1).lower(); continue
        if sec == "persist" and t and t[0] not in ";#":
            k, _, v = t.partition("=")
            if k.strip().lower() == "database" and v.split(";")[0].strip():
                db = v.split(";")[0].strip()
except OSError:
    pass
print(os.path.join(zone, db))
PY
}
DB_SAVED=0   # 1 once step 5 has copied the persist database into $BACKUP/db (the zone stopped)
# apply_zone_out <out dir>: every file features_conf wrote replaces (or becomes) the zone's own
apply_zone_out() {
  local rel
  while IFS= read -r rel; do
    rel=${rel#./}
    if [ -f "$VARLIB/zone/$rel" ]; then
      cmp -s "$1/$rel" "$VARLIB/zone/$rel" || cat "$1/$rel" > "$VARLIB/zone/$rel"
    else
      mkdir -p "$(dirname "$VARLIB/zone/$rel")"; cp "$1/$rel" "$VARLIB/zone/$rel"
    fi
  done < <(cd "$1" && find . -type f)
}
CERT_GLOB="$CADDY_DATA/.local/share/caddy/certificates/*/$HOST/$HOST.crt"

for f in Caddyfile oss-test-zone.service gateway/oss-test-zone-gateway.service gateway/gateway.py gateway/requirements.txt prepare-zone.sh; do
  [ -f "$KIT/$f" ] || die "the staged kit has no $f"
done
sites=$(grep -vE '^[[:space:]]*(#|$)' "$KIT/Caddyfile" | grep -E '^[^[:space:]}]' || true)
[ "$sites" = "test.example.org {" ] || die "the kit's Caddyfile must hold exactly one site, 'test.example.org {' (found: $(tr '\n' ' ' <<<"$sites"))"
gw=$KIT/gateway/oss-test-zone-gateway.service
[ "$(grep -c '^LoadCredential=\(cert\|key\)\.pem:' "$gw")" = 2 ] && grep -q '^Environment=GATEWAY_ORIGIN=' "$gw" &&
  grep -qx "Environment=GATEWAY_ZONE=127.0.0.1:$GAME_PORT" "$gw" && grep -qx "Environment=GATEWAY_PORT=$GATEWAY_PORT" "$gw" ||
  die "the kit's gateway unit is not the shape this script fills in (2 LoadCredential, GATEWAY_ORIGIN, zone 127.0.0.1:$GAME_PORT, port $GATEWAY_PORT)"
[ "$OPEN" = 0 ] || [ -f "$KIT/open-zone.sh" ] || die "--open, but the staged kit has no open-zone.sh (oss-server too old to open a zone)"
# what the page tells players on an open zone (config.json "blurb")
OPEN_BLURB="Pick any name and a password, and play. The first time you use a name, that password becomes its own."

if [ "$PRINT" = 1 ]; then
  echo "---- Caddyfile: this block, appended (an older marked block is replaced; nothing else changes)"; caddy_block
  echo "---- $UNIT_DIR/$UNIT.service"; zone_unit
  echo "---- $UNIT_DIR/$GW_UNIT.service (the certificate is the one Caddy gets for $HOST)"
  gateway_unit "$CERT_GLOB"
  if [ "$VOICE" = 1 ]; then
    echo "---- zone conf: the voice module serves $VOICE_PACK (voice-menu 0.2); \`voice\` in modules.conf and $VOICE_PACK in"
    echo "     a [VoiceMenu] Packs the zone set without it are added if missing; the phrase table comes from the pack"
  else
    echo "---- zone conf: no $VOICE_PACK staged; the voice settings are left alone"
  fi
  case "$DIRECTORY" in
    on) echo "---- zone conf: listed on the zone directories: \`directory\` in modules.conf; [Directory] Server1-4 = $DIRECTORY_SERVERS"
        echo "     (unless the zone names its own), Name = $NAME, Description = $DIRECTORY_DESCRIPTION (where missing or oss-server's placeholder)" ;;
    off) echo "---- zone conf: unlisted: \`directory\` commented out in modules.conf ([Directory] kept)" ;;
    *) echo "---- zone conf: no --directory; the zone's directory settings are left alone" ;;
  esac
  if [ ${#FEATURES[@]} -gt 0 ]; then
    echo "---- zone conf: turned on where missing (every other line kept): ${FEATURES[*]}"
    if has_feature items; then echo "     items: the shop, in modules.conf; [Items] with the bundled sample catalogue (conf/items.conf); attached in the public arenas"; fi
    if has_feature hill; then echo "     hill: in modules.conf; [Hill] X 498 Y 388 Radius 10 in arenas/scf/arena.conf (scf.lvl, the great hall's pod)"; fi
    if has_feature bots; then echo "     bots: in modules.conf; managebots for smod; oss-bot installed as $OPT/bin/oss-bot"; fi
    if has_feature cmdlist; then echo "     cmdlist: command discovery, in modules.conf (after extension and cmdman); example.zone-commands lists the commands"; fi
    if has_feature skins; then echo "     skins: grants, shipvisual and skins in modules.conf; [Skins] Pack example.skins, Free 1 2 (Ember, Glacier: everyone), Staff 3 (Gold); cmd_skin for everyone, the grant commands for smod"; fi
    if has_feature nameeffects; then echo "     nameeffects: grants and nameeffects in modules.conf; [NameEffects] Pack foundation.name-fx, Free 1 2 3 (Flames, Sparkles, Smoke: everyone), Staff 4 5 6 (Electric, Frost, Orbit); cmd_nameeffect for everyone, the grant commands for smod"; fi
    if has_feature rewards; then
      echo "     rewards: in modules.conf (after items); attached where items is; [Rewards] in that arena.conf: KillMoney 50, KillExp 5,"
      echo "              FlagPickupMoney 20, FlagWinMoney 500, FlagWinExp 50, GoalMoney 100, GoalTeamMoney 25, OnlineMoney 10,"
      echo "              OnlineInterval 60 (MinPlayers: the module's default); showmoney for mod, give, giveexp, setmoney for smod."
      echo "              The wallet commands also need staff.conf [(global)], which this script never writes."
    fi
  else
    echo "---- zone conf: this oss-server bundles none of items, hill, bots, cmdlist, skins, nameeffects; their settings are left alone"
  fi
  if [ -n "$FEATURE_ERR" ]; then echo "---- WOULD REFUSE: $FEATURE_ERR"; fi
  if [ -f "$VARLIB/zone/conf/global.conf" ]; then
    echo "---- persist database (wallets): $(persist_db); before the new server starts, the zone is stopped and it is"
    echo "     copied to <backup>/db/ (a new server may migrate it in place); a rollback puts it back"
  fi
  if [ -n "$CB_SITE" ]; then
    echo "---- logins: the central biller (127.0.0.1:$BILLER_PORT, the site service); the zone links to wss://$CB_SITE/link/v1"
    echo "     billing_ssc in place of auth_file and zonelink in modules.conf; [Billing] IP, Port, Password (from"
    echo "     $BILLER_ENV), ServerName; [ZoneLink] Site, Scopes; zonelink_link, zonelink_zone and cmd_unlink for sysop;"
    echo "     cmd_link for every player (groupdef.dir/default), so ?link works."
    echo "     Refused unless every staff.conf name is a confirmed site account's pilot name. passwd.conf is kept."
  fi
  if [ "$OWNED" = 1 ]; then
    echo "---- owned arenas and site features (the zone links to $OWNED_SITE): only what is missing is added"
    echo "     arenaown in modules.conf, after zonelink; features (the features store) and lua (its modules), features"
    echo "     first, each only if missing (no example Lua modules are copied); [ZoneLink] Scopes"
    echo "     gains read, features, arenas (others kept);"
    echo "     [Arenas] Mode auto, PerPlayer 1, PerDay 5, Templates default, ArchiveAfterDays 30, OwnerWrites settings,"
    echo "     map, files, pack, bots; OwnerSettings: each ship's InitialSpeed, MaximumSpeed, InitialEnergy, MaximumEnergy,"
    echo "     InitialBounty, every PrizeWeight, Door:DoorMode, each team's Spawn X, Y and Radius for Team0 to Team3"
    echo "     (each with a min and max; a zone's own OwnerSettings gains just the spawns it lacks); Sources $SITE_ORIGIN;"
    echo "     OwnerControls privacy, restart, messages (the site's arena controls; they take effect with an oss-server"
    echo "     that has them, oss-server#246, and the limits stay at their defaults);"
    echo "     [Features] OwnerMay listed, OwnerList foundation.ctf, foundation.hold-base, foundation.escort,"
    echo "     foundation.time-trial, foundation.duel, foundation.base-duel (a zone's own list gains just those"
    echo "     three if it lacks them); Keys the"
    echo "     Foundation key; zonelink_arenas, zonelink_features for sysop; groupdef.dir/arenaowner (managebots) and"
    echo "     arena-templates/default/ from the kit if the zone lacks them; an [arenaowner] group (oss-server's, with"
    echo "     its comment) appended to groupdef.conf if the zone's has none, the backup holding the file as it was."
    if [ -f "$VARLIB/zone/conf/global.conf" ]; then
      OT=$(mktemp -d); rc=0; owned_try "$OT" > "$OT/said" 2> "$OT/err" || rc=$?
      if [ "$rc" = 0 ]; then echo "     on this zone: $(sed 's/^owned arenas: //' "$OT/said")"; else echo "---- WOULD REFUSE: $(cat "$OT/err")"; fi
      rm -rf "$OT"
    fi
  elif [ -n "$OWNED_NOTE" ]; then
    echo "---- owned arenas: $OWNED_NOTE"
  fi
  if [ ${#STAGED_ARENAS[@]} -gt 0 ]; then
    for a in "${STAGED_ARENAS[@]}"; do
      echo "---- arena $a: $(arena_files "$a") into the zone's arenas/$a/ (its other files kept)"
      if [ -d "$VARLIB/zone/arenas/$a" ]; then
        r=$(arena_replacing "$a")
        echo "     arena $a exists: replacing ${r:-none of its files} (backed up first to $BACKUP_ROOT/backup-test-zone-<ts>/arenas/$a)"
      elif [ -f "$VARLIB/zone/conf/global.conf" ]; then
        echo "     arena $a is new in this zone"
      else
        echo "     no zone at $VARLIB/zone to look at here: if the zone has arena $a already, the install says which"
        echo "     of these files it replaces and backs the arena up first"
      fi
    done
  else
    echo "---- arenas: none staged; the zone's arenas are left alone"
  fi
  exit 0
fi

TS=$(date -u +%Y%m%d-%H%M%S)
BACKUP=$BACKUP_ROOT/backup-test-zone-$TS
n=2; while [ -e "$BACKUP" ]; do BACKUP=$BACKUP_ROOT/backup-test-zone-$TS-$n; n=$((n + 1)); done

# ---- helpers ------------------------------------------------------------------------------
udp_ping() { # <port>: the zone's player count, or "unknown"
  python3 - "$1" <<'EOF' 2>/dev/null || echo unknown
import socket, struct, sys
s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.settimeout(3)
s.sendto(struct.pack("<I", 4242), ("127.0.0.1", int(sys.argv[1])))
print(struct.unpack("<I", s.recv(64)[:4])[0])
EOF
}
zone_ping() { if [ -n "${ZONE_PING_CMD:-}" ]; then bash -c "$ZONE_PING_CMD"; else udp_ping "$PING_PORT"; fi; }
dare_ping() { if [ -n "${DARE_PING_CMD:-}" ]; then bash -c "$DARE_PING_CMD"; else udp_ping 5001; fi; }
main_pid() { systemctl show -p MainPID --value "$1" 2>/dev/null || echo 0; }
# port_holders <tcp|udp> <port>: pids listening there, one per line
port_holders() {
  local flag=-Hlunp; [ "$1" = tcp ] && flag=-Hltnp
  local out line
  out=$(ss "$flag" "sport = :$2" 2>/dev/null || true)
  while IFS= read -r line; do
    [ -n "$line" ] || continue
    # a listener ss shows without its process is held by someone, not free
    grep -o 'pid=[0-9]*' <<<"$line" | cut -d= -f2 || echo unknown
  done <<<"$out" | sort -u
}
# cgroup_unit <pid>: the systemd unit a process belongs to ("" if none)
cgroup_unit() { { sed -n 's#.*/\([^/]*\.service\)$#\1#p' "$PROC/$1/cgroup" 2>/dev/null || true; } | head -1; }
# caddy_without_block <file>: the file without the marked block, other lines byte for byte
caddy_without_block() {
  awk -v b="$BEGIN" -v e="$END" '$0 == b { skip = 1; next } skip && $0 == e { skip = 0; next } !skip' "$1"
}
# trim_end: drops trailing blank lines
trim_end() { awk '/^[ \t]*$/ { held = held $0 "\n"; next } { printf "%s", held; held = ""; print }'; }
find_cert() { local c; for c in $CERT_GLOB; do [ -s "$c" ] && [ -s "${c%.crt}.key" ] && { echo "$c"; return 0; }; done; return 1; }

FIRST=1; [ -f "$VARLIB/zone/conf/global.conf" ] && FIRST=0
HAD_BIN=0; [ -f "$OPT/bin/oss-server" ] && HAD_BIN=1
HAD_UNITS=0; [ -f "$UNIT_DIR/$UNIT.service" ] && HAD_UNITS=1
HAD_PLAY=0; [ -d "$WWW/play" ] && HAD_PLAY=1
HAD_GATEWAY=0; [ -d "$OPT/gateway" ] && HAD_GATEWAY=1
HAD_BOT=0; [ -f "$OPT/bin/oss-bot" ] && HAD_BOT=1
STARTED=$(date '+%Y-%m-%d %H:%M:%S')
ARENAS_INSTALLING=0   # set once step 2 starts copying arenas: a rollback then puts them back

restore_commands() {
  local db; db=$(persist_db)
  cat >&2 <<EOF
  Backup: $BACKUP
  Restore by hand (on this server), then: systemctl daemon-reload && systemctl restart $UNIT $GW_UNIT
    cat $BACKUP/Caddyfile > $CADDYFILE && caddy validate --config $CADDYFILE --adapter caddyfile && systemctl reload caddy
    [ -f $BACKUP/oss-server ] && install -m 0755 $BACKUP/oss-server $OPT/bin/oss-server
    [ -d $BACKUP/play ] && { rm -rf $WWW/play && cp -a $BACKUP/play $WWW/play; }
    [ -d $BACKUP/gateway ] && { rm -rf $OPT/gateway && cp -a $BACKUP/gateway $OPT/gateway; }
    [ -d $BACKUP/units ] && cp -a $BACKUP/units/. $UNIT_DIR/
    [ -f $BACKUP/global.conf ] && cat $BACKUP/global.conf > $VARLIB/zone/conf/global.conf
    [ -f $BACKUP/passwd.conf ] && cat $BACKUP/passwd.conf > $VARLIB/zone/conf/passwd.conf
    [ -f $BACKUP/modules.conf ] && cat $BACKUP/modules.conf > $VARLIB/zone/conf/modules.conf
    [ -d $BACKUP/zone ] && cp -a $BACKUP/zone/. $VARLIB/zone/   # the arena, catalogue and group files
    [ -s $BACKUP/zone-absent ] && (cd $VARLIB/zone && xargs -d '\\n' rm -f < $BACKUP/zone-absent)   # files the install added
    [ -f $BACKUP/oss-bot ] && install -m 0755 $BACKUP/oss-bot $OPT/bin/oss-bot
    [ -d $BACKUP/db ] && systemctl stop $UNIT && rm -f $db-wal $db-shm && cp -a $BACKUP/db/. ${db%/*}/   # the persist database (wallets), copied with the zone stopped
    arenas it installed (${STAGED_ARENAS[*]:-none}): for each, rm -rf $VARLIB/zone/arenas/<name>, then
      [ -d $BACKUP/arenas/<name> ] && cp -a $BACKUP/arenas/<name> $VARLIB/zone/arenas/
  This install does not touch the Dare zone; check it anyway: systemctl status $DARE_UNIT
EOF
}

rollback() {
  trap - ERR
  set +e   # restore as much as possible: one failed step must not stop the rest
  echo >&2
  echo "!!!! THE TEST ZONE DID NOT COME UP - rolling back: $*" >&2
  cat "$BACKUP/Caddyfile" > "$CADDYFILE"
  if caddy validate --config "$CADDYFILE" --adapter caddyfile >/dev/null 2>&1 && systemctl reload caddy; then
    echo "restored the Caddyfile and reloaded caddy" >&2
  else
    echo "!!!! could not validate/reload the restored Caddyfile - check $CADDYFILE by hand NOW (the Dare site uses it)" >&2
  fi
  if [ "$HAD_BIN" = 1 ]; then install -m 0755 "$BACKUP/oss-server" "$OPT/bin/oss-server"; else rm -f "$OPT/bin/oss-server"; fi
  rm -rf "$WWW/play"; if [ "$HAD_PLAY" = 1 ]; then cp -a "$BACKUP/play" "$WWW/play"; fi
  rm -rf "$OPT/gateway"; if [ "$HAD_GATEWAY" = 1 ]; then cp -a "$BACKUP/gateway" "$OPT/gateway"; fi
  if [ -f "$BACKUP/global.conf" ]; then cat "$BACKUP/global.conf" > "$VARLIB/zone/conf/global.conf"; fi
  if [ -f "$BACKUP/passwd.conf" ]; then cat "$BACKUP/passwd.conf" > "$VARLIB/zone/conf/passwd.conf"; fi
  if [ -f "$BACKUP/modules.conf" ]; then cat "$BACKUP/modules.conf" > "$VARLIB/zone/conf/modules.conf"; fi
  if [ -d "$BACKUP/zone" ]; then
    (cd "$BACKUP/zone" && find . -type f) | while IFS= read -r rel; do cat "$BACKUP/zone/$rel" > "$VARLIB/zone/${rel#./}"; done
  fi
  if [ -f "$BACKUP/zone-absent" ]; then
    while IFS= read -r rel; do if [ -n "$rel" ]; then rm -f "$VARLIB/zone/$rel"; fi; done < "$BACKUP/zone-absent"
  fi
  if [ "$HAD_BOT" = 1 ]; then install -m 0755 "$BACKUP/oss-bot" "$OPT/bin/oss-bot"; else rm -f "$OPT/bin/oss-bot"; fi
  if [ "$ARENAS_INSTALLING" = 1 ]; then
    for a in ${STAGED_ARENAS[@]+"${STAGED_ARENAS[@]}"}; do
      rm -rf "$VARLIB/zone/arenas/$a"
      if [ -d "$BACKUP/arenas/$a" ]; then cp -a "$BACKUP/arenas/$a" "$VARLIB/zone/arenas/"; fi
    done
    echo "restored the zone's arenas as they were: ${STAGED_ARENAS[*]}" >&2
  fi
  if [ "$DB_SAVED" = 1 ]; then
    # the database as it was before the new server started (which may have migrated it): put back with the zone stopped
    systemctl stop "$UNIT"
    db=$(persist_db); rm -f "$db-wal" "$db-shm"; cp -a "$BACKUP/db/." "$(dirname "$db")/"
    echo "restored the persist database $db (the wallets) from $BACKUP/db" >&2
  fi
  if [ "$HAD_UNITS" = 1 ]; then
    cp -a "$BACKUP/units/." "$UNIT_DIR/"
    systemctl daemon-reload
    systemctl restart "$UNIT" "$GW_UNIT" || true
    echo "restored the previous binaries, page, gateway, units, and the zone's pack, webstatus, voice, shop, hill and bots settings; restarted both units" >&2
    echo "  $UNIT: $(systemctl is-active "$UNIT" || true), $GW_UNIT: $(systemctl is-active "$GW_UNIT" || true), pings: $(zone_ping)" >&2
  else
    systemctl disable --now "$GW_UNIT" "$UNIT" >/dev/null 2>&1 || true
    rm -f "$UNIT_DIR/$UNIT.service" "$UNIT_DIR/$GW_UNIT.service"
    systemctl daemon-reload
    echo "first install: stopped and removed both units, the binary, the page and the gateway." >&2
    echo "  The zone directory $VARLIB/zone is kept (the next install reuses it)." >&2
  fi
  journalctl -u "$UNIT" -u "$GW_UNIT" --since "$STARTED" --no-pager -o cat 2>/dev/null | tail -30 >&2 || true
  restore_commands
  exit 1
}
on_err() {
  local code=$? line=$1
  trap - ERR
  echo "!!!! remote-install-test-zone.sh failed (exit $code, line $line)" >&2
  rollback "error at line $line"
}

# ---- 0. preflight -------------------------------------------------------------------------
step "preflight"
[ -x "$STAGE/bin/oss-server" ] || die "$STAGE/bin/oss-server is missing or not executable"
for f in index.html config.json build.json pkg/oss_client_bg.wasm; do [ -s "$STAGE/play/$f" ] || die "$STAGE/play is incomplete (no $f)"; done
compgen -G "$STAGE/packs/*.zip" >/dev/null || die "$STAGE/packs has no pack zips"
for a in ${STAGED_ARENAS[@]+"${STAGED_ARENAS[@]}"}; do
  [[ $a =~ ^[a-z0-9][a-z0-9_-]*$ ]] || die "staged arena '$a' is not a plain name"
  [ -f "$STAGE/arenas/$a/arena.conf" ] || die "staged arena $a has no arena.conf"
done
python3 -c 'import sys; sys.exit(0 if sys.version_info >= (3, 10) else 1)' || die "the gateway needs python3 3.10 or newer"
command -v caddy >/dev/null || die "no caddy"
command -v unzip >/dev/null || die "no unzip (the packs are read with it)"
# DNS: the name must point here, unproxied (UDP and Caddy's certificate)
addrs=$(getent ahosts "$HOST" | awk '{print $1}' | sort -u || true)
[ -n "$addrs" ] || die "$HOST does not resolve. Add its DNS record first (A to this server, DNS only)."
local_addrs=$(ip -o addr show | awk '{sub(/\/.*/, "", $4); print $4}')
for a in $addrs; do
  grep -qxF "$a" <<<"$local_addrs" || die "$HOST resolves to $a, which is not an address of this machine (a proxied record carries no UDP: make it DNS only)"
done
echo "DNS: $HOST -> $(tr '\n' ' ' <<<"$addrs")(this machine)"
for p in "udp $GAME_PORT" "udp $PING_PORT" "udp $GATEWAY_PORT" "tcp $GAME_PORT"; do
  # shellcheck disable=SC2086  # $p is "<proto> <port>", two arguments
  for pid in $(port_holders $p); do
    u=$(cgroup_unit "$pid")
    case "$u" in
      "$UNIT.service"|"$GW_UNIT.service") ;;
      *) die "${p% *} port ${p#* } is in use by pid $pid (${u:-no unit}), not by the test zone; it must not share a port with another service" ;;
    esac
  done
done
echo "ports: UDP $GAME_PORT, $PING_PORT, $GATEWAY_PORT and TCP $GAME_PORT are free or the test zone's own"
nb=$(grep -cxF "$BEGIN" "$CADDYFILE" || true); ne=$(grep -cxF "$END" "$CADDYFILE" || true)
[ "$nb" = "$ne" ] && [ "$nb" -le 1 ] || die "$CADDYFILE has the test zone's markers more than once or unpaired; fix it by hand"
BLOCK_FROM="" BLOCK_TO=""
if [ "$nb" = 1 ]; then
  BLOCK_FROM=$(grep -nxF "$BEGIN" "$CADDYFILE" | cut -d: -f1); BLOCK_TO=$(grep -nxF "$END" "$CADDYFILE" | cut -d: -f1)
  [ "$BLOCK_FROM" -lt "$BLOCK_TO" ] || die "$CADDYFILE has '$END' before '$BEGIN'; fix it by hand"
fi
if caddy_without_block "$CADDYFILE" | awk -v h="$HOST" '{ for (i = 1; i <= NF; i++) { t = $i; sub(/,$/, "", t); sub(/^https?:\/\//, "", t); if (t == h) f = 1 } } END { exit !f }'; then
  die "$CADDYFILE already names $HOST outside the test zone's block; that block is not this script's to replace"
fi
DARE_PID=$(main_pid "$DARE_UNIT")
DARE_PING=$(dare_ping)
echo "Dare zone: $DARE_UNIT pid ${DARE_PID:-0}, pings: $DARE_PING (checked again at the end)"
echo "first install: $([ "$FIRST" = 1 ] && echo yes || echo "no (the zone in $VARLIB/zone is kept)")"
OPENING=0   # this run turns an existing zone open (and so backs up, and may restore, its passwd.conf)
if [ "$OPEN" = 1 ] && [ "$FIRST" = 0 ] && ! bash "$KIT/open-zone.sh" --check "$VARLIB/zone" >/dev/null 2>&1; then
  OPENING=1
  # --open, tried first on a copy of the zone's logins: a refusal changes nothing
  trial=$(mktemp -d)
  mkdir -p "$trial/conf"
  for f in passwd.conf staff.conf; do if [ -f "$VARLIB/zone/conf/$f" ]; then cp "$VARLIB/zone/conf/$f" "$trial/conf/"; fi; done
  if ! out=$(bash "$KIT/open-zone.sh" "$trial" 2>&1); then rm -rf "$trial"; die "--open: $out"; fi
  rm -rf "$trial"
  echo "--open: the zone can be opened (tried on a copy of its logins)"
elif [ "$OPEN" = 1 ] && [ "$FIRST" = 0 ]; then
  echo "--open: the zone is already open; its logins are left as they are"
fi
if [ "$WEBSTATUS" = 0 ]; then
  echo "webstatus: this oss-server's kit does not serve /play/api/; the zone's settings for it are left alone"
elif [ "$FIRST" = 0 ]; then
  # on a copy: a zone this step would refuse is refused before anything changes
  WEB_TRY=$(mktemp -d)
  mkdir -p "$WEB_TRY/conf"
  # only the two files the step edits (the zone's logins stay out of temp)
  for f in global.conf modules.conf; do if [ -f "$VARLIB/zone/conf/$f" ]; then cp -a "$VARLIB/zone/conf/$f" "$WEB_TRY/conf/"; fi; done
  rc=0; webstatus_conf "$WEB_TRY/conf" "$WEB_TRY/out" > "$WEB_TRY/said" || rc=$?
  [ "$rc" = 0 ] || { rm -rf "$WEB_TRY"; die "webstatus: refused (see above); nothing was changed"; }
  echo "$(cat "$WEB_TRY/said") (checked on a copy; applied in step 2)"
  rm -rf "$WEB_TRY"
fi
if [ "$VOICE" = 1 ] && [ "$FIRST" = 0 ]; then
  VOICE_TRY=$(mktemp -d)
  mkdir -p "$VOICE_TRY/conf"
  for f in global.conf modules.conf; do if [ -f "$VARLIB/zone/conf/$f" ]; then cp -a "$VARLIB/zone/conf/$f" "$VOICE_TRY/conf/"; fi; done
  rc=0; voice_conf "$VOICE_TRY/conf" "$VOICE_TRY/out" > "$VOICE_TRY/said" || rc=$?
  [ "$rc" = 0 ] || { rm -rf "$VOICE_TRY"; die "voice: refused (see above); nothing was changed"; }
  echo "$(cat "$VOICE_TRY/said") (checked on a copy; applied in step 2)"
  rm -rf "$VOICE_TRY"
fi
if [ "$DIRECTORY" = on ] && ! bundled_knows directory; then
  die "--directory on, but this oss-server has no directory module (zone/conf/modules.conf); nothing was changed"
fi
if [ -n "$DIRECTORY" ] && [ "$FIRST" = 0 ]; then
  DIR_TRY=$(mktemp -d)
  mkdir -p "$DIR_TRY/conf"
  for f in global.conf modules.conf; do if [ -f "$VARLIB/zone/conf/$f" ]; then cp -a "$VARLIB/zone/conf/$f" "$DIR_TRY/conf/"; fi; done
  rc=0; directory_conf "$DIR_TRY/conf" "$DIR_TRY/out" "$DIRECTORY" > "$DIR_TRY/said" || rc=$?
  [ "$rc" = 0 ] || { rm -rf "$DIR_TRY"; die "directory: refused (see above); nothing was changed"; }
  echo "$(cat "$DIR_TRY/said") (checked on a copy; applied in step 2)"
  rm -rf "$DIR_TRY"
fi
[ -z "$FEATURE_ERR" ] || die "$FEATURE_ERR; nothing was changed"
if has_feature bots && [ ! -x "$STAGE/bin/oss-bot" ]; then
  die "$BOTS_PACK is staged, but $STAGE/bin/oss-bot (the bot program) is missing or not executable; nothing was changed"
fi
if [ ${#FEATURES[@]} -gt 0 ] && [ "$FIRST" = 0 ]; then
  FEAT_TRY=$(mktemp -d)
  # only the files the step reads (the zone's logins stay out of temp)
  for f in conf/global.conf conf/modules.conf "${FEATURE_FILES[@]}"; do
    if [ -f "$VARLIB/zone/$f" ]; then mkdir -p "$(dirname "$FEAT_TRY/zone/$f")"; cp -a "$VARLIB/zone/$f" "$FEAT_TRY/zone/$f"; fi
  done
  rc=0; features_conf "$FEAT_TRY/zone" "$FEAT_TRY/out" > "$FEAT_TRY/said" || rc=$?
  [ "$rc" = 0 ] || { rm -rf "$FEAT_TRY"; die "shop/hill/bots: refused (see above); nothing was changed"; }
  echo "$(cat "$FEAT_TRY/said") (checked on a copy; applied in step 2)"
  rm -rf "$FEAT_TRY"
fi

if [ -n "$CB_SITE" ]; then
  grep -q 'billing_ssc' "$STAGE/zone/conf/modules.conf" 2>/dev/null && grep -q '^\(; \)\{0,1\}\[ZoneLink\]' "$STAGE/zone/conf/global.conf" 2>/dev/null ||
    die "--central-biller: this oss-server has no billing_ssc or zonelink module (its bundled zone names neither); nothing was changed"
  rc=0; CB_PASSWORD=$(biller_password) || rc=$?; export CB_PASSWORD
  [ "$rc" = 0 ] || die "--central-biller: refused (see above); nothing was changed"
  holders=$(port_holders udp "$BILLER_PORT")
  [ -n "$holders" ] || die "--central-biller: nothing listens on UDP $BILLER_PORT; the site service's central biller must be on (SITE_BILLER_LISTEN=127.0.0.1:$BILLER_PORT) first"
  for pid in $holders; do
    [ "$(cgroup_unit "$pid")" = "$SITE_UNIT.service" ] || die "--central-biller: UDP $BILLER_PORT is held by pid $pid ($(cgroup_unit "$pid")), not by $SITE_UNIT"
  done
  echo "central biller: $SITE_UNIT holds UDP $BILLER_PORT; the zone's biller password is set ($BILLER_ENV)"
  # whoever owns a staff name on the site is that player here: each must be taken already (by the right person)
  mapfile -t STAFF < <(staff_names "$VARLIB/zone/conf/staff.conf")
  if [ ${#STAFF[@]} -gt 0 ]; then
    said=$(site_names "${STAFF[@]}") || die "--central-biller: the site service could not say which names are taken; nothing was changed"
    free=()
    for n in "${STAFF[@]}"; do grep -qxF "taken $n" <<<"$said" || free+=("$n"); done
    [ ${#free[@]} -eq 0 ] || die "--central-biller: staff.conf names no confirmed site account holds yet, which anyone could sign up with and so get their staff rights here: ${free[*]}. Add each as a pilot name on the staff member's site account first (or take it out of staff.conf); nothing was changed"
    echo "central biller: staff names held on the site: ${STAFF[*]}"
  else
    echo "central biller: staff.conf names nobody"
  fi
  if [ "$FIRST" = 0 ]; then
    CB_TRY=$(mktemp -d)
    for f in conf/global.conf conf/modules.conf conf/groupdef.dir/sysop conf/groupdef.dir/default; do
      if [ -f "$VARLIB/zone/$f" ]; then mkdir -p "$(dirname "$CB_TRY/zone/$f")"; cp -a "$VARLIB/zone/$f" "$CB_TRY/zone/$f"; fi
    done
    rc=0; CB_PASSWORD=$CB_PASSWORD biller_conf "$CB_TRY/zone" "$CB_TRY/out" > "$CB_TRY/said" || rc=$?
    [ "$rc" = 0 ] || { rm -rf "$CB_TRY"; die "--central-biller: refused (see above); nothing was changed"; }
    echo "$(cat "$CB_TRY/said") (checked on a copy; applied in step 2)"
    rm -rf "$CB_TRY"
  fi
fi
if [ "$OWNED" = 1 ] && [ "$FIRST" = 0 ]; then
  OT=$(mktemp -d); rc=0; owned_try "$OT" > "$OT/said" || rc=$?
  [ "$rc" = 0 ] || { rm -rf "$OT"; die "owned arenas: refused (see above); nothing was changed"; }
  echo "$(cat "$OT/said") (checked on a copy; applied in step 2)"
  rm -rf "$OT"
fi

# ---- 1. backup ----------------------------------------------------------------------------
step "backup to $BACKUP"
mkdir -p "$BACKUP"
cp -a "$CADDYFILE" "$BACKUP/Caddyfile"
if [ "$HAD_BIN" = 1 ]; then cp -a "$OPT/bin/oss-server" "$BACKUP/oss-server"; fi
if [ "$HAD_PLAY" = 1 ]; then cp -a "$WWW/play" "$BACKUP/play"; fi
if [ "$HAD_GATEWAY" = 1 ]; then cp -a "$OPT/gateway" "$BACKUP/gateway"; fi
if [ "$HAD_UNITS" = 1 ]; then
  mkdir -p "$BACKUP/units"
  for u in "$UNIT" "$GW_UNIT"; do if [ -f "$UNIT_DIR/$u.service" ]; then cp -a "$UNIT_DIR/$u.service" "$BACKUP/units/"; fi; done
fi
if [ "$FIRST" = 0 ]; then
  cp -a "$VARLIB/zone/conf/global.conf" "$BACKUP/global.conf"
  if [ -f "$VARLIB/zone/conf/modules.conf" ]; then cp -a "$VARLIB/zone/conf/modules.conf" "$BACKUP/modules.conf"; fi
  # the other zone files the shop, hill and bots step may change; those missing are listed, so a rollback removes them
  : > "$BACKUP/zone-absent"
  for f in "${FEATURE_FILES[@]}"; do
    if [ -f "$VARLIB/zone/$f" ]; then mkdir -p "$(dirname "$BACKUP/zone/$f")"; cp -a "$VARLIB/zone/$f" "$BACKUP/zone/$f"
    else echo "$f" >> "$BACKUP/zone-absent"; fi
  done
fi
if [ "$HAD_BOT" = 1 ]; then cp -a "$OPT/bin/oss-bot" "$BACKUP/oss-bot"; fi
if [ "$OPENING" = 1 ]; then cp -a "$VARLIB/zone/conf/passwd.conf" "$BACKUP/passwd.conf"; fi
for a in ${STAGED_ARENAS[@]+"${STAGED_ARENAS[@]}"}; do
  if [ -d "$VARLIB/zone/arenas/$a" ]; then
    mkdir -p "$BACKUP/arenas"; cp -a "$VARLIB/zone/arenas/$a" "$BACKUP/arenas/"
    r=$(arena_replacing "$a")
    echo "arena $a exists: replacing ${r:-none of its files, adding $(arena_files "$a")} (backed up to $BACKUP/arenas/$a)"
  else
    echo "arena $a is new: adding $(arena_files "$a")"
  fi
done
echo "$BACKUP" > "$BACKUP_ROOT/backup-test-zone-latest"
ls "$BACKUP" | sed 's/^/  /'

trap 'on_err $LINENO' ERR

# ---- 2. binary, user, zone ----------------------------------------------------------------
step "binary and zone"
install -d -m 0755 "$OPT/bin"
install -m 0755 "$STAGE/bin/oss-server" "$OPT/bin/oss-server.new"
mv -f "$OPT/bin/oss-server.new" "$OPT/bin/oss-server"
echo "installed $OPT/bin/oss-server"
if has_feature bots; then
  # where the bots module looks for its program by default: beside oss-server
  install -m 0755 "$STAGE/bin/oss-bot" "$OPT/bin/oss-bot.new"
  mv -f "$OPT/bin/oss-bot.new" "$OPT/bin/oss-bot"
  echo "installed $OPT/bin/oss-bot"
fi
if ! id -u "$ZONE_USER" >/dev/null 2>&1; then
  useradd --system --home-dir "$VARLIB" --shell /usr/sbin/nologin "$ZONE_USER"
  echo "created the user $ZONE_USER"
fi
install -d -m 0750 "$VARLIB"
if [ "$FIRST" = 1 ]; then
  args=(--server "$OPT/bin/oss-server" --packs "$STAGE/packs" --name "$NAME" --port "$GAME_PORT")
  for v in ${VISUALS[@]+"${VISUALS[@]}"}; do args+=(--ship-visual "$v"); done
  if [ "$OPEN" = 1 ]; then args+=(--open); fi
  bash "$KIT/prepare-zone.sh" "${args[@]}" "$VARLIB/zone"
else
  # the zone keeps its settings; only the offered packs follow the deploy
  offered=""
  mkdir -p "$VARLIB/zone/packs"
  for zip in "$STAGE/packs/"*.zip; do
    m=$(unzip -p "$zip" manifest.toml)
    id=$(sed -n 's/^pack_id = "\([a-z0-9.-]*\)"$/\1/p' <<<"$m")
    ver=$(sed -n 's/^version = "\([0-9]*\.[0-9]*\.[0-9]*\)"$/\1/p' <<<"$m")
    [ -n "$id" ] && [ -n "$ver" ] || { echo "no pack_id or version in $zip" >&2; false; }
    cp "$zip" "$VARLIB/zone/packs/$id-$ver.zip"
    offered="${offered:+$offered, }$id $ver"
  done
  conf=$VARLIB/zone/conf/global.conf
  awk -v v="$offered" '
    /^\[/ { s = $0; gsub(/^\[[ \t]*|[ \t]*\].*$/, "", s); sec = tolower(s) }
    sec == "packs" && /^Optional[ \t]*=/ { print "Optional = " v; done = 1; next }
    { print }
    END { if (!done) exit 3 }' "$conf" > "$conf.new" || { rm -f "$conf.new"; echo "no [Packs] Optional in $conf" >&2; false; }
  cat "$conf.new" > "$conf"; rm -f "$conf.new"
  echo "zone kept; [Packs] Optional = $offered"
  [ ${#VISUALS[@]} -eq 0 ] || echo "note: --ship-visual applies on first install only; the zone's arena.conf is kept"
  if [ "$OPENING" = 1 ]; then bash "$KIT/open-zone.sh" "$VARLIB/zone"; fi
fi
if [ "$WEBSTATUS" = 1 ]; then
  # the same edit the preflight checked on a copy, now on the zone (a first install's prepare-zone.sh already did it)
  web_out=$(mktemp -d)
  webstatus_conf "$VARLIB/zone/conf" "$web_out"
  for f in global.conf modules.conf; do
    cmp -s "$web_out/$f" "$VARLIB/zone/conf/$f" || cat "$web_out/$f" > "$VARLIB/zone/conf/$f"
  done
  rm -rf "$web_out"
fi
if [ "$VOICE" = 1 ]; then
  # the same edit the preflight checked on a copy (a first install's zone has it from the kit already)
  voice_out=$(mktemp -d)
  voice_conf "$VARLIB/zone/conf" "$voice_out"
  for f in global.conf modules.conf; do
    cmp -s "$voice_out/$f" "$VARLIB/zone/conf/$f" || cat "$voice_out/$f" > "$VARLIB/zone/conf/$f"
  done
  rm -rf "$voice_out"
fi
if [ -n "$DIRECTORY" ]; then
  # the same edit the preflight checked on a copy (on a first install, on the zone prepare-zone.sh just wrote)
  dir_out=$(mktemp -d)
  directory_conf "$VARLIB/zone/conf" "$dir_out" "$DIRECTORY"
  for f in global.conf modules.conf; do
    cmp -s "$dir_out/$f" "$VARLIB/zone/conf/$f" || cat "$dir_out/$f" > "$VARLIB/zone/conf/$f"
  done
  rm -rf "$dir_out"
fi
if [ ${#FEATURES[@]} -gt 0 ]; then
  # the same edit the preflight checked on a copy (on a first install, on the zone prepare-zone.sh just wrote)
  feat_out=$(mktemp -d)
  features_conf "$VARLIB/zone" "$feat_out"
  apply_zone_out "$feat_out"
  rm -rf "$feat_out"
fi
if [ -n "$CB_SITE" ]; then
  # the same edit the preflight checked on a copy (on a first install, on the zone prepare-zone.sh just wrote)
  cb_out=$(mktemp -d)
  CB_PASSWORD=$CB_PASSWORD biller_conf "$VARLIB/zone" "$cb_out"
  apply_zone_out "$cb_out"
  rm -rf "$cb_out"
fi
if [ "$OWNED" = 1 ]; then
  # the same edit the preflight checked on a copy, after the zone link's (on a first install, on the new zone)
  own_out=$(mktemp -d)
  owned_conf "$VARLIB/zone" "$own_out"
  apply_zone_out "$own_out"
  rm -rf "$own_out"
fi
if [ ${#STAGED_ARENAS[@]} -gt 0 ]; then
  ARENAS_INSTALLING=1
  for a in "${STAGED_ARENAS[@]}"; do
    mkdir -p "$VARLIB/zone/arenas/$a"
    cp "$STAGE/arenas/$a/"* "$VARLIB/zone/arenas/$a/"
    echo "arena $a: $(arena_files "$a") installed in $VARLIB/zone/arenas/$a"
  done
fi
chown -R "$ZONE_USER:$ZONE_USER" "$VARLIB"
LOGINS="zone password"
if grep -qx 'billing_ssc' "$VARLIB/zone/conf/modules.conf" 2>/dev/null; then LOGINS="central biller"
elif [ -f "$KIT/open-zone.sh" ] && bash "$KIT/open-zone.sh" --check "$VARLIB/zone" >/dev/null 2>&1; then LOGINS=open; fi
echo "logins: $LOGINS"

# ---- 3. page and gateway files ------------------------------------------------------------
step "page ($WWW/play) and gateway files ($OPT/gateway)"
BLURB=""
[ "$LOGINS" != open ] || BLURB=$OPEN_BLURB
SITE=""
if [ "$LOGINS" = "central biller" ]; then
  SITE=$(signup_site)
  BLURB="Log in with your Foundation name and password. No account yet? Sign up at https://$SITE/sign-up/ and come back."
fi
if [ -n "$BLURB" ]; then
  # on the central biller also: "logins": "site" (the page's sign-in window then says to sign up on the site, or fly
  # as a guest), and the links to the site's sign-up (back to this page) and its forgotten-password page
  python3 -c 'import json, sys
p, blurb, site, host = sys.argv[1:5]
c = json.load(open(p)); c["blurb"] = blurb
if site:
    c["logins"] = "site"
    links = c.get("links") if isinstance(c.get("links"), dict) else {}
    links["register"] = f"https://{site}/sign-up/?return=https://{host}/play/"
    links["forgot"] = f"https://{site}/sign-in/forgot/"
    c["links"] = links
open(p, "w").write(json.dumps(c, indent=2) + "\n")' "$STAGE/play/config.json" "$BLURB" "$SITE" "$HOST"
  echo "config.json blurb: $BLURB"
  if [ -n "$SITE" ]; then echo "config.json: logins site; links register https://$SITE/sign-up/?return=https://$HOST/play/, forgot https://$SITE/sign-in/forgot/"; fi
fi
install -d -m 0755 "$WWW"
rm -rf "$WWW/play.new" "$WWW/play.old"
cp -R "$STAGE/play" "$WWW/play.new"; chmod -R a+rX "$WWW/play.new"
if [ -d "$WWW/play" ]; then mv "$WWW/play" "$WWW/play.old"; fi
mv "$WWW/play.new" "$WWW/play"; rm -rf "$WWW/play.old"
echo "page installed ($(find "$WWW/play" -type f | wc -l | tr -d ' ') files)"
install -d -m 0755 "$OPT/gateway"
install -m 0644 "$KIT/gateway/gateway.py" "$OPT/gateway/gateway.py"
if [ -x "$OPT/gateway/.venv/bin/python" ] && cmp -s "$KIT/gateway/requirements.txt" "$OPT/gateway/requirements.txt"; then
  echo "gateway venv kept (requirements.txt unchanged)"
else
  rm -rf "$OPT/gateway/.venv.new"
  if [ -n "${GATEWAY_VENV_CMD:-}" ]; then bash -c "$GATEWAY_VENV_CMD" _ "$OPT/gateway/.venv.new" "$KIT/gateway/requirements.txt"
  else
    python3 -m venv "$OPT/gateway/.venv.new"
    "$OPT/gateway/.venv.new/bin/pip" install -q -r "$KIT/gateway/requirements.txt"
  fi
  rm -rf "$OPT/gateway/.venv"; mv "$OPT/gateway/.venv.new" "$OPT/gateway/.venv"
  echo "gateway venv made from requirements.txt ($(tr '\n' ' ' < "$KIT/gateway/requirements.txt"))"
fi
install -m 0644 "$KIT/gateway/requirements.txt" "$OPT/gateway/requirements.txt"

# ---- 4. caddy -----------------------------------------------------------------------------
step "caddy ($CADDYFILE)"
tmp=$(mktemp)
{ caddy_without_block "$CADDYFILE" | trim_end; echo; caddy_block; } > "$tmp"
# nothing outside the block may change
outside() { if [ -n "$BLOCK_FROM" ]; then sed "${BLOCK_FROM},${BLOCK_TO}d" "$CADDYFILE"; else cat "$CADDYFILE"; fi; }
cmp -s <(outside | trim_end) <(caddy_without_block "$tmp" | trim_end) ||
  { rm -f "$tmp"; echo "the new Caddyfile changes lines outside the test zone's block; not installed" >&2; false; }
if ! caddy validate --config "$tmp" --adapter caddyfile >/dev/null 2>&1; then
  caddy validate --config "$tmp" --adapter caddyfile || true; rm -f "$tmp"
  echo "new Caddyfile does not validate; not installed" >&2; false
fi
cat "$tmp" > "$CADDYFILE"; rm -f "$tmp"
systemctl reload caddy
echo "caddy reloaded with the block for $HOST: $(systemctl is-active caddy || true)"
CERT=""
for ((i = 0; i < CERT_WAIT; i += 2)); do
  CERT=$(find_cert) && break
  curl -s -o /dev/null --max-time 5 --resolve "$HOST:443:127.0.0.1" "https://$HOST/play/" || true   # makes Caddy ask for it
  sleep 2
done
[ -n "$CERT" ] || rollback "no certificate for $HOST from Caddy after ${CERT_WAIT}s (DNS record missing or proxied? ports 80/443 closed?)"
echo "certificate: $CERT"

# ---- 5. units, restart, health ------------------------------------------------------------
step "units and restart"
zone_unit > "$UNIT_DIR/$UNIT.service"
gateway_unit "$CERT" > "$UNIT_DIR/$GW_UNIT.service"
chmod 644 "$UNIT_DIR/$UNIT.service" "$UNIT_DIR/$GW_UNIT.service"
systemctl daemon-reload
systemctl enable "$UNIT" "$GW_UNIT" >/dev/null 2>&1
# the persist database (the wallets): copied with the zone stopped, before the new server starts, which may migrate it
if [ "$FIRST" = 0 ]; then
  db=$(persist_db)
  if [ -f "$db" ]; then
    systemctl stop "$UNIT"
    mkdir -p "$BACKUP/db"
    for f in "$db" "$db-wal" "$db-shm"; do if [ -f "$f" ]; then cp -a "$f" "$BACKUP/db/"; fi; done
    DB_SAVED=1
    echo "persist database (wallets): $db, copied to $BACKUP/db/ with the zone stopped, before the new server starts"
  else
    echo "persist database (wallets): none yet at $db"
  fi
fi
systemctl restart "$UNIT"
systemctl restart "$GW_UNIT"
trap - ERR

healthy=0
for ((i = 0; i < HEALTH_TRIES; i++)); do
  if [ "$(systemctl is-active "$UNIT" || true)" = active ] && [ "$(systemctl is-active "$GW_UNIT" || true)" = active ] &&
     [ "$(zone_ping)" != unknown ] && [ -n "$(port_holders udp "$GATEWAY_PORT")" ]; then healthy=1; break; fi
  sleep "$HEALTH_SLEEP"
done
[ "$healthy" = 1 ] || rollback "$UNIT $(systemctl is-active "$UNIT" || true), $GW_UNIT $(systemctl is-active "$GW_UNIT" || true), pings $(zone_ping), UDP $GATEWAY_PORT $([ -n "$(port_holders udp "$GATEWAY_PORT")" ] && echo listening || echo closed)"
echo "zone: active, answers pings ($(zone_ping) players); gateway: active, UDP $GATEWAY_PORT listening"
for path in /play/ /play/config.json /play/build.json /play/pkg/oss_client_bg.wasm; do
  code=$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 --resolve "$HOST:443:127.0.0.1" "https://$HOST$path" || true)
  echo "https://$HOST$path (from here): $code"
  [ "$code" = 200 ] || rollback "https://$HOST$path answered '$code', not 200"
done

# the Dare zone must not have noticed
dare_pid_now=$(main_pid "$DARE_UNIT")
if [ "$dare_pid_now" != "$DARE_PID" ] || { [ "$DARE_PING" != unknown ] && [ "$(dare_ping)" = unknown ]; }; then
  echo "!!!! THE DARE ZONE CHANGED DURING THIS INSTALL: $DARE_UNIT pid $DARE_PID -> $dare_pid_now, pings $(dare_ping)." >&2
  echo "!!!! This install does not touch it; check it NOW: systemctl status $DARE_UNIT" >&2
  rollback "the Dare zone changed"
fi
echo "Dare zone untouched: $DARE_UNIT pid $dare_pid_now, pings $(dare_ping)"
if [ "$LOGINS" = "central biller" ]; then
  echo "logins: the central biller (site accounts' pilot names and passwords); link the zone from My zones with ?link <code>"
elif [ "$LOGINS" = open ]; then
  echo "logins: open (a new name logs in with any password and keeps it; listed names keep their own)"
elif [ "$FIRST" = 1 ]; then
  echo "the zone password: journalctl -u $UNIT | grep password=  (players log in with any name and it)"
fi

# ---- the shop answers -------------------------------------------------------------------------
# The items commands are arena commands (only where items is attached) and need cmd_<name> in the player's group;
# with either missing the zone ignores ?money without a word. Checked two ways, neither fatal (the zone is up):
# the installed config (every arena's effective AttachModules, the default group's capabilities), always; and, on an
# open zone only, a probe player sending ?money in each arena (on any other zone a new name can't log in).
shop_config() {
  python3 - "$VARLIB/zone" "$STAGE/zone" ${FEATURES[@]+"${FEATURES[@]}"} <<'PY'
import os, re, sys
zone, bundled = sys.argv[1:3]; steps = sys.argv[3:]
want = ["items"] + (["rewards"] if "rewards" in steps else [])
def read(rel):
    try:
        return open(os.path.join(zone, rel), encoding="latin-1").read().split("\n")
    except OSError:
        return None
def own_attach(lines):
    sec, val = None, None
    for l in lines:
        t = l.strip()
        m = re.match(r"^\[\s*([^\]]*?)\s*\]", t)
        if m:
            sec = m.group(1).strip().lower(); continue
        if sec == "modules" and t and t[0] not in ";#":
            k, _, v = t.partition("=")
            if k.strip().lower() == "attachmodules":
                val = v.split(";")[0].split()
    return val
inc = lambda lines: any(re.match(r'^#include\s+"?arenas/\(default\)/arena\.conf"?\s*$', l.strip()) for l in lines)
default = own_attach(read("arenas/(default)/arena.conf") or []) or []
bad, ok = [], []
adir = os.path.join(zone, "arenas")
for name in sorted(os.listdir(adir)) if os.path.isdir(adir) else []:
    lines = read(f"arenas/{name}/arena.conf")
    if lines is None:
        continue
    mods = own_attach(lines)
    if mods is None:
        mods = default if (name == "(default)" or inc(lines)) else []
    if "buy" in mods and name not in ("(default)", "(public)"):
        ok.append(f"{name} (runs buy instead)"); continue
    lack = [m for m in want if m not in mods]
    (bad if lack else ok).append(f"{name} (no {' '.join(lack)})" if lack else name)
have = {l.strip() for l in (read("conf/groupdef.dir/default") or [])}
try:
    bundled_caps = {l.strip() for l in open(os.path.join(bundled, "conf/groupdef.dir/default"), encoding="latin-1")}
except OSError:
    bundled_caps = set()
need = [c for c in ["cmd_buy", "cmd_sell", "cmd_shop", "cmd_money", "cmd_iteminfo", "cmd_shipitems", "cmd_use"] if c in bundled_caps or c == "cmd_money"]
off = [c for c in need if c not in have and any(re.match(rf"^[;#]+\s*{c}\s*$", l) for l in have)]
miss = [c for c in need if c not in have and c not in off]
print(f"shop config: {' and '.join(want)} attached in {', '.join(ok) or 'no arena'}")
print(f"shop config: groupdef.dir/default has {' '.join(c for c in need if c in have) or 'none of the shop commands'}"
      + (f"; commented out there: {' '.join(off)}" if off else ""))
if bad or miss:
    print("!!!! SHOP CONFIG INCOMPLETE:" + (f" {', '.join(bad)}" if bad else "") + (f"; groupdef.dir/default lacks {' '.join(miss)}" if miss else ""))
    sys.exit(1)
PY
}
SHOP_CHECK="not run"
if has_feature items; then
  if shop_config; then SHOP_CHECK=config; else SHOP_CHECK=failed; fi
  if [ "$LOGINS" != open ]; then
    echo "shop check (?money as a player): not run: logins are the $LOGINS, so a new name can't log in; the config check above stands"
  else
    # the probe's account (passwd.conf) and its empty wallet stay in the zone: the same DeployCheck is reused by
    # every deploy, with the password kept in $VARLIB/deploy-check.pw (root only)
    probe=DeployCheck pwfile=$VARLIB/deploy-check.pw
    if [ ! -s "$pwfile" ]; then (umask 077; od -An -tx1 -N12 /dev/urandom | tr -d ' \n' > "$pwfile"); fi
    shop_run() {
      if [ -n "${SHOP_CHECK_CMD:-}" ]; then ARENA="$1" bash -c "$SHOP_CHECK_CMD"; return 0; fi
      [ -x "$OPT/bin/oss-bot" ] || { echo "no $OPT/bin/oss-bot"; return 0; }
      local args=(--server "127.0.0.1:$GAME_PORT" --name "$probe" --new-user --no-extensions --chat '?money' --duration 10)
      if [ -n "$1" ]; then args+=(--arena "$1"); fi
      OSS_BOT_PASSWORD=$(cat "$pwfile") timeout 60 "$OPT/bin/oss-bot" "${args[@]}" 2>&1 || true
    }
    for a in "" ${STAGED_ARENAS[@]+"${STAGED_ARENAS[@]}"}; do
      out=$(shop_run "$a")
      said=$(grep -oE "You have [0-9]+[^\"]*|The shop is not available to you right now\." <<<"$out" | head -1 || true)
      if [ -n "$said" ]; then
        echo "shop check (${a:-public arena}): ?money answered: $said"
      else
        SHOP_CHECK=failed
        echo "!!!! shop check (${a:-public arena}): no answer to ?money from $probe. Its last lines:" >&2
        tail -5 <<<"$out" | sed 's/^/       /' >&2
      fi
    done
    echo "shop check: the probe's account $probe (passwd.conf) and its empty wallet stay in the zone, reused by the next deploy"
  fi
  if [ "$SHOP_CHECK" = failed ]; then
    cat >&2 <<EOF
!!!! SHOP CHECK FAILED (the zone is up; nothing rolled back). Look on this server:
       grep -H AttachModules $VARLIB/zone/arenas/*/arena.conf
       grep -H -E 'cmd_(money|shop|buy)' $VARLIB/zone/conf/groupdef.dir/default
       grep -v '^;' $VARLIB/zone/conf/groupdef.conf
EOF
  fi
fi

# ---- staging cleanup: keep the 3 newest test-zone-deploy-* beside this stage --------------
parent=$(dirname "$STAGE")
case "$(basename "$STAGE")" in
  test-zone-deploy-*)
    stages=("$parent"/test-zone-deploy-*)
    for ((i = 0; i + 3 < ${#stages[@]}; i++)); do
      d=${stages[$i]}
      if [ "$d" != "$STAGE" ]; then rm -rf -- "$d"; echo "removed old staging folder $d"; fi
    done ;;
esac
echo; echo "done. backup: $BACKUP"
