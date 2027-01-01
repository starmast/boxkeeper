#!/usr/bin/env bash
# Lets a finished download install a new game server with the real SteamCMD, starts it, and waits until the addon answers. Then it adds the live
# connection. Valve's files are about 10 GB, so this isn't part of the normal checks.
#   tools/try-install.sh <program> [an empty folder for the server]
set -euo pipefail
program=$1
here=http://127.0.0.1:40177
folder=$(mktemp -d)
server=${2:-$folder/server}
mkdir -p "$server"
native() { cygpath -m "$1" 2>/dev/null || echo "$1"; } # The panel on Windows wants C:/..., not /c/...

free=$(df -Pk "$server" | awk 'NR == 2 { print int($4 / 1048576) }')
echo "$free GB are free."
((free >= 13)) || { echo "That isn't enough for a server."; exit 1; }

call() { curl -fsS -b "$folder/cookies" -c "$folder/cookies" -H 'X-Boxkeeper: 1' -H 'Content-Type: application/json' "$@"; }
state() { call $here/api/servers/s001 > "$folder/state.json"; }
is() { state && grep -q "$1" "$folder/state.json"; }
fail() {
	echo "$1"
	echo "--- The panel:"; tail -30 "$folder/log.txt"
	echo "--- What it wrote down:"; call "$here/api/servers/s001/activity" | grep -oE '"message":"[^"]*"' | sed -n 1,20p || true
	echo "--- The server's console:"; call "$here/api/servers/s001/console" | tr '{' '\n' | tail -60 || true
	exit 1
}
until_true() { # <minutes> <what> <command...>
	local left=$(($1 * 12)) what=$2 shown= now; shift 2
	until "$@" 2>/dev/null; do
		((left-- > 0)) || fail "Never happened: $what"
		! grep -q '"type":"panel.problem"' <(call "$here/api/servers/s001/activity" 2>/dev/null) || fail "Something went wrong."
		now=$(grep -oE '"busy":"[^"]*"' "$folder/state.json" 2>/dev/null || true)
		[ "$now" = "$shown" ] || echo "$(date +%T) $now"
		shown=$now
		sleep 5
	done
	echo "$(date +%T) $what"
}

"$program" --OpenBrowser false --Url $here --Data "$(native "$folder/data")" --Updates off > "$folder/log.txt" 2>&1 &
panel=$!
trap 'kill $panel 2>/dev/null || true' EXIT
for _ in $(seq 30); do grep -qs "Setup code" "$folder/log.txt" && break || sleep 1; done
code=$(grep -oE 'Setup code: \w+' "$folder/log.txt" | cut -d' ' -f3)
call -d "{\"code\":\"$code\",\"password\":\"only for this test\"}" $here/api/setup

call -d "{\"folder\":\"$(native "$server")\",\"install\":true,\"name\":\"Boxkeeper test\"}" $here/api/servers
echo
until_true 45 "The server is installed and the addon answers." is '"status":"online"'
grep -oE '"(map|maxPlayers|game|addon)":("[^"]*"|[0-9]+)' "$folder/state.json"
du -sh "$server" | cut -f1

call -d '{"text":"This is a test."}' $here/api/servers/s001/commands/announce
echo

# The server compiles the plugin when it starts again, and the plugin calls the panel.
call -d '' $here/api/servers/s001/live-connection
until_true 10 "The live connection is there." is '"isLinked":true'
until_true 5 "The server is back." is '"status":"online"'
call $here/api/servers/s001/live-connection
call -d '{"text":"This is a test through the live connection."}' $here/api/servers/s001/commands/announce
echo
call -d '' $here/api/servers/s001/stop
until_true 3 "The server stopped." is '"status":"offline"'
call "$here/api/servers/s001/activity" | grep -oE '"message":"[^"]*"' | sed -n 1,12p # Unlike head, sed reads to the end, so grep and curl can't fail.

kill $panel
for _ in $(seq 45); do kill -0 $panel 2>/dev/null || break; sleep 1; done
rm -rf "${folder:?}"
echo "It works."
