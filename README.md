# Boxkeeper

Run your [s&box](https://sbox.game) servers from your browser and from the game. Boxkeeper is a web panel with an in-game admin addon.
They share the same ranks, bans and logs.

![The panel's overview: a server that is online, its players, and buttons to warn, kick or ban each of them](docs/images/overview.png)

**This is version 0.9, a first test version.** It has been tried on real s&box servers, but not yet by many people. Please keep
backups, and see [what hasn't been tested](#not-tested-yet).

## What it does

- **In the game** (F8, or `!help` in chat): ranks, kick, ban, gag, voice mute, warnings that lead to a ban, a whitelist, notes
  and history, reports, staff chat, going to or bringing players, freezing, jail, walking around unseen and god mode
- **To look back at:** chat, private messages, kills and building, kept for 30 days or as long as you like. See
  [who can read that](docs/commands.md#what-is-written-down)
- **Against ban evaders:** every visit is kept, and staff hear when a banned player seems to be back with another account, or when
  someone's Steam account is new or has bans. Servers that share their bans also recognise each other's computers. See
  [how that works](docs/ban-evasion.md)
- **[Ban appeals](docs/appeals.md):** banned players ask on a page of the panel, and staff lift the ban, shorten it or say no
- **In Sandbox also:** [prop protection](docs/sandbox.md) that covers the physgun, tools and models blocked by rank, limits for each rank, freezing
  props when the server lags, friends who may move each other's things, noclip, and Sandbox's own settings and admin menu
- **[Ranks by playtime](docs/commands.md#ranks-by-playtime):** regulars get a rank by themselves, with limits or a reserved place of their own
- **Modules:** turn on welcome messages, a chat filter, an AFK kick, votes or reserved places, or [write your own](docs/modules.md)
- **In the browser:** all of that, plus a searchable log and a rank editor. It works on a phone too
- **Your server, from the browser:** install, start, stop and update it, live console and older logs, Workshop list, planned restarts with
  warnings, repeated messages, backups, Discord, and charts of players, processor and memory
- **Several servers:** all on one page, with staff, bans, gags and voice mutes that count [on all of them, in a group, or on one](docs/several-servers.md)
- **Your own tools:** a Discord bot or a shop can use [the API](docs/api.md), with a key that only allows what you choose
- **Five [languages](docs/languages.md):** English, German, Spanish, French and Russian, in the game and in the browser
- **Updates with one button, or by themselves:** the panel with its addon, and the game server. A version of the panel that doesn't start
  makes way for the one before it. See [updating](docs/install.md#updating)
- **Rented servers too:** through your host's Pterodactyl panel, SFTP or FTP
- **[A live connection](docs/install.md#the-live-connection)**, if you add it: the panel and the game tell each other at once, in place of looking now and then

Staff sign in with Steam, and can do in the browser exactly what their rank allows in the game. Servers keep their ranks and bans while the
panel is off. You can also use [the addon without the panel](docs/install.md#without-the-panel), but it does less.

| | |
|---|---|
| ![The menu in the game with a player's page, and a ban being filled in with a reason and a length](docs/images/game-ban-form.jpg)<br>The menu in the game, on F8 | ![The reports page of the menu in the game, with buttons to take or close each report](docs/images/game-reports.jpg)<br>Reports from players, in the game and in the panel |
| ![A player's page with all staff actions, and another account on the same computer that is banned](docs/images/player.png)<br>A player who may be back with another account | ![The log with chat, kills and what was built](docs/images/log.png)<br>Chat, kills and building, to search through |
| ![Charts of players, processor and memory over a week](docs/images/charts.png)<br>How busy the server was | ![The form for a rank, with its strength and permissions](docs/images/rank-editor.png)<br>Ranks that may do exactly what you choose |

The servers and players in these pictures are made up.

## Get started

1. Get Boxkeeper from the [releases page](../../releases). For Windows, download it and unpack it. For Linux, copy one line from there.
2. On Windows, start `Boxkeeper.exe`, and your browser opens. On Linux it starts by itself, and shows a setup code and how to open it.
3. Choose a recovery password, then **A new server**. Boxkeeper downloads the s&box server (about 10 GB), adds its addon and starts it.
   If you already have a server, choose that instead.
4. Choose **Link Steam account** at the top. That makes you the owner, in the panel and in the game.

## Guides

- [Installing](docs/install.md): Windows, Linux, Docker, HTTPS, updating, and a forgotten password
- [Rented servers](docs/rented-servers.md): connecting to a game host
- [Using your own database](docs/database.md): PostgreSQL, MySQL or MariaDB in place of the panel's own file
- [Commands, ranks and settings](docs/commands.md)
- [Several servers](docs/several-servers.md): groups, shared staff and shared bans
- [Protecting a Sandbox server](docs/sandbox.md): props, blocking, limits and lag
- [Ban appeals](docs/appeals.md): turning them on, and what players and staff see
- [Languages](docs/languages.md): choosing one, and correcting or adding a translation
- [Modules](docs/modules.md): the optional features, adding one, and making one
- [Connections and ban evasion](docs/ban-evasion.md): what is kept about players, and what to tell them
- [Other gamemodes](docs/gamemodes.md): what works outside Sandbox
- [The API](docs/api.md): using the panel from your own programs
- [Security](SECURITY.md): how it is protected, what to look out for, and how to report a problem
- [Contributing](CONTRIBUTING.md): building it, tests, and how the project is laid out

## Not tested yet

- A real rented host over the internet. The host panel, SFTP and FTP were tested against real copies of that software
- [The live connection](docs/install.md#the-live-connection) over the internet with HTTPS. It was tested with a real server and a real player on one computer
- Starting the panel together with Windows, after really signing in to it
- Updating the panel from a real release on GitHub. It was tested with a copy of the releases page on the same computer, on Windows, Linux and in Docker
- The translations. Nobody who speaks German, Spanish, French or Russian has checked them yet
- Many real players. At most two people were on a server at a time. With 128 pretend players, 5,000 bans and 500,000 log entries, the panel and
  what the addon does all the time stayed quick. That says nothing about connections, voice or physics

Boxkeeper is a community project. It isn't affiliated with Facepunch Studios or Valve. [MIT licence](LICENSE).
