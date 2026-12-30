/// <summary>
/// What a module works with. Everything it adds goes through here, so that Boxkeeper can take it out again, and a mistake in it stops nothing else.
/// docs/modules.md promises that the public parts of this class keep working.
/// </summary>
public sealed class BoxkeeperModule
{
	/// <summary>The module whose script is starting. Keep it in a variable: afterwards this is null, or another one.</summary>
	public static BoxkeeperModule This() => BoxkeeperModules.Starting();

	/// <param name="id">The name of its folder.</param>
	/// <param name="prefix">Goes before the names of its commands, pages and events, so that they can't meet Boxkeeper's own.</param>
	public BoxkeeperModule( BoxkeeperServer server, string id, string prefix )
	{
		Server = server;
		Id = id;
		Name = id;
		Prefix = prefix;
	}

	public BoxkeeperServer Server { get; private set; }
	public string Id { get; private set; }
	public string Prefix { get; private set; }
	public string Name { get; set; }
	public string Version { get; set; } = "";
	public string Author { get; set; } = "";

	/// <summary>"on", "failed" when it couldn't start, or "stopped" when it made too many mistakes.</summary>
	public string State { get; set; } = "on";

	/// <summary>What went wrong last, or null.</summary>
	public string Problem { get; set; }

	public int Errors { get; set; }

	/// <summary>Its script, which has to be kept for as long as its functions are used.</summary>
	public Script Script { get; set; }

	public readonly List<Action<Connection>> Joined = new();
	public readonly List<Action<string, string>> Left = new();
	public readonly List<Action<Connection, string>> Said = new();
	public readonly List<Action> Seconds = new();
	public readonly List<Action<BoxkeeperEvent>> Heard = new();
	public readonly List<Func<Connection, string>> JoinRules = new();
	public readonly List<Func<Connection, string, string>> ChatRules = new();
	public readonly List<Func<BoxkeeperActor, string, BoxkeeperArgs, string>> CommandRules = new();
	public readonly List<BoxkeeperAboutPermission> Permissions = new();

	// Adding things

	/// <summary>Adds a command. People type "!" and the first of the <paramref name="words"/>, and the others mean the same.</summary>
	/// <param name="takes">What follows it, as in <see cref="BoxkeeperCommandInfo.Takes"/>, such as "player reason". Empty for nothing.</param>
	/// <param name="permission">What people need to use it, or null for everyone.</param>
	/// <returns>The command, for its other options.</returns>
	public BoxkeeperCommandInfo Command( string words, string takes, string permission, string help, Func<BoxkeeperActor, BoxkeeperArgs, BoxkeeperResult> run )
	{
		var all = words.ToLower().Split( ' ' ).Where( w => w != "" ).ToList();
		return Command( Prefix + all[0], words, takes, permission, help, run );
	}

	/// <summary>The same, with a name for files that differs from what people type.</summary>
	public BoxkeeperCommandInfo Command( string type, string words, string takes, string permission, string help, Func<BoxkeeperActor, BoxkeeperArgs, BoxkeeperResult> run )
	{
		var command = new BoxkeeperCommandInfo
		{
			Type = type, Words = words.ToLower().Split( ' ' ).Where( w => w != "" ).ToList(), Takes = takes ?? "", Permission = permission, Help = help, Module = this,
			Run = ( by, args ) => RunSafely( run, by, args )
		};
		var taken = command.Words.FirstOrDefault( w => Server.Commands.FindWord( w ) != null );
		if ( taken != null || Server.Commands.Find( type ) != null ) throw new Exception( "There already is a command called !" + (taken ?? type) + "." );
		Server.Commands.Add( command );
		return command;
	}

	BoxkeeperResult RunSafely( Func<BoxkeeperActor, BoxkeeperArgs, BoxkeeperResult> run, BoxkeeperActor by, BoxkeeperArgs args )
	{
		BoxkeeperResult result = null;
		Server.Modules.Call( this, () => result = run( by, args ) );
		return result ?? BoxkeeperResult.No( "That didn't work, because there is a mistake in the module \"{0}\".", Name );
	}

