#!/usr/bin/env bash
# Installs Boxkeeper as a service on a 64-bit Linux computer with systemd, or puts a newer version in place of the one that is there.
#
#   curl -fsSL https://github.com/@PROJECT@/releases/latest/download/install.sh | sudo bash
#
# It adds the packages that the s&box server needs, the program in /opt/boxkeeper, its data in /var/lib/boxkeeper, and a user and a service with the
# name "boxkeeper". Without internet access, unpack the download for Linux and run the install.sh in there.
#
# Options go after "sudo bash -s --":
#   --public-url https://panel.example.com   The address that people use, when a proxy adds HTTPS
#   --remove                                 Takes Boxkeeper off this computer. Its data stays
set -euo pipefail

project=@PROJECT@ version=@VERSION@
program=/opt/boxkeeper data=/var/lib/boxkeeper unit=/etc/systemd/system/boxkeeper.service
files=(boxkeeper libe_sqlite3.so boxkeeper.service install.sh README.txt LICENSE THIRD-PARTY-NOTICES.md DOTNET-NOTICES.txt) # Everything in the download.

stop() { echo "$1" >&2; exit 1; }
step() { echo; echo "== $1"; }

# Everything is in functions, so that nothing happens if only half of this file arrives.
main() {
	local public_url="" remove=""
	while (($# > 0)); do
		case $1 in
			--public-url) public_url=${2:-}; shift ;;
			--public-url=*) public_url=${1#*=} ;;
			--remove) remove=yes ;;
			*) stop "There is no option $1. There are --public-url <address> and --remove." ;;
		esac
		shift || stop "The option --public-url needs an address, such as https://panel.example.com."
	done
	[ "$(uname -s)" = Linux ] || stop "This is for Linux. For other computers, see the installation guide."
	[ -d /run/systemd/system ] || stop "This computer doesn't use systemd, so Boxkeeper can't be a service here. Unpack the download and start ./boxkeeper/boxkeeper yourself, or use Docker."
	[ "$(id -u)" = 0 ] || stop "Run this with sudo, because it adds a service."
	if [ -n "$remove" ]; then remove; return; fi
	[ "$(uname -m)" = x86_64 ] || stop "Boxkeeper and the s&box server need a 64-bit Intel or AMD processor. This one is $(uname -m)."
	[ -z "$public_url" ] || [[ $public_url =~ ^https?://[A-Za-z0-9.-]+(:[0-9]+)?/?$ ]] || stop "$public_url isn't an address such as https://panel.example.com."
	install_all "$public_url"
}

install_all() {
	folder=$(mktemp -d)
	trap 'rm -rf "$folder"' EXIT
	get
	packages

	step "Installing Boxkeeper in $program"
	if systemctl is-active --quiet boxkeeper; then
		echo "It is running, so it stops now, together with the game servers that it runs."
		systemctl stop boxkeeper
	fi
	id boxkeeper > /dev/null 2>&1 || useradd --system --home-dir $data --shell /usr/sbin/nologin boxkeeper
	for file in "$folder"/boxkeeper/*; do
		[[ " ${files[*]} " == *" ${file##*/} "* ]] || stop "The download has a file that this installer doesn't know: ${file##*/}"
	done
	mkdir -p $program
	cp --remove-destination "$folder"/boxkeeper/* $program/
	chown -R root:root "${files[@]/#/$program/}"
	chmod 644 "${files[@]/#/$program/}"
	chmod 755 $program $program/boxkeeper
	if [ -f $unit ] && ! cmp -s $program/boxkeeper.service $unit; then
		cp $unit $unit.old
		echo "The service was changed here before. That one is kept as $unit.old. Use \"systemctl edit boxkeeper\" for your own changes, which stay."
	fi
	cp $program/boxkeeper.service $unit
	if [ -n "$1" ]; then
		mkdir -p $unit.d
		printf '[Service]\nEnvironment=BOXKEEPER_PublicUrl=%s\n' "$1" > $unit.d/public-url.conf
	fi

	step "Starting it"
	systemctl daemon-reload
	systemctl enable --quiet boxkeeper
	systemctl start boxkeeper || true # What went wrong is shown below.
	wait_for_it
}

# Puts the unpacked download into $folder/boxkeeper.
get() {
	local here=${BASH_SOURCE[0]:-}
	if [ -n "$here" ] && [ -f "$(dirname "$here")/boxkeeper" ] && [ "$(cd "$(dirname "$here")" && pwd)" != $program ]; then
		step "Using the download that this is a part of"
		cp -R "$(dirname "$here")" "$folder/boxkeeper"
		return
	fi
	local from=${BOXKEEPER_RELEASES:-https://github.com/$project/releases/download/v$version} name=boxkeeper-$version-linux.tar.gz
	[ -n "$project" ] || stop "This file doesn't know where to download Boxkeeper from. Unpack the download for Linux and run the install.sh in there."
	step "Downloading Boxkeeper $version"
	curl -fL --progress-bar -o "$folder/$name" "$from/$name" || stop "The download didn't work. Try again in a moment."
	curl -fsSL -o "$folder/SHA256SUMS" "$from/SHA256SUMS" || stop "The download didn't work. Try again in a moment."
	(cd "$folder" && grep "[ *]$name\$" SHA256SUMS | sha256sum -c --status) || stop "The download is damaged, so nothing was installed. Try again."
	tar -xzf "$folder/$name" -C "$folder"
}

# The s&box server and SteamCMD need these. The panel itself doesn't, so it goes on without them.
packages() {
	[ ! -e /lib/ld-linux.so.2 ] || ! ldconfig -p | grep -F libfontconfig.so.1 > /dev/null || return 0
	step "Adding what the s&box server needs"
	if command -v apt-get > /dev/null; then
		{ apt-get update -q && DEBIAN_FRONTEND=noninteractive apt-get install -y -q lib32gcc-s1 libfontconfig1; } && return
	elif command -v dnf > /dev/null; then
		dnf install -y -q glibc.i686 libstdc++.i686 fontconfig && return
	fi
	echo "That didn't work, so you can't run a game server on this computer yet. It needs 32-bit support for C programs, and fontconfig. The panel works without them."
}

wait_for_it() {
	local run log code address
	for _ in $(seq 60); do
		run=$(systemctl show --property InvocationID --value boxkeeper)
		log=$(journalctl --quiet --no-pager --output cat "_SYSTEMD_INVOCATION_ID=$run" 2> /dev/null || true)
		code=$(sed -nE 's/.*Setup code: ([A-Z0-9]+).*/\1/p' <<< "$log" | tail -1)
		address=$(sed -nE 's/.*(Open|running at) (https?:[^ ]+).*/\2/p' <<< "$log" | tail -1)
		[ -z "$address" ] || break
		! systemctl is-failed --quiet boxkeeper || break
		sleep 1
	done
	if [ -z "${address:-}" ]; then
		echo "$log" | tail -15
		stop "Boxkeeper didn't start. What it said is above. \"sudo journalctl -u boxkeeper\" shows all of it."
	fi

	step "Boxkeeper is running"
	if [ -n "$code" ]; then echo "Setup code: $code"; fi
	case $address in
		http://127.0.0.1:* | http://localhost:*)
			local port=${address##*:}
			echo "On this computer, open http://localhost:$port"
			echo "From your own computer, run this there, leave it open, and then open the same address:"
			echo
			echo "    ssh -L $port:127.0.0.1:$port ${SUDO_USER:-you}@<this computer's address>"
			echo
			echo "To let your staff in too, see the part about HTTPS in the installation guide." ;;
		*)
			echo "Open $address"
			echo "That needs a proxy with HTTPS on this computer that passes it on to http://127.0.0.1:40125. The installation guide shows one." ;;
	esac
	if [ -n "$code" ]; then echo "If you lose the code: sudo journalctl -u boxkeeper | grep \"Setup code\""; fi
	echo "From now on, update Boxkeeper with the button under Panel settings."
}

remove() {
	[ -f $unit ] || stop "There is no service of Boxkeeper on this computer."
	step "Removing Boxkeeper"
	systemctl disable --now --quiet boxkeeper || true
	rm -rf $unit $unit.d
	systemctl daemon-reload
	rm -f "${files[@]/#/$program/}"
	rmdir --ignore-fail-on-non-empty $program 2> /dev/null || true
	echo "The program and the service are gone. The panel's data and the game servers are still in $data. To delete them for good:"
	echo
	echo "    sudo rm -r $data && sudo userdel boxkeeper"
}

main "$@"
