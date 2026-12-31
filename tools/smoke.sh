#!/usr/bin/env bash
# Starts a finished download and checks that it answers, with its pages inside.   tools/smoke.sh <program>
set -euo pipefail
folder=$(mktemp -d)
"$1" --OpenBrowser false --Url http://127.0.0.1:40177 --Data "$folder/data" > "$folder/log.txt" 2>&1 &
panel=$!
trap 'kill $panel 2>/dev/null || true' EXIT
for _ in $(seq 30); do curl -fs http://127.0.0.1:40177/api/session > "$folder/session.json" && break || sleep 1; done
cat "$folder/log.txt"
grep -q '"state":"setup"' "$folder/session.json"
script=$(curl -fs http://127.0.0.1:40177/ | grep -oE '/assets/[^"]+\.js')
curl -fs "http://127.0.0.1:40177$script" > "$folder/script.js" # Not straight into grep -q, which stops reading at the first match, and curl fails.
grep -q Boxkeeper "$folder/script.js"


# The pages come smaller, and browsers keep what can't change but always ask for the page itself.
curl -fs -H 'Accept-Encoding: br, gzip' -D "$folder/script.txt" -o "$folder/script.br" "http://127.0.0.1:40177$script"
grep -qi '^cache-control:.*immutable' "$folder/script.txt"
[ "$(wc -c < "$folder/script.br")" -lt $(($(wc -c < "$folder/script.js") / 2)) ]
curl -fs -D "$folder/page.txt" -o /dev/null http://127.0.0.1:40177/some/page
grep -qi '^cache-control: no-cache' "$folder/page.txt"
echo "It works."

# When someone opens it twice, it says so in one sentence, and why it couldn't start is in the log if another program has the port.
second() { "$1" --OpenBrowser false --Url "$2" --Data "$folder/second" > "$folder/second.txt" 2>&1 && { echo "It started?"; exit 1; } || cat "$folder/second.txt"; }
second "$1" http://127.0.0.1:40177
grep -q 'already runs at' "$folder/second.txt"
[ "$(wc -l < "$folder/second.txt")" -le 3 ]
second "$1" http://192.0.2.1:40177 # Nobody has this address.
grep -q "can't use the address" "$folder/second.txt"
grep -q "fail Boxkeeper: The panel didn't start" "$folder/second/logs/panel.log"

# A crash is in the log, with where it happened.
second "$1" nonsense://
grep -q 'fail Boxkeeper: The panel crashed' "$folder/second/logs/panel.log"
grep -q 'Program.cs:line ' "$folder/second/logs/panel.log"

# The logs can be made without the panel, also while it runs.
"$1" --Data "$folder/data" --DebugLogs true
[ -s "$(ls "$folder"/data/boxkeeper-debug-*.zip)" ]
echo "It can say what went wrong."
