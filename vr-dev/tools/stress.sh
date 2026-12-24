#!/bin/bash
# OpenBVE VR stress test, without a headset (Git Bash on Windows). One at a time.
#   vr-dev/tools/stress.sh NAME WHAT[:SECONDS[:SEED]] "C:/path/to/route.csv" "C:/path/to/Train/Folder" [/vrrole=conductor] [more arguments]
# WHAT is basics, hands, headset, menu, load, long or trip: the top of source/OpenBVE/Graphics/VrStress.cs says what each does.
# The game runs on the pretend headset (vr-dev/pretend-headset) in a copy of bin_release in the temp folder: the pretend
# openxr_loader.dll must never get into a copy somebody plays. In the environment: LIMIT, the seconds after which a run that
# hangs is stopped (900); PRETEND_SIZE, PRETEND_HZ, PRETEND_API and PRETEND_CONTROLLER, the headset; PRETEND_SHOTS="folder;3",
# what both eyes got every 3 s (PretendXr.cs).
# Logs go to vr-dev/selftest-out/NAME.log and NAME.headset.log. Exit code: 0 only if it ran to its end without a problem.
set -u
[ $# -ge 4 ] || { sed -n 2,4p "$0"; exit 2; }
NAME="$1"; WHAT="$2"; ROUTE="$3"; TRAIN="${4%/}"; shift 4
REPO="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$REPO/vr-dev/selftest-out"; mkdir -p "$OUT"
COPY="$(cygpath -m "${TEMP:-/tmp}")/openbve-vr-stress"
[ -d "$TRAIN" ] || { echo "== $NAME: FAIL: there is no train folder $TRAIN"; exit 2; }
[ -f "$ROUTE" ] || { echo "== $NAME: FAIL: there is no route $ROUTE"; exit 2; }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -m "$REPO")/vr-dev/pretend-headset/make.ps1" "$COPY/pretend" >/dev/null || { echo "== $NAME: FAIL: the pretend headset doesn't build"; exit 2; }
MSYS_NO_PATHCONV=1 robocopy "$(cygpath -w "$REPO/bin_release")" "$(cygpath -w "$COPY/game")" /E /XF openxr_loader.dll '*.pdb' /XD UserData /NJH /NJS /NFL /NDL /NP /R:1 /W:1 >/dev/null
[ $? -lt 8 ] || { echo "== $NAME: FAIL: the game couldn't be copied to $COPY/game (is one still running there?)"; exit 2; }
cd "$COPY/game" || exit 2
cp -f "$COPY/pretend/openxr_loader.dll" "$COPY/pretend/PretendXr.dll" . || exit 2
S=UserData/Settings; mkdir -p $S/1.5.0 # (without that folder, OpenBVE's own, the game takes %APPDATA%/UserData for its settings and log)
cp -f "$REPO/bin_release/$S/filesystem.cfg" $S/ 2>/dev/null || printf 'Version=2\r\nData=$[AssemblyFolder]\\Data\r\nSettings=$[AssemblyFolder]\\UserData\\Settings\r\n' > $S/filesystem.cfg
cp -f "$REPO/bin_release/$S/vr.cfg" $S/ 2>/dev/null # (what a run changes stays in the copy)
: > $S/log.txt; rm -f $S/OpenBVE\ Crash*.log
if [ "${WHAT%%:*}" = menu ]; then
	# the start menu picks them itself
	{ echo "trainFolder=$(cygpath -w "$(dirname "$TRAIN")")"; echo "routeFolder=$(cygpath -w "$(dirname "$ROUTE")")"; echo "train=$(cygpath -w "$TRAIN")"; echo "route=$(cygpath -w "$ROUTE")"; echo "role=driver"; } | sed 's/$/\r/' > $S/vrmenu.cfg
else
	set -- "$@" "/route=$ROUTE" "/train=$TRAIN"
fi
export PRETEND_LOG="$(cygpath -m "$OUT")/$NAME.headset.log"
MSYS_NO_PATHCONV=1 timeout -k 10 "${LIMIT:-900}" ./OpenBve.exe /vr=1 "/vrstress=$WHAT" "$@" >/dev/null 2>&1
CODE=$?
LOG="$OUT/$NAME.log"
cp $S/log.txt "$LOG"
END="$(grep -a 'VR stress: .*finished' "$LOG" | tail -1 | cut -c11-)"
if [ -z "$END" ]; then
	[ $CODE = 124 ] && WHY="stopped after ${LIMIT:-900} s" || WHY="the game ended early (exit code $CODE)"
	echo "== $NAME: FAIL: it never finished, $WHY. The log's last line: $(tail -1 "$LOG" | cut -c1-200)"
	[ $CODE = 0 ] && CODE=3
else
	echo "== $NAME: $END"
fi
grep -a "VR stress: .*PROBLEM" "$LOG" | cut -c11-330 | head -40
grep -a "  [0-9]*x " "$PRETEND_LOG" | cut -c1-200
cat $S/OpenBVE\ Crash*.log 2>/dev/null | head -20 | cut -c1-240
exit $CODE
