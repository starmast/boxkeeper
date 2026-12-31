#!/usr/bin/env bash
# Gets the next version ready: writes its number where it has to be, and begins its part of CHANGELOG.md.
#   tools/version.sh 0.9.1
set -euo pipefail
cd "$(dirname "$0")/.."
new=${1:-} old=$(tr -d '[:space:]' < VERSION)
[[ $new =~ ^(0|[1-9][0-9]{0,4})(\.(0|[1-9][0-9]{0,4})){2}$ ]] || { echo "Give it a version such as 0.9.1. This is $old."; exit 1; }
[ "$new" != "$old" ] && [ "$(printf '%s\n' "$old" "$new" | sort -V | tail -1)" = "$new" ] || { echo "$new isn't newer than $old."; exit 1; }
addon=addon/core/host.server.csx
grep -q "Version = \"$old\"" $addon || { echo "$addon has another version than VERSION ($old)."; exit 1; }

echo "$new" > VERSION
sed -i "s/Version = \"${old//./\\.}\"/Version = \"$new\"/" $addon
if ! grep -qxF "## $new" CHANGELOG.md; then
	awk -v new="## $new" '/^## / && !done { print new "\n\n- \n"; done = 1 } { print }' CHANGELOG.md > CHANGELOG.new
	mv CHANGELOG.new CHANGELOG.md
fi
echo "This is $new now. Write down what is new in CHANGELOG.md, which becomes the text of the release. Then commit, and push the tag v$new."
