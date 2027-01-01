# Other gamemodes

The core of the addon only uses what every gamemode gets from the engine, so it isn't tied to Sandbox. What differs:

- **Chat:** many gamemodes have no text chat. Type commands in the box at the bottom of the menu.
- **Moving, freezing, jailing and watching players** needs the engine's `PlayerController`. Without it, those commands say so.
  Whoever watches is hidden from the others.
- **Voice mute** works on `Voice` components. Addons can't mute s&box's built-in voice chat. Boxkeeper warns when a player may be using
  that.
- **Props, noclip, weapons and health**, and everything in [protecting a Sandbox server](sandbox.md), are only for Sandbox.
- **Logs:** chat is written down where the gamemode has chat, and kills where it uses the engine's own damage events. Building is only for
  Sandbox.
- **For makers of gamemodes and addons:** what your code says with `Chat.Say` on the server counts as the server speaking, and that
  [may run every command](commands.md#in-the-servers-console). So never let a player's own text come first in it. `Chat.AddText` is safe.

## Getting the addon there

The panel can only install the addon where the gamemode's files are on the server. That is always so for Sandbox. Servers download other
gamemodes when they start, so there the addon has to come from the Workshop.

A Workshop addon belongs to exactly one gamemode, so each gamemode needs an item of its own. To make one, you need this project's files
and a Steam account that owns s&box:

1. Make a new folder, and copy `addon/boxkeeper.sbproj` into it. In the copy, change `facepunch.sandbox` to your gamemode, such as
   `maker.game`.
2. Copy everything from `addon/core/` into `Assets/boxkeeper/` in the new folder.
3. Open the copied `.sbproj` file with the s&box editor. Open the project menu in the title bar, and choose **Publish..**.
4. Choose **Create new item**, enter a title, and press **Create item**. New items start as Unlisted.
5. Add the item's number to the server under **Workshop** in the panel, and restart the server.

If you make a gamemode and run it from its own `.sbproj` file inside the server's folder, the panel can install the addon in it.

To recognise players' hardware as well, a gamemode has to include `addon/plugin/BoxkeeperHardware.cs` in its `Code` folder. See
[ban evasion](ban-evasion.md#the-hardware-id-needs-one-more-file).

The [live connection](install.md#the-live-connection) doesn't belong to a gamemode, so the panel can add it to servers that download theirs too.

## Making it do more

Write a [module](modules.md). It can add commands, menu pages, settings and limits, and react to what happens, without changing Boxkeeper.

`addon/games/sandbox/`, the part for Sandbox, is made with the same rules. It is built in because it needs Sandbox's own classes. If you make
a Workshop item for your gamemode, you can build something in the same way: copy its files into `Assets/boxkeeper/` as well.