	/// <summary>Adds a page to the menu.</summary>
	/// <param name="parent">The id of the page whose buttons open this one, which then has no tab. Start the id with the parent's and a colon.</param>
	public void Page( string id, string title, string icon, string permission, Func<BoxkeeperActor, BoxkeeperTable> build, string parent = null )
	{
		var page = new BoxkeeperPage { Id = Prefix + id, Parent = parent == null ? null : Prefix + parent, Title = title, Icon = icon, Permission = permission, Module = this, Build = actor => BuildSafely( title, build, actor ) };
		if ( Server.Pages.Any( p => p.Id == page.Id ) ) throw new Exception( "There already is a page called " + page.Id + "." );

		// Before the last ones, which are the log, the settings and the commands.
		var place = Server.Pages.FindIndex( p => p.Id == "log" );
		Server.Pages.Insert( place < 0 ? Server.Pages.Count : place, page );
	}

	BoxkeeperTable BuildSafely( string title, Func<BoxkeeperActor, BoxkeeperTable> build, BoxkeeperActor actor )
	{
		BoxkeeperTable table = null;
		Server.Modules.Call( this, () => table = build( actor ) );
		return table ?? new BoxkeeperTable { Title = title, Note = BoxkeeperSay.It( "This page doesn't work, because there is a mistake in the module \"{0}\".", Name ) };
	}

	/// <summary>
	/// Adds something that ranks can be allowed to do, for <see cref="May"/>. The permissions of commands and pages are added by themselves.
	/// </summary>
	/// <param name="name">Such as "slots.use".</param>
	/// <param name="help">What it allows, as a sentence.</param>
	public void Permission( string name, string help ) => Permissions.Add( new BoxkeeperAboutPermission { Name = name, Help = help } );

	// Its settings, which the menu and the panel show by themselves. Their names begin with the module's.

	/// <param name="check">Returns what is wrong with a new value, or null. Leave it out if anything will do.</param>
	public void Setting( string name, string value, string help, Func<string, string> check = null ) =>
		Server.Settings.Add( new BoxkeeperOwnSetting { Name = Id + "." + name, Value = value, Help = help, Module = this, Check = check == null ? null : next => CheckSafely( check, next ) } );

	string CheckSafely( Func<string, string> check, string value )
	{
		var problem = BoxkeeperSay.It( "It couldn't be changed, because there is a mistake in the module \"{0}\".", Name );
		Server.Modules.Call( this, () => problem = check( value ) );
		return problem;
	}

	public void NumberSetting( string name, int value, int lowest, int highest, string help ) =>
		Server.Settings.Add( new BoxkeeperOwnSetting
		{
			Name = Id + "." + name, Value = value.ToString(), Help = help, Module = this,
			Check = next => int.TryParse( next, out var number ) && number >= lowest && number <= highest ? null : BoxkeeperSay.It( "Use a number from {0} to {1}.", lowest, highest )
		} );

	/// <param name="choices">Every value it can have, such as "on", "off".</param>
	public void ChoiceSetting( string name, string value, List<string> choices, string help ) =>
		Server.Settings.Add( new BoxkeeperOwnSetting
		{
			Name = Id + "." + name, Value = value, Help = help, Module = this, Choices = choices,
			Check = next => choices.Contains( next ) ? null : BoxkeeperSay.It( "Use one of these: {0}.", string.Join( ", ", choices ) )
		} );

	/// <summary>A number for each rank. The settings are called "limit.(name).(rank)", and are off until someone sets them.</summary>
	/// <param name="onlySet">Leave out the ranks that have none, when there would be too many.</param>
	public void RankLimit( string name, string help, bool onlySet = false ) => Server.Settings.Add( new BoxkeeperRankLimit { Name = name, Help = help, OnlySet = onlySet, Module = this } );

	public string Get( string setting ) => Server.Settings.Of( Id + "." + setting );
	public int GetNumber( string setting ) => int.TryParse( Get( setting ), out var number ) ? number : 0;
	public bool IsOn( string setting ) => Get( setting ) == "on";

