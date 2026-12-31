Boxkeeper: a panel and in-game admin addon for s&box servers

To install it as a service that starts with the computer: sudo bash install.sh
It shows a setup code and how to open the panel. Then choose a recovery password, and add your server.

To only try it, run ./boxkeeper and open the address it prints. If the game server should run on this computer too, install what it needs first:
sudo apt install lib32gcc-s1 libfontconfig1

Updates: the panel tells you about new versions, and installs them under "Panel settings".

If something goes wrong: "Download debug logs" under "Panel settings" makes one file for a bug report. If the panel doesn't start:
sudo -u boxkeeper /opt/boxkeeper/boxkeeper --Data /var/lib/boxkeeper --DebugLogs true
or, if you only tried it: ./boxkeeper --DebugLogs true

Only this computer can open the panel. To use it from another one, see "HTTPS" in docs/install.md of the project.
