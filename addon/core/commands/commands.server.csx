/// <summary>
/// One thing people can ask Boxkeeper to do. Chat, the in-game menu and the panel all use the same list, so the rank rules
/// can't differ between them. Gamemode modules add their own.
/// </summary>
public sealed class BoxkeeperCommandInfo
{
	/// <summary>The name in files, such as "warning.remove".</summary>
	public string Type { get; set; }

	/// <summary>What people type after the "!". The first is the main one. Empty when it can't be typed.</summary>
	public List<string> Words { get; set; } = new();

	/// <summary>
	/// What follows it in chat, in order: player, players, length, length?, reason, rank, number, name, value, text or text?.
	/// "players" also accepts groups such as * and @moderator, and means yourself when it's left out.
	/// </summary>
	public string Takes { get; set; } = "";

	/// <summary>The permission it needs, or null when anyone may use it.</summary>
	public string Permission { get; set; }

	/// <summary>Whether it may be used on people of the same or a higher rank.</summary>
	public bool AnyRank { get; set; }

	/// <summary>Whether people may use it on themselves.</summary>
	public bool Yourself { get; set; }

	/// <summary>Whether only the panel itself may send it, to keep servers the same. Nobody sees it, not even an owner.</summary>
	public bool OnlyPanel { get; set; }

	/// <summary>Whether it needs the player to be on the server.</summary>
	public bool Online { get; set; }

	public string Help { get; set; }

	/// <summary>The button's text on a player's page in the menu, or null for no button.</summary>
	public string Title { get; set; }

	public string Icon { get; set; }

	/// <summary>Whether the button makes sense for this player now. Null means always.</summary>
	public Func<string, bool> Shown { get; set; }

	public Func<BoxkeeperActor, BoxkeeperArgs, BoxkeeperResult> Run { get; set; }

	/// <summary>The number of minutes that stands for "length?" being left out. 0 is for good.</summary>
	public long NoLength { get; set; }

	/// <summary>Something to know while filling in its form, or null.</summary>
	public string Hint { get; set; }

	/// <summary>The module it belongs to, or null.</summary>
	public BoxkeeperModule Module { get; set; }

	public bool HasTarget => Takes.StartsWith( "player" );

	/// <summary>How to type it, when <see cref="Takes"/> doesn't say enough, such as "!limit player thrusters 10".</summary>
	public string Example { get; set; }

	public string Usage()
	{
		if ( Example != null ) return Example;
		var usage = Words.Count == 0 ? Type : "!" + Words[0];
		foreach ( var part in Takes.Split( ' ' ) )
		{
			if ( part == "length" ) usage += " 2d";
			else if ( part == "length?" ) usage += " [2d]";
			else if ( part == "text?" ) usage += " [text]";
			else if ( part == "players" ) usage += " [player]";
			else if ( part != "" ) usage += " " + part;
		}
		return usage;
	}
}

/// <summary>Every command, and the one place that decides whether someone may use it.</summary>
public sealed class BoxkeeperCommands
{
	readonly BoxkeeperRanks _ranks;
	readonly List<BoxkeeperCommandInfo> _all = new();

	readonly Func<string, string> _knownName;

	/// <summary>Asks the modules why something may not be done.</summary>
	public Func<BoxkeeperActor, string, BoxkeeperArgs, string> Objection { get; set; } = ( by, type, args ) => null;

	public BoxkeeperCommands( BoxkeeperRanks ranks, Func<string, string> knownName )
	{
		_ranks = ranks;
		_knownName = knownName;
	}

	public void Add( BoxkeeperCommandInfo command )
	{
		_all.RemoveAll( c => c.Type == command.Type );
		_all.Add( command );
	}

	/// <summary>Gives a command a button on players' pages.</summary>
	public void ShowInMenu( string type, string title, string icon, Func<string, bool> shown )
	{
		var command = Find( type );
		command.Title = title;
		command.Icon = icon;
		command.Shown = shown;
	}

