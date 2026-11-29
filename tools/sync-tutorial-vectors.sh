#!/bin/bash
# Copies the tutorial's shared step vectors (tests/tutorial-vectors/*.json) and the shipped script
# (src/Dare.Arenas/tutorial/script.json) into a dare-client checkout, as the fixtures its Rust port of
# TutorialRun is tested with (crates/oss-client/tests/fixtures/tutorial/), and the training arena's map and
# settings (deploy/arenas/#training/training.lvl and settings.json, written by tools/tutorial-lvz/build.js) as the
# offline training's fixtures (crates/oss-client/tests/fixtures/training/). Run it after changing any of them,
# then run the client's tests and commit the copied files there too. Format: tests/tutorial-vectors/README.md.
#
#   tools/sync-tutorial-vectors.sh [<dare-client checkout>]   (default: $CLIENT_DIR, else ~/oss-src/oss-client)
#
# The fixture folder is made to match exactly: a vector deleted here is deleted there.
set -euo pipefail

zone="$(cd "$(dirname "$0")/.." && pwd)"
client="${1:-${CLIENT_DIR:-$HOME/oss-src/oss-client}}"
[[ -d "$client/crates/oss-client" ]] || { echo "not a dare-client checkout: $client" >&2; exit 1; }

dest="$client/crates/oss-client/tests/fixtures/tutorial"
mkdir -p "$dest"
rm -f "$dest"/*.json
cp "$zone"/tests/tutorial-vectors/*.json "$dest/"
cp "$zone/src/Dare.Arenas/tutorial/script.json" "$dest/script.json"
training="$client/crates/oss-client/tests/fixtures/training"
mkdir -p "$training"
cp "$zone/deploy/arenas/#training/training.lvl" "$zone/deploy/arenas/#training/settings.json" "$training/"
echo "copied $(ls "$zone"/tests/tutorial-vectors/*.json | wc -l | tr -d ' ') vectors and script.json to $dest, training.lvl and settings.json to $training"
