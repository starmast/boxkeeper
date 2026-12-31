/// <summary>Finding, cleaning up and freezing what players spawned.</summary>
public sealed class BoxkeeperProps
{
	readonly BoxkeeperModule _module;
	readonly BoxkeeperServer _server;
	readonly Dictionary<string, long> _told = new();

	/// <summary>The look around that is going on: what it goes through, how far it got, and what it found so far. Null when there is none.</summary>
	List<Ownable> _todo;
	int _done;
	Dictionary<string, List<BoxkeeperMade>> _found;

	/// <summary>What was claimed since that look began, so that it isn't in there.</summary>
	readonly List<BoxkeeperMade> _fresh = new();

	/// <summary>
	/// Who made what, as the last look around found it, and what was claimed since. Things may be gone by now. Null before the first one. It is there because
	/// going through everything for each thing that someone spawns takes too long.
	/// </summary>
	public Dictionary<string, List<BoxkeeperMade>> Made { get; private set; }

	public BoxkeeperProps( BoxkeeperModule module )
	{
		_module = module;
		_server = module.Server;
	}

	public void Register()
	{
		Add( "props.clean", "boxkeeper.props", "players", "Remove everything a player spawned.", Clean, "cleanup" );
		Add( "props.freeze", "boxkeeper.props", "players", "Stop everything a player spawned from moving.", Freeze, "freezeprops" );
		Add( "props.freezeall", "boxkeeper.props", "", "Stop everything that players spawned from moving.", FreezeAll, "freezeall" );
		Add( "props.cleanall", "boxkeeper.props.all", "", "Remove everything that players spawned.", CleanAll, "cleanall" );
		Add( "props.top", "boxkeeper.props", "", "Show who has spawned the most.", Top, "props" );
		_server.Commands.ShowInMenu( "props.clean", "Remove props", "cleaning_services", id => CountOf( id ) > 0 );
		_server.Commands.ShowInMenu( "props.freeze", "Freeze props", "ac_unit", id => CountOf( id ) > 0 );
		_module.Page( "props", "Props", "category", "boxkeeper.props", Page );
	}

	void Add( string type, string permission, string takes, string help, Func<BoxkeeperActor, BoxkeeperArgs, BoxkeeperResult> run, string word ) =>
		_module.Command( type, word, takes, permission, help, run ).Yourself = true;

	// Finding things

	/// <summary>
	/// Everything players spawned, without players themselves and what they carry. Sandbox forgets whose something is when they leave, so this marks each
	/// thing with its maker while they are here. This goes through everything, so it is for commands and pages, not for what happens all the time.
	/// </summary>
	public List<BoxkeeperMade> Spawned()
	{
		var all = new List<BoxkeeperMade>();
		foreach ( var owned in Game.ActiveScene.GetComponentsInChildren<Ownable>( true ).ToList() )
		{
			var made = Look( owned );
			if ( made != null ) all.Add( made );
		}
		return all;
	}

	/// <summary>Who made one thing, or null when that isn't known, or when it is a player or something they carry.</summary>
	static BoxkeeperMade Look( Ownable owned ) =>
		!owned.GameObject.IsRoot || OwnableExtensions.FindPlayer( owned.GameObject ).IsValid() ? null : Mark( owned.GameObject, owned.Owner );

	/// <summary>
	/// Goes on with the look around, or begins a new one. Returns whether it came to the end, so that <see cref="Made"/> is new.
	/// </summary>
	/// <param name="most">How many things to look at now. All at once would take half a tick when players built a lot.</param>
	public bool LookOn( int most )
	{
		if ( _todo == null )
		{
			_todo = Game.ActiveScene.GetComponentsInChildren<Ownable>( true ).ToList();
			_done = 0;
			_found = new Dictionary<string, List<BoxkeeperMade>>();
			_fresh.Clear();
		}
		var end = most < _todo.Count - _done ? _done + most : _todo.Count;
		while ( _done < end )
		{
			var owned = _todo[_done++]; // Counted first, so that one thing that goes wrong doesn't hold up the others.
			var made = owned.IsValid() ? Look( owned ) : null;
			if ( made == null ) continue;
			made.Remember();
			if ( !_found.TryGetValue( made.SteamId, out var list ) ) _found[made.SteamId] = list = new List<BoxkeeperMade>();
			list.Add( made );
		}
		if ( _done < _todo.Count ) return false;
		foreach ( var made in _fresh.Where( m => m.IsValid() ) ) AddOnce( _found, made );
		Made = _found;
		_todo = null;
		_found = null;
		return true;
	}

