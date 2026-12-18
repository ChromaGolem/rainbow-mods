#!/usr/bin/env bash
# Builds the Rainbow Analytics mod for each game, ready for Nexus Mods and mod managers:
#   ./package.sh [out dir]      (needs Go and MinGW-w64: apt install gcc-mingw-w64-x86-64)
#
# dist/RainbowAnalytics-Skyrim-<v>.zip      SKSE/Plugins/...   (installs into Data)
# dist/RainbowAnalytics-Fallout4-<v>.zip    F4SE/Plugins/...   (installs into Data)
# dist/RainbowAnalytics-Cyberpunk-<v>.zip   red4ext/plugins/RainbowAnalytics/...  (installs into the game folder)
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="$(mkdir -p "${1:-$here/dist}" && cd "${1:-$here/dist}" && pwd)"
version=$(sed -n 's/^const Version = "\(.*\)"$/\1/p' "$here/internal/report/event.go")
cc=${CC:-x86_64-w64-mingw32-gcc}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

(cd "$here" && GOOS=windows GOARCH=amd64 CGO_ENABLED=0 go build -trimpath -ldflags "-s -w" -o "$work/RainbowCrashReporter.exe" ./cmd/RainbowCrashReporter)
(cd "$here" && go run ./tests/writeini "$work/RainbowAnalytics.ini")

plugin() { # define, output
  "$cc" -O2 -s -shared -std=c11 -Wall -Wextra -Werror -D"$1" -o "$2" "$here/plugin/rainbow_plugin.c" -static-libgcc -luser32 -lkernel32
}

for game in Skyrim Fallout4; do
  root="$work/$game"
  [ "$game" = Skyrim ] && dir="$root/SKSE/Plugins" def=RAINBOW_SKSE || { dir="$root/F4SE/Plugins"; def=RAINBOW_F4SE; }
  mkdir -p "$dir/RainbowAnalytics"
  plugin "$def" "$dir/RainbowAnalytics.dll"
  cp "$work/RainbowAnalytics.ini" "$dir/"
  cp "$work/RainbowCrashReporter.exe" "$here/README.md" "$here/LICENSE.md" "$dir/RainbowAnalytics/"
  (cd "$root" && rm -f "$out/RainbowAnalytics-$game-$version.zip" && zip -qr "$out/RainbowAnalytics-$game-$version.zip" .)
done

root="$work/Cyberpunk"; dir="$root/red4ext/plugins/RainbowAnalytics"
mkdir -p "$dir"
plugin RAINBOW_RED4EXT "$dir/RainbowAnalytics.dll"
cp "$work/RainbowAnalytics.ini" "$work/RainbowCrashReporter.exe" "$here/README.md" "$here/LICENSE.md" "$dir/"
(cd "$root" && rm -f "$out/RainbowAnalytics-Cyberpunk-$version.zip" && zip -qr "$out/RainbowAnalytics-Cyberpunk-$version.zip" .)

ls -l "$out"
