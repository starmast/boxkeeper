/// <summary>Something that was just spawned and still has to be counted.</summary>
public sealed class BoxkeeperNew
{
	public Connection Player { get; set; }
	public List<GameObject> Objects { get; set; }

	/// <summary>The kinds that it can be, or null when it can be anything, such as a saved build.</summary>
	public List<string> Kinds { get; set; }

	/// <summary>What to do once it's clear that it stays, or null.</summary>
	public Action Stays { get; set; }
}

/// <summary>
/// How much each rank may have of every kind of thing, and how fast people may spawn. Sandbox has the same kinds with one limit for everyone, which
/// stays the most that anyone can have.
/// </summary>
public sealed class BoxkeeperLimits
{
	/// <summary>Sandbox's kinds. "props" is ours, and stands for everything that someone spawned together.</summary>
	public static readonly List<string> Kinds = new List<string>
	{
		"props", "explosives", "ragdolls", "constraints", "balloons", "thrusters", "emitters", "hoverballs", "wheels", "cameras", "dynamite", "lights", "npcs", "vehicles", "builder", "entities"
	};

	/// <summary>Spawning is counted over this many seconds.</summary>
	const double Period = 10;

	readonly BoxkeeperModule _module;
	readonly BoxkeeperServer _server;
	readonly BoxkeeperProps _props;
	readonly List<BoxkeeperNew> _new = new();
	readonly Dictionary<string, List<double>> _spawned = new();

	public BoxkeeperLimits( BoxkeeperModule module, BoxkeeperProps props )
	{
		_module = module;
		_server = module.Server;
		_props = props;
	}

	public void Register()
	{
		foreach ( var kind in Kinds )
			_module.RankLimit( kind, kind == "props" ? "How many things this rank may have at once. Use a number, or off." : "How many of these this rank may have at once. Use a number, or off. Sandbox's own limits still apply.", kind != "props" );
		_module.Setting( "spawnspeed", "20", "How many new things a player can make in 10 seconds, or off. A saved build counts as one. Staff who may remove props are left alone.",
			value => value == "off" || (int.TryParse( value, out var most ) && most >= 1 && most <= 1000) ? null : "Use a number from 1 to 1000, or off." );
		_module.Command( "limit.set", "limit", "rank name value", "boxkeeper.settings", "Set how many things of a kind a rank may have at once, such as thrusters. Use 0 for none, or off for no limit. The menu's Limits page lists the kinds.", Set )
			.Example = "!limit player thrusters 10";
		_module.Page( "limits", "Limits", "production_quantity_limits", "boxkeeper.settings", Page );
	}

	/// <summary>What a kind is called in a sentence.</summary>
	// texts: explosives, ragdolls, constraints, balloons, thrusters, emitters, hoverballs, wheels, cameras, lights, vehicles
	static string Words( string kind ) => BoxkeeperSay.It( kind == "props" ? "things" : kind == "npcs" ? "NPCs" : kind == "builder" ? "building blocks" : kind == "dynamite" ? "sticks of dynamite" : kind == "entities" ? "other entities" : kind );

	/// <summary>Finds a kind by its name, with or without the s at the end. Null if there is none.</summary>
	public static string Kind( string word )
	{
		word = (word ?? "").ToLower();
		if ( Kinds.Contains( word ) ) return word;
		if ( word == "entity" ) return "entities";
		return Kinds.Contains( word + "s" ) ? word + "s" : null;
	}

	BoxkeeperResult Set( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var rank = _server.Ranks.Find( args.Rank?.ToLower() );
		if ( rank == null ) return BoxkeeperResult.No( "There is no such rank." );
		var kind = Kind( args.Name );
		if ( kind == null ) return BoxkeeperResult.No( "Use one of these: {0}.", string.Join( ", ", Kinds ) );

		// The same as changing the setting, so it's written down and checked in one place.
		return _server.Commands.Run( new BoxkeeperCommand { Actor = by, Type = "settings.set", Args = new BoxkeeperArgs { Name = "limit." + kind + "." + rank.Id, Text = args.Text } } );
	}

