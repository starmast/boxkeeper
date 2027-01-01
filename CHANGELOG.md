# What is new

The newest version comes first. The panel tells its owner about a new one, and installs it under **Panel settings**.

## 0.9.1

- **Newer Steam accounts:** the IDs that start with 7656119 will run out. Boxkeeper now also takes the next ones, which start with 7656120. Before, those
  players couldn't be banned, get a rank or sign in to the panel, and debug logs would have shown their IDs. This needs the new addon too. Servers that the
  panel runs get it with the update, and [the guide](https://github.com/starmast/boxkeeper/blob/main/docs/install.md#updating) has the steps for the others
- **Shared bans, gags and mutes:** when staff ended or changed one on another server in the moment after it arrived there, the old one could come back. Now what
  they did counts
- **A security fix** for panels on Windows that use MySQL or MariaDB with `sslmode=verify-full` and `ssl-ca`: a certificate that the same authority made for another
  computer was accepted ([GHSA-cwmm-6395-fr7q](https://github.com/mysql-net/MySqlConnector/security/advisories/GHSA-cwmm-6395-fr7q))

## 0.9.0

The first public version, for trying it out. It has run on real s&box servers, but not yet with many players, so please keep backups.

- **A panel in the browser** for one or several s&box servers: install, start, stop and update them, live console, log files from earlier starts,
  planned restarts, backups, Discord, and charts
- **An admin addon for the game** (F8, or `!help` in chat): ranks, bans, gags, mutes, warnings, reports, jail, notes, and a history
- **Both work together:** the same ranks and bans in the browser and in the game. Staff sign in with Steam, and can do what their rank allows
- **Against ban evaders:** staff hear when a banned player seems to be back with another account
- **Commands in the server's console** too: `say !ban Sam 2d spamming`
- **For Sandbox:** prop protection, limits by rank, blocked tools and models, and freezing props when the server lags
- **Ban appeals, ranks by playtime, modules, and an API** for tools of your own
- **Rented servers** through Pterodactyl, SFTP or FTP
- **A live connection** that you can add to a server, so that the panel and the game hear from each other at once
- **Debug logs:** one file for a bug report or after a crash, from the panel or with `!debug` in the game, without names, addresses or chat
- **Five languages:** English, German, Spanish, French and Russian. Nobody who speaks the last four has checked them yet
