# Ban appeals

Banned players can ask on a page of your panel to have their ban looked at again. Staff answer there. It is off at first.

## Turning it on

**Players have to be able to reach your panel.** So give it [a name of its own with HTTPS](install.md#https) first. If only your own computer can
open the panel, the setting [`appeal`](commands.md#settings) can point to something else instead, such as your Discord.

1. Under **Panel settings**, **Ban appeals**, tick **Let banned players appeal** and save.
2. Choose **Tell banned players**. That puts the page's address into the setting `appeal` on all your servers. Whoever is banned then
   sees it when they try to join. It has room for 40 characters, so a short name for the panel helps.

There you also choose after how many days someone can ask again about the same ban. It is 30 at first.

## What players do

They open `/appeal` on your panel, such as `panel.example.com/appeal`, and sign in with the Steam account that is banned. There they see:

- Their own bans that still count: the server, number, since when, until when, and the reason just as staff wrote it
- What they wrote, and the answer

They can write one text for each ban, up to 1,000 characters, and then have to wait for the answer. After a no they can write again when the
days are over. The page comes in five [languages](languages.md).

**They never see** who banned them, who answered, staff notes, or that someone suspected them of getting around a ban. They also can't find out
anything about other players: the page only knows the account that signed in.

## What staff do

Appeals are on the page **Ban appeals**, with a number next to it when some are waiting. Each one shows the ban, who gave it, and how often that
player was warned, kicked or banned. You can:

| | |
|---|---|
| **Lift it** | The ban ends |
| **Shorten it** | The ban ends after the time you choose, counted from now |
| **Leave it** | The ban stays |

You can add an answer, which the player sees. It never says who wrote it, unless you do.

- This takes the permission `boxkeeper.unban`, which Admins have at first. Shortening also takes `boxkeeper.ban`.
- It says so when someone answers an appeal against a ban that they gave themselves. It is fairer to let somebody else do that.
- Staff who are banned themselves don't see their own appeal there.
- A ban that [several servers share](several-servers.md#shared-bans-gags-and-voice-mutes) has one appeal, and lifting it counts on all of them.
- When a ban ends in some other way first, its appeal closes by itself.
- **Discord** can hear about new appeals and answers: tick **Ban appeals** for a channel. The text of the appeal is in the message, so choose a channel
  that only staff read.

## Good to know

- Anyone with a Steam account can sign in on that page. Without a ban, they only read that they have none.
- One address can load the page or write at most 30 times a minute.
- What someone wrote, and the answer, is deleted after 400 days. Both belong to what you keep about players, so
  [mention it in your rules](ban-evasion.md#what-is-kept-and-what-to-tell-players).
