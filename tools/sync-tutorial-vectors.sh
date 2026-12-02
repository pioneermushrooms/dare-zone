#!/bin/bash
# Copies the tutorial's shared step vectors (tests/tutorial-vectors/*.json) and the shipped script
# (src/Dare.Arenas/tutorial/script.json) into a dare-client checkout, as the fixtures its Rust port of
# TutorialRun is tested with (crates/oss-client/tests/fixtures/tutorial/), and the training arena's map and
# settings (deploy/arenas/#training/training.lvl and settings.json, written by tools/tutorial-lvz/build.js) as the
# offline training's fixtures (crates/oss-client/tests/fixtures/training/). Run it after changing any of them,
# then run the client's tests and commit the copied files there too. Format: tests/tutorial-vectors/README.md.
#
#   tools/sync-tutorial-vectors.sh <dare-client worktree>     (or set CLIENT_DIR; there is no default)
#
# The target must be the top of a git checkout with a dare-client remote, on a task branch (t/*): your own
# client worktree. Anything else (main, a detached deploy checkout, an old clone on some other branch) is
# refused before anything is written. The fixture folder is made to match exactly: a vector deleted here is
# deleted there.
set -euo pipefail

zone="$(cd "$(dirname "$0")/.." && pwd)"
client="${1:-${CLIENT_DIR:-}}"
[[ -n "$client" ]] || { echo "usage: $0 <dare-client worktree>   (or set CLIENT_DIR; there is no default)" >&2; exit 2; }
refuse() { echo "refusing $client: $*" >&2; exit 1; }
[[ -d "$client" ]] || refuse "no such folder"
client="$(cd "$client" && pwd -P)"
top="$(git -C "$client" rev-parse --show-toplevel 2>/dev/null)" || refuse "not a git checkout"
[[ "$(cd "$top" && pwd -P)" == "$client" ]] || refuse "not the top of its checkout (that is $top)"
[[ -d "$client/crates/oss-client" ]] || refuse "no crates/oss-client, not a dare-client checkout"
git -C "$client" remote -v | grep -Eq '[:/](subspace-foundation|pioneermushrooms)/dare-client(\.git)?/? ' \
  || refuse "no remote points at the dare-client repo"
branch="$(git -C "$client" symbolic-ref -q --short HEAD)" || refuse "detached HEAD; use your own task worktree (branch t/*)"
[[ "$branch" == t/* ]] || refuse "on branch $branch; use your own task worktree (branch t/*)"

dest="$client/crates/oss-client/tests/fixtures/tutorial"
mkdir -p "$dest"
rm -f "$dest"/*.json
cp "$zone"/tests/tutorial-vectors/*.json "$dest/"
cp "$zone/src/Dare.Arenas/tutorial/script.json" "$dest/script.json"
training="$client/crates/oss-client/tests/fixtures/training"
mkdir -p "$training"
cp "$zone/deploy/arenas/#training/training.lvl" "$zone/deploy/arenas/#training/settings.json" "$training/"
echo "copied $(ls "$zone"/tests/tutorial-vectors/*.json | wc -l | tr -d ' ') vectors and script.json to $dest, training.lvl and settings.json to $training"
