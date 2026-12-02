#!/bin/bash
# Tests for tools/sync-tutorial-vectors.sh: it must only ever copy into a dare-client task worktree.
# Throwaway git repos stand in for client checkouts; HOME points at a temp dir holding a fake old clone
# at ~/oss-src/oss-client, which must never be written to.
#   tools/test-sync-tutorial-vectors.sh        (exit 0 = all cases passed)
set -uo pipefail
REPO=$(cd "$(dirname "$0")/.." && pwd)
SYNC="$REPO/tools/sync-tutorial-vectors.sh"
H=$(mktemp -d "${TMPDIR:-/tmp}/sync-vectors-test.XXXXXX")
trap 'rm -rf "$H"' EXIT
export HOME="$H/home" GIT_CONFIG_NOSYSTEM=1 GIT_AUTHOR_NAME=t GIT_AUTHOR_EMAIL=t@t GIT_COMMITTER_NAME=t GIT_COMMITTER_EMAIL=t@t
unset CLIENT_DIR
mkdir -p "$HOME"
fail=0 n=0
FIX=crates/oss-client/tests/fixtures

# client <dir> <branch|detached> [<remote name> <url>]...  — a git checkout shaped like dare-client
client() {
  local d=$1 b=$2; shift 2
  mkdir -p "$d/crates/oss-client"
  git -C "$d" init -q -b main
  touch "$d/crates/oss-client/Cargo.toml"
  git -C "$d" add -A && git -C "$d" commit -qm init
  while [ $# -gt 0 ]; do git -C "$d" remote add "$1" "$2"; shift 2; done
  if [ "$b" = detached ]; then git -C "$d" checkout -q --detach
  elif [ "$b" != main ]; then git -C "$d" checkout -q -b "$b"; fi
}

# expect <ok|refused> <name> <message regex or ''> <cmd...>
expect() {
  local want=$1 name=$2 msg=$3; shift 3
  n=$((n+1))
  local out rc
  out=$("$@" 2>&1); rc=$?
  if [ "$want" = ok ] && [ $rc -ne 0 ]; then echo "FAIL $name: exit $rc: $out"; fail=1; return; fi
  if [ "$want" = refused ] && [ $rc -eq 0 ]; then echo "FAIL $name: should refuse, got: $out"; fail=1; return; fi
  if [ -n "$msg" ] && ! grep -Eq "$msg" <<<"$out"; then echo "FAIL $name: output lacks /$msg/: $out"; fail=1; return; fi
  echo "ok   $name"
}

# nothing copied into <dir>
untouched() { n=$((n+1)); if [ -e "$1/$FIX" ]; then echo "FAIL $2: wrote into $1"; fail=1; else echo "ok   $2"; fi; }

GOOD=https://github.com/subspace-foundation/dare-client.git
OLD="$HOME/oss-src/oss-client"
client "$OLD" netcode-precision origin https://github.com/DangerMouseUK/oss-client dare https://github.com/pioneermushrooms/dare-client.git

expect refused "no argument, no CLIENT_DIR: usage" 'usage' bash "$SYNC"
untouched "$OLD" "no argument: old clone untouched"
expect refused "old clone (non-task branch) named explicitly" 'branch' bash "$SYNC" "$OLD"
untouched "$OLD" "old clone named: untouched"

mkdir -p "$H/plain/crates/oss-client"
expect refused "not a git checkout" 'git' bash "$SYNC" "$H/plain"
untouched "$H/plain" "not a git checkout: untouched"

client "$H/other" t/1-x origin https://github.com/someone/other-client.git
expect refused "remote is not dare-client" 'dare-client' bash "$SYNC" "$H/other"
untouched "$H/other" "wrong remote: untouched"

client "$H/lookalike" t/1-x origin https://github.com/evil/dare-client-fork.git
expect refused "remote merely contains dare-client" 'dare-client' bash "$SYNC" "$H/lookalike"

client "$H/onmain" main origin "$GOOD"
expect refused "dare-client on main" 'branch' bash "$SYNC" "$H/onmain"
untouched "$H/onmain" "on main: untouched"

client "$H/deploy" detached dare "$GOOD"
expect refused "detached HEAD (deploy checkout)" 'branch' bash "$SYNC" "$H/deploy"
untouched "$H/deploy" "detached: untouched"

client "$H/wt" t/12-tutorial dare git@github.com:pioneermushrooms/dare-client.git
expect refused "subfolder of a valid worktree" 'top' bash "$SYNC" "$H/wt/crates"
untouched "$H/wt" "subfolder: untouched"

mkdir -p "$H/wt/$FIX/tutorial"; echo '{}' > "$H/wt/$FIX/tutorial/stale-vector.json"
expect ok "task worktree with dare-client remote (argument)" 'copied' bash "$SYNC" "$H/wt"
n=$((n+1))
if [ -f "$H/wt/$FIX/tutorial/script.json" ] && [ -f "$H/wt/$FIX/tutorial/flag-home.json" ] \
   && [ ! -e "$H/wt/$FIX/tutorial/stale-vector.json" ] && [ -f "$H/wt/$FIX/training/training.lvl" ] \
   && [ -f "$H/wt/$FIX/training/settings.json" ]; then echo "ok   fixtures copied, stale vector removed"
else echo "FAIL fixtures not copied as expected: $(cd "$H/wt/$FIX" 2>/dev/null && find . -type f | sort | tr '\n' ' ')"; fail=1; fi

client "$H/wt2" t/13-x origin https://github.com/subspace-foundation/dare-client
expect ok "task worktree via CLIENT_DIR" 'copied' env CLIENT_DIR="$H/wt2" bash "$SYNC"

untouched "$OLD" "old clone untouched at the end"
echo "$n checks, $([ $fail -eq 0 ] && echo all passed || echo FAILURES)"
exit $fail
