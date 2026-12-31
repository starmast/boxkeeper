# Commands, ranks and settings

Everything here also has a button: in the menu (F8, or `!menu`) and in the browser. `!help` lists what your own rank can use.

## Typing commands

Type them in chat, or in the box at the bottom of the menu. For example: `!ban Sam 2d breaking builds`.

- **Player:** part of their name, their whole name, their Steam ID, or `@me`. Put names with spaces in quotes: `!kick "Big Sam" spam`.
  To ban someone who just left, their name still works. That goes for the last 20 people, who are also on the menu's Players page. For
  anyone else who isn't on the server, use their Steam ID.
- **Players:** the same, or `*` for everyone else, or a rank such as `@moderator`.
- **Length:** `30m`, `2h`, `1d`, `2w` or `perm`.
- A `?` means that you can leave it out.

### In the server's console

Put `say` in front: `say !ban Sam 2d breaking builds`. This works in the panel's Console page, in planned console commands, in your host's
console and in the server's own window. `say !help` lists the commands.

- **It can do everything**, like an owner. The log shows "The server" as the one who did it.
- What needs you in the game, such as `!goto` or `!menu`, doesn't work there.
- The gamemode needs text chat, as Sandbox has. Without it, `say` does nothing.
- If the name of someone who is here, or who just left, starts with a command such as `!ban`, the console can't use that command. Otherwise a
  gamemode that announces "Sam won" could be tricked by such a name. Use the menu or the panel then.
- `kick` without `say !` is s&box's own command. Boxkeeper doesn't note it in the player's history.

## Players