	static void AddOnce( Dictionary<string, List<BoxkeeperMade>> all, BoxkeeperMade made )
	{
		if ( !all.TryGetValue( made.SteamId, out var list ) ) all[made.SteamId] = list = new List<BoxkeeperMade>();
		if ( !list.Contains( made ) ) list.Add( made );
	}

	/// <summary>How many things someone has. What they made in a way that Sandbox didn't tell us about counts from the next look, about a second later.</summary>
	public int CountOf( string steamId )
	{
		if ( Made == null ) LookOn( int.MaxValue );
		return Made.TryGetValue( steamId, out var list ) ? list.Count( m => m.IsValid() ) : 0;
	}

	/// <summary>Writes on a thing who made it. Returns what is written there, or null if nobody is known.</summary>
	static BoxkeeperMade Mark( GameObject thing, Connection owner )
	{
		var made = thing.Components.Get<BoxkeeperMade>( FindMode.EverythingInSelf );
		if ( owner == null ) return made;
		if ( !made.IsValid() )
		{
			made = thing.AddComponent<BoxkeeperMade>();
			made.Flags |= ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
		}
		made.SteamId = owner.SteamId.ToString();
		made.Name = owner.DisplayName;
		return made;
	}

	/// <summary>Writes it on new things right away, so that nobody can take them before the next look around, and so that they count.</summary>
	public void Claim( Connection maker, List<GameObject> things )
	{
		foreach ( var thing in things.Where( t => t.IsValid() && t.IsRoot && t.GetComponent<Ownable>().IsValid() ).ToList() )
		{
			var made = Mark( thing, maker );
			if ( made == null ) continue;
			if ( Made != null ) AddOnce( Made, made );
			if ( _todo != null ) _fresh.Add( made );
		}
	}

	/// <summary>What is known about the maker of the thing that this is a part of, or null.</summary>
	public static BoxkeeperMade MadeOf( GameObject part )
	{
		var made = part.IsValid() ? part.Root.Components.Get<BoxkeeperMade>( FindMode.EverythingInSelf ) : null;
		return made.IsValid() ? made : null;
	}

	/// <summary>Everything that someone has right now.</summary>
	public List<BoxkeeperMade> Of( string steamId ) => Spawned().Where( m => m.SteamId == steamId ).ToList();

	static List<Rigidbody> Bodies( BoxkeeperMade thing ) => thing.GameObject.GetComponentsInChildren<Rigidbody>( true ).ToList();

	// Doing things

	public static int Remove( List<BoxkeeperMade> things )
	{
		foreach ( var thing in things ) thing.GameObject.Destroy();
		return things.Count;
	}

	public static int Stop( List<BoxkeeperMade> things )
	{
		foreach ( var thing in things )
			foreach ( var body in Bodies( thing ).Where( b => b.MotionEnabled ) )
			{
				body.MotionEnabled = false;
				thing.GameObject.Network.Refresh( body );
			}
		return things.Count;
	}


	void Log( string type, BoxkeeperActor by, BoxkeeperArgs args, string sentence ) =>
		_server.Bridge.Emit( new BoxkeeperEvent { Type = type, Actor = by, SteamId = args.SteamId, Name = args.Name, Message = sentence } );

	BoxkeeperResult Clean( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var count = Remove( Of( args.SteamId ) );
		if ( count == 0 ) return BoxkeeperResult.No( "{0} hasn't spawned anything.", args.Name );
		Log( "props.clean", by, args, BoxkeeperSay.Count( count, "{2} removed 1 thing spawned by {1}.", "{2} removed {0} things spawned by {1}.", args.Name, by.Name ) );
		return BoxkeeperResult.Done( BoxkeeperSay.Count( count, "Removed 1 thing spawned by {1}.", "Removed {0} things spawned by {1}.", args.Name ) );
	}

	BoxkeeperResult Freeze( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var count = Stop( Of( args.SteamId ) );
		if ( count == 0 ) return BoxkeeperResult.No( "{0} hasn't spawned anything.", args.Name );
		Log( "props.freeze", by, args, BoxkeeperSay.Count( count, "{2} froze 1 thing spawned by {1}.", "{2} froze {0} things spawned by {1}.", args.Name, by.Name ) );
		return BoxkeeperResult.Done( BoxkeeperSay.Count( count, "Froze 1 thing spawned by {1}.", "Froze {0} things spawned by {1}.", args.Name ) );
	}

