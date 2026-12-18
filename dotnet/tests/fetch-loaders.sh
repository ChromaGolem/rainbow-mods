#!/usr/bin/env bash
# Downloads the loaders' own dlls that the adapters compile against (never shipped, never committed):
#   dotnet/tests/fetch-loaders.sh [dir]   (default dotnet/.loaders)
# BepInEx isn't on nuget.org, so its release zips are used; MelonLoader comes from nuget.org. The
# projects compile against the oldest supported build; tests/run.sh checks the dlls bind against
# every version here (BindCheck).
set -euo pipefail
mods_dir="$(cd "$(dirname "$0")/.." && pwd)"
dest="${1:-$mods_dir/.loaders}"
BEPINEX5="${BEPINEX5:-5.4.23.2}"
BEPINEX5_OLDEST="${BEPINEX5_OLDEST:-5.4.21.0}"
BEPINEX6="${BEPINEX6:-6.0.0-pre.2}"
MELONLOADER="${MELONLOADER:-0.6.1 0.7.1}"
mkdir -p "$dest"
fetch() {   # name url: a BepInEx release zip, keeping BepInEx/core
  local name="$1" url="$2" out="$dest/$1"
  [ -f "$out/.done" ] && return
  rm -rf "$out" && mkdir -p "$out"
  curl -fsSL --retry 3 -o "$out/loader.zip" "$url"
  unzip -qo "$out/loader.zip" -d "$out/unzipped"
  chmod -R u+rwX "$out/unzipped"   # some release zips store folders without the execute bit
  cp "$out"/unzipped/BepInEx/core/*.dll "$out/"
  rm -rf "$out/unzipped" "$out/loader.zip"
  touch "$out/.done"
}
fetch bepinex5 "https://github.com/BepInEx/BepInEx/releases/download/v$BEPINEX5/BepInEx_win_x64_$BEPINEX5.zip"
fetch bepinex5-oldest "https://github.com/BepInEx/BepInEx/releases/download/v${BEPINEX5_OLDEST%.0}/BepInEx_x64_$BEPINEX5_OLDEST.zip"
fetch bepinex6-il2cpp "https://github.com/BepInEx/BepInEx/releases/download/v$BEPINEX6/BepInEx-Unity.IL2CPP-win-x64-$BEPINEX6.zip"
for version in $MELONLOADER; do
  out="$dest/melonloader-$version"
  [ -f "$out/.done" ] && continue
  rm -rf "$out" && mkdir -p "$out"
  curl -fsSL --retry 3 -o "$out/ml.nupkg" "https://api.nuget.org/v3-flatcontainer/lavagang.melonloader/$version/lavagang.melonloader.$version.nupkg"
  unzip -qo "$out/ml.nupkg" 'lib/*' -d "$out"
  chmod -R u+rwX "$out/lib"
  mv "$out/lib/net35" "$out/net35" && mv "$out/lib/net6.0" "$out/net6"
  rm -rf "$out/lib" "$out/ml.nupkg"
  touch "$out/.done"
done
echo "Loader dlls in $dest"
