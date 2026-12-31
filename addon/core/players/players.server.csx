/// <summary>
/// Finds players and acts on their bodies: moving, freezing, watching, god mode. It only uses classes that belong to the
/// engine, so it works in any gamemode built on the engine's player controller.
/// </summary>
public sealed class BoxkeeperPlayers
{
	readonly Dictionary<string, Vector3> _before = new();
	readonly Dictionary<string, Vector3> _frozen = new();
	readonly HashSet<string> _gods = new();

	/// <summary>How far jailed players can get from their place: about 3 metres.</summary>
	public const float CellSize = 118;

	/// <summary>The middle of each jailed player's cell. Kept when they leave, so that they come back to the same one.</summary>
	readonly Dictionary<string, Vector3> _cells = new();

	/// <summary>Staff who are watching someone, and whom.</summary>
	readonly Dictionary<string, string> _watching = new();

	/// <summary>Staff who walk around without being seen, and the map on which they started to.</summary>
	readonly HashSet<string> _vanished = new();
	string _vanishedOn;

	static readonly BoxkeeperHere Here = new();
	static readonly BoxkeeperBodies Bodies = new();

	/// <summary>Someone who is on the server, or null. Asked many times for everyone who plays, so it doesn't go through all of them each time.</summary>
	public static Connection Online( string steamId )
	{
		if ( steamId == null ) return null;
		if ( Here.Players == null || Here.Count != Connection.All.Count || RealTime.NowDouble - Here.At > 1 )
		{
			Here.Players = new Dictionary<string, Connection>();
			foreach ( var player in Connection.All ) Here.Players.TryAdd( player.SteamId.ToString(), player );
			Here.Count = Connection.All.Count;
			Here.At = RealTime.NowDouble;
		}
		return Here.Players.TryGetValue( steamId, out var found ) ? found : null;
	}

	/// <summary>Has to be called when someone comes or goes, because the number of players can still be the same.</summary>
	public static void LookAgain() => Here.Players = null;

	/// <summary>
	/// The player's character, or null while they are dead or the gamemode doesn't use the engine's controller. Modules ask this for everyone who plays, so
	/// it goes through all characters once for all of them. What it knows is 10 milliseconds old at most, which is less than a tick.
	/// </summary>
	public static PlayerController Body( Connection player )
	{
		if ( player == null ) return null;
		if ( Bodies.Players == null || RealTime.NowDouble - Bodies.At > 0.01 )
		{
			Bodies.Players = new Dictionary<Guid, PlayerController>();
			foreach ( var body in Game.ActiveScene.GetAllComponents<PlayerController>() )
			{
				var owner = body.Network.Owner;
				if ( owner != null ) Bodies.Players.TryAdd( owner.Id, body );
			}
			Bodies.At = RealTime.NowDouble;
		}
		return Bodies.Players.TryGetValue( player.Id, out var found ) && found.IsValid() ? found : null;
	}

	static Component.IDamageable Life( PlayerController body ) => body.GameObject.Components.Get<Component.IDamageable>( FindMode.EverythingInSelfAndDescendants );

	public bool IsFrozen( string steamId ) => steamId != null && _frozen.ContainsKey( steamId );
	public bool IsGod( string steamId ) => steamId != null && _gods.Contains( steamId );

	/// <summary>Set by the server, which has the list of who is in jail and for how long.</summary>
	public Func<string, bool> IsJailed { get; set; } = id => false;

	/// <summary>Whether someone may not do anything to the world at the moment.</summary>
	public bool IsHeld( string steamId ) => IsFrozen( steamId ) || IsJailed( steamId );

	/// <summary>Puts one player next to another, and remembers where they were.</summary>
	public bool MoveNextTo( Connection player, Connection other )
	{
		var body = Body( player );
		var target = Body( other );
		if ( !body.IsValid() || !target.IsValid() ) return false;

		_before[player.SteamId.ToString()] = body.WorldPosition;
		MoveTo( player, FreeSpot( target, body ) );
		return true;
	}

	public bool CanReturn( string steamId ) => _before.ContainsKey( steamId );

	/// <summary>Forgets what shouldn't last once someone leaves. Being frozen does last, or leaving would be a way out of it.</summary>
	public void Left( string steamId )
	{
		_before.Remove( steamId );
		_gods.Remove( steamId );
		SetVanished( steamId, false );
	}

	/// <summary>Tells a player's new game that they are still frozen.</summary>
	public void Rejoined( Connection player )
	{
		if ( _frozen.TryGetValue( player.SteamId.ToString(), out var place ) ) Hold( player, place );
	}

