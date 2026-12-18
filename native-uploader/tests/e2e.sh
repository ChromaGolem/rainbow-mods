#!/usr/bin/env bash
# End-to-end test of the Rainbow Analytics mod's reporter against the Rails collector in ChromaGolem/rainbow-analytics:
#   RAINBOW_APP_DIR=../rainbow-analytics native-uploader/tests/e2e.sh
# Needs Go and a test database (DATABASE_URL, RAILS_ENV=test). Builds the reporter, makes a mod per game
# (Skyrim, Fallout 4, Cyberpunk 2077; New Vegas and Starfield once the app has those host games), lays out a fake PC (Documents, Steam library, game folders,
# Mod Organizer 2 instance, REDengine ReportQueue) holding one crash per game, runs the reporter
# set to send, sends a test crash, checks what was stored, then deletes the studio it made.
set -euo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
app="${RAINBOW_APP_DIR:-$repo/../rainbow-analytics}"
[ -x "$app/bin/rails" ] || { echo "Set RAINBOW_APP_DIR to a checkout of ChromaGolem/rainbow-analytics (the collector this test runs against)"; exit 1; }
app="$(cd "$app" && pwd)"
uploader="$repo/native-uploader"
cd "$app"
export RAILS_ENV=test
port=3996

keys=$(bin/rails runner "$uploader"/tests/e2e/e2e_setup.rb | tail -1)
if [ "$keys" = skip ]; then
  echo "This app has no mod keys yet (server foundations for mods not merged): skipping the e2e test."
  exit 0
fi
read -r skyrim_key fallout_key cyberpunk_key newvegas_key starfield_key <<<"$keys"

work=$(mktemp -d)
bin="$work/RainbowCrashReporter"
(cd "$uploader" && go build -o "$bin" ./cmd/RainbowCrashReporter && go build -o "$work/makedump" ./tests/makedump)

bin/rails server -p "$port" -b 127.0.0.1 -P tmp/pids/native-uploader-e2e.pid >tmp/native-uploader-e2e-server.log 2>&1 &
server=$!
cleanup() {
  kill $server 2>/dev/null || true
  bin/rails runner 'Studio.where(name: "Native crash reporter e2e studio").destroy_all' || true
  rm -rf "$work"
}
trap cleanup EXIT
for _ in $(seq 1 60); do
  curl -s -o /dev/null "http://127.0.0.1:$port/up" && break
  sleep 1
done

# The fake PC
docs="$work/Documents"; local="$work/AppData/Local"; games="$work/Games"
skyrim="$games/Skyrim Special Edition"; fallout="$games/Fallout 4"; cyberpunk="$games/Cyberpunk 2077"
mkdir -p "$docs/My Games/Skyrim Special Edition/SKSE" "$docs/My Games/Fallout4/F4SE" "$skyrim/Data/Rainbow" "$fallout/Data/Rainbow" \
  "$cyberpunk/bin/x64" "$local/ModOrganizer/Cyberpunk/mods/Night City Traffic/Rainbow"
touch "$skyrim/SkyrimSE.exe" "$fallout/Fallout4.exe" "$cyberpunk/bin/x64/Cyberpunk2077.exe"
printf '[General]\ngameName=Cyberpunk 2077\ngamePath=@ByteArray(%s)\n' "$cyberpunk" >"$local/ModOrganizer/Cyberpunk/ModOrganizer.ini"
cat >"$skyrim/Data/Rainbow/frostfall-tweaks.json" <<JSON
{ "rainbow": 1, "id": "frostfall-tweaks", "name": "Frostfall Tweaks", "version": "2.1.0", "key": "$skyrim_key", "dlls": ["FrostfallTweaks.dll"], "scripts": ["FFT_*"] }
JSON
cat >"$fallout/Data/Rainbow/sanctuary-overhaul.json" <<JSON
{ "rainbow": 1, "id": "sanctuary-overhaul", "version": "0.4", "key": "$fallout_key", "plugins": ["Sanctuary Overhaul.esp"] }
JSON
cat >"$local/ModOrganizer/Cyberpunk/mods/Night City Traffic/Rainbow/night-city-traffic.json" <<JSON
{ "rainbow": 1, "id": "night-city-traffic", "version": "0.9.2", "key": "$cyberpunk_key", "dlls": ["NightCityTraffic.dll"], "paths": ["r6/scripts/NightCityTraffic/"] }
JSON
cp "$uploader/testdata/fallout4/crash-2026-12-17-09-41-22.log" "$docs/My Games/Fallout4/F4SE/crash-$(date +%Y-%m-%d-%H-%M-%S).log"
report="$local/REDEngine/ReportQueue/Cyberpunk2077-$(date +%Y%m%d-%H%M%S)-1234-5678"
mkdir -p "$report"
"$work/makedump" "$report/Cyberpunk2077.dmp" NightCityTraffic.dll
# Crash files younger than a minute may still be being written; age them
find "$docs" "$local/REDEngine" -mindepth 1 -exec touch -d '5 minutes ago' {} +

