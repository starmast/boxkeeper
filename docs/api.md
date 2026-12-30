# An API for your own tools

A program of yours can use the panel, such as a Discord bot, a shop that gives messages in the game, or a page that shows who is playing.
It needs a key, and knows only what this page describes.

- [Making a key](#making-a-key)
- [The first request](#the-first-request)
- [Reading](#reading)
- [What happens on a server](#what-happens-on-a-server)
- [Doing something](#doing-something)
- [When it doesn't work](#when-it-doesnt-work)
- [Limits](#limits)
- [Keeping keys safe](#keeping-keys-safe)
- [What a key can never do](#what-a-key-can-never-do)

**What is on this page stays.** Later versions may add addresses, fields and kinds of events, so let your program skip what it doesn't know. If
something ever has to change, it gets new addresses that start with `/api/v2`. The panel's own pages use other addresses. Those can change with
every version, and don't accept keys.

## Making a key

Only owners of the panel can do that: **Panel settings**, **Keys for your own tools**, **Make a key**. You choose:

- **Its name.** Players and the log see it as the one who did something.
- **Where it works:** some servers or all of them.
- **What it may read and do.** Tick only what your program needs.
- **Its strength**, compared with ranks. It can only act on people whose rank is weaker. With 50, it can ban players, but no moderator or admin.
- **Its longest ban**, and how long the key itself works.

The panel shows the key once. If you lose it, make a new one and remove the old one.

## The first request

Send the key in the header `Authorization`. Everything is JSON:

```
curl -H "Authorization: Bearer bk_your-key" https://panel.example.com/api/v1/servers
```

```json
{
  "servers": [
    { "id": "s001", "name": "Sandbox EU", "isOnline": true, "game": "facepunch.sandbox", "map": "facepunch.flatgrass", "players": 12, "maxPlayers": 32 }
  ]
}
```

- **Steam IDs are strings.** Many languages can't hold them as numbers without changing them.
- **Times** are whole seconds since 1970, UTC.
- **`null`** means that there is nothing, such as an `until` of `null` for a ban without an end.
- **The address** is the one you use yourself. On the computer with the panel, that can be `http://127.0.0.1:40125`.
- Sentences for people come in English. Send `Accept-Language: de` for another [language](languages.md).

## Reading

Addresses start with `/api/v1`. `{server}` is the `id` from `/servers`.

| `GET` | What it shows | Tick |
|---|---|---|
| `/servers` | All servers that the key works on | Nothing |
| `/servers/{server}` | One of them | Nothing |
| `/servers/{server}/players` | Who is playing: `players` with `steamId`, `name`, `rank`, `joinedAt`, `isGagged` and `isMuted` | See who is playing |
| `/servers/{server}/players/{steamId}` | One player, also when they aren't there: `rank`, `firstSeen`, `lastSeen`, `seconds` played, `visits`, their `ban`, `gag` and `mute`, and `records` | Read bans, gags, voice mutes and the records of players |
| `/servers/{server}/bans`, `/gags`, `/mutes` | `entries` that count now, the newest first | The same |
| `/servers/{server}/events` | [What happened](#what-happens-on-a-server) | Read what happens, or Read chat, kills and building |

A ban, gag or mute looks like this:

```json
{ "steamId": "76561197960265730", "name": "Sam", "reason": "Spamming props", "by": { "kind": "staff", "steamId": "76561197960265729", "name": "Alex" }, "at": 1798400000, "until": 1798572800, "number": 12 }
```

`by.kind` is `staff`, `key` for a program, or `panel` for the panel or the server itself. A `rank` has an `id`, a `name` and a `strength`.

Staff who have vanished are left out, also from the number of players, because your program may show this to everyone.

## What happens on a server

`GET /servers/{server}/events` gives the newest 100 events. To follow what comes after, ask again with the number from `next`:

```
GET /api/v1/servers/s001/events?after=5120&count=100
```

```json
{
  "events": [
    { "number": 5121, "at": 1798400000, "type": "player.join", "player": { "steamId": "76561197960265730", "name": "Sam" }, "by": null, "reason": null, "until": null, "text": "Sam joined." }
  ],
  "next": 5121,
  "hasMore": false
}
```

- Keep `next`, also when `events` is empty, and use it for `after` the next time. So you miss nothing, even if your program was off.
- With `hasMore`, ask again right away. Otherwise wait some seconds.
- After `shared.bans`, read `/bans` to see what counts now. One such event can stand for many bans. The same goes for gags and mutes.
- `count` is 100 at first and 500 at most. Numbers go up, but they skip some.
- Use `type` in your program and `text` for people. The `text` is in the language of the server, and its words can change.

| Tick | Types |
|---|---|
| Read what happens | `player.join`, `player.leave`, `join.refused`, `ban`, `ban.edit`, `unban`, `ban.expired`, `ban.refused`, `kick`, `warn`, `gag`, `ungag`, `gag.expired`, `mute`, `unmute`, `mute.expired`, `jail`, `unjail`, `jail.expired`, `whitelist.refused`, `rank.set`, `rank.expired`, `rank.earned`, `announce`, `addon.start` (the server started), `game.ban`, `game.unban`, `game.kick` for the gamemode's own admin menu, and `shared.bans`, `shared.gags`, `shared.mutes` when something changed on another server or for several at once |
| Read chat, kills and building | `log.chat`, `log.kill`, `log.spawn`, `log.tool` |

This Python program writes down every ban as it happens. It needs nothing but Python:

```python
import json, time, urllib.request

PANEL, SERVER, KEY = "https://panel.example.com", "s001", "bk_your-key"

def read(address):
    request = urllib.request.Request(PANEL + "/api/v1" + address, headers={"Authorization": "Bearer " + KEY})
    with urllib.request.urlopen(request, timeout=20) as answer:
        return json.load(answer)

after = read(f"/servers/{SERVER}/events")["next"]
while True:
    news = read(f"/servers/{SERVER}/events?after={after}")
    for event in news["events"]:
        if event["type"] == "ban":
            print(event["player"]["name"], "was banned:", event["reason"])
    after = news["next"]
    if not news["hasMore"]:
        time.sleep(5)
```

## Doing something

Send JSON with `POST`, and the header `Content-Type: application/json`:

```
curl -X POST -H "Authorization: Bearer bk_your-key" -H "Content-Type: application/json" \
  -d '{ "steamId": "76561197960265730", "minutes": 1440, "reason": "Spamming props" }' \
  https://panel.example.com/api/v1/servers/s001/ban
```

| `POST /servers/{server}/…` | What to send | Tick |
|---|---|---|
| `kick` | `steamId`, `reason` | Kick |
| `ban` | `steamId`, `minutes`, `reason`, `name` | Ban |
| `unban` | `steamId` | Unban |
| `warn` | `steamId`, `reason`, `name` | Warn |
| `gag`, `mute` | `steamId`, `minutes`, `reason`, `name` | Gag and ungag, Mute and unmute |
| `ungag`, `unmute` | `steamId` | The same |
| `announce` | `text`, for everyone | Show messages to one or all players |
| `message` | `steamId`, `text`, for someone who is there | The same |

- **`minutes`** counts from now. `0` is for good. It has to be there, so that a mistake doesn't ban anyone for good.
- **`name`** is for someone the server has never seen. You can leave it out, and `reason` too.
- **The same rules count as for staff.** Shortening a ban that someone else gave needs **Unban** too, and a warning can
  [lead to a kick or ban](commands.md#settings).
- A ban also counts on the servers that [share it](several-servers.md#shared-bans-gags-and-voice-mutes), even if the key isn't for them. There it
  leaves alone everyone who has a rank.

The answer has a `status` and a `message` for people:

| | |
|---|---|
| `200`, `"status": "done"` | It is done |
| `202`, `"status": "waiting"` | The server hasn't answered yet. If it does within a minute, it is still done. Look before you send it again |

## When it doesn't work

The answer then has an `error` for your program, which stays the same, and a `message` for people:

```json
{ "error": "refused", "message": "Their rank is as strong as this key, or stronger." }
```

| | `error` | What it means |
|---|---|---|
| 400, 413 | `bad-request` | Something is missing or has the wrong form. The `message` says what |
| 401 | `wrong-key` | The key is missing, was removed, or has ended |
| 403 | `not-allowed` | The key may not do this |
| 404 | `no-server`, `not-found` | The key doesn't work on such a server, or there is no such address |
| 409 | `refused` | The server said no, such as because the player's rank is too strong |
| 409 | `old-addon` | The addon on that server needs an [update](install.md#updating) |
| 429 | `too-many` | Too many requests. The header `Retry-After` says how many seconds to wait |
| 503 | `offline` | The server is off. Nothing is done later by itself, so try again |

## Limits

- 120 requests a minute for each key. That is enough to look every 5 seconds on up to 10 servers.
- 10 requests a minute from one address with a wrong key or none.

## Keeping keys safe

**Whoever has the key can do what it allows.** So:

- Never put it in a web page, a game addon or code that others can read. A web page should ask a small program on your side, and that one asks the panel.
- **Use [HTTPS](install.md#https)** when the program runs on another computer. Without it, others can read the key on the way.
- Make one key for each program. Then you can remove one without breaking the others.
- Remove a key as soon as it may have leaked. It stops working at once. The log shows what it did.

A key that reads records or events also sees which staff member gave a ban. Think about that before you show it to players. Chat, bans and
visits are [data about people](ban-evasion.md#what-is-kept-and-what-to-tell-players): what your program keeps is yours to look after.

## What a key can never do

Use the console, change settings, ranks, modules or files, start or stop a server, or make other keys. It also can't read private messages,
staff notes, reports, staff chat, computer IDs, or who may be getting around a ban.