| Command | What it does |
|---|---|
| `!kick player reason` | Removes them from the server |
| `!ban player length reason` | Bans them. Only people who can unban may shorten a ban that someone else gave |
| `!editban player length? reason?` | Changes a ban, and leaves alone what you leave out. The length counts from when the ban was given. The rules for shortening and for the longest ban are the same as for `!ban` |
| `!unban player` | Ends a ban. Use their Steam ID |
| `!warn player reason` | Warns them. Several warnings lead to a kick or ban, see [settings](#settings) |
| `!gag player length? reason`, `!ungag player` | Stops them from using text chat |
| `!mute player length? reason`, `!unmute player` | Stops their voice from being heard |
| `!pm player text` | Sends them a private message. Every player can use this, up to 10 times a minute, but only in the game |
| `!r text`, `!reply text` | Answers the last private message |
| `!note player text` | Adds a note that only staff see |
| `!history player` | Shows their last punishments and notes |
| `!alts player` | Shows other accounts that were used on their computer |
| `!unwarn number`, `!delnote number` | Removes your own warning or note, or anyone's if you can unban |
| `!goto player` | Takes you to them |
| `!bring players`, `!return players?` | Brings them to you, and sends them back |
| `!freeze players`, `!unfreeze players` | Holds them still, and lets them go again |
| `!jail player length? reason`, `!unjail player` | Keeps them in one small place. They can't build, fly or hurt anyone. It goes on when they leave and come back. Without a length, it lasts until someone lets them out |
| `!spectate player`, `!unspectate` | Watches them. Until you stop, nobody [sees you](#what-unseen-means) or bumps into you |
| `!vanish` | Walk around without being [seen](#what-unseen-means), or be seen again. Until then you can't hurt anyone, and nobody can hurt you |
| `!slay players?` | Kills them |
| `!god players?`, `!ungod players?` | Turns god mode on or off |

### What unseen means

While you watch someone or have vanished, other players don't see you, can't bump into you and don't hear your footsteps. Both end
when you leave. Watching also ends when you die, and `!vanish` when another map starts. Other staff see "unseen" next to your name. Some things
still give you away:

- The gamemode's own list of players still shows you.
- Your voice and your chat messages still reach others.
- Others hear your shots and most sounds of your tools. They also see what you do to props: something you hold with the physgun floats, with a
  glow where you hold it.
- A modified game could show you anyway, because everyone's game still knows where you are.

## Staff

| Command | What it does |
|---|---|
| `!report player text` | Tells staff about someone. Every player can use this |
| `!claim number`, `!close number text?` | Takes a report, and finishes it with an answer |
| `!staff text`, `!s text` | Talks to the other staff |
| `!announce text` | Shows a message to everyone |
| `!rank player rank length?` | Gives a rank, for good or for a while |
| `!allow player`, `!disallow player` | Changes the whitelist |
| `!set name value` | Changes a [setting](#settings) |
| `!jailplace`, `!jailplace off` | Players are jailed where you stand now, on this map. With `off`, or without such a place, they are jailed wherever they are |
| `!reloadmodules` | Loads the [modules](modules.md) again, after someone changed their files |
| `!debug` | Writes a file for a [bug report](install.md#debug-logs) into the server's folder, without names or chat |
| `!menu`, `!boxkeeper`, `!help text?` | Opens the menu, or lists commands |

Staff don't see reports about themselves and can't handle them. Only an Owner can. **A Discord channel that gets reports shows them to
everyone in it**, so leave reports out of a channel that all your staff read.

Each ban has a number, such as #12. The player sees it when they try to join, and staff can search for it under **Bans and mutes**. So someone
who asks about their ban only has to say the number.

[Modules](modules.md) can add more commands, such as `!votekick`.

## Only in the browser

- **Console:** what the server says now, and below that its log files from earlier starts, to read, search and download. Everyone with `panel.console` can
  see them, and chat is in them. The server's password and token are hidden.
- **Schedule:** restarts, backups, console commands and **messages to everyone**, at a time of day or every so many minutes. Several messages take
  turns. They appear in the chat, and not in the log or on Discord. Nothing is sent when nobody is playing.
- **Over time**, on a server's overview: how many people played, and how much processor and memory the server used, for a day, a week, a month or a
  year. The panel saves this every five minutes and keeps it for 400 days, without names.
  [At a game host](rented-servers.md), it depends on the connection.
- **What staff did**, under **Staff and ranks**: each person's bans, kicks, warnings, gags, mutes and finished reports, and how long they
  played, in the last 7, 30 or 90 days. Only people who can give ranks see it. A high number doesn't mean good work, so look at the
  log as well.
- **[Ranks by playtime](#ranks-by-playtime)**, under **Staff and ranks**.
- **[Ban appeals](appeals.md):** a page where banned players can ask to have their ban looked at again, and one where staff answer.
- **[Keys for your own tools](api.md)**, such as a Discord bot.
- **[Several servers](several-servers.md):** all of them on one page, and shared staff, bans, gags and voice mutes.

## Only in Sandbox

| Command | What it does |
|---|---|
| `!cleanup players` | Removes everything they spawned. For someone who left, use their Steam ID or the name they had |
| `!freezeprops players` | Stops what they spawned from moving |
| `!freezeall`, `!cleanall` | The same for everyone's |
| `!props` | Shows who has spawned the most |
| `!owner` | Shows who spawned the thing you are looking at |
| `!friend player`, `!unfriend player`, `!friends` | [Lets someone move what you spawned](sandbox.md#building-with-friends), stops that, and shows who may. Every player can use these |
| `!strip players` | Takes their weapons and tools. They can get new ones |
| `!hp players number` | Sets their health, from 1 to 1000 |
| `!block thing rank?`, `!unblock thing` | [Blocks a tool, weapon, entity or model](sandbox.md#blocking-tools-weapons-entities-and-models) for everyone below a rank |
| `!limit rank kind number` | Sets [how many things of a kind](sandbox.md#limits) a rank may have |
| `!noclip players?` | Turns noclip on or off |
| `!importbans` | Copies Sandbox's own bans to Boxkeeper |

Prop protection, limits and more are explained in [protecting a Sandbox server](sandbox.md).

## Ranks

Everyone has one rank. You can change these, and add your own, in the browser under **Staff and ranks**.

| Rank | Level | Can |
|---|---|---|
| Owner | 100 | Everything |
| Admin | 75 | What moderators can, and also: unban, give ranks, whitelist, slay, god mode, take weapons, set health, remove everyone's props, read the log, announce, and start or stop the server |
| Moderator | 50 | Open the panel, kick, ban, warn, gag, mute, notes, other accounts, reports, staff chat, go to, bring, freeze, jail, watch, vanish, noclip, and tidy up props |
| Player | 0 | Report others |

- You can only act on people with a lower level than your own, and only give ranks below your own.
- A rank can include everything from another rank, and a rank can be for a limited time.
- `panel.console` and `panel.settings` are for people you trust completely. With the console, someone can do nearly anything on the
  server, whatever their rank. That includes giving out ranks.
- The owner of the panel can do everything on every server in it.
- With more than one server, people can have [the same rank on all of them](several-servers.md#shared-staff), or on some.

### Ranks by playtime

People can get a rank by themselves once they have played long enough, such as Regular after 20 hours. In the browser, open **Staff and ranks**, then
**Ranks by playtime**, **Add a rank**. You choose the rank, the hours, and where they count: this server, its [group](several-servers.md#groups) or
all servers. For several servers it has to be a [shared rank](several-servers.md#shared-staff).

- **Only ranks without rights for staff** can be earned this way, and only ones that are weaker than every rank with such rights. If you give the rank
  such a right later, it no longer counts for the people who earned it.
- What can such a rank be good for? Higher [limits](sandbox.md#limits), a [blocked tool](sandbox.md#blocking-tools-weapons-entities-and-models),
  or a [reserved place](modules.md#the-included-modules).
- **Time from before counts too**, as far as the panel knows it. So does time spent doing nothing, unless the [AFK kick](modules.md#the-included-modules)
  ends it. Someone who wasn't there for 400 days starts again at zero.
- The rank comes while they play, with a message. If they have another rank, the stronger one counts.
- These people aren't in the list of staff, so it stays short. The rule says how many there are.
- If someone shouldn't have such a rank, open their page and choose **Take it away**. They then don't get it back by themselves.
- The rank also counts while the panel is off. New ones only come while it runs.

## Settings

In the browser under **Settings**, in the menu, or with `!set`:

| Setting | At first | What it does |
|---|---|---|
| `whitelist` | `off` | Only staff and people on the whitelist can join |
| `warnings` | `3 kick, 4 ban 1d, 5 ban 1w` | What happens after that many warnings, or `off`. It can also be a gag, such as `2 gag 1h` |
| `warningdays` | `30` | How many days a warning counts |
| `reasons` | `off` | Buttons for the reasons you use most, such as `Prop spam 1d, Harassment 1w, Rude name`. They fill in the reason, and the length if there is one. Staff can still change both |
| `appeal` | `off` | Where banned players can ask about their ban, such as `discord.gg/abc`. They see it when they try to join. At most 40 characters. It can also be the panel's own page for [ban appeals](appeals.md) |
| `pm` | `everyone` | Who can start a private message: `everyone`, `staff` or `off`. With `staff`, players can only answer |
| `logs` | `chat, kills, building` | [What is written down](#what-is-written-down) about players, or `off` |
| `logdays` | `30` | After how many days that is deleted, from 1 to 365 |
| `evaders` | `tell` | What happens when [a banned player may be back](ban-evasion.md): `tell` the staff, `kick` them, or `off` |
| `computerids` | `on` | [Recognise computers](ban-evasion.md), to notice other accounts of a banned player |
| `language` | `en` | The [language](languages.md) of what players see, the log and Discord: `en`, `de`, `es`, `fr` or `ru`. In the browser, everyone chooses their own |
| `menukey` | `F8` | The key that opens the menu |
| `limit.ban.<rank>` | `2w` for Moderator, else `off` | The longest ban that rank can give, such as `!set limit.ban.moderator 3d`. Bans that follow from warnings have no limit, and neither do bans in Sandbox's own admin menu, which needs the game's `admin` permission |
| `limit.props.<rank>` | `off` | Sandbox: how many things someone with that rank may have spawned at once, such as `!set limit.props.player 200` |
| `limit.<kind>.<rank>` | `off` | Sandbox: the same for [one kind of thing](sandbox.md#limits), such as `!set limit.thrusters.player 10`. These are only listed once they are set |
| `sandbox.protection` | `on` | [Players can't touch each other's things](sandbox.md#prop-protection) |
| `sandbox.friends` | `on` | Players can choose [friends who may move their things](sandbox.md#building-with-friends) |
| `sandbox.leftovers` | `10` | After how many minutes the things of [players who left](sandbox.md#things-of-players-who-left) are removed, or `off` |
| `sandbox.blocked` | `off` | [What is blocked](sandbox.md#blocking-tools-weapons-entities-and-models), such as `dynamite moderator, cloud admin` |
| `sandbox.spawnspeed` | `20` | How many new things someone can make in 10 seconds, or `off` |
| `sandbox.lag` | `freeze` | What happens [when the server can't keep up](sandbox.md#when-the-server-cant-keep-up): `freeze`, `tell` or `off` |

Only Owners can change settings at first, and so only they can use `!block`, `!limit` and `!jailplace`. Other ranks need `boxkeeper.settings`.
[Sandbox's own settings](sandbox.md#sandboxs-own-settings) are listed there too.

[Modules](modules.md) have settings of their own, such as `welcome.text`.

## What is written down

So that staff can look back at what happened, Boxkeeper writes down what players say and do:

| Kind | What | Where |
|---|---|---|
| `chat` | Chat messages that others could see, and **private messages** | Gamemodes with chat |
| `kills` | Players who kill other players, and with what | Gamemodes that use the engine's own damage events |
| `building` | What players spawn, which tools they use, and what was refused because it is blocked | Sandbox |

- **Who can read it:** ranks with `boxkeeper.log`, which are Admin and higher at first. In the browser under **Activity**, where you choose what
  to see, or from a player's page. In the game, on the menu's page "Chat and kills". It never goes to Discord.
- **How long:** 30 days, or whatever `logdays` says. Then both the server and the panel delete it. The daily copies of the panel's data can have it
  for about a week more.
- **Backups** don't contain it. A copy of the panel's whole data does, such as the one from [before an update](install.md#going-back).
- **It can be some seconds late.** To keep the server fast, it is written every 10 seconds, and repeats are counted: `Alex spawned Wooden Crate × 8`. If
  the server crashes, the last seconds are lost.

**Tell your players**, for example in your rules. Whoever sends a private message is told that staff can read it, but nobody is told about the
rest. In many countries this counts as personal data. If you don't want it, use `!set logs off`.
