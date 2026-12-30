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
echo "It works."
