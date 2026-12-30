/// <summary>What this player's game remembers for Boxkeeper.</summary>
public sealed class BoxkeeperClientState
{
	public bool Welcomed;
	public float NextReady;
	public string MenuKey = "F8";

	public GameObject Window;
	public GameObject Toasts;
	public string Page = "players";
	public BoxkeeperMenuData Data;
	public string LastJson;
	public string ReplyText = "";
	public bool ReplyOk = true;

	/// <summary>Goes up whenever the menu needs drawing again.</summary>
	public int Changes;

	public bool Frozen;
	public Vector3 FrozenAt;
	public Guid Watching;
	public GameObject WatchCamera;
	public string PressNext;

	/// <summary>Staff that nobody should see, and the parts of them that were switched off here.</summary>
	public readonly HashSet<string> Hidden = new();
	public readonly HashSet<Component> SwitchedOff = new();
	public readonly HashSet<PlayerController> Silent = new();

	public readonly HashSet<string> Muted = new();
	public readonly Dictionary<Voice, float> Volumes = new();
}

/// <summary>
/// The part of Boxkeeper that runs in each player's game. It holds no staff logic. Everything it does, the server told it to do.
/// </summary>
public sealed class BoxkeeperClient : GameObjectSystem
{
	static readonly BoxkeeperClientState State = new();

	// Keep this to Listen only. An error thrown here stops the whole game from starting.
	public BoxkeeperClient( Scene scene ) : base( scene )
	{
		Listen( GameObjectSystem.Stage.StartUpdate, -1000, Update, "BoxkeeperClient" );
		Listen( GameObjectSystem.Stage.StartFixedUpdate, -1000, FixedUpdate, "BoxkeeperHold" );
	}

	public static BoxkeeperClientState Now() => State;

