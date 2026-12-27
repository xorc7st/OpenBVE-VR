#!/bin/bash
# Packs a release zip: Setup.exe + README.txt + "OpenBVE VR/" (the built game).
#   installers/vr/make-release.sh VERSION [BIN_RELEASE] [OUT_DIR]
# Build the solution first: Release, with -p:DebugType=none -p:DebugSymbols=false (else every program file carries the path it
# was built in, with your Windows user name). BIN_RELEASE defaults to the repo's bin_release; OUT_DIR to installers/vr/out.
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
(cd "$BIN" && find . -type f ! -name "*.pdb" ! -path "./UserData/*" ! -name "*.vshost.*" -print0 | xargs -0 cp --parents -t "$STAGE/OpenBVE VR")
# never ship a copy of the R142 creator's panel picture
rm -f "$STAGE/OpenBVE VR/Data/VrKit/R142 Route System Update v1.0.1/LeftDoorPanel.png"
# nor the builder's user name
if named="$(grep -rlaiF "Users\\${USERNAME:-?}\\" "$STAGE")"; then echo "$named" | head -3; echo "these carry the path they were built in: build with -p:DebugType=none -p:DebugSymbols=false"; exit 1; fi
# nor a multiplayer of its own: that is OBND's, whose servers players buy for it (DESIGN §17.50; the self-test looks too).
# Nothing packed here may join two PCs, whoever asks (OBND's own program has a setup of its own), and only OpenBVE's own look
# for a new version uses the web
joins="$( (cd "$STAGE/OpenBVE VR" && find . \( -iname "*.dll" -o -iname "*.exe" \) -print0 | LC_ALL=C xargs -0 grep -laE "System\.Net\.(Sockets|WebSockets|Http)|HttpListener|WebClient|NetTcpBinding|HttpBinding|Remoting\.Channels|PeerToPeer|Steamworks|steam_api"
  cd "$REPO" && grep -rlE --include="*.cs" '^[^"]*(System\.Net\b|WebRequest|WebClient|TcpClient|TcpListener|UdpClient)' source | grep -v "^source/OpenBVE/UserInterface/formMain.cs$" | grep -v "/obj/") || true)"
if [ -n "$joins" ]; then echo "$joins"; echo "these can join players' PCs: multiplayer is OBND's, and there is to be none here. Not packed."; exit 1; fi
sed -i "s/Version = \"[0-9.]*\"/Version = \"$VERSION\"/" "$HERE/Setup.cs"
sed -i "s/AssemblyVersion(\"[0-9.]*\")/AssemblyVersion(\"$VERSION.0\")/" "$HERE/Setup.cs"
W() { cygpath -w "$1"; }
MSYS_NO_PATHCONV=1 /c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe -nologo -target:winexe -platform:anycpu -optimize \
  "-out:$(W "$STAGE/Setup.exe")" "-win32icon:$(W "$REPO/assets/icon.ico")" -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.IO.Compression.dll -r:System.IO.Compression.FileSystem.dll "$(W "$HERE/Setup.cs")"
cp "$HERE/README.txt" "$STAGE/README.txt"
# the list of what we install: the uninstall removes these and nothing else, and an update checks it has them all
(cd "$STAGE/OpenBVE VR" && find . -type f ! -name files.txt | sed 's|^\./||; s|/|\\|g' | sort > files.txt)
# every kit with a conductor's panel must say so in the readme
for kit in "$REPO"/assets/VrKit/*/vr.xml; do
  train="$(basename "$(dirname "$kit")")"
  if grep -q "<Conductor" "$kit" && ! grep -F "$train" "$HERE/README.txt" | grep -q "conductor"; then echo "README.txt: $train has conductor mode"; exit 1; fi
done
# Setup's own checks
MSYS_NO_PATHCONV=1 "$STAGE/Setup.exe" /selftest "$(W "$OUT/setup-selftest.txt")" || { cat "$OUT/setup-selftest.txt"; exit 1; }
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