	public bool Return( Connection player )
	{
		var id = player.SteamId.ToString();
		if ( !_before.TryGetValue( id, out var place ) || !Body( player ).IsValid() ) return false;
		_before.Remove( id );
		MoveTo( player, place );
		return true;
	}

	void MoveTo( Connection player, Vector3 place )
	{
		var id = player.SteamId.ToString();
		if ( _frozen.ContainsKey( id ) ) _frozen[id] = place;
		if ( _cells.ContainsKey( id ) ) _cells[id] = place;
		// Each player's own machine simulates their movement, so it has to do the move.
		using ( Rpc.FilterInclude( player ) ) BoxkeeperNet.Move( place );
		if ( _frozen.ContainsKey( id ) ) Hold( player, place );
	}

	/// <summary>Somewhere beside the player with room to stand, or above them when they are boxed in.</summary>
	static Vector3 FreeSpot( PlayerController target, PlayerController moving )
	{
		var from = target.WorldPosition + Vector3.Up * 36;
		var facing = target.EyeAngles.yaw;
		foreach ( var turn in new[] { 0f, 40f, -40f, 90f, -90f, 180f } )
		{
			var way = Rotation.FromYaw( facing + turn ).Forward;
			var hit = Game.ActiveScene.Trace.Ray( from, from + way * 70 ).Radius( 20 )
				.IgnoreGameObjectHierarchy( target.GameObject.Root ).IgnoreGameObjectHierarchy( moving.GameObject.Root ).Run();
			if ( !hit.Hit ) return target.WorldPosition + way * 70 + Vector3.Up * 4;
		}
		return target.WorldPosition + Vector3.Up * 80;
	}

	public bool Freeze( Connection player )
	{
		var body = Body( player );
		if ( !body.IsValid() ) return false;
		_frozen[player.SteamId.ToString()] = body.WorldPosition;
		Hold( player, body.WorldPosition );
		return true;
	}

	static void Hold( Connection player, Vector3 place )
	{
		using ( Rpc.FilterInclude( player ) ) BoxkeeperNet.Freeze( true, place );
	}

	public bool Unfreeze( Connection player )
	{
		if ( !_frozen.Remove( player.SteamId.ToString() ) ) return false;
		using ( Rpc.FilterInclude( player ) ) BoxkeeperNet.Freeze( false, Vector3.Zero );
		return true;
	}

	/// <summary>
	/// Keeps frozen players where they are. Their own game holds them still, and this pulls back anyone whose game doesn't,
	/// including people who left and came back.
	/// </summary>
	public void HoldFrozen()
	{
		foreach ( var id in _frozen.Keys.ToList() )
		{
			var player = Online( id );
			var body = player == null ? null : Body( player );
			if ( body.IsValid() && body.WorldPosition.Distance( _frozen[id] ) > 40 ) MoveTo( player, _frozen[id] );
		}
	}

	/// <summary>
	/// Pulls jailed players back when they get too far from the middle of their cell. That is the jail of this map, or else wherever they were when
	/// it started. Runs for people without a character too, as soon as they have one.
	/// </summary>
	public void HoldJailed( List<string> jailed, BoxkeeperPlace jail )
	{
		foreach ( var id in _cells.Keys.ToList() )
			if ( !jailed.Contains( id ) ) _cells.Remove( id );
		foreach ( var id in jailed )
		{
			var player = Online( id );
			var body = player == null ? null : Body( player );
			if ( !body.IsValid() ) continue;
			if ( !_cells.ContainsKey( id ) )
			{
				if ( jail != null ) _before[id] = body.WorldPosition;
				_cells[id] = jail == null ? body.WorldPosition : jail.Spot();
			}
			if ( body.WorldPosition.Distance( _cells[id] ) > CellSize ) MoveTo( player, _cells[id] );
		}
	}

	/// <summary>Finds everyone's cell again, after the jail of this map moved.</summary>
	public void ForgetCells() => _cells.Clear();

	/// <summary>Turns god mode on or off. Returns false when it already was.</summary>
	public bool SetGod( string steamId, bool on ) => on ? _gods.Add( steamId ) : _gods.Remove( steamId );

	/// <summary>True while <see cref="Slay"/> hurts someone.</summary>
	bool _slaying;

	/// <summary>Kills a player the way the gamemode would. Returns false when there is nothing to kill.</summary>
	public bool Slay( Connection player )
	{
		var body = Body( player );
		if ( !body.IsValid() ) return false;
		var life = Life( body );
		if ( life == null ) return false;

		// It counts as damage by themselves, which god mode, being frozen and jail would all stop.
		_slaying = true;
		try { life.OnDamage( new DamageInfo( float.MaxValue, body.GameObject, null ) ); }
		finally { _slaying = false; }
		return true;
	}

