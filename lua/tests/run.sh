#!/usr/bin/env bash
# Unit tests for the Lua mod libraries: lua/tests/run.sh
# Runs the shared core under LuaJIT (what Balatro, Garry's Mod and CET use), plain Lua 5.1 and Lua
# 5.4 (what Script Extender and UE4SS use) when installed, then each loader's adapter against a
# fake of that loader's API, then the native relay helper's test build, then checks that every
# package carries the same copy of the core.
set -uo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
cd "$here"
export LUA_PATH="$here/tests/?.lua;$here/core/?.lua;;"
status=0
luajit="${LUAJIT:-luajit}"
for t in tests/test_core.lua tests/test_steamodded.lua tests/test_gmod.lua tests/test_cet.lua; do
  "$luajit" "$t" || status=1
done
if command -v lua5.1 >/dev/null; then lua5.1 tests/test_core.lua || status=1; fi
lua54="${LUA54:-lua5.4}"
if command -v "$lua54" >/dev/null; then
  for t in tests/test_core.lua tests/test_bg3.lua tests/test_ue4ss.lua; do "$lua54" "$t" || status=1; done
else
  echo "FAIL Lua 5.4 isn't installed: the bg3 and ue4ss tests need it (apt install lua5.4)"; status=1
fi
tests/test_relay.sh || status=1
for copy in steamodded/RainbowAnalytics/rainbow_core.lua gmod/rainbow_analytics/lua/rainbow/core.lua cet/RainbowAnalytics/rainbow_core.lua \
    bg3/RainbowAnalytics/Mods/RainbowAnalytics/ScriptExtender/Lua/rainbow_core.lua ue4ss/Mods/shared/RainbowAnalytics/rainbow_core.lua; do
  if ! cmp -s core/rainbow_core.lua "$copy"; then
    echo "FAIL $copy differs from core/rainbow_core.lua (run lua/build.sh)"; status=1
  fi
done
# One version everywhere (CHANGELOG.md lists the places); the release workflow tags it
version=$(sed -n 's/^  _VERSION = "\(.*\)",$/\1/p' core/rainbow_core.lua)
for file in steamodded/RainbowAnalytics/main.lua gmod/rainbow_analytics/lua/rainbow/init.lua cet/RainbowAnalytics/init.lua \
    bg3/RainbowAnalytics/Mods/RainbowAnalytics/ScriptExtender/Lua/Rainbow.lua ue4ss/Mods/shared/RainbowAnalytics.lua; do
  grep -q "^local VERSION = \"$version\"$" "$file" || { echo "FAIL $file's VERSION isn't $version"; status=1; }
done
grep -q "\"version\": \"$version\"" steamodded/RainbowAnalytics/RainbowAnalytics.json || { echo "FAIL RainbowAnalytics.json's version isn't $version"; status=1; }
grep -q "\"version_number\": \"$version\"" steamodded/thunderstore/manifest.json || { echo "FAIL the Thunderstore manifest's version isn't $version"; status=1; }
grep -q "#define RAINBOW_RELAY_VERSION \"$version\"" relay/rainbow_relay.c || { echo "FAIL relay/rainbow_relay.c's version isn't $version"; status=1; }
grep -q "^## $version" CHANGELOG.md || { echo "FAIL CHANGELOG.md has no $version section"; status=1; }
exit $status