	/// <summary>
	/// Whether this is a dedicated server, which runs this code too. It mustn't hide or silence anyone in its own copy of the world: whoever joins
	/// gets that copy, and would keep it that way for good.
	/// </summary>
	static bool IsServer() => Networking.IsDedicatedServer && Networking.IsHost;

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		if ( !State.Welcomed ) SayReady();
		if ( Input.Keyboard.Pressed( State.MenuKey ) ) ToggleMenu();
		if ( State.PressNext != null ) PressNow();
		if ( State.Hidden.Count > 0 ) HidePlayers();
		if ( State.Muted.Count > 0 || State.Volumes.Count > 0 ) ApplyMutes();
		Hold();
	}

	// Listen can't take a static method, so this passes it on.
	void FixedUpdate() => Hold();

	/// <summary>Asks the server for the settings, and keeps asking because the first try can be too early.</summary>
	static void SayReady()
	{
		if ( RealTime.Now < State.NextReady || Connection.Local == null || !Connection.Local.IsActive ) return;
		State.NextReady = RealTime.Now + 3;
		BoxkeeperNet.Ready();
	}

	public static void Welcome( string menuKey )
	{
		State.Welcomed = true;
		State.MenuKey = menuKey;
	}

	/// <summary>
	/// Tells the server which computer this is, so that it can notice when a banned player comes back with another account: the ID
	/// that the server gave this computer before, and one made from its hardware if the server has the compiled part for that. The
	/// salt is different on every server, so servers can't compare their IDs. Only servers that share their bans in one panel ask a
	/// second time, with a salt that they have in common.
	/// </summary>
	public static void AskComputer( string salt )
	{
		var file = SavedId( salt );
		BoxkeeperNet.Computer( salt, FileSystem.Data.FileExists( file ) ? FileSystem.Data.ReadAllText( file ).Trim() : "", Hardware( salt ) );
	}

	static string Hardware( string salt )
	{
		try { return BoxkeeperHardwareLink.Id( salt ) ?? ""; }
		catch ( Exception ) { return ""; } // This server doesn't have the compiled part.
	}

	/// <summary>Keeps the ID that the server gave this computer, for the next visit.</summary>
	public static void KeepComputer( string salt, string id )
	{
		FileSystem.Data.CreateDirectory( "boxkeeper" );
		FileSystem.Data.WriteAllText( SavedId( salt ), id );
	}

	static string SavedId( string salt ) => "boxkeeper/" + salt.Substring( 0, 16 ) + ".txt";

	// Menu

	public static void ToggleMenu()
	{
		if ( State.Window.IsValid() ) CloseMenu();
		else OpenMenu();
	}

	public static void OpenMenu()
	{
		if ( State.Window.IsValid() ) return;
		State.Window = NewScreen( "Boxkeeper menu", 500 );
		State.Window.AddComponent<BoxkeeperWindow>();
	}

	public static void CloseMenu()
	{
		if ( State.Window.IsValid() ) State.Window.Destroy();
		State.Window = null;
	}

	static GameObject NewScreen( string name, int order )
	{
		var screen = new GameObject( true, name );
		screen.Flags = GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		screen.AddComponent<ScreenPanel>().ZIndex = order;
		return screen;
	}

	public static void GoTo( string page )
	{
		State.Page = page;
		State.ReplyText = "";
		State.Changes++;
		BoxkeeperNet.AskPage( page );
	}

	public static void ShowPage( string json )
	{
		if ( json == State.LastJson ) return;
		State.LastJson = json;
		State.Data = JsonSerializer.Deserialize<BoxkeeperMenuData>( json, BoxkeeperNet.Options );
		State.Page = State.Data.Page;
		State.Changes++;
	}

	public static void Reply( bool ok, string text )
	{
		State.ReplyOk = ok;
		State.ReplyText = text;
		State.Changes++;
		BoxkeeperNet.AskPage( State.Page );
	}

	// Messages

	public static void Notice( string text, bool important )
	{
		// The full name, because another game shipped with s&box has its own "Platform".
		var chat = Sandbox.Platform.Chat.Enabled;
		if ( chat ) Sandbox.Platform.Chat.AddText( text );
		if ( chat && !important ) return;

		if ( !State.Toasts.IsValid() )
		{
			State.Toasts = NewScreen( "Boxkeeper messages", 600 );
			State.Toasts.AddComponent<BoxkeeperToasts>();
		}
		State.Toasts.GetComponent<BoxkeeperToasts>().Add( text, important );
	}

	// Moving, freezing and watching

	static PlayerController Me() => BodyOf( Connection.Local );

	static PlayerController BodyOf( Connection player ) =>
		player == null ? null : Game.ActiveScene.GetAllComponents<PlayerController>().FirstOrDefault( p => p.Network.Owner == player );

	public static void Move( Vector3 place )
	{
		var me = Me();
		if ( !me.IsValid() ) return;
		if ( State.Frozen ) State.FrozenAt = place;
		me.WorldPosition = place;
		if ( me.Body.IsValid() ) me.Body.Velocity = Vector3.Zero;
		me.Network.ClearInterpolation();
	}

	public static void Freeze( bool on, Vector3 place )
	{
		State.Frozen = on;
		State.FrozenAt = place;
	}

	/// <summary>Ignores the player's keys while they are frozen or watching someone, and keeps a frozen player in place.</summary>
	static void Hold()
	{
		if ( !State.Frozen && State.Watching == Guid.Empty ) return;
		Input.ClearActions();
		Input.AnalogMove = Vector3.Zero;
		if ( !State.Frozen ) return;

		var me = Me();
		if ( !me.IsValid() ) return;
		me.WorldPosition = State.FrozenAt;
		if ( me.Body.IsValid() ) me.Body.Velocity = Vector3.Zero;
	}

	public static void Watch( Guid player )
	{
		State.Watching = player;
		if ( State.WatchCamera.IsValid() ) State.WatchCamera.Destroy();
		State.WatchCamera = null;

		var me = Me();
		if ( player == Guid.Empty || !me.IsValid() ) return;

		// The engine asks objects under the player where the camera should be.
		var camera = new GameObject( me.GameObject, true, "Boxkeeper camera" );
		camera.Flags = GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		camera.AddComponent<BoxkeeperWatchCamera>();
		State.WatchCamera = camera;
	}

	/// <summary>Who is being watched, or null when it's over. It ends by itself when they leave.</summary>
	public static PlayerController Watched()
	{
		if ( State.Watching == Guid.Empty ) return null;
		var player = Connection.Find( State.Watching );
		if ( player == null ) Watch( Guid.Empty );
		return BodyOf( player );
	}

	/// <summary>Hides these players from now on, and nobody else. The server repeats this now and then.</summary>
	public static void Hide( string steamIds )
	{
		var wanted = IsServer() ? new HashSet<string>() : steamIds.Split( ',' ).Where( id => id != "" ).ToHashSet();
		if ( wanted.SetEquals( State.Hidden ) ) return;

		// Everything comes back first. The next update hides who is still on the list.
		foreach ( var part in State.SwitchedOff )
			if ( part.IsValid() ) part.Enabled = true;
		foreach ( var body in State.Silent )
			if ( body.IsValid() ) body.EnableFootstepSounds = true;
		State.SwitchedOff.Clear();
		State.Silent.Clear();
		State.Hidden.Clear();
		State.Hidden.UnionWith( wanted );
	}

	/// <summary>
	/// Switches off what others would see, hit, bump into or hear: the body and what it holds, the name, lights, colliders, footsteps and humming tools.
	/// Sounds that a gamemode plays once, such as a shot, can't be stopped.
	/// </summary>
	static void HidePlayers()
	{
		foreach ( var body in Game.ActiveScene.GetAllComponents<PlayerController>().ToList() )
		{
			var owner = body.Network.Owner;
			if ( owner == null || owner == Connection.Local || !State.Hidden.Contains( owner.SteamId.ToString() ) ) continue;
			if ( body.EnableFootstepSounds )
			{
				State.Silent.Add( body );
				body.EnableFootstepSounds = false;
			}
			foreach ( var part in body.GameObject.Root.Components.GetAll<Component>( FindMode.EnabledInSelfAndDescendants ).ToList() )
			{
				if ( !(part is Renderer || part is WorldPanel || part is Light || part is Collider || part is ModelHitboxes || part is BaseSoundComponent) ) continue;
				State.SwitchedOff.Add( part );
				part.Enabled = false;
			}
		}
	}

	public static void Press( string action ) => State.PressNext = action;

	static void PressNow()
	{
		Input.SetAction( State.PressNext, true );
		State.PressNext = null;
	}

	// Voice

	public static void Mutes( string steamIds )
	{
		State.Muted.Clear();
		if ( IsServer() ) return;
		foreach ( var id in steamIds.Split( ',' ) )
			if ( id != "" ) State.Muted.Add( id );
	}

	static void ApplyMutes()
	{
		foreach ( var voice in Game.ActiveScene.GetAllComponents<Voice>() )
		{
			var id = voice.Network.Owner?.SteamId.ToString();
			var muted = id != null && State.Muted.Contains( id );
			if ( muted )
			{
				if ( !State.Volumes.ContainsKey( voice ) ) State.Volumes[voice] = voice.Volume;
				voice.Volume = 0;
			}
			else if ( State.Volumes.Remove( voice, out var before ) ) voice.Volume = before;
		}
		foreach ( var gone in State.Volumes.Keys.Where( v => !v.IsValid() ).ToList() ) State.Volumes.Remove( gone );
	}
}

/// <summary>Shows what another player sees, from just behind them.</summary>
public sealed class BoxkeeperWatchCamera : Component, PlayerController.IEvents
{
	void PlayerController.IEvents.PostCameraSetup( CameraComponent camera )
	{
		var target = BoxkeeperClient.Watched();
		if ( !target.IsValid() ) return;

		var look = target.EyeAngles.ToRotation();
		var eyes = target.WorldPosition + Vector3.Up * 64;
		var hit = Scene.Trace.Ray( eyes, eyes - look.Forward * 120 + Vector3.Up * 15 ).Radius( 6 ).IgnoreGameObjectHierarchy( target.GameObject.Root ).Run();
		camera.WorldPosition = hit.EndPosition;
		camera.WorldRotation = look;
	}
}
