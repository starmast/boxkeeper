/// <summary>
/// Sits on everything that players spawn and remembers who made it, also after they left. The physgun and carrying ask it before someone takes the
/// thing. It stays on the server: it isn't saved, copied with a build, or sent to players.
/// </summary>
public sealed class BoxkeeperMade : Component, IPhysgunEvent, ICarryEvent
{
	public string SteamId { get; set; }
	public string Name { get; set; }

	/// <summary>Whether it could move, and passed through things, when we last looked. Driving it changes both.</summary>
	public bool CouldMove { get; set; }
	public bool WasNoclip { get; set; }

	/// <summary>Remembers how it is now, for when someone drives it.</summary>
	public void Remember()
	{
		if ( GameObject.GetComponent<DrivenProp>().IsValid() ) return;
		var body = GameObject.GetComponent<Rigidbody>();
		CouldMove = body.IsValid() && body.MotionEnabled;
		WasNoclip = GameObject.Tags.Has( "noclip" );
	}

	void IPhysgunEvent.OnPhysgunGrab( IPhysgunEvent.GrabEvent e )
	{
		if ( !BoxkeeperProtection.MayMove( e.Grabber, SteamId ) ) e.Cancelled = true;
	}

	void ICarryEvent.OnCarryGrab( PlayerCarryEvent e )
	{
		if ( !BoxkeeperProtection.MayMove( e.Player?.Network.Owner, SteamId ) ) e.Cancelled = true;
	}
}

/// <summary>
/// Keeps players' hands off each other's things. Sandbox does that for tools and its inspector, once it is switched on. This adds the physgun, carrying
/// and driving, and removes what people leave behind.
/// </summary>
public sealed class BoxkeeperProtection
{
	const string Setting = "sandbox.protection";

	/// <summary>How many things to look at in one tick. That takes about a millisecond.</summary>
	public const int AtOnce = 500;

	readonly BoxkeeperModule _module;
	readonly BoxkeeperServer _server;
	readonly BoxkeeperProps _props;

	/// <summary>When we first noticed that someone with things here was gone.</summary>
	readonly Dictionary<string, long> _gone = new();

	/// <summary>Players who have to stop driving something, and from when on their own game can do it.</summary>
	readonly Dictionary<Player, double> _letGo = new();

	/// <summary>When to begin the next look around, and whether one is going on.</summary>
	double _nextLook;
	bool _isLooking;

	public BoxkeeperProtection( BoxkeeperModule module, BoxkeeperProps props )
	{
		_module = module;
		_server = module.Server;
		_props = props;
	}

	public void Register( BoxkeeperGameSettings game )
	{
		_server.Settings.Add( new BoxkeeperOwnSetting
		{
			Name = Setting, Value = "on", Choices = new List<string> { "on", "off" }, Module = _module, Changed = value => game.Apply( BoxkeeperGameSettings.Protection, value ),
			Help = "Players can't grab, carry, drive or use tools on things that someone else spawned. Staff who may remove props can grab everything, and friends each other's things."
		} );
		_module.Setting( "leftovers", "10", "Remove the things of players this many minutes after they left. They stay if the player is back in time, or always with off.",
			value => value == "off" || (int.TryParse( value, out var minutes ) && minutes >= 0 && minutes <= 1440) ? null : "Use a number of minutes up to 1440, or off." );
		_module.Command( "props.owner", "owner", "", "boxkeeper.props", "Show who spawned the thing you are looking at.", Owner );
	}

	/// <summary>Whether someone may pick up, drive or push around what this player made.</summary>
	public static bool MayMove( Connection who, string makerId )
	{
		var server = BoxkeeperLink.Current();
		return server == null || who == null || who.IsHost || MayMove( server, who.SteamId.ToString(), who.HasPermission( "admin" ), makerId );
	}

	/// <param name="isAdmin">Whether they are an admin of the gamemode itself, who isn't stopped by its own protection either.</param>
	public static bool MayMove( BoxkeeperServer server, string steamId, bool isAdmin, string makerId )
	{
		if ( server.Players.IsHeld( steamId ) ) return false;
		return makerId == null || makerId == steamId || isAdmin || server.Settings.Of( Setting ) != "on" || server.Ranks.Has( steamId, "boxkeeper.props" ) || BoxkeeperFriends.Lets( server, makerId, steamId );
	}

	/// <summary>What someone is looking at, or null.</summary>
	public static GameObject LookedAt( BoxkeeperActor by )
	{
		var connection = BoxkeeperPlayers.Online( by.SteamId );
		var player = connection == null ? null : Player.FindForConnection( connection );
		if ( !player.IsValid() ) return null;
		var eyes = player.EyeTransform;
		var hit = Game.ActiveScene.Trace.Ray( eyes.Position, eyes.Position + eyes.Forward * 10000 ).IgnoreGameObjectHierarchy( player.GameObject.Root ).Run();
		return hit.Hit ? hit.GameObject : null;
	}

