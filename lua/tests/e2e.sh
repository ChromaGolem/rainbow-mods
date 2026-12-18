#!/usr/bin/env bash
# End-to-end test of the Lua mod libraries against the Rails collector in ChromaGolem/rainbow-analytics:
#   RAINBOW_APP_DIR=../rainbow-analytics lua/tests/e2e.sh
# Needs a test database (DATABASE_URL, RAILS_ENV=test) and the mod key support from the server
# (rbm_ keys, mod columns, modpacks). Starts the server on port 3996, runs each adapter (Steamodded,
# Garry's Mod, CET) against its loader fake with real HTTP, checks what was stored, then deletes
# the studio it made.
set -euo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
app="${RAINBOW_APP_DIR:-$repo/../rainbow-analytics}"
[ -x "$app/bin/rails" ] || { echo "Set RAINBOW_APP_DIR to a checkout of ChromaGolem/rainbow-analytics (the collector this test runs against)"; exit 1; }
app="$(cd "$app" && pwd)"
lua_dir="$repo/lua"
cd "$app"
export RAILS_ENV=test
export LUA_PATH="$lua_dir/tests/?.lua;$lua_dir/core/?.lua;;"
port=3996
luajit="${LUAJIT:-luajit}"

read -r balatro_key gmod_key cet_key < <(bin/rails runner "$lua_dir"/tests/e2e/e2e_setup.rb | tail -1)

bin/rails server -p "$port" -b 127.0.0.1 -P tmp/pids/lua-mods-e2e.pid >tmp/lua-mods-e2e-server.log 2>&1 &
server=$!
cleanup() {
  kill $server 2>/dev/null || true
  bin/rails runner 'Studio.where(name: "Lua mods e2e studio").destroy_all' || true
}
trap cleanup EXIT
for _ in $(seq 1 60); do
  curl -s -o /dev/null "http://127.0.0.1:$port/up" && break
  sleep 1
done

run() {
  local stack="$1" key="$2" output user_id
  output=$(cd "$lua_dir" && "$luajit" tests/e2e/driver.lua "$stack" "http://127.0.0.1:$port" "$key" 2>&1) || { echo "$output"; return 1; }
  echo "$output" | grep -E "E2E|HTTP" || true
  user_id=$(sed -nE 's/.*E2E user_id=([^ ]+).*/\1/p' <<<"$output" | head -1)
  [ -n "$user_id" ] || { echo "$output"; return 1; }
  grep -q "queued=0" <<<"$output" || { echo "$stack: events left unsent"; return 1; }
  bin/rails runner "$lua_dir"/tests/e2e/e2e_check.rb "$stack" "$key" "$user_id"
}

run steamodded "$balatro_key"
run gmod "$gmod_key"
run cet "$cet_key"
