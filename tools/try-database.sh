#!/usr/bin/env bash
# Moves the data of a finished download into a database server and back.   tools/try-database.sh <program> <the address of an empty database>
set -euo pipefail
program=$1 address=$2
here=http://127.0.0.1:40177
folder=$(mktemp -d)
data=$folder/data
panel=
trap 'kill $panel 2>/dev/null || true' EXIT

call() { curl -fsS -b "$folder/cookies" -c "$folder/cookies" -H 'X-Boxkeeper: 1' -H 'Content-Type: application/json' "$@"; }
until_true() { # <seconds> <command...>
	local left=$1; shift
	until "$@" 2>/dev/null; do ((left-- > 0)) || fail "Never happened: $*"; sleep 1; done
}
fail() { echo "$1"; cat "$folder/log.txt"; ls -l "$data"; exit 1; }
answers() { call $here/api/session | grep "$1" > /dev/null; }
start() { # <variables...>
	env "$@" "$program" --OpenBrowser false --Url $here --Data "$data" --Updates off > "$folder/log.txt" 2>&1 &
	panel=$!
}
# On Windows this ends it at once, as when someone closes the window. What was saved until then has to be there anyway.
stop() { kill $panel; until_true 45 stopped; }
stopped() { ! kill -0 $panel && ! curl -s -o /dev/null $here/api/session; }
is_there() { [ -f "$data/$1" ] || fail "$1 isn't there."; }
is_gone() { [ ! -e "$data/$1" ] || fail "$1 is still there."; }
keeps_data_in() { call $here/api/panel > "$folder/panel.json"; grep "\"product\":\"$1" "$folder/panel.json" > /dev/null || fail "The data isn't in $1."; }

start
until_true 30 grep -q "Setup code" "$folder/log.txt"
code=$(grep -oE 'Setup code: \w+' "$folder/log.txt" | cut -d' ' -f3)
call -d "{\"code\":\"$code\",\"password\":\"only for this test\"}" $here/api/setup
keeps_data_in SQLite
stop

start BOXKEEPER_Database="$address"
until_true 60 answers signed-in # The sign-in came along.
keeps_data_in '[PM]' # PostgreSQL, MySQL or MariaDB
is_there boxkeeper-moved.db
is_there external-database.txt
is_gone boxkeeper.db
is_gone boxkeeper.db-wal
stop
echo "Moved into the database."

start
wait $panel && fail "It started without the address."
grep "the address of that is missing" "$folder/log.txt" > /dev/null || fail "It didn't say what is missing."
is_gone boxkeeper.db
echo "Didn't start without the address."

start BOXKEEPER_CopyFrom="$address"
until_true 60 answers signed-in
keeps_data_in SQLite
is_there boxkeeper.db
is_gone external-database.txt
stop
echo "Moved back."

start BOXKEEPER_Database="$address"
wait $panel && fail "It started with the old data."
grep "is old, because it was moved\|and also in the file" "$folder/log.txt" > /dev/null || fail "It didn't say that the data is old."
echo "Didn't use the old data."
