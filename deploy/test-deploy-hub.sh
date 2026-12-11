#!/bin/bash
# Test harness for deploy/deploy-hub.sh and deploy/install-hub.sh. No server, no network, no root:
# throwaway git repos stand in for subspace-foundation/website (a fake dist/ instead of build.py) and
# dare-zone's origin, temp dirs for the server, a fake ssh runs the server side locally, a fake gh
# answers the CI gate, and a REAL Caddy on loopback plays the server's Caddy (its site block is
# `http://subspacefoundation.com:<port>`), so the routes and headers are checked for real.
#   deploy/test-deploy-hub.sh        (exit 0 = all cases passed; needs caddy on PATH)
set -uo pipefail
REPO=$(cd "$(dirname "$0")/.." && pwd)
command -v caddy >/dev/null || { echo "test-deploy-hub.sh needs caddy on PATH (brew install caddy / apt-get install caddy)" >&2; exit 1; }
H=$(mktemp -d "${TMPDIR:-/tmp}/hub-test.XXXXXX")
SRV=$H/server
export FAKE=$H/fake
mkdir -p "$SRV"/{www/foundation,etc,root,lock,srv/site-service} "$FAKE" "$H/stubs" "$H/ci"
fail=0 n=0
port() { python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1])'; }
PORT=$(port) APORT=$(port)
HOSTLINE="http://subspacefoundation.com:$PORT"
cleanup() { caddy stop --address "127.0.0.1:$APORT" >/dev/null 2>&1; rm -rf "$H"; }
trap cleanup EXIT

# ---- the server: the Foundation site and its Caddyfile (a site-wide CSP of its own) ----------
echo '<h1>the old front page</h1>' > "$SRV/www/foundation/index.html"
echo '<h1>fly in Wormhole</h1>' > "$SRV/www/foundation/fly.html"
echo '// the zone plugin arenas.js' > "$SRV/www/foundation/arenas.js"
echo '<h1>the features page</h1>' > "$SRV/www/foundation/features.html"
echo '<h1>the Dare foundry page</h1>' > "$SRV/www/foundation/foundry.html"
echo '// the site features.js' > "$SRV/www/foundation/features.js"
echo 'body{}' > "$SRV/www/foundation/style.css"
mkdir -p "$SRV/etc/caddy.d"
printf 'http://imported.example.org:%s {\n\trespond "imported" 200\n}\n' "$PORT" > "$SRV/etc/caddy.d/imported.caddy"
cat > "$SRV/etc/Caddyfile" <<EOF
{
	admin 127.0.0.1:$APORT
	auto_https off
}

# a snippet and a file import: the admin pages check follows both
(hubtest_common) {
	header X-Test-Snippet 1
}
import $SRV/etc/caddy.d/*.caddy

$HOSTLINE {
	root * $SRV/www/foundation
	header Content-Security-Policy "default-src 'self'; style-src 'self' 'unsafe-inline'"
	handle /arena/* {
		respond "arena pages" 200
	}
	handle /account/* {
		respond "account pages" 200
	}
	file_server
}

# another site on the server, with a handle_errors of its own: not the Hub's business
http://other.example.org:$PORT {
	import hubtest_common
	handle_errors {
		respond "other site's error" 404
	}
	respond "other site" 200
}
EOF
cp "$SRV/etc/Caddyfile" "$H/Caddyfile.orig"
# the site service's settings, as installed (invented values), without the admin settings yet
# (no final newline: the deploy must not join its first line to the last one)
printf 'SITE_DATABASE=/var/lib/site-service/site.db\nSITE_LISTEN=127.0.0.1:8090' > "$SRV/etc/site-service.env"
cp "$SRV/etc/site-service.env" "$H/site-service.env.orig"
AP=$SRV/srv/site-service/admin-pages
caddy start --config "$SRV/etc/Caddyfile" --adapter caddyfile >/dev/null 2>&1 || { echo "could not start caddy" >&2; exit 1; }

# ---- stubs (server side): systemctl drives the real Caddy
cat > "$H/stubs/systemctl" <<S
#!/bin/bash
echo "systemctl \$*" >> "\$FAKE/calls"
case "\$1" in
  is-active) echo active ;;
  reload) [ ! -e "\$FAKE/reload-fails" ] || exit 1
    caddy reload --config "$SRV/etc/Caddyfile" --adapter caddyfile --address 127.0.0.1:$APORT >/dev/null 2>&1 ;;
esac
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
# date: the real one, unless $FAKE/date-epoch holds a time to stay at (two deploys in the same second)
cat > "$H/stubs/date" <<'S'
#!/bin/bash
[ -f "$FAKE/date-epoch" ] || { PATH=${PATH#*/stubs:} exec date "$@"; }
exec python3 -c 'import sys, time; f = [a for a in sys.argv[2:] if a.startswith("+")]; print(time.strftime(f[0][1:] if f else "%c", time.gmtime(int(sys.argv[1]))))' "$(cat "$FAKE/date-epoch")" "$@"
S
chmod +x "$H/stubs/"*
SRVENV="PATH=$H/stubs:\$PATH TMPDIR=$H/srvtmp DEPLOY_LOCK_FILE=$SRV/lock/deploy.lock HUB=$SRV/www/hub SITE=$SRV/www/foundation \
CADDYFILE=$SRV/etc/Caddyfile BACKUP_ROOT=$SRV/root SITE_HOST=$HOSTLINE HUB_URL=$HOSTLINE HUB_RESOLVE=subspacefoundation.com:$PORT:127.0.0.1 \
SITE_ENV=$SRV/etc/site-service.env ADMIN_PAGES=$AP ADMINS_FILE=$SRV/etc/site-service.admins ADMIN_OWNER=$(id -un):$(id -gn) HUB_KEEP_BACKUPS=3"
cat > "$H/fakessh" <<EOF
#!/bin/bash
shift   # host
export $SRVENV
mkdir -p "\$TMPDIR"
exec bash -c "\$1"
EOF
chmod +x "$H/fakessh"

# fake GitHub: ci passed, unless $H/ci/<sha> says otherwise
printf 'ci\tsuccess\n' > "$H/ci/default"
cat > "$H/fakegh" <<EOF
#!/bin/bash
p=\$2; sha=\${p#*/commits/}; sha=\${sha%%/*}
case \$p in */status) exit 0 ;; esac
f="$H/ci/\$sha"; [ -f "\$f" ] || f="$H/ci/default"; cat "\$f"
EOF
chmod +x "$H/fakegh"

