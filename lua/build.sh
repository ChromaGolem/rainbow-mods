#!/usr/bin/env bash
# Copies the shared core into every loader package (each package must work on its own when a
# player drops its folder into the game). tests/run.sh fails when a copy is out of date.
set -euo pipefail
cd "$(dirname "$0")"
cp core/rainbow_core.lua steamodded/RainbowAnalytics/rainbow_core.lua
cp core/rainbow_core.lua gmod/rainbow_analytics/lua/rainbow/core.lua
cp core/rainbow_core.lua cet/RainbowAnalytics/rainbow_core.lua
cp core/rainbow_core.lua bg3/RainbowAnalytics/Mods/RainbowAnalytics/ScriptExtender/Lua/rainbow_core.lua
cp core/rainbow_core.lua ue4ss/Mods/shared/RainbowAnalytics/rainbow_core.lua
echo "core copied into steamodded, gmod, cet, bg3 and ue4ss"
