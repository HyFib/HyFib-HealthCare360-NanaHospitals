#!/usr/bin/env bash
# explore.mjs for authors who share the training server: it waits while a storyboard is being run (check.sh, make.sh),
# and a run waits for it. Without this, an exploration signs in while a run is recording as the same account: an
# account may hold three sessions, the fourth sign-in ends the oldest, and the run is signed out in the middle. It also
# keeps an exploration off a server that a run is restoring.
#
#   training/pipeline/explore.sh <user> <path> [shot.png] [--click ...] ...      (the arguments of explore.mjs)
#
# Several explorations may run together (a shared lock); a run takes the lock alone.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
exec flock -s "${HC360_LOCK:-/var/tmp/hc360-server.lock}" node "$HERE/explore.mjs" "$@"
