#!/bin/bash
# Packs a release zip: Setup.exe + README.txt + "OpenBVE VR/" (the built game).
#   installers/vr/make-release.sh VERSION [BIN_RELEASE] [OUT_DIR]
# Build the solution first (Release). BIN_RELEASE defaults to the repo's bin_release; OUT_DIR to installers/vr/out.
set -eu
HERE="$(cd "$(dirname "$0")" && pwd)"
REPO="$(cd "$HERE/../.." && pwd)"
VERSION="$1"
BIN="${2:-$REPO/bin_release}"
OUT="${3:-$HERE/out}"
NAME="OpenBVE-VR-$VERSION"
STAGE="$OUT/$NAME"
[ -f "$BIN/OpenBve.exe" ] || { echo "no OpenBve.exe in $BIN: build first"; exit 1; }
rm -rf "$STAGE" "$OUT/$NAME.zip"
mkdir -p "$STAGE/OpenBVE VR"
# the game, without debug symbols, settings or logs from test runs
(cd "$BIN" && find . -type f ! -name "*.pdb" ! -path "./UserData/*" ! -name "*.vshost.*" -print0 | while IFS= read -r -d '' f; do mkdir -p "$STAGE/OpenBVE VR/$(dirname "$f")"; cp "$f" "$STAGE/OpenBVE VR/$f"; done)
# never ship a copy of the R142 creator's panel picture
rm -f "$STAGE/OpenBVE VR/Data/VrKit/R142 Route System Update v1.0.1/LeftDoorPanel.png"
sed -i "s/Version = \"[0-9.]*\"/Version = \"$VERSION\"/" "$HERE/Setup.cs"
sed -i "s/AssemblyVersion(\"[0-9.]*\")/AssemblyVersion(\"$VERSION.0\")/" "$HERE/Setup.cs"
W() { cygpath -w "$1"; }
MSYS_NO_PATHCONV=1 /c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe -nologo -target:winexe -platform:anycpu -optimize \
  "-out:$(W "$STAGE/Setup.exe")" "-win32icon:$(W "$REPO/assets/icon.ico")" -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.IO.Compression.dll -r:System.IO.Compression.FileSystem.dll "$(W "$HERE/Setup.cs")"
cp "$HERE/README.txt" "$STAGE/README.txt"
(cd "$OUT" && python -c "
import os, sys, zipfile
name = sys.argv[1]
with zipfile.ZipFile(name + '.zip', 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for root, _, files in os.walk(name):
        for f in files:
            p = os.path.join(root, f)
            z.write(p, p.replace(os.sep, '/'))
" "$NAME")
ls -la "$OUT/$NAME.zip"
