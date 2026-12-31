/// <summary>
/// The Sandbox gamemode's part of Boxkeeper: prop tools, protection and limits, noclip, Sandbox's settings, and keeping an eye on its admin menu.
/// This class only passes Sandbox's events on to the parts that care.
/// Everything that names one of Sandbox's own classes belongs in this folder, because other gamemodes don't have them. It adds its things
/// the way modules do.
/// </summary>
public sealed class BoxkeeperSandbox : GameObjectSystem, Global.ISpawnEvents, IToolActionEvents, Global.IAdminEvents, Global.IPlayerEvents, Global.IControlEvents
{
	BoxkeeperServer _server;
	BoxkeeperProps _props;
	BoxkeeperProtection _protection;
	BoxkeeperFriends _friends;
	BoxkeeperBlocks _blocks;
	BoxkeeperLimits _limits;
	BoxkeeperGameSettings _game;
	BoxkeeperLag _lag;
	BoxkeeperCharacter _character;
	double _next;
	Connection _admin;

	// Keep this to Listen only. An error thrown here stops the whole game from starting.
	public BoxkeeperSandbox( Scene scene ) : base( scene )
	{
		Listen( GameObjectSystem.Stage.StartUpdate, 1, Tick, "BoxkeeperSandbox" );
	}

	void Tick()
	{
		if ( Scene.IsEditor || !Game.IsPlaying || !Networking.IsHost ) return;
		if ( _character != null )
		{
			Attempt( "looking for lag", _lag.Tick );
			Attempt( "checking limits", _limits.CheckNew );
			Attempt( "letting go of props", _protection.LetGo );
			Attempt( "looking after props", _protection.LookOn );
		}
		if ( RealTime.NowDouble < _next ) return;
		_next = RealTime.NowDouble + 1;

		var server = BoxkeeperLink.Current();
		if ( server == null ) return;
		if ( _server != server ) Start( server );
		Attempt( "sharing permissions", SharePermissions );
		if ( _character == null ) return;
		Attempt( "saving friends", _friends.SaveIfNeeded );
		Attempt( "holding jailed players", _character.HoldJailed );
	}

	/// <summary>Runs one part. An error is logged once, and never stops the others.</summary>
	/// <param name="what">What the part is for. A script can't find out where in it an error happened.</param>
	void Attempt( string what, Action part )
	{
		try { part(); }
		catch ( Exception e ) { BoxkeeperDebug.Error( e.Message + " (Sandbox, while " + what + ")" ); }
	}

	void Start( BoxkeeperServer server )
	{
		_server = server;
		var module = new BoxkeeperModule( server, "sandbox", "" ) { Name = "Sandbox" };
		_props = new BoxkeeperProps( module );
		_props.Register();
		new BoxkeeperNoclip( module ).Register();
		new BoxkeeperBanImport( module ).Register();

		_game = new BoxkeeperGameSettings( module );
		_protection = new BoxkeeperProtection( module, _props );
		_protection.Register( _game );
		_friends = new BoxkeeperFriends( module );
		_friends.Register();
		_blocks = new BoxkeeperBlocks( module, _props );
		_blocks.Register();
		_limits = new BoxkeeperLimits( module, _props );
		_limits.Register();
		_lag = new BoxkeeperLag( module, _props );
		_lag.Register();
		_character = new BoxkeeperCharacter( module );
		_character.Register();
		module.OnLeave( ( steamId, name ) =>
		{
			_limits.Forget( steamId );
			_props.Forget( steamId );
		} );
		Attempt( "adding the game settings", _game.Register );
		Attempt( "putting back the game settings", _game.Restore );
	}

	/// <summary>
	/// Sandbox tells each player's game which permissions they have. Adding ours lets its spawn menu show our page to staff
	/// and lets staff use noclip while it is off for everyone. Sandbox clears the list at times, so this runs again and again.
	/// </summary>
	void SharePermissions()
	{
		foreach ( var player in Connection.All )
		{
			var known = PlayerData.For( player )?.Permissions;
			if ( known == null ) continue;
			Share( known, "sandbox.noclip", BoxkeeperNoclip.Allowed( _server, player ) );
			Share( known, BoxkeeperPermissions.Menu, _server.Ranks.Has( player.SteamId.ToString(), "boxkeeper.staff" ) );
		}
	}

	static void Share( NetList<string> known, string permission, bool has )
	{
		if ( has && !known.Contains( permission ) ) known.Add( permission );
		if ( !has && known.Contains( permission ) ) known.Remove( permission );
	}

