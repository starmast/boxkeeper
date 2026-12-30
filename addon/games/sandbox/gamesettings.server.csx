/// <summary>
/// Sandbox's own settings, such as PvP and its limits, next to Boxkeeper's. Sandbox forgets changes when the server stops, so this remembers them, also the
/// ones from Sandbox's menu, and sets them again. A setting that nobody changed is left alone.
/// </summary>
public sealed class BoxkeeperGameSettings
{
	/// <summary>Sandbox's own prop protection. It goes together with ours, so it isn't listed by itself.</summary>
	public const string Protection = "sandbox.ownership.checks";

	static readonly List<string> OnOff = new List<string> { "on", "off" };

	readonly BoxkeeperModule _module;
	readonly BoxkeeperServer _server;
	readonly List<BoxkeeperOwnSetting> _all = new();

	public BoxkeeperGameSettings( BoxkeeperModule module )
	{
		_module = module;
		_server = module.Server;
	}

	/// <summary>Whether a change comes from here, and not from Sandbox's menu.</summary>
	public bool Applying { get; private set; }

	public void Register()
	{
		foreach ( var setting in ServerSettings.All.ToList() )
		{
			var name = setting.Name.ToLower();
			if ( name == Protection ) continue;
			var now = Read( name );
			var own = new BoxkeeperOwnSetting
			{
				Name = name, Title = LocalizedText.Resolve( setting.Title ), Group = "Sandbox: " + LocalizedText.Resolve( ServerSettings.GroupTitle( setting.Group ) ),
				Help = LocalizedText.Resolve( setting.Description ?? "" ), Module = _module, Read = () => Read( name ), Check = value => Problem( name, value ), Changed = value => Apply( name, value ),
				Choices = now == "on" || now == "off" ? OnOff : name == "sandbox.drive.physics" ? new List<string> { "Disabled", "PerPlayer", "Forced" } : null
			};
			if ( now == null ) own.Help += (own.Help == "" ? "" : "\n") + "Boxkeeper can't see what it is now, only what it was set to here.";
			_all.Add( own );
			_server.Settings.Add( own );
		}
		_module.Page( "game", "Game settings", "tune", "boxkeeper.settings", Page );
	}

	/// <summary>Sets everything that someone changed before. Runs when the server starts, and on every new map.</summary>
	public void Restore()
	{
		foreach ( var own in _all )
			if ( _server.Settings.IsChanged( own.Name ) ) Apply( own.Name, _server.Settings.Of( own.Name ) );
		Apply( Protection, _server.Settings.Of( "sandbox.protection" ) );
	}

	/// <summary>Changes it in Sandbox. The value is written the way Boxkeeper writes it: on and off.</summary>
	public void Apply( string name, string value )
	{
		if ( value == null || Read( name ) == value ) return;
		Applying = true;
		try { ServerSettings.Set( name, value == "on" ? "true" : value == "off" ? "false" : value ); }
		catch ( Exception e ) { Log.Warning( "[Boxkeeper] Sandbox's setting " + name + " couldn't be changed: " + e.Message ); }
		Applying = false;
	}

	/// <summary>Remembers a change that someone made in Sandbox's own menu.</summary>
	public void Heard( string name, string value )
	{
		name = (name ?? "").ToLower();
		var text = Read( name ) ?? Shown( value );
		if ( name == Protection ) _server.Settings.Keep( "sandbox.protection", text );
		else if ( _all.Any( s => s.Name == name ) ) _server.Settings.Keep( name, text );
	}

	/// <summary>What is wrong with a value, or null. Sandbox itself would take nearly anything, and turn words into 0.</summary>
	static string Problem( string name, string value )
	{
		var now = Read( name );
		if ( now == null ) return null;
		if ( now == "on" || now == "off" ) return OnOff.Contains( value ) ? null : "Use on or off.";
		if ( name == "sandbox.drive.physics" ) return value == "Disabled" || value == "PerPlayer" || value == "Forced" ? null : "Use Disabled, PerPlayer or Forced.";
		if ( name.StartsWith( "sandbox.limit." ) ) return int.TryParse( value, out var limit ) && limit >= -1 && limit <= 100000 ? null : "Use a number, or -1 for no limit.";
		return IsNumber( value ) ? null : "Use a number from 0 to 100000, such as 2.5.";
	}

	/// <summary>Always with a point, whatever the server's language says about numbers.</summary>
	public static bool IsNumber( string value )
	{
		var parts = value.Split( '.' );
		return parts.Length <= 2 && parts.All( p => p != "" && p.Length <= 6 && p.All( c => c >= '0' && c <= '9' ) ) && int.Parse( parts[0] ) <= 100000;
	}

	static string Shown( object value )
	{
		var text = "" + value;
		return text.ToLower() == "true" ? "on" : text.ToLower() == "false" ? "off" : text.Replace( ',', '.' );
	}

	// Scripts can't read a setting by its name, so each one is written out here. A name that Sandbox no longer has breaks the whole method that it is in, so
	// there is one for each of Sandbox's classes. A setting that isn't here still works, but doesn't show what it is.

