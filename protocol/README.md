# Boxkeeper file protocol, version 1

The addon and the panel talk through small files in the server's data folder, `<server>/data/<maker>/<game>/boxkeeper/`. Each
gamemode has its own, such as `data/facepunch/sandbox/boxkeeper/`. The folder with the newest `snapshot.msg` is the one in use.

| Path | Written by | Read by | Contents |
|---|---|---|---|
| `inbox/<time>-<id>.msg` | panel | addon, which deletes it | One command |
| `events/<epoch>-<number>.msg` | addon, which prunes old ones | panel | Up to 100 things that happened, in order |
| `snapshot.msg` | addon, every 2 seconds | panel | Who is online. Also the addon's heartbeat |
| `about.msg` | addon, when it changes | panel | The commands, settings and permissions of this gamemode |
| `state/bans.msg`, `gags.msg`, `mutes.msg`, `jails.msg`, `ranks.msg`, `history.msg`, `reports.msg`, `settings.msg` | addon | panel | The full current list. A panel must hide a report from the person it is about, as the addon does |
| `state/shared.msg` | addon | addon | The ranks and staff that the panel sent for several servers, as `ranks.msg` has them. They come on top of the server's own |
| `state/earned.msg` | addon | addon | Who has a rank for the time they played, from the panel |
| `state/*.bak`, `state/handled.msg`, `state/computers.msg`, `state/friends.msg`, `state/module-*.msg`, `debug.msg` | addon | addon | Private to the addon |
| `debug.txt` | addon, when something in it broke or someone typed `!debug` | panel, for the debug logs | What the addon knows about itself, for people to read. An ordinary text file without the frame below, and nothing may rely on what it looks like |
| `modules/<id>/module.json`, `module.csx` | panel, or the owner | addon, and the panel for the list | [Modules](../docs/modules.md). These two are ordinary files without the frame below |

Every file has one writer. The addon owns all of this data. The panel only asks for changes. After it changed something in `modules/`, it sends
`modules.load`.

## Frame

Every `.msg` and `.bak` file is one header line, then the body, which runs to the end of the file:

```
BOXKEEPER1 json <sha256 of everything after this line, lowercase hex>
{"id":"..."}
```

- The number in the first word is the version of this protocol that the file was written with.
- The second word is `json` when the body is plain JSON, or `gzip` when that JSON was compressed. Compress a body of more than 2048
  bytes, and leave a smaller one alone, because it would hardly shrink. A reader accepts both at any size.
- The line ends with a single `\n`. The JSON is UTF-8 without a byte order mark.
- The checksum covers the bytes exactly as they are in the file, so for `gzip` the compressed ones.
- A body can be at most 32 MB of JSON. A reader stops unpacking there and treats the file as damaged.
- A reader that finds a bad header or checksum leaves the file alone and tries again, because it may still be arriving. The
  addon gives up on an inbox file after 30 seconds, deletes it and reports `command.rejected`.
- Write to a name ending in `.tmp`, then rename, wherever that is possible. The addon writes in place, so expect to see some of its
  files half written.

To read a compressed file by hand: `tail -n +2 bans.msg | gunzip`.

Steam IDs are always strings. JavaScript can't hold them as numbers. Times are whole seconds since 1970, UTC.

## Versions

Adding something doesn't need a new version. A reader ignores fields it doesn't know and does without the ones it misses. The
number only goes up when the other side would otherwise get something wrong.

The first word of a file and the space after it never change shape. That way each side can tell a file from another version from a
damaged one, whatever else is different:

- **The addon finds a saved list with a higher number.** This happens when someone goes back to an older addon. It doesn't start
  and doesn't change any list, because starting without the bans and then saving would lose them. It says so in the snapshot's `problem`.
- **The addon finds a command with another number.** It deletes it and answers with a `command.result` that says which side
  to update. The command's ID comes from the file's name.
- **The panel finds a snapshot with another number.** It reads and sends nothing else, and shows which side to update.

An addon with a new number has to go on reading lists with the old one, because nobody else has them.

## Commands

```json
{
  "id": "5f2c9a7be0d1",
  "issued": 1798400000,
  "expires": 1798400060,
  "actor": { "kind": "user", "steamId": "76561197960265729", "name": "Alex" },
  "type": "ban",
  "args": { "steamId": "76561197960265730", "name": "Sam", "minutes": 2880, "reason": "Spamming props" },
  "language": "de"
}
```