	// Sandbox calls these. They only pass it on, because a script can't call them itself, and so can't test what is in them.

	void Global.ISpawnEvents.OnSpawn( Global.ISpawnEvents.SpawnData e ) => Spawning( e );
	void Global.ISpawnEvents.OnPostSpawn( Global.ISpawnEvents.PostSpawnData e ) => Spawned( e );
	void IToolActionEvents.OnToolAction( IToolActionEvents.ActionData e ) => Using( e );
	void IToolActionEvents.OnPostToolAction( IToolActionEvents.PostActionData e ) => Used( e );
	void Global.IPlayerEvents.OnPlayerCarry( PlayerCarryEvent e ) => Carrying( e );
	void Global.IPlayerEvents.OnPlayerPickup( PlayerPickupEvent e ) => Taking( e );
	void Global.IPlayerEvents.OnPlayerLoadout( PlayerLoadoutEvent e ) => Starting( e );
	void Global.IControlEvents.OnControlStarted( ControlEvent e ) => Controlling( e );

	public void Spawning( Global.ISpawnEvents.SpawnData e )
	{
		if ( _character == null || e.Player == null || e.Cancelled ) return;
		var id = e.Player.SteamId.ToString();
		var blocked = WhyHeld( id ) ?? _blocks.WhyNotSpawn( id, e.Spawner );
		var problem = blocked ?? _limits.WhyNot( e.Player, BoxkeeperLimits.KindsIn( e.Spawner ) );
		if ( problem == null )
		{
			_limits.Made( id );
			return;
		}
		e.Cancelled = true;
		if ( _props.Tell( e.Player, problem ) && blocked != null ) Note( "spawn", e.Player, "{0} tried to spawn {1}. {2}", NameOf( e.Spawner ), problem );
	}

	public void Spawned( Global.ISpawnEvents.PostSpawnData e )
	{
		if ( _character == null || e.Player == null || e.Objects == null ) return;
		var player = e.Player;
		var what = NameOf( e.Spawner );
		_props.Claim( player, e.Objects );
		_limits.Check( player, e.Objects, e.Spawner == null || e.Spawner is DuplicatorSpawner ? null : BoxkeeperLimits.KindsIn( e.Spawner ), () => Note( "spawn", player, "{0} spawned {1}", what ) );
	}

	public void Using( IToolActionEvents.ActionData e )
	{
		if ( _character == null || e.Player == null || e.Cancelled ) return;
		var id = e.Player.SteamId.ToString();
		var blocked = WhyHeld( id ) ?? _blocks.WhyNotUse( id, e.Tool );
		var kind = e.UpdatingExisting || e.Input == ToolInput.Reload ? null : BoxkeeperLimits.PlacedBy( e.Tool );
		var problem = blocked ?? (kind == null ? null : _limits.WhyNot( e.Player, new List<string> { kind } ));
		if ( problem == null ) return;
		e.Cancelled = true;
		if ( _props.Tell( e.Player, problem ) && blocked != null ) Note( "tool", e.Player, "{0} tried to use {1}. {2}", e.Tool?.Name, problem );
	}

	public void Used( IToolActionEvents.PostActionData e )
	{
		if ( _character == null || e.Player == null ) return;
		var player = e.Player;
		var what = e.Tool?.Name;
		if ( e.CreatedObjects == null || e.CreatedObjects.Count == 0 )
		{
			Note( "tool", player, "{0} used {1}", what );
			return;
		}
		_props.Claim( player, e.CreatedObjects );
		_limits.Made( player.SteamId.ToString() );
		var kind = BoxkeeperLimits.PlacedBy( e.Tool );
		_limits.Check( player, e.CreatedObjects, kind == null ? null : new List<string> { kind }, () => Note( "tool", player, "{0} used {1}", what ) );
	}

	/// <summary>What to call something in the log. Sandbox's own things only have the key of a translation.</summary>
	public static string NameOf( ISpawner spawner ) => LocalizedText.Resolve( spawner?.DisplayName ?? "something" );

	/// <summary>Why someone can't build at all, or null.</summary>
	string WhyHeld( string steamId ) => _server.Players.IsFrozen( steamId ) ? "You can't build while you are frozen." : _server.Players.IsJailed( steamId ) ? "You can't build in jail." : null;

	/// <summary>Someone who is held can't carry anything, not even what belongs to the map. The rest is up to <see cref="BoxkeeperMade"/>.</summary>
	public void Carrying( PlayerCarryEvent e )
	{
		var who = e.Player?.Network.Owner;
		if ( _character != null && Networking.IsHost && who != null && _server.Players.IsHeld( who.SteamId.ToString() ) ) e.Cancelled = true;
	}

