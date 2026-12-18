#!/usr/bin/env bash
# Builds each plugin (x64 and x86) and the harness, lays them out the way the mod installs them, and loads each
# plugin like its loader does. On Windows run the printed commands; on Linux it uses Wine when
# installed (WINE=wine64). Needs MinGW-w64.
#   plugin/test/run.sh [out dir]
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="${1:-$(mktemp -d)}"
mkdir -p "$out"
cc=${CC:-x86_64-w64-mingw32-gcc}
cc32=${CC32:-i686-w64-mingw32-gcc}
src="$here/../rainbow_plugin.c"
flags=(-O2 -s -std=c11 -Wall -Wextra -Werror -static-libgcc)
# loader, define, compiler, harness: x64 loaders, then the x86 ones (Skyrim LE, New Vegas, Fallout 3, Oblivion)
plugins=(
  "skse RAINBOW_SKSE $cc harness.exe"
  "f4se RAINBOW_F4SE $cc harness.exe"
  "sfse RAINBOW_SFSE $cc harness.exe"
  "obse64 RAINBOW_OBSE64 $cc harness.exe"
  "red4ext RAINBOW_RED4EXT $cc harness.exe"
  "skse32 RAINBOW_SKSE $cc32 harness32.exe"
  "nvse RAINBOW_NVSE $cc32 harness32.exe"
  "fose RAINBOW_FOSE $cc32 harness32.exe"
  "obse RAINBOW_OBSE $cc32 harness32.exe"
)
"$cc" "${flags[@]}" -municode -o "$out/harness.exe" "$here/harness.c"
"$cc32" "${flags[@]}" -municode -o "$out/harness32.exe" "$here/harness.c"
for p in "${plugins[@]}"; do
  read -r dir def compiler _ <<<"$p"
  sub="$dir/RainbowAnalytics"; [ "$dir" = red4ext ] && sub="$dir"
  mkdir -p "$out/$sub"
  "$compiler" "${flags[@]}" -shared -D"$def" -o "$out/$dir/RainbowAnalytics.dll" "$src" -luser32
  "$cc" "${flags[@]}" -o "$out/$sub/RainbowCrashReporter.exe" "$here/fake_reporter.c"
done

if [ "${OS:-}" = Windows_NT ]; then run=(); elif command -v "${WINE:-wine64}" >/dev/null; then run=("${WINE:-wine64}"); else
  echo "Built in $out. No Wine here: run harness.exe|harness32.exe <loader> <dll> on Windows (see run.sh)."; exit 0; fi
status=0
for p in "${plugins[@]}"; do
  read -r dir _ _ harness <<<"$p"
  loader=${dir%32}
  "${run[@]}" "$out/$harness" "$loader" "$out/$dir/RainbowAnalytics.dll" || status=1
done
exit $status
