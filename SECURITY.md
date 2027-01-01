# Security

## Reporting a problem

Please don't open a public issue for something that others could misuse. Use **Report a vulnerability** under this project's **Security**
tab on GitHub. Say which version you have, and how to see the problem happen.

Only the newest version gets fixes.

## How Boxkeeper is protected

- **Only this computer can open the panel** unless you choose otherwise. It refuses names it wasn't told about.
- **Setting up needs a code** that only appears where the panel runs.
- **Staff sign in with Steam.** Boxkeeper never sees their Steam password. What they may do is looked up for every request, so taking away
  a rank works at once.
- **The recovery password** is stored as a slow, salted hash. After ten tries in a minute, an address has to wait.
- **Ranks are checked twice:** by the panel, and again by the addon on the server. People can only act on lower ranks, and can't give
  anyone rights that they don't have themselves.
- **Passwords, keys, tokens and Discord addresses are encrypted** in the panel's database and never shown again. They are hidden in the
  console too.
- **Everything staff do is logged**, with who did it.
- **[Keys for your own tools](docs/api.md)** are only stored as a hash. Each one works only where you say, can do only what you ticked, and can
  only act on lower ranks. The addon checks that again. No key can reach the console, settings, ranks, files, private messages or staff notes.
- **[Ban appeals](docs/appeals.md) are off at first.** Whoever signs in there only learns about their own bans, and not who gave them.
- **Updates of the panel** come over HTTPS from this project's releases on GitHub, and only the panel's owner can start or allow them. A
  download that doesn't match the release's `SHA256SUMS` isn't used.
- **The [live connection](docs/install.md#the-live-connection)** is only added when someone with `panel.server` asks for it. The server calls the panel,
  never the other way round, with a key that only counts for that server. Through it, the panel reaches nothing but the gamemode's data folder. For
  servers on its own computer the panel listens on one more port, which other computers can't reach and which answers nothing else.
- **SFTP and FTP:** the panel remembers the server's key and stops if it changes. FTP without encryption is only used if you allow it.

## What you should know

- **Owners of the panel can run programs on the computer it runs on**, because they choose folders, start options and gamemodes. Only
  make people owners if you trust them with that computer.
- **`panel.console` is nearly everything on that server.** Someone with it can get around the ranks. `panel.settings` decides which
  gamemode and Workshop items run. `panel.backups` lets someone download all of the server's data, including staff notes, and go back to
  older ranks. None of the ranks except Owner have these at first.
- **Debug logs are for posting in public**, so names, Steam IDs, addresses, passwords and chat are taken out. That only works for what Boxkeeper
  knows. Look through the file first. The panel never sends it anywhere, and only its owners can make it.
- **Other addons on the same server can reach Boxkeeper's files.** All addons of a gamemode share one data folder, so a harmful one could
  give itself commands or change ranks. It can also read the key of the live connection, and with that pretend to be this server to the panel. Only add Workshop items that you trust. The panel also has no way to notice this.
- **Whoever controls a rented server controls its ranks.** Your host, or anyone with its password, can make themselves Owner there. That
  only counts for that server, not for the panel or your other servers.
- **If that server shares its bans, gags or voice mutes, it can also ban and unban people on the others**, and claim that someone else did
  it. For a server you don't fully trust, switch off **Count on the others** on the page Sharing. It then only receives. See
  [several servers](docs/several-servers.md#servers-you-dont-fully-trust). Shared ranks and staff only come from the panel. Ranks by playtime rely on the
  hours that each server reports, but they are never ranks for staff.
- **On Linux and in Docker, file permissions protect the encryption keys.** Someone who can read the panel's data folder as its user or as
  root can read the saved passwords. On Windows the keys are also tied to your Windows account. Keep copies of that folder safe.
- **If the panel uses [a database of your own](docs/database.md), whoever can write to that controls the panel.** They could make themselves an owner. Give
  it a user of its own, keep the internet away from it, and use encryption if it is on another computer.
- **Use HTTPS when others open the panel.** See [installing](docs/install.md#https). Without it, passwords, sessions and keys can be read on the
  way.
- **For ban appeals, everyone has to be able to reach the panel.** The page for staff is then at the same address. Leave appeals off, and
  let only your staff reach the panel, if you don't want that.
- **Whoever has a key can do what it allows.** Give each program only what it needs, and an end date if it is only for a while. A key that reads
  records also shows which staff member gave a ban.
- **Boxkeeper keeps data about players:** their visits and how long they played, IDs for their computer, one of them made from its hardware, their
  appeals, their friends in Sandbox, and what their public Steam profile says about bans and age. The IDs differ from server to server. Servers
  that share their bans in your panel also have one in common, so that they recognise the same computers. See
  [what is kept and for how long](docs/ban-evasion.md#what-is-kept-and-what-to-tell-players).
- **The programs aren't signed.** Compare the download with `SHA256SUMS` on the releases page if you want to be sure. The panel does that for
  its updates, and so does the installer for Linux, but the list comes from the same place as the download. It shows damage, and doesn't help if someone
  takes over the project on GitHub. Choose "Tell me" or `--Updates off` if you would rather look at a release first.
- **The panel's daily copies have nearly everything it knows,** such as visits and chat, but not the keys to your saved passwords. Only the panel's own
  account can read them on Linux. If you choose another folder for backups on Windows, look at who can open that.
- **What the panel asks others by itself:** GitHub once a day for a new version, and Steam every 15 minutes for one of the game server. It
  sends nothing about you, your servers or your players. They do see the panel's IP address, like any website.

## If something went wrong

- **A phone or computer was lost:** Panel settings, **Sign everyone out**.
- **Someone knows the recovery password:** change it there. That ends every session that used it.
- **Someone had a rank they shouldn't have:** take it away under Staff and ranks, then look at Activity for what they did.
- **A key for your own tools leaked:** Panel settings, **Keys for your own tools**, **Remove**. It stops working at once. The log shows what it did.
- **Someone may know the key of a live connection**, such as through a harmful addon on that server: **Remove** it in the server's settings and add it again.
  That makes a new key, and the old one stops working at once.
- **Someone may have read the panel's data folder:** change your host passwords, API keys, server password, Steam token and Discord webhooks, and make
  new keys for your live connections in the same way.
