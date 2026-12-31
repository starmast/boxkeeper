#!/usr/bin/env bash
# Prints the text of a release: what CHANGELOG.md says about this version, and how to install it. Stops if nothing is written there yet.
#   GITHUB_REPOSITORY=someone/boxkeeper tools/release-notes.sh
set -euo pipefail
cd "$(dirname "$0")/.."
version=$(tr -d '[:space:]' < VERSION) project=${GITHUB_REPOSITORY:?Say which project on GitHub this is for, such as someone/boxkeeper}
news=$(awk -v this="## $version" '/^## / { on = $0 == this; next } on' CHANGELOG.md)
grep -q '[[:alnum:]]' <<< "$news" || { echo "CHANGELOG.md doesn't say what is new in $version." >&2; exit 1; }
web=https://github.com/$project
cat <<END
$news

## Installing

If you have Boxkeeper already, choose **Update** under **Panel settings**.

- **Windows:** download \`boxkeeper-$version-windows.zip\` below, unpack it, and start \`Boxkeeper.exe\`.
- **Linux, as a service:** \`curl -fsSL $web/releases/latest/download/install.sh | sudo bash\`
- **Docker:** the image is \`ghcr.io/${project,,}:v$version\`. For a name of your own with HTTPS, use \`compose.yml\` below.

[The installation guide]($web/blob/v$version/docs/install.md) has the details.
END
