#!/usr/bin/env bash
# Tests the native relay helper (relay/rainbow_relay.c) through its command line build against a
# small local HTTP server: what it sends, what it refuses, the answer file, and that it never
# sends one request twice. The Windows dlls are the same code with WinHTTP for the sending.
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
CC="${CC:-cc}" "$here/relay/build.sh" cli >/dev/null
work="$(mktemp -d)"
trap 'kill $server 2>/dev/null || true; rm -rf "$work"' EXIT
python3 -I "$here/tests/relay_server.py" "$work/port" "$work/log" &
server=$!
for _ in $(seq 1 50); do [ -s "$work/port" ] && break; sleep 0.1; done
port=$(cat "$work/port")
relay="$work/relay"
mkdir -p "$relay"
fail() { echo "FAIL relay: $1"; exit 1; }
key="rbm_$(printf 'a%.0s' $(seq 1 32))"
body='[{"category":"design","event_id":"x"}]'
req() { printf 'RAINBOW-RELAY 1\nid: %s\nkey: %s\nlength: %s\n\n%s' "$1" "$2" "${#3}" "$3" > "$relay/$4.request"; }
run() { "$here/relay/out/rainbow-relay" "$relay" "http://127.0.0.1:$port" --once "$@"; }

req 1 "$key" "$body" one
[ "$(run)" = "sent 1" ] || fail "didn't send a good request"
grep -q "^POST /v2/$key/events " "$work/log" || fail "wrong path: $(cat "$work/log")"
grep -q "$body" "$work/log" || fail "body not sent as is"
grep -q "^id: 1$" "$relay/one.response" && grep -q "^status: 200$" "$relay/one.response" || fail "answer file: $(cat "$relay/one.response")"
grep -q "^retry-after: 30$" "$relay/one.response" || fail "Retry-After not passed on"
grep -q '"rate_limited"' "$relay/one.response" || fail "reply body not passed on"
grep -q "^game_version: " "$relay/host.txt" || fail "no host.txt"

[ "$(run)" = "sent 0" ] || fail "sent the same request id twice"
req 2 "$key" "$body" one
[ "$(run)" = "sent 1" ] || fail "didn't send the next id"

: > "$work/log"
req 3 "rbm_NOTAKEY" "$body" bad
req 4 "$key" "$body" short; printf 'RAINBOW-RELAY 1\nid: 4\nkey: %s\nlength: 999\n\n%s' "$key" "$body" > "$relay/short.request"
req 5 "$key" "$body" "../escape" 2>/dev/null || true
printf 'RAINBOW-RELAY 1\nid: 6\nkey: %s\nurl: http://evil.example/\nlength: 5\n\nhello' "$key" > "$relay/notjson.request"
[ "$(run)" = "sent 0" ] || fail "sent a request it should refuse"
[ ! -s "$work/log" ] || fail "something reached the server: $(cat "$work/log")"
[ ! -e "$relay/bad.response" ] || fail "answered a bad key"

# A helper started fresh reads the last answer and doesn't send that id again
rm -f "$relay"/*.request
req 2 "$key" "$body" one
[ "$(run)" = "sent 0" ] || fail "a restarted helper sent an answered request again"

# UE4SS build: nothing goes before the notice is answered; off stays off
rm -f "$relay"/*.response "$relay"/*.request
: > "$work/log"
req 7 "$key" "$body" two
[ "$(run --consent off)" = "sent 0" ] || fail "sent with consent off"
grep -q "^off" "$relay/consent.txt" || fail "consent.txt not written"
[ "$(run --consent on)" = "sent 1" ] || fail "didn't send once on"

# Server unreachable: status 0, so the Lua side keeps the events
req 8 "$key" "$body" three
"$here/relay/out/rainbow-relay" "$relay" "http://127.0.0.1:1" --once >/dev/null
grep -q "^status: 0$" "$relay/three.response" || fail "offline answer: $(cat "$relay/three.response")"
echo "relay: all checks passed"
