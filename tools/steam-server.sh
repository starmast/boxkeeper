#!/usr/bin/env bash
# Gets the s&box server for Linux from Steam, with Valve's SteamCMD, which needs the package lib32gcc-s1.
#   tools/steam-server.sh newest             Prints the number of the newest version
#   tools/steam-server.sh install <folder>   Installs or updates the server in a folder, about 7 GB
set -euo pipefail
app=1892930 steam=${STEAMCMD_FOLDER:-$HOME/.cache/boxkeeper-steamcmd}
if [ ! -x "$steam/steamcmd.sh" ]; then
	mkdir -p "$steam"
	curl -fsSL https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz | tar -xz -C "$steam"
	"$steam/steamcmd.sh" +quit > /dev/null 2>&1 || true # It updates itself the first time, and then often stops.
fi

# Steam is sometimes busy, and says so in many ways.
for try in 1 2 3; do
	[ "$try" = 1 ] || sleep 20
	case ${1:-} in
		newest)
			build=$("$steam/steamcmd.sh" +login anonymous +app_info_update 1 +app_info_print $app +quit 2>&1 | tr -d '\r\n\t' | grep -oP '"branches"\s*\{\s*"public"\s*\{[^}]*?"buildid"\s*"\K\d+' || true)
			if [ -n "$build" ]; then echo "$build"; exit 0; fi ;;
		install)
			said=$("$steam/steamcmd.sh" +force_install_dir "$2" +login anonymous +app_update $app validate +quit 2>&1 | tee /dev/stderr || true)
			if [[ $said == *"Success! App '$app'"* ]]; then exit 0; fi ;;
		*) echo "Say newest, or install and a folder."; exit 1 ;;
	esac
done
echo "Steam didn't answer as expected." >&2
exit 1
