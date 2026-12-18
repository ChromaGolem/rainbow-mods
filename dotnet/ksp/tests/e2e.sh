#!/usr/bin/env bash
# End-to-end test of the KSP plugin against the Rails collector in ChromaGolem/rainbow-analytics:
#   RAINBOW_APP_DIR=../rainbow-analytics dotnet/ksp/tests/e2e.sh
# Needs the .NET 8 SDK and a test database (DATABASE_URL, RAILS_ENV=test). Builds the plugin, then
# tests/e2e/KspE2E: a stand-in KSP process with a GameData folder, the plugin's real settings, GameData
# reading and log-prefix matching, feeding Unity-format log lines. The registered mod's exception and its
# own [Prefix] error must arrive; another mod's and the game's must not. It doesn't run KSP itself
# (tests/run.sh checks the plugin binds against KSP's own assemblies instead).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
app="${RAINBOW_APP_DIR:-$repo/../rainbow-analytics}"
[ -x "$app/bin/rails" ] || { echo "Set RAINBOW_APP_DIR to a checkout of ChromaGolem/rainbow-analytics (the collector this test runs against)"; exit 1; }
app="$(cd "$app" && pwd)"
export RAILS_ENV=test
port=3994
work="$(mktemp -d)"

[ -f "$here/../GameData/RainbowAnalytics/Plugins/RainbowAnalytics.KSP.dll" ] || "$here/run.sh"
dotnet build "$here/e2e/KspE2E" -c Release -o "$work/host" -nologo -v quiet
cd "$app"
read -r key secret < <(bin/rails runner "$repo/dotnet/bannerlord/tests/e2e/e2e_setup.rb" "E2E KSP Mod" | tail -1)
[ "$secret" = "-" ] && secret=""

bin/rails server -p "$port" -b 127.0.0.1 -P "$work/server.pid" >tmp/mods-ksp-e2e-server.log 2>&1 &
server=$!
cleanup() {
  kill $server 2>/dev/null || true
  bin/rails runner 'Studio.where(name: "Mods adapters e2e studio").destroy_all' || true
  rm -rf "$work"
}
trap cleanup EXIT
for _ in $(seq 1 60); do curl -s -o /dev/null "http://127.0.0.1:$port/up" && break; sleep 1; done

output=$(RAINBOW_HOST="http://127.0.0.1:$port" RAINBOW_KEY="$key" RAINBOW_SECRET="$secret" RAINBOW_DATA_DIR="$work/ksp" \
  dotnet "$work/host/KspE2E.dll" 2>&1) || { echo "$output"; exit 1; }
echo "$output" | grep -E "E2E|Warning" || true
user_id=$(sed -nE 's/.*E2E user_id=([^ ]+).*/\1/p' <<<"$output")
bin/rails runner "$repo/dotnet/bannerlord/tests/e2e/e2e_check.rb" "E2E KSP Mod" "$user_id" rainbow-ksp kerbal-space-program 1.12.5 \
  "error:error:FakeModB.ModB.Boom" "error:error:[BetterBurnLog] Couldn't read burn table C:\\Users\\<user>" \
  "noerror:MechJebCore" "noerror:The game itself broke" "noerror:Jane Doe" "crumb:Staged"
echo "KSP end-to-end test passed"
