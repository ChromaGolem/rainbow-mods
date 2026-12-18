#!/usr/bin/env bash
# Builds every package of the C# mod libraries into OUT (default dotnet/package/out):
#   thunderstore/<community>.zip   per Thunderstore community (communities.json), BepInEx 5 or MelonLoader
#   thunderstore-bepinex6-il2cpp.zip   for IL2CPP communities (none listed yet)
#   nexus/RainbowAnalytics-BepInEx5.zip, nexus/RainbowAnalytics-BepInEx6-IL2CPP.zip, nexus/RainbowAnalytics-MelonLoader.zip
#     (ask mode by default: Nexus doesn't allow files that send data unless staff approve)
#   nuget/RainbowAnalytics.Mods.<version>.nupkg   the compile-only reference for mod authors
# Needs the .NET 8 SDK and the loaders' dlls (tests/fetch-loaders.sh).
set -euo pipefail
mods="$(cd "$(dirname "$0")/.." && pwd)"
out="${OUT:-$mods/package/out}"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$mods/Directory.Build.props")
"$mods/tests/fetch-loaders.sh" >/dev/null
rm -rf "$out" && mkdir -p "$out/thunderstore" "$out/nexus" "$out/nuget"

build() {   # project name ask(true|false)
  dotnet build "$mods/$1" -c Release -nologo -v quiet -p:RainbowAskDefault="$3" -o "$work/$2-$3" >/dev/null
}
build bepinex/BepInEx5 bepinex5 false
build bepinex/BepInEx6.IL2CPP bepinex6 false
build melonloader melonloader false
build bepinex/BepInEx5 bepinex5 true
build bepinex/BepInEx6.IL2CPP bepinex6 true
build melonloader melonloader true

files() {   # build dir → the dlls and pdbs a player gets
  for f in RainbowAnalytics.Mods.dll RainbowAnalytics.Mods.pdb "$2.dll" "$2.pdb"; do echo "$1/$f"; done
}

thunderstore() {   # loader community dependency
  local dir="$work/ts-$2"
  mkdir -p "$dir"
  cp "$mods/package/icon.png" "$mods/package/README.md" "$mods/CHANGELOG.md" "$dir/"
  python3 - "$dir/manifest.json" "$version" "$3" <<'PY'
import json, sys
path, version, dependency = sys.argv[1:]
json.dump({
    "name": "RainbowAnalytics",
    "version_number": version,
    "website_url": "https://rainbowanalytics.gg/mods",
    "description": "Error reports for mods that use it: sends a mod's own errors to its author, with a one-time notice and an off switch. Does nothing on its own.",
    "dependencies": [dependency],
}, open(path, "w"), indent=2)
PY
  if [ "$1" = melonloader ]; then
    # r2modman and Gale map these folders into the game's MelonLoader folders
    mkdir -p "$dir/Plugins" "$dir/UserLibs"
    cp $(files "$work/melonloader-false" RainbowAnalytics.MelonLoader | grep MelonLoader) "$dir/Plugins/"
    cp $(files "$work/melonloader-false" RainbowAnalytics.MelonLoader | grep Mods) "$dir/UserLibs/"
  else
    # Loose dlls go to BepInEx/plugins/<Team>-RainbowAnalytics
    cp $(files "$work/$1-false" RainbowAnalytics.BepInEx) "$dir/"
  fi
  (cd "$dir" && zip -qr "$out/thunderstore/$2.zip" .)
}

python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); [print(k, c["community"], c["dependency"]) for k in ("bepinex5","melonloader") for c in d[k]]' \
  "$mods/package/communities.json" | while read -r loader community dependency; do
  thunderstore "$loader" "$community" "$dependency"
done
thunderstore bepinex6 bepinex6-il2cpp "BepInEx-BepInExPack_IL2CPP-6.0.0"
mv "$out/thunderstore/bepinex6-il2cpp.zip" "$out/thunderstore-bepinex6-il2cpp.zip"

nexus() {   # loader zip-name dll
  local dir="$work/nexus-$1"
  if [ "$1" = melonloader ]; then
    mkdir -p "$dir/Plugins" "$dir/UserLibs"
    cp $(files "$work/melonloader-true" RainbowAnalytics.MelonLoader | grep MelonLoader) "$dir/Plugins/"
    cp $(files "$work/melonloader-true" RainbowAnalytics.MelonLoader | grep Mods) "$dir/UserLibs/"
  else
    # Nexus archives unpack into the game folder
    mkdir -p "$dir/BepInEx/plugins/RainbowAnalytics"
    cp $(files "$work/$1-true" RainbowAnalytics.BepInEx) "$dir/BepInEx/plugins/RainbowAnalytics/"
  fi
  cp "$mods/package/README.md" "$dir/RainbowAnalytics-README.md"
  (cd "$dir" && zip -qr "$out/nexus/$2.zip" .)
}
nexus bepinex5 RainbowAnalytics-BepInEx5
nexus bepinex6 RainbowAnalytics-BepInEx6-IL2CPP
nexus melonloader RainbowAnalytics-MelonLoader

dotnet pack "$mods/core" -c Release -nologo -v quiet -o "$out/nuget" >/dev/null
echo "Packages for $version in $out"
