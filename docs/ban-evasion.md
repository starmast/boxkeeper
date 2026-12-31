# Connections and ban evasion

s&box is free, so a banned player can come back with another Steam account. Boxkeeper can't stop that completely, and nothing can. It makes it
harder, and helps staff to notice.

## What you see

Open a player in the browser. Below their name:

- **Accounts:** what Steam says about their account, and other accounts that were used on the same computer, also on your other servers that
  recognise the same ones
- **Connections:** each visit, how long it was, how it ended, and from which computer. Attempts by banned players are there too

Players in the list can have a yellow label: **possible ban evader**, **new account**, **VAC ban** or **trade ban**. The same goes to the log, and to
Discord if you choose **Bans** or **Joining and leaving** there. In the game, `!alts player` shows other accounts, and staff get a message when
someone who may be banned comes in.

Moderators and higher can see this. For other ranks it is the permission `boxkeeper.alts`.

## How a banned player is noticed

**The same computer.** The server knows a computer by two IDs, and either is enough:

- **A hardware ID**, computed from the processor, memory, graphics card and disk size. It is the same for every account on that
  computer, and nothing on the computer has to be kept for it.
- **A saved ID**, which the server makes from the first Steam account it sees there, with a secret checksum. The player's game keeps it. The
  server notices when it was changed, and staff are told.

Staff are told when someone joins from a computer that a banned account used. Boxkeeper also remembers which accounts shared a computer before.

**On your other servers too.** Servers that [share their bans](several-servers.md#shared-bans-gags-and-voice-mutes) also recognise each other's
computers. For this they use a second pair of IDs, made with a random value that belongs to your panel. When someone is banned, the panel tells the
other servers which computers that account used. Each of them then does what its own setting `evaders` says.

**Family sharing.** The same happens when the game is borrowed from a banned account. This will be rare, because
[Steam doesn't share free games](https://help.steampowered.com/faqs/view/054C-3167-DD7F-49D4).

**New Steam accounts.** The panel looks at the public Steam profile of everyone who joins. It warns about accounts younger than 30 days and
ones with a VAC or trade ban. Under **Panel settings** you can choose another number of days or turn this off. A private profile hides its age.

## What to do about it

With the setting `evaders` you choose what happens: `tell` the staff (at first), `kick` them, or `off`.

Start with `tell`. Brothers and sisters often share a computer, and so do people in an internet café. If someone is wrongly suspected, add
them to the whitelist with `!allow player`. Boxkeeper then leaves them alone, also while the whitelist is off. It never suspects staff.

A player who is kicked or refused for this only sees that they can't join and can ask the staff. Neither the game nor the message tells them why,
and neither does the page for [ban appeals](appeals.md).

## The hardware ID needs one more file

Addon scripts can't read hardware, so this part is a small file of game code, `BoxkeeperHardware.cs`, in the gamemode's `Code` folder. The
server passes it on to players' games.

| Your server | What to do |
|---|---|
| The panel runs it, or reaches it through Pterodactyl | Nothing. The panel puts the file there with the addon |
| SFTP, FTP, or you put the addon there yourself | Copy the folder `optional/addons` from `boxkeeper-…-addon-sandbox.zip` over the server's `addons`, while the server is off |
| The addon comes from the Workshop, and you can't add files | It isn't possible. The saved ID still works |

If a game update ever breaks this file, the gamemode doesn't start. The panel notices that where it can see the console, takes the file out and
starts the server again. Anywhere else, delete the file yourself if the console names it in an error.

## What it can't do

- **It doesn't stop everyone.** Someone with a new account on another computer looks like a new player.
- **Two computers can look the same**, if they have exactly the same parts and disk size, as in some schools and cafés. So look before you ban.
- **A suspicion isn't proof.** A harmful server could put someone else's saved ID into the games of its players. Look at the name, the connections and how
  the person plays before you ban.
- **It doesn't see IP addresses.** Players connect through Steam, which hides their address from the server. So it can't notice a VPN either.
- **Without shared bans, the IDs belong to one gamemode on one server.** Nobody can tell from them that two servers saw the same computer. If your
  server changes to another gamemode, it starts over.
- **Between servers, it only knows computers it has seen since they share them.** Someone who was banned before that is recognised once they have tried
  to join one of these servers again.

## What is kept, and what to tell players

| What | Where | For how long |
|---|---|---|
| Visits: Steam ID, name, times, how it ended, computer IDs, who lent the game | The panel | 400 days |
| Which accounts used which computer | The server | 400 days after the last visit, or as long as the account is banned |
| How long someone played, for [ranks by playtime](commands.md#ranks-by-playtime) and staff | The panel | 400 days after the last visit |
| [Ban appeals](appeals.md) and their answers | The panel | 400 days |
| [Friends](sandbox.md#building-with-friends) in Sandbox: Steam ID and name | The server | Until they are removed |
| What Steam's public profile says: age, bans, whether it is private, whether it spent less than $5 | The panel | Looked up again when they join, after 7 days or more. 400 days at most |

- The panel [copies its data](install.md#moving-backing-up-and-removing) once a day and keeps seven copies, so something that was deleted can be in
  one of those for about a week more.
- What the computer's parts are never leaves the player's game, only the ID made from them. The same computer has another ID on every server. Only
  servers in one panel that share their bans also have one in common, and servers of other owners can't compare it with theirs.
- To have no common ID, turn off **Recognise computers on all of these servers** on the page Sharing. The servers then forget it.
- Players aren't told about this in the game.
- To look up an account, the panel sends its Steam ID to Steam, and nothing else.

**So tell them yourself.** Say in your rules that you keep a record of visits and recognise computers to keep banned players out. You don't have to say
how. In many countries, including the EU and the UK, an ID like this counts as personal data: you have to say that you keep it, and players can ask
what you have about them. If you don't want computer IDs, turn off `computerids`. The server then no longer asks for them or uses the ones it has.
