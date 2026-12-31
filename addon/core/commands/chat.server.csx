/// <summary>Turns a typed line such as "!ban Sam 2d spamming" into commands. The menu's command box uses it too.</summary>
public sealed class BoxkeeperChat
{
	readonly BoxkeeperServer _server;

	public BoxkeeperChat( BoxkeeperServer server ) { _server = server; }

	/// <summary>
	/// Runs a line that the server itself said, as "say !ban Sam 2d spamming" in its console does. It may do anything. A gamemode's code can speak as the
	/// server too, which looks just the same. "Sam won the round" then starts with a name that a player chose, so a command that someone here has as the
	/// start of their name isn't run.
	/// </summary>
	public BoxkeeperResult RunAsServer( string line )
	{
		var words = Split( line );
		if ( words.Count == 0 || !words[0].StartsWith( "!" ) || _server.Commands.FindWord( words[0].Substring( 1 ).ToLower() ) == null ) return null;

		var start = Plain( words[0] );
		var names = Connection.All.Select( c => c.DisplayName ).Concat( _server.Visits.Gone.Select( g => g.Name ) );
		if ( names.Any( n => Plain( n ).StartsWith( start ) ) )
			return BoxkeeperResult.No( "The name of someone here, or who just left, starts with {0}. So this could be a message about them, and it wasn't run. Use the menu or the panel for this.", words[0].ToLower() );
		return Run( BoxkeeperActor.Server(), line );
	}

	/// <summary>Only what a command can have in it. The game takes invisible characters out of messages, but maybe not out of names.</summary>
	static string Plain( string text ) => new string( (text ?? "").ToLower().Where( c => c == '!' || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ).ToArray() );

	/// <summary>Runs a line if it is one of our commands. Returns the reply, or null when it's just chat.</summary>
	public BoxkeeperResult Run( BoxkeeperActor actor, string line )
	{
		var words = Split( line );
		if ( words.Count == 0 || !words[0].StartsWith( "!" ) ) return null;

		var command = _server.Commands.FindWord( words[0].Substring( 1 ).ToLower() );
		if ( command == null ) return null;
		if ( !_server.Commands.MayUse( actor, command ) ) return BoxkeeperResult.No( "Your rank doesn't allow that." );

		var args = new BoxkeeperArgs { Minutes = command.NoLength };
		var targets = new List<string>();
		var next = 1;
		foreach ( var part in command.Takes.Split( ' ' ) )
		{
			if ( part == "" ) continue;
			string word = next < words.Count ? words[next] : null;

			if ( part == "player" || part == "players" )
			{
				if ( word == null && part == "players" && command.Yourself ) word = "@me";
				if ( word == null ) return BoxkeeperResult.No( "Use: {0}", command.Usage() );
				bool many = part == "players";
				targets = Targets( actor, word, many, out var problem );
				if ( problem != null ) return BoxkeeperResult.No( problem );
				next++;
			}
			else if ( part == "length" || part == "length?" )
			{
				var minutes = BoxkeeperText.ParseMinutes( word );
				if ( minutes < 0 && part == "length" ) return BoxkeeperResult.No( "Use: {0} (30m, 2h, 1d, 2w or perm)", command.Usage() );
				if ( minutes < 0 ) continue;
				args.Minutes = minutes;
				next++;
			}
			else if ( part == "number" )
			{
				string digits = word == null ? "" : word.Replace( "#", "" );
				if ( !long.TryParse( digits, out var number ) ) return BoxkeeperResult.No( "Use: {0}", command.Usage() );
				args.Number = number;
				next++;
			}
			else if ( part == "rank" || part == "name" )
			{
				if ( word == null ) return BoxkeeperResult.No( "Use: {0}", command.Usage() );
				if ( part == "rank" ) args.Rank = word.ToLower(); else args.Name = word;
				next++;
			}
			else
			{
				// Reason, text and value take the rest of the line.
				var rest = string.Join( " ", words.Skip( next ) );
				if ( rest == "" && (part == "text" || part == "value") ) return BoxkeeperResult.No( "Use: {0}", command.Usage() );
				if ( part == "reason" ) args.Reason = rest; else args.Text = rest;
				next = words.Count;
			}
		}

		if ( !command.HasTarget ) return _server.Commands.Run( new BoxkeeperCommand { Actor = actor, Type = command.Type, Args = args } );
		return RunForEach( actor, command, args, targets );
	}