# ---- repos: dare-zone's origin (the routes) and the website (a fake dist/) --------------------
mkrepo() { git init -q --bare "$H/origin/$1.git" && git clone -q "$H/origin/$1.git" "$H/src/$1" 2>/dev/null &&
  git -C "$H/src/$1" config user.email t@example.invalid && git -C "$H/src/$1" config user.name t &&
  git -C "$H/src/$1" checkout -q -b main; }
push() { git -C "$H/src/$1" add -A && git -C "$H/src/$1" commit -qm "$2" && git -C "$H/src/$1" push -q origin "${3:-main}"; git -C "$H/src/$1" rev-parse HEAD; }
mkdir -p "$H/origin" "$H/src"
mkrepo dare-zone; D=$H/src/dare-zone; mkdir -p "$D/deploy"
cp "$REPO/deploy/hub.caddy" "$REPO/deploy/install-hub.sh" "$D/deploy/"; DZ1=$(push dare-zone routes)
mkrepo website; W=$H/src/website; X=$W/dist-src
mkdir -p "$X/packs/example.alpha" "$X/packs/files" "$X/create" "$X/docs" "$X/static" "$W/deploy"
CSP=$(sed -n 's/^[[:space:]]*header @site Content-Security-Policy "\(.*\)"$/\1/p' "$REPO/deploy/hub.caddy" | head -n 1)
CREATE_CSP=$(sed -n 's/^[[:space:]]*header @create Content-Security-Policy "\(.*\)"$/\1/p' "$REPO/deploy/hub.caddy" | head -n 1)
[ -n "$CSP" ] && [ -n "$CREATE_CSP" ] && [ "$CSP" != "$CREATE_CSP" ] || { echo "hub.caddy should set a site CSP and another for /create/*" >&2; exit 1; }
# the website's snippet, as website#213 writes it: the site's policy, and /create/*'s
printf 'hub.example.org {\n\t@site not path /create/*\n\theader @site Content-Security-Policy "%s"\n\t@create path /create/*\n\theader @create Content-Security-Policy "%s"\n}\n' "$CSP" "$CREATE_CSP" > "$W/deploy/Caddyfile.snippet"
echo '<h1>Hub v1</h1><a href="https://subspacefoundation.com/fly.html">Play</a>' > "$X/index.html"
echo '<h1>Not here</h1>' > "$X/404.html"
echo '<h1>Packs</h1>' > "$X/packs/index.html"
echo '<h1>Alpha</h1>' > "$X/packs/example.alpha/index.html"
printf 'PK\003\004fake zip' > "$X/packs/files/example.alpha-1.0.0.zip"
echo '<h1>Create</h1>' > "$X/create/index.html"
mkdir -p "$X/create/client"; echo '// the browser client' > "$X/create/client/oss_client.js"
echo '<h1>Docs</h1>' > "$X/docs/index.html"
echo 'body{color:#eee}' > "$X/static/site.css"
# the private admin page: in the repo, never in the build (dist-src)
mkdir -p "$W/admin-pages"
GUIDE_LINE='<p>Invented admin guide text, long enough to be looked for in the build.</p>'
printf '<h2>Running the site</h2>\n%s\n' "$GUIDE_LINE" > "$W/admin-pages/running-the-site.html"
# oss-pack: the website pins an oss-client commit, which pins an oss-core commit
mkrepo oss-core; echo core > "$H/src/oss-core/README"; CORE1=$(push oss-core core)
mkrepo oss-client; printf '# the oss-core commit\n%s\n' "$CORE1" > "$H/src/oss-client/oss-core.rev"; CLIENT1=$(push oss-client client)
printf '[oss_pack]\nrepo = "https://example.invalid/oss-client"\nrev = "%s"\n' "$CLIENT1" > "$W/sources.toml"
WEB1=$(push website "hub v1")

export DEPLOY_SSH=$H/fakessh DEPLOY_HOST=fake DEPLOY_LOCK_FILE=$SRV/lock/deploy.lock DEPLOY_BACKUP_ROOT=$SRV/root \
  DEPLOY_LOCK_WAIT=5 DEPLOY_GH=$H/fakegh HUB_SOURCE_URL=$H/origin/website.git HUB_DARE_DIR=$D HUB_DIR=$SRV/www/hub \
  HUB_BUILD_CMD='cp -R "$1/dist-src" "$2" && "$OSS_PACK" >> "$FAKE/oss-pack-used" && { [ -z "$CLASSIC_TILESETS" ] || { echo "$CLASSIC_TILESETS" >> "$FAKE/classic-used"; [ -e "$FAKE/classic-dropped" ] || { mkdir -p "$2/create/tiles" && cp -R "$CLASSIC_TILESETS" "$2/create/tiles/classic"; }; }; }' \
  HUB_OSS_CLIENT_URL=$H/origin/oss-client.git HUB_OSS_CORE_URL=$H/origin/oss-core.git HUB_OSS_PACK_CACHE=$H/oss-pack-cache \
  HUB_OSS_PACK_BUILD_CMD='printf "#!/bin/sh\necho pinned oss-pack %s %s\n" "$(basename "$1")" "$(cat "$1/oss-core.rev" | tail -n 1)" > "$2" && chmod +x "$2" && echo built >> "$FAKE/oss-pack-builds"'
# a stale oss-pack on the PATH and in OSS_PACK: never used
mkdir -p "$H/stale"; printf '#!/bin/sh\necho stale oss-pack\n' > "$H/stale/oss-pack"; chmod +x "$H/stale/oss-pack"
export OSS_PACK=$H/stale/oss-pack PATH=$H/stale:$PATH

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
get() { curl -s --max-time 5 --resolve "subspacefoundation.com:$PORT:127.0.0.1" "$HOSTLINE$1"; }
code() { curl -s -o /dev/null -w '%{http_code}' --max-time 5 --resolve "subspacefoundation.com:$PORT:127.0.0.1" "$HOSTLINE$1"; }
hdr() { curl -s -D - -o /dev/null --max-time 5 --resolve "subspacefoundation.com:$PORT:127.0.0.1" "$HOSTLINE$2" | tr -d '\r' | awk -v n="$(printf '%s' "$1" | tr 'A-Z' 'a-z')" 'index(tolower($0), n ": ") == 1 { print substr($0, length(n) + 3); exit }'; }
csp() { curl -s -D - -o /dev/null --max-time 5 --resolve "subspacefoundation.com:$PORT:127.0.0.1" "$HOSTLINE$1" | tr -d '\r' | sed -n 's/^[Cc]ontent-[Ss]ecurity-[Pp]olicy: //p'; }
# the Caddyfile without the Hub's block equals the original
outside_same() { diff <(awk '/^\t# BEGIN foundation-hub/ { s = 1; next } s && /^\t# END foundation-hub$/ { s = 0; next } !s' "$SRV/etc/Caddyfile") "$H/Caddyfile.orig" >/dev/null; }
nblocks() { grep -c '^	# BEGIN foundation-hub' "$SRV/etc/Caddyfile"; }
srv_snapshot() { (cd "$SRV" && find . -type f -not -path './lock/*' | sort | xargs cat | shasum -a 256); }
DH=("$REPO/deploy/deploy-hub.sh")

