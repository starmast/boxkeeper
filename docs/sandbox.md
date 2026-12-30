# Protecting a Sandbox server

These parts only exist in the Sandbox gamemode. You can change all of them in the menu (F8), in the browser under **Settings**, or with `!set`.

- [What is on from the start](#what-is-on-from-the-start)
- [Prop protection](#prop-protection)
- [Building with friends](#building-with-friends)
- [Things of players who left](#things-of-players-who-left)
- [Blocking tools, weapons, entities and models](#blocking-tools-weapons-entities-and-models)
- [Limits](#limits)
- [When the server can't keep up](#when-the-server-cant-keep-up)
- [Sandbox's own settings](#sandboxs-own-settings)

## What is on from the start

**An update to a version with this guide switches these on too**, also on a server that has been running for a while. Tell your players, and
turn off what you don't want:

| What | To turn it off |
|---|---|
| Players can't touch each other's things | `!set sandbox.protection off` |
| Things are removed 10 minutes after their owner left | `!set sandbox.leftovers off` |
| At most 20 new things in 10 seconds | `!set sandbox.spawnspeed off` |
| When the server can't keep up, the things of whoever has the most moving parts are frozen | `!set sandbox.lag off` |

Nothing is blocked at first, and ranks have no limits of their own.

## Prop protection

Players can't grab, carry, drive or use tools on what someone else spawned. It switches on Sandbox's own prop protection, which covers tools,
and adds the physgun, carrying and driving. Sitting in someone else's chair or car is fine.

Staff who can remove props (`boxkeeper.props`, Moderators and higher at first) can grab, carry and drive everything. `!owner` shows who
spawned the thing you are looking at.

What it can't do:

- **Friends can't use tools on each other's things.** They can only [move them](#building-with-friends). Sandbox lets nobody but the owner and
  admins use tools on something. To allow it, turn protection off.
- **Staff can't use tools on other people's things**, unless they are admins in Sandbox itself. They can use the physgun and `!cleanup`.
- **When someone leaves, everyone can use tools on their things**, until those are removed. That is how Sandbox works.
- **Driving can't be refused beforehand.** It ends after less than a second, and the thing stays where it is.
- A player's own game may still show the physgun's beam on someone else's prop. Nothing moves.

## Building with friends

Players can choose who may move their things. That person can then grab, carry and drive them.

| Command | What it does |
|---|---|
| `!friend player` | Lets them move your things |
| `!unfriend player` | Stops that again |
| `!friends` | Shows who may |

The menu has a page **Friends** for this, which every player can open.

- **It goes one way.** If Alex adds Sam, Sam can move Alex's things. Alex can only move Sam's when Sam adds Alex too.
- The server remembers it for the next visit. Everyone can have up to 50 friends.
- These friends have nothing to do with the ones on Steam.
- `!set sandbox.friends off` turns this off. Nobody loses their list.

## Things of players who left

They are removed after 10 minutes, or as many as `sandbox.leftovers` says. A player who is back in time keeps them. `!cleanup` with their name
or Steam ID removes them right away.

## Blocking tools, weapons, entities and models

`!block thing rank?` lets only that rank and higher ones use something. Without a rank, only Owners can. For example:

| | |
|---|---|
| `!block dynamite moderator` | An entity |
| `!block rpg admin` | A weapon. Whoever has one loses it |
| `!block remover moderator` | A tool |
| `!block cloud moderator` | Every model from sbox.game |
| `!block models/citizen_props/crate01.vmdl` | One model |
| `!block` | The model you are looking at |

`!unblock thing` lets everyone use it again. The menu's page **Blocked** lists all tools, weapons and entities by name.

A saved build with something blocked inside can't be spawned. What was refused is in the log under **Building**, if you
[write that down](commands.md#what-is-written-down).

The whole list is one setting, `sandbox.blocked`, such as `dynamite moderator, cloud admin`. You can copy it to another server.

## Limits

- **For a rank:** `!limit player thrusters 10` sets how many a rank may have at once. `0` means none, and `off` means no limit. The kinds are
  `props` (everything together), `explosives`, `ragdolls`, `constraints`, `balloons`, `thrusters`, `emitters`, `hoverballs`, `wheels`, `cameras`,
  `dynamite`, `lights`, `npcs`, `vehicles`, `builder` and `entities`. The menu's page **Limits** shows them all.
- **Constraints** are counted by Sandbox, which counts more than you'd expect: a single thruster also counts as 9 of them. So don't set that limit
  too low.
- **For everyone:** Sandbox has the same limits, which count for everyone and stay the most anyone can have. To give one rank more, raise
  Sandbox's limit and set a lower one for the other ranks.
- **How fast:** `sandbox.spawnspeed` is how many new things someone can make in 10 seconds. A saved build counts as one, and tools that make nothing
  don't count. Staff who can remove props have no such limit.

## When the server can't keep up

If the server does less than half of its usual work for about 5 seconds, Boxkeeper freezes the things of whoever has the most moving parts, and
tells them and the staff. If it is still slow after that, the next person follows. They can unfreeze their things again.

People with fewer than 30 moving parts are left alone. If nobody has more, something else is the cause, and only the staff hear about it. The
first minute after a start or a map change doesn't count.

With `!set sandbox.lag tell`, it only tells the staff who it is.

## Sandbox's own settings

PvP, god mode, driving, gravity, fall damage, limits and the rest are on the menu's page **Game settings**, and in the browser under **Rules of
the gamemode**.

Sandbox forgets such changes when the server stops. Boxkeeper remembers them and sets them again, also the ones that someone made in Sandbox's own
menu. It leaves alone what nobody changed.
