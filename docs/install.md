# Installing Boxkeeper

The panel is one program. It can run on your own computer, on the computer with the game server, or on a small server of its own.
If the game server is at a game host, see [rented servers](rented-servers.md) as well.

- [Windows](#windows)
- [Linux](#linux)
- [Docker](#docker)
- [Adding a server](#adding-a-server)
- [Opening the panel from other computers](#opening-the-panel-from-other-computers)
- [HTTPS](#https)
- [Updating](#updating)
- [Moving, backing up and removing](#moving-backing-up-and-removing)
- [Options](#options)
- [Without the panel](#without-the-panel)
- [When something goes wrong](#when-something-goes-wrong)

## Windows

1. Unpack `boxkeeper-…-windows.zip` somewhere you'll keep it, such as Documents. Not in Program Files: the panel keeps its data next to
   the program.
2. Double-click `Boxkeeper.exe`. Your browser opens with a setup code already filled in.
3. Choose a recovery password, then [add a server](#adding-a-server).

Leave the black window open while you use the panel. Closing it also stops the servers that the panel started on this computer.

Windows may warn that it doesn't know the program, because it isn't signed. "More info" then shows a button to run it anyway. If
Smart App Control blocks it, there is no such button. Use Docker or a Linux computer instead.

To start the panel when you sign in, press Windows+R, enter `shell:startup`, and put a shortcut to `Boxkeeper.exe` in the folder that
opens.

## Linux

For a 64-bit Intel or AMD computer. To try it, unpack the download and run it:

```
tar -xzf boxkeeper-*-linux.tar.gz
./boxkeeper/boxkeeper
```

It prints the address and a setup code. If the game server will run on this computer too, it needs two packages:
`sudo apt install lib32gcc-s1 libfontconfig1` on Ubuntu and Debian.

### As a service

So that it starts with the computer, under an account of its own:

```
sudo mkdir -p /opt/boxkeeper
sudo tar -xzf boxkeeper-*-linux.tar.gz -C /opt/boxkeeper --strip-components 1
sudo useradd --system --home-dir /var/lib/boxkeeper --shell /usr/sbin/nologin boxkeeper
sudo cp /opt/boxkeeper/boxkeeper.service /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now boxkeeper
```

`sudo journalctl -u boxkeeper` shows the setup code. Its data is in `/var/lib/boxkeeper`, and new game servers go there too. The panel
only listens on that computer, so see [below](#opening-the-panel-from-other-computers) for how to open it.

## Docker

The image has everything the panel and the game server need. Each release names a finished one, which you can use below in place of
`boxkeeper` at the end. Or build it from this project's folder:

```
docker build -f packaging/Dockerfile -t boxkeeper .
```

Then start it:

```
docker run -d --name boxkeeper --restart unless-stopped --stop-timeout 60 -p 127.0.0.1:40125:40125 -v boxkeeper:/data boxkeeper
docker logs boxkeeper
```

The log shows the setup code. Open `http://localhost:40125`. Everything is kept in the volume `boxkeeper`, including game servers. Turn on
**Start it together with this panel** in a server's settings, so that it also returns after the container restarts.

For a panel at a name of your own with HTTPS, use [compose.yml](../packaging/compose.yml) instead. It says how at the top.

## Adding a server

- **A new server:** the panel downloads SteamCMD and the s&box server from Valve, about 10 GB, puts the Boxkeeper addon on it and
  starts it.
- **A server that is already on this computer:** choose the folder with `sbox-server` in it. Leave "Put the Boxkeeper addon on the server"
  checked, unless you added the addon from the Workshop.
- **A rented server:** see [rented servers](rented-servers.md).

Then choose **Link Steam account** at the top, so that you become the owner. Until then you use the recovery password, which only works
in the panel.

Players don't need you to open any ports. s&box connects them through Steam. They find the server by its name in the game's list.
Set **Steam game server token** in the settings if you want its address to stay the same after a restart. You make one at Steam,
with your own account.

## Opening the panel from other computers

By default only the computer it runs on can open the panel. Two safe ways to change that:

- **SSH, just for yourself.** Run `ssh -L 40125:127.0.0.1:40125 you@your-server` on your own computer, leave it open, and go to
  `http://localhost:40125`.
- **A name of your own with HTTPS, for all your staff.** See the next part.

Don't open port 40125 to the internet. Without HTTPS, others can read passwords and take over a session on the way.

## HTTPS

You need a name such as `panel.example.com` that points to the computer, and ports 80 and 443 open. A proxy such as
[Caddy](https://caddyserver.com) then adds HTTPS, and gets the certificate by itself:

```
caddy reverse-proxy --from panel.example.com --to 127.0.0.1:40125
```

Tell the panel the address that people use. Otherwise it refuses the name, and signing in with Steam doesn't work:

- Started by hand: `./boxkeeper --PublicUrl https://panel.example.com`
- As a service: `sudo systemctl edit boxkeeper`, add these two lines, then `sudo systemctl restart boxkeeper`

  ```
  [Service]
  Environment=BOXKEEPER_PublicUrl=https://panel.example.com
  ```

If the proxy runs on another computer, also give the panel its address with `--Proxy`, or it can't tell visitors apart when someone
keeps guessing the password. Let only the proxy reach the panel.

Players only need to reach the panel for [ban appeals](appeals.md), and programs on other computers for [the API](api.md). Everything else is for you
and your staff.

## Updating

### The panel and the addon

The owner of the panel sees a notice when there is a new version. Under **Panel settings**, **Update** installs it and restarts the panel,
which takes a few seconds. The servers that the panel runs restart along with it and get the new addon. Everything that was running starts
again. If the new version doesn't start, the old one comes back by itself, with the data from before the update. In
[a database of your own](database.md#backups), it goes on with what is there.

There you also choose what happens with later versions: the panel can tell you, install them by itself when nobody is playing, or not look.

This works the same on Windows, as a Linux service and in Docker. The panel downloads the new version from this project's releases on GitHub,
checks that it is complete, and keeps it in the folder `program` with its data. The program that you installed stays as it is, and starts the
newest version from now on.

The addon comes with the panel:

| Your server | How the addon follows |
|---|---|
| The panel runs it | By itself at the next start. The panel makes a backup first |
| Pterodactyl | By itself when you start or restart the server from the panel |
| SFTP or FTP | The overview says when the addon is older. Stop the server at your host, and choose **Update** in its settings |
| The addon comes from the Workshop | The server downloads it at every start. Update the panel at about the same time |

If the two are too far apart, the server shows "Needs an update" and says which of them is older. Bans and ranks go on working in the game
meanwhile.

**In Sandbox, updating from a version before prop protection turns that on**, together with a few other things. See
[what is on from the start](sandbox.md#what-is-on-from-the-start), and how to turn it off.

### The game server

Steam updates the game of every player by itself, and they can't join a server with an older version. So the panel asks Steam every 15 minutes
whether there is a new one, for the servers that it installed. Then the overview says so and has an **Update** button, and so does Discord if you
send **Server** events there.

With **Install new versions by itself when nobody is playing**, in a server's settings, you don't have to do anything. That is on for servers that
the panel set up. It waits until the server has been empty for five minutes. If the update fails, the server starts again as it was.

If your server is never empty, plan a restart with **Update the server first**. At a game host, the host updates the game.

### By hand

You can also replace the program yourself, such as on a computer without internet access. The panel uses the newer one of this program and the
one it downloaded.

- **Windows:** close Boxkeeper, and unpack the new version over the old one. Your data stays in `boxkeeper-data`.
- **Linux service:** `sudo systemctl stop boxkeeper`, unpack as before, `sudo systemctl start boxkeeper`.
- **Docker:** get or build the new image, `docker rm -f boxkeeper`, and run it again with the same volume. Do this now and then even if you
  update from the browser, because the image also has the system's own security updates.

### Going back

You can't always go back to an older version. If the server's bans and ranks were saved by a newer one, an older addon doesn't start and
says so, because it would lose them. Install the newer version again, or restore the backup from before the update. To go back to an older panel,
close it, delete the folder `program` in its data, and put `before-update.db` there in the place of `boxkeeper.db`. The panel deletes that
copy after 30 days. In [a database of your own](database.md), there is no such copy, and an older panel can use the same tables.

## Moving, backing up and removing

- Everything the panel knows is in its data folder: `boxkeeper-data` next to the program, `/var/lib/boxkeeper` for the service, or the
  volume in Docker. Close the panel before you copy it. If it uses [a database of your own](database.md#backups), copy both.
- That folder has the keys to your host passwords and webhooks. Keep copies of it as safe as those passwords.
- On Windows those keys only work for your own account on the same computer. After moving, enter host passwords, server passwords and
  webhooks again.
- Backups that the panel makes contain a server's saved data: ranks, bans, saves, [modules](modules.md) and its settings files. They aren't a copy
  of the panel, and don't contain chat.
- To remove Boxkeeper, delete its folder. To take the addon off a server, delete `addons/sandbox/Assets/boxkeeper` and
  `addons/sandbox/Code/BoxkeeperHardware.cs` there. The addon's data is in `data/<maker>/<gamemode>/boxkeeper`.

## Options

Add these after the program's name, such as `--ResetPassword true`. Each also works as an environment variable, such as
`BOXKEEPER_ResetPassword=true`.

| Option | What it does |
|---|---|
| `--PublicUrl https://panel.example.com` | The address people use, when a proxy adds HTTPS |
| `--Proxy 10.0.0.2` | The proxy's address or network, if it runs on another computer. Commas between several |
| `--Url http://127.0.0.1:40126` | Where the panel listens, such as another port |
| `--Data <folder>`, `--Backups <folder>` | Where the panel keeps its data and backups |
| `--Database <address>`, `--CopyFrom <address>` | Keeps the data in [PostgreSQL, MySQL or MariaDB](database.md), and brings it from there. The guide shows safer places for the address |
| `--ResetPassword true` | Forgets the recovery password and shows a new setup code. Servers and settings stay |
| `--OpenBrowser false` | Doesn't open your browser at the start |
| `--Updates off` | Never looks for new versions of the panel. A project on GitHub, such as `someone/boxkeeper`, gets them from there |

## Without the panel

Boxkeeper is made to be used with the panel. The addon also works alone, with its commands and its menu in the game (F8). What needs the panel:
running and updating the server, backups, the schedule, Discord, a log you can search, the rank editor, [ban appeals](appeals.md), ranks by
playtime, [the API](api.md), and anything for several servers, such as recognising the same computers there.

- **The addon** is in `boxkeeper-…-addon-sandbox.zip` on the releases page. Unpack it into the server's folder. For other gamemodes, see
  [getting the addon there](gamemodes.md#getting-the-addon-there).
- **Becoming the owner:** add yourself to `config/users.json` in the server's folder, with your own Steam ID. It works within a few seconds, also
  while the server runs. Then give others their rank with `!rank`.

  ```
  [
  	{ "SteamId": "00000000000000000", "Claims": [ "admin", "boxkeeper.owner" ], "Name": "Me" }
  ]
  ```

  People with only `admin` there count as Admin in Boxkeeper, unless you gave them another rank.
- **Modules:** put a module's folder in `data/<maker>/<game>/boxkeeper/modules/`, such as `data/facepunch/sandbox/boxkeeper/modules/thanks/`. Then
  type `!reloadmodules`, or restart the server. To remove a module, delete its folder. The included modules are in `optional/modules` in the
  addon's zip.

You can add the panel later. It finds the ranks, bans and history that are already there.

## When something goes wrong

- **"The server is running, but the Boxkeeper addon isn't answering":** open the server's settings and see whether the addon is installed.
  If it is, the console shows what is wrong. Bans don't work until this is solved.
- **You forgot the recovery password:** start the panel once with `--ResetPassword true`. Staff who sign in with Steam aren't affected.
- **"Boxkeeper can't write to …":** move the program to a folder of your own, or choose another one with `--Data`.
- **Something about the database:** see [when the panel doesn't start](database.md#when-the-panel-doesnt-start).
- **A game update broke something:** s&box changes often. Check for a newer Boxkeeper. You can stop the addon from loading by deleting its
  folder on the server, and its data stays.