	BoxkeeperTable Page( BoxkeeperActor actor )
	{
		var table = new BoxkeeperTable { Title = "Limits", Note = "How much each rank may have at once. Sandbox's own limit is the most for everyone, so raise that on the Game settings page to give a rank more." };
		foreach ( var kind in Kinds )
		{
			string words = Words( kind );
			var set = _server.Ranks.All().Where( r => _server.Settings.Limit( kind + "." + r.Id ) >= 0 ).Select( r => r.Name + ": " + _server.Settings.Limit( kind + "." + r.Id ) ).ToList();
			var everyone = kind == "props" ? null : BoxkeeperGameSettings.Read( "sandbox.limit." + kind );
			var ranks = set.Count == 0 ? BoxkeeperSay.It( "No limits by rank" ) : string.Join( ", ", set );
			var row = new BoxkeeperRow
			{
				Title = kind == "props" ? BoxkeeperSay.It( "Everything together (props)" ) : char.ToUpper( words[0] ) + words.Substring( 1 ) + (words == kind ? "" : " (" + kind + ")"),
				Detail = everyone == null ? ranks : BoxkeeperSay.It( everyone == "-1" ? "{0}. Sandbox: no limit" : "{0}. Sandbox: {1}", ranks, everyone )
			};
			row.Buttons.Add( new BoxkeeperButton
			{
				Text = "Set for a rank", Icon = "edit", Asks = new List<string> { "rank", "value" }, Choices = _server.Ranks.All().Select( r => r.Id ).ToList(),
				Hint = "A number, 0 for none, or off for no limit.", Request = new BoxkeeperRequest { Type = "limit.set", Name = kind }
			} );
			table.Rows.Add( row );
		}
		return table;
	}

	// Before something is made

	/// <summary>Why someone may not make something of these kinds now, or null.</summary>
	public string WhyNot( Connection player, List<string> kinds )
	{
		var id = player.SteamId.ToString();
		if ( IsTooFast( id ) ) return "You're spawning too fast. Wait a few seconds.";
		foreach ( var kind in kinds.Append( "props" ).Distinct() )
		{
			var limit = _module.LimitFor( kind, id );
			if ( limit >= 0 && Count( player, kind ) >= limit ) return Full( kind, limit );
		}
		return null;
	}

	static string Full( string kind, int limit ) =>
		limit == 0 ? BoxkeeperSay.It( "Your rank can't have any of these: {0}.", Words( kind ) ) : BoxkeeperSay.It( "Your rank can't have more than {0} of these: {1}.", limit, Words( kind ) );

	bool IsTooFast( string id )
	{
		var now = RealTime.NowDouble;
		return int.TryParse( _module.Get( "spawnspeed" ), out var most ) && _spawned.TryGetValue( id, out var times ) && times.Count( t => now - t < Period ) >= most
			&& !_server.Ranks.Has( id, "boxkeeper.props" );
	}

	/// <summary>Counts one more new thing for the speed limit.</summary>
	public void Made( string id )
	{
		var now = RealTime.NowDouble;
		if ( !_spawned.TryGetValue( id, out var times ) ) _spawned[id] = times = new List<double>();
		times.RemoveAll( t => now - t >= Period );
		times.Add( now );
	}

	public void Forget( string id ) => _spawned.Remove( id );

	// After it was made

	/// <summary>Sandbox may not have counted it yet, so it is looked at in the next tick.</summary>
	/// <param name="kinds">What it can be, or null when that isn't known. Only their limits are checked, so that nobody who is over another one is stopped.</param>
	public void Check( Connection player, List<GameObject> objects, List<string> kinds, Action stays ) =>
		_new.Add( new BoxkeeperNew { Player = player, Objects = objects, Kinds = kinds, Stays = stays } );

	/// <summary>
	/// One spawn can make many things, such as a saved build, so this takes back whatever went over a limit. The newest goes first, and one for each
	/// player at a time, because the counts are only right again in the next tick.
	/// </summary>
	public void CheckNew()
	{
		if ( _new.Count == 0 ) return;
		var waiting = _new.ToList();
		_new.Clear();
		foreach ( var id in waiting.Select( n => n.Player.Id ).Distinct().ToList() )
		{
			var own = waiting.Where( n => n.Player.Id == id ).ToList();
			var last = own[own.Count - 1];
			var over = Over( last.Player, last.Kinds ?? Kinds );
			if ( over == null )
			{
				foreach ( var each in own ) each.Stays?.Invoke();
				continue;
			}
			foreach ( var thing in last.Objects.Where( o => o.IsValid() ).ToList() ) thing.Destroy();
			_props.Tell( last.Player, BoxkeeperSay.It( "That would be too much. {0}", over ) );
			own.Remove( last );
			_new.AddRange( own );
		}
	}

