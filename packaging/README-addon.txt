Boxkeeper's addon for Sandbox, for servers where the panel can't put it itself

Unpack this zip into the server's folder, so that "addons" goes into the "addons" that is there, and restart the server. In the game, press F8
or type !help in chat. To become the owner, see "Without the panel" in the installation guide.

Nothing in the folder "optional" does anything until you move it:

- modules: welcome messages, a chat filter, an AFK kick, votes and reserved places. Put the ones that you want in
  data/facepunch/sandbox/boxkeeper/modules
- addons/sandbox/Code/BoxkeeperHardware.cs: recognises players' computers by their hardware. Put it in the same folders on the server. If a game
  update breaks it, Sandbox doesn't start until you delete it
- mounts/boxkeeper: the plugin for the live connection. It needs the panel, which gives it out with a key. Don't copy it from here

Guides: see the docs folder of the project, where you got this zip.
