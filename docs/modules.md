# Modules

Modules are optional parts of Boxkeeper. Five come with it, and you can add your own or someone else's. Each gamemode on a server has its
own modules.

## The included modules

All are off at first. Turn them on in the browser under **Modules**. That works while the server runs. Their settings then appear under
**Settings**, and in the menu.

| Module | What it does | Settings |
|---|---|---|
| Welcome and tips | Greets people who join, and repeats messages. For repeating messages alone, the panel's [schedule](commands.md#only-in-the-browser) is enough | `welcome.text`, `welcome.tips`, `welcome.minutes` |
| Chat filter | Hides messages with blocked words, repeats, and messages that come too fast. It can also warn or gag. Staff are left alone | `filter.words`, `filter.action`, `filter.gag`, `filter.slow`, `filter.repeats` |
| AFK kick | Kicks people who do nothing for a while, but only when the server is nearly full. It warns them a minute earlier. Staff are left alone | `afk.minutes`, `afk.full` |
| Reserved places | Keeps the last places on a busy server free for staff, and for ranks with the permission `slots.use`. Others are told so when they try to join, and nobody who is there has to leave | `slots.places` |
| Votes | `!votekick player reason` for everyone, and `!vote question` for staff. People answer with `!yes` or `!no`. Nobody can start a vote about staff | `votes.players`, `votes.share`, `votes.seconds`, `votes.pause` |

**About reserved places:** once every place is taken, the game itself turns everyone away, staff too, before any addon hears of it. That is why
the places stay empty until staff take them. With 32 places and 2 of them reserved, the server list shows 30/32 when it is full for everyone else.

## Adding a module

**Only add modules from people you trust.** A module can do anything that Boxkeeper can: ban people, make someone an owner, and read private
messages. Nothing holds it back. That is why only the panel's owner can add one, while everyone with `panel.settings` can turn the
included ones on and off.

In the browser, choose **Modules**, then **Add a module**, and pick its `.zip` file. Adding a newer one with the same ID replaces the old one.

