#!/bin/bash
# OpenBVE VR self-test, one train at a time (Git Bash on Windows).
#   vr-dev/tools/selftest.sh NAME "C:/path/to/route.csv" "C:/path/to/Train/Folder" [/vrrole=conductor]
# Runs OpenBve.exe /vrselftest=1 (no headset needed; it quits by itself), then prints the result and any FAIL lines.
# Log and pictures are copied to vr-dev/selftest-out/NAME(.log).
set -u
REPO="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$REPO/vr-dev/selftest-out"
mkdir -p "$OUT/$1"
cd "$REPO/bin_release" || exit 1
# OpenBVE's settings folder: bin_release/UserData/Settings with a filesystem.cfg that says so, else %APPDATA%/openBVE/Settings
S=UserData/Settings; [ -d "$S" ] || S="$APPDATA/openBVE/Settings"
rm -f "$S"/VrSelfTest/*.png 2>/dev/null
MSYS_NO_PATHCONV=1 timeout 560 ./OpenBve.exe /vrselftest=1 ${4:-} "/route=$2" "/train=$3" >/dev/null 2>&1
cp "$S"/log.txt "$OUT/$1.log"
cp "$S"/VrSelfTest/*.png "$OUT/$1/" 2>/dev/null
echo "== $1: $(grep -a 'VR self-test: finished' "$S"/log.txt | tail -1 | cut -c10-)"
grep -a "FAIL" "$S"/log.txt | cut -c10-220