echo "## refusals before anything changes"
before=$(srv_snapshot)
expect refused "say who deploys" "no --by"                                    -- "${DH[@]}" "$WEB1"
expect refused "usage:" "a short sha"                                         -- "${DH[@]}" --by t1 "${WEB1:0:7}"
expect ok "DRY RUN: the checks pass" "dry run passes"                         -- "${DH[@]}" --by t1 --dry-run "$WEB1"
check "dry run names the website and dare-zone commits" 'grep -q "$WEB1" <<<"$LAST_OUT" && grep -q "$DZ1" <<<"$LAST_OUT"'
check "dry run names the pinned oss-pack, builds nothing and never uses the stale one" 'grep -q "oss-pack: oss-client $CLIENT1, oss-core $CORE1" <<<"$LAST_OUT" && grep -q "OSS_PACK is set but not used" <<<"$LAST_OUT" && [ ! -e "$FAKE/oss-pack-builds" ] && [ ! -e "$FAKE/oss-pack-used" ]'
check "dry run names the admin pages and where they go" 'grep -q "running-the-site.html" <<<"$LAST_OUT" && grep -q "SITE_ADMIN_PAGES" <<<"$LAST_OUT" && grep -q "never" <<<"$LAST_OUT"'
mv "$W/sources.toml" "$H/sources.toml.keep"; NOPIN=$(push website "no oss-pack pin")
expect refused "pins no oss-pack" "a website commit that pins no oss-pack"     -- "${DH[@]}" --by t1 --dry-run "$NOPIN"
printf '[oss_pack]\nrev = "%s"\n' "$(printf '%040d' 0)" > "$W/sources.toml"; BADPIN=$(push website "a pin oss-client lacks")
expect refused "is not in" "an oss-pack pin oss-client doesn't have"          -- "${DH[@]}" --by t1 --dry-run "$BADPIN"
mv "$H/sources.toml.keep" "$W/sources.toml"; push website "the pin back" >/dev/null
git -C "$W" switch -q -c side; echo side > "$W/side"; SIDE=$(push website side side); git -C "$W" switch -q main
expect refused "is not on origin's integration branch" "a commit not on website main" -- "${DH[@]}" --by t1 --dry-run "$SIDE"
printf 'ci\tfailure\n' > "$H/ci/$WEB1"
expect refused "CI check 'ci' did not pass" "a commit whose CI failed"         -- "${DH[@]}" --by t1 --dry-run "$WEB1"
printf 'ci\tpending\n' > "$H/ci/$WEB1"
expect refused "still running" "a commit whose CI is still running"           -- "${DH[@]}" --by t1 --dry-run "$WEB1"
rm "$H/ci/$WEB1"
sed -i.bak "s/form-action 'self'/form-action *;/" "$W/deploy/Caddyfile.snippet"; rm -f "$W/deploy/Caddyfile.snippet.bak"
WEBCSP=$(push website "another CSP")
expect refused "bring them together through reviewed PRs" "a website whose CSP differs from hub.caddy" -- "${DH[@]}" --by t1 --dry-run "$WEBCSP"
git -C "$W" checkout -q HEAD~1 -- deploy/Caddyfile.snippet; push website "the Hub's CSP again" >/dev/null
sed -i.bak "/@create Content-Security-Policy/s/ 'wasm-unsafe-eval'//" "$W/deploy/Caddyfile.snippet"; rm -f "$W/deploy/Caddyfile.snippet.bak"
WEBCREATE=$(push website "another CSP for /create/*")
expect refused "for /create/\*," "a website whose /create/* CSP differs from hub.caddy's" -- "${DH[@]}" --by t1 --dry-run "$WEBCREATE"
sed -i.bak "/@create/d" "$W/deploy/Caddyfile.snippet"; rm -f "$W/deploy/Caddyfile.snippet.bak"
WEBNOCREATE=$(push website "no CSP for /create/*")
expect refused 'Content-Security-Policy "none"' "a website that sets no CSP for /create/*" -- "${DH[@]}" --by t1 --dry-run "$WEBNOCREATE"
git -C "$W" checkout -q HEAD~2 -- deploy/Caddyfile.snippet; WEB2=$(push website "both CSPs again")
sed -i.bak "/header @create Content-Security-Policy/d" "$D/deploy/hub.caddy"; rm -f "$D/deploy/hub.caddy.bak"; push dare-zone "no /create/* CSP" >/dev/null
expect refused "sets no Content-Security-Policy for /create/" "a hub.caddy that sets no CSP for /create/*" -- "${DH[@]}" --by t1 --dry-run "$WEB2"
sed -i.bak "/header @site Content-Security-Policy/d" "$D/deploy/hub.caddy"; rm -f "$D/deploy/hub.caddy.bak"; push dare-zone "no site CSP (the 404 page's left)" >/dev/null
expect refused "sets no Content-Security-Policy for the site" "a hub.caddy that sets no site CSP, only the 404 page's" -- "${DH[@]}" --by t1 --dry-run "$WEB2"
cp "$REPO/deploy/hub.caddy" "$D/deploy/"; DZ1=$(push dare-zone "the routes again")
expect ok "DRY RUN: the checks pass" "both CSPs the same again"                -- "${DH[@]}" --by t1 --dry-run "$WEB2"
expect refused "no live record" "no record and no --first-deploy"             -- "${DH[@]}" --by t1 "$WEB2"
check "nothing changed on the server" '[ "$(srv_snapshot)" = "$before" ] && [ ! -e "$SRV/www/hub" ] && [ "$(get /)" = "<h1>the old front page</h1>" ]'

