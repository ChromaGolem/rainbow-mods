#!/usr/bin/env bash
# Unit tests for the Lua mod libraries: lua/tests/run.sh
# Runs the shared core under LuaJIT (what Balatro, Garry's Mod and CET use) and plain Lua 5.1 when
# installed, then each loader's adapter against a fake of that loader's API, then checks that every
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
for copy in steamodded/RainbowAnalytics/rainbow_core.lua gmod/rainbow_analytics/lua/rainbow/core.lua cet/RainbowAnalytics/rainbow_core.lua; do
  if ! cmp -s core/rainbow_core.lua "$copy"; then
    echo "FAIL $copy differs from core/rainbow_core.lua (run lua/build.sh)"; status=1
  fi
done
# One version everywhere (CHANGELOG.md lists the places); the release workflow tags it
version=$(sed -n 's/^  _VERSION = "\(.*\)",$/\1/p' core/rainbow_core.lua)
for file in steamodded/RainbowAnalytics/main.lua gmod/rainbow_analytics/lua/rainbow/init.lua cet/RainbowAnalytics/init.lua; do
  grep -q "^local VERSION = \"$version\"$" "$file" || { echo "FAIL $file's VERSION isn't $version"; status=1; }
done
grep -q "\"version\": \"$version\"" steamodded/RainbowAnalytics/RainbowAnalytics.json || { echo "FAIL RainbowAnalytics.json's version isn't $version"; status=1; }
grep -q "\"version_number\": \"$version\"" steamodded/thunderstore/manifest.json || { echo "FAIL the Thunderstore manifest's version isn't $version"; status=1; }
grep -q "^## $version" CHANGELOG.md || { echo "FAIL CHANGELOG.md has no $version section"; status=1; }
exit $status