	BoxkeeperResult Owner( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var thing = LookedAt( by );
		if ( !thing.IsValid() ) return BoxkeeperResult.No( "Look at something first." );
		_props.Spawned(); // So that something new is known too.
		var made = BoxkeeperProps.MadeOf( thing );
		if ( made == null ) return BoxkeeperResult.Done( "No player spawned that." );
		return BoxkeeperResult.Done( BoxkeeperPlayers.Online( made.SteamId ) == null ? "{0} ({1}) spawned that, and has left." : "{0} ({1}) spawned that.", made.Name, made.SteamId );
	}

	/// <summary>
	/// Nothing can refuse this beforehand, so it ends right after it began. By then Sandbox has frozen the thing or made it move, which this undoes.
	/// </summary>
	public void Driving( ControlEvent e )
	{
		var who = e.Player?.Network.Owner;
		var driven = e.Target.IsValid() ? e.Target.GetComponent<DrivenProp>() : null;
		if ( who == null || !driven.IsValid() ) return; // Sitting in someone's chair or car is fine.

		var made = BoxkeeperProps.MadeOf( e.Target );
		if ( made == null || MayMove( who, made.SteamId ) ) return;

		driven.Destroy();
		var isWhole = made.GameObject == e.Target;
		e.Target.Tags.Set( "noclip", isWhole && made.WasNoclip );
		var body = e.Target.GetComponent<Rigidbody>();
		if ( body.IsValid() ) body.MotionEnabled = isWhole && made.CouldMove;
		if ( e.Target.Network.Active ) e.Target.Network.Refresh();

		_letGo[e.Player] = RealTime.NowDouble + 0.3;
		_props.Tell( who, BoxkeeperSay.It( "That belongs to {0}.", made.Name ) );
	}

	/// <summary>Their own game still looks at the thing. Pressing the key to get out for them ends that. Runs in every tick.</summary>
	public void LetGo()
	{
		if ( _letGo.Count == 0 ) return;
		foreach ( var player in _letGo.Keys.ToList() )
		{
			if ( RealTime.NowDouble < _letGo[player] ) continue;
			_letGo.Remove( player );
			var who = player.IsValid() ? player.Network.Owner : null;
			if ( who == null || !player.Driving.IsValid() || player.Driving.GetComponent<DrivenProp>()?.Driver == player ) continue;
			using ( Rpc.FilterInclude( who ) ) BoxkeeperNet.Press( "use" );
			_letGo[player] = RealTime.NowDouble + 1;
		}
	}

	/// <summary>Notices who made what, and removes what people left behind. Runs in every tick. It begins every second, and does a part at a time.</summary>
	public void LookOn()
	{
		if ( !_isLooking )
		{
			if ( RealTime.NowDouble < _nextLook ) return;
			_nextLook = RealTime.NowDouble + 1;
			_isLooking = true;
		}
		if ( !_props.LookOn( AtOnce ) ) return;
		_isLooking = false;
		CheckLeft();
	}

	/// <summary>The same, all at once.</summary>
	public void Look()
	{
		_props.LookOn( int.MaxValue );
		CheckLeft();
	}

	/// <summary>Removes the things of people who have been away for too long.</summary>
	void CheckLeft()
	{
		var here = Connection.All.Select( c => c.SteamId.ToString() ).ToHashSet();
		var left = new Dictionary<string, List<BoxkeeperMade>>();
		foreach ( var id in _props.Made.Keys.Where( id => !here.Contains( id ) ).ToList() )
		{
			var things = _props.Made[id].Where( m => m.IsValid() ).ToList();
			if ( things.Count > 0 ) left[id] = things;
		}

		foreach ( var id in _gone.Keys.ToList() )
			if ( !left.ContainsKey( id ) ) _gone.Remove( id );
		foreach ( var id in left.Keys.ToList() )
		{
			if ( !_gone.ContainsKey( id ) ) _gone[id] = BoxkeeperStore.Now();
			if ( IsOver( _gone[id], _module.Get( "leftovers" ), BoxkeeperStore.Now() ) ) RemoveLeft( id, left[id] );
		}
	}

	/// <summary>Whether someone who left at a time has been away for too long to keep their things.</summary>
	public static bool IsOver( long left, string minutes, long now ) => int.TryParse( minutes, out var most ) && now - left >= most * 60L;

	void RemoveLeft( string steamId, List<BoxkeeperMade> things )
	{
		var name = things[0].Name;
		_gone.Remove( steamId );
		var count = BoxkeeperProps.Remove( things );
		_module.Log( "props.leftovers", steamId, BoxkeeperSay.Count( count, "Removed 1 thing spawned by {1}, who has left.", "Removed {0} things spawned by {1}, who has left.", name ) );
	}
}