echo "## installer refusals"
mkdir -p "$H/st/hub" "$H/st/deploy"; cp -R "$X/." "$H/st/hub/"; cp "$REPO/deploy/hub.caddy" "$H/st/deploy/"
# (the server's settings, for the installer's own checks; DEPLOY_LOCK_CHECK=0 stands in for the lock)
ih() { env "PATH=$H/stubs:$PATH" DEPLOY_LOCK_CHECK=0 HUB="$SRV/www/hub" SITE="$SRV/www/foundation" CADDYFILE="$SRV/etc/Caddyfile" \
  BACKUP_ROOT="$SRV/root" SITE_HOST="$HOSTLINE" HUB_URL="$HOSTLINE" HUB_RESOLVE="subspacefoundation.com:$PORT:127.0.0.1" \
  SITE_ENV="$H/no-env" ADMIN_PAGES="$AP" ADMINS_FILE="$H/no-admins" ADMIN_OWNER="$(id -un):$(id -gn)" "$@" bash "$REPO/deploy/install-hub.sh" "$H/st"; }  # ih [VAR=value...]
expect refused "no admin-pages folder in the stage" "a stage without its admin-pages folder" -- ih
for k in 0 x -1 2.5; do
  expect refused "HUB_KEEP_BACKUPS must be a whole number of 1 or more" "HUB_KEEP_BACKUPS='$k'" -- ih HUB_KEEP_BACKUPS="$k"
done
mkdir -p "$H/st/admin-pages"; echo x > "$H/st/admin-pages/Bad_Name.html"
expect refused "is not named" "an admin page with a name the site service would never serve" -- ih
rm "$H/st/admin-pages/Bad_Name.html"; ln -s /etc/passwd "$H/st/admin-pages/link.html"
expect refused "folders or symlinks" "an admin page that is a symlink" -- ih
rm "$H/st/admin-pages/link.html"; cp "$W/admin-pages/running-the-site.html" "$H/st/admin-pages/"
printf 'SITE_ADMIN_PAGES="%s"\n' "$SRV/www/hub/private" > "$H/env-in-hub"
expect refused "is inside .*www/hub (the Hub)" "an admin pages folder inside the Hub (quoted in the env file)" -- ih SITE_ENV="$H/env-in-hub"
expect refused "inside .*www/foundation" "an admin pages folder under another root in the Caddyfile" -- ih ADMIN_PAGES="$SRV/www/foundation/x"
expect refused "inside" "the same, spelled with //" -- ih ADMIN_PAGES="$SRV/www//foundation/x"
expect refused "inside" "the Hub's folder, spelled with /./" -- ih ADMIN_PAGES="$SRV/www/./hub/x"
ln -s "$SRV/www/foundation" "$H/sneaky"
expect refused "inside" "a served folder reached through a symlinked parent" -- ih ADMIN_PAGES="$H/sneaky/x"
expect refused "holds" "a folder that holds a served folder" -- ih ADMIN_PAGES="$SRV/www"
{ cat "$SRV/etc/Caddyfile"; printf 'http://m.example.org:%s {\n\t@m path /m/*\n\troot @m %s\n\tfile_server\n}\n' "$PORT" "$H/matched"; } > "$H/Caddyfile.matcher"
expect refused "inside .*matched" "a root with a matcher (the path is the last field)" -- ih CADDYFILE="$H/Caddyfile.matcher" ADMIN_PAGES="$H/matched/x"
mkdir -p "$H/more"; printf 'http://more.example.org:%s {\n\troot * %s\n\tfile_server\n}\n' "$PORT" "$H/imported" > "$H/more/a.caddy"
{ cat "$SRV/etc/Caddyfile"; echo "import $H/more/*.caddy"; } > "$H/Caddyfile.import"
expect refused "inside .*imported" "a root in an imported file" -- ih CADDYFILE="$H/Caddyfile.import" ADMIN_PAGES="$H/imported/x"
{ cat "$SRV/etc/Caddyfile"; echo "import no-such-snippet"; } > "$H/Caddyfile.unknown"
expect refused "cannot follow .import no-such-snippet" "an import it cannot follow (fails closed)" -- ih CADDYFILE="$H/Caddyfile.unknown"
mkdir -p "$H/st/hub/newthing" "$H/st/hub/other"; echo x > "$H/st/hub/newthing/index.html"
expect refused "does not route the Hub's folder(s) newthing/ other/" "a staged Hub folder hub.caddy does not route" -- ih
rm -rf "$H/st/hub/newthing" "$H/st/hub/other"
expect refused "no deploy holds" "install-hub.sh without the deploy lock"     -- env "PATH=$H/stubs:$PATH" DEPLOY_LOCK_FILE="$SRV/lock/deploy.lock" bash "$REPO/deploy/install-hub.sh" "$H/st"
rm "$H/st/hub/docs/index.html"
expect refused "the staged Hub has no docs/index.html" "a Hub without its docs page" -- env DEPLOY_LOCK_CHECK=0 bash "$REPO/deploy/install-hub.sh" "$H/st"
check "and nothing changed" '[ "$(srv_snapshot)" = "$before" ] && [ ! -e "$SRV/www/hub" ] && [ ! -e "$AP" ]'

