#!/usr/bin/env bash
# Installs a finished download as a service with its install.sh, updates it, and removes it again. It changes the computer it runs on, so use one that
# is only for this, with systemd, sudo and Python.
#   tools/try-service.sh <folder with the downloads>
set -euo pipefail
downloads=$(cd "$1" && pwd)
folder=$(mktemp -d)
here=http://127.0.0.1:40125
if [ -e /etc/systemd/system/boxkeeper.service ] || [ -e /var/lib/boxkeeper ]; then echo "Boxkeeper is installed here already."; exit 1; fi

cp "$downloads"/boxkeeper-*-linux.tar.gz "$downloads/SHA256SUMS" "$folder/"
python3 -m http.server 40178 --bind 127.0.0.1 --directory "$folder" > /dev/null 2>&1 &
web=$!
trap 'kill $web 2>/dev/null || true' EXIT
for _ in $(seq 30); do curl -fs -o /dev/null http://127.0.0.1:40178/SHA256SUMS && break || sleep 1; done
fail() { echo "$1"; echo "--- What the installer said:"; cat "$folder/log.txt"; exit 1; }
install() { sudo env BOXKEEPER_RELEASES=http://127.0.0.1:40178 bash -s -- "$@" < "$downloads/install.sh" > "$folder/log.txt" 2>&1; }
state() { curl -fsS $here/api/session; }
is_there() { sudo test -e "$1"; }

install || fail "It couldn't be installed."
cat "$folder/log.txt"
code=$(sed -nE 's/^Setup code: (\w+)$/\1/p' "$folder/log.txt")
[ -n "$code" ] || fail "It didn't show the setup code."
state | grep '"state":"setup"' || fail "The panel doesn't answer."
curl -fsS -H 'X-Boxkeeper: 1' -H 'Content-Type: application/json' -d "{\"code\":\"$code\",\"password\":\"only for this test\"}" $here/api/setup
[ "$(sudo stat -c '%U %a' /var/lib/boxkeeper)" = "boxkeeper 700" ] || fail "Others can read its data."
[ "$(stat -c '%U %a' /opt/boxkeeper/boxkeeper)" = "root 755" ] || fail "The service could change its own program."
[ "$(ps -o user= -C boxkeeper | sort -u)" = boxkeeper ] || fail "It runs as someone else."
systemctl is-enabled boxkeeper || fail "It doesn't start with the computer."
echo "Installed."

echo "damaged" >> "$folder/$(cd "$folder" && ls boxkeeper-*-linux.tar.gz)"
! install || fail "It installed a damaged download."
grep "damaged" "$folder/log.txt" || fail "It didn't say what is wrong."
state | grep '"state":"signed-out"' || fail "It doesn't run any more."
echo "Kept a damaged download away."

# From the unpacked download this time, as on a computer without internet access. The data and the user's own changes stay.
tar -xzf "$downloads"/boxkeeper-*-linux.tar.gz -C "$folder"
sudo touch /opt/boxkeeper/mine
sudo bash "$folder/boxkeeper/install.sh" --public-url https://panel.example.com > "$folder/log.txt" 2>&1 || fail "It couldn't be installed again."
cat "$folder/log.txt"
grep "Open https://panel.example.com" "$folder/log.txt" || fail "It didn't take over the address."
! grep "Setup code" "$folder/log.txt" || fail "It forgot its password."
state | grep '"state":"signed-out"' || fail "The panel doesn't answer after the update."
sudo bash "$folder/boxkeeper/install.sh" > "$folder/log.txt" 2>&1 || fail "It couldn't be installed a third time."
grep "Open https://panel.example.com" "$folder/log.txt" || fail "It forgot the address."
echo "Updated."

install --remove || fail "It couldn't be removed."
cat "$folder/log.txt"
! curl -s -o /dev/null $here/api/session || fail "It still runs."
! is_there /etc/systemd/system/boxkeeper.service && ! is_there /opt/boxkeeper/boxkeeper || fail "It left something behind."
is_there /var/lib/boxkeeper/boxkeeper.db || fail "It deleted the data."
[ "$(ls /opt/boxkeeper)" = mine ] || fail "Only the file that isn't its own should be left, and not: $(ls /opt/boxkeeper)"
sudo rm -r /var/lib/boxkeeper /opt/boxkeeper && sudo userdel boxkeeper
echo "Removed."
