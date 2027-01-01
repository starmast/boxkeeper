#!/usr/bin/env bash
# Makes the downloads for Windows and Linux in dist/release/, and one with only the addon. Needs the .NET 10 SDK, Node.js and Python.
#
#   tools/release.sh
#
# The version comes from the file VERSION. The addon has to say the same one. GITHUB_REPOSITORY, such as someone/boxkeeper, is where the
# panel will look for newer versions. GitHub sets it by itself.
set -euo pipefail
cd "$(dirname "$0")/.."
version=$(tr -d '[:space:]' < VERSION)
grep -q "Version = \"$version\"" addon/core/host.server.csx || { echo "addon/core/host.server.csx has another version than VERSION ($version)."; exit 1; }
python=$(command -v python3 || command -v python)
root=$(pwd -W 2>/dev/null || pwd) # .NET on Windows wants C:/..., not /c/...

(cd panel/web && npm ci --no-audit --no-fund && npm run build)
rm -rf dist/release && mkdir -p dist/release

# The installer knows where it came from. A version that was made on someone's computer doesn't come from anywhere.
sed -e "s|@PROJECT@|${GITHUB_REPOSITORY:-}|g" -e "s|@VERSION@|$version|g" packaging/install.sh > dist/release/install.sh
# With the finished image. The file in the project builds its own.
if [ -n "${GITHUB_REPOSITORY:-}" ]; then
	sed -e '/^    build:/,/^      dockerfile:/d' -e "s|^    image: boxkeeper\$|    image: ghcr.io/${GITHUB_REPOSITORY,,}:latest|" -e 's| -f packaging/compose.yml||' packaging/compose.yml > dist/release/compose.yml
fi

for system in windows linux; do
	[ $system = windows ] && rid=win-x64 name=Boxkeeper.exe || { rid=linux-x64 name=boxkeeper; }
	out=dist/release/$system/boxkeeper
	# PathMap keeps the folder names of this computer out of the program.
	dotnet publish panel/src/Boxkeeper.Panel -c Release -r $rid --self-contained --nologo -v q -o "$out" \
		-p:PublishSingleFile=true -p:DebugType=embedded -p:PathMap="${root//\//$([ -d /c/ ] && echo '\\' || echo /)}=/boxkeeper"
	mv "$out"/Boxkeeper.Panel$([ $system = windows ] && echo .exe || true) "$out/$name"
	rm -f "$out"/aspnetcorev2_inprocess.dll "$out"/*.pdb "$out"/*.json "$out"/web.config
	cp LICENSE THIRD-PARTY-NOTICES.md "$out/"
	pack=$(ls -d "${NUGET_PACKAGES:-$HOME/.nuget/packages}"/microsoft.netcore.app.runtime.$rid/* | sort -V | tail -1)
	cp "$pack"/THIRD-PARTY-NOTICES.TXT "$out/DOTNET-NOTICES.txt"
	cp packaging/README-$system.txt "$out/README.txt"
	[ $system = linux ] || cp "packaging/Make debug logs.cmd" "$out/"
done

# For servers where the panel can't put the addon itself. Its folders are the ones in a server.
mkdir -p dist/release/addon/addons/sandbox/Assets/boxkeeper
cp -r addon/core/. addon/games/sandbox/. dist/release/addon/addons/sandbox/Assets/boxkeeper/
# Recognises players' hardware. Kept apart, because nothing takes it out there if a game update breaks it. See docs/ban-evasion.md.
mkdir -p dist/release/addon/optional/addons/sandbox/Code
cp addon/plugin/BoxkeeperHardware.cs dist/release/addon/optional/addons/sandbox/Code/
cp -r addon/modules dist/release/addon/optional/modules
# The plugin for the live connection, without a key. The panel gives it out with one. See "The live connection" in docs/install.md.
mkdir -p dist/release/addon/optional/mounts
cp -r addon/plugin/mount dist/release/addon/optional/mounts/boxkeeper
cp packaging/README-addon.txt dist/release/addon/optional/README.txt
cp LICENSE dist/release/addon/optional/

cd dist/release
(cd addon && "$python" -m zipfile -c ../boxkeeper-$version-addon-sandbox.zip addons optional)
(cd windows && "$python" -m zipfile -c ../boxkeeper-$version-windows.zip boxkeeper)
cp ../../packaging/boxkeeper.service install.sh linux/boxkeeper/
(
	cd linux
	tar --owner=0 --group=0 --numeric-owner --mode=755 -cf ../linux.tar boxkeeper/boxkeeper
	tar --owner=0 --group=0 --numeric-owner --mode=644 --exclude=boxkeeper/boxkeeper -rf ../linux.tar boxkeeper/*
)
gzip -9 -c linux.tar > boxkeeper-$version-linux.tar.gz
rm -rf linux.tar windows linux addon
sha256sum boxkeeper-* install.sh $(ls compose.yml 2>/dev/null) > SHA256SUMS
ls -l