echo "## first deploy"
expect ok "The Hub is the front page" "--first-deploy installs the Hub"       -- "${DH[@]}" --by t2 --first-deploy "$WEB2"
check "/ is the Hub, with the Hub's CSP"                  '[ "$(get /)" = "$(cat "$X/index.html")" ] && [ "$(csp /)" = "$CSP" ]'
check "/create/ has the /create/* CSP (wasm-unsafe-eval); / and /docs/ don't" '[ "$(csp /create/)" = "$CREATE_CSP" ] && [ "$(csp /docs/)" = "$CSP" ] && [ "$(csp /)" = "$CSP" ]'
check "the live stage's client under /create/client/ is revalidated, with the /create/* CSP" '[ "$(get /create/client/oss_client.js)" = "// the browser client" ] && [ "$(hdr Cache-Control /create/client/oss_client.js)" = no-cache ] && [ "$(csp /create/client/oss_client.js)" = "$CREATE_CSP" ] && [ -z "$(hdr Cache-Control /create/)" ]'
check "/packs/, a pack page, its zip, /create/, /docs/, /static/ are the Hub's" '[ "$(get /packs/)" = "<h1>Packs</h1>" ] && [ "$(get /packs/example.alpha/)" = "<h1>Alpha</h1>" ] && [ "$(code /packs/files/example.alpha-1.0.0.zip)" = 200 ] && [ "$(get /create/)" = "<h1>Create</h1>" ] && [ "$(get /docs/)" = "<h1>Docs</h1>" ] && [ "$(get /static/site.css)" = "body{color:#eee}" ]'
check "/fly.html and /style.css stay the Foundation site's, with its own CSP" '[ "$(get /fly.html)" = "<h1>fly in Wormhole</h1>" ] && [ "$(get /style.css)" = "body{}" ] && [ "$(csp /fly.html)" != "$CSP" ]'
check "/arena/ and /account/ still answer"                '[ "$(get /arena/x)" = "arena pages" ] && [ "$(get /account/signup)" = "account pages" ]'
check "a missing page gets the Hub's 404 page, as a 404" '[ "$(code /nope.html)" = 404 ] && [ "$(get /nope.html)" = "<h1>Not here</h1>" ]'
check "the 404 page has all the Hub's headers" '[ "$(csp /nope.html)" = "$CSP" ] && [ "$(hdr X-Content-Type-Options /nope.html)" = nosniff ] && [ "$(hdr X-Frame-Options /nope.html)" = DENY ] && [ "$(hdr Referrer-Policy /nope.html)" = strict-origin-when-cross-origin ] && [ "$(hdr Permissions-Policy /nope.html)" = "camera=(), microphone=(), geolocation=()" ]'
check "so do the Hub's other pages" '[ "$(hdr X-Frame-Options /packs/)" = DENY ] && [ "$(hdr Referrer-Policy /)" = strict-origin-when-cross-origin ] && [ "$(hdr Permissions-Policy /docs/)" = "camera=(), microphone=(), geolocation=()" ]'
check "another site's handle_errors didn't stop the deploy, and still answers" '[ "$(curl -s --max-time 5 --resolve "other.example.org:$PORT:127.0.0.1" "http://other.example.org:$PORT/")" = "other site" ]'
check "one marked block, nothing else in the Caddyfile changed" '[ "$(nblocks)" = 1 ] && outside_same'
check "the record: website commit, by, hub part, file hashes" '[ "$(field "$SRV/www/hub/DEPLOYED.json" commit)" = "$WEB2" ] && [ "$(field "$SRV/www/hub/DEPLOYED.json" by)" = t2 ] && grep -q "\"hub\"" "$SRV/www/hub/DEPLOYED.json" && grep -q "index.html" "$SRV/www/hub/DEPLOYED.json"'
check "deploy.json names the dare-zone commit of the routes" 'grep -q "$DZ1" "$SRV/www/hub/deploy.json"'
check "the build used the pinned oss-pack, built once from oss-client with its oss-core pin" '[ "$(tail -n 1 "$FAKE/oss-pack-used")" = "pinned oss-pack oss-client $CORE1" ] && [ "$(grep -c built "$FAKE/oss-pack-builds")" = 1 ]'
check "deploy.json names the oss-pack pins" 'python3 -c "import json,sys; o=json.load(open(sys.argv[1]))[\"oss_pack\"]; sys.exit(not (o[\"oss_client_commit\"]==sys.argv[2] and o[\"oss_core_commit\"]==sys.argv[3]))" "$SRV/www/hub/deploy.json" "$CLIENT1" "$CORE1"'
check "the backup holds the Caddyfile as it was" 'cmp -s "$(cat "$SRV/root/backup-hub-latest")/Caddyfile" "$H/Caddyfile.orig"'
check "the admin pages are in the site service's folder, as in the website commit" 'cmp -s "$AP/running-the-site.html" "$W/admin-pages/running-the-site.html" && [ "$(ls "$AP")" = running-the-site.html ]'
# (GNU stat first: on Linux `stat -f` is the file system's status and succeeds with other output)
mode() { stat -c %a "$1" 2>/dev/null || stat -f %Lp "$1"; }
check "readable by the owner and its group only (750, 640)" '[ "$(mode "$AP")" = 750 ] && [ "$(mode "$AP/running-the-site.html")" = 640 ]'
check "they are not in the Hub, and the web never serves them" '! grep -rqF "$GUIDE_LINE" "$SRV/www" && [ "$(code /running-the-site.html)" = 404 ] && [ "$(code /admin-pages/running-the-site.html)" = 404 ] && ! get /admin-pages/running-the-site.html | grep -qF "$GUIDE_LINE"'
check "the env file gained SITE_ADMIN_PAGES and SITE_ADMINS, and kept its lines whole" 'grep -qx "SITE_ADMIN_PAGES=$AP" "$SRV/etc/site-service.env" && grep -qx "SITE_ADMINS=$SRV/etc/site-service.admins" "$SRV/etc/site-service.env" && grep -qx "SITE_DATABASE=/var/lib/site-service/site.db" "$SRV/etc/site-service.env" && grep -qx "SITE_LISTEN=127.0.0.1:8090" "$SRV/etc/site-service.env"'
check "the admin list was made empty, never filled" '[ -f "$SRV/etc/site-service.admins" ] && [ ! -s "$SRV/etc/site-service.admins" ]'
check "the deploy says the site service needs one restart, and never restarts it" 'grep -q "systemctl restart site-service" <<<"$LAST_OUT" && ! grep -q "restart site-service" "$FAKE/calls"'
check "the record lists the admin pages: folder and hash" 'python3 -c "import json,sys; a=json.load(open(sys.argv[1]))[\"admin_pages\"]; sys.exit(not (a[\"dir\"]==sys.argv[2] and len(a[\"files\"][\"running-the-site.html\"])==64))" "$SRV/www/hub/DEPLOYED.json" "$AP"'
check "the backup holds the env file as it was" 'cmp -s "$(cat "$SRV/root/backup-hub-latest")/site-service.env" "$H/site-service.env.orig"'
check "and only root can read it: backup folder 700, env copy 600" '[ "$(mode "$(cat "$SRV/root/backup-hub-latest")")" = 700 ] && [ "$(mode "$(cat "$SRV/root/backup-hub-latest")/site-service.env")" = 600 ]'
FIRSTB=$(cat "$SRV/root/backup-hub-latest")
expect refused "--first-deploy, but" "--first-deploy again"                    -- "${DH[@]}" --by t2 --first-deploy "$WEB2"

