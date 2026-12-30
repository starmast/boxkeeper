#!/usr/bin/env bash
# Updates a finished download to a "newer" version, and then to a broken one that it has to come back from.
#   tools/try-update.sh <program> <its .zip or .tar.gz>
set -euo pipefail
program=$1 download=$2
here=http://127.0.0.1:40177 releases=http://127.0.0.1:40178
folder=$(mktemp -d)
python=$(command -v python3 || command -v python)
case $download in *.zip) kind=windows.zip name=Boxkeeper.exe ;; *) kind=linux.tar.gz name=boxkeeper ;; esac

# The newer version is the same program under another number. The broken one isn't a program at all.
publish() { # <version> <file>
	mkdir -p "$folder/web/releases/download/v$1" "$folder/web/releases/latest/download"
	cp "$2" "$folder/web/releases/download/v$1/boxkeeper-$1-$kind"
	(cd "$folder/web/releases/download/v$1" && sha256sum "boxkeeper-$1-$kind") > "$folder/web/releases/latest/download/SHA256SUMS"
}
call() { curl -fsS -b "$folder/cookies" -c "$folder/cookies" -H 'X-Boxkeeper: 1' -H 'Content-Type: application/json' "$@"; }
until_true() { # <seconds> <command...>
	local left=$1; shift
	until "$@" 2>/dev/null; do ((left-- > 0)) || { echo "Never happened: $*"; cat "$folder/log.txt"; exit 1; }; sleep 1; done
}
answers() { call $here/api/session | grep -q "$1"; }
says() { call $here/api/panel/update | grep -q "$1"; }

publish 98.0.0 "$download"
(cd "$folder/web" && exec "$python" -m http.server 40178 --bind 127.0.0.1) > /dev/null 2>&1 &
web=$!
"$program" --OpenBrowser false --Url $here --Data "$folder/data" --Updates $releases > "$folder/log.txt" 2>&1 &
panel=$!
trap 'kill $panel $web 2>/dev/null || true' EXIT

until_true 30 grep -q "Setup code" "$folder/log.txt"
code=$(grep -oE 'Setup code: \w+' "$folder/log.txt" | cut -d' ' -f3)
call -d "{\"code\":\"$code\",\"password\":\"only for this test\"}" $here/api/setup

call -d '' $here/api/panel/update
until_true 90 test -f "$folder/data/program/98.0.0/works"
until_true 30 answers signed-in # The same sign-in still counts.
echo "Updated."

mkdir -p "$folder/broken/boxkeeper"
echo "This isn't a program." > "$folder/broken/boxkeeper/$name"
chmod +x "$folder/broken/boxkeeper/$name"
if [ $kind = windows.zip ]; then (cd "$folder/broken" && "$python" -m zipfile -c ../broken.zip boxkeeper) && broken=$folder/broken.zip
else tar -C "$folder/broken" -czf "$folder/broken.tar.gz" boxkeeper && broken=$folder/broken.tar.gz; fi
publish 99.0.0 "$broken"
call -d '' $here/api/panel/update
until_true 90 test -f "$folder/data/program/99.0.0/failed"
until_true 30 says "99.0.0 didn't start"
echo "Came back from a broken version."

# Only the first program is told to stop. The one it started has to go too.
kill $panel
stopped() { ! kill -0 $panel && ! curl -s -o /dev/null $here/api/session; }
until_true 45 stopped
echo "Stopped."
