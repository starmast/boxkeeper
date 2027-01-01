/// <summary>The self test's part for the Sandbox gamemode. It needs Sandbox's own classes, so it only runs there.</summary>
public sealed class BoxkeeperSandboxTest : GameObjectSystem
{
	const string Owner = "76561197960265721", Admin = "76561197960265722", Mod = "76561197960265723", Player = "76561197960265724", Stranger = "76561197960265725";
	const string Crate = "models/citizen_props/crate01.vmdl";

	int _frame;
	int _passed;
	int _failed;
	readonly List<GameObject> _things = new();

	public BoxkeeperSandboxTest( Scene scene ) : base( scene ) { Listen( GameObjectSystem.Stage.StartUpdate, 8, Tick, "BoxkeeperSandboxTest" ); }

	void Tick()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		_frame++;
		if ( _frame == 120 )
		{
			Section( "whose things", Things );
			Section( "who may move things", Moving );
			Section( "friends", Friends );
			Section( "friends from older versions", OldFriends );
			Section( "left behind", LeftBehind );
			Section( "counting", Counting );
			Section( "reading blocks", ReadingBlocks );
			Section( "blocking", Blocking );
			Section( "names", Names );
			Section( "kinds", Kinds );
			Section( "speed", Speed );
			Section( "game settings", GameSettings );
			Section( "lag", Lag );
			Section( "commands and pages", CommandsAndPages );
			Section( "Sandbox's events", Events );
		}
		if ( _frame == 122 ) Section( "many props", ManyProps );
		if ( _frame == 125 ) Section( "taken back", TakenBack );
		if ( _frame != 130 ) return;
		Section( "after that", Afterwards );
		foreach ( var thing in _things.Where( t => t.IsValid() ) ) thing.Destroy();
		Log.Info( "[selftest] Sandbox finished: " + _passed + " passed, " + _failed + " failed" );
	}

	void Section( string name, Action run )
	{
		try { run(); }
		catch ( Exception e ) { _failed++; Log.Error( "[selftest] FAIL " + name + " threw: " + e.Message ); }
	}

	void Check( string what, bool ok )
	{
		if ( ok ) _passed++;
		else { _failed++; Log.Error( "[selftest] FAIL " + what ); }
	}

	static BoxkeeperServer Make()
	{
		var server = new BoxkeeperServer();
		server.Ranks.Set( Owner, "O", "owner", 0 );
		server.Ranks.Set( Admin, "A", "admin", 0 );
		server.Ranks.Set( Mod, "M", "moderator", 0 );
		return server;
	}

	static BoxkeeperModule Module( BoxkeeperServer server ) => new BoxkeeperModule( server, "sandbox", "" ) { Name = "Sandbox" };

	static BoxkeeperActor User( string id ) => new BoxkeeperActor { Kind = "user", SteamId = id, Name = "Test" };

	static BoxkeeperResult Do( BoxkeeperServer server, string who, string type, string id = null, string text = null, string rank = null, string name = "P" ) =>
		server.Commands.Run( new BoxkeeperCommand { Actor = User( who ), Type = type, Args = new BoxkeeperArgs { SteamId = id, Name = name, Text = text, Rank = rank } } );

	/// <summary>Whether something was removed. It is only really gone at the end of the tick.</summary>
	static bool IsGone( GameObject thing ) => !thing.IsValid() || thing.IsDestroyed;

	GameObject Thing( string makerId )
	{
		var thing = new GameObject( true, "crate" );
		thing.WorldPosition = new Vector3( 0, 0, 3000 + _things.Count * 100 );
		thing.AddComponent<Prop>().Model = Model.Load( Crate );
		thing.AddComponent<Ownable>();
		if ( makerId != null )
		{
			var made = thing.AddComponent<BoxkeeperMade>();
			made.Flags |= ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
			made.SteamId = makerId;
			made.Name = "P";
		}
		_things.Add( thing );
		return thing;
	}

	void Things()
	{
		var server = Make();
		var props = new BoxkeeperProps( Module( server ) );
		props.Register();
		var one = Thing( Player );
		var two = Thing( Player );
		var other = Thing( Mod );
		var nobody = Thing( null );
		Check( "things of someone who left", props.Of( Player ).Count == 2 && props.Of( Mod ).Count == 1 );
		Check( "nobody's thing", props.Spawned().All( m => m.GameObject != nobody ) && BoxkeeperProps.MadeOf( nobody ) == null && BoxkeeperProps.MadeOf( null ) == null );
		Check( "it isn't saved with the thing", !one.Serialize().ToJsonString().Contains( "BoxkeeperMade" ) );
		var owners = props.Owners();
		Check( "owners", owners.Count == 2 && owners.Single( o => o.SteamId == Player ).Things == 2 );
		Check( "freezing them", Do( server, Mod, "props.freeze", Player ).Ok && one.GetComponentsInChildren<Rigidbody>( true ).All( b => !b.MotionEnabled ) );
		Check( "cleaning up after someone who left", Do( server, Mod, "props.clean", Player ).Ok && IsGone( one ) && IsGone( two ) && !IsGone( other ) );
		Check( "only once", !Do( server, Mod, "props.clean", Player ).Ok );
		other.Destroy();
		nobody.Destroy();
	}

	void Moving()
	{
		var server = Make();
		new BoxkeeperProtection( Module( server ), null ).Register( new BoxkeeperGameSettings( Module( server ) ) );
		bool May( string who, string maker ) => BoxkeeperProtection.MayMove( server, who, false, maker );
		Check( "on at first", server.Settings.Of( "sandbox.protection" ) == "on" );
		Check( "one's own", May( Player, Player ) );
		Check( "someone else's", !May( Player, Mod ) && !May( Player, Owner ) );
		Check( "nobody's", May( Player, null ) );
		Check( "staff", May( Mod, Player ) && May( Mod, Owner ) );
		Check( "admins of the gamemode", BoxkeeperProtection.MayMove( server, Player, true, Mod ) );
		server.Jails.Add( new BoxkeeperPunishment { SteamId = Player, Name = "P", Reason = "x", At = 1, Until = 0 } );
		Check( "nothing from jail", !May( Player, Player ) && !May( Player, null ) );
		server.Jails.Remove( Player );
		server.Settings.Keep( "sandbox.protection", "off" );
		Check( "off", May( Player, Mod ) );
		Check( "the server itself", BoxkeeperProtection.MayMove( Connection.Local, Mod ) && BoxkeeperProtection.MayMove( null, Mod ) );
	}

	void Friends()
	{
		const string First = "76561197960265801";
		var server = Make();
		var module = Module( server );
		new BoxkeeperProtection( module, null ).Register( new BoxkeeperGameSettings( module ) );
		var friends = new BoxkeeperFriends( module );
		friends.Register();
		bool May( string who, string maker ) => BoxkeeperProtection.MayMove( server, who, false, maker );
		BoxkeeperTable Page( string who ) => BoxkeeperViews.Menu( server, User( who ), "friends" ).Table;

		Do( server, Owner, "note", First, "x", name: "F" ); // So that the server knows the name. A player's word isn't enough.
		Check( "nobody at first", !May( First, Player ) && Do( server, Player, "friend.list" ).Message.Contains( "Nobody" ) );
		Check( "a friend", Do( server, Player, "friend.add", First, name: "Someone else" ).Ok && May( First, Player ) );
		Check( "not the other way round", !May( Player, First ) );
		Check( "only once", !Do( server, Player, "friend.add", First ).Ok && !Do( server, Player, "friend.add", Player ).Ok );
		Check( "someone with a higher rank", Do( server, Player, "friend.add", Owner ).Ok && Do( server, Player, "friend.remove", Owner ).Ok );
		Check( "both", Do( server, First, "friend.add", Player, name: "P" ).Message.Contains( "each other" ) && May( Player, First ) );
		Check( "their names", Do( server, Player, "friend.list" ).Message.EndsWith( ": F" ) );
		Check( "the page", Page( Player ).Rows.Any( r => r.Title == "F" && r.Buttons.Single().Request.Type == "friend.remove" ) && Page( Mod ).Rows.All( r => r.Title != "F" ) );
		server.Jails.Add( new BoxkeeperPunishment { SteamId = First, Name = "F", Reason = "x", At = 1, Until = 0 } );
		Check( "not from jail", !May( First, Player ) );
		server.Jails.Remove( First );

		server.Settings.Change( "sandbox.friends", "off" );
		Check( "off", !May( First, Player ) && !Do( server, Player, "friend.add", Mod ).Ok && !Do( server, Player, "friend.list" ).Ok && Page( Player ).Rows.Count == 0 );
		server.Settings.Change( "sandbox.friends", "on" );

		for ( var i = 0; i < 60; i++ ) Do( server, Player, "friend.add", (76561197960266000 + i).ToString() );
		Check( "not too many", Do( server, Player, "friend.add", "76561197960267000" ).Message.Contains( "50" ) );
		Check( "removed", Do( server, Player, "friend.remove", First ).Ok && !May( First, Player ) && !Do( server, Player, "friend.remove", First ).Ok && May( Player, First ) );
		Check( "nobody asked", !server.Commands.Run( new BoxkeeperCommand { Actor = new BoxkeeperActor { Kind = "console", Name = "The server" }, Type = "friend.add", Args = new BoxkeeperArgs { SteamId = First } } ).Ok );

		// The commands still belong to the first list, so these come last.
		Do( server, Player, "friend.add", First );
		friends.SaveIfNeeded();
		new BoxkeeperFriends( Module( server ) );
		Check( "they are kept", May( First, Player ) && May( Player, First ) );
		new BoxkeeperFriends( Module( Make() ) );
		Check( "only on their own server", !May( First, Player ) );
		foreach ( var end in new[] { ".msg", ".bak" } ) FileSystem.Data.DeleteFile( "boxkeeper/state/friends" + end );
	}

	/// <summary>Like the self test does it with the lists that aren't about Sandbox.</summary>
	void OldFriends()
	{
		string Id( int part, int i ) => BoxkeeperBaselineTest.Id( part, i );
		void Befriend( BoxkeeperFriends friends, BoxkeeperServer server, int part )
		{
			Do( server, Owner, "note", Id( part, 2 ), "x", name: "Zoë" );
			Do( server, Id( part, 1 ), "friend.add", Id( part, 2 ), name: "Zoë" );
			friends.SaveIfNeeded();
		}
		BoxkeeperBaselineTest.With( null, () =>
		{
			var server = Make();
			var friends = new BoxkeeperFriends( Module( server ) );
			friends.Register();
			Befriend( friends, server, 0 );
			BoxkeeperStore.LoadState( "friends", json =>
			{
				var lists = JsonSerializer.Deserialize<List<BoxkeeperFriendList>>( json, BoxkeeperStore.Options );
				foreach ( var list in lists ) list.At = BoxkeeperBaselineTest.Later;
				BoxkeeperStore.SaveState( "friends", JsonSerializer.Serialize( lists, BoxkeeperStore.Options ) );
				return true;
			} );
			foreach ( var file in FileSystem.Data.FindFile( "boxkeeper/state", "*" ).Where( f => f != "friends.msg" ).ToList() ) FileSystem.Data.DeleteFile( "boxkeeper/state/" + file );
			BoxkeeperBaselineTest.Keep();
		} );
		foreach ( var version in BoxkeeperBaselineTest.Versions() )
			BoxkeeperBaselineTest.With( version, () =>
			{
				var server = Make();
				var friends = new BoxkeeperFriends( Module( server ) );
				friends.Register();
				Check( version + ": friends", BoxkeeperStore.Lost.Count == 0 && BoxkeeperFriends.Lets( server, Id( 0, 1 ), Id( 0, 2 ) ) );
				Befriend( friends, server, 1 );
				Check( version + ": another one", BoxkeeperFriends.Lets( server, Id( 1, 1 ), Id( 1, 2 ) ) );
				var missing = BoxkeeperBaselineTest.Missing( version ).Where( m => m.StartsWith( "friends" ) ).ToList();
				Check( version + ": all friends are still there, but not: " + string.Join( ", ", missing ), missing.Count == 0 );
			} );
	}

	void LeftBehind()
	{
		Check( "too long", BoxkeeperProtection.IsOver( 100, "10", 700 ) && !BoxkeeperProtection.IsOver( 100, "10", 699 ) && !BoxkeeperProtection.IsOver( 100, "off", 99999 ) );
		var server = Make();
		var module = Module( server );
		var props = new BoxkeeperProps( module );
		var protection = new BoxkeeperProtection( module, props );
		protection.Register( new BoxkeeperGameSettings( module ) );
		var thing = Thing( Player );
		protection.Look();
		Check( "it stays at first", thing.IsValid() );
		Check( "bad numbers", server.Settings.Change( "sandbox.leftovers", "soon" ) != null && server.Settings.Change( "sandbox.leftovers", "-1" ) != null );
		server.Settings.Change( "sandbox.leftovers", "off" );
		protection.Look();
		Check( "off keeps it", thing.IsValid() );
		server.Settings.Change( "sandbox.leftovers", "0" );
		protection.Look();
		Check( "gone at once with 0", IsGone( thing ) && server.Bridge.Recent.Last().Type == "props.leftovers" );
		protection.LetGo();
	}

	/// <summary>Counts come from the last look around, which goes through a part of the things in each tick.</summary>
	void Counting()
	{
		var me = Connection.Local;
		var props = new BoxkeeperProps( Module( Make() ) );
		var first = Thing( Stranger );
		var second = Thing( Stranger );
		Check( "counted", props.CountOf( Stranger ) == 2 && props.CountOf( "0" ) == 0 );
		var third = Thing( Stranger );
		Check( "not before the next look", props.CountOf( Stranger ) == 2 );
		var parts = 1;
		while ( !props.LookOn( 1 ) && parts < 100000 ) parts++;
		Check( "in parts", parts >= 3 && props.CountOf( Stranger ) == 3 && props.Made[Stranger].Count == props.Of( Stranger ).Count );
		foreach ( var thing in new[] { first, second, third } ) thing.DestroyImmediate();
		Check( "gone ones don't count", props.CountOf( Stranger ) == 0 && props.Made[Stranger].Count == 3 );

		if ( me == null ) return;
		var id = me.SteamId.ToString();
		var before = props.CountOf( id );
		var early = Thing( null );
		props.Claim( me, new List<GameObject> { early, early } );
		Check( "claimed ones count at once, and once", props.CountOf( id ) == before + 1 );
		Check( "a look has begun", !props.LookOn( 0 ) );
		var late = Thing( null );
		props.Claim( me, new List<GameObject> { late } );
		Check( "also during a look", props.CountOf( id ) == before + 2 );
		props.LookOn( int.MaxValue );
		Check( "and after it", props.CountOf( id ) == before + 2 );
		early.DestroyImmediate();
		late.DestroyImmediate();
	}

	/// <summary>
	/// As many things as players build on a full server. What runs in every tick has to be quick anywhere. The rest goes through all of them for a command or a
	/// page, and may take longer, because this also runs on slow and busy computers. Looking at all of them once for each of them would take many seconds.
	/// </summary>
	void ManyProps()
	{
		const int Many = 5000;
		const double InOneTick = 15, NowAndThen = 250;
		var server = Make();
		var module = Module( server );
		var props = new BoxkeeperProps( module );
		var protection = new BoxkeeperProtection( module, props );
		protection.Register( new BoxkeeperGameSettings( module ) );
		props.Register();
		var limits = new BoxkeeperLimits( module, props );
		limits.Register();
		var things = new List<GameObject>();
		for ( var i = 0; i < Many; i++ )
		{
			var thing = new GameObject( true, "crate" );
			thing.WorldPosition = new Vector3( i % 100 * 50, i / 100 * 50, 9000 );
			thing.AddComponent<Rigidbody>().MotionEnabled = false;
			thing.AddComponent<Ownable>();
			var made = thing.AddComponent<BoxkeeperMade>();
			made.SteamId = "7656119796" + (1000000 + i % 128);
			made.Name = "P";
			things.Add( thing );
		}
		double Time( string what, Action step )
		{
			step(); // The first time, the script is still being compiled.
			var times = new List<double>();
			for ( var i = 0; i < 5; i++ )
			{
				var started = DateTime.UtcNow;
				step();
				times.Add( (DateTime.UtcNow - started).TotalMilliseconds );
			}
			var time = times.OrderBy( t => t ).ElementAt( 2 );
			Log.Info( "[busytest] " + time.ToString( "0.00" ).PadLeft( 8 ) + " ms  " + what );
			return time;
		}
		Check( "finds all of them", props.Spawned().Count >= Many );
		Check( "the whole look", Time( "look at " + Many + " props", protection.Look ) < NowAndThen );
		Check( "a part of it", Time( "a part of that look, as in one tick", () => props.LookOn( BoxkeeperProtection.AtOnce ) ) < InOneTick );
		props.LookOn( int.MaxValue );
		Check( "one player's", Time( "one player's props", () => props.Of( "76561197961000005" ) ) < NowAndThen );
		Check( "who has the most", Time( "who has the most props", () => props.Owners() ) < NowAndThen );
		Check( "their page", Time( "a player's page, with buttons for props", () => BoxkeeperViews.Menu( server, User( Owner ), "players:76561197961000005" ) ) < NowAndThen );
		var me = Connection.Local;
		if ( me != null )
		{
			server.Settings.Change( "sandbox.spawnspeed", "off" );
			server.Settings.Change( "limit.props." + server.Ranks.Of( me.SteamId.ToString() ).Id, "1000" );
			Check( "a spawn", Time( "a spawn with a limit for props", () =>
			{
				limits.WhyNot( me, new List<string> { "props" } );
				limits.Check( me, new List<GameObject>(), new List<string> { "props" }, null );
				limits.CheckNew();
			} ) < 60 );
		}
		foreach ( var thing in things ) thing.Destroy();
	}

	void ReadingBlocks()
	{
		var blocks = BoxkeeperBlocks.Read( "dynamite moderator,  cloud ADMIN, models/A/b.vmdl_c" );
		Check( "three", blocks.Count == 3 && blocks[0].Rank == "moderator" && blocks[1].Rank == "admin" && blocks[2].Thing == "models/a/b.vmdl" && blocks[2].Rank == null );
		Check( "off", BoxkeeperBlocks.Read( "off" ).Count == 0 );
		foreach ( var bad in new[] { "", "a b c", "a,,b", "," } ) Check( "bad blocks " + bad, BoxkeeperBlocks.Read( bad ) == null );
		Check( "the last one counts", BoxkeeperBlocks.Read( "rpg admin, rpg moderator" ).Single().Rank == "moderator" );
		Check( "names", BoxkeeperBlocks.Plain( " Models\\My crate,1.vmdl " ) == "models/my_crate_1.vmdl" && BoxkeeperBlocks.Plain( null ) == "" && BoxkeeperBlocks.Plain( "magic_c" ) == "magic_c" );
	}

	void Blocking()
	{
		var server = Make();
		var module = Module( server );
		var blocks = new BoxkeeperBlocks( module, new BoxkeeperProps( module ) );
		blocks.Register();
		Check( "nothing at first", blocks.For( Player ).Count == 0 );
		Check( "only owners block", !Do( server, Admin, "blocks.add", text: "dynamite" ).Ok );
		Check( "blocked", Do( server, Owner, "blocks.add", text: "dynamite moderator" ).Ok && server.Settings.Of( "sandbox.blocked" ) == "dynamite moderator" );
		Check( "by rank", blocks.For( Player ).Contains( "dynamite" ) && blocks.For( Mod ).Count == 0 && blocks.For( Admin ).Count == 0 );
		Check( "from the menu", Do( server, Owner, "blocks.add", text: "remover", rank: "admin" ).Ok && blocks.For( Mod ).Contains( "remover" ) && blocks.For( Admin ).Count == 0 );
		Check( "for owners only", Do( server, Owner, "blocks.add", text: "rpg" ).Ok && blocks.For( Admin ).Contains( "rpg" ) && blocks.For( Owner ).Count == 0 );
		Check( "changed", Do( server, Owner, "blocks.add", text: "rpg admin" ).Ok && blocks.For( Admin ).Count == 0 );
		Check( "unknown things", !Do( server, Owner, "blocks.add", text: "nonsense" ).Ok && !Do( server, Owner, "blocks.add", text: "rpg king" ).Ok );
		Check( "nothing to look at", !Do( server, Owner, "blocks.add", text: "" ).Ok && !Do( server, Owner, "blocks.remove", text: "" ).Ok );
		Check( "a rank that isn't there", server.Settings.Change( "sandbox.blocked", "rpg king" ) != null );

		Check( "an entity", blocks.WhyNotSpawn( Player, new EntitySpawner( "entities/sents/dynamite.sent" ) ) != null && blocks.WhyNotSpawn( Mod, new EntitySpawner( "entities/sents/dynamite.sent" ) ) == null );
		Check( "another entity", blocks.WhyNotSpawn( Player, new EntitySpawner( "entities/sents/tv/tv.sent" ) ) == null );
		Check( "a model is fine", blocks.WhyNotSpawn( Player, new PropSpawner( Crate ) ) == null );
		Do( server, Owner, "blocks.add", text: Crate + " moderator" );
		Check( "a model", blocks.WhyNotSpawn( Player, new PropSpawner( Crate ) ) != null && blocks.WhyNotSpawn( Mod, new PropSpawner( Crate ) ) == null );
		Check( "no spawner", blocks.WhyNotSpawn( Player, null ) == null );

		var list = new Dictionary<string, string> { ["dynamite"] = "entities/sents/dynamite.prefab" };
		string In( string json, string thing ) => BoxkeeperBlocks.InText( json, new List<string> { thing }, list );
		Check( "a model in a build", In( "{\"Model\":\"models\\/Citizen_Props/crate01.vmdl\"}", Crate ) == Crate && In( "{\"Model\":\"models/other.vmdl\"}", Crate ) == null );
		Check( "an entity in a build", In( "{\"__Prefab\":\"entities/sents/dynamite.prefab\"}", "dynamite" ) != null && In( "{\"__type\":\"DynamiteEntity\"}", "dynamite" ) != null );
		Check( "what a tool placed", In( "{\"__type\":\"ThrusterEntity\"}", "thruster" ) != null && In( "{\"Name\":\"thruster\"}", "thruster" ) == null );
		Check( "a real build", InRealBuild() );

		Check( "unblocked", Do( server, Owner, "blocks.remove", text: "dynamite" ).Ok && !blocks.For( Player ).Contains( "dynamite" ) && !Do( server, Owner, "blocks.remove", text: "dynamite" ).Ok );
		foreach ( var thing in new[] { "remover", "rpg", Crate } ) Do( server, Owner, "blocks.remove", text: thing );
		Check( "the last one", server.Settings.Of( "sandbox.blocked" ) == "off" && blocks.For( Player ).Count == 0 );
		server.Settings.Keep( "sandbox.blocked", "rpg king" );
		Check( "a deleted rank leaves only owners", blocks.For( Admin ).Contains( "rpg" ) && blocks.For( Owner ).Count == 0 );
		Check( "and doesn't stop other changes", Do( server, Owner, "blocks.add", text: "dynamite admin" ).Ok && server.Settings.Of( "sandbox.blocked" ) == "rpg, dynamite admin" );
		Check( "the rank after a name is no part of it", Do( server, Owner, "blocks.remove", text: "Dynamite admin" ).Ok && server.Settings.Of( "sandbox.blocked" ) == "rpg" );

		var tnt = BoxkeeperBlocks.PrefabNames( "entities/sents/dynamite.prefab" );
		Check( "a prefab from a spawn list", tnt.Contains( "dynamite" ) && tnt.Contains( "entities/sents/dynamite.prefab" ) && BoxkeeperBlocks.PrefabNames( null ).Count == 0 );
		Check( "a prefab of a mounted game", BoxkeeperBlocks.PrefabNames( "mount://hl2/entities/npcs/combine_soldier.prefab" ).Contains( "combine_soldier" ) );
	}

	/// <summary>What Sandbox really writes when someone saves a build.</summary>
	bool InRealBuild()
	{
		var tnt = GameObject.Clone( "entities/sents/dynamite.prefab" );
		var crate = Thing( null );
		var text = tnt.Serialize().ToJsonString() + crate.Serialize().ToJsonString();
		tnt.Destroy();
		crate.Destroy();
		var list = new Dictionary<string, string> { ["dynamite"] = "entities/sents/dynamite.prefab" };
		return BoxkeeperBlocks.InText( text, new List<string> { "dynamite" }, list ) != null && BoxkeeperBlocks.InText( text, new List<string> { Crate }, list ) != null
			&& BoxkeeperBlocks.InText( text, new List<string> { "thruster" }, list ) == null;
	}

	void Names()
	{
		var server = Make();
		var module = Module( server );
		var blocks = new BoxkeeperBlocks( module, new BoxkeeperProps( module ) );
		blocks.Register();
		var tools = BoxkeeperViews.Menu( server, User( Owner ), "blocked:tools" );
		var entities = BoxkeeperViews.Menu( server, User( Owner ), "blocked:entities" );
		bool Has( BoxkeeperMenuData page, string name ) => page.Table.Rows.Any( r => r.Title == name );
		Check( "tools", Has( tools, "remover" ) && Has( tools, "thruster" ) && Has( tools, "ballsocket" ) && Has( tools, "duplicator" ) && tools.Table.Rows.Count > 20 );
		Check( "weapons and entities", Has( entities, "rpg" ) && Has( entities, "dynamite" ) && Has( entities, "physgun" ) && Has( entities, "buggy" ) && entities.Table.Rows.Count > 30 );
		Check( "their tab", tools.Tabs.Any( t => t.Id == "blocked" ) && tools.Tabs.All( t => t.Id != "blocked:tools" ) && tools.Table.Back == "blocked" );

		var bench = new GameObject( false, "tools" );
		_things.Add( bench );
		var remover = bench.Components.Create<RemoverTool>( false );
		Do( server, Owner, "blocks.add", text: "remover moderator" );
		Check( "a tool", BoxkeeperBlocks.ToolName( remover ) == "remover" && blocks.WhyNotUse( Player, remover ) != null && blocks.WhyNotUse( Mod, remover ) == null && blocks.WhyNotUse( Player, null ) == null );

		Do( server, Owner, "blocks.add", text: "rpg moderator" );
		var held = GameObject.Clone( "weapons/rpg/rpg.prefab", new CloneConfig { StartEnabled = false } );
		_things.Add( held );
		Check( "a weapon", blocks.WhyNotHold( Player, held ) != null && blocks.WhyNotHold( Mod, held ) == null );
		Check( "a weapon's prefab", blocks.WhyNotHold( Player, GameObject.GetPrefab( "weapons/rpg/rpg.prefab" ) ) != null && blocks.WhyNotHold( Player, GameObject.GetPrefab( "weapons/crowbar/crowbar.prefab" ) ) == null );
	}

	void Kinds()
	{
		Check( "words", BoxkeeperLimits.Kind( "Thruster" ) == "thrusters" && BoxkeeperLimits.Kind( "entity" ) == "entities" && BoxkeeperLimits.Kind( "dynamite" ) == "dynamite" && BoxkeeperLimits.Kind( "x" ) == null && BoxkeeperLimits.Kind( null ) == null );
		string Of( ISpawner spawner ) => string.Join( ",", BoxkeeperLimits.KindsIn( spawner ) );
		Check( "dynamite is " + Of( new EntitySpawner( "entities/sents/dynamite.sent" ) ), Of( new EntitySpawner( "entities/sents/dynamite.sent" ) ) == "dynamite" );
		Check( "a lamp", Of( new EntitySpawner( "entities/sents/lights/spotlight.sent" ) ) == "lights" );
		Check( "someone to talk to", Of( new EntitySpawner( "entities/sents/npc/scientist.sent" ) ).Contains( "npcs" ) );
		Check( "a car", Of( new EntitySpawner( "vehicles/buggy/buggy.sent" ) ).Contains( "vehicles" ) );
		Check( "a chair", Of( new EntitySpawner( "entities/sents/chairs/toilet.sent" ) ) == "entities" );
		Check( "a crate and nothing", Of( new PropSpawner( Crate ) ) == "" && Of( null ) == "" );
		var named = BoxkeeperSandbox.NameOf( new EntitySpawner( "entities/sents/dynamite.sent" ) );
		Check( "a name for the log, " + named, named != "" && !named.StartsWith( "#" ) && BoxkeeperSandbox.NameOf( null ) == "something" );

		var bench = new GameObject( false, "tools" );
		_things.Add( bench );
		Check( "what tools place", BoxkeeperLimits.PlacedBy( bench.Components.Create<WeldTool>( false ) ) == "constraints" && BoxkeeperLimits.PlacedBy( bench.Components.Create<BalloonTool>( false ) ) == "balloons"
			&& BoxkeeperLimits.PlacedBy( bench.Components.Create<ButtonTool>( false ) ) == "entities" && BoxkeeperLimits.PlacedBy( bench.Components.Create<RemoverTool>( false ) ) == null && BoxkeeperLimits.PlacedBy( null ) == null );

		// Every kind but ours is one of Sandbox's.
		foreach ( var kind in BoxkeeperLimits.Kinds.Where( k => k != "props" ) ) Check( "Sandbox knows " + kind, BoxkeeperGameSettings.Read( "sandbox.limit." + kind ) != null );
		var known = ServerSettings.All.Select( s => s.Name ).Where( n => n.StartsWith( "sandbox.limit." ) ).ToList();
		var renamed = new[] { "props", "npcs", "builder", "dynamite", "entities" };
		foreach ( var language in BoxkeeperLanguages.All.Where( l => l != "en" ) )
			Check( "kinds in " + language, BoxkeeperLimits.Kinds.Where( k => !renamed.Contains( k ) ).All( k => BoxkeeperLanguages.Of( language ).Contains( "\"" + k + "\":" ) ) );
		Check( "and none is missing", known.All( n => BoxkeeperLimits.Kinds.Contains( n.Substring( 14 ) ) ) );

		var server = Make();
		var module = Module( server );
		new BoxkeeperLimits( module, new BoxkeeperProps( module ) ).Register();
		Check( "a limit", Do( server, Owner, "limit.set", rank: "player", name: "thruster", text: "5" ).Ok && server.Settings.Limit( "thrusters.player" ) == 5 );
		Check( "bad limits", !Do( server, Owner, "limit.set", rank: "king", name: "thruster", text: "5" ).Ok && !Do( server, Owner, "limit.set", rank: "player", name: "x", text: "5" ).Ok
			&& !Do( server, Owner, "limit.set", rank: "player", name: "thruster", text: "many" ).Ok && !Do( server, Admin, "limit.set", rank: "player", name: "thruster", text: "5" ).Ok );
		Check( "typed", new BoxkeeperChat( server ).Run( User( Owner ), "!limit moderator npcs 0" ).Ok && server.Settings.Limit( "npcs.moderator" ) == 0 );
		Check( "only what is set is listed", server.Settings.Describe().Count( d => d.Name.StartsWith( "limit.thrusters." ) ) == 1 && server.Settings.Describe().Any( d => d.Name == "limit.props.player" ) );
		Check( "its page", BoxkeeperViews.Menu( server, User( Owner ), "limits" ).Table.Rows.Any( r => r.Detail.Contains( ": 5. Sandbox: " ) ) );
	}

	void Speed()
	{
		var me = Connection.Local;
		if ( me == null ) return;
		var id = me.SteamId.ToString();
		var server = Make();
		var module = Module( server );
		var limits = new BoxkeeperLimits( module, new BoxkeeperProps( module ) );
		limits.Register();
		var none = new List<string>();
		server.Settings.Change( "sandbox.spawnspeed", "3" );
		for ( var i = 0; i < 2; i++ ) limits.Made( id );
		Check( "slow enough", limits.WhyNot( me, none ) == null );
		limits.Made( id );
		Check( "too fast", limits.WhyNot( me, none ) != null );
		server.Settings.Change( "sandbox.spawnspeed", "off" );
		Check( "any speed", limits.WhyNot( me, none ) == null );
		server.Settings.Change( "sandbox.spawnspeed", "3" );
		limits.Forget( id );
		Check( "forgotten", limits.WhyNot( me, none ) == null );
		Check( "bad speeds", server.Settings.Change( "sandbox.spawnspeed", "0" ) != null && server.Settings.Change( "sandbox.spawnspeed", "fast" ) != null );
		var rank = server.Ranks.Of( id ).Id;
		server.Settings.Change( "limit.wheels." + rank, "0" );
		Check( "none of a kind", limits.WhyNot( me, new List<string> { "wheels" } ) != null && limits.WhyNot( me, new List<string> { "lights" } ) == null );
	}

	void GameSettings()
	{
		var unknown = ServerSettings.All.Where( s => BoxkeeperGameSettings.Read( s.Name.ToLower() ) == null ).Select( s => s.Name ).ToList();
		Check( "every setting can be read, not " + string.Join( ", ", unknown ), unknown.Count == 0 );
		foreach ( var good in new[] { "0", "2.5", "850" } ) Check( "number " + good, BoxkeeperGameSettings.IsNumber( good ) );
		foreach ( var bad in new[] { "", "-1", "2,5", "1.2.3", ".5", "many", "9999999" } ) Check( "no number " + bad, !BoxkeeperGameSettings.IsNumber( bad ) );

		var server = Make();
		var game = new BoxkeeperGameSettings( Module( server ) );
		game.Register();
		new BoxkeeperProtection( Module( server ), null ).Register( game );
		Check( "protection isn't listed twice", server.Settings.Describe().All( d => d.Name != BoxkeeperGameSettings.Protection ) && BoxkeeperGameSettings.Read( BoxkeeperGameSettings.Protection ) == "on" );
		var pvp = server.Settings.Describe().Single( d => d.Name == "sandbox.allow.pvp" );
		Check( "names from Sandbox", !pvp.Title.StartsWith( "#" ) && pvp.Title != "" && pvp.Group.StartsWith( "Sandbox: " ) && !pvp.Group.Contains( "#" ) && pvp.Choices.Count == 2 );

		void Try( string name, string value )
		{
			var before = BoxkeeperGameSettings.Read( name );
			Check( name + " changes", server.Settings.Change( name, value ) == null && BoxkeeperGameSettings.Read( name ) == value && server.Settings.Of( name ) == value );
			game.Apply( name, before );
			Check( name + " was put back", BoxkeeperGameSettings.Read( name ) == before );
			game.Restore();
			Check( name + " is set again", BoxkeeperGameSettings.Read( name ) == value );
			server.Settings.Change( name, before );
		}
		Try( "sandbox.allow.pvp", "off" );
		Try( "sandbox.limit.wheels", "7" );
		Try( "sandbox.drive.sprint", "2.5" );
		Try( "sandbox.drive.physics", "Forced" );
		Check( "wrong values", server.Settings.Change( "sandbox.allow.pvp", "maybe" ) != null && server.Settings.Change( "sandbox.limit.wheels", "many" ) != null
			&& server.Settings.Change( "sandbox.drive.physics", "Nobody" ) != null && server.Settings.Change( "sandbox.gravity", "low" ) != null && server.Settings.Change( "sandbox.limit.wheels", "-1" ) == null );
		server.Settings.Change( "sandbox.limit.wheels", "50" );

		game.Heard( "sandbox.nothing", "1" );
		Check( "an unknown one isn't kept", !server.Settings.IsChanged( "sandbox.nothing" ) );
		game.Heard( BoxkeeperGameSettings.Protection, "True" );
		Check( "protection from Sandbox's menu", server.Settings.Of( "sandbox.protection" ) == "on" );
		Check( "its page", BoxkeeperViews.Menu( server, User( Owner ), "game" ).Table.Rows.Count >= 30 );
	}

	void Lag()
	{
		var server = Make();
		var module = Module( server );
		var lag = new BoxkeeperLag( module, new BoxkeeperProps( module ) );
		lag.Register();
		Check( "freezing at first", server.Settings.Of( "sandbox.lag" ) == "freeze" && server.Settings.Change( "sandbox.lag", "x" ) != null );
		for ( var i = 0; i < 20; i++ ) if ( lag.Count( 60, 1 ) ) Check( "fine", false );
		for ( var i = 0; i < 4; i++ ) Check( "not yet " + i, !lag.Count( 10, 1 ) );
		Check( "a good second", !lag.Count( 45, 1 ) && lag.Slow == 0 );
		for ( var i = 0; i < 4; i++ ) lag.Count( 10, 1 );
		Check( "five slow seconds", lag.Count( 10, 1 ) && lag.Slow == 0 );
		Check( "one long pause", !lag.Count( 0.1, 10 ) && !lag.Count( 60, 1 ) );
		Check( "ticks that take seconds", !lag.Count( 0.4, 2.5 ) && !lag.Count( 0.4, 2.5 ) && lag.Count( 0.4, 2.5 ) );
		var slower = new BoxkeeperLag( module, new BoxkeeperProps( module ) );
		for ( var i = 0; i < 10; i++ ) Check( "a server that is always this slow " + i, !slower.Count( 25, 1 ) );
	}

	void CommandsAndPages()
	{
		var server = BoxkeeperLink.Current();
		foreach ( var word in new[] { "owner", "block", "unblock", "limit", "strip", "hp", "jail", "unjail", "jailplace" } ) Check( "!" + word, server.Commands.FindWord( word ) != null );
		foreach ( var page in new[] { "props", "blocked", "limits", "game" } ) Check( "page " + page, server.Pages.Single( p => p.Id == page ).Build( new BoxkeeperActor { Kind = "console", Name = "x" } ).Rows.Count > 0 );
		Check( "nobody to strip", !Do( Characters(), Admin, "strip", Player ).Ok && !Do( Characters(), Admin, "hp", Player, "100" ).Ok );
		var character = Characters().Commands;
		var args = new BoxkeeperArgs { SteamId = Player, Name = "P", Text = "100" };
		Check( "no character", !character.Find( "strip" ).Run( User( Admin ), args ).Ok && !character.Find( "hp" ).Run( User( Admin ), args ).Ok );
		args.Text = "5000";
		Check( "too healthy", character.Find( "hp" ).Run( User( Admin ), args ).Message.Contains( "1000" ) );
		Check( "nothing to see", !server.Commands.Find( "props.owner" ).Run( User( Admin ), new BoxkeeperArgs() ).Ok );
	}

	static BoxkeeperServer Characters()
	{
		var server = Make();
		var character = new BoxkeeperCharacter( Module( server ) );
		character.Register();
		server.Jails.Add( new BoxkeeperPunishment { SteamId = Player, Name = "P", Reason = "x", At = 1, Until = 0 } );
		character.HoldJailed();
		return server;
	}

	// What Sandbox tells its addons, as it would for a player. The server stands in for one.

	GameObject _kept, _extra;

	void Events()
	{
		var me = Connection.Local;
		var sandbox = Scene.GetSystem<BoxkeeperSandbox>();
		if ( me == null ) return;
		sandbox.Carrying( new PlayerCarryEvent() );
		sandbox.Taking( new PlayerPickupEvent() );
		sandbox.Starting( new PlayerLoadoutEvent() );
		sandbox.Controlling( new ControlEvent() );
		var data = new Global.ISpawnEvents.SpawnData { Spawner = new PropSpawner( Crate ), Player = me };
		sandbox.Spawning( data );
		Check( "spawning is fine", !data.Cancelled );
		var fresh = Thing( null );
		sandbox.Spawned( new Global.ISpawnEvents.PostSpawnData { Spawner = data.Spawner, Player = me, Objects = new List<GameObject> { fresh, null } } );
		Check( "marked right away", BoxkeeperProps.MadeOf( fresh )?.SteamId == me.SteamId.ToString() );
		fresh.Destroy();

		_kept = Thing( null );
		_extra = Thing( null );
		Ownable.Set( _kept, me );
		Ownable.Set( _extra, me );
		var props = new BoxkeeperProps( Module( Make() ) );
		Check( "marked with its owner", props.Of( me.SteamId.ToString() ).Count == 2 && BoxkeeperProps.MadeOf( _kept ).Name == me.DisplayName );

		var bench = new GameObject( false, "tools" );
		_things.Add( bench );
		var tool = bench.Components.Create<RemoverTool>( false );
		var action = new IToolActionEvents.ActionData { Tool = tool, Input = ToolInput.Primary, Player = me };
		sandbox.Using( action );
		Check( "tools are fine", !action.Cancelled );
		sandbox.Used( new IToolActionEvents.PostActionData { Tool = tool, Input = ToolInput.Primary, Player = me } );

		var server = BoxkeeperLink.Current();
		server.Settings.Change( "limit.props." + server.Ranks.Of( me.SteamId.ToString() ).Id, "1" );
		foreach ( var thing in new[] { _kept, _extra } )
			sandbox.Spawned( new Global.ISpawnEvents.PostSpawnData { Spawner = data.Spawner, Player = me, Objects = new List<GameObject> { thing } } );
		var full = new Global.ISpawnEvents.SpawnData { Spawner = data.Spawner, Player = me };
		sandbox.Spawning( full );
		Check( "no more than the limit", full.Cancelled );
	}

	void TakenBack() => Check( "the newest thing over the limit is gone, the other stays", Connection.Local == null || (_kept.IsValid() && !_extra.IsValid()) );

	void Afterwards()
	{
		var server = BoxkeeperLink.Current();
		if ( Connection.Local != null ) server.Settings.Change( "limit.props." + server.Ranks.Of( Connection.Local.SteamId.ToString() ).Id, "off" );
		Check( "Sandbox's protection is on", BoxkeeperGameSettings.Read( BoxkeeperGameSettings.Protection ) == "on" );
	}
}
