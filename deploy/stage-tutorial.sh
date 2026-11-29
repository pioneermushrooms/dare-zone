#!/usr/bin/env bash
# Copies the browser's offline training files from a dare-zone tree into a staged site folder, where
# the site serves them as /tutorial/script.json, /tutorial/training.lvl and /tutorial/settings.json:
#   deploy/stage-tutorial.sh REPO_ROOT SITE_STAGE
# The script is the zone's own (src/Dare.Arenas/tutorial/script.json, the one source of the words);
# the map and settings are tools/tutorial-lvz/build.js's (deploy/arenas/#training).
# Used by deploy.sh and publish-site-from-mac.sh; install-public-site.sh and remote-install.sh install them.
set -euo pipefail
root="${1:?usage: stage-tutorial.sh REPO_ROOT SITE_STAGE}"
stage="${2:?usage: stage-tutorial.sh REPO_ROOT SITE_STAGE}"
mkdir -p "$stage/tutorial"
for pair in "script.json:src/Dare.Arenas/tutorial/script.json" \
            "training.lvl:deploy/arenas/#training/training.lvl" \
            "settings.json:deploy/arenas/#training/settings.json"; do
  name=${pair%%:*} from=$root/${pair#*:}
  [[ -f "$from" && ! -L "$from" ]] || { echo "Missing training file: $from" >&2; exit 1; }
  cp -- "$from" "$stage/tutorial/$name"
done