	public void Taking( PlayerPickupEvent e )
	{
		var who = e.Player?.Network.Owner;
		if ( _character == null || !Networking.IsHost || who == null || !e.Weapon.IsValid() ) return;
		var problem = _blocks.WhyNotHold( who.SteamId.ToString(), e.Weapon.GameObject );
		if ( problem == null ) return;
		e.Cancelled = true;
		_props.Tell( who, problem );
	}

	/// <summary>What players start with. Leaving out what is blocked here saves them a message each time they spawn.</summary>
	public void Starting( PlayerLoadoutEvent e )
	{
		var who = e.Player?.Network.Owner;
		if ( _character == null || !Networking.IsHost || who == null || e.Items == null ) return;
		var id = who.SteamId.ToString();
		e.Items = e.Items.Where( i => _blocks.WhyNotHold( id, i ) == null ).ToList();
	}

	public void Controlling( ControlEvent e )
	{
		if ( _character != null && Networking.IsHost ) _protection.Driving( e );
	}

	/// <param name="sentence">With who did it, what they used, and whatever else.</param>
	void Note( string kind, Connection player, string sentence, string what, string more = null )
	{
		if ( _server.Settings.Logs( "building" ) ) _server.Bridge.Note( kind, null, player.SteamId.ToString(), player.DisplayName, BoxkeeperSay.It( sentence, player.DisplayName, what, more ) );
	}

	/// <summary>Sandbox's own admin menu doesn't know about ranks, so an admin could kick the owner. Boxkeeper's rank rules apply there too.</summary>
	void Global.IAdminEvents.OnAdminAction( AdminActionEvent e )
	{
		// The event's own Caller is always the server, even when a player did it. So remember here who it was, and use that in
		// OnAdminActionDone too.
		_admin = Rpc.Caller ?? e.Caller;
		if ( _server == null || _game.Applying || (e.Action != AdminAction.Kick && e.Action != AdminAction.Ban) ) return;

		var id = e.SteamId.ToString();
		if ( _admin != null && !_admin.IsHost && _server.Ranks.Of( id ).Immunity >= _server.Ranks.Of( _admin.SteamId.ToString() ).Immunity )
		{
			e.Cancelled = true;
			BoxkeeperNotice.Alert( _admin, "Their rank is the same as yours or higher." );
			return;
		}
		_server.Visits.Ending( id, e.Action == AdminAction.Kick ? "kicked" : "banned" );
	}

	void Global.IAdminEvents.OnAdminActionDone( AdminActionEvent e )
	{
		if ( _server == null || _game.Applying ) return;
		if ( e.Action == AdminAction.ChangeSetting ) _game.Heard( e.Setting, e.Value );
		var by = _admin == null || _admin.IsHost ? new BoxkeeperActor { Kind = "console", Name = "The server" } : BoxkeeperActor.From( _admin );
		var about = e.Action == AdminAction.Kick || e.Action == AdminAction.Ban || e.Action == AdminAction.Unban;
		var id = about ? e.SteamId.ToString() : null;
		var name = about ? _server.NameOf( id ) : null;

		var reason = about && !string.IsNullOrEmpty( e.Value ) ? BoxkeeperText.Clean( e.Value, 200 ) : null;
		var sentence = e.Action == AdminAction.Kick ? BoxkeeperSay.It( "{0} kicked {1} with the game's own menu.", by.Name, name )
			: e.Action == AdminAction.Ban ? BoxkeeperSay.It( "{0} banned {1} with the game's own menu.", by.Name, name )
			: e.Action == AdminAction.Unban ? BoxkeeperSay.It( "{0} unbanned {1} with the game's own menu.", by.Name, name )
			: e.Action == AdminAction.ChangeMap ? BoxkeeperSay.It( "{0} changed the map to {1} with the game's own menu.", by.Name, e.Value )
			: BoxkeeperSay.It( "{0} set {1} to {2} with the game's own menu.", by.Name, e.Setting, e.Value );
		_server.Bridge.Emit( new BoxkeeperEvent
		{
			Type = "game." + e.Action.ToString().ToLower(), Actor = by, SteamId = id, Name = name, Reason = reason,
			Message = BoxkeeperText.Clean( reason == null ? sentence : BoxkeeperSay.Both( sentence, BoxkeeperSay.It( "Reason: {0}", reason ) ), 400 )
		} );
	}
}