	BoxkeeperResult RunForEach( BoxkeeperActor actor, BoxkeeperCommandInfo command, BoxkeeperArgs args, List<string> targets )
	{
		var done = 0;
		BoxkeeperResult last = null;
		string refused = null;
		foreach ( var id in targets )
		{
			// Each player gets a fresh copy, because running a command fills in their name.
			var own = new BoxkeeperArgs { SteamId = id, Reason = args.Reason, Minutes = args.Minutes, Rank = args.Rank, Number = args.Number, Text = args.Text };
			last = _server.Commands.Run( new BoxkeeperCommand { Actor = actor, Type = command.Type, Args = own } );
			if ( last.Ok ) done++;
			else refused = refused ?? last.Message;
		}
		if ( targets.Count == 1 ) return last;
		var summary = BoxkeeperSay.It( "Done for {0} of {1} players.", done, targets.Count );
		if ( refused != null ) summary = BoxkeeperSay.Both( summary, BoxkeeperSay.It( "First problem: {0}", refused ) );
		return done > 0 ? BoxkeeperResult.Done( summary ) : BoxkeeperResult.No( summary );
	}

	/// <summary>
	/// Finds players from a word: @me, a Steam ID, or a full or partial name. With <paramref name="many"/> it also accepts
	/// * for everyone else and @rank for everyone with that rank.
	/// </summary>
	List<string> Targets( BoxkeeperActor actor, string word, bool many, out string problem )
	{
		problem = null;
		var everyone = Connection.All.ToList();
		if ( word == "@me" )
		{
			if ( actor.SteamId != null ) return new List<string> { actor.SteamId };
			problem = "You aren't a player.";
			return null;
		}
		if ( BoxkeeperText.IsSteamId( word ) ) return new List<string> { word };

		if ( word == "*" || (word.StartsWith( "@" ) && _server.Ranks.Find( word.Substring( 1 ).ToLower() ) != null) )
		{
			if ( !many )
			{
				problem = "Pick one player for this command.";
				return null;
			}
			var rank = word.Substring( 1 ).ToLower();
			var group = everyone.Select( c => c.SteamId.ToString() ).Where( id => id != actor.SteamId && (rank == "" || _server.Ranks.Of( id ).Id == rank) ).ToList();
			if ( group.Count == 0 ) problem = "Nobody else matches that.";
			return group;
		}

		// Someone who is here goes first. Whoever just left can still be banned by name.
		var found = Called( word, everyone.Select( c => new BoxkeeperGone { SteamId = c.SteamId.ToString(), Name = c.DisplayName } ).ToList() );
		if ( found.Count == 0 ) found = Called( word, _server.Visits.Gone );
		if ( found.Count == 1 ) return new List<string> { found[0].SteamId };

		problem = found.Count == 0
			? BoxkeeperSay.It( "Nobody here is called \"{0}\".", BoxkeeperText.Clean( word, 40 ) )
			: BoxkeeperSay.It( "That matches {0} players. Type more of the name, or use their Steam ID.", found.Count );
		return null;
	}

	/// <summary>The people with this name, or else the ones whose name has it as a part.</summary>
	static List<BoxkeeperGone> Called( string word, List<BoxkeeperGone> people )
	{
		var wanted = word.ToLower();
		var exact = people.Where( p => p.Name.ToLower() == wanted ).ToList();
		return exact.Count > 0 ? exact : people.Where( p => p.Name.ToLower().Contains( wanted ) ).ToList();
	}

	/// <summary>Splits on spaces, keeping "names in quotes" together.</summary>
	public static List<string> Split( string line )
	{
		var words = new List<string>();
		var word = "";
		var quoted = false;
		foreach ( var c in line )
		{
			if ( c == '"' ) quoted = !quoted;
			else if ( c == ' ' && !quoted )
			{
				if ( word != "" ) words.Add( word );
				word = "";
			}
			else word += c;
		}
		if ( word != "" ) words.Add( word );
		return words;
	}
}
