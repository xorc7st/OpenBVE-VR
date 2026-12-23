#!/bin/bash
# OpenBVE VR: the Quest budget run (docs/standalone-study.md §7, S0), no headset needed (Git Bash on Windows).
#   vr-dev/tools/questbudget.sh NAME "C:/path/to/route.csv" "C:/path/to/Train/Folder" [/vrmerge=1] [/vrviewdist=600]
# Prints the "VR quest budget:" lines; the log is copied to vr-dev/selftest-out/NAME.log.
set -u
REPO="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$REPO/vr-dev/selftest-out"
mkdir -p "$OUT"
cd "$REPO/bin_release" || exit 1
S=UserData/Settings; [ -d "$S" ] || S="$APPDATA/openBVE/Settings"
NAME=$1; ROUTE=$2; TRAIN=$3; shift 3
MSYS_NO_PATHCONV=1 timeout 900 ./OpenBve.exe /vrquestbudget=1 "$@" "/route=$ROUTE" "/train=$TRAIN" >/dev/null 2>&1
cp "$S"/log.txt "$OUT/$NAME.log"
grep -a "VR quest budget:\|VR merge:\|VR texture arrays:\|VR pack:" "$S"/log.txt | cut -c10-400