	/// <summary>What a setting is now, or null when that isn't known.</summary>
	public static string Read( string name )
	{
		foreach ( var read in new Func<string, object>[] { n => ReadLimit( n ), n => ReadServer( n ), n => ReadPlayer( n ), n => ReadCarry( n ), n => ReadGravity( n ), n => ReadBuilder( n ), n => ReadNoclip( n ), n => ReadFall( n ), n => ReadOwners( n ) } )
		{
			try
			{
				var value = read( name );
				if ( value != null ) return Shown( value );
			}
			catch ( Exception ) { }
		}
		return null;
	}

	static object ReadLimit( string name )
	{
		if ( name == "sandbox.limit.props" ) return LimitsSystem.MaxPropsPerPlayer;
		if ( name == "sandbox.limit.explosives" ) return LimitsSystem.MaxExplosivesPerPlayer;
		if ( name == "sandbox.limit.balloons" ) return LimitsSystem.MaxBalloons;
		if ( name == "sandbox.limit.constraints" ) return LimitsSystem.MaxConstraints;
		if ( name == "sandbox.limit.emitters" ) return LimitsSystem.MaxEmitters;
		if ( name == "sandbox.limit.thrusters" ) return LimitsSystem.MaxThrusters;
		if ( name == "sandbox.limit.hoverballs" ) return LimitsSystem.MaxHoverballs;
		if ( name == "sandbox.limit.wheels" ) return LimitsSystem.MaxWheels;
		if ( name == "sandbox.limit.cameras" ) return LimitsSystem.MaxCameras;
		if ( name == "sandbox.limit.dynamite" ) return LimitsSystem.MaxDynamite;
		if ( name == "sandbox.limit.lights" ) return LimitsSystem.MaxLights;
		if ( name == "sandbox.limit.npcs" ) return LimitsSystem.MaxNpcs;
		if ( name == "sandbox.limit.vehicles" ) return LimitsSystem.MaxVehicles;
		if ( name == "sandbox.limit.ragdolls" ) return LimitsSystem.MaxRagdolls;
		if ( name == "sandbox.limit.builder" ) return LimitsSystem.MaxBuilderBlocks;
		if ( name == "sandbox.limit.entities" ) return LimitsSystem.MaxEntities;
		return null;
	}

	static object ReadServer( string name )
	{
		if ( name == "sandbox.developer.entities" ) return ServerSettings.DeveloperEntities;
		if ( name == "sandbox.reequiplast" ) return ServerSettings.ReEquipLast;
		if ( name == "sandbox.allow.godmode" ) return ServerSettings.AllowGodMode;
		if ( name == "sandbox.allow.pvp" ) return ServerSettings.AllowPvp;
		if ( name == "sandbox.allow.noclip" ) return ServerSettings.AllowNoclip;
		if ( name == "sandbox.keepcorpses.players" ) return ServerSettings.KeepPlayerCorpses;
		if ( name == "sandbox.keepcorpses.npcs" ) return ServerSettings.KeepNpcCorpses;
		return null;
	}

	static object ReadPlayer( string name )
	{
		if ( name == "sandbox.spawnprotection" ) return Player.SpawnProtection;
		if ( name == "sandbox.allow.physgunplayers" ) return Player.AllowPhysgunPlayers;
		if ( name == "sandbox.allow.drive" ) return Player.AllowDrive;
		if ( name == "sandbox.drive.physics" ) return Player.DrivePhysics;
		if ( name == "sandbox.drive.speed" ) return Player.DriveSpeed;
		if ( name == "sandbox.drive.sprint" ) return Player.DriveSprintMultiplier;
		return null;
	}

	static object ReadCarry( string name ) => name == "sandbox.carry" ? PlayerCarry.AllowCarry : name == "sandbox.carry.maxmass" ? (object)PlayerCarry.MaxMass : null;
	static object ReadGravity( string name ) => name == "sandbox.gravity" ? (object)GameManager.Gravity : null;
	static object ReadBuilder( string name ) => name == "sandbox.allow.builder" ? (object)BuilderPolicy.AllowBuilder : null;
	static object ReadNoclip( string name ) => name == "sandbox.noclip_speed" ? (object)NoclipMoveMode.SpeedScale : null;
	static object ReadFall( string name ) => name == "sandbox.falldamage_realistic" ? (object)PlayerFallDamage.RealisticFallDamage : null;
	static object ReadOwners( string name ) => name == Protection ? (object)Ownable.OwnershipChecks : null;

	BoxkeeperTable Page( BoxkeeperActor actor )
	{
		var table = new BoxkeeperTable { Title = "Game settings", Note = "Sandbox's own settings. What you change here, or in Sandbox's menu, stays after a restart." };
		foreach ( var own in _all.OrderBy( s => s.Group ) )
		{
			var value = Read( own.Name ) ?? _server.Settings.Of( own.Name ) ?? "not known";
			var row = new BoxkeeperRow { Title = own.Title + ": " + value, Detail = BoxkeeperSay.Lines( own.Help ) };
			var button = new BoxkeeperButton { Text = "Change", Icon = "edit", Request = new BoxkeeperRequest { Type = "settings.set", Name = own.Name } };
			if ( own.Choices == OnOff )
			{
				button.Text = value == "on" ? "Turn off" : "Turn on";
				button.Icon = "power_settings_new";
				button.Request.Text = value == "on" ? "off" : "on";
			}
			else
			{
				button.Asks.Add( "value" );
				button.Choices = own.Choices ?? new List<string>();
			}
			row.Buttons.Add( button );
			table.Rows.Add( row );
		}
		return table;
	}
}
