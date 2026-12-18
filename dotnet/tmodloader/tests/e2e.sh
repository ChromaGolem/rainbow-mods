#!/usr/bin/env bash
# End-to-end test of the tModLoader mod in a real tModLoader dedicated server, against the
# Rails collector in ChromaGolem/rainbow-analytics:
#   RAINBOW_APP_DIR=../rainbow-analytics dotnet/tmodloader/tests/e2e.sh
# Needs what run.sh needs plus a test database (DATABASE_URL, RAILS_ENV=test). Builds the mods
# (run.sh), makes two Terraria mods on Rails, starts Rails on port 3996, starts tModLoader's server
# with Rainbow and the two test mods enabled, lets it load to the world prompt, stops it, and checks
# what each mod received: its own events and errors, and nothing that belongs to the other mod or
# to no Rainbow mod. Then deletes the studio it made.
set -euo pipefail
repo="$(cd "$(dirname "$0")/../../.." && pwd)"
app="${RAINBOW_APP_DIR:-$repo/../rainbow-analytics}"
[ -x "$app/bin/rails" ] || { echo "Set RAINBOW_APP_DIR to a checkout of ChromaGolem/rainbow-analytics (the collector this test runs against)"; exit 1; }
app="$(cd "$app" && pwd)"
here="$repo/dotnet/tmodloader/tests"
mods_dir="$repo/dotnet"
version="${TML_VERSION:-v2026.11.2.1}"
tml="${TML_DIR:-$mods_dir/.cache/tml-$version}"
save="${TML_SAVE:-$mods_dir/.cache/tml-save}"
export TML_DIR="$tml" TML_SAVE="$save"
"$here/run.sh"

cd "$app"
export RAILS_ENV=test
port=3996
work="$(mktemp -d)"
read -r call_key direct_key < <(bin/rails runner "$here"/e2e/e2e_setup.rb | tail -1)

bin/rails server -p "$port" -b 127.0.0.1 -P "$work/server.pid" >tmp/tmodloader-e2e-server.log 2>&1 &
server=$!
tml_pid=""
cleanup() {
  [ -n "$tml_pid" ] && kill "$tml_pid" 2>/dev/null || true
  kill $server 2>/dev/null || true
  bin/rails runner 'Studio.where(name: "tModLoader e2e studio").destroy_all' || true
  rm -rf "$work"
}
trap cleanup EXIT
for _ in $(seq 1 60); do
  curl -s -o /dev/null "http://127.0.0.1:$port/up" && break
  sleep 1
done

mods_folder="$(dirname "$(find "$save" -name RainbowAnalytics.tmod | head -1)")"
echo '["RainbowAnalytics","RainbowE2E","RainbowE2EDirect"]' >"$mods_folder/enabled.json"

echo "== tModLoader server"
# The server loads every enabled mod, then waits at "Choose World"; stdin stays open until we stop it.
mkfifo "$work/stdin"
(cd "$tml" && RAINBOW_HOST="http://127.0.0.1:$port" RAINBOW_E2E_KEY_CALL="$call_key" RAINBOW_E2E_KEY_DIRECT="$direct_key" \
  exec dotnet tModLoader.dll -server -nosteam -tmlsavedirectory "$save" <"$work/stdin" >"$work/tml.log" 2>&1) &
tml_pid=$!
exec 3>"$work/stdin"
for _ in $(seq 1 180); do
  grep -q "Choose World" "$work/tml.log" && break
  kill -0 "$tml_pid" 2>/dev/null || { cat "$work/tml.log"; echo "tModLoader exited early"; exit 1; }
  sleep 1
done
grep -q "Choose World" "$work/tml.log" || { cat "$work/tml.log"; echo "tModLoader never reached the world prompt"; exit 1; }
grep -E "Adding Content: Rainbow" "$work/tml.log"
sleep 10 # the core sends on its own background thread
exec 3>&-
kill "$tml_pid" 2>/dev/null || true
wait "$tml_pid" 2>/dev/null || true
tml_pid=""

log="$(ls -t "$tml"/tModLoader-Logs/server*.log | head -1)"
grep -E "E2E (call|direct)" "$log" || { cat "$log" | tail -50; echo "the test mods didn't run"; exit 1; }
grep -q "E2E call registered=True unknown_call=False" "$log" || { echo "Mod.Call register/unknown call answered wrong"; exit 1; }
grep -q "E2E direct active=True" "$log" || { echo "the direct reference handle isn't active"; exit 1; }
bin/rails runner "$here"/e2e/e2e_check.rb
