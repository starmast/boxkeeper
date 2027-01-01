# Rented servers

The panel doesn't have to run where the game runs. Put it on your own computer or a small server, choose **A rented server**, and
connect in one of these ways:

| | Players, bans, ranks, reports, backups | Console, start, stop, planned restarts, processor and memory | What you need |
|---|---|---|---|
| **The host's panel** (Pterodactyl, probably also Pelican) | Yes | Yes | Its address and an API key from your account there |
| **SFTP** | Yes, up to 3 seconds behind | No | The address, username and password for your files |
| **FTP** | Yes, up to 3 seconds behind | No | The same. Choose SFTP if your host has both |
| **The plugin** | Yes, at once. Restoring a backup is up to you | No | See [below](#the-plugin) |

**Without a live console, you still have the server's logs.** The **Console** page lists its log files, and **Load again** shows what is new. That needs
a login that can see the server's folder `logs`. The plugin can't reach it.

If your host uses Pterodactyl, choose that. You make the API key there under your account, "API Credentials".

## Getting the addon on the server

- **Through the host's panel, SFTP or FTP:** Boxkeeper puts it there when you add the server, or later with **Install** in the server's
  settings. This needs the gamemode's files on the server, in `addons/sandbox`. If your host left those out, Boxkeeper says so.
- With SFTP and FTP, the server has to be off. Stop it at your host, choose **Install**, and start it there again.
- **Later versions:** with a Pterodactyl panel, starting or restarting the server from Boxkeeper also updates the addon. With SFTP and FTP the
  overview tells you when it is older than the panel. Stop the server, choose **Update** in its settings, and start it again.
- **For gamemodes other than Sandbox**, add the addon from the Workshop. See [other gamemodes](gamemodes.md).

## When the connection is lost

The server doesn't need the panel. Bans, ranks, reports and everything else in the game go on, and the server keeps a record of what
happens. When the panel can reach it again, it catches up by itself, even if the server restarted or crashed in the meantime.

- The server keeps up to 200,000 events. Each restart uses up a little of that room, so a server that restarts constantly keeps fewer. If
  anything is missing after all, the panel's log says so at that point.
- Bans, mutes, gags, warnings, notes, reports, the whitelist and people's ranks still work in the panel. It saves what you do and sends it in the
  same order when it can. Until then the overview lists it, and you can cancel it there. A ban's time starts when the server gets it.
- What has waited for a week is dropped, and the log says so.
- Everything else is refused in the meantime, such as kicks, settings and changing what a rank may do. A late change could undo a newer one
  made in the game.
- Staff can still sign in, even if the panel restarts in the meantime. It uses the ranks, bans and other lists from the last time it could reach
  the server. It can't know what changed in the game since then. Someone who lost their rank there keeps their access to the panel until
  the server is back.
- If you lower someone's rank in the panel, their access changes at once. A higher rank only counts when the server has it.
- Discord only gets events from the last 10 minutes, so that a long break doesn't flood your channels.

## Good to know

- Your host's own settings decide the map, password and name of the server.
- If you have other servers too, think about whether this one's bans [should count on them](several-servers.md#servers-you-dont-fully-trust). Your
  host can write anything into its lists.
- Messages to everyone, in the schedule, work with every kind of connection.
- Host panels log every file that is opened. Boxkeeper reads files only when something happened, but busy servers will still have many
  "file read" lines in the host's activity log.
- **For a quicker connection** through the host's panel, SFTP or FTP, add the [live connection](install.md#the-live-connection). The panel then opens hardly any files at the host, so the
  activity log stays short too.
- Some FTP servers insist on something called TLS session reuse, which Boxkeeper can't do. It says so. Use SFTP there.
- Anyone with the API key or password controls your server at the host. Boxkeeper stores them encrypted and never shows them again.
- The first time you connect with SFTP, Boxkeeper shows the file server's key and remembers it. It stops if that ever changes. Then ask
  your host whether they changed it, before you accept the new one.

## The plugin

For a host without a Pterodactyl panel, SFTP or FTP from outside, or if you don't want to give the panel a password. It is a small
program that opens a link from the server to the panel. You need:

- **A panel the server can reach**: a name of its own with [HTTPS](install.md#https). The game can't open links to plain IP addresses.
- **A way to unpack a zip file in the server's folder.**

The panel makes the download for your server when you add it, or later in the server's settings. Unpack it in the server's folder, the one
with `sbox-server` in it, and restart the server. The start command stays as it is.

Good to know:

- You put the addon on the server yourself. Unpack `boxkeeper-…-addon-sandbox.zip` from the releases page in the server's folder. Do the same for
  every new version, while the server is off. Download the plugin again then too.
- If a game update ever breaks the plugin, the server starts without it. The panel can't reach it then, but its ranks and bans go on.
- It only reaches the gamemode's data folder, and only while the server runs. So Workshop items, the server's `config` folder and
  restoring backups stay at your host.
- After the panel was away, the server can take half a minute to call again.

If you can connect in another way, choose that and add the same plugin as a [live connection](install.md#the-live-connection). The panel then
puts it there, and still has the files when the link is down.
