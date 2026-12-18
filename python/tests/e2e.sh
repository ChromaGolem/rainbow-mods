#!/usr/bin/env bash
# End-to-end test of the Sims 4 library against the Rails collector in ChromaGolem/rainbow-analytics:
#   RAINBOW_APP_DIR=../rainbow-analytics PYTHON37=python3.7 python/tests/e2e.sh
# Needs a test database (DATABASE_URL, RAILS_ENV=test) and a collector that knows the-sims-4 as a
# mod host. Builds the .ts4script, starts the server on port 3996, runs one game session with the
# built archive (tests/e2e/driver.py) over real HTTP, checks what was stored, then deletes the
# studio it made.
set -euo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
app="${RAINBOW_APP_DIR:-$repo/../rainbow-analytics}"
[ -x "$app/bin/rails" ] || { echo "Set RAINBOW_APP_DIR to a checkout of ChromaGolem/rainbow-analytics (the collector this test runs against)"; exit 1; }
app="$(cd "$app" && pwd)"
py_dir="$repo/python"
python37="${PYTHON37:-python3.7}"
dist="$(mktemp -d)"
python3 "$py_dir/tools/build.py" --python "$python37" --out "$dist" >/dev/null
cd "$app"
export RAILS_ENV=test
port=3996

key=$(bin/rails runner "$py_dir"/tests/e2e/e2e_setup.rb | tail -1)

bin/rails server -p "$port" -b 127.0.0.1 -P tmp/pids/sims4-mods-e2e.pid >tmp/sims4-mods-e2e-server.log 2>&1 &
server=$!
cleanup() {
  kill $server 2>/dev/null || true
  rm -rf "$dist"
  bin/rails runner 'Studio.where(name: "Sims 4 mods e2e studio").destroy_all' || true
}
trap cleanup EXIT
for _ in $(seq 1 60); do
  curl -s -o /dev/null "http://127.0.0.1:$port/up" && break
  sleep 1
done

output=$("$python37" -I "$py_dir/tests/e2e/driver.py" "http://127.0.0.1:$port" "$key" "$dist/rainbow_analytics.ts4script" 2>&1) || { echo "$output"; exit 1; }
echo "$output" | grep -E "E2E" || true
user_id=$(sed -nE 's/.*E2E user_id=([^ ]+).*/\1/p' <<<"$output" | head -1)
[ -n "$user_id" ] || { echo "$output"; exit 1; }
grep -q "queued=0" <<<"$output" || { echo "events left unsent"; echo "$output"; exit 1; }
bin/rails runner "$py_dir"/tests/e2e/e2e_check.rb "$key" "$user_id"