- `id` is 8 to 64 characters from `a-z` and `0-9`. The file name starts with the time in milliseconds (13 digits), so
  sorting by name gives the order they were sent.
- `actor.kind` is `user`, checked against that Steam ID's rank, `console`, which may do anything, or `key` for a program with a
  [key](../docs/api.md). A `key` has a name and no Steam ID, and the command then says what it may do:
  `"key": { "strength": 50, "may": ["boxkeeper.ban"], "longestBan": 1440 }`. It can act on ranks weaker than `strength`, and `longestBan` is in minutes, or 0
  for any length.
- `language` is what the person asking reads. The answer comes in it. Without it, or if the addon doesn't know it, the server's language counts.
- **The addon decides whether the actor is allowed.** The panel's own checks are only there to give faster answers.
- A command runs at most once. The addon remembers each `id` until it expires, and records it before acting.
- A command past `expires` does nothing. `expires` can be at most 7 days after `issued`.

| Type | Arguments | Permission |
|---|---|---|
| `kick` | `steamId`, `reason` | `boxkeeper.kick` |
| `ban` | `steamId`, `name`, `minutes` (0 is permanent), `reason` | `boxkeeper.ban`, and `boxkeeper.unban` to shorten someone else's ban. A rank can have a longest ban |
| `ban.edit` | `steamId`, `minutes` counted from when the ban was given (0 is permanent, **-1 leaves it as it is**, and leaving it out means 0), `reason` (empty leaves it as it is) | `boxkeeper.ban`, with the same rules as `ban` |
| `unban` | `steamId` | `boxkeeper.unban` |
| `warn` | `steamId`, `name`, `reason` | `boxkeeper.warn` |
| `gag`, `mute` | `steamId`, `name`, `minutes` (0 is permanent), `reason` | `boxkeeper.gag`, `boxkeeper.mute` |
| `ungag`, `unmute` | `steamId` | `boxkeeper.gag`, `boxkeeper.mute` |
| `jail` | `steamId`, `minutes` (0 is permanent), `reason`. Only for someone who is in the game | `boxkeeper.freeze` |
| `unjail` | `steamId` | `boxkeeper.freeze` |
| `jail.place` | `text`: `off`. A place can only be chosen in the game | `boxkeeper.settings` |
| `note` | `steamId`, `name`, `text` | `boxkeeper.notes` |
| `record.remove` | `number` of a warning or note | `boxkeeper.notes` for one's own, and `boxkeeper.unban` for other people's |
| `rank.set` | `steamId`, `name`, `rank`, `minutes` (0 is for good; `player` removes the rank) | `boxkeeper.ranks` |
| `rank.save` | `newRank` with `id`, `name`, `immunity`, `inherits`, `permissions` | `boxkeeper.ranks.edit` |
| `rank.delete` | `rank` | `boxkeeper.ranks.edit` |
| `whitelist.add`, `whitelist.remove` | `steamId`, `name` | `boxkeeper.whitelist` |
| `settings.set` | `name`, `text` (the value) | `boxkeeper.settings` |
| `modules.load` | None. Loads all modules again | `boxkeeper.settings` |
| `pm` | `steamId`, `text`. Only for someone who is in the game | None |
| `report.claim`, `report.close` | `number`, `text` (the answer, when closing) | `boxkeeper.reports`. For a report about oneself, only the rank `owner` |
| `staff.say` | `text` | `boxkeeper.staff` |
| `announce` | `text`, shown to everyone. With `quiet`, which only works for the actor `console`, it is just a line in the chat and isn't logged | `boxkeeper.announce` |
| `tell` | `steamId`, `text`, shown to one player who is in the game | `boxkeeper.announce` |
| `shared.punishments` | `list` (`bans`, `gags` or `mutes`), `changes`, `number`. See [several servers](#several-servers) | Only the actor `console` |
| `shared.staff` | `staff` with `rev`, `ranks` and `users`. Replaces what was there | Only the actor `console` |
| `shared.computers` | `network` with `salt`, `secret`, `rev`, `base`, `add` and `remove`. See [the same computers](#the-same-computers) | Only the actor `console` |
| `rank.earned` | `earned` with `rev`, `base`, `isLast`, `add` and `remove`. See [ranks by playtime](#ranks-by-playtime) | Only the actor `console` |
| `freeze`, `unfreeze` | `steamId` | `boxkeeper.freeze` |
| `god`, `ungod` | `steamId` | `boxkeeper.god` |
| `slay`, `return` | `steamId` | `boxkeeper.slay`, `boxkeeper.goto` |

Gamemodes add their own. Sandbox has `noclip`, `strip`, `props.clean`, `props.freeze` (`steamId`), `hp` (`steamId`, `text`), `props.cleanall`,
`props.freezeall`, `friend.add`, `friend.remove`, `friend.list`, `blocks.add` and `blocks.remove` (`text`), `limit.set` (`rank`, `name`, `text`) and `bans.import`. The commands of modules are called `module.<id>.<name>`. `about.msg` describes every command this server understands, so check it before
offering a button. A few, such as `goto` and `vanish`, need the person to be in the game and are refused from the panel's recovery sign-in.

Each command produces one `command.result` event with `command` (its id), `ok` and `message`. One that changes several things also has a `count` of
how many it did.

## Events

```json
{ "epoch": "17984000001235f2c9a7b", "events": [{ "seq": 201, "at": 1798400000, "type": "player.join", "message": "Sam joined." }] }
```

- `epoch` is made anew each time the server starts: the time in milliseconds (13 digits), then 8 random characters from `a-z` and
  `0-9`. Sorting by it gives the order in which the server ran.
- `seq` starts at 1 with every epoch and counts up by one.
- The file's number has 6 digits and is `(seq - 1) / 100`, rounded down. So `17984000001235f2c9a7b-000002.msg` holds events 201 to 300.
  The addon writes the newest file again with each event until it is full.
- The addon keeps the newest 2000 files, so that a panel that was away can catch up. They hold up to 200,000 events.
- `last.bak` is a copy of the newest file, written right after it. If the server ended while writing that file, the addon repairs it
  from the copy at the next start. A panel doesn't need to look at it.

The addon doesn't know or care whether a panel is there. A panel that knows the current epoch works out which file comes next. When the epoch changes, it lists the folder and reads what it
missed from the last epoch it knows, then the ones after that. If the numbers skip some, or the last file it read is gone, events are
missing, and it should say so. A game host can put back an older copy of all these files. The events that
follow have a new epoch, so they can't be mistaken for ones the panel already has.

After writing events other than `log.*`, and the snapshot that goes with them, the addon prints `[Boxkeeper] news <seq>` in the server's console. A
panel that only sees the console and reads files through a host can wait for that line. It is a hint and nothing more: all data
comes from the files, and a panel also has to look now and then without it.

Every event has a `message` in the server's language, the setting `language`. So a reader can show types it has never heard of, but mustn't look for words in
it. What was said is also in `reason` for `staff.chat` and `announce`. Most types are named after
the command that caused them. The others are `addon.start`, `addon.damaged` (a saved list couldn't be read), `player.join`,
`player.leave`, `player.computer`, `player.computer.shared`, `join.refused` (a module turned someone away), `rank.earned`, `evader.found`, `evader.refused`, `evader.changed`, `report.open`, `staff.chat`, `ban.expired`, `gag.expired`, `mute.expired`, `jail.expired`, `rank.expired`, `ban.refused`,
`whitelist.refused`, `shared.bans`, `shared.gags`, `shared.mutes` and `shared.staff` (something came from the shared lists), `command.result`, `command.rejected`, `addon.module` (a module couldn't start or was turned off), `props.leftovers` and `lag` (in Sandbox), `module.*` for what modules write
down, `log.*`, and `game.*` for things done with the gamemode's own admin menu. A `ban` has its `number`.

What players say and do comes as `log.chat`, `log.pm`, `log.kill`, `log.spawn` and `log.tool`. Handle these with care:

- They are only for people with `boxkeeper.log`, and shouldn't go anywhere else, such as to Discord.
- They come up to 10 seconds late. The same thing several times in a row is one event with a `count`, and the `message` says so too.
- They are deleted after `logDays` in `settings.msg`. The addon replaces them with `log.deleted`, which only has `seq`, `at` and `type`, so that the
  numbers go on. A reader that keeps events has to delete its own, and mustn't read them again.

Events about visits say more:

- `player.join`: `owner` is the account that lends the player the game through Steam's family sharing. It is left out when the game is their own.
- `player.computer` comes a moment after joining, once per visit. `saved` is the ID that this server gave the computer, made from the first
  account it saw there and a secret, so the server can tell when it was changed. `computer` is the ID made from the computer's hardware, or
  the same as `saved` on servers without the compiled part for that. Both have 32 characters from `0-9` and `a-f`, and mean nothing on
  another server. Two accounts share a computer if either ID is the same. Don't show whole IDs to people. The first 8 characters are
  enough to tell computers apart.
- `player.computer.shared` is the same for the pair of IDs that [several servers have in common](#the-same-computers).
- `evader.changed`: the player's game came with a saved ID that this server never gave out.
- `player.leave`: `seconds` is how long they were there, and `reason` is `kicked` or `banned`. Without a reason they left by themselves or lost the
  connection. When the server itself ends, nobody gets this event. The next one is `addon.start`, with another epoch.
- `ban.refused`, `whitelist.refused` and `evader.refused`: someone wasn't let in. `evader.refused` can also come during a visit. Then a `player.leave` follows.

## About

`about.msg` lets the panel offer commands and settings it has never heard of. It has four lists:

- `commands`: `type`, `permission` (null when anyone may use it), `takes` (such as `player length? reason`, where `?` means
  optional), `title` (the button on a player's page, or null), `help`, `online` (whether the player has to be there), and `hint` (something to know while filling in the form, or null)
- `settings`: `name`, `value`, `help`, and `choices` when it can only have a few values, for `settings.set`. Some have a `title` to show instead of the name, a `group`
  (a heading, such as for the gamemode's own settings), or `longest` (how many characters they can hold, when that isn't 500). The settings of
  modules are called `<id>.<name>`
- `modules`: `id`, `name`, `version`, `author`, `state` (`on`, `failed` when it couldn't start, or `stopped` after too many mistakes) and `problem`
- `permissions`: `name`, `help` and `pages`, for editing ranks. `help` has one sentence for each command, on a line of its own, and `pages` has the titles of the
  menu's pages that it opens. The panel adds its own: `panel.access`, `panel.server`,
  `panel.console`, `panel.settings` and `panel.backups`

## Snapshot

`game` is the gamemode. `epoch` and `seq` belong to the newest event. `bansRev`, `gagsRev`, `mutesRev`, `jailsRev`, `ranksRev`, `historyRev`,
`reportsRev`, `settingsRev`, `sharedRev`, `computersRev`, `earnedRev` and `aboutRev` change whenever those lists do, so the panel only reads them again when needed. They only mean
something together with the `epoch`. A player's `flags` can hold `gagged`, `muted`, `jailed`, `frozen`,
`god`, `unseen` and `possible ban evader`.

If `at` stops moving while the server is running, the addon isn't working and **bans are not being enforced**. The same goes for a
snapshot with a `problem`, which says in words why the addon couldn't start. Only `addon` and `at` mean something then.

## Several servers

Servers can't reach each other. The panel compares their lists and sends each one what it misses, so nothing is lost when one of them was off.

An addon that can do this has `sharedRev` in its snapshot. It is the `rev` of the last `shared.staff`, or 0. Each entry in `bans.msg`,
`gags.msg` and `mutes.msg` then has three more fields, and the file has two more lists:

- `changed` goes up with every change of the entry. It is usually the time, but always higher than any number the list has seen, because clocks
  differ. Of two entries for the same person, the one with the higher number is newer.
- `from` is the name of the server it was last changed on. Without it, that was this server.
- `locked` means that this server may not change or lift it.
- `lifted` has the last 1000 that staff ended: `steamId`, `changed` and `by`. An entry that is gone without being in there was lost, such as with an old
  backup, and is sent again.
- `last` is the highest number that the list has seen. `number` in `shared.punishments` raises it.

A `changes` entry has the `steamId`, the new `entry`, or none to take the old one away with `by` and `from` for who did that and where, and `over`: the
`changed` that the panel saw, or 0 for none. If it is another one by now, someone on the server was quicker. Then the addon leaves it alone, and the
panel looks again. The answer says how many it took over. Send at most 100 at once.

### The same computers

Servers that share their bans can also have a second pair of computer IDs in common. An addon that can do this has `computersRev` in its snapshot, the
`rev` of the list it has, or 0. The panel sends `shared.computers`:

- `salt` is a random value of this panel. Players' games mix it into the ID made from their hardware, and keep the saved ID under it. A command
  without it ends all of this, and the addon forgets the list.
- `secret` proves that a saved ID is real. A server that only receives doesn't get it, and doesn't report any computers. In place of each `computer` it gets
  the first 32 characters of the SHA-256 of `print <ID>`, in lowercase hex. It does the same with the IDs of its own players and compares those.
- `add` and `remove` have the computers of banned players: `computer`, `steamId`, `name` and `last`. A long list comes in several messages. Each
  builds on the `rev` of the one before, its `base`. With 0, the list starts empty. If the addon has another `rev`, it refuses, and the panel
  starts over.

What happens with someone on such a computer is up to the server's setting `evaders`.

### Ranks by playtime

The panel knows how long everyone played, and sends each server who has which rank for it. An addon that can do this has `earnedRev` in its snapshot.
`rank.earned` works in steps like the list above, with `steamId` and `rank` in `add`. When `isLast` comes on a list that started with 0, everyone who wasn't
in it loses their rank. The addon ignores ranks that have permissions meant for staff, or that aren't weaker than all ranks with such permissions.

## Plugin link

The optional plugin passes these same files along, so nothing above changes. The files stay the record. The link only saves both sides the
waiting. The plugin opens a web socket to the panel's `/api/link` with the headers `Authorization: Bearer <key>`,
`X-Boxkeeper-Game: <maker>.<game>` and `X-Boxkeeper-Plugin: 2`, the version of this link. The address and key are in `link.json` in this folder,
which the panel makes.

Every message is one JSON text. Paths are relative to `data/<maker>/<game>/`. The panel asks, and the plugin answers with the same `id`:

| The panel sends | The plugin answers |
|---|---|
| `{"id":1,"do":"read","path":"boxkeeper/snapshot.msg"}` | `{"id":1,"data":"<base64>"}`, without `data` if there is no such file or it is over 16 MB |
| `{"id":2,"do":"list","path":"boxkeeper/events"}` | `{"id":2,"files":[{"name":"17984000001235f2c9a7b-000000.msg","folder":false,"size":310}]}` |
| `{"id":3,"do":"write","path":"boxkeeper/inbox/1-a.msg","data":"<base64>"}` | `{"id":3}` |
| `{"id":4,"do":"delete","path":"boxkeeper/inbox","names":["1-a.msg"]}` | `{"id":4}` |
| `{"id":5,"do":"hello"}`, every 10 seconds | `{"id":5}` |

If something goes wrong, the answer has an `error` in words. The panel never sends more than 1 MB at once, because the plugin
then closes the link.

**To the server:** after a write into `boxkeeper/inbox/`, the addon looks there in the next frame, not at its next regular look.

**To the panel:** while the link is open, the addon writes down what happened within 0.05 seconds, not at its next regular round. When it has written a
file, the plugin sends it without being asked:

`{"do":"push","path":"boxkeeper/snapshot.msg","data":"<base64>"}`

- This is done for `snapshot.msg`, `about.msg`, the files in `events/`, and in `state/` for `ranks`, `bans`, `gags`, `mutes`, `jails`, `history`,
  `reports` and `settings`. The panel ignores every other path.
- Above 4 MB there is no `data`. The panel then asks for the file if it needs it.
- While a file waits to be sent, a newer copy takes its place, at the end of the line. The snapshot is written last, so everything that it mentions
  has arrived when it does.
- The panel trusts these copies for as long as snapshots keep coming. After 10 seconds without one it reads the files again. The
  event numbers show what it missed.

**When the link ends**, the panel goes on with its normal connection to the server, if it has one. A command that may have been lost on the way is
written there again with the same ID, so it still runs once. The plugin calls again after 1, 2, 4 and up to 30 seconds. It also does that when the panel
was silent for 30 seconds.

A second link with the same key replaces the first. Version 1 of the plugin, which sends nothing by itself, still works, but not next to a newer one.

## Trust

Any program or addon that can write to this folder can send commands as anyone. That is the same level of trust as any
other addon installed on the server. They can also read the key in `link.json`. With it, someone could pretend to be this one
server to the panel, but not sign in or reach other servers. Backups leave the key out. If it leaked, remove the live
connection in the panel and add it again, which makes a new one.

## Samples

`samples/` holds files that both sides test against. `samples/index.json` says what each one should do.
