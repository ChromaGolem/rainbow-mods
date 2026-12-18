#!/usr/bin/env bash
# Builds the Rainbow Analytics SMAPI mod and the example mod against SMAPI's real release files,
# runs the unit tests (including the Harmony patch on SMAPI's own log, with SMAPI's Harmony on
# .NET 6 as in the game), and checks the Nexus zip:
#   dotnet/smapi/tests/run.sh
# Needs the .NET 8 SDK, the .NET 6 runtime, curl and unzip. Downloads SMAPI's installer from GitHub
# into dotnet/.cache (SMAPI_VERSION picks it; SMAPI_DIR uses a game folder with SMAPI installed).
# The game itself isn't needed and isn't run: Stardew Valley can't run here.
set -euo pipefail
mods_dir="$(cd "$(dirname "$0")/../.." && pwd)"
here="$mods_dir/smapi"
version="${SMAPI_VERSION:-4.5.2}"
smapi="${SMAPI_DIR:-$mods_dir/.cache/smapi-$version}"

if [ ! -f "$smapi/StardewModdingAPI.dll" ]; then
  echo "== Downloading SMAPI $version"
  work="$(mktemp -d)"
  curl -sSfL -o "$work/smapi.zip" "https://github.com/Pathoschild/SMAPI/releases/download/$version/SMAPI-$version-installer.zip"
  unzip -q "$work/smapi.zip" -d "$work"
  mkdir -p "$smapi"
  unzip -q -o "$work"/SMAPI*/internal/linux/install.dat -d "$smapi"
  rm -rf "$work"
fi

echo "== Build (Nexus: asks first)"
dotnet build "$here/RainbowAnalytics" -c Release -nologo -v quiet -clp:ErrorsOnly -p:SmapiPath="$smapi" -p:PackageMod=true
mod_version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$mods_dir/Directory.Build.props")
zip="$here/RainbowAnalytics/bin/Release/Rainbow Analytics $mod_version.zip"
contents=$(unzip -Z1 "$zip")
for file in manifest.json RainbowAnalytics.Smapi.dll RainbowAnalytics.Mods.dll i18n/default.json; do
  grep -qx "Rainbow Analytics/$file" <<<"$contents" || { echo "$zip is missing $file"; exit 1; }
done
grep -q "\"Version\": \"$mod_version\"" "$here/RainbowAnalytics/manifest.json" || { echo "manifest.json's Version isn't $mod_version (dotnet/Directory.Build.props)"; exit 1; }
echo "$(basename "$zip") has the mod folder SMAPI expects"

echo "== Build (ModDrop/CurseForge: notice)"
dotnet build "$here/RainbowAnalytics" -c Release -nologo -v quiet -clp:ErrorsOnly -p:SmapiPath="$smapi" -p:RainbowDistribution=moddrop -o "$(mktemp -d)"

echo "== Example mod"
dotnet build "$here/example/ExampleRainbowMod" -c Release -nologo -v quiet -clp:ErrorsOnly -p:SmapiPath="$smapi"

echo "== Unit tests"
dotnet test "$here/tests/RainbowAnalytics.Smapi.Tests" -nologo -v quiet -p:SmapiPath="$smapi"
