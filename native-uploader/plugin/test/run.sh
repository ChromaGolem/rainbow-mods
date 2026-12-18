#!/usr/bin/env bash
# Builds each plugin and the harness, lays them out the way the mod installs them, and loads each
# plugin like its loader does. On Windows run the printed commands; on Linux it uses Wine when
# installed (WINE=wine64). Needs MinGW-w64.
#   plugin/test/run.sh [out dir]
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="${1:-$(mktemp -d)}"
cc=${CC:-x86_64-w64-mingw32-gcc}
src="$here/../rainbow_plugin.c"
flags=(-O2 -s -std=c11 -Wall -Wextra -Werror -static-libgcc)
mkdir -p "$out/skse/RainbowAnalytics" "$out/f4se/RainbowAnalytics" "$out/red4ext"
"$cc" "${flags[@]}" -shared -DRAINBOW_SKSE -o "$out/skse/RainbowAnalytics.dll" "$src" -luser32
"$cc" "${flags[@]}" -shared -DRAINBOW_F4SE -o "$out/f4se/RainbowAnalytics.dll" "$src" -luser32
"$cc" "${flags[@]}" -shared -DRAINBOW_RED4EXT -o "$out/red4ext/RainbowAnalytics.dll" "$src" -luser32
"$cc" "${flags[@]}" -municode -o "$out/harness.exe" "$here/harness.c"
for d in skse/RainbowAnalytics f4se/RainbowAnalytics red4ext; do "$cc" "${flags[@]}" -o "$out/$d/RainbowCrashReporter.exe" "$here/fake_reporter.c"; done

if [ "${OS:-}" = Windows_NT ]; then run=(); elif command -v "${WINE:-wine64}" >/dev/null; then run=("${WINE:-wine64}"); else
  echo "Built in $out. No Wine here: run harness.exe skse|f4se|red4ext <dll> on Windows."; exit 0; fi
status=0
for l in skse f4se red4ext; do "${run[@]}" "$out/harness.exe" "$l" "$out/$l/RainbowAnalytics.dll" || status=1; done
exit $status
