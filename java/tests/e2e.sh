#!/usr/bin/env bash
# End-to-end test of the Java mod core against the Rails collector in ChromaGolem/rainbow-analytics:
#   RAINBOW_APP_DIR=../rainbow-analytics java/tests/e2e.sh
# Needs a test database (DATABASE_URL, RAILS_ENV=test) and a JDK 17+. Starts the server on port 3996,
# plays a Fabric-like launch (events, errors, an uncaught exception, last run's crash report), checks
# what was stored, checks that a dev run goes to Development data, then deletes the studio it made.
set -euo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
app="${RAINBOW_APP_DIR:-$repo/../rainbow-analytics}"
[ -x "$app/bin/rails" ] || { echo "Set RAINBOW_APP_DIR to a checkout of ChromaGolem/rainbow-analytics (the collector this test runs against)"; exit 1; }
app="$(cd "$app" && pwd)"
java_dir="$repo/java"
cd "$app"
export RAILS_ENV=test
port=3996
gradle_cmd="${GRADLE:-gradle}"

read -r key signing_key < <(bin/rails runner "$java_dir"/tests/e2e_setup.rb | tail -1)

bin/rails server -p "$port" -b 127.0.0.1 -P tmp/pids/java-mods-e2e.pid >tmp/java-mods-e2e-server.log 2>&1 &
server=$!
cleanup() {
  kill $server 2>/dev/null || true
  bin/rails runner 'Studio.where(name: "Java mod core e2e studio").destroy_all' || true
}
trap cleanup EXIT
for _ in $(seq 1 60); do
  curl -s -o /dev/null "http://127.0.0.1:$port/up" && break
  sleep 1
done

run() {
  local mode="$1" output user_id
  output=$(RAINBOW_HOST="http://127.0.0.1:$port" RAINBOW_KEY="$key" RAINBOW_SIGNING_KEY="$signing_key" \
    timeout 180 "$gradle_cmd" -p "$java_dir" -q --console=plain :core:e2e -Pe2eMode="$mode" 2>&1) || { echo "$output"; return 1; }
  echo "$output" | grep -E "E2E|WARN" || true
  user_id=$(sed -nE 's/.*E2E user_id=([^ ]+).*/\1/p' <<<"$output" | head -1)
  [ -n "$user_id" ] || { echo "$output"; return 1; }
  grep -q "queued_left=0" <<<"$output" || { echo "events were left in the queue"; return 1; }
  bin/rails runner "$java_dir"/tests/e2e_check.rb "$mode" "$user_id"
}

run full
run dev