That is also possible [without the panel](install.md#without-the-panel).

If a module doesn't work, the Modules page says why, and so does the server's console. Everything else goes on. After five mistakes a
module is turned off until the server starts again, or until someone loads the modules again.

## Making a module

A module is a folder with two files. `module.json` describes it:

```json
{
	"id": "thanks",
	"name": "Thanks",
	"version": "1.0",
	"author": "Your name",
	"about": "Lets players thank each other.",
	"rules": 1
}
```

- `id` is also the folder's name. It has small letters, numbers and `-`, starts with a letter, and has at most 30 characters.
- `rules` is the version of this page that you wrote it for. It is `1` now, and goes up when modules can do more.

`module.csx` is a C# script that runs on the server when the module starts. This one is complete:

```csharp
// Lets players thank each other. The menu shows who was thanked the most.
var module = BoxkeeperModule.This();
module.NumberSetting( "wait", 10, 0, 1440, "How many minutes someone has to wait before they can thank again." );

var thanks = JsonSerializer.Deserialize<Dictionary<string, Thanked>>( module.Load() ?? "{}" );
var lastTime = new Dictionary<string, double>();

var command = module.Command( "thank", "player", null, "Thank a player for their help.", ( by, args ) =>
{
	if ( by.SteamId == null ) return BoxkeeperResult.No( "Only players can thank someone." );
	if ( lastTime.TryGetValue( by.SteamId, out var last ) && RealTime.NowDouble - last < module.GetNumber( "wait" ) * 60 )
		return BoxkeeperResult.No( "You thanked someone just now. Wait a little." );
	lastTime[by.SteamId] = RealTime.NowDouble;

	if ( !thanks.TryGetValue( args.SteamId, out var thanked ) ) thanks[args.SteamId] = thanked = new Thanked();
	thanked.Name = args.Name;
	thanked.Count++;
	module.Save( JsonSerializer.Serialize( thanks ) );

	module.Log( "thank", by, args.SteamId, by.Name + " thanked " + args.Name + "." );
	var player = BoxkeeperPlayers.Online( args.SteamId );
	if ( player != null ) BoxkeeperNotice.Tell( player, by.Name + " thanks you!" );
	return BoxkeeperResult.Done( "You thanked " + args.Name + "." );
} );
command.Online = true;
command.AnyRank = true;

module.Page( "top", "Thanks", "favorite", null, viewer =>
{
	var table = new BoxkeeperTable { Title = "Thanks", Note = "Type !thank and a name when someone helped you." };
	foreach ( var one in thanks.OrderByDescending( t => t.Value.Count ).Take( 20 ) )
		table.Rows.Add( new BoxkeeperRow { Title = one.Value.Name, Detail = one.Value.Count + " times", Avatar = one.Key } );
	return table;
} );

public sealed class Thanked
{
	public string Name { get; set; }
	public int Count { get; set; }
}
```

To share a module, put both files in a `.zip` file, by themselves or in one folder. A README, a license and a changelog can be in there too.
The panel refuses anything else, because a module can't use it.

The [included modules](../addon/modules) are longer examples, made with the same rules.

## What a module can use

Only what is on this page is meant to keep working in later versions. A module can reach the rest of Boxkeeper through `module.Server`,
but that can change at any time.

`BoxkeeperModule.This()` gives you your module, as long as the script is starting. Keep it in a variable, as in the example.

### Adding

| | |
|---|---|
| `Command( words, takes, permission, help, run )` | A command. `words` is what people can type, such as `"thank thanks"`. `permission` is `null` when everyone can use it. A new name, such as `"thanks.reset"`, becomes a permission that you can give to ranks |
| `Page( id, title, icon, permission, build, parent )` | A page in the menu. With a `parent`, which you can leave out, it gets no tab of its own, and `parent` is the page it belongs to. Call it something like `top:more`, and set a button's `Open` to `module.Prefix + "top:more"`. The icon is a name from [Material Icons](https://fonts.google.com/icons?icon.set=Material+Icons) |
| `Setting( name, value, help, check )` | A setting. `check` gets a new value and returns what is wrong with it, or `null`. You can leave it out |
| `NumberSetting( name, value, lowest, highest, help )` | A setting that is a whole number |
| `ChoiceSetting( name, value, choices, help )` | A setting with a few possible values |
| `RankLimit( name, help, onlySet )` | A number for each rank, as `limit.<name>.<rank>`. They are off at first. With `onlySet` as `true`, the settings only list the ones that someone set |

Settings also appear in the browser by themselves, and so do commands that need a permission. Menu pages, and commands that everyone can use, are
only in the game.

- **What a command takes** is any of `player`, `players`, `length`, `length?`, `reason`, `rank`, `number`, `name`, `value`, `text` and
  `text?`, with spaces between them. They end up in `args` as `SteamId`, `Name`, `Minutes`, `Reason`, `Rank`, `Number` and `Text`.
- **A command's options:** set `Online` when the player has to be on the server, `AnyRank` when it can be about people with the same or a higher
  rank, and `Yourself` when people can use it on themselves. With a `Title` it becomes a button on each player's page, with an `Icon`.
- **A command answers** with `BoxkeeperResult.Done( text )` or `BoxkeeperResult.No( text )`.
- **A page** is a `BoxkeeperTable` with a `Title`, a `Note`, `Rows` and `Buttons`. A `BoxkeeperRow` has a `Title`, a `Detail`, an `Avatar` (a Steam
  ID) and `Buttons`. A `BoxkeeperButton` has a `Text` and a `Request` with the `Type` of a command, and the `SteamId` and `Name` of a player.

`Permission( name, help )` adds something that ranks can be allowed to do, such as `"slots.use"`, for `May` below. The permissions of commands and
pages are added by themselves.

### Reading

| | |
|---|---|
| `Get( setting )`, `GetNumber( setting )`, `IsOn( setting )` | A setting of this module |
| `LimitFor( name, steamId )` | The limit for that player's rank, or `-1` |
| `May( player, permission )` | Whether a player's rank allows something, such as `"boxkeeper.staff"` for staff |
| `WhyNotWrite( steamId, text )` | Why this player can't write something for others now, or `null`. They may be gagged. Ask it before you show someone's text to others |

### Reacting and refusing

| | |
|---|---|
| `OnJoin( player => ... )` | Someone joined |
| `OnLeave( ( steamId, name ) => ... )` | Someone left |
| `OnChat( ( player, text ) => ... )` | Someone said something that everyone can see |
| `EverySecond( () => ... )` | Once a second |
| `OnEvent( e => ... )` | Shortly after anything that Boxkeeper writes in its log, such as a ban. `e` has a `Type`, `Actor`, `SteamId`, `Name` and `Message` |
| `RefuseJoin( player => ... )` | Return why this person can't join now, or `null`. It is asked before they have loaded anything, after bans and the whitelist. Keep it short, because Steam cuts it off after about 125 letters |
| `RefuseChat( ( player, text ) => ... )` | Return why nobody may see this message, or `null` |
| `RefuseCommand( ( by, type, args ) => ... )` | Return why this command may not be used now, or `null` |

### Doing

| | |
|---|---|
| `Do( type, args )` | One of Boxkeeper's commands, in the module's name and with every right, such as `module.Do( "kick", new BoxkeeperArgs { SteamId = id, Reason = "Away" } )`. The [list of commands](../protocol/README.md#commands) says what each one needs |
| `Log( what, by, steamId, message )` | An entry in the log. `by` and `steamId` can be `null` |
| `Save( text )`, `Load()` | Keeps some text for the next start, such as JSON. `Load` returns `null` the first time |
| `BoxkeeperNotice.Tell( player, text )` | A message to one player |
| `BoxkeeperNotice.Alert( player, text )` | The same, but also on the screen |
| `BoxkeeperNotice.Everyone( text )` | A message to everyone |
| `BoxkeeperPlayers.Online( steamId )` | The player with that ID, or `null` when they aren't here |

**Who did something:** the `by` of a command and the `Actor` of an event have a `Kind`, a `SteamId` and a `Name`. The `Kind` is `user` for a player or
staff, `console` for the panel, a module or the server itself, and `key` for a [program with a key](api.md). Only `user` has a `SteamId`.

## What to know about scripts

- A module's own classes and names can't clash with those of other modules.
- s&box limits what scripts can do. There is no access to the internet or to other files, no `await` inside `try`, and no
  `var (a, b) = ...`. Properties need a `set`. The server's console shows what it doesn't accept.
- A script that never ends its loop is stopped by s&box after a million rounds, and Boxkeeper then turns that module off. Do long work in pieces, with
  `EverySecond`.
- A module runs on the server. What players see are its messages, menu pages and settings.
- Loading the modules again starts each script from the top, so keep what matters with `Save`.