	/// <summary>The limit for this player's rank, or -1 when there is none.</summary>
	public int LimitFor( string name, string steamId ) => Server.Settings.Limit( name + "." + Server.Ranks.Of( steamId ).Id );

	// Reacting

	public void OnJoin( Action<Connection> run ) => Joined.Add( run );

	/// <param name="run">Gets the player's Steam ID and name.</param>
	public void OnLeave( Action<string, string> run ) => Left.Add( run );

	/// <summary>After a chat message that everyone can see.</summary>
	public void OnChat( Action<Connection, string> run ) => Said.Add( run );

	public void EverySecond( Action run ) => Seconds.Add( run );

	/// <summary>Shortly after anything that Boxkeeper writes down, such as a ban. The module's own entries are left out.</summary>
	public void OnEvent( Action<BoxkeeperEvent> run ) => Heard.Add( run );

	// Refusing

	/// <summary>Has a say in who can join, after bans and the whitelist. It is asked when someone connects, before they have loaded anything.</summary>
	/// <param name="why">Returns what to tell them, or null to let them in. Keep it short, because the game cuts it off after about 125 letters.</param>
	public void RefuseJoin( Func<Connection, string> why ) => JoinRules.Add( why );

	/// <param name="why">Returns why nobody may see this message, or null to let it pass.</param>
	public void RefuseChat( Func<Connection, string, string> why ) => ChatRules.Add( why );

	/// <summary>Has a say in every command. The panel's recovery sign-in and Boxkeeper itself aren't asked about.</summary>
	/// <param name="why">Gets who asks, the command's name in files, such as "ban", and the rest. Returns why not, or null.</param>
	public void RefuseCommand( Func<BoxkeeperActor, string, BoxkeeperArgs, string> why ) => CommandRules.Add( why );

	// Doing things

	/// <summary>Does one of Boxkeeper's commands in the module's name, with every right.</summary>
	public BoxkeeperResult Do( string type, BoxkeeperArgs args ) =>
		Server.Commands.Run( new BoxkeeperCommand { Actor = Itself(), Type = type, Args = args } );

	public BoxkeeperActor Itself() => new BoxkeeperActor { Kind = "console", Name = Name };

	/// <summary>Whether a player may do something, such as "boxkeeper.staff".</summary>
	public bool May( Connection player, string permission ) => Server.Ranks.Has( player.SteamId.ToString(), permission );

	/// <summary>Why someone may not write this for others to read, or null. They may be gagged, or another module objects.</summary>
	public string WhyNotWrite( string steamId, string text ) => Server.WhyNotWrite( steamId, text );

	/// <summary>Writes something in the log, where the panel keeps it.</summary>
	/// <param name="what">A short name for this kind of entry, without spaces.</param>
	/// <param name="steamId">The player it is about, or null.</param>
	public void Log( string what, string steamId, string message ) => Log( what, null, steamId, message );

	/// <param name="by">Who did it, or null.</param>
	public void Log( string what, BoxkeeperActor by, string steamId, string message ) => Server.Bridge.Emit( new BoxkeeperEvent
	{
		Type = Prefix + what, Actor = by, SteamId = steamId, Name = steamId == null ? null : Server.NameOf( steamId ), Message = BoxkeeperText.Clean( BoxkeeperSay.It( message ), 400 )
	} );

	/// <summary>Keeps some text, such as JSON, for the next time the server starts.</summary>
	public void Save( string text ) => BoxkeeperStore.SaveState( "module-" + Id, JsonSerializer.Serialize( new BoxkeeperKept { Text = text }, BoxkeeperStore.Options ) );

	/// <summary>What was saved, or null.</summary>
	public string Load()
	{
		string text = null;
		BoxkeeperStore.LoadState( "module-" + Id, json => (text = JsonSerializer.Deserialize<BoxkeeperKept>( json, BoxkeeperStore.Options )?.Text) != null );
		return text;
	}
}

public sealed class BoxkeeperKept
{
	public string Text { get; set; }
}