echo "## redeploy"
check "before the Hub has account pages, /sign-in/ is the Hub's 404" '[ "$(code /sign-in/)" = 404 ] && [ "$(get /sign-in/)" = "<h1>Not here</h1>" ]'
echo '<h1>Hub v3</h1>' > "$X/index.html"
for a in sign-up sign-up/confirm sign-in sign-in/forgot sign-in/reset settings zones download arenas features features/example.feature armory foundry; do mkdir -p "$X/$a"; echo "<h1>$a</h1>" > "$X/$a/index.html"; done
echo 'a bundle' > "$X/features/example.feature/example.feature.zip"
echo "admins v3" > "$SRV/etc/site-service.admins"   # the operator's list
# the operator set SITE_ADMINS empty: it is set, so no second line is added
sed -i.bak 's#^SITE_ADMINS=.*#SITE_ADMINS=#' "$SRV/etc/site-service.env"; rm -f "$SRV/etc/site-service.env.bak"
printf '<h2>Running the site, v3</h2>\n%s\n' "$GUIDE_LINE" > "$W/admin-pages/running-the-site.html"
WEB3=$(push website "hub v3")
expect ok "keeps everything live" "a newer website commit deploys"           -- "${DH[@]}" --by t3 "$WEB3"
check "the same pin reuses the oss-pack it built" '[ "$(grep -c built "$FAKE/oss-pack-builds")" = 1 ] && [ "$(tail -n 1 "$FAKE/oss-pack-used")" = "pinned oss-pack oss-client $CORE1" ] && grep -q "built before, reused" <<<"$LAST_OUT"'
check "SITE_ADMINS, set empty, is left as it is" 'grep -qx "SITE_ADMINS=" "$SRV/etc/site-service.env"'
check "the admin pages are v3's; the env file has each setting once; the admin list is the operator's" 'grep -q "v3" "$AP/running-the-site.html" && [ "$(grep -c "^SITE_ADMIN_PAGES=" "$SRV/etc/site-service.env")" = 1 ] && [ "$(grep -c "^SITE_ADMINS=" "$SRV/etc/site-service.env")" = 1 ] && [ "$(cat "$SRV/etc/site-service.admins")" = "admins v3" ] && ! grep -q "restart site-service" <<<"$LAST_OUT"'
check "the backup holds the admin pages they replaced" '! grep -q v3 "$(cat "$SRV/root/backup-hub-latest")/admin-pages/running-the-site.html"'
check "/ is the new Hub; still one marked block; outside unchanged" '[ "$(get /)" = "<h1>Hub v3</h1>" ] && [ "$(nblocks)" = 1 ] && outside_same'
check "the account pages are the Hub's, with the Hub's CSP" '[ "$(get /sign-up/)" = "<h1>sign-up</h1>" ] && [ "$(get /sign-up/confirm/)" = "<h1>sign-up/confirm</h1>" ] && [ "$(get /sign-in/)" = "<h1>sign-in</h1>" ] && [ "$(get /sign-in/forgot/)" = "<h1>sign-in/forgot</h1>" ] && [ "$(get /sign-in/reset/)" = "<h1>sign-in/reset</h1>" ] && [ "$(get /settings/)" = "<h1>settings</h1>" ] && [ "$(csp /settings/)" = "$CSP" ]'
check "/zones/ (My zones) is the Hub's, with the Hub's CSP" '[ "$(get /zones/)" = "<h1>zones</h1>" ] && [ "$(csp /zones/)" = "$CSP" ]'
check "/armory/ and /foundry/ are the Hub's, with the Hub's CSP" '[ "$(get /armory/)" = "<h1>armory</h1>" ] && [ "$(get /foundry/)" = "<h1>foundry</h1>" ] && [ "$(csp /armory/)" = "$CSP" ] && [ "$(csp /foundry/)" = "$CSP" ]'
check "the route check checked them" 'grep -q "/armory/ .* Hub armory/index.html" <<<"$LAST_OUT" && grep -q "/foundry/ .* Hub foundry/index.html" <<<"$LAST_OUT"'
check "the Dare site's /foundry.html stays the Foundation site's" '[ "$(get /foundry.html)" = "<h1>the Dare foundry page</h1>" ] && [ "$(csp /foundry.html)" != "$CSP" ]'
check "/download/ is the Hub's, with the Hub's CSP" '[ "$(get /download/)" = "<h1>download</h1>" ] && [ "$(csp /download/)" = "$CSP" ]'
check "/arenas/ (the arena directory) is the Hub's, with the Hub's CSP" '[ "$(get /arenas/)" = "<h1>arenas</h1>" ] && [ "$(csp /arenas/)" = "$CSP" ]'
check "/features/ (the feature catalogue), a feature's page and its bundle are the Hub's, with the Hub's CSP" '[ "$(get /features/)" = "<h1>features</h1>" ] && [ "$(csp /features/)" = "$CSP" ] && [ "$(get /features/example.feature/)" = "<h1>features/example.feature</h1>" ] && [ "$(get /features/example.feature/example.feature.zip)" = "a bundle" ]'
check "/features.html and /features.js stay the Foundation site's" '[ "$(get /features.html)" = "<h1>the features page</h1>" ] && [ "$(get /features.js)" = "// the site features.js" ] && [ "$(csp /features.js)" != "$CSP" ]'
check "/arena/ (singular) and /arenas.js stay the Foundation site's" '[ "$(get /arena/x)" = "arena pages" ] && [ "$(get /arenas.js)" = "// the zone plugin arenas.js" ] && [ "$(csp /arenas.js)" != "$CSP" ]'
check "/account/ is still the zone plugin's" '[ "$(get /account/signup)" = "account pages" ] && [ "$(get /account/verify)" = "account pages" ]'
check "the backup holds the Hub it replaced" '[ "$(cat "$(cat "$SRV/root/backup-hub-latest")/hub/index.html")" = "$(git -C "$W" show "$WEB2:dist-src/index.html")" ]'
expect refused "DROP these live commits" "an older website commit"            -- "${DH[@]}" --by t3 "$WEB2"
echo hand > "$SRV/www/hub/index.html"
expect refused "changed since the last recorded deploy" "a Hub file changed by hand" -- "${DH[@]}" --by t3 "$WEB3"
git -C "$W" show "$WEB3:dist-src/index.html" > "$SRV/www/hub/index.html"
echo hand > "$AP/running-the-site.html"
expect refused "admin pages in .* changed since the last recorded deploy" "an admin page changed by hand" -- "${DH[@]}" --by t3 "$WEB3"
git -C "$W" show "$WEB3:admin-pages/running-the-site.html" > "$AP/running-the-site.html"