	public List<BoxkeeperCommandInfo> All() => _all;

	public BoxkeeperCommandInfo FindWord( string word ) => _all.FirstOrDefault( c => c.Words.Contains( word ) );

	public BoxkeeperCommandInfo Find( string type ) => _all.FirstOrDefault( c => c.Type == type );

	public bool MayUse( BoxkeeperActor actor, BoxkeeperCommandInfo command ) => (actor.Kind == "console" || !command.OnlyPanel) && May( actor, command.Permission );

	public bool May( BoxkeeperActor actor, string permission )
	{
		if ( actor.Kind == "key" ) return permission != null && actor.Key?.May != null && actor.Key.May.Contains( permission );
		if ( actor.Kind == "console" || permission == null ) return true;
		return actor.Kind == "user" && BoxkeeperText.IsSteamId( actor.SteamId ) && _ranks.Has( actor.SteamId, permission );
	}

	public List<BoxkeeperCommandInfo> For( BoxkeeperActor actor ) => _all.Where( c => !c.OnlyPanel && MayUse( actor, c ) ).ToList();

	/// <summary>Checks the request against the rules, then does it.</summary>
	public BoxkeeperResult Run( BoxkeeperCommand request )
	{
		var command = Find( request.Type );
		if ( command == null )
			return BoxkeeperResult.No( "This server doesn't have the command \"{0}\".", BoxkeeperText.Clean( request.Type, 40 ) );

		var args = request.Args ?? new BoxkeeperArgs();
		var refusal = Refusal( request.Actor, command, args.SteamId );
		if ( refusal != null ) return BoxkeeperResult.No( refusal );

		// A player's real name always wins over the one that came with the request. About someone who isn't here, only staff are believed, because
		// anyone else could report one player under the name of another.
		if ( command.HasTarget )
		{
			var player = BoxkeeperPlayers.Online( args.SteamId );
			if ( player == null && command.Online ) return BoxkeeperResult.No( "That player isn't on the server." );
			var isBelieved = request.Actor.Kind != "user" || May( request.Actor, "boxkeeper.staff" );
			args.Name = BoxkeeperText.Clean( player != null ? player.DisplayName : isBelieved ? args.Name : null, 64 );
			if ( args.Name == "" ) args.Name = _knownName( args.SteamId );
		}
		if ( request.Actor.Kind != "console" ) refusal = Objection( request.Actor, command.Type, args );
		if ( !string.IsNullOrEmpty( refusal ) ) return BoxkeeperResult.No( refusal );
		return command.Run( request.Actor, args );
	}

	/// <summary>Why this person may not do this, or null if they may.</summary>
	public string Refusal( BoxkeeperActor actor, BoxkeeperCommandInfo command, string targetId )
	{
		if ( command.HasTarget && !BoxkeeperText.IsSteamId( targetId ) ) return "That isn't a valid Steam ID.";
		if ( actor.Kind == "console" ) return null;
		if ( actor.Kind == "key" )
		{
			if ( !MayUse( actor, command ) ) return "This key doesn't allow that.";
			return command.HasTarget && !command.AnyRank && _ranks.Of( targetId ).Immunity >= actor.Key.Strength ? "Their rank is as strong as this key, or stronger." : null;
		}
		if ( actor.Kind != "user" || !BoxkeeperText.IsSteamId( actor.SteamId ) ) return "It isn't clear who asked for this.";
		if ( !MayUse( actor, command ) ) return "Your rank doesn't allow that.";
		if ( !command.HasTarget ) return null;

		if ( actor.SteamId == targetId ) return command.Yourself ? null : "You can't do that to yourself.";
		if ( !command.AnyRank && _ranks.Of( targetId ).Immunity >= _ranks.Of( actor.SteamId ).Immunity )
			return "Their rank is the same as yours or higher.";
		return null;
	}
}