	string Over( Connection player, List<string> kinds )
	{
		var id = player.SteamId.ToString();
		foreach ( var kind in kinds.Append( "props" ).Distinct() )
		{
			var limit = _module.LimitFor( kind, id );
			if ( limit >= 0 && Count( player, kind ) > limit ) return Full( kind, limit );
		}
		return null;
	}

	// Counting

	/// <summary>How many things of a kind someone has. Sandbox counts its own kinds.</summary>
	int Count( Connection player, string kind )
	{
		if ( kind == "props" ) return _props.Of( player.SteamId.ToString() ).Count;
		var data = PlayerData.For( player );
		if ( !data.IsValid() || !data.SpawnCounts.ContainsKey( "#limit." + kind ) ) return 0;
		return data.SpawnCounts["#limit." + kind];
	}

	/// <summary>The kinds that spawning this makes. Saved builds aren't looked into: they are counted afterwards.</summary>
	public static List<string> KindsIn( ISpawner spawner )
	{
		var kinds = new List<string>();
		if ( spawner is BuilderSpawner ) kinds.Add( "builder" );
		else if ( spawner is PropSpawner prop ) AddModel( kinds, prop.Model );
		else if ( spawner is MountSpawner mount ) AddModel( kinds, mount.Model );
		else if ( spawner is EntitySpawner entity ) AddPrefab( kinds, entity.Prefab );
		else if ( spawner is MountPrefabSpawner mounted ) AddPrefab( kinds, mounted.Prefab );
		return kinds.Distinct().ToList();
	}

	static void AddPrefab( List<string> kinds, GameObject whole )
	{
		if ( !whole.IsValid() ) return;
		foreach ( var part in whole.GetAllObjects( false ) ) AddKinds( kinds, part );
		if ( kinds.Count == 0 ) kinds.Add( "entities" );
	}

	static void AddModel( List<string> kinds, Model model )
	{
		if ( model == null ) return;
		if ( model.Data?.Explosive == true ) kinds.Add( "explosives" );
		if ( model.Physics != null && model.Physics.Parts.Count > 1 ) kinds.Add( "ragdolls" );
	}

	static void AddKinds( List<string> kinds, GameObject part )
	{
		var prop = part.Components.Get<Prop>( FindMode.EverythingInSelf );
		if ( prop.IsValid() ) AddModel( kinds, prop.Model );
		foreach ( var one in part.Components.GetAll<Component>( FindMode.EverythingInSelf ).ToList() )
		{
			if ( one is BalloonEntity ) kinds.Add( "balloons" );
			else if ( one is ThrusterEntity ) kinds.Add( "thrusters" );
			else if ( one is EmitterEntity ) kinds.Add( "emitters" );
			else if ( one is HoverballEntity ) kinds.Add( "hoverballs" );
			else if ( one is WheelEntity ) kinds.Add( "wheels" );
			else if ( one is CameraEntity ) kinds.Add( "cameras" );
			else if ( one is DynamiteEntity ) kinds.Add( "dynamite" );
			else if ( one is PointLightEntity || one is SpotLightEntity ) kinds.Add( "lights" );
			else if ( one is Sandbox.Npcs.BaseNpc ) kinds.Add( "npcs" );
			else if ( one is FourWheelVehicle ) kinds.Add( "vehicles" );
		}
	}

	/// <summary>The kind of thing that a tool places, or null for tools that make nothing.</summary>
	public static string PlacedBy( ToolMode tool )
	{
		if ( tool is BaseConstraintToolMode ) return "constraints";
		if ( tool is BuilderTool ) return "builder";
		if ( tool is BalloonTool ) return "balloons";
		if ( tool is ThrusterTool ) return "thrusters";
		if ( tool is EmitterTool ) return "emitters";
		if ( tool is HoverballTool ) return "hoverballs";
		if ( tool is WheelTool ) return "wheels";
		if ( tool is CameraTool ) return "cameras";
		if ( tool is LightTool ) return "lights";
		return tool is ButtonTool ? "entities" : null;
	}
}
