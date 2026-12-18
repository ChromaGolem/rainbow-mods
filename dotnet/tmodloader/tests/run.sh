#!/usr/bin/env bash
# Builds the Rainbow Analytics tModLoader mod with real tModLoader, headless, then builds the two
# test mods against it (one through Mod.Call, one through a direct modReferences reference):
#   dotnet/tmodloader/tests/run.sh
# Needs the .NET 8 SDK, curl and unzip. Downloads tModLoader's release from GitHub into
# dotnet/.cache (TML_VERSION picks it, TML_DIR uses an existing install). Leaves the built .tmod
# files in $TML_SAVE/Mods (default dotnet/.cache/tml-save), where e2e.sh runs them.
set -euo pipefail
mods_dir="$(cd "$(dirname "$0")/../.." && pwd)"
here="$mods_dir/tmodloader"
version="${TML_VERSION:-v2026.11.2.1}"
tml="${TML_DIR:-$mods_dir/.cache/tml-$version}"
save="${TML_SAVE:-$mods_dir/.cache/tml-save}"

if [ ! -f "$tml/tModLoader.dll" ]; then
  echo "== Downloading tModLoader $version"
  mkdir -p "$tml"
  curl -sSfL -o "$tml.zip" "https://github.com/tModLoader/tModLoader/releases/download/$version/tModLoader.zip"
  unzip -q -o "$tml.zip" -d "$tml"
  rm "$tml.zip"
fi

mod_version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$mods_dir/Directory.Build.props")
grep -qx "version = $mod_version" "$here/RainbowAnalytics/build.txt" || { echo "build.txt's version isn't $mod_version (dotnet/Directory.Build.props)"; exit 1; }

echo "== Core"
dotnet build "$mods_dir/core/RainbowAnalytics.Mods.csproj" -c Release -nologo -v quiet -clp:ErrorsOnly
mkdir -p "$here/RainbowAnalytics/lib"
cp "$mods_dir/core/bin/Release/RainbowAnalytics.Mods.dll" "$here/RainbowAnalytics/lib/"

# A throwaway ModSources folder, laid out as tModLoader's Develop Mods screen makes it
sources="$(mktemp -d)"
trap 'rm -rf "$sources"' EXIT
cp -r "$here/RainbowAnalytics" "$here/tests/e2e/RainbowE2E" "$here/tests/e2e/RainbowE2EDirect" "$sources/"
printf '<Project>\n  <Import Project="%s/tMLMod.targets" />\n</Project>\n' "$tml" > "$sources/tModLoader.targets"
rm -rf "$save/Mods"
mkdir -p "$save/Mods"

build() {
  echo "== tModLoader builds $1"
  local output
  output=$(cd "$tml" && dotnet tModLoader.dll -server -tmlsavedirectory "$save" -build "$sources/$1/" 2>&1) || { echo "$output"; exit 1; }
  echo "$output" | grep -E "(error|warning) (CS|TML)[0-9]" && { echo "$output"; exit 1; }
  find "$save" -name "$1.tmod" | grep -q . || { echo "$output"; echo "no $1.tmod was written"; exit 1; }
}
build RainbowAnalytics
build RainbowE2E
build RainbowE2EDirect

tmod=$(find "$save" -name RainbowAnalytics.tmod | head -1)
echo "Built $(basename "$tmod") ($(wc -c <"$tmod") bytes) in $(dirname "$tmod")"
