#!/usr/bin/env bash
# Updates the newest public release to a new download, as it will happen on people's computers. Does nothing while there is no release.
# Needs GitHub's program gh, and GITHUB_REPOSITORY.
#   tools/try-last-release.sh <the new .zip or .tar.gz>
set -euo pipefail
download=$1 tools=$(cd "$(dirname "$0")" && pwd)
case $download in *.zip) kind=windows.zip name=Boxkeeper.exe ;; *) kind=linux.tar.gz name=boxkeeper ;; esac
tag=$(gh api "repos/$GITHUB_REPOSITORY/releases" --jq 'map(select((.draft or .prerelease) | not)) | .[0].tag_name // ""')
[ -n "$tag" ] || { echo "There is no public release yet, so there is nothing to update from."; exit 0; }

folder=$(mktemp -d)
gh release download "$tag" --repo "$GITHUB_REPOSITORY" --pattern "boxkeeper-*-$kind" --dir "$folder"
case $kind in windows.zip) 7z x -y -o"$folder" "$folder"/boxkeeper-*-$kind > /dev/null ;; *) tar -xzf "$folder"/boxkeeper-*-$kind -C "$folder" ;; esac
echo "Updating $tag."
bash "$tools/try-update.sh" "$folder/boxkeeper/$name" "$download"
