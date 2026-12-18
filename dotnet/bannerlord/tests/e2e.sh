#!/usr/bin/env bash
# End-to-end test of the Bannerlord module's crash path against the Rails collector in ChromaGolem/rainbow-analytics:
#   RAINBOW_APP_DIR=../rainbow-analytics dotnet/bannerlord/tests/e2e.sh
# Needs the .NET 8 SDK and a test database (DATABASE_URL, RAILS_ENV=test). Builds the module, then
# tests/e2e/BannerlordE2E: a stand-in game process with the module's real settings, module matching and
# Harmony crash hooks on a stand-in engine tick. Each run crashes and exits at once, as Bannerlord does:
# a crash through a registered module must reach the collector before the exit, and the game's own
# crash must not be sent. It doesn't run Bannerlord itself (tests/run.sh checks the game's API instead).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
app="${RAINBOW_APP_DIR:-$repo/../rainbow-analytics}"
[ -x "$app/bin/rails" ] || { echo "Set RAINBOW_APP_DIR to a checkout of ChromaGolem/rainbow-analytics (the collector this test runs against)"; exit 1; }
app="$(cd "$app" && pwd)"
export RAILS_ENV=test
port=3995
work="$(mktemp -d)"

[ -f "$here/../RainbowAnalytics/bin/Win64_Shipping_Client/RainbowAnalytics.Bannerlord.dll" ] || "$here/run.sh"
dotnet build "$here/e2e/BannerlordE2E" -c Release -o "$work/host" -nologo -v quiet
cd "$app"
read -r key secret < <(bin/rails runner "$here/e2e/e2e_setup.rb" "E2E Bannerlord Mod" | tail -1)
[ "$secret" = "-" ] && secret=""

bin/rails server -p "$port" -b 127.0.0.1 -P "$work/server.pid" >tmp/mods-bannerlord-e2e-server.log 2>&1 &
server=$!
cleanup() {
  kill $server 2>/dev/null || true
  bin/rails runner 'Studio.where(name: "Mods adapters e2e studio").destroy_all' || true
  rm -rf "$work"
}
trap cleanup EXIT
for _ in $(seq 1 60); do curl -s -o /dev/null "http://127.0.0.1:$port/up" && break; sleep 1; done

for crash in game mod; do
  echo "== a crash through the $crash's code"
  set +e
  output=$(RAINBOW_HOST="http://127.0.0.1:$port" RAINBOW_KEY="$key" RAINBOW_SECRET="$secret" RAINBOW_DATA_DIR="$work/state-$crash" \
    RAINBOW_CRASH="$crash" dotnet "$work/host/BannerlordE2E.dll" 2>&1)
  status=$?
  set -e
  echo "$output" | grep -E "E2E|Warning" || true
  [ "$status" = 3 ] || { echo "$output"; echo "the stand-in game didn't crash (exit $status)"; exit 1; }
  grep -q "watched=1" <<<"$output" || { echo "the crash hook wasn't installed"; exit 1; }
  user_id=$(sed -nE 's/.*E2E user_id=([^ ]+).*/\1/p' <<<"$output")
  if [ "$crash" = mod ]; then
    bin/rails runner "$here/e2e/e2e_check.rb" "E2E Bannerlord Mod" "$user_id" rainbow-bannerlord bannerlord 1.2.12.77991 \
      "error:critical:FakeModB.ModB.Boom" "crumb:Entered a siege"
  else
    bin/rails runner "$here/e2e/e2e_check.rb" "E2E Bannerlord Mod" "$user_id" rainbow-bannerlord bannerlord 1.2.12.77991 \
      "noerror:The game itself broke"
  fi
done
echo "Bannerlord end-to-end test passed"
