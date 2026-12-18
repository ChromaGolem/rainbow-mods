#!/usr/bin/env bash
# Builds Rainbow's native relay helper (rainbow_relay.c) for each Lua runtime that needs one.
#   lua/relay/build.sh            Windows dlls (needs x86_64-w64-mingw32-gcc) + the test CLI
#   lua/relay/build.sh cli        only the test CLI (any C compiler)
# Output in lua/relay/out/ (not committed):
#   bg3/RainbowAnalytics.dll    Baldur's Gate 3: bin\NativeMods\ (Native Mod Loader)
#   ue4ss/main.dll              Hogwarts Legacy: Mods\RainbowAnalytics\dlls\ (UE4SS)
#   rainbow-relay               command line build for the tests (plain http only)
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p out/bg3 out/ue4ss
cc="${CC:-cc}"
"$cc" -std=c99 -D_POSIX_C_SOURCE=200809L -O2 -Wall -Wextra -Wno-format-truncation -DRAINBOW_RELAY_CLI -o out/rainbow-relay rainbow_relay.c
[ "${1:-}" = "cli" ] && exit 0
mingw="${MINGW_CC:-x86_64-w64-mingw32-gcc}"
flags=(-std=c99 -O2 -Wall -Wextra -Wno-format-truncation -shared -static-libgcc -s -Wl,--no-insert-timestamp)
"$mingw" "${flags[@]}" -DRAINBOW_BG3 -o out/bg3/RainbowAnalytics.dll rainbow_relay.c -lwinhttp -lshell32 -lole32 -luuid -lversion
"$mingw" "${flags[@]}" -DRAINBOW_UE4SS -o out/ue4ss/main.dll rainbow_relay.c -lwinhttp -lshell32 -lole32 -luuid -lversion

"$mingw" -std=c99 -O2 -Wall -Wextra -Wno-cast-function-type -static-libgcc -o out/relay-harness.exe harness.c
echo "built out/bg3/RainbowAnalytics.dll, out/ue4ss/main.dll, out/relay-harness.exe and out/rainbow-relay"