	/// <summary>
	/// Points the staff member's camera at someone, or back at themselves when <paramref name="target"/> is null. Nobody else sees them while
	/// they watch.
	/// </summary>
	public void Watch( Connection staff, Connection target )
	{
		var id = staff.SteamId.ToString();
		if ( target == null ) _watching.Remove( id );
		else _watching[id] = target.SteamId.ToString();
		using ( Rpc.FilterInclude( staff ) ) BoxkeeperNet.Watch( target == null ? Guid.Empty : target.Id );
		SendHidden();
	}

	public bool IsWatching( string steamId ) => steamId != null && _watching.ContainsKey( steamId );

	/// <summary>Tells players' games whom to hide, because each of them draws the others itself.</summary>
	/// <param name="only">Who gets it, or null for everyone.</param>
	public void SendHidden( Connection only = null )
	{
		var hidden = string.Join( ",", _watching.Keys.Concat( _vanished ).Distinct() );
		if ( only == null ) BoxkeeperNet.Hide( hidden );
		else using ( Rpc.FilterInclude( only ) ) BoxkeeperNet.Hide( hidden );
	}

	public bool HasVanished( string steamId ) => steamId != null && _vanished.Contains( steamId );

	/// <summary>Whether the others don't see this player, because they watch someone or have vanished.</summary>
	public bool IsUnseen( string steamId ) => IsWatching( steamId ) || HasVanished( steamId );

	/// <summary>Hides someone from everyone else, or shows them again. Returns false when they already were like that.</summary>
	public bool SetVanished( string steamId, bool on )
	{
		if ( !(on ? _vanished.Add( steamId ) : _vanished.Remove( steamId )) ) return false;
		if ( on && _vanished.Count == 1 ) _vanishedOn = Networking.MapName;
		SendHidden();
		return true;
	}

	/// <summary>Set by the server, which knows everyone's rank.</summary>
	public Func<string, bool> MayVanish { get; set; } = id => true;

	/// <summary>Shows staff again once the map is another one, or their rank doesn't allow it any more.</summary>
	public void EndVanishing()
	{
		var isElsewhere = _vanished.Count > 0 && Networking.MapName != _vanishedOn;
		foreach ( var id in _vanished.Where( x => isElsewhere || !MayVanish( x ) ).ToList() )
		{
			SetVanished( id, false );
			var staff = Online( id );
			if ( staff != null ) BoxkeeperNotice.Alert( staff, "Others can see you again." );
		}
	}

	/// <summary>Stops watching when one of them left, or when the staff member died.</summary>
	public void EndWatching()
	{
		foreach ( var id in _watching.Keys.ToList() )
		{
			var staff = Online( id );
			if ( staff != null && Body( staff ).IsValid() && Online( _watching[id] ) != null ) continue;
			if ( staff != null ) Watch( staff, null );
			else
			{
				_watching.Remove( id );
				SendHidden();
			}
		}
	}

	/// <summary>
	/// Whether this damage should be stopped: the victim is in god mode, the attacker is frozen or in jail, or one of them has vanished. Nobody can
	/// defend themselves against someone they don't see, and a body that falls over would give away who is there.
	/// </summary>
	public bool Stops( GameObject victim, GameObject attacker )
	{
		if ( _slaying ) return false;
		var hurt = victim.IsValid() ? OwnerOf( victim ) : null;
		var by = attacker.IsValid() ? OwnerOf( attacker ) : null;
		return IsGod( hurt ) || IsHeld( by ) || HasVanished( hurt ) || HasVanished( by );
	}

	static string OwnerOf( GameObject body ) => body.Network.Owner?.SteamId.ToString();

	/// <summary>Whose character this is, or null when it is anything else.</summary>
	public static Connection PlayerOf( GameObject body ) =>
		body.IsValid() && body.Root.Components.Get<PlayerController>( FindMode.EverythingInSelfAndDescendants ).IsValid() ? body.Root.Network.Owner : null;
}

/// <summary>Everyone's character, by the ID of their connection.</summary>
public sealed class BoxkeeperBodies
{
	public Dictionary<Guid, PlayerController> Players { get; set; }
	public double At { get; set; }
}

/// <summary>Who is on the server, by Steam ID.</summary>
public sealed class BoxkeeperHere
{
	public Dictionary<string, Connection> Players { get; set; }
	public int Count { get; set; }
	public double At { get; set; }
}
