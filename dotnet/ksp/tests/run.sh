#!/usr/bin/env bash
# Builds the Rainbow Analytics KSP plugin against KSP 1.12.5's stripped assemblies, checks the plugin and
# its net472 mod core bind against KSP's own Mono class libraries (mscorlib, System, System.Core) and
# never name netstandard.dll, builds the example mod, runs the tests that don't need the game, and builds
# the player zip (GameData/RainbowAnalytics, the layout CKAN and SpaceDock expect):
#   dotnet/ksp/tests/run.sh          (OUT=dir keeps the zip)
# Needs the .NET 8 SDK, curl, unzip, zip and python3. KSP itself can't run here, so nothing in this
# script starts the game; see dotnet/ksp/README.md for the in-game checklist.
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
mods="$(cd "$here/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
# The stripped KSP 1.12.5 assemblies KSPModdingLibs publishes for CI builds (public metadata only, no password)
KSP_ZIP="${KSP_ZIP:-https://raw.githubusercontent.com/KSPModdingLibs/KSPLibs/main/KSP-1.12.5.zip}"
managed="$mods/.loaders/ksp-1.12.5"
if [ ! -f "$managed/.done" ]; then
  rm -rf "$managed" && mkdir -p "$managed"
  curl -fsSL --retry 3 -o "$work/ksp.zip" "$KSP_ZIP"
  unzip -qo "$work/ksp.zip" 'KSP_x64_Data/Managed/*' -d "$work/ksp"
  mv "$work"/ksp/KSP_x64_Data/Managed/*.dll "$managed/"
  touch "$managed/.done"
fi

echo "== Build (against KSP 1.12.5)"
plugins="$here/GameData/RainbowAnalytics/Plugins"
rm -rf "$plugins"
dotnet build "$here/Source" -c Release -nologo -v quiet -clp:ErrorsOnly
for f in RainbowAnalytics.KSP.dll RainbowAnalytics.Mods.dll; do [ -f "$plugins/$f" ] || { echo "missing Plugins/$f"; exit 1; }; done

echo "== Binding against KSP's own assemblies and class libraries"
dotnet build "$mods/tests/BindCheck" -c Release -nologo -v quiet -o "$work/bindcheck" >/dev/null
dotnet "$work/bindcheck/BindCheck.dll" "$plugins/RainbowAnalytics.KSP.dll" "$managed"
dotnet "$work/bindcheck/BindCheck.dll" "$plugins/RainbowAnalytics.Mods.dll" "$managed"
python3 - "$plugins/RainbowAnalytics.Mods.dll" "$plugins/RainbowAnalytics.KSP.dll" <<'PY'
import re, sys
for path in sys.argv[1:]:
    data = open(path, "rb").read()
    for name in (b"netstandard", b"System.Net.Http", b"0Harmony"):
        if re.search(rb"\x00" + re.escape(name) + rb"\x00", data):
            sys.exit("%s references %s, which KSP 1.12 doesn't ship" % (path, name.decode()))
print("the plugin names no netstandard.dll, System.Net.Http or Harmony")
PY

echo "== Example mod"
dotnet build "$here/example/BetterBurnLog/Source" -c Release -nologo -v quiet -clp:ErrorsOnly
[ ! -f "$here/example/BetterBurnLog/GameData/BetterBurnLog/Plugins/RainbowAnalytics.Mods.dll" ] || { echo "the example copied Rainbow's dll: mods must reference it with Private=false"; exit 1; }

echo "== Unit tests"
dotnet test "$here/tests/RainbowAnalytics.KSP.Tests" -nologo -v quiet

echo "== Player zip"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$mods/Directory.Build.props")
out="${OUT:-$work/out}"
stage="$work/zip/GameData/RainbowAnalytics"
mkdir -p "$stage/Plugins" "$out"
cp "$here/GameData/RainbowAnalytics/RainbowAnalytics.version" "$mods/LICENSE.md" "$stage/"
cp "$plugins"/RainbowAnalytics.KSP.{dll,pdb} "$plugins"/RainbowAnalytics.Mods.{dll,pdb} "$stage/Plugins/"
zip_path="$out/RainbowAnalytics-KSP-$version.zip"
rm -f "$zip_path"
(cd "$work/zip" && zip -qr "$zip_path" GameData)
listing=$(unzip -Z1 "$zip_path")
for f in GameData/RainbowAnalytics/RainbowAnalytics.version GameData/RainbowAnalytics/LICENSE.md \
         GameData/RainbowAnalytics/Plugins/RainbowAnalytics.KSP.dll GameData/RainbowAnalytics/Plugins/RainbowAnalytics.Mods.dll; do
  grep -qx "$f" <<<"$listing" || { echo "zip is missing $f"; exit 1; }
done
if grep -E '(Assembly-CSharp|UnityEngine|0Harmony)[^/]*\.dll$' <<<"$listing"; then echo "the zip ships a game dll"; exit 1; fi
if grep -q PluginData <<<"$listing"; then echo "the zip ships PluginData (a player's settings and install id)"; exit 1; fi
echo "All KSP checks passed ($version): $(basename "$zip_path")"
