#!/usr/bin/env bash
# Builds the Rainbow Analytics mod for each game, ready for Nexus Mods and mod managers:
#   ./package.sh [out dir]      (needs Go and MinGW-w64: apt install gcc-mingw-w64-x86-64 gcc-mingw-w64-i686)
#
# dist/RainbowAnalytics-Skyrim-<v>.zip              SKSE/Plugins/...   (Skyrim SE/AE/VR, x64; installs into Data)
# dist/RainbowAnalytics-SkyrimLE-<v>.zip            SKSE/Plugins/...   (Skyrim LE, x86; installs into Data)
# dist/RainbowAnalytics-Fallout4-<v>.zip            F4SE/Plugins/...   (x64; installs into Data)
# dist/RainbowAnalytics-Starfield-<v>.zip           SFSE/Plugins/...   (x64; installs into Data)
# dist/RainbowAnalytics-FalloutNV-<v>.zip           NVSE/Plugins/...   (x86; installs into Data)
# dist/RainbowAnalytics-Fallout3-<v>.zip            FOSE/Plugins/...   (x86; installs into Data)
# dist/RainbowAnalytics-Oblivion-<v>.zip            OBSE/Plugins/...   (x86, xOBSE; installs into Data)
# dist/RainbowAnalytics-OblivionRemastered-<v>.zip  OblivionRemastered/Binaries/Win64/OBSE/Plugins/...  (x64; installs into the game folder)
# dist/RainbowAnalytics-Cyberpunk-<v>.zip           red4ext/plugins/RainbowAnalytics/...  (installs into the game folder)
#
# The x86 plugins start the same 64-bit RainbowCrashReporter.exe.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="$(mkdir -p "${1:-$here/dist}" && cd "${1:-$here/dist}" && pwd)"
version=$(sed -n 's/^const Version = "\(.*\)"$/\1/p' "$here/internal/report/event.go")
cc=${CC:-x86_64-w64-mingw32-gcc}
cc32=${CC32:-i686-w64-mingw32-gcc}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

(cd "$here" && GOOS=windows GOARCH=amd64 CGO_ENABLED=0 go build -trimpath -ldflags "-s -w" -o "$work/RainbowCrashReporter.exe" ./cmd/RainbowCrashReporter)
(cd "$here" && go run ./tests/writeini "$work/RainbowAnalytics.ini")

plugin() { # compiler, define, output
  "$1" -O2 -s -shared -std=c11 -Wall -Wextra -Werror -D"$2" -o "$3" "$here/plugin/rainbow_plugin.c" -static-libgcc -luser32 -lkernel32
}

# zip name, plugin folder inside the zip, compiler, define
for entry in \
  "Skyrim SKSE/Plugins $cc RAINBOW_SKSE" \
  "SkyrimLE SKSE/Plugins $cc32 RAINBOW_SKSE" \
  "Fallout4 F4SE/Plugins $cc RAINBOW_F4SE" \
  "Starfield SFSE/Plugins $cc RAINBOW_SFSE" \
  "FalloutNV NVSE/Plugins $cc32 RAINBOW_NVSE" \
  "Fallout3 FOSE/Plugins $cc32 RAINBOW_FOSE" \
  "Oblivion OBSE/Plugins $cc32 RAINBOW_OBSE" \
  "OblivionRemastered OblivionRemastered/Binaries/Win64/OBSE/Plugins $cc RAINBOW_OBSE64"; do
  read -r game folder compiler def <<<"$entry"
  root="$work/$game"; dir="$root/$folder"
  mkdir -p "$dir/RainbowAnalytics"
  plugin "$compiler" "$def" "$dir/RainbowAnalytics.dll"
  cp "$work/RainbowAnalytics.ini" "$dir/"
  cp "$work/RainbowCrashReporter.exe" "$here/README.md" "$here/LICENSE.md" "$dir/RainbowAnalytics/"
  (cd "$root" && rm -f "$out/RainbowAnalytics-$game-$version.zip" && zip -qr "$out/RainbowAnalytics-$game-$version.zip" .)
done

root="$work/Cyberpunk"; dir="$root/red4ext/plugins/RainbowAnalytics"
mkdir -p "$dir"
plugin "$cc" RAINBOW_RED4EXT "$dir/RainbowAnalytics.dll"
cp "$work/RainbowAnalytics.ini" "$work/RainbowCrashReporter.exe" "$here/README.md" "$here/LICENSE.md" "$dir/"
(cd "$root" && rm -f "$out/RainbowAnalytics-Cyberpunk-$version.zip" && zip -qr "$out/RainbowAnalytics-Cyberpunk-$version.zip" .)

ls -l "$out"
