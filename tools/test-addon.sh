#!/usr/bin/env bash
# Runs the addon's self test on a real s&box server for Linux, with Sandbox. What was in the server's folder before comes back afterwards.
# Fails if a check fails. A step that is only slow is reported, because that depends on the computer.
#   tools/test-addon.sh <folder with sbox-server> [more scripts to run along with it]
# BOXKEEPER_TEST_TIME is how many seconds it may take, 300 if you don't say. BOXKEEPER_NEW_BASELINE is a folder for the lists that this version saves, see
# "A new version" in CONTRIBUTING.md. The plugin for the live connection is tested along with it, unless BOXKEEPER_TEST_PLUGIN is "no".
set -euo pipefail
server=$(cd "$1" && pwd) here=$(cd "$(dirname "$0")/.." && pwd)
shift
[ -f "$server/sbox-server" ] || { echo "There is no sbox-server for Linux in $server."; exit 1; }
addon=$server/addons/sandbox/Assets/boxkeeper data=$server/data/facepunch/sandbox plugin=$server/mounts/boxkeeper
work=$(mktemp -d) running=

put_back() {
	if [ -n "$running" ]; then kill "$running" 2> /dev/null || true; wait "$running" 2> /dev/null || true; fi
	rm -rf "$addon" "$data/boxkeeper" "$data/boxkeeper-samples" "$data/boxkeeper-baselines" "$plugin"
	[ ! -d "$work/addon" ] || cp -R "$work/addon" "$addon"
	[ ! -d "$work/data" ] || cp -R "$work/data" "$data/boxkeeper"
	[ ! -d "$work/plugin" ] || cp -R "$work/plugin" "$plugin"
	rm -rf "$work"
}
[ ! -d "$addon" ] || cp -R "$addon" "$work/addon"
[ ! -d "$data/boxkeeper" ] || cp -R "$data/boxkeeper" "$work/data"
[ ! -d "$plugin" ] || cp -R "$plugin" "$work/plugin"
trap put_back EXIT

rm -rf "$addon" "$data/boxkeeper" "$data/boxkeeper-samples" "$data/boxkeeper-baselines" "$plugin"
mkdir -p "$addon" "$data/boxkeeper-samples" "$data/boxkeeper-baselines" "$data/boxkeeper/modules" "$work/home/.steam/sdk64"
cp -R "$here"/addon/core/. "$here"/addon/games/sandbox/. "$here"/addon/tests/*.csx "$addon/"
cp "$here/addon/tests/games/sandbox.server.csx" "$addon/gametest.server.csx"
for script in "$@"; do cp "$script" "$addon/"; done
cp "$here"/protocol/samples/* "$data/boxkeeper-samples/"
cp -R "$here"/protocol/baselines/. "$data/boxkeeper-baselines/"
cp -R "$here"/addon/modules/. "$data/boxkeeper/modules/"
live=none
if [ "${BOXKEEPER_TEST_PLUGIN:-}" != no ]; then
	mkdir -p "$server/mounts"
	cp -R "$here/addon/plugin/mount" "$plugin"
	live=closed # It is there, but no panel is.
fi
ln -s "$server/linux64/steamclient.so" "$work/home/.steam/sdk64/steamclient.so"
chmod +x "$server/sbox-server"

mkfifo "$work/input"
cd "$server"
HOME=$work/home ./sbox-server +game facepunch.sandbox facepunch.flatgrass +sv_password "selftest$RANDOM" +maxplayers 4 +net_query_port 27118 < "$work/input" > "$work/log.txt" 2>&1 &
running=$!
exec 3> "$work/input"
until=$((SECONDS + ${BOXKEEPER_TEST_TIME:-300}))
done_with() { grep -qF "[selftest] finished: " "$work/log.txt" && grep -qF "[selftest] Sandbox finished: " "$work/log.txt"; }
while ! done_with && kill -0 "$running" 2> /dev/null && [ $SECONDS -lt $until ]; do sleep 1; done
sleep 2 # For what comes after the last check.
echo quit >&3 || true
for _ in $(seq 20); do kill -0 "$running" 2> /dev/null || break; sleep 1; done
exec 3>&-

tr -d '\r' < "$work/log.txt" > "$work/plain.txt"
if ! done_with; then
	echo "The self test didn't come to its end. The last lines of the server:"
	tail -60 "$work/plain.txt"
	exit 1
fi
grep -F "[busytest]" "$work/plain.txt" || true
grep -E "error CS|\[selftest\] FAIL" "$work/plain.txt" | sort -u | tee "$work/wrong.txt" || true
grep -E "\[selftest\] .*finished: " "$work/plain.txt"
if ! grep -qF "[selftest] live connection: $live" "$work/plain.txt"; then
	echo "The plugin for the live connection should be \"$live\" here, but:"
	grep -E "live connection: |compile mount|local\.boxkeeper|BoxkeeperSocket\.cs" "$work/plain.txt" || echo "The server says nothing about it."
	exit 1
fi
[ -z "$(grep -v "FAIL quick enough" "$work/wrong.txt")" ]
if [ -n "${BOXKEEPER_NEW_BASELINE:-}" ]; then mkdir -p "$BOXKEEPER_NEW_BASELINE" && cp "$data"/boxkeeper-baselines/new/*.msg "$BOXKEEPER_NEW_BASELINE/"; fi
