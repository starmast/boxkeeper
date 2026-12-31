/// <summary>
/// Fills every list of a server to its limit, pretends that 128 people play, and measures what Boxkeeper does all the time. Real connections can't be
/// made up, so what only looks through those is measured with the few that there are.
/// </summary>
public static class BoxkeeperBusyTest
{
	const int Players = 128, Bans = 5000, Computers = 8000;

	/// <summary>
	/// The longest that one step may take, in milliseconds. A server has 16 for each tick, and the game needs most of them. This is more than what a step
	/// should take, because the computer that runs this may be slow.
	/// </summary>
	const double Longest = 15;

	static string Id( int i ) => "7656119796" + (1000000 + i);
	static string Computer( int i ) => i.ToString( "x32" );

	public static BoxkeeperServer Fill()
	{
		var s = new BoxkeeperServer();
		var by = new BoxkeeperActor { Kind = "user", SteamId = Id( 999999 ), Name = "Moe" };
		var now = BoxkeeperStore.Now();
		BoxkeeperPunishment Punish( int i ) => new BoxkeeperPunishment { SteamId = Id( i ), Name = "Player number " + i, Reason = "Broke everyone's builds and said that it was a joke", By = by, At = now, Until = i % 3 == 0 ? 0 : now + 86400 + i, Number = i, Changed = now };
		s.Bans.File().Entries.AddRange( Enumerable.Range( 10000, Bans ).Select( Punish ) );
		s.Gags.File().Entries.AddRange( Enumerable.Range( 64, 500 ).Select( Punish ) );
		s.Mutes.File().Entries.AddRange( Enumerable.Range( 32, 500 ).Select( Punish ) );
		s.Jails.File().Entries.AddRange( Enumerable.Range( 0, 40 ).Select( Punish ) );
		s.Ranks.Users().AddRange( Enumerable.Range( 100, 300 ).Select( i => new BoxkeeperRankedUser { SteamId = Id( i ), Name = "Player number " + i, Rank = "moderator" } ) );
		s.Ranks.Share( new BoxkeeperRankFile { Rev = 1, Users = Enumerable.Range( 90, 300 ).Select( i => new BoxkeeperRankedUser { SteamId = Id( i ), Name = "Player number " + i, Rank = "moderator" } ).ToList() } );
		s.Ranks.Earn( new BoxkeeperEarnedChange { Rev = 1, IsLast = true, Add = Enumerable.Range( 0, 5000 ).Select( i => new BoxkeeperEarned { SteamId = Id( i ), Rank = "regular" } ).ToList() } );
		for ( var i = 0; i < 1000; i++ ) s.Settings.Allow( Id( 50000 + i ), "Player number " + i );
		for ( var i = 0; i < 3000; i++ ) s.History.Add( i % 2 == 0 ? "warn" : "note", Id( i % 500 ), "Player number " + (i % 500), "Kept spawning props at the entrance", by, 0 );
		for ( var i = 0; i < 200; i++ ) s.Reports.Close( s.Reports.Open( by, Id( i ), "Player number " + i, "Blocks the door all the time" ), by, "Talked to them" );
		for ( var i = 0; i < 100; i++ ) s.Reports.Open( by, Id( i ), "Player number " + i, "Blocks the door all the time" );

		// Everyone has four IDs. Those who play now used the same computers as others who aren't banned, which is what takes the longest to rule out.
		for ( var i = Computers - 1; i >= 0; i-- ) s.Visits.Remember( Id( i / 4 ), "Player number " + (i / 4), Computer( i % 4000 ) );
		var shared = Enumerable.Range( 0, 5000 ).Select( i => new BoxkeeperComputer { Computer = Computer( 100000 + i ), SteamId = Id( 20000 + i ), Name = "Player number " + i } ).ToList();
		s.Visits.Share( new BoxkeeperNetwork { Salt = Computer( 1 ), Secret = Computer( 2 ), Rev = 1, Add = shared } );
		return s;
	}

