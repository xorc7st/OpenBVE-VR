#!/bin/bash
# OpenBVE VR self-test of every train that has a kit, in every role, one after another (Git Bash on Windows).
#   vr-dev/tools/selftest-all.sh "C:/path/to/Train" "C:/path/to/route.csv"
# "C:/path/to/Train" is the folder the trains are in; a kit whose train isn't there is left out and named. 2 to 5 minutes
# a run, so about 1.5 hours for all of it. To do less, set in the environment:
#   ONLY="R32"                  only trains with this in their folder's name
#   ROLES="driver conductor"    only these roles (driver, conductor, aiconductor)
# Prints each run's result, then a table. Logs and pictures: vr-dev/selftest-out/TRAIN-ROLE(.log). Exit code: how many
# runs weren't all right.
set -u
[ $# -ge 2 ] || { sed -n 2,9p "$0"; exit 2; }
TRAINS="${1%/}"; ROUTE="$2"
HERE="$(cd "$(dirname "$0")" && pwd)"; KITS="$HERE/../../assets/VrKit"
[ -d "$TRAINS" ] || { echo "there is no folder $TRAINS"; exit 2; }
BAD=0; TABLE=""
for KIT in "$KITS"/*/vr.xml; do
	T="$(basename "$(dirname "$KIT")")"
	case "$T" in Common) continue;; *"${ONLY:-}"*) ;; *) continue;; esac
	if [ ! -d "$TRAINS/$T" ]; then TABLE="$TABLE
not here        $T"; continue; fi
	for ROLE in ${ROLES:-driver conductor aiconductor}; do
		NAME="$(printf '%s-%s' "$T" "$ROLE" | tr -cs 'A-Za-z0-9.-' '_')"
		if [ "$ROLE" = driver ]; then OUT="$(bash "$HERE/selftest.sh" "$NAME" "$ROUTE" "$TRAINS/$T")"; CODE=$?
		else OUT="$(bash "$HERE/selftest.sh" "$NAME" "$ROUTE" "$TRAINS/$T" "/vrrole=$ROLE")"; CODE=$?; fi
		echo "$OUT"
		[ $CODE = 0 ] && WORD="all right" || { WORD="NOT RIGHT"; BAD=$((BAD + 1)); }
		TABLE="$TABLE
$(printf '%-9s %-12s' "$WORD" "$ROLE")$T"
	done
done
[ -n "$TABLE" ] || { echo "no kit has \"${ONLY:-}\" in its name"; exit 2; }
echo; echo "== every run:$TABLE"
exit $BAD