export RAINBOW_DOCUMENTS="$docs" LOCALAPPDATA="$local" RAINBOW_REPORTER_DIR="$work/state" RAINBOW_HOST="http://127.0.0.1:$port"
"$bin" settings game-dir skyrimse "$skyrim" >/dev/null
"$bin" settings game-dir fallout4 "$fallout" >/dev/null
"$bin" check
"$bin" settings consent always >/dev/null
"$bin" scan --gui

# Skyrim the way players get it: the SKSE plugin starts the reporter with the game's pid; the game
# crashes (Crash Logger writes its log), the process ends, the reporter reads the log and sends
printf '[Rainbow]\nSendCrashReports=true\nAskBeforeSending=false\n' >"$work/RainbowAnalytics.ini"
sleep 3 &
game_pid=$!
"$bin" game-session --game-exe "$skyrim/SkyrimSE.exe" --pid "$game_pid" --ini "$work/RainbowAnalytics.ini" &
session=$!
cp "$uploader/testdata/skyrim/crash-2026-12-18-20-15-03.log" "$docs/My Games/Skyrim Special Edition/SKSE/crash-$(date +%Y-%m-%d-%H-%M-%S).log"
wait "$game_pid"
wait "$session"

expected=3
# New Vegas the way players get it (an x86 game, Crash Logger rewriting CrashLogger.log every launch):
# the NVSE plugin starts the reporter, the game crashes, the reporter reads CrashLogger.log
if [ "${newvegas_key:--}" != - ]; then
  newvegas="$games/Fallout New Vegas"
  mkdir -p "$newvegas/Data/Rainbow"
  touch "$newvegas/FalloutNV.exe"
  cat >"$newvegas/Data/Rainbow/wasteland-fixes.json" <<JSON
{ "rainbow": 1, "id": "wasteland-fixes", "name": "Wasteland Fixes", "version": "1.3.0", "key": "$newvegas_key", "dlls": ["WastelandFixes.dll"], "plugins": ["Wasteland Fixes.esp"] }
JSON
  echo "Lucky Gecko version 5.17 at $(date '+%Y-%m-%d %H:%M:%S')" >"$newvegas/CrashLogger.log"
  sleep 3 &
  game_pid=$!
  "$bin" game-session --game-exe "$newvegas/FalloutNV.exe" --pid "$game_pid" --ini "$work/RainbowAnalytics.ini" &
  session=$!
  cp "$uploader/testdata/falloutnv/CrashLogger.log" "$newvegas/CrashLogger.log"
  wait "$game_pid"
  wait "$session"
  expected=$((expected + 1))
fi
# Starfield: a Trainwreck log found by a plain scan
if [ "${starfield_key:--}" != - ]; then
  starfield="$games/Starfield"
  mkdir -p "$starfield/Data/Rainbow" "$docs/My Games/Starfield/SFSE/Crashlogs"
  touch "$starfield/Starfield.exe"
  cat >"$starfield/Data/Rainbow/better-ship-parts.json" <<JSON
{ "rainbow": 1, "id": "better-ship-parts", "version": "0.6.1", "key": "$starfield_key", "dlls": ["BetterShipParts.dll"] }
JSON
  log="$docs/My Games/Starfield/SFSE/Crashlogs/$(date +%Y-%m-%d-%H-%M-%S).log"
  cp "$uploader/testdata/starfield/2026-12-18-20-15-03.log" "$log"
  touch -d '5 minutes ago' "$log"
  "$bin" settings game-dir starfield "$starfield" >/dev/null
  "$bin" scan --gui
  expected=$((expected + 1))
fi

"$bin" test frostfall-tweaks
grep -c . "$work/state/sent.log" | grep -qx "$expected" || { echo "sent.log should list $expected reports"; cat "$work/state/sent.log"; exit 1; }

bin/rails runner "$uploader"/tests/e2e/e2e_check.rb