	/// <returns>What took too long.</returns>
	public static List<string> Run( BoxkeeperServer s )
	{
		var slow = new List<string>();
		var players = Enumerable.Range( 0, Players ).Select( i => Id( i ) ).ToList();
		void Time( string what, Action step )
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
			if ( time > Longest ) slow.Add( what );
		}
		void Save( string what, object list ) => Time( "save " + what, () => BoxkeeperStore.SaveState( "busytest", JsonSerializer.Serialize( list, BoxkeeperStore.Options ) ) );
		void Page( string id, string who ) => Time( "menu: " + id, () => BoxkeeperViews.Translated( BoxkeeperViews.Menu( s, new BoxkeeperActor { Kind = "user", SteamId = who, Name = "Moe" }, id ) ) );

		Time( "look for people who get around a ban", () => { foreach ( var id in players ) s.Visits.BanBehind( id, null ); } );
		Time( "ranks for the panel", () => { foreach ( var id in players ) s.Ranks.Of( id ); } );
		Time( "flags for the panel", () => { foreach ( var id in players ) s.Flags( id ); } );
		Time( "warnings for the panel", () => { foreach ( var id in players ) s.History.Warnings( id, 30 ); } );
		Time( "who may see a message to staff", () => { foreach ( var id in players ) s.Ranks.Has( id, "boxkeeper.staff" ); } );
		Time( "who is muted", () => { foreach ( var id in players ) s.Mutes.Find( id ); } );
		Time( "keep people in jail", s.HoldJailed );
		Time( "find what ended", () => { s.Bans.TakeEnded(); s.Gags.TakeEnded(); s.Mutes.TakeEnded(); s.Jails.TakeEnded(); s.Ranks.TakeEnded(); } );
		Time( "what this server can do", () => JsonSerializer.Serialize( BoxkeeperAbout.Describe( s ), BoxkeeperStore.Options ) );
		Time( "find a connection, for everyone", () => { foreach ( var id in players ) BoxkeeperPlayers.Online( id ); } );
		FindBodies( Time );
		Time( "remember a computer", () => s.Visits.Remember( Id( 5 ), "Player number 5", Computer( 5 ) ) );
		Time( "a chat message", () => s.WhyNotWrite( Id( 5 ), "does anyone want to build a bridge with me?" ) );
		Save( "bans", s.Bans.File() );
		Save( "history", s.History.File() );
		Save( "computers", s.Visits.File() );
		var here = players.Select( id => new BoxkeeperOnlinePlayer { SteamId = id, Name = "A player with a longer name", Rank = "player", Ping = 40, JoinedAt = BoxkeeperStore.Now(), Flags = new() { "gagged" } } ).ToList();
		Save( "who is here", new BoxkeeperSnapshot { Players = here } );
		Save( "ranks for playing", s.Ranks.EarnedFile() );
		foreach ( var page in new[] { "players", "reports", "bans", "log", "settings", "players:" + Id( 5 ) } ) Page( page, "76561197960265721" );
		foreach ( var end in new[] { ".msg", ".bak" } ) FileSystem.Data.DeleteFile( BoxkeeperStore.Root + "/state/busytest" + end );
		return slow;
	}

	/// <summary>
	/// Looks for the character of everyone who plays, as the AFK module does each second. The only connection is the server's own. It has no character here,
	/// so each time is as long as for the last one in the list.
	/// </summary>
	static void FindBodies( Action<string, Action> time )
	{
		var me = Connection.Local;
		if ( me == null ) return;
		var bodies = new List<GameObject>();
		for ( var i = 0; i < Players; i++ )
		{
			var body = new GameObject( true, "body" );
			body.WorldPosition = new Vector3( i * 100, 0, 12000 );
			body.AddComponent<PlayerController>();
			bodies.Add( body );
		}
		time( "find a body, for everyone", () => { for ( var i = 0; i < Players; i++ ) BoxkeeperPlayers.Body( me ); } );
		foreach ( var body in bodies ) body.Destroy();
	}
}