	BoxkeeperResult FreezeAll( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var count = Stop( Spawned() );
		Log( "props.freezeall", by, args, BoxkeeperSay.Count( count, "{1} froze everything players spawned (1 thing).", "{1} froze everything players spawned ({0} things).", by.Name ) );
		return BoxkeeperResult.Done( BoxkeeperSay.Count( count, "Froze 1 thing.", "Froze {0} things." ) );
	}

	BoxkeeperResult CleanAll( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var count = Remove( Spawned() );
		Log( "props.cleanall", by, args, BoxkeeperSay.Count( count, "{1} removed everything players spawned (1 thing).", "{1} removed everything players spawned ({0} things).", by.Name ) );
		return BoxkeeperResult.Done( BoxkeeperSay.Count( count, "Removed 1 thing.", "Removed {0} things." ) );
	}

	BoxkeeperResult Top( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var owners = Owners();
		if ( owners.Count == 0 ) return BoxkeeperResult.Done( "Nobody has spawned anything." );
		return BoxkeeperResult.Done( string.Join( ", ", owners.Take( 5 ).Select( o => BoxkeeperSay.It( "{0}: {1} ({2} moving)", o.Name, o.Things, o.Moving ) ) ) );
	}

	/// <summary>Everyone with something spawned, starting with whoever has the most moving parts, since those cost the server most.</summary>
	public List<BoxkeeperPropOwner> Owners()
	{
		var owners = new Dictionary<string, BoxkeeperPropOwner>();
		foreach ( var thing in Spawned() )
		{
			var id = thing.SteamId;
			if ( !owners.TryGetValue( id, out var owner ) ) owners[id] = owner = new BoxkeeperPropOwner { SteamId = id, Name = thing.Name };
			owner.Things++;
			owner.Moving += Bodies( thing ).Count( b => b.MotionEnabled && b.PhysicsBody != null && !b.PhysicsBody.Sleeping );
		}
		return owners.Values.OrderByDescending( o => o.Moving ).ThenByDescending( o => o.Things ).ToList();
	}

	BoxkeeperTable Page( BoxkeeperActor actor )
	{
		var table = new BoxkeeperTable { Title = "Props", Note = "Whoever has the most moving parts comes first. Those slow the server down." };
		table.Buttons.Add( new BoxkeeperButton { Text = "Freeze all", Icon = "ac_unit", Request = new BoxkeeperRequest { Type = "props.freezeall" } } );
		if ( _server.Commands.May( actor, "boxkeeper.props.all" ) )
			table.Buttons.Add( new BoxkeeperButton { Text = "Remove all", Icon = "cleaning_services", Confirm = true, Request = new BoxkeeperRequest { Type = "props.cleanall" } } );

		foreach ( var owner in Owners() )
		{
			var hasLeft = BoxkeeperPlayers.Online( owner.SteamId ) == null;
			var detail = hasLeft ? BoxkeeperSay.Count( owner.Things, "1 thing, {1} moving, has left", "{0} things, {1} moving, has left", owner.Moving ) : BoxkeeperSay.Count( owner.Things, "1 thing, {1} moving", "{0} things, {1} moving", owner.Moving );
			var row = new BoxkeeperRow { Title = owner.Name, Detail = detail, Avatar = owner.SteamId };
			foreach ( var type in new[] { "props.freeze", "props.clean" } )
			{
				var command = _server.Commands.Find( type );
				if ( _server.Commands.Refusal( actor, command, owner.SteamId ) != null ) continue;
				row.Buttons.Add( new BoxkeeperButton
				{
					Text = type == "props.clean" ? "Remove" : "Freeze", Icon = command.Icon, Request = new BoxkeeperRequest { Type = type, SteamId = owner.SteamId, Name = owner.Name }
				} );
			}
			table.Rows.Add( row );
		}
		if ( table.Rows.Count == 0 ) table.Rows.Add( new BoxkeeperRow { Title = "Nobody has spawned anything" } );
		return table;
	}

	/// <summary>Tells a player why something didn't happen, at most every few seconds. Returns whether it did.</summary>
	public bool Tell( Connection player, string text )
	{
		var id = player.SteamId.ToString();
		if ( _told.TryGetValue( id, out var last ) && BoxkeeperStore.Now() - last < 3 ) return false;
		_told[id] = BoxkeeperStore.Now();
		BoxkeeperNotice.Alert( player, text );
		return true;
	}

	/// <summary>Has to be called when someone leaves.</summary>
	public void Forget( string steamId ) => _told.Remove( steamId );
}

public sealed class BoxkeeperPropOwner
{
	public string SteamId { get; set; }
	public string Name { get; set; }
	public int Things { get; set; }
	public int Moving { get; set; }
}
