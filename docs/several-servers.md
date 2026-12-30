# Several servers

One panel can run as many servers as you like. On top of that, they can share staff, bans, gags and voice mutes. Nothing is shared until you
choose it.

- [What you see](#what-you-see)
- [Groups](#groups)
- [Shared staff](#shared-staff)
- [Shared bans, gags and voice mutes](#shared-bans-gags-and-voice-mutes)
- [Servers you don't fully trust](#servers-you-dont-fully-trust)
- [When something is off](#when-something-is-off)
- [Stopping](#stopping)

## What you see

- **All servers** is the first page when you can open more than one. It shows who is online, how many play, and where reports are waiting.
- **On your other servers**, on a player's page, shows what they did elsewhere: bans, gags, voice mutes, how many warnings, and the latest
  records. Staff only see servers that they can open, and notes only where they may read notes. This works without sharing anything.

## Groups

Everything about sharing is on the page **Sharing**, which only the owners of the panel see completely.

You can share with **all servers**, or make a **group** for servers that belong together, such as three Sandbox servers next to one for
something else. A server is in one group at most. What all servers share, a group can't switch off.

So these all work, also at the same time:

| You want | Do this |
|---|---|
| The same bans everywhere | Switch on **Bans** for All servers |
| The same bans on some servers | Make a group, put them in it, and switch on **Bans** there |
| Each server for itself | Leave the switches off |

Gags and voice mutes have switches of their own. When you save, the panel first shows what will change, such as "Server A gets 45 bans, gives 80
bans".

## Shared staff

First you need **shared ranks**. Choose **Copy from a server** to start with the ranks you already have, or make new ones. A shared rank is the
same wherever it counts. If a server has its own rank with the same ID, such as `admin`, the shared one replaces it there for as long as you share it.

Then add people under **Shared staff**: who, which rank, on all servers or in one group, and for how long.

**A server can still have its own staff.** `!rank` and a server's page **Staff and ranks** give a rank on that server only. If someone has
several ranks, the strongest one counts. So a global Moderator who is Admin on one server is Admin there and Moderator everywhere else.

- Shared ranks and staff can only be changed in the panel, never from the game. So nobody on one server can make themselves owner of the others.
- Someone whose shared rank has `boxkeeper.ranks` can give weaker shared ranks, where their own counts. They see the page as **Shared staff**.
- A shared rank with `panel.access` also opens those servers in the panel.
- [Ranks by playtime](commands.md#ranks-by-playtime) can add up the time on several servers. The rank then has to be a shared one.

## Shared bans, gags and voice mutes

A ban on one server then works on the others within seconds. If the player is there at that moment, they are kicked. Changing or lifting it counts
everywhere too, whichever server that is done on.

The page **Shared bans** has the whole list. Staff whose shared rank allows it can ban, change and unban there without choosing a server.

| When | What happens |
|---|---|
| Two servers already had different bans for someone | The one that ends later counts |
| Someone changes or lifts a shared ban | The newest change counts |
| Someone wants to shorten or lift a ban from another server | They need `boxkeeper.unban`, even if they gave it themselves |
| The player is staff on another server | The ban only works there if the rank of whoever gave it is stronger there too. So a moderator of one server can't ban another server's admin. Bans by a panel owner on the page Shared bans always work |
| A rank has a [longest ban](commands.md#settings) | On the page Shared bans, the shortest limit among those servers counts |

Good to know:

- Each server's own list says where a ban came from. It keeps who gave it, when, the reason and the number.
- Warnings, notes and jail stay on their own server. So does the whitelist.
- **A banned player who comes back with another account** is noticed on all of these servers, even if that computer was never there before. They
  [recognise the same computers](ban-evasion.md#how-a-banned-player-is-noticed). To turn that off, untick **Recognise computers on all of these
  servers** on the page Sharing. A server with `computerids` set to `off` doesn't take part.
- With [ban appeals](appeals.md), a shared ban has one appeal, and lifting it counts everywhere.
- Discord hears about a ban from the server where it was given. For bans on the page Shared bans, each webhook hears it once.

## Servers you don't fully trust

**Whoever controls a server can write anything into its lists.** At a game host, that is also the host. They could ban people on your other
servers, unban them, or claim that someone else did it.

For such a server, switch off **Count on the others**. It still gets shared bans, but can't change or lift them, and its own bans only count there.
It also notices the computers of banned players. For that it only gets a fingerprint of each ID, and the others don't believe what it says about
computers. So it can't use this list to make somebody else look guilty.
Shared ranks and staff are safe either way.

**Playtime counts as that server reports it.** If a [rank by playtime](commands.md#ranks-by-playtime) adds up all of your servers, someone there
could make up hours, and get that rank on the others. It is never a rank for staff. Let such a rank only count servers that you trust.

## When something is off

- **A server is off or can't be reached:** it gets the changes when it is back. The page Sharing says how many are waiting.
- **The panel is off:** the servers go on with what they have. What was given in the meantime is shared when the panel is back.
- **A server goes back to an old backup:** it gets the missing bans again.
- **The addon is too old:** the page says so. That server shares nothing until you [update the addon](install.md#updating).

## Stopping

Switch it off on the page Sharing. The servers keep the bans they got from others and can change them on their own, or you choose **Remove what
servers got from others**.

When you remove a server from the panel, it stops sharing too. It keeps the bans it has, and shared staff lose their rank there. If it is off, that
happens at its next start, if that is within a week. If the panel can't reach the server at that moment, it can't tell it, and shared staff keep
their rank. So don't remove a rented server while its connection is broken.