echo "## failures roll back"
cp "$SRV/etc/Caddyfile" "$H/Caddyfile.v3"; cp -R "$SRV/www/hub" "$H/hub.v3"; cp -R "$AP" "$H/ap.v3"; cp "$SRV/etc/site-service.env" "$H/env.v3"
echo '<h1>Hub v4</h1>' > "$X/index.html"; printf '<h2>v4</h2>\n%s\n' "$GUIDE_LINE" > "$W/admin-pages/running-the-site.html"; WEB4=$(push website "hub v4")
# a Caddyfile without the Hub's routes (so the failed deploy really changes it), then Caddy won't reload
cp "$H/Caddyfile.orig" "$SRV/etc/Caddyfile"; PATH=$H/stubs:$PATH systemctl reload caddy
touch "$FAKE/reload-fails"
expect refused "rolling back" "Caddy does not reload"                         -- "${DH[@]}" --by t4 "$WEB4"
rm "$FAKE/reload-fails"
check "the Caddyfile and the Hub are as before, the record too" 'cmp -s "$SRV/etc/Caddyfile" "$H/Caddyfile.orig" && diff -r "$SRV/www/hub" "$H/hub.v3" >/dev/null && [ "$(field "$SRV/www/hub/DEPLOYED.json" commit)" = "$WEB3" ] && [ "$(get /)" = "<h1>the old front page</h1>" ]'
check "so are the admin pages and the env file" 'diff -r "$AP" "$H/ap.v3" >/dev/null && [ ! -e "$AP.new" ] && cmp -s "$SRV/etc/site-service.env" "$H/env.v3"'
cp "$H/Caddyfile.v3" "$SRV/etc/Caddyfile"; PATH=$H/stubs:$PATH systemctl reload caddy
rm "$SRV/www/foundation/fly.html"
expect refused "fly.html is missing" "the Foundation site has no fly.html"     -- "${DH[@]}" --by t4 "$WEB4"
echo '<h1>fly in Wormhole</h1>' > "$SRV/www/foundation/fly.html"
# a Hub build whose 404 page is missing is refused by the build check before the server is contacted
rm "$X/404.html"; WEB5=$(push website "no 404 page")
expect refused "the build has no 404.html" "a build without 404.html"          -- "${DH[@]}" --by t4 "$WEB5"
# a Hub build that ships a top-level folder hub.caddy does not route: refused before the server is contacted
mkdir -p "$X/newthing"; echo '<h1>new</h1>' > "$X/newthing/index.html"; echo '<h1>Not here</h1>' > "$X/404.html"; WEBNR=$(push website "an unrouted folder")
before=$(srv_snapshot)
expect refused "the build ships folder(s) newthing/ that dare-zone's deploy/hub.caddy" "a build with a folder hub.caddy does not route" -- "${DH[@]}" --by t4 "$WEBNR"
check "nothing changed on the server" '[ "$(srv_snapshot)" = "$before" ] && [ "$(code /newthing/)" = 404 ]'
rm -rf "$X/newthing"
echo '<h1>Not here</h1>' > "$X/404.html"; WEB6=$(push website "404 back")
# the site block gains a handle_errors of its own: refused before anything changes
python3 - "$SRV/etc/Caddyfile" <<'PY'
import sys
p = sys.argv[1]; s = open(p).read()
s = s.replace("\tfile_server\n}", "\tfile_server\n\thandle_errors {\n\t\trespond \"err\" 500\n\t}\n}", 1)
open(p, "w").write(s)
PY
cp "$SRV/etc/Caddyfile" "$H/Caddyfile.errs"
expect refused "already has a handle_errors" "a site block with its own handle_errors" -- "${DH[@]}" --by t4 "$WEB6"
check "nothing changed" 'cmp -s "$SRV/etc/Caddyfile" "$H/Caddyfile.errs" && [ "$(get /)" = "<h1>Hub v3</h1>" ]'
cp "$H/Caddyfile.v3" "$SRV/etc/Caddyfile"
# this deploy and the next one (refused, rolled back) start in the same second: each needs a backup of its own
date -u +%s > "$FAKE/date-epoch"
# four backups from one later second, numbered past 9: -10 and -11 are newer than -9, and -8 is the oldest
LATER=$SRV/root/backup-hub-29991231T235959Z
for i in 8 9 10 11; do mkdir "$LATER-$i"; done
expect ok "keeps everything live" "and the deploy goes through once it is gone" -- "${DH[@]}" --by t5 "$WEB6"
check "/ is v4's Hub" '[ "$(get /)" = "<h1>Hub v4</h1>" ] && [ "$(nblocks)" = 1 ] && outside_same'
check "old backups are pruned to HUB_KEEP_BACKUPS (3), the oldest first, -10 after -9; never this deploy's" '[ "$(find "$SRV/root" -maxdepth 1 -type d -name "backup-hub-[0-9]*" | wc -l | tr -d " ")" = 4 ] && [ -d "$(cat "$SRV/root/backup-hub-latest")" ] && [ ! -e "$FIRSTB" ] && [ -d "$LATER-11" ] && [ -d "$LATER-10" ] && [ -d "$LATER-9" ] && [ ! -e "$LATER-8" ]'
rm -rf "$LATER"-*

echo "## a site-wide CSP that is deferred beats the Hub's: the route check sees it and rolls back"
python3 - "$SRV/etc/Caddyfile" <<'PY'
import sys
p = sys.argv[1]; s = open(p).read()
old = "\theader Content-Security-Policy \"default-src 'self'; style-src 'self' 'unsafe-inline'\"\n"
assert s.count(old) == 1
s = s.replace(old, "\theader {\n\t\tdefer\n\t\tContent-Security-Policy \"default-src 'self'\"\n\t}\n")
open(p, "w").write(s)
PY
PATH=$H/stubs:$PATH systemctl reload caddy
cp "$SRV/etc/Caddyfile" "$H/Caddyfile.deferred"; cp -R "$SRV/www/hub" "$H/hub.v4"
echo '<h1>Hub v7</h1>' > "$X/index.html"; WEB7=$(push website "hub v7")
expect refused "route check failed: /:CSP=" "the Hub's pages would go out without the Hub's CSP" -- "${DH[@]}" --by t6 "$WEB7"
check "the Caddyfile and the Hub are as before" 'cmp -s "$SRV/etc/Caddyfile" "$H/Caddyfile.deferred" && diff -r "$SRV/www/hub" "$H/hub.v4" >/dev/null && [ "$(field "$SRV/www/hub/DEPLOYED.json" commit)" = "$WEB6" ]'
rm "$FAKE/date-epoch"

