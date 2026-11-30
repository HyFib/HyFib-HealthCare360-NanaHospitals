#!/usr/bin/env bash
# Runs one storyboard on the training server, for check.sh and make.sh: takes the server's lock (one run at a time:
# restoring the server restarts it under anyone else's run), puts the server back to the recorded morning, and runs the
# storyboard as its role (capture.mjs). Exits with the run's status.
#
#   training/pipeline/run-on-server.sh <storyboard id> <output folder>
#
# A storyboard that needs the server started differently says so (story-server.mjs). Its run starts the server that
# way, and afterwards the server is put back, so that the next author finds it as every other storyboard expects.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
id="$1"
dir="$2"
story="$ROOT/training/storyboards/$id.mjs"
snapshot="${HC360_SNAPSHOT:-morning}"
needs=$(node "$HERE/story-server.mjs" "$story")
(
  flock 9
  was="${HC360_ENFORCE_MFA:-false}"
  if [ "$needs" = mfa ]; then export HC360_ENFORCE_MFA=true; fi
  status=0
  { "$HERE/server.sh" restore "$snapshot" >/dev/null && node "$HERE/capture.mjs" "$story" "$dir"; } || status=$?
  if [ "$needs" = mfa ] && [ "$was" != true ]; then
    HC360_ENFORCE_MFA=false "$HERE/server.sh" restore "$snapshot" >/dev/null || true
  fi
  exit "$status"
) 9>"${HC360_LOCK:-/var/tmp/hc360-server.lock}"
