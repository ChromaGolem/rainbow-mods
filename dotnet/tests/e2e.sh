#!/usr/bin/env bash
# End-to-end test of the C# mod core against the Rails collector in ChromaGolem/rainbow-analytics:
#   RAINBOW_APP_DIR=../rainbow-analytics dotnet/tests/e2e.sh
# Needs the .NET 8 SDK and a test database (DATABASE_URL, RAILS_ENV=test). Builds tests/e2e/ModHostE2E,
# a stand-in game process with a loader host and two mods (one Harmony-patches the "game"), starts the
# server on port 3996, runs it in notice mode and in ask mode, checks what each mod's game stored, then
# deletes the studio it made so the Rails tests' fixtures still load afterwards. It doesn't run a real
# game: the adapters are checked against the loaders' real dlls by tests/run.sh (BindCheck).
set -euo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
app="${RAINBOW_APP_DIR:-$repo/../rainbow-analytics}"
[ -x "$app/bin/rails" ] || { echo "Set RAINBOW_APP_DIR to a checkout of ChromaGolem/rainbow-analytics (the collector this test runs against)"; exit 1; }
app="$(cd "$app" && pwd)"
here="$repo/dotnet/tests"
cd "$app"
export RAILS_ENV=test
port=3996
work="$(mktemp -d)"

dotnet build "$here/e2e/ModHostE2E" -c Release -o "$work/host" -nologo -v quiet
read -r key_a secret_a key_b secret_b < <(bin/rails runner "$here"/e2e/e2e_setup.rb | tail -1)
[ "$secret_a" = "-" ] && secret_a="" && secret_b="" && echo "Sending with send-only mod keys"

bin/rails server -p "$port" -b 127.0.0.1 -P "$work/server.pid" >tmp/mods-e2e-server.log 2>&1 &
server=$!
cleanup() {
  kill $server 2>/dev/null || true
  bin/rails runner 'Studio.where(name: "Mods C# e2e studio").destroy_all' || true
  rm -rf "$work"
}
trap cleanup EXIT
for _ in $(seq 1 60); do
  curl -s -o /dev/null "http://127.0.0.1:$port/up" && break
  sleep 1
done

for mode in notice ask; do
  echo "== $mode mode"
  # Each run is a new game install: its own data folder, so its own install id
  output=$(RAINBOW_HOST="http://127.0.0.1:$port" RAINBOW_KEY_A="$key_a" RAINBOW_SECRET_A="$secret_a" RAINBOW_KEY_B="$key_b" \
    RAINBOW_SECRET_B="$secret_b" RAINBOW_DATA_DIR="$work/state-$mode" RAINBOW_MODE="$mode" dotnet "$work/host/ModHostE2E.dll" 2>&1) || { echo "$output"; exit 1; }
  echo "$output" | grep -E "E2E|NOTICE|ASK|Warning" || true
  user_id=$(sed -nE 's/.*E2E user_id=([^ ]+).*/\1/p' <<<"$output")
  if [ "$mode" = notice ]; then grep -q "notices=1" <<<"$output" || { echo "$output"; echo "the notice wasn't shown once"; exit 1; }; fi
  if [ "$mode" = ask ]; then grep -q "asks=1 *$\|asks=1$" <<<"$output" || { echo "$output"; echo "the player wasn't asked exactly once"; exit 1; }; fi
  bin/rails runner "$here"/e2e/e2e_check.rb "$user_id" $([ "$mode" = ask ] && echo ask)
done