echo "## the admin pages never go out in the public build"
cp "$W/admin-pages/running-the-site.html" "$X/docs/guide.html"; WEB8=$(push website "a build that holds the guide")
expect refused "admin page text, which must never be public: docs/guide.html" "a build holding an admin page's text" -- "${DH[@]}" --by t7 "$WEB8"
check "the guide is still not in the Hub" '! grep -rqF "$GUIDE_LINE" "$SRV/www"'
git -C "$W" rm -q docs/guide.html 2>/dev/null; rm -f "$X/docs/guide.html"
ln -s /etc/hosts "$W/admin-pages/evil.html"; WEB9=$(push website "an admin page that is a symlink")
expect refused "admin-pages/evil.html at .* is not a plain file" "a website whose admin page is a symlink" -- "${DH[@]}" --by t7 "$WEB9"
# the folder itself a symlink, to plain files elsewhere on the deploy machine: refused too
rm "$W/admin-pages/evil.html"; mkdir -p "$H/elsewhere"; cp "$W/admin-pages/running-the-site.html" "$H/elsewhere/"
git -C "$W" rm -rq admin-pages; ln -s "$H/elsewhere" "$W/admin-pages"; WEB10=$(push website "the admin pages folder is a symlink")
expect refused "admin-pages at .* is a symlink, not a folder" "a website whose admin-pages folder is a symlink" -- "${DH[@]}" --by t7 "$WEB10"

echo "## classic tilesets: the website's pin of the private repository"
# (back to a deployable state: the routes' own Caddyfile, and the admin pages a plain folder again)
cp "$H/Caddyfile.v3" "$SRV/etc/Caddyfile"; PATH=$H/stubs:$PATH systemctl reload caddy
git -C "$W" rm -q admin-pages; mkdir -p "$W/admin-pages"; cp "$H/elsewhere/running-the-site.html" "$W/admin-pages/"
check "a website that pins none: the live deploy.json says so" 'python3 -c "import json,sys; sys.exit(json.load(open(sys.argv[1]))[\"classic_tilesets\"] is not None)" "$SRV/www/hub/deploy.json"'
mkrepo classic-tilesets; C=$H/src/classic-tilesets; mkdir -p "$C/2003" "$C/sheets"
printf 'BM an invented original' > "$C/2003/File0001.bmp"
(cd "$C" && "$H/stubs/sha256sum" 2003/File0001.bmp > SHA256SUMS)
printf '{"collection": "Classic community tilesets (rights unverified)", "sheets": [{"id": "fixture"}]}\n' > "$C/sheets/index.json"
printf 'BM an invented made sheet' > "$C/sheets/fixture.bmp"
CT1=$(push classic-tilesets "an original and a made sheet")
export HUB_CLASSIC_TILESETS_URL=$H/origin/classic-tilesets.git
ctpin() { printf '[oss_pack]\nrev = "%s"\n\n[classic_tilesets]\nrepo = "https://example.invalid/classic-tilesets"\nrev = "%s"\npath = "%s"\n' "$CLIENT1" "$1" "${2:-sheets}" > "$W/sources.toml"; }
ctpin "$CT1"; WEBCT=$(push website "pins the classic tilesets")
expect ok "DRY RUN: the checks pass" "a website that pins the classic tilesets: dry run" -- "${DH[@]}" --by t8 --dry-run "$WEBCT"
check "it names the pin, the sheets, and the build flags" 'grep -q "classic tilesets: classic-tilesets $CT1, 1 sheet(s) in sheets" <<<"$LAST_OUT" && grep -q -- "--classic-tilesets <its sheets> --require-classic-tilesets" <<<"$LAST_OUT"'
before=$(srv_snapshot)
expect refused "can't read https://example.invalid/classic-tilesets .* without a prompt" "a classic tilesets repository this machine can't read" -- env HUB_CLASSIC_TILESETS_URL="$H/origin/no-such.git" "${DH[@]}" --by t8 --dry-run "$WEBCT"
ctpin "$(printf '%040d' 0)"; CTBAD=$(push website "a classic pin the repository lacks")
expect refused "classic tilesets commit 0* is not in" "a classic pin the repository doesn't have" -- "${DH[@]}" --by t8 --dry-run "$CTBAD"
ctpin "${CT1:0:7}"; CTSHORT=$(push website "a short classic pin")
expect refused "no full commit" "a classic pin that isn't a full commit" -- "${DH[@]}" --by t8 --dry-run "$CTSHORT"
ctpin "$CT1" "../elsewhere"; CTOUT=$(push website "a classic path outside the repository")
expect refused "must be a folder inside that repository" "a classic path outside the repository" -- "${DH[@]}" --by t8 --dry-run "$CTOUT"
ctpin "$CT1" "none-here"; CTNOIDX=$(push website "a classic path with no made sheets")
expect refused "has no none-here/index.json" "a classic folder with no index.json" -- "${DH[@]}" --by t8 --dry-run "$CTNOIDX"
printf 'BM changed by hand' > "$C/2003/File0001.bmp"; CT2=$(push classic-tilesets "an original changed, its sum not")
ctpin "$CT2"; CTSUM=$(push website "pins a commit whose original changed")
expect refused "don't match its SHA256SUMS: 2003/File0001.bmp" "an original that doesn't match SHA256SUMS" -- "${DH[@]}" --by t8 --dry-run "$CTSUM"
touch "$FAKE/classic-dropped"; ctpin "$CT1"; WEBCT2=$(push website "pins the good commit again")
expect refused "the build has no create/tiles/classic/index.json" "a build that leaves the pinned sheets out" -- "${DH[@]}" --by t8 "$WEBCT2"
rm "$FAKE/classic-dropped"
check "nothing changed on the server" '[ "$(srv_snapshot)" = "$before" ]'
expect ok "keeps everything live" "a website that pins the classic tilesets deploys" -- "${DH[@]}" --by t8 "$WEBCT2"
check "the build got the fetched sheets, and they are served" '[ "$(tail -n 1 "$FAKE/classic-used" | xargs basename)" = sheets ] && [ "$(get /create/tiles/classic/fixture.bmp)" = "BM an invented made sheet" ]'
check "deploy.json names the classic tilesets pin" 'python3 -c "import json,sys; c=json.load(open(sys.argv[1]))[\"classic_tilesets\"]; sys.exit(not (c[\"commit\"]==sys.argv[2] and c[\"path\"]==\"sheets\"))" "$SRV/www/hub/deploy.json" "$CT1"'
unset HUB_CLASSIC_TILESETS_URL

echo
if [ "$fail" = 0 ]; then echo "all $n cases passed"; else echo "FAILED"; fi
exit "$fail"
