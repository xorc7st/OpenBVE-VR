#!/bin/bash
# OpenBVE VR self-test, one train at a time (Git Bash on Windows).
#   vr-dev/tools/selftest.sh NAME "C:/path/to/route.csv" "C:/path/to/Train/Folder" [/vrrole=conductor] [more arguments]
# Runs OpenBve.exe /vrselftest=1 (no headset needed; it quits by itself), then prints the result and any FAIL lines.
# Log and pictures are copied to vr-dev/selftest-out/NAME(.log). Exit code: 0 only if this train was tested to the end
# and everything passed (a run that crashed, hung or tested another train used to show the last run's "all passed").
set -u
NAME="$1"; ROUTE="$2"; TRAIN="${3%/}"; shift 3
REPO="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$REPO/vr-dev/selftest-out"
rm -rf "${OUT:?}/$NAME" "$OUT/$NAME.log"; mkdir -p "$OUT/$NAME"
[ -d "$TRAIN" ] || { echo "== $NAME: FAIL: there is no train folder $TRAIN"; exit 2; }
[ -f "$ROUTE" ] || { echo "== $NAME: FAIL: there is no route $ROUTE"; exit 2; }
cd "$REPO/bin_release" || exit 2
# OpenBVE's settings folder: bin_release/UserData/Settings with a filesystem.cfg that says so, else %APPDATA%/openBVE/Settings
S=UserData/Settings; [ -d "$S" ] || S="$APPDATA/openBVE/Settings"
rm -f "$S"/VrSelfTest/*.png 2>/dev/null
: > "$S"/log.txt
MSYS_NO_PATHCONV=1 timeout -k 10 560 ./OpenBve.exe /vrselftest=1 "$@" "/route=$ROUTE" "/train=$TRAIN" >/dev/null 2>&1
CODE=$?
LOG="$OUT/$NAME.log"
cp "$S"/log.txt "$LOG"
cp "$S"/VrSelfTest/*.png "$OUT/$NAME/" 2>/dev/null
END="$(grep -a 'VR self-test: finished' "$LOG" | tail -1 | cut -c10-)"
if [ -z "$END" ]; then
	[ $CODE = 124 ] && WHY="stopped after 560 s" || WHY="the game ended early (exit code $CODE)"
	echo "== $NAME: FAIL: it never finished, $WHY. The log's last line: $(tail -1 "$LOG" | cut -c1-200)"
	[ $CODE = 0 ] && CODE=3
else
	echo "== $NAME: $END"
fi
if ! grep -aqF "VR self-test: train \"$(basename "$TRAIN")\"" "$LOG"; then
	echo "   FAIL: that wasn't the train asked for."
	CODE=4
fi
grep -a "VR self-test: FAIL" "$LOG" | cut -c10-330
exit $CODE
