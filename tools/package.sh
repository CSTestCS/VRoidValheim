#!/usr/bin/env bash
# Developer build script: compiles the plugin and produces the two release zips in dist/.
# (Players never need this; they just use the zips.)
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
VERSION=$(python3 -c "import json;print(json.load(open('$ROOT/package/manifest.json'))['version_number'])")
BEPINEX_VERSION=$(python3 -c "import json;print(json.load(open('$ROOT/package/manifest.json'))['dependencies'][0].rsplit('-',1)[1])")
STAGE="$ROOT/dist/staging"
rm -rf "$STAGE" && mkdir -p "$STAGE"

dotnet build "$ROOT/src/VRoidValheim.csproj" -c Release
DLL="$ROOT/src/bin/Release/VRoidValheim.dll"

# 1) Thunderstore / mod-manager package
T="$STAGE/thunderstore"
mkdir -p "$T/plugins"
cp "$ROOT/package/manifest.json" "$ROOT/package/icon.png" "$ROOT/package/README.md" "$ROOT/package/CHANGELOG.md" "$T/"
cp "$DLL" "$T/plugins/"
rm -f "$ROOT/dist/VRoidValheim-$VERSION-Thunderstore.zip"
(cd "$T" && zip -qr -X "$ROOT/dist/VRoidValheim-$VERSION-Thunderstore.zip" .)

# 2) Manual install: BepInExPack_Valheim + this plugin, ready to drop into the Valheim folder
M="$STAGE/manual"
mkdir -p "$M"
curl -sSL -o "$STAGE/bepinex.zip" "https://thunderstore.io/package/download/denikson/BepInExPack_Valheim/$BEPINEX_VERSION/"
unzip -q "$STAGE/bepinex.zip" -d "$STAGE/bepinex"
cp -r "$STAGE/bepinex/BepInExPack_Valheim/." "$M/"
rm -f "$M"/*.sh
rm -rf "$M/doorstop_libs"
mkdir -p "$M/BepInEx/plugins/VRoidValheim"
cp "$DLL" "$M/BepInEx/plugins/VRoidValheim/"
cp "$ROOT/package/README.md" "$M/BepInEx/plugins/VRoidValheim/README.md"
cp "$STAGE/bepinex/README.md" "$M/BepInEx/BepInExPack_README.md"
rm -f "$ROOT/dist/VRoidValheim-$VERSION-ManualInstall.zip"
(cd "$M" && zip -qr -X "$ROOT/dist/VRoidValheim-$VERSION-ManualInstall.zip" .)

rm -rf "$STAGE"
ls -la "$ROOT/dist"
