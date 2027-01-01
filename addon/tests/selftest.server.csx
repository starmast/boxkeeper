/// <summary>
/// Checks that run inside a real server. See CONTRIBUTING.md for how to run it. It is never part of the published addon.
/// Script methods are only compiled when first called, so these checks call everything they can.
/// </summary>
public sealed class BoxkeeperSelfTest : GameObjectSystem
{
	const string Owner = "76561197960265721", Admin = "76561197960265722", Mod = "76561197960265723", Player = "76561197960265724", Stranger = "76561197960265725";

	int _frame;
	int _passed;
	int _failed;
	bool _finished;
	BoxkeeperServer _busy;

	public BoxkeeperSelfTest( Scene scene ) : base( scene ) { Listen( GameObjectSystem.Stage.StartUpdate, 9, Tick, "BoxkeeperSelfTest" ); }

	void Tick()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		_frame++;
		if ( _frame == 31 ) CallEndless();
		if ( _frame == 32 ) Section( "a module that never comes back", AfterEndless );
		if ( _frame == 33 ) Section( "filling a busy server", () => _busy = BoxkeeperBusyTest.Fill() );
		if ( _frame == 34 ) Section( "a busy server", Busy );
		if ( _frame >= 35 && !_finished && ((Networking.IsDedicatedServer && Networking.MaxPlayers > 0) || _frame > 1000) ) Finish();
		if ( _frame != 30 ) return;
		Section( "frame", Frame );
		Section( "samples", Samples );
		Section( "saved files", SavedFiles );
		Section( "debug file", DebugFile );
		Section( "live connection", Live );
		Section( "lists from older versions", Baselines );
		Section( "events", Events );
		Section( "text", Text );
		Section( "ranks", Ranks );
		Section( "commands", Commands );
		Section( "the server's console", ServerConsole );
		Section( "moderation", Moderation );
		Section( "someone else's ban", OthersBans );
		Section( "longest ban", LongestBan );
		Section( "languages", Languages );
		Section( "warnings", Warnings );
		Section( "temporary ranks", TemporaryRanks );
		Section( "changing ranks", ChangingRanks );
		Section( "shared punishments", SharedPunishments );
		Section( "shared staff", SharedStaff );
		Section( "ranks for playing", EarnedRanks );
		Section( "keys", Keys );
		Section( "about", About );
		Section( "reports", Reports );
		Section( "settings", Settings );
		Section( "settings that modules add", OwnSettings );
		Section( "jail", Jail );
		Section( "chat", Chat );
		Section( "menu", Menu );
		Section( "refusals", Refusals );
		Section( "computers", Computers );
		Section( "shared computers", SharedComputers );
		Section( "logs", Logs );
		Section( "deleting logs", DeletingLogs );
		Section( "reasons", Reasons );
		Section( "gag rule", GagRule );
		Section( "what banned players read", BanNotices );
		Section( "changing bans", ChangingBans );
		Section( "private messages", PrivateMessages );
		Section( "recently left", RecentlyLeft );
		Section( "modules", Modules );
		Section( "included modules", IncludedModules );
	}

	void Busy()
	{
		var slow = BoxkeeperBusyTest.Run( _busy );
		Check( "quick enough, but not: " + string.Join( ", ", slow ), slow.Count == 0 );
	}

	/// <summary>The last check has to wait until players could join.</summary>
	void Finish()
	{
		_finished = true;
		Section( "the server's own copy", OwnCopy );
		Section( "reserved places", ReservedPlaces );
		Log.Info( "[selftest] finished: " + _passed + " passed, " + _failed + " failed" );
	}

	/// <summary>People who join get the server's copy of the world, so it may not silence or hide anyone in there.</summary>
	void OwnCopy()
	{
		BoxkeeperClient.Mutes( Player );
		BoxkeeperClient.Hide( Player );
		Check( "it mutes nobody", BoxkeeperClient.Now().Muted.Count == 0 );
		Check( "it hides nobody", BoxkeeperClient.Now().Hidden.Count == 0 );
	}

	/// <summary>This one has to wait too, because the server doesn't know at first how many places it has.</summary>
	void ReservedPlaces()
	{
		var s = Make();
		for ( var count = s.Modules.Reload(); count > 0; count-- ) s.Modules.Tick();
		string WhyNot( int places )
		{
			s.Settings.Change( "slots.places", places.ToString() );
			return s.Modules.WhyNotJoin( null );
		}
		Check( "a free place", WhyNot( 1 ) == null );
		Check( "only reserved ones", WhyNot( 256 ) == "The last places are kept for staff and supporters." );
		Check( "a permission for ranks", BoxkeeperAbout.Describe( s ).Permissions.Any( p => p.Name == "slots.use" && p.Help.StartsWith( "Join" ) ) );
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

	void Frame()
	{
		var small = "{\"name\":\"Zoë 日本 🎮\"}";
		foreach ( var body in new[] { small, "[" + string.Join( ",", Enumerable.Repeat( small, 500 ) ) + "]" } )
		{
			var file = BoxkeeperFrame.Encode( body );
			Check( "round trip " + body.Length, BoxkeeperFrame.Decode( file ) == body );
			Check( "version " + body.Length, BoxkeeperFrame.VersionOf( file ) == BoxkeeperFrame.Version );
			Check( "cut short " + body.Length, BoxkeeperFrame.Decode( file.Take( file.Length - 1 ).ToArray() ) == null );
			Check( "smaller when long " + body.Length, body == small || file.Length < body.Length / 10 );
		}
		Check( "empty", BoxkeeperFrame.Decode( new byte[0] ) == null && BoxkeeperFrame.VersionOf( new byte[0] ) == null );
	}

	void Samples()
	{
		var index = JsonDocument.Parse( FileSystem.Data.ReadAllText( "boxkeeper-samples/index.json" ) ).RootElement;
		var now = index.GetProperty( "now" ).GetInt64();
		foreach ( var sample in index.GetProperty( "samples" ).EnumerateArray() )
		{
			var file = sample.GetProperty( "file" ).GetString();
			var contents = BoxkeeperStore.ReadBytes( "boxkeeper-samples/" + file );
			var body = BoxkeeperFrame.Decode( contents );
			var version = BoxkeeperFrame.VersionOf( contents ) ?? BoxkeeperFrame.Version;
			var command = body == null ? null : BoxkeeperBridge.Understand( body, now, out var problem );
			var got = version > BoxkeeperFrame.Version ? "newer" : version < BoxkeeperFrame.Version ? "older" : body == null ? "retry" : command == null ? "reject" : command.Expires < now ? "expired" : "accept";
			Check( "sample " + file + " gave " + got, got == sample.GetProperty( "expect" ).GetString() );
			if ( file == "ban.msg" && command != null )
				Check( "sample text", command.Args.Name == "Zoë 日本 🎮" && command.Args.Reason.Contains( "\"hi\"" ) && command.Args.Minutes == 2880 );
		}
	}

	void SavedFiles()
	{
		const string Path = "boxkeeper/state/selftest.msg";
		var good = BoxkeeperFrame.Encode( "{}" );
		var newer = good.ToArray();
		newer[9] = (byte)'2';
		try
		{
			FileSystem.Data.WriteAllBytes( Path, newer );
			var refused = "";
			try { BoxkeeperStore.RefuseNewer(); }
			catch ( Exception e ) { refused = e.Message; }
			Check( "a newer list is refused", refused.Contains( "selftest" ) && refused.Contains( "newer version" ) );
			Check( "a newer list is left alone", BoxkeeperStore.ReadBytes( Path ).SequenceEqual( newer ) );

			var damaged = good.Take( good.Length - 1 ).ToArray();
			FileSystem.Data.WriteAllBytes( Path, damaged );
			BoxkeeperStore.RefuseNewer();
			Check( "a damaged list isn't loaded", !BoxkeeperStore.LoadState( "selftest", _ => true ) );
			Check( "a damaged list is reported", BoxkeeperStore.Lost.Count == 1 && BoxkeeperStore.Lost[0].Contains( "selftest" ) );
			var kept = FileSystem.Data.FindFile( "boxkeeper/state", "selftest-damaged-*" ).ToList();
			Check( "a damaged list is kept", kept.Count == 1 && BoxkeeperStore.ReadBytes( "boxkeeper/state/" + kept[0] ).SequenceEqual( damaged ) );

			BoxkeeperStore.SaveState( "selftest", "{}" );
			FileSystem.Data.WriteAllBytes( Path, damaged );
			Check( "the backup is used", BoxkeeperStore.LoadState( "selftest", json => json == "{}" ) );
		}
		finally
		{
			BoxkeeperStore.Lost.Clear();
			foreach ( var file in FileSystem.Data.FindFile( "boxkeeper/state", "selftest*" ).ToList() ) FileSystem.Data.DeleteFile( "boxkeeper/state/" + file );
		}
	}

	/// <summary>Works the same with and without the plugin. tools/test-addon.sh knows which of them it is, and looks at the line this writes.</summary>
	void Live()
	{
		Log.Info( "[selftest] live connection: " + BoxkeeperLive.State() );
		BoxkeeperLive.TakeWake();
		Check( "nothing wakes it", !BoxkeeperLive.TakeWake() );
		var bridge = new BoxkeeperBridge();
		Check( "nothing is waiting", !bridge.IsWaiting );
		bridge.Note( "chat", null, "1", "Sam", "hello" );
		Check( "chat can wait", !bridge.IsWaiting );
		bridge.Emit( new BoxkeeperEvent { Type = "test" } );
		Check( "an event is waiting", bridge.IsWaiting );
		foreach ( var sent in new[] { "snapshot.msg", "about.msg", "state/bans.msg", "state/settings.msg", BoxkeeperBridge.EventPath( "a", 1 ) } )
			Check( sent + " is sent", BoxkeeperLive.IsPushed( sent ) );
		foreach ( var kept in new[] { "state/handled.msg", "state/computers.msg", "state/shared.msg", "state/bans.bak", "state/module-x.msg", "events/last.bak", "debug.msg", "link.json", "inbox/1-a.msg" } )
			Check( kept + " stays here", !BoxkeeperLive.IsPushed( kept ) );
		BoxkeeperStore.SaveState( "selftest", "{}" );
		FileSystem.Data.DeleteFile( "boxkeeper/state/selftest.msg" );
		FileSystem.Data.DeleteFile( "boxkeeper/state/selftest.bak" );
	}

	/// <summary>What the owner can add to a bug report, also after a crash.</summary>
	void DebugFile()
	{
		const string Path = "boxkeeper/debug.txt", Memory = "boxkeeper/debug.msg";
		var real = FileSystem.Data.FileExists( Memory ) ? BoxkeeperStore.ReadBytes( Memory ) : null;
		try
		{
			Check( "it is there without anyone asking", FileSystem.Data.FileExists( Path ) && FileSystem.Data.ReadAllText( Path ).Contains( "Boxkeeper: " + BoxkeeperHost.Version ) );
			if ( real != null ) FileSystem.Data.DeleteFile( Memory );

			var s = Make();
			var log = new BoxkeeperDebugLog();
			Check( "a problem from before the start", log.Add( "Too early" ) );
			log.Start();
			Check( "a new problem is said", log.Add( "Something broke for " + Player + " at 203.0.113.7, see https://example.com/x?y=1" ) );
			Check( "the same one isn't said again", !log.Add( "Something broke for " + Player + " at 203.0.113.7, see https://example.com/x?y=1" ) );
			log.SaveIfNeeded( s );
			var text = FileSystem.Data.ReadAllText( Path );
			Check( "both are written down", text.Contains( "Too early" ) && text.Contains( "Something broke for [Steam ID] at [IP], see [address] (2 times since " ) );
			Check( "the modules, settings and lists", text.Contains( "Modules:\n- " ) && text.Contains( "- whitelist: " ) && text.Contains( "Saved files:\n- " ) && !text.Contains( "unknown, because of" ) );

			Check( "an address for appeals", s.Settings.Change( "appeal", "discord.gg/abc" ) == null && !log.Text( s ).Contains( "discord.gg" ) && log.Text( s ).Contains( "- appeal: (set)" ) );
			s.Bridge.Emit( new BoxkeeperEvent { Type = "ban.add", SteamId = Player, Name = "Sam", Message = "Alex banned Sam for spam." } );
			Check( "what happened, but not to whom", log.Text( s ).Contains( "  ban.add" ) && !log.Text( s ).Contains( "Sam" ) );

			FileSystem.Data.DeleteFile( Path );
			log.SaveIfNeeded( s );
			Check( "nothing new isn't written", !FileSystem.Data.FileExists( Path ) );

			// The next start of the server, on which Boxkeeper itself doesn't come up. The last run went on for a while.
			BoxkeeperStore.Write( "snapshot.msg", JsonSerializer.Serialize( new BoxkeeperSnapshot { At = BoxkeeperStore.Now() + 95 }, BoxkeeperStore.Options ) );
			var next = new BoxkeeperDebugLog();
			next.Start();
			next.Add( "The saved data comes from a newer version" );
			next.SaveIfNeeded( null );
			text = FileSystem.Data.ReadAllText( Path );
			Check( "the last run's problems", text.Contains( "Something broke for [Steam ID]" ) && text.Contains( "comes from a newer version" ) && text.Contains( "Boxkeeper couldn't start" ) );
			Check( "both starts", text.Split( "\n" ).Count( l => l.Contains( "Boxkeeper " + BoxkeeperHost.Version + ", " + Game.Ident ) ) == 2 && text.Contains( ", last sign of life after 9" ) && text.Contains( ", running for " ) );

			for ( var i = 0; i < 50; i++ ) next.Add( "Problem " + i );
			Check( "it stays small", next.Text( null ).Split( "\n" ).Count( l => l.Contains( "  Problem " ) ) == 30 );

			FileSystem.Data.WriteAllText( Memory, "BOXKEEPER1 json 00\n{" );
			var damaged = new BoxkeeperDebugLog();
			damaged.Start();
			Check( "a damaged one", damaged.Text( null ).Contains( "What went wrong lately:\n- none" ) );

			var answer = s.Commands.Run( new BoxkeeperCommand { Actor = User( Owner ), Type = "debug", Args = new BoxkeeperArgs() } );
			Check( "the command says where", answer.Ok && answer.Message.Contains( "data/" + Game.Ident.Replace( '.', '/' ) + "/" + Path ) );
			Check( "only for who may change settings", !s.Commands.Run( new BoxkeeperCommand { Actor = User( Player ), Type = "debug", Args = new BoxkeeperArgs() } ).Ok );
			Check( "the menu has it", BoxkeeperViews.Menu( s, User( Owner ), "settings" ).Table.Buttons.Any( b => b.Request.Type == "debug" ) );
		}
		finally
		{
			if ( real != null ) FileSystem.Data.WriteAllBytes( Memory, real );
		}
	}

	/// <summary>Everyone who updates brings their lists along.</summary>
	void Baselines()
	{
		BoxkeeperBaselineTest.With( null, () =>
		{
			BoxkeeperBaselineTest.Use( new BoxkeeperServer(), 0 );
			BoxkeeperBaselineTest.Keep();
		} );
		foreach ( var version in BoxkeeperBaselineTest.Versions() )
			BoxkeeperBaselineTest.With( version, () =>
			{
				string Id( int i ) => BoxkeeperBaselineTest.Id( 0, i );
				var s = new BoxkeeperServer();
				Check( version + ": every list can be read", BoxkeeperStore.Lost.Count == 0 );
				Check( version + ": punishments", s.Bans.Find( Id( 1 ) ) != null && s.Bans.Find( Id( 2 ) ) != null && s.Bans.Find( Id( 3 ) ) == null && s.Bans.Find( Id( 4 ) ).Locked && s.Jails.Find( Id( 1 ) ) != null );
				Check( version + ": ranks", s.Ranks.Of( Id( 0 ) ).Id == "moderator" && s.Ranks.Of( Id( 5 ) ).Id == "admin" && s.Ranks.Of( Id( 6 ) ).Id == "team" && s.Ranks.Of( Id( 7 ) ).Id == "regular" );
				Check( version + ": settings", s.Settings.Whitelist && s.Settings.IsAllowed( Id( 8 ) ) && s.Settings.MenuKey == "F9" );
				Check( version + ": what a module kept", new BoxkeeperModule( s, "example", "example." ).Load() == "Kept \"text\"" );

				BoxkeeperBaselineTest.Use( s, 1 );
				var missing = BoxkeeperBaselineTest.Missing( version );
				Check( version + ": all of it is still there, but not: " + string.Join( ", ", missing ), missing.Count == 0 );
				Check( version + ": what was added too", new BoxkeeperServer().Bans.Find( BoxkeeperBaselineTest.Id( 1, 1 ) ) != null );
			} );
	}

	void Events()
	{
		var bridge = new BoxkeeperBridge();
		Check( "a new run", bridge.Epoch.Length == 21 && bridge.Seq == 0 && bridge.Epoch != BoxkeeperLink.Current().Bridge.Epoch );
		Check( "file names", BoxkeeperBridge.EventPath( "x", 1 ) == "events/x-000000.msg" && BoxkeeperBridge.EventPath( "x", 100 ) == "events/x-000000.msg" && BoxkeeperBridge.EventPath( "x", 101 ) == "events/x-000001.msg" );
		Check( "command ids", BoxkeeperBridge.IdIn( "1798400000000-sample0001.msg" ) == "sample0001" && BoxkeeperBridge.IdIn( "../x.msg" ) == null );
		Check( "versions of commands", BoxkeeperBridge.WrongVersion( null ) == null && BoxkeeperBridge.WrongVersion( BoxkeeperFrame.Version ) == null
			&& BoxkeeperBridge.WrongVersion( BoxkeeperFrame.Version + 1 ).Contains( "Update the addon" ) && BoxkeeperBridge.WrongVersion( 0 ).Contains( "Update the panel" ) );
		try
		{
			foreach ( var count in new[] { 1, 98, 1, 1, 150 } )
			{
				for ( var i = 0; i < count; i++ ) bridge.Emit( new BoxkeeperEvent { Type = "selftest", Message = "Event " + (bridge.Seq + 1 + i) } );
				bridge.Flush();
			}
			Check( "all are written", bridge.Seq == 251 );
			var read = new List<BoxkeeperEvent>();
			for ( var seq = 1; seq <= 251; seq += 100 )
			{
				var file = JsonSerializer.Deserialize<BoxkeeperEventFile>( BoxkeeperFrame.Decode( BoxkeeperStore.ReadBytes( "boxkeeper/" + BoxkeeperBridge.EventPath( bridge.Epoch, seq ) ) ), BoxkeeperStore.Options );
				Check( "file from " + seq, file.Epoch == bridge.Epoch && file.Events.Count == Math.Min( 100, 252 - seq ) && file.Events[0].Seq == seq );
				read.AddRange( file.Events );
			}
			Check( "in order, each once", read.Select( e => e.Seq ).SequenceEqual( Enumerable.Range( 1, 251 ).Select( i => (long)i ) ) && read.All( e => e.Message == "Event " + e.Seq ) );
			var after = new BoxkeeperBridge().Recent;
			Check( "the log after a restart", after.Count == 100 && after[0].Message == "Event 152" && after[99].Message == "Event 251" );

			// The server ended while it was writing the newest file.
			var newest = "boxkeeper/" + BoxkeeperBridge.EventPath( bridge.Epoch, 251 );
			var whole = BoxkeeperStore.ReadBytes( newest );
			foreach ( var length in new[] { 0, 40, whole.Length - 1 } )
			{
				FileSystem.Data.WriteAllBytes( newest, whole.Take( length ).ToArray() );
				after = new BoxkeeperBridge().Recent;
				Check( "put right after " + length + " bytes", BoxkeeperStore.ReadBytes( newest ).SequenceEqual( whole ) && after[99].Message == "Event 251" );
			}
			FileSystem.Data.DeleteFile( newest );
			new BoxkeeperBridge();
			Check( "a deleted file stays away", !FileSystem.Data.FileExists( newest ) );
		}
		finally
		{
			foreach ( var file in FileSystem.Data.FindFile( "boxkeeper/events", bridge.Epoch + "*" ).ToList() ) FileSystem.Data.DeleteFile( "boxkeeper/events/" + file );
		}
	}

	void Text()
	{
		Check( "30m", BoxkeeperText.ParseMinutes( "30m" ) == 30 );
		Check( "2h", BoxkeeperText.ParseMinutes( "2H" ) == 120 );
		Check( "2w", BoxkeeperText.ParseMinutes( "2w" ) == 20160 );
		Check( "perm", BoxkeeperText.ParseMinutes( "perm" ) == 0 );
		foreach ( var bad in new[] { "", "d", "-1d", "1.5h", "0d", "spam", "99999w", null } )
			Check( "bad length " + bad, BoxkeeperText.ParseMinutes( bad ) == -1 );
		foreach ( var text in new[] { "perm", "30m", "2h", "1d", "2w" } )
			Check( "short " + text, BoxkeeperText.Short( BoxkeeperText.ParseMinutes( text ) ) == text );
		Check( "2 days", BoxkeeperText.Length( 2 * 86400 ) == "2 days" && BoxkeeperText.Length( 5400 + 1 ) == "2 hours" && BoxkeeperText.Length( 2 * 86400 - 1 ) == "2 days" );
		Check( "steam id", BoxkeeperText.IsSteamId( Owner ) && !BoxkeeperText.IsSteamId( "7656119796026572x" ) && !BoxkeeperText.IsSteamId( "123" ) );

		const string Newer = "76561200000012345"; // Steam runs out of numbers that start with 7656119.
		Check( "a higher steam id", BoxkeeperText.IsSteamId( Newer ) && BoxkeeperText.IsSteamId( "76561202255233023" ) && !BoxkeeperText.IsSteamId( "76561210000000000" ) );
		var s = Make();
		Check( "a ban with one", Do( s, User( Mod ), "ban", Newer, 60, "Spam" ).Ok && s.Bans.Find( Newer ) != null && Do( s, User( Admin ), "unban", Newer ).Ok && s.Bans.Find( Newer ) == null );
		s.Ranks.Set( Newer, "N", "admin", 0 );
		Check( "a rank with one", Do( s, User( Newer ), "ban", Player, 60, "Spam" ).Ok );
		Check( "hidden in the debug file", BoxkeeperDebugLog.Hide( "for " + Newer + " and " + Player ) == "for [Steam ID] and [Steam ID]" );
		Check( "clean", BoxkeeperText.Clean( " a\nb ", 10 ) == "a b" && BoxkeeperText.Clean( "abcdef", 3 ) == "abc" );
		Check( "split", string.Join( "|", BoxkeeperChat.Split( "!ban \"two words\"  2d x" ) ) == "!ban|two words|2d|x" );
	}

	/// <summary>Real rules, but never saved or sent, because nothing calls Save or Flush on it.</summary>
	static BoxkeeperServer Make()
	{
		var server = new BoxkeeperServer();
		server.Ranks.Set( Owner, "O", "owner", 0 );
		server.Ranks.Set( Admin, "A", "admin", 0 );
		server.Ranks.Set( Mod, "M", "moderator", 0 );
		return server;
	}

	static BoxkeeperActor User( string id ) => new BoxkeeperActor { Kind = "user", SteamId = id, Name = "Test" };
	static BoxkeeperActor Panel() => new BoxkeeperActor { Kind = "console", Name = "Panel" };

	static BoxkeeperResult Order( BoxkeeperServer server, BoxkeeperActor actor, string type, BoxkeeperArgs args ) => server.Commands.Run( new BoxkeeperCommand { Actor = actor, Type = type, Args = args } );

	static BoxkeeperResult Do( BoxkeeperServer server, BoxkeeperActor actor, string type, string id, long minutes = 0, string text = null, string rank = null, long number = 0 ) =>
		server.Commands.Run( new BoxkeeperCommand { Actor = actor, Type = type, Args = new BoxkeeperArgs { SteamId = id, Name = "P", Minutes = minutes, Reason = text, Text = text, Rank = rank, Number = number } } );

	void Ranks()
	{
		var ranks = Make().Ranks;
		Check( "owner has all", ranks.Has( Owner, "anything" ) );
		Check( "admin inherits", ranks.Has( Admin, "boxkeeper.ban" ) && ranks.Has( Admin, "boxkeeper.unban" ) );
		Check( "mod limits", ranks.Has( Mod, "boxkeeper.ban" ) && !ranks.Has( Mod, "boxkeeper.unban" ) && !ranks.Has( Mod, "boxkeeper.ranks" ) );
		Check( "player none", !ranks.Has( Player, "boxkeeper.kick" ) && !ranks.Has( Player, "panel.access" ) );
	}

	void Commands()
	{
		var s = Make();
		Check( "mod can't ban admin", !Do( s, User( Mod ), "ban", Admin ).Ok && s.Bans.Find( Admin ) == null );
		Check( "admin can't ban admin", !Do( s, User( Admin ), "ban", Admin ).Ok );
		Check( "player can't ban", !Do( s, User( Player ), "ban", Mod ).Ok );
		Check( "unknown actor", !Do( s, new BoxkeeperActor { Kind = "root", SteamId = Owner }, "ban", Player ).Ok );
		Check( "missing actor id", !Do( s, new BoxkeeperActor { Kind = "user" }, "ban", Player ).Ok );
		Check( "actor without a kind", !Do( s, new BoxkeeperActor { Kind = null, SteamId = Owner }, "ban", Player ).Ok );
		Check( "bad target", !Do( s, Panel(), "ban", "123" ).Ok );
		Check( "unknown command", !Do( s, Panel(), "explode", Player ).Ok );
		Check( "kick offline", !Do( s, Panel(), "kick", Mod ).Ok );
		Check( "goto offline", !Do( s, Panel(), "goto", Mod ).Ok );
		Check( "everyone can report a mod", Do( s, User( Player ), "report", Mod, text: "x" ).Ok );
		foreach ( var command in s.Commands.All() )
		{
			// Every command must refuse a plain player, except the few that are for everyone.
			var open = command.Permission == null && !command.OnlyPanel;
			Check( command.Type + " is for staff", open == new[] { "report", "help", "menu", "pm", "pm.reply" }.Contains( command.Type ) );
			Check( command.Type + " has help", !string.IsNullOrEmpty( command.Help ) && command.Usage() != "" );
			if ( !open ) Check( command.Type + " refuses a player", !Do( s, User( Player ), command.Type, "76561197960265799", text: "x", rank: "player", number: 1 ).Ok );
		}
	}

	void Moderation()
	{
		var s = Make();
		Check( "negative length", !Do( s, Panel(), "ban", Player, -5 ).Ok );
		Check( "mod bans player", Do( s, User( Mod ), "ban", Player, 60, " " ).Ok && s.Bans.Find( Player ).Reason == "No reason given" );
		Check( "mod can't unban", !Do( s, User( Mod ), "unban", Player ).Ok && s.Bans.Find( Player ) != null );
		Check( "admin unbans", Do( s, User( Admin ), "unban", Player ).Ok && s.Bans.Find( Player ) == null );
		Check( "unban twice", !Do( s, User( Admin ), "unban", Player ).Ok );

		s.Bans.Add( new BoxkeeperPunishment { SteamId = Player, Name = "P", Reason = "x", At = 1, Until = 2 } );
		Check( "ended ban", s.Bans.Find( Player ) == null && s.Bans.TakeEnded().Count == 1 );
		void Until( string id, int seconds ) => s.Bans.Add( new BoxkeeperPunishment { SteamId = id, Name = "P", Reason = "x", At = 1, Until = BoxkeeperStore.Now() + seconds } );
		Until( Stranger, 5000 );
		Check( "nothing ended yet", s.Bans.TakeEnded().Count == 0 && s.Bans.TakeEnded().Count == 0 );
		Until( Player, -1 );
		Check( "the first one that ends", s.Bans.TakeEnded().Single().SteamId == Player && s.Bans.Find( Stranger ) != null );
		s.Bans.Remove( Stranger );
		Check( "notice", BoxkeeperPunishments.BanNotice( new BoxkeeperPunishment { Reason = new string( 'x', 200 ) }, null ).StartsWith( "Banned for good" ) );

		Check( "gag", Do( s, User( Mod ), "gag", Player, 10, "x" ).Ok && s.Flags( Player ).Contains( "gagged" ) );
		Check( "ungag", Do( s, User( Mod ), "ungag", Player ).Ok && s.Flags( Player ).Count == 0 );
		Check( "mute", Do( s, User( Mod ), "mute", Player, 0, "x" ).Ok && s.Flags( Player ).Contains( "muted" ) );
		Check( "unmute", Do( s, User( Mod ), "unmute", Player ).Ok && s.Mutes.Find( Player ) == null );
		Check( "note", Do( s, User( Mod ), "note", Player, text: "watch them" ).Ok && s.History.Of( Player )[0].Type == "note" );
		Check( "empty note", !Do( s, User( Mod ), "note", Player, text: " " ).Ok );
		Check( "history", Do( s, User( Mod ), "history", Player ).Message.Contains( "watch them" ) );
		Do( s, User( Mod ), "warn", Player, text: "a mistake" );
		Check( "mod removes their own", Do( s, User( Mod ), "record.remove", null, number: s.History.Of( Player )[0].Number ).Ok && s.History.Warnings( Player, 30 ) == 0 );
		Do( s, User( Admin ), "note", Player, text: "watch them" );
		var note = s.History.Of( Player )[0].Number;
		Check( "mod can't remove an admin's", !Do( s, User( Mod ), "record.remove", null, number: note ).Ok && s.History.Find( note ) != null );
		bool HasRemove( string id ) => BoxkeeperViews.Menu( s, User( id ), "players:" + Player ).Table.Rows.Single( r => r.Detail.StartsWith( "#" + note + " " ) ).Buttons.Count == 1;
		Check( "nor sees the button", !HasRemove( Mod ) && HasRemove( Admin ) );
		var said = s.Bridge.Recent.Count;
		Check( "admin removes", Do( s, User( Admin ), "record.remove", null, number: note ).Ok && s.History.Find( note ) == null );
		Check( "the log doesn't repeat the note", s.Bridge.Recent.Count == Math.Min( 100, said + 1 ) && s.Bridge.Recent.Last().Type == "record.remove"
			&& !s.Bridge.Recent.Last().Message.Contains( "watch them" ) && s.Bridge.Recent.Last().Reason == null );
		var ban = s.History.Of( Player ).First( r => r.Type == "ban" ).Number;
		Check( "a ban stays in history", !Do( s, User( Owner ), "record.remove", null, number: ban ).Ok );

		Check( "admin can't make admin", !Do( s, User( Admin ), "rank.set", Player, rank: "admin" ).Ok );
		Check( "admin makes mod", Do( s, User( Admin ), "rank.set", Player, rank: "moderator" ).Ok && s.Ranks.Of( Player ).Id == "moderator" );
		Check( "admin can't demote self", !Do( s, User( Admin ), "rank.set", Admin, rank: "player" ).Ok );
		Check( "no such rank", !Do( s, Panel(), "rank.set", Player, rank: "king" ).Ok && !Do( s, Panel(), "rank.set", Player ).Ok );
		Check( "console makes owner", Do( s, Panel(), "rank.set", Player, rank: "owner" ).Ok );
	}

	void OthersBans()
	{
		var s = Make();
		s.Settings.Change( "limit.ban.moderator", "off" );
		long Left() => s.Bans.Find( Player ).Until - BoxkeeperStore.Now();
		Do( s, User( Admin ), "ban", Player, 0, "for good" );
		Check( "mod can't shorten a permanent ban", !Do( s, User( Mod ), "ban", Player, 1 ).Ok && s.Bans.Find( Player ).Until == 0 && s.Bans.Find( Player ).By.SteamId == Admin );
		Check( "admin can", Do( s, User( Admin ), "ban", Player, 2 * 1440 ).Ok && Left() > 86400 );
		Check( "mod can't shorten it", !Do( s, User( Mod ), "ban", Player, 1440 ).Ok && Left() > 86400 );
		Check( "mod can make it longer", Do( s, User( Mod ), "ban", Player, 4 * 1440 ).Ok && Left() > 3 * 86400 );
		Check( "that doesn't make it theirs", !Do( s, User( Mod ), "ban", Player, 1 ).Ok && Left() > 3 * 86400 );
		Check( "mod can take back what they added", Do( s, User( Mod ), "ban", Player, 3 * 1440 ).Ok && Left() < 4 * 86400 );
		Do( s, User( Admin ), "unban", Player );
		Check( "mod changes their own", Do( s, User( Mod ), "ban", Player, 0 ).Ok && Do( s, User( Mod ), "ban", Player, 5 ).Ok && Left() <= 300 );
		Check( "the panel's recovery sign-in can", Do( s, User( Admin ), "ban", Player, 0 ).Ok && Do( s, Panel(), "ban", Player, 5 ).Ok );

		Do( s, User( Admin ), "ban", Player, 0, "for good" );
		BoxkeeperResult last = null;
		for ( var i = 0; i < 4; i++ ) last = Do( s, User( Mod ), "warn", Player, text: "w" );
		Check( "warnings don't shorten a ban", last.Ok && last.Message.Contains( "already banned" ) && s.Bans.Find( Player ).Until == 0 && s.Bans.Find( Player ).Reason == "for good" );
	}

	void Languages()
	{
		var before = BoxkeeperSay.Language();
		BoxkeeperSay.Use( "en" );
		Check( "parts", BoxkeeperSay.It( "{1} and {0}", "a", 2 ) == "2 and a" && BoxkeeperSay.It( "{0} {x} {7}", "{1}" ) == "{1} {x} {7}" && BoxkeeperSay.It( null ) == null );
		Check( "one and many", BoxkeeperText.Length( 60 ) == "1 minute" && BoxkeeperText.Length( 61 ) == "2 minutes" && BoxkeeperText.Length( 3 * 86400 ) == "3 days" );
		Check( "forms", new long[] { 1, 21, 2, 24, 5, 11, 12, 111, 0 }.Select( n => BoxkeeperSay.Form( "ru", n ) ).SequenceEqual( new[] { 0, 0, 1, 1, 2, 2, 2, 2, 2 } ) );
		Check( "more forms", BoxkeeperSay.Form( "fr", 0 ) == 0 && BoxkeeperSay.Form( "de", 0 ) == 1 && BoxkeeperSay.Form( "es", 1 ) == 0 );
		foreach ( var language in BoxkeeperLanguages.All.Where( l => l != "en" ) )
		{
			BoxkeeperSay.Use( "en" );
			BoxkeeperSay.Remember();
			var english = BoxkeeperSay.It( "Warned {0} {1}.", "Sam", BoxkeeperText.Length( 7200 ) );
			var again = BoxkeeperSay.Again( BoxkeeperSay.It( BoxkeeperText.Length( 7200 ) ), language );
			BoxkeeperSay.Use( language );
			Check( "again in " + language, english == "Warned Sam 2 hours." && again == BoxkeeperText.Length( 7200 ) && again != "2 hours" );
			var ban = new BoxkeeperPunishment { Reason = new string( 'x', 200 ), Number = 12345, Until = BoxkeeperStore.Now() + 86400 * 3000L };
			var notice = BoxkeeperPunishments.BanNotice( ban, "discord.gg/" + new string( 'a', 29 ) );
			// Small words that only get to the translator through a variable.
			var words = new[] { "gagged", "muted", "jailed", "frozen", "god", "unseen", "possible ban evader", "kicked", "banned", "permanent", "permanently" };
			Check( "small words in " + language, words.All( w => BoxkeeperLanguages.Of( language ).Contains( "\"" + w + "\":" ) ) );
			Check( "notice in " + language, Encoding.UTF8.GetByteCount( notice ) <= 128 && notice.Contains( "discord.gg/" + new string( 'a', 29 ) ) );
		}
		BoxkeeperSay.Use( before );
		Check( "forgotten", BoxkeeperSay.Again( "2 hours", "de" ) == "2 hours" );
	}

	void LongestBan()
	{
		var s = Make();
		Check( "a limit", s.Settings.Change( "limit.ban.moderator", "2w" ) == null && s.Settings.LongestBan( "moderator" ) == 20160 );
		Check( "it is listed", s.Settings.Describe().Any( x => x.Name == "limit.ban.moderator" && x.Value == "2w" ) && s.Settings.Describe().Any( x => x.Name == "limit.ban.admin" ) );
		Check( "not for these", !s.Settings.Describe().Any( x => x.Name == "limit.ban.owner" || x.Name == "limit.ban.player" ) );
		foreach ( var bad in new[] { "perm", "0", "20", "long", "" } ) Check( "bad limit " + bad, s.Settings.Change( "limit.ban.moderator", bad ) != null );
		Check( "bad rank", s.Settings.Change( "limit.ban.owner", "1d" ) != null && s.Settings.Change( "limit.ban.nobody", "1d" ) != null && s.Settings.Change( "limit.ban.nobody", "off" ) == null );
		Check( "too long", !Do( s, User( Mod ), "ban", Player, 20161 ).Ok && Do( s, User( Mod ), "ban", Player, 0 ).Message.Contains( "14 days" ) && s.Bans.Find( Player ) == null );
		Check( "long enough", Do( s, User( Mod ), "ban", Player, 20160 ).Ok );
		Check( "others have no limit", Do( s, User( Admin ), "ban", Stranger, 0 ).Ok && Do( s, Panel(), "ban", Stranger, 0 ).Ok );
		Check( "a limit doesn't keep anyone from ending a ban sooner", s.Settings.Change( "limit.ban.admin", "1h" ) == null && Do( s, User( Admin ), "ban.edit", Stranger, 5000 ).Ok
			&& !Do( s, User( Admin ), "ban.edit", Stranger, 5001 ).Ok && !Do( s, User( Admin ), "ban.edit", Stranger, 0 ).Ok );
		Check( "warnings have none", s.Settings.Change( "warnings", "1 ban perm" ) == null && Do( s, User( Mod ), "warn", Player, text: "w" ).Ok && s.Bans.Find( Player ).Until == 0 );
		Check( "no limit", s.Settings.Change( "limit.ban.moderator", "off" ) == null && s.Settings.LongestBan( "moderator" ) == -1 );
	}

	void Warnings()
	{
		var s = Make();
		Check( "first warning", Do( s, User( Mod ), "warn", Player, text: "a" ).Ok && s.Bans.Find( Player ) == null );
		Do( s, User( Mod ), "warn", Player, text: "b" );
		Do( s, User( Mod ), "warn", Player, text: "c" );
		Check( "kick rule leaves an offline player alone", s.Bans.Find( Player ) == null );
		Do( s, User( Mod ), "warn", Player, text: "d" );
		var ban = s.Bans.Find( Player );
		Check( "fourth warning bans for a day", ban != null && ban.By.Name == "Boxkeeper" && ban.Until - ban.At == 86400 && ban.Reason.Contains( "d" ) );
		Check( "counted", s.History.Warnings( Player, 30 ) == 4 );
		Check( "past the last rule", s.Settings.RuleFor( 9 ).Warnings == 5 );
	}

	void TemporaryRanks()
	{
		var s = Make();
		Check( "lent admin", Do( s, User( Owner ), "rank.set", Mod, 60, rank: "admin" ).Ok && s.Ranks.Of( Mod ).Id == "admin" );
		Check( "lent again keeps the first rank", Do( s, User( Owner ), "rank.set", Mod, 1, rank: "admin" ).Ok );
		var user = s.Ranks.Users().First( u => u.SteamId == Mod );
		Check( "goes back to", user.After == "moderator" );
		user.Until = BoxkeeperStore.Now() - 1;
		Check( "ended at once", s.Ranks.Of( Mod ).Id == "moderator" );
		Check( "tidied", s.Ranks.TakeEnded().Count == 1 && s.Ranks.Of( Mod ).Id == "moderator" && s.Ranks.TakeEnded().Count == 0 );

		// An owner made someone weaker for a while. Someone as strong as they were can't end that.
		Do( s, User( Owner ), "rank.set", Stranger, rank: "admin" );
		Check( "weaker for a while", Do( s, User( Owner ), "rank.set", Stranger, 600, rank: "player" ).Ok && s.Ranks.Of( Stranger ).Id == "player" && s.Ranks.ComesBack( Stranger ).Id == "admin" );
		Check( "an equal can't end it early", !Do( s, User( Admin ), "rank.set", Stranger, 1, rank: "moderator" ).Ok && s.Ranks.Of( Stranger ).Id == "player" );
		Check( "or take away what comes back", !Do( s, User( Admin ), "rank.set", Stranger, rank: "player" ).Ok && s.Ranks.ComesBack( Stranger ).Id == "admin" );
		Check( "the owner can", Do( s, User( Owner ), "rank.set", Stranger, rank: "moderator" ).Ok && s.Ranks.Of( Stranger ).Id == "moderator" && s.Ranks.ComesBack( Stranger ) == null );
	}

	void ChangingRanks()
	{
		var s = Make();
		BoxkeeperResult Save( BoxkeeperActor by, string id, int immunity, string parent, List<string> permissions ) => s.Commands.Run( new BoxkeeperCommand
		{
			Actor = by, Type = "rank.save",
			Args = new BoxkeeperArgs { NewRank = new BoxkeeperRank { Id = id, Name = "Rank " + id, Immunity = immunity, Inherits = parent, Permissions = permissions } }
		} );
		var none = new List<string>();
		var kick = new List<string> { "boxkeeper.kick" };
		Check( "admin can't edit ranks", !Save( User( Admin ), "vip", 10, "player", none ).Ok );
		Check( "owner makes a rank", Save( User( Owner ), "vip", 10, "player", kick ).Ok && s.Ranks.Find( "vip" ).Permissions.Count == 1 );
		Check( "it can be given", Do( s, User( Admin ), "rank.set", Player, rank: "vip" ).Ok && s.Ranks.Has( Player, "boxkeeper.kick" ) );
		Check( "a low rank with more rights", Save( User( Owner ), "tech", 20, "player", new List<string> { "panel.console" } ).Ok );
		Check( "admin can't give more than they have", !Do( s, User( Admin ), "rank.set", Player, rank: "tech" ).Ok && s.Ranks.Of( Player ).Id == "vip" );
		Check( "owner can", Do( s, User( Owner ), "rank.set", Player, rank: "tech" ).Ok );
		Check( "admin can take it away", Do( s, User( Admin ), "rank.set", Player, rank: "player" ).Ok && s.Ranks.Of( Player ).Id == "player" );
		Check( "and give the other again", Do( s, User( Admin ), "rank.set", Player, rank: "vip" ).Ok );
		Check( "owner stays as it is", !Save( User( Owner ), "owner", 50, null, none ).Ok && !Save( Panel(), "owner", 50, null, none ).Ok );
		Check( "player stays lowest", !Save( Panel(), "player", 5, null, none ).Ok && Save( Panel(), "player", 0, null, none ).Ok );
		Check( "strength", !Save( Panel(), "x", 0, null, none ).Ok && !Save( Panel(), "x", 100, null, none ).Ok );
		Check( "bad id", !Save( Panel(), "a b", 5, null, none ).Ok && !Save( Panel(), "", 5, null, none ).Ok );
		Check( "no rank sent", !Do( s, Panel(), "rank.save", null ).Ok );
		Check( "missing parent", !Save( Panel(), "x", 5, "king", none ).Ok );
		Check( "no circles", !Save( Panel(), "moderator", 50, "admin", none ).Ok && !Save( Panel(), "moderator", 80, "player", none ).Ok );

		Check( "admin may edit now", Save( Panel(), "admin", 75, "moderator", new List<string> { "boxkeeper.ranks.edit", "boxkeeper.ranks" } ).Ok );
		Check( "but not above", !Save( User( Admin ), "x", 75, null, none ).Ok && !Save( User( Admin ), "admin", 70, "moderator", none ).Ok );
		Check( "not more than they have", !Save( User( Admin ), "x", 20, null, new List<string> { "*" } ).Ok && !Save( User( Admin ), "x", 20, null, new List<string> { "boxkeeper.slay" } ).Ok );
		Check( "what they have", Save( User( Admin ), "x", 20, null, kick ).Ok );
		Save( Panel(), "strong", 30, null, new List<string> { "panel.console" } );
		Check( "not through another rank", !Save( User( Admin ), "x", 40, "strong", kick ).Ok );
		Check( "keeping what was there", Save( User( Admin ), "strong", 31, null, new List<string> { "panel.console" } ).Ok );

		Check( "delete", Do( s, User( Owner ), "rank.delete", null, rank: "x" ).Ok && s.Ranks.Find( "x" ) == null );
		Check( "delete one in use", !Do( s, User( Owner ), "rank.delete", null, rank: "vip" ).Ok );
		Check( "delete one others build on", !Do( s, User( Owner ), "rank.delete", null, rank: "moderator" ).Ok );
		Check( "delete the needed ones", !Do( s, Panel(), "rank.delete", null, rank: "player" ).Ok && !Do( s, Panel(), "rank.delete", null, rank: "owner" ).Ok );
		Check( "delete nothing", !Do( s, Panel(), "rank.delete", null ).Ok );
	}

	/// <summary>Sends what the panel would send after it compared the lists of several servers.</summary>
	static BoxkeeperResult Share( BoxkeeperServer s, BoxkeeperActor by, string list, long seen, List<BoxkeeperSharedChange> changes ) =>
		s.Commands.Run( new BoxkeeperCommand { Actor = by, Type = "shared.punishments", Args = new BoxkeeperArgs { List = list, Number = seen, Changes = changes } } );

	static List<BoxkeeperSharedChange> One( string id, long over, BoxkeeperPunishment entry ) =>
		new List<BoxkeeperSharedChange> { new BoxkeeperSharedChange { SteamId = id, Over = over, Entry = entry, From = "Server A", By = User( Stranger ) } };

	static BoxkeeperPunishment Theirs( string id, long minutes, long changed, bool locked = false, string by = Stranger ) => new BoxkeeperPunishment
	{
		SteamId = id, Name = "P", Reason = "Spam", By = User( by ), At = BoxkeeperStore.Now(), Until = minutes == 0 ? 0 : BoxkeeperStore.Now() + minutes * 60, Number = 12, Changed = changed, From = "Server A", Locked = locked
	};

	void SharedPunishments()
	{
		var s = Make();
		s.Settings.Change( "limit.ban.moderator", "off" );
		var far = BoxkeeperStore.Now() + 100000; // As from a server whose clock is a day ahead.
		foreach ( var by in new[] { User( Owner ), User( Player ) } )
			Check( "nobody in the game can send it", !Share( s, by, "bans", 0, One( Player, 0, Theirs( Player, 0, 5 ) ) ).Ok && s.Bans.Find( Player ) == null );
		Check( "it isn't among anyone's commands", !s.Commands.For( User( Owner ) ).Any( c => c.OnlyPanel ) && !s.Commands.For( Panel() ).Any( c => c.OnlyPanel ) );
		Check( "bad list", !Share( s, Panel(), "jails", 0, One( Player, 0, Theirs( Player, 0, 5 ) ) ).Ok && !Share( s, Panel(), "bans", 0, null ).Ok );

		s.Bridge.TakeHeard();
		Check( "a ban arrives", Share( s, Panel(), "bans", far, One( Player, 0, Theirs( Player, 0, far ) ) ).Ok && s.Bans.Find( Player ).From == "Server A" && s.Bans.Find( Player ).Changed == far );
		var heard = s.Bridge.TakeHeard();
		Check( "it is in the log once", heard.Count == 1 && heard[0].Type == "shared.bans" && heard[0].Message.Contains( "from Server A" ) && heard[0].SteamId == Player );
		Check( "it isn't in this server's history", s.History.Of( Player ).Count == 0 );
		Check( "the menu says where it is from", BoxkeeperViews.Menu( s, User( Mod ), "bans" ).Table.Rows.Any( r => r.Detail.Contains( "from Server A" ) ) );

		Check( "mod can't shorten it", !Do( s, User( Mod ), "ban", Player, 5 ).Ok && !Do( s, User( Mod ), "ban.edit", Player, 5 ).Ok );
		Share( s, Panel(), "bans", far, One( Stranger, 0, Theirs( Stranger, 0, far, by: Mod ) ) );
		Check( "not even one that they gave elsewhere", !Do( s, User( Mod ), "ban", Stranger, 5 ).Ok && s.Bans.Find( Stranger ).Until == 0 );
		Check( "admin can", Do( s, User( Admin ), "ban.edit", Player, 5000 ).Ok );
		var edited = s.Bans.Find( Player );
		Check( "then it is this server's change, and newer than the other clock", edited.From == null && edited.Changed > far && edited.Number == 12 && edited.By.SteamId == Stranger );

		Check( "too late", Share( s, Panel(), "bans", far, One( Player, far, null ) ).Ok && s.Bans.Find( Player ) == edited );
		Check( "one that isn't here any more", Share( s, Panel(), "bans", far, One( Admin, far, Theirs( Admin, 0, far ) ) ).Ok && s.Bans.Find( Admin ) == null );
		Do( s, User( Admin ), "unban", Player );
		var file = JsonSerializer.Serialize( s.Bans.File(), BoxkeeperStore.Options );
		var lifted = s.Bans.File().Lifted;
		Check( "an unban is kept for the panel", lifted.Count == 1 && lifted[0].SteamId == Player && lifted[0].Changed > edited.Changed && lifted[0].By.SteamId == Admin );
		Check( "it is saved", file.Contains( "lifted" ) && file.Contains( "\"from\":\"Server A\"" ) );
		Check( "banned again", Do( s, User( Admin ), "ban", Player, 0 ).Ok && s.Bans.File().Lifted.Count == 0 && s.Bans.Find( Player ).Changed > edited.Changed + 1 );
		var last = s.Bans.Find( Player ).Changed;
		Check( "lifted elsewhere", Share( s, Panel(), "bans", last + 50, One( Player, last, null ) ).Ok && s.Bans.Find( Player ) == null && s.Bans.File().Lifted.Count == 0 );
		Check( "the next one is newer again", Do( s, User( Admin ), "ban", Player, 0 ).Ok && s.Bans.Find( Player ).Changed == last + 51 );

		Share( s, Panel(), "bans", 0, One( Player, last + 51, Theirs( Player, 0, last + 60, true ) ) );
		foreach ( var by in new[] { User( Owner ), Panel() } )
			Check( "a server that only receives can't change it", !Do( s, by, "unban", Player ).Ok && !Do( s, by, "ban", Player, 0 ).Ok && !Do( s, by, "ban.edit", Player, 60 ).Ok && s.Bans.Find( Player ).Locked );
		s.Bridge.TakeHeard();
		var open = Theirs( Player, 0, last + 60 );
		Check( "opened again without a word", Share( s, Panel(), "bans", 0, One( Player, last + 60, open ) ).Ok && s.Bridge.TakeHeard().Count == 0 && Do( s, User( Owner ), "unban", Player ).Ok );

		foreach ( var list in new[] { "gags", "mutes" } )
		{
			var type = list == "gags" ? "gag" : "mute";
			var entries = list == "gags" ? s.Gags : s.Mutes;
			Share( s, Panel(), list, 0, One( Player, 0, Theirs( Player, 60, 7, true ) ) );
			Check( type + " arrives", entries.Find( Player )?.From == "Server A" && !Do( s, User( Mod ), type, Player, 5 ).Ok && !Do( s, User( Mod ), "un" + type, Player ).Ok );
			Check( type + " is lifted", Share( s, Panel(), list, 0, One( Player, 7, null ) ).Ok && entries.Find( Player ) == null );
		}

		s.Bridge.TakeHeard();
		var many = new List<BoxkeeperSharedChange>();
		for ( var i = 0; i < 100; i++ ) many.AddRange( One( (76561197961000000 + i).ToString(), 0, Theirs( (76561197961000000 + i).ToString(), 0, 9 ) ) );
		Check( "many at once", Share( s, Panel(), "bans", 0, many ).Ok && s.Bans.All().Count >= 100 );
		heard = s.Bridge.TakeHeard();
		Check( "that is one line", heard.Count == 1 && heard[0].Message.StartsWith( "100 bans were taken over" ) );
		var before = s.Bans.All().Count;
		Share( s, Panel(), "bans", 0, One( Mod, 0, Theirs( Admin, 0, 9 ) ) );
		Share( s, Panel(), "bans", 0, One( "nobody", 0, Theirs( "nobody", 0, 9 ) ) );
		Check( "nonsense changes nothing", s.Bans.Find( Admin ) == null && s.Bans.Find( Mod ) == null && s.Bans.All().Count == before );
	}

	void SharedStaff()
	{
		var s = Make();
		var list = new BoxkeeperRankFile { Rev = 77 };
		list.Ranks.Add( new BoxkeeperRank { Id = "helper", Name = "Helper", Immunity = 20, Inherits = "player", Permissions = new List<string> { "boxkeeper.kick" } } );
		list.Ranks.Add( new BoxkeeperRank { Id = "moderator", Name = "Global Mod", Immunity = 55, Inherits = "helper", Permissions = new List<string> { "boxkeeper.slay" } } );
		list.Ranks.Add( new BoxkeeperRank { Id = "owner", Name = "Fake", Immunity = 1 } );
		list.Users.Add( new BoxkeeperRankedUser { SteamId = Player, Name = "P", Rank = "helper" } );
		list.Users.Add( new BoxkeeperRankedUser { SteamId = Admin, Name = "A", Rank = "helper" } );
		list.Users.Add( new BoxkeeperRankedUser { SteamId = Stranger, Name = "S", Rank = "moderator", Until = BoxkeeperStore.Now() - 5 } );
		list.Users.Add( new BoxkeeperRankedUser { SteamId = Stranger, Name = "S", Rank = "gone" } );
		BoxkeeperResult Send( BoxkeeperActor by, BoxkeeperRankFile staff ) => s.Commands.Run( new BoxkeeperCommand { Actor = by, Type = "shared.staff", Args = new BoxkeeperArgs { Staff = staff } } );

		Check( "an owner can't send it", !Send( User( Owner ), list ).Ok && s.Ranks.SharedRev == 0 && !Send( Panel(), null ).Ok );
		s.Bridge.TakeHeard();
		Check( "it arrives", Send( Panel(), list ).Ok && s.Ranks.SharedRev == 77 && s.Ranks.Of( Player ).Id == "helper" && s.Ranks.Has( Player, "boxkeeper.kick" ) );
		var heard = s.Bridge.TakeHeard();
		Check( "only what changed is in the log", heard.Count == 1 && heard[0].SteamId == Player && heard[0].Rank == "helper" );
		Check( "the stronger rank counts", s.Ranks.Of( Admin ).Id == "admin" );
		Check( "ended or unknown ones don't", s.Ranks.Of( Stranger ).Id == "player" );
		Check( "it replaces the server's own", s.Ranks.Of( Mod ).Name == "Global Mod" && s.Ranks.Has( Mod, "boxkeeper.slay" ) && s.Ranks.Has( Mod, "boxkeeper.kick" ) && !s.Ranks.Has( Mod, "boxkeeper.ban" ) );
		Check( "each rank is listed once", s.Ranks.All().Count( r => r.Id == "moderator" ) == 1 && s.Ranks.All().Any( r => r.Id == "helper" ) );
		Check( "not Owner", s.Ranks.Of( Owner ).Name == "Owner" && s.Ranks.Has( Owner, "anything" ) );

		var changed = new BoxkeeperRank { Id = "helper", Name = "Mine", Immunity = 5, Permissions = new List<string>() };
		Check( "it can't be changed here", !s.Commands.Run( new BoxkeeperCommand { Actor = Panel(), Type = "rank.save", Args = new BoxkeeperArgs { NewRank = changed } } ).Ok && !Do( s, Panel(), "rank.delete", null, rank: "helper" ).Ok );
		Check( "it can be given here too", Do( s, User( Admin ), "rank.set", Stranger, rank: "helper" ).Ok && s.Ranks.Of( Stranger ).Id == "helper" );
		Check( "a stronger one here", Do( s, User( Owner ), "rank.set", Player, rank: "admin" ).Ok && s.Ranks.Of( Player ).Id == "admin" );
		Check( "back to player keeps the shared one", Do( s, User( Owner ), "rank.set", Player, rank: "player" ).Message.Contains( "Helper" ) && s.Ranks.Of( Player ).Id == "helper" );
		Check( "it protects like any rank", !Do( s, User( Stranger ), "kick", Player ).Ok && Do( s, User( Stranger ), "kick", Player ).Message.Contains( "same as yours" ) );

		var text = JsonSerializer.Serialize( new BoxkeeperArgs { Staff = list }, BoxkeeperStore.Options );
		Check( "it can be read back", JsonSerializer.Deserialize<BoxkeeperArgs>( text, BoxkeeperStore.Options ).Staff.Users.Count == 4 );
		Check( "the server's own ranks come back", Send( Panel(), new BoxkeeperRankFile() ).Ok && s.Ranks.SharedRev == 0 && s.Ranks.Of( Mod ).Name == "Moderator" && s.Ranks.Has( Mod, "boxkeeper.ban" ) && s.Ranks.Of( Player ).Id == "player" );
	}

	/// <summary>Programs that use the panel's API.</summary>
	void Keys()
	{
		var s = Make();
		BoxkeeperActor Key( int strength, string may, long longest = 0 ) => new BoxkeeperActor { Kind = "key", Name = "Shop", Key = new BoxkeeperKey { Strength = strength, May = may.Split( ' ' ).ToList(), LongestBan = longest } };
		var key = Key( 50, "boxkeeper.ban boxkeeper.warn boxkeeper.announce", 60 );

		Check( "only what it says", Do( s, key, "ban", Player, 30, "Spam" ).Ok && s.Bans.Find( Player ).By.Name == "Shop" && !Do( s, key, "unban", Player ).Ok && !Do( s, key, "gag", Player, 5 ).Ok );
		Check( "not for longer", !Do( s, key, "ban", Stranger, 61, "x" ).Ok && !Do( s, key, "ban", Stranger, 0, "x" ).Ok && Do( s, Key( 50, "boxkeeper.ban" ), "ban", Stranger, 0, "x" ).Ok );
		Check( "not someone as strong", !Do( s, key, "ban", Mod, 5, "x" ).Ok && Do( s, Key( 51, "boxkeeper.ban" ), "ban", Mod, 5, "x" ).Ok && !Do( s, Key( 99, "boxkeeper.ban" ), "ban", Owner, 5, "x" ).Ok );
		Check( "it can't shorten one", !Do( s, key, "ban", Player, 5, "x" ).Ok && Do( s, key, "ban", Player, 50, "x" ).Ok );
		Do( s, Panel(), "ban", Stranger, 0, "x" );
		Check( "nor the owner's", !Do( s, key, "ban", Stranger, 5, "x" ).Ok );
		foreach ( var type in new[] { "pm", "report", "shared.staff", "rank.earned", "rank.set", "settings.set", "note", "help" } ) Check( "never " + type, !Do( s, key, type, Player, 0, "x", "owner" ).Ok );
		Check( "a star is nothing", !Do( s, Key( 99, "*" ), "warn", Player, 0, "x" ).Ok );
		Check( "one without rights", !Do( s, new BoxkeeperActor { Kind = "key", Name = "Shop" }, "warn", Player, 0, "x" ).Ok );
		Check( "it isn't kept", !JsonSerializer.Serialize( key, BoxkeeperStore.Options ).Contains( "trength" ) );

		var now = BoxkeeperStore.Now();
		var body = "{\"id\":\"abcdefgh1\",\"issued\":" + now + ",\"expires\":" + (now + 60) + ",\"actor\":{\"kind\":\"key\",\"name\":\"Shop\"},\"type\":\"warn\",\"key\":{\"strength\":7,\"may\":[\"a\"],\"longestBan\":9}}";
		var read = BoxkeeperBridge.Understand( body, now, out var problem );
		Check( "it comes with the request", problem == null && read.Actor.Key.Strength == 7 && read.Actor.Key.May.Single() == "a" && read.Actor.Key.LongestBan == 9 );
		Check( "the panel hears that keys work", BoxkeeperAbout.Describe( s ).Keys );
	}

	void EarnedRanks()
	{
		var s = Make();
		BoxkeeperRank Rank( string id, int immunity, string permissions = "" ) => new BoxkeeperRank { Id = id, Name = id, Immunity = immunity, Inherits = "player", Permissions = permissions.Split( ' ' ).Where( p => p != "" ).ToList() };
		List<BoxkeeperEarned> People( string rank, List<string> ids ) => ids.Select( id => new BoxkeeperEarned { SteamId = id, Rank = rank } ).ToList();
		BoxkeeperResult Send( BoxkeeperActor by, BoxkeeperEarnedChange change ) => s.Commands.Run( new BoxkeeperCommand { Actor = by, Type = "rank.earned", Args = new BoxkeeperArgs { Earned = change } } );
		var both = new List<string> { Player, Stranger, Mod };

		s.Ranks.Save( Rank( "regular", 10, "boxkeeper.noclip slots.use" ) );
		s.Ranks.Save( Rank( "helper", 20, "boxkeeper.kick" ) );
		Check( "what can be earned", s.Ranks.CanBeEarned( "regular" ) && !s.Ranks.CanBeEarned( "helper" ) && !s.Ranks.CanBeEarned( "moderator" ) && !s.Ranks.CanBeEarned( "player" ) && !s.Ranks.CanBeEarned( "gone" ) );
		s.Ranks.Save( Rank( "veteran", 30 ) );
		Check( "not one that protects from staff", !s.Ranks.CanBeEarned( "veteran" ) );

		var first = new BoxkeeperEarnedChange { Rev = 5, IsLast = true, Add = People( "regular", both ) };
		Check( "an owner can't send it", !Send( User( Owner ), first ).Ok && s.Ranks.EarnedRev == 0 && !Send( Panel(), null ).Ok );
		Check( "it arrives", Send( Panel(), first ).Ok && s.Ranks.EarnedRev == 5 && s.Ranks.Of( Player ).Id == "regular" && s.Ranks.Has( Player, "slots.use" ) );
		Check( "the stronger rank counts", s.Ranks.Of( Mod ).Id == "moderator" );
		Check( "it doesn't make them staff", s.Ranks.Users().All( u => u.SteamId != Player ) );
		Check( "it stays when they become a player", Do( s, User( Owner ), "rank.set", Player, rank: "player" ).Message.Contains( "long enough" ) && s.Ranks.Of( Player ).Id == "regular" );
		s.Ranks.SaveIfNeeded();
		var again = new BoxkeeperRanks();
		Check( "it is kept", again.EarnedRev == 5 && again.Of( Player ).Id == "regular" );

		Check( "changes for another edition", !Send( Panel(), new BoxkeeperEarnedChange { Rev = 7, Base = 6, IsLast = true } ).Ok && s.Ranks.EarnedRev == 5 );
		Check( "changes", Send( Panel(), new BoxkeeperEarnedChange { Rev = 6, Base = 5, IsLast = true, Remove = People( "regular", new List<string> { Player } ), Add = People( "regular", new List<string> { Admin, "x" } ) } ).Ok && s.Ranks.Of( Player ).Id == "player" && s.Ranks.Of( Stranger ).Id == "regular" );
		Send( Panel(), new BoxkeeperEarnedChange { Rev = 7, Add = People( "regular", new List<string> { Player } ) } );
		Check( "nobody loses it halfway", s.Ranks.Of( Player ).Id == "regular" && s.Ranks.Of( Stranger ).Id == "regular" );
		Send( Panel(), new BoxkeeperEarnedChange { Rev = 8, Base = 7, IsLast = true, Add = new List<BoxkeeperEarned>() } );
		Check( "only at the end", s.Ranks.Of( Player ).Id == "regular" && s.Ranks.Of( Stranger ).Id == "player" );

		s.Ranks.Save( Rank( "regular", 10, "boxkeeper.ban" ) );
		Check( "not when it becomes one for staff", s.Ranks.Of( Player ).Id == "player" && !s.Ranks.Has( Player, "boxkeeper.ban" ) );
		s.Ranks.Save( new BoxkeeperRank { Id = "player", Name = "Player", Permissions = new List<string> { "boxkeeper.ban" } } );
		Check( "unless everyone may do that", s.Ranks.Of( Player ).Id == "regular" );
		Check( "all gone", Send( Panel(), new BoxkeeperEarnedChange { IsLast = true } ).Ok && s.Ranks.EarnedRev == 0 && s.Ranks.Of( Player ).Id == "player" );
		foreach ( var name in new[] { "ranks", "earned", "shared" } )
			foreach ( var end in new[] { ".msg", ".bak" } )
				if ( FileSystem.Data.FileExists( "boxkeeper/state/" + name + end ) ) FileSystem.Data.DeleteFile( "boxkeeper/state/" + name + end );
	}

	void About()
	{
		var s = Make();
		var about = BoxkeeperAbout.Describe( s );
		Check( "about commands", about.Commands.Count == s.Commands.All().Count( c => !c.OnlyPanel ) && !about.Commands.Any( c => c.Type.StartsWith( "shared." ) ) && about.Commands.Any( c => c.Type == "ban" && c.Permission == "boxkeeper.ban" ) );
		Check( "about settings", about.Settings.Any( x => x.Name == "whitelist" && x.Value == "off" ) );
		Check( "about permissions", about.Permissions.Count( p => p.Name == "boxkeeper.gag" ) == 1 && about.Permissions.All( p => p.Help != "" || p.Pages.Count > 0 ) );
	}

	void Reports()
	{
		var s = Make();
		Check( "report", Do( s, User( Player ), "report", Stranger, text: "rude" ).Ok );
		Check( "too soon", !Do( s, User( Player ), "report", Mod, text: "rude" ).Ok );
		Check( "panel can't report", !Do( s, Panel(), "report", Mod, text: "rude" ).Ok );
		var number = s.Reports.All()[0].Number;
		Check( "a player can't choose the name", s.Reports.Find( number ).Name != "P" );
		Check( "staff can", Do( s, User( Mod ), "note", Stranger, text: "x" ).Ok && s.History.Of( Stranger )[0].Name == "P" );
		Check( "player can't close", !Do( s, User( Player ), "report.close", null, number: number ).Ok );
		Check( "claim", Do( s, User( Mod ), "report.claim", null, number: number ).Ok && s.Reports.Find( number ).State == "claimed" );
		Check( "claim twice", !Do( s, User( Mod ), "report.claim", null, number: number ).Ok );
		Check( "close", Do( s, User( Admin ), "report.close", null, number: number, text: "done" ).Ok && s.Reports.Find( number ).Answer == "done" );
		Check( "close twice", !Do( s, User( Admin ), "report.close", null, number: number ).Ok );

		string Page( string id, string page ) => string.Join( "|", BoxkeeperViews.Menu( s, User( id ), page ).Table.Rows.Select( r => r.Title ) );
		Do( s, User( Stranger ), "report", Admin, text: "abuse" );
		number = s.Reports.All()[0].Number;
		Check( "not shown to who it is about", !Page( Admin, "reports" ).Contains( "abuse" ) && !Page( Admin, "log" ).Contains( "abuse" ) );
		Check( "shown to the others", Page( Mod, "reports" ).Contains( "abuse" ) && Page( Owner, "log" ).Contains( "abuse" ) && Page( Stranger, "reports" ).Contains( "abuse" ) );
		var none = Do( s, User( Admin ), "report.claim", null, number: 999 ).Message;
		Check( "they can't handle it", Do( s, User( Admin ), "report.claim", null, number: number ).Message == none && Do( s, User( Admin ), "report.close", null, number: number ).Message == none && s.Reports.Find( number ).State == "open" );
		Check( "others can", Do( s, User( Mod ), "report.claim", null, number: number ).Ok && Do( s, Panel(), "report.close", null, number: number ).Ok );
		Check( "an owner handles their own", s.MayHandle( Owner, Owner ) && !s.MayHandle( Mod, Mod ) && s.MayHandle( null, Mod ) );
		Check( "staff chat", Do( s, User( Mod ), "staff.say", null, text: "hi" ).Ok && s.StaffChat[0].Text == "hi" );
		Check( "announce", Do( s, User( Admin ), "announce", null, text: "hi" ).Ok && !Do( s, User( Admin ), "announce", null, text: " " ).Ok );
		var logged = s.Bridge.Recent.Last().Message;
		BoxkeeperResult Quietly( BoxkeeperActor by ) => s.Commands.Run( new BoxkeeperCommand { Actor = by, Type = "announce", Args = new BoxkeeperArgs { Text = "tip", Quiet = true } } );
		Check( "scheduled messages stay out of the log", Quietly( Panel() ).Ok && s.Bridge.Recent.Last().Message == logged );
		Check( "only the panel's do", Quietly( User( Admin ) ).Ok && s.Bridge.Recent.Last().Message.EndsWith( "tip" ) );
	}

	void Settings()
	{
		var settings = Make().Settings;
		Check( "whitelist", settings.Change( "whitelist", "on" ) == null && settings.Whitelist && settings.Change( "whitelist", "maybe" ) != null );
		Check( "rules", settings.Change( "warnings", "2 kick, 3 ban 2h" ) == null && settings.RuleFor( 3 ).Minutes == 120 && settings.RuleFor( 1 ) == null );
		foreach ( var bad in new[] { "", "kick", "3", "3 slap", "3 ban", "3 gag", "3 ban soon", "3 kick now", "x kick" } )
			Check( "bad rules " + bad, BoxkeeperSettings.ReadRules( bad ) == null );
		Check( "rules off", settings.Change( "warnings", "off" ) == null && settings.RuleFor( 3 ) == null );
		Check( "limit", settings.Change( "limit.props.player", "20" ) == null && settings.Limit( "props.player" ) == 20 );
		Check( "limit off", settings.Change( "limit.props.player", "off" ) == null && settings.Limit( "props.player" ) == -1 );
		Check( "key", settings.Change( "menukey", "f9" ) == null && settings.MenuKey == "F9" && settings.Change( "menukey", "a b" ) != null );
		Check( "unknown", settings.Change( "gravity", "1" ) != null );
		Check( "allowed", !settings.IsAllowed( Player ) );
		settings.Allow( Player, "P" );
		Check( "allow", settings.IsAllowed( Player ) && settings.Disallow( Player ) && !settings.Disallow( Player ) );
		Check( "described", settings.Describe().Count >= 4 );
	}

	void OwnSettings()
	{
		var server = Make();
		var settings = server.Settings;
		string told = null;
		string live = null;
		settings.Add( new BoxkeeperOwnSetting { Name = "x.One", Value = "a", Title = "One", Group = "Test", Longest = 600, Read = () => live, Changed = v => told = v } );
		BoxkeeperSetting Described( string name ) => settings.Describe().FirstOrDefault( d => d.Name == name );
		Check( "title and heading", Described( "x.one" ).Title == "One" && Described( "x.one" ).Group == "Test" && Described( "x.one" ).Value == "a" );
		Check( "not changed yet", !settings.IsChanged( "x.one" ) );
		Check( "a longer value", settings.Change( "x.one", new string( 'b', 700 ) ) == null && settings.Of( "x.one" ).Length == 600 );
		Check( "it is told", told != null && told.Length == 600 && settings.IsChanged( "x.one" ) );
		live = "now";
		Check( "the value in use", Described( "x.one" ).Value == "now" );
		told = null;
		var rev = settings.Rev;
		settings.Keep( "x.one", "kept" );
		Check( "kept without telling", settings.Of( "x.one" ) == "kept" && told == null && settings.Rev == rev + 1 );
		settings.Keep( "x.one", "kept" );
		Check( "keeping the same changes nothing", settings.Rev == rev + 1 );
		Check( "the settings page leaves out headings", BoxkeeperViews.Menu( server, User( Owner ), "settings" ).Table.Rows.All( r => !r.Title.StartsWith( "x.one" ) ) );

		settings.Add( new BoxkeeperOwnSetting { Name = "x.two", Value = "a", Choices = new List<string> { "a", "b" } } );
		settings.Add( new BoxkeeperOwnSetting { Name = "x.three", Value = new string( 'c', 400 ) } );
		var page = BoxkeeperViews.Menu( server, User( Owner ), "settings" ).Table;
		Check( "choices are buttons", page.Rows.Single( r => r.Title.StartsWith( "x.two" ) ).Buttons[0].Choices.Count == 2 );
		Check( "a long value is cut", page.Rows.Single( r => r.Title.StartsWith( "x.three" ) ).Title.Length < 200 );

		settings.Add( new BoxkeeperRankLimit { Name = "wheels", Help = "x", OnlySet = true } );
		Check( "no limit, no line", Described( "limit.wheels.player" ) == null );
		settings.Change( "limit.wheels.player", "3" );
		Check( "a limit has a line", Described( "limit.wheels.player" ).Value == "3" && Described( "limit.wheels.moderator" ) == null );

		new BoxkeeperModule( server, "t", "" ).Page( "a:b", "Below", "x", null, a => new BoxkeeperTable { Title = "Below" }, "a" );
		var menu = BoxkeeperViews.Menu( server, User( Player ), "a:b" );
		Check( "a page without a tab", menu.Table.Title == "Below" && menu.Tabs.All( t => t.Id != "a:b" ) );
	}

	void Jail()
	{
		var s = Make();
		Check( "only people who are here", !Do( s, User( Mod ), "jail", Player, 10, "x" ).Ok );
		s.Jails.Add( new BoxkeeperPunishment { SteamId = Player, Name = "P", Reason = "x", At = BoxkeeperStore.Now(), Until = BoxkeeperStore.Now() + 600 } );
		Check( "jailed", s.Players.IsJailed( Player ) && s.Players.IsHeld( Player ) && !s.Players.IsHeld( Mod ) && !s.Players.IsHeld( null ) && s.Flags( Player ).Contains( "jailed" ) );
		Check( "its buttons", !s.Commands.Find( "jail" ).Shown( Player ) && s.Commands.Find( "unjail" ).Shown( Player ) );
		s.HoldJailed();
		Check( "a player can't let anyone out", !Do( s, User( Player ), "unjail", Player ).Ok );
		Check( "let out", Do( s, User( Mod ), "unjail", Player ).Ok && !s.Players.IsJailed( Player ) && s.History.Of( Player )[0].Type == "unjail" );
		Check( "only once", !Do( s, User( Mod ), "unjail", Player ).Ok );
		s.Jails.Add( new BoxkeeperPunishment { SteamId = Player, Name = "P", Reason = "x", At = 1, Until = 2 } );
		Check( "it ends", !s.Players.IsJailed( Player ) && s.Jails.TakeEnded().Count == 1 );

		var settings = s.Settings;
		settings.SetJailPlace( "a", new BoxkeeperPlace { Map = "a", X = 1, Y = 2, Z = 3.5f } );
		settings.SetJailPlace( "a", new BoxkeeperPlace { Map = "a", X = 4, Y = 2, Z = 3.5f } );
		Check( "each map has its own", settings.JailPlace( "a" ).Spot() == new Vector3( 4, 2, 3.5f ) && settings.JailPlace( "b" ) == null );
		settings.SetJailPlace( "a", null );
		Check( "taken away", settings.JailPlace( "a" ) == null );
		Check( "the panel stands nowhere", !Do( s, Panel(), "jail.place", null ).Ok && !Do( s, Panel(), "jail.place", null, text: "off" ).Ok );
		settings.SetJailPlace( Networking.MapName, new BoxkeeperPlace { Map = Networking.MapName } );
		Check( "but can take it away", Do( s, Panel(), "jail.place", null, text: "off" ).Ok && settings.JailPlace( Networking.MapName ) == null );
		Check( "no moderator can move it", !Do( s, User( Mod ), "jail.place", null, text: "off" ).Ok );

		var saved = JsonSerializer.Serialize( new BoxkeeperSettingsFile { JailPlaces = new List<BoxkeeperPlace> { new BoxkeeperPlace { Map = "m", X = 1.5f } } }, BoxkeeperStore.Options );
		Check( "the place is saved", JsonSerializer.Deserialize<BoxkeeperSettingsFile>( saved, BoxkeeperStore.Options ).JailPlaces[0].X == 1.5f && !saved.Contains( "spot" ) );
		Check( "settings from before there were jails", JsonSerializer.Deserialize<BoxkeeperSettingsFile>( "{}", BoxkeeperStore.Options ).JailPlaces.Count == 0 );
		Check( "putting someone in", Compiles( () => s.Commands.Find( "jail" ).Run( User( Mod ), new BoxkeeperArgs { SteamId = Stranger, Name = "S" } ) ) );
	}

	void Chat()
	{
		var s = Make();
		var chat = new BoxkeeperChat( s );
		Check( "just chat", chat.Run( User( Mod ), "!hello there" ) == null && chat.Run( User( Mod ), "" ) == null );
		Check( "usage", chat.Run( User( Mod ), "!ban" ).Message.StartsWith( "Use:" ) );
		Check( "needs a length", !chat.Run( User( Mod ), "!ban " + Player + " spamming" ).Ok );
		Check( "bans by id", chat.Run( User( Mod ), "!ban " + Player + " 2d prop spam" ).Ok && s.Bans.Find( Player ).Reason == "prop spam" );
		Check( "optional length", chat.Run( User( Mod ), "!gag " + Player + " being loud" ).Ok && s.Gags.Find( Player ).Reason == "being loud" && s.Gags.Find( Player ).Until == 0 );
		Check( "given length", chat.Run( User( Mod ), "!gag " + Player + " 1h being loud" ).Ok && s.Gags.Find( Player ).Until > 0 );
		Check( "nobody", !chat.Run( User( Mod ), "!kick nobodyhere" ).Ok );
		Check( "group needs a group command", chat.Run( User( Owner ), "!ban * perm" ).Message.Contains( "one player" ) );
		Check( "empty group", !chat.Run( User( Owner ), "!freeze *" ).Ok );
		Check( "player is refused", chat.Run( User( Player ), "!ban " + Mod + " perm" ).Message.Contains( "rank" ) );
		Check( "number", !chat.Run( User( Mod ), "!close abc" ).Ok );
		Check( "rank with length", chat.Run( User( Owner ), "!rank " + Player + " Moderator 2h" ).Ok && s.Ranks.Of( Player ).Id == "moderator" );
		Check( "setting", chat.Run( User( Owner ), "!set warnings 2 kick, 3 ban 1d" ).Ok && s.Settings.RuleFor( 2 ).Action == "kick" );
		Check( "help", chat.Run( User( Mod ), "!help ban" ).Message.StartsWith( "!ban" ) && !chat.Run( User( Stranger ), "!help" ).Message.Contains( "!ban" ) );
	}

	void Menu()
	{
		var s = Make();
		Do( s, User( Mod ), "note", Player, text: "n" );
		Do( s, User( Mod ), "ban", Player, 60, "b" );
		foreach ( var who in new[] { Owner, Mod, Player } )
			foreach ( var page in s.Pages )
			{
				var got = BoxkeeperViews.Menu( s, User( who ), page.Id );
				Check( "page " + page.Id, got.Page == ( s.Commands.May( User( who ), page.Permission ) ? page.Id : "players" ) && got.Table != null );
			}
		var mine = BoxkeeperViews.Menu( s, User( Player ), "players:" + Mod );
		Check( "a player only gets report", mine.Table.Buttons.Count == 1 && mine.Table.Buttons[0].Request.Type == "report" && mine.Table.Rows.Count == 0 );
		var mods = BoxkeeperViews.Menu( s, User( Mod ), "players:" + Player );
		Check( "a mod sees history", mods.Table.Rows.Count == 2 && mods.Table.Buttons.Any( b => b.Request.Type == "warn" ) && !mods.Table.Buttons.Any( b => b.Request.Type == "rank.set" ) );
		Check( "a mod can't act on an admin", !BoxkeeperViews.Menu( s, User( Mod ), "players:" + Admin ).Table.Buttons.Any( b => b.Request.Type == "ban" ) );
		Check( "nonsense page", BoxkeeperViews.Menu( s, User( Mod ), "players:../x" ).Page == "players" );
		Check( "menu survives JSON", JsonSerializer.Deserialize<BoxkeeperMenuData>( JsonSerializer.Serialize( mods, BoxkeeperNet.Options ), BoxkeeperNet.Options ).Table.Rows.Count == 2 );
	}

	void SharedComputers()
	{
		const string One = "0123456789abcdef0123456789abcdef", Two = "abcdefabcdefabcdefabcdefabcdefab", Salt = "00112233445566778899aabbccddeeff";
		var s = Make();
		BoxkeeperResult Send( BoxkeeperNetwork network ) => Order( s, Panel(), "shared.computers", new BoxkeeperArgs { Network = network } );
		List<BoxkeeperComputer> Of( string computer, string steamId ) => new() { new BoxkeeperComputer { Computer = computer, SteamId = steamId, Name = "Pat" } };

		s.Visits.Remember( Stranger, "Sam", One );
		Check( "nothing is shared", s.Visits.NetworkRev == 0 && s.Visits.Others( Stranger ).Count == 0 );
		Check( "a bad salt", !Send( new BoxkeeperNetwork { Salt = "../../x", Rev = 5 } ).Ok && !Send( null ).Ok && s.Visits.NetworkRev == 0 );
		Check( "changes to nothing", !Send( new BoxkeeperNetwork { Salt = Salt, Rev = 6, Base = 5 } ).Ok );
		Check( "takes them over", Send( new BoxkeeperNetwork { Salt = Salt, Secret = Two, Rev = 5, Add = Of( One, Player ) } ).Ok && s.Visits.NetworkRev == 5 );
		Check( "knows the other account", s.Visits.Others( Stranger ).Single().SteamId == Player && s.Visits.BanBehind( Stranger, null ) == null );

		var ban = new BoxkeeperPunishment { SteamId = Player, Name = "Pat", Reason = "Cheating", By = Panel(), At = BoxkeeperStore.Now(), Changed = BoxkeeperStore.Now(), From = "Other" };
		Order( s, Panel(), "shared.punishments", new BoxkeeperArgs { List = "bans", Changes = new() { new BoxkeeperSharedChange { SteamId = Player, Entry = ban } } } );
		Check( "behind a ban from elsewhere", s.Visits.BanBehind( Stranger, null )?.SteamId == Player );
		s.Settings.Change( "computerids", "off" );
		Check( "ids off here", s.Visits.BanBehind( Stranger, null ) == null );
		s.Settings.Change( "computerids", "on" );

		Check( "the wrong edition", !Send( new BoxkeeperNetwork { Salt = Salt, Rev = 7, Base = 6, Add = Of( Two, Admin ) } ).Ok && !Send( new BoxkeeperNetwork { Salt = One, Rev = 7, Base = 5 } ).Ok );
		Check( "a change", Send( new BoxkeeperNetwork { Salt = Salt, Secret = Two, Rev = 6, Base = 5, Add = Of( Two, Admin ), Remove = Of( One, Player ) } ).Ok && s.Visits.NetworkRev == 6 && s.Visits.Others( Stranger ).Count == 0 );
		Check( "only real ones", Send( new BoxkeeperNetwork { Salt = Salt, Rev = 8, Add = Of( "x", Player ).Concat( Of( One, "me" ) ).ToList() } ).Ok && s.Visits.Others( Stranger ).Count == 0 );

		Send( new BoxkeeperNetwork { Salt = Salt, Secret = Two, Rev = 9, Add = Of( One, Player ) } );
		var given = BoxkeeperVisits.Issue( Stranger, Two );
		Check( "an ID that all of them know", BoxkeeperVisits.IsIssued( given, Two ) && !BoxkeeperVisits.IsIssued( given, One ) && !s.Visits.IsIssued( given ) );
		Check( "a print", BoxkeeperVisits.PrintOf( One ) == "1f8b9c92c1654f11b0dc4277191d6f2c" ); // The panel's tests have the same one.
		s.Visits.Remember( Stranger, "Sam", BoxkeeperVisits.PrintOf( Two ) );
		Check( "compares prints", Send( new BoxkeeperNetwork { Salt = Salt, Rev = 10, Add = Of( BoxkeeperVisits.PrintOf( Two ), Player ) } ).Ok && s.Visits.Others( Stranger ).Single().SteamId == Player );
		Check( "stops", Send( new BoxkeeperNetwork() ).Ok && s.Visits.NetworkRev == 0 && s.Visits.Others( Stranger ).Count == 0 );
		Check( "only the panel", !Order( s, User( Owner ), "shared.computers", new BoxkeeperArgs { Network = new BoxkeeperNetwork() } ).Ok );
	}

	void Computers()
	{
		const string One = "0123456789abcdef0123456789abcdef", Two = "abcdefabcdefabcdefabcdefabcdefab";
		var s = Make();
		Check( "an ID", BoxkeeperVisits.IsComputer( One ) );
		foreach ( var bad in new[] { null, "", One.ToUpper(), One.Substring( 1 ), One + "0", "../" + One.Substring( 3 ), One.Replace( '0', '\n' ) } )
			Check( "not an ID " + bad, !BoxkeeperVisits.IsComputer( bad ) );
		Check( "every server has its own salt", s.Visits.Salt.Length == 32 );

		var given = s.Visits.Issue( Player );
		Check( "a saved ID", BoxkeeperVisits.IsComputer( given ) && s.Visits.IsIssued( given ) && given == s.Visits.Issue( Player ) && given != s.Visits.Issue( Stranger ) );
		Check( "a changed ID", !s.Visits.IsIssued( (given[0] == 'a' ? "b" : "a") + given.Substring( 1 ) ) && !s.Visits.IsIssued( One ) && !s.Visits.IsIssued( "" ) && !s.Visits.IsIssued( null ) );
		Check( "no compiled part here, or one that doesn't know this computer", Hardware() is null or "" );

		s.Visits.Remember( Player, "Pat", One );
		s.Visits.Remember( Stranger, "Sam", Two );
		Check( "no others", s.Visits.Others( Player ).Count == 0 && s.Visits.BanBehind( Stranger, null ) == null );
		Check( "alts of nobody", Do( s, User( Mod ), "alts", Player ).Message.StartsWith( "No other" ) );
		s.Visits.Remember( Stranger, "Sam", One );
		Check( "others", s.Visits.Others( Player ).Single().Name == "Sam" && s.Visits.Others( Stranger ).Single().SteamId == Player );
		Check( "nobody is banned", s.Visits.BanBehind( Stranger, null ) == null );
		Check( "a name", s.KnownName( Stranger ) == "Sam" );

		Do( s, User( Mod ), "ban", Player, 60, "griefing" );
		Check( "behind a ban", s.Visits.BanBehind( Stranger, null )?.SteamId == Player );
		Check( "alts", Do( s, User( Mod ), "alts", Stranger ).Message.Contains( "(banned)" ) && !Do( s, User( Player ), "alts", Stranger ).Ok );
		Check( "alts in the menu", BoxkeeperViews.Menu( s, User( Mod ), "players:" + Stranger ).Table.Rows.Any( r => r.Title.StartsWith( "Same computer" ) && r.Detail.StartsWith( "Banned" ) ) );
		var told = BoxkeeperVisits.Suspicion( "Sam", s.Bans.Find( Player ), null );
		Check( "what staff hear", told.Contains( "the same computer" ) && BoxkeeperVisits.Suspicion( "Sam", s.Bans.Find( Player ), Player ).Contains( "borrow" ) );
		Check( "what the player hears", !BoxkeeperVisits.Refusal.Contains( "computer" ) && BoxkeeperVisits.Refusal.Length < 125 );

		Do( s, Panel(), "whitelist.add", Stranger );
		Check( "the whitelist is trusted", s.Visits.BanBehind( Stranger, null ) == null );
		Do( s, Panel(), "whitelist.remove", Stranger );
		s.Visits.Remember( Mod, "Moe", One );
		Check( "staff are trusted", s.Visits.BanBehind( Mod, null ) == null );
		Check( "a lender", s.Visits.BanBehind( Admin, Player ) == null && s.Visits.BanBehind( "76561197960265799", Player )?.SteamId == Player && s.Visits.BanBehind( "76561197960265799", Stranger ) == null );

		Check( "settings", s.Settings.Change( "evaders", "maybe" ) != null && s.Settings.Change( "computerids", "maybe" ) != null );
		Check( "evaders off", s.Settings.Change( "evaders", "off" ) == null && s.Visits.BanBehind( Stranger, null ) == null && s.Settings.Change( "evaders", "kick" ) == null );
		Check( "ids off", s.Settings.Change( "computerids", "off" ) == null && s.Visits.Others( Stranger ).Count == 0 && !Do( s, Panel(), "alts", Player ).Ok );
		s.Settings.Change( "computerids", "on" );
		Do( s, Panel(), "unban", Player );
		Check( "after the ban", s.Visits.BanBehind( Stranger, null ) == null );

		for ( var i = 0; i < 42; i++ ) s.Visits.Remember( Owner, "Olive", i.ToString( "x32" ) );
		s.Visits.Remember( Admin, "Ada", 1.ToString( "x32" ) );
		Check( "the oldest is forgotten", s.Visits.Others( Admin ).Count == 0 );
		s.Visits.Remember( Admin, "Ada", 2.ToString( "x32" ) );
		Check( "the others are kept", s.Visits.Others( Admin ).Count == 1 );

		Check( "nobody is here", s.Visits.Of( Player ) == null && !s.Visits.IsSuspect( Player ) );
		s.Visits.Ending( Player, "kicked" );
		var before = s.Bridge.Recent.Count;
		s.Visits.End( Player, "Pat" );
		Check( "can't leave without joining", s.Bridge.Recent.Count == before );

		const string Reader = "76561197960265798";
		s.Commands.Run( new BoxkeeperCommand
		{
			Actor = Panel(), Type = "rank.save",
			Args = new BoxkeeperArgs { NewRank = new BoxkeeperRank { Id = "reader", Name = "Reader", Immunity = 5, Inherits = "player", Permissions = new List<string> { "boxkeeper.log" } } }
		} );
		Do( s, Panel(), "rank.set", Reader, rank: "reader" );
		s.Bridge.Emit( new BoxkeeperEvent { Type = "evader.found", SteamId = Stranger, Name = "Sam", Message = told } );
		bool Reads( string id ) => BoxkeeperViews.Menu( s, User( id ), "log" ).Table.Rows.Any( r => r.Title == told );
		Check( "the log hides other accounts", Reads( Owner ) && !Reads( Reader ) && BoxkeeperViews.Menu( s, User( Reader ), "log" ).Table.Rows.Count > 0 );
		s.Visits.CheckAll();
	}

	void Logs()
	{
		var s = Make();
		var sam = User( Stranger );
		var recent = s.Bridge.Recent.Count;
		for ( var i = 0; i < 3; i++ ) s.Bridge.Note( "chat", null, Player, "Pat", "Pat: hello" );
		s.Bridge.Note( "chat", null, Stranger, "Sam", "Sam: hello" );
		s.Bridge.Note( "kill", sam, Player, "Pat", "Sam killed Pat" );
		var logged = s.Bridge.Logged.TakeLast( 3 ).ToList();
		Check( "repeats are one entry", logged[0].Count == 3 && logged[0].Message == "Pat: hello" && logged[1].Count == null && logged[2].Actor.SteamId == Stranger );
		Check( "apart from the log", s.Bridge.Recent.Count == recent && s.Bridge.TakeHeard().Count == 0 );
		try
		{
			s.Bridge.Flush();
			Check( "they wait", s.Bridge.Seq == 0 );
			s.Bridge.Emit( new BoxkeeperEvent { Type = "selftest", Message = "x" } );
			s.Bridge.Flush();
			Check( "and go with the next event", s.Bridge.Seq == 4 && s.Bridge.News == 4 );
			var file = JsonSerializer.Deserialize<BoxkeeperEventFile>( BoxkeeperFrame.Decode( BoxkeeperStore.ReadBytes( "boxkeeper/" + BoxkeeperBridge.EventPath( s.Bridge.Epoch, 1 ) ) ), BoxkeeperStore.Options );
			Check( "before it, with the count", file.Events[0].Type == "log.chat" && file.Events[0].Message == "Pat: hello × 3" && file.Events[3].Type == "selftest" );
			var again = new BoxkeeperBridge();
			Check( "read back", again.Logged.Last().Message == "Sam killed Pat" && again.Recent.Last().Message == "x" );
		}
		finally { DeleteEvents( s.Bridge.Epoch ); }

		var page = BoxkeeperViews.Menu( s, User( Owner ), "chat" );
		Check( "in the menu", page.Page == "chat" && page.Table.Rows[0].Title.StartsWith( "Sam killed Pat" ) );
		Check( "not for everyone", BoxkeeperViews.Menu( s, User( Mod ), "chat" ).Page != "chat" && !BoxkeeperViews.Menu( s, User( Owner ), "log" ).Table.Rows.Any( r => r.Title.Contains( "killed Pat" ) ) );
		var settings = s.Settings;
		Check( "all are on at first", new[] { "chat", "kills", "building" }.All( k => settings.Logs( k ) ) );
		Check( "one of them", settings.Change( "logs", "Kills" ) == null && settings.Logs( "kills" ) && !settings.Logs( "chat" ) && settings.Change( "logs", "chat, spam" ) != null && settings.Change( "logs", "" ) != null );
		Check( "none", settings.Change( "logs", "off" ) == null && !settings.Logs( "kills" ) && settings.Describe().Single( x => x.Name == "logs" ).Value == "off" );
		Check( "days", settings.Change( "logdays", "7" ) == null && settings.LogDays == 7 && settings.Change( "logdays", "0" ) != null );
	}

	static void DeleteEvents( string epoch )
	{
		foreach ( var file in FileSystem.Data.FindFile( "boxkeeper/events", epoch + "*" ).ToList() ) FileSystem.Data.DeleteFile( "boxkeeper/events/" + file );
	}

	void DeletingLogs()
	{
		const string Old = "0000000000001aaaaaaaa";
		var now = BoxkeeperStore.Now();
		BoxkeeperEvent Make( long seq, string type, long days ) => new BoxkeeperEvent { Seq = seq, At = now - days * 86400, Type = type, SteamId = Player, Name = "Pat", Message = "m" + seq };
		void Write( long first, List<BoxkeeperEvent> events ) =>
			BoxkeeperStore.Write( BoxkeeperBridge.EventPath( Old, first ), JsonSerializer.Serialize( new BoxkeeperEventFile { Epoch = Old, Events = events }, BoxkeeperStore.Options ) );
		string Types( string epoch, long first ) => string.Join( " ", JsonSerializer.Deserialize<BoxkeeperEventFile>(
			BoxkeeperFrame.Decode( BoxkeeperStore.ReadBytes( "boxkeeper/" + BoxkeeperBridge.EventPath( epoch, first ) ) ), BoxkeeperStore.Options ).Events.Select( e => e.Seq + e.Type + e.Message ) );

		var bridge = new BoxkeeperBridge();
		try
		{
			Write( 1, new List<BoxkeeperEvent> { Make( 1, "log.chat", 40 ), Make( 2, "ban", 40 ), Make( 3, "log.pm", 31 ) } );
			Write( 101, new List<BoxkeeperEvent> { Make( 101, "log.kill", 31 ), Make( 102, "log.chat", 29 ) } );
			for ( var i = 0; i < 5; i++ ) bridge.DeleteOldLogs( 30 );
			Check( "old chat goes, bans and numbers stay", Types( Old, 1 ) == "1log.deleted 2banm2 3log.deleted" );
			Check( "newer chat stays", Types( Old, 101 ) == "101log.deleted 102log.chatm102" );

			// The file that is still being written.
			bridge = new BoxkeeperBridge();
			bridge.Note( "chat", null, Player, "Pat", "Pat: old" );
			bridge.Emit( new BoxkeeperEvent { Type = "selftest", Message = "x" } );
			bridge.Flush();
			for ( var i = 0; i < 3000; i++ ) bridge.DeleteOldLogs( -1 );
			bridge.Emit( new BoxkeeperEvent { Type = "selftest", Message = "y" } );
			bridge.Flush();
			Check( "also in the newest file", Types( bridge.Epoch, 1 ) == "1log.deleted 2selftestx 3selftesty" );
		}
		finally
		{
			DeleteEvents( Old );
			DeleteEvents( bridge.Epoch );
		}
	}

	void Reasons()
	{
		var s = Make();
		Check( "reasons", s.Settings.Change( "reasons", "Prop spam 1d, Harassment 1W,Rude names, Cheating perm," ) == null && s.Settings.Reasons.Count == 4 );
		Check( "with a length", s.Settings.Reasons[0].Text == "Prop spam" && s.Settings.Reasons[0].Length == "1d" && s.Settings.Reasons[1].Length == "1w" && s.Settings.Reasons[3].Length == "perm" );
		Check( "without one", s.Settings.Reasons[2].Text == "Rude names" && s.Settings.Reasons[2].Length == null );
		Check( "only a length, or a number", BoxkeeperReason.Read( "1d, Rule 0" ).All( r => r.Length == null ) );
		Check( "as they were typed", s.Settings.Describe().Single( x => x.Name == "reasons" ).Value == "Prop spam 1d, Harassment 1w, Rude names, Cheating perm" );
		Check( "too many", s.Settings.Change( "reasons", string.Join( ",", Enumerable.Repeat( "a", 13 ) ) ) != null && s.Settings.Reasons.Count == 4 );
		Check( "for staff", BoxkeeperViews.Menu( s, User( Mod ), "players" ).Reasons.Count == 4 && BoxkeeperViews.Menu( s, User( Player ), "players" ).Reasons.Count == 0 );
		Check( "none", s.Settings.Change( "reasons", "off" ) == null && s.Settings.Reasons.Count == 0 );
	}

	void GagRule()
	{
		var s = Make();
		Check( "rule", s.Settings.Change( "warnings", "1 gag 1h, 2 gag 10m, 3 ban 1d" ) == null && s.Settings.Describe().Single( x => x.Name == "warnings" ).Value == "1 gag 1h, 2 gag 10m, 3 ban 1d" );
		Check( "a warning gags", Do( s, User( Mod ), "warn", Player, text: "a" ).Ok && s.Gags.Find( Player )?.By.Name == "Boxkeeper" );
		var until = s.Gags.Find( Player ).Until;
		Check( "a longer one stays", until - BoxkeeperStore.Now() > 3500 && Do( s, User( Mod ), "warn", Player, text: "b" ).Message.Contains( "gagged for longer" ) && s.Gags.Find( Player ).Until == until );
		Check( "then the ban", Do( s, User( Mod ), "warn", Player, text: "c" ).Ok && s.Bans.Find( Player ) != null );
	}

	void BanNotices()
	{
		var s = Make();
		Check( "appeal", s.Settings.Change( "appeal", "discord.gg/abc" ) == null && s.Settings.Change( "appeal", new string( 'x', 41 ) ) != null && s.Settings.Appeal == "discord.gg/abc" );
		Do( s, User( Mod ), "ban", Player, 2 * 1440, "Prop spam" );
		var ban = s.Bans.Find( Player );
		Check( "number", ban.Number > 0 && ban.Number == s.History.Of( Player )[0].Number );
		Check( "notice", BoxkeeperPunishments.BanNotice( ban, s.Settings.Appeal ) == "Banned, 2 days left (#" + ban.Number + "). Appeal: discord.gg/abc. Reason: Prop spam" );
		foreach ( var reason in new[] { new string( 'x', 200 ), string.Join( "", Enumerable.Repeat( "日本", 100 ) ), "a" + string.Join( "", Enumerable.Repeat( "🎮", 60 ) ) } )
		{
			ban.Reason = reason;
			var notice = BoxkeeperPunishments.BanNotice( ban, new string( 'y', 40 ) );
			Check( "short enough " + reason[0], Encoding.UTF8.GetByteCount( notice ) <= 125 && notice.EndsWith( "..." ) && notice.Contains( new string( 'y', 40 ) ) && !notice.Contains( "\uFFFD" ) );
		}
		Check( "no appeal", s.Settings.Change( "appeal", "off" ) == null && !BoxkeeperPunishments.BanNotice( ban, s.Settings.Appeal ).Contains( "Appeal" ) );
	}

	void ChangingBans()
	{
		var s = Make();
		BoxkeeperResult Edit( string who, long minutes, string reason = null ) => Do( s, User( who ), "ban.edit", Player, minutes, reason );
		BoxkeeperPunishment Now() => s.Bans.Find( Player );
		Check( "nobody to change", !Edit( Owner, 60 ).Ok );
		Do( s, User( Mod ), "ban", Player, 1440, "spam" );
		var first = Now();
		Check( "longer", Edit( Mod, 2880 ).Ok && Now().Until == first.At + 2 * 86400 );
		Check( "the rest stays", Now().Number == first.Number && Now().By.SteamId == Mod && Now().At == first.At && Now().Reason == "spam" );
		Check( "only the reason", Edit( Mod, -1, "prop spam" ).Ok && Now().Until == first.At + 2 * 86400 && Now().Reason == "prop spam" );
		Check( "old and new are written down", s.Bridge.Recent.Last().Type == "ban.edit" && s.Bridge.Recent.Last().Message.Contains( "from \"spam\" to \"prop spam\"" ) );
		Check( "nothing", !Edit( Mod, -1 ).Ok && !Edit( Mod, 2880, "prop spam" ).Ok );
		Check( "bad length", !Edit( Mod, -2 ).Ok && !Edit( Mod, 15 * 1440 ).Ok && !Edit( Mod, 0 ).Ok );
		Check( "their own may be shorter", Edit( Mod, 1440 ).Ok );
		Check( "an admin makes it longer", Edit( Admin, 5 * 1440 ).Ok && Now().By.SteamId == Mod );
		Check( "now it can't be shorter", !Edit( Mod, 1440 ).Ok && !Do( s, User( Mod ), "ban", Player, 1 ).Ok && Now().Until == first.At + 5 * 86400 );
		Check( "not a player", !Edit( Stranger, -1, "x" ).Ok );
		Do( s, User( Admin ), "unban", Player );
		Do( s, User( Admin ), "ban", Player, 0, "for good" );
		Check( "someone else's can't be shorter", !Edit( Mod, 1440 ).Ok && Edit( Admin, 1440 ).Ok );
		Now().At -= 7200;
		Check( "already over", Edit( Admin, 60 ).Message.Contains( "Unban" ) );
		var chat = new BoxkeeperChat( s );
		Check( "in chat, only the reason", chat.Run( User( Mod ), "!editban " + Player + " being rude" ).Ok && Now().Reason == "being rude" && Now().Until != 0 );
		Check( "in chat, both", chat.Run( User( Mod ), "!editban " + Player + " 3d very rude" ).Ok && Now().Reason == "very rude" );
		Check( "has a button", BoxkeeperViews.Menu( s, User( Mod ), "players:" + Player ).Table.Buttons.Single( b => b.Request.Type == "ban.edit" ).Hint != null );
		Check( "its number is shown", BoxkeeperViews.Menu( s, User( Mod ), "bans" ).Table.Rows.Any( r => r.Detail.StartsWith( "#" + Now().Number + " by" ) ) );
	}

	void PrivateMessages()
	{
		var s = Make();
		Check( "nobody to answer", Do( s, User( Player ), "pm.reply", null, text: "hi" ).Message.StartsWith( "Nobody" ) );
		Check( "not here", !Do( s, User( Player ), "pm", Mod, text: "hi" ).Ok );
		Check( "settings", s.Settings.Change( "pm", "maybe" ) != null && s.Settings.Change( "pm", "staff" ) == null && s.Settings.PrivateMessages == "staff" );

		// Nobody is on the server, so the command itself is called without the check for that.
		string Send( string from ) => s.Commands.Find( "pm" ).Run( User( from ), new BoxkeeperArgs { SteamId = Stranger, Text = "hi" } ).Message;
		Check( "only staff start one", Send( Player ).StartsWith( "Only staff" ) && Send( Mod ).StartsWith( "They aren't" ) );
		s.Settings.Change( "pm", "off" );
		Check( "off", Send( Mod ).Contains( "are off" ) );
		s.Settings.Change( "pm", "everyone" );
		Do( s, User( Mod ), "gag", Player, 10, "spam" );
		Check( "gagged", Send( Player ).StartsWith( "You can't use chat" ) );
		for ( var i = 0; i < 10; i++ ) Send( Admin );
		Check( "too many", Send( Admin ).Contains( "too many" ) && !Send( Mod ).Contains( "too many" ) );
	}

	void RecentlyLeft()
	{
		var s = Make();
		s.Visits.Gone.Add( new BoxkeeperGone { SteamId = Player, Name = "Prop Pat", At = BoxkeeperStore.Now() - 120 } );
		s.Visits.Gone.Add( new BoxkeeperGone { SteamId = Stranger, Name = "Sam", At = BoxkeeperStore.Now() - 300 } );
		var rows = BoxkeeperViews.Menu( s, User( Mod ), "players" ).Table.Rows;
		Check( "listed", rows.Count == Connection.All.Count + 2 && rows[Connection.All.Count].Title == "Prop Pat" && rows[Connection.All.Count].Detail.StartsWith( "Left 2 minutes" ) );
		var chat = new BoxkeeperChat( s );
		Check( "found by name", chat.Run( User( Mod ), "!ban pat 1d spam" ).Ok && s.Bans.Find( Player )?.Name == "Prop Pat" );
		Check( "but not for what needs them here", !chat.Run( User( Mod ), "!kick sam x" ).Ok );
		Check( "two with that name", chat.Run( User( Mod ), "!note a x" ).Message.Contains( "2 players" ) );
	}

	void ServerConsole()
	{
		var s = Make();
		var chat = new BoxkeeperChat( s );
		Check( "just talking", chat.RunAsServer( "hello" ) == null && chat.RunAsServer( "" ) == null && chat.RunAsServer( "!hello there" ) == null );
		Check( "bans", chat.RunAsServer( "!ban " + Player + " 2d prop spam" ).Ok && s.Bans.Find( Player ).By.Name == "The server" && s.Bans.Find( Player ).By.Kind == "console" );
		Check( "unbans", chat.RunAsServer( "!UNBAN " + Player ).Ok && s.Bans.Find( Player ) == null );
		Check( "acts on admins", chat.RunAsServer( "!warn " + Admin + " x" ).Ok );
		Check( "makes an owner", chat.RunAsServer( "!rank " + Stranger + " owner" ).Ok && s.Ranks.Of( Stranger ).Id == "owner" );
		Check( "help", chat.RunAsServer( "!help" ).Message.Contains( "!ban" ) && chat.RunAsServer( "!help ban" ).Message.StartsWith( "!ban" ) );
		Check( "nothing to type for what is only for the panel", s.Commands.All().All( c => !c.OnlyPanel || c.Words.Count == 0 ) );
		foreach ( var line in new[] { "!menu", "!vanish", "!unspectate", "!r hi", "!report " + Player + " x", "!goto " + Player, "!spectate " + Player, "!freeze" } )
		{
			var got = chat.RunAsServer( line );
			Check( line + " needs a player", got != null && !got.Ok && !string.IsNullOrEmpty( got.Message ) );
		}

		// A gamemode that says "Sam won" as the server must not run what Sam has as a name.
		foreach ( var name in new[] { "!rank " + Player + " owner", "!RANK", " !ra\u200bnk " + Player + " owner", "\u2060!\"rank\" " + Player + " owner" } )
		{
			s.Visits.Gone.Clear();
			s.Visits.Gone.Add( new BoxkeeperGone { SteamId = Player, Name = name, At = BoxkeeperStore.Now() } );
			var got = chat.RunAsServer( "!rank " + Player + " owner won the round" );
			Check( "a name that is a command: " + name, !got.Ok && got.Message.Contains( "!rank" ) && s.Ranks.Of( Player ).Id == "player" );
			Check( "in quotes: " + name, !chat.RunAsServer( "!\"rank\" " + Player + " owner won" ).Ok && s.Ranks.Of( Player ).Id == "player" );
			Check( "only that command: " + name, chat.RunAsServer( "!note " + Player + " x" ).Ok );
		}
		s.Visits.Gone.Clear();
		s.Visits.Gone.Add( new BoxkeeperGone { SteamId = Player, Name = "wow! rank me", At = BoxkeeperStore.Now() } );
		Check( "other names don't matter", chat.RunAsServer( "!rank " + Player + " moderator" ).Ok && s.Ranks.Of( Player ).Id == "moderator" );
	}

	const string ModuleFolder = "boxkeeper/modules/selftest";

	/// <summary>Puts a module in its folder and starts it on a server of its own.</summary>
	static BoxkeeperModule Load( BoxkeeperServer s, string source, string about = "{\"name\":\"Self test\",\"version\":\"1\",\"rules\":1}" )
	{
		FileSystem.Data.CreateDirectory( ModuleFolder );
		FileSystem.Data.WriteAllText( ModuleFolder + "/module.json", about );
		FileSystem.Data.WriteAllText( ModuleFolder + "/module.csx", source );
		for ( var count = s.Modules.Reload(); count > 0; count-- ) s.Modules.Tick();
		return s.Modules.All().Single( m => m.Id == "selftest" );
	}

	static void DeleteModule()
	{
		foreach ( var file in FileSystem.Data.FindFile( ModuleFolder, "*" ).ToList() ) FileSystem.Data.DeleteFile( ModuleFolder + "/" + file );
		FileSystem.Data.DeleteDirectory( ModuleFolder, true );
	}

	const string Begin = "var module = BoxkeeperModule.This();\n";

	void Modules()
	{
		try
		{
			var s = Make();
			var commands = s.Commands.All().Count;
			var module = Load( s, Begin + @"
				var seconds = 0;
				var heard = new List<string>();
				module.Command( ""hello hi"", ""text"", null, ""Say hello."", ( by, args ) => BoxkeeperResult.Done( module.Get( ""word"" ) + "" "" + args.Text + "" "" + seconds + "" "" + string.Join( "","", heard ) ) );
				module.Command( ""secret"", ""player"", ""selftest.secret"", ""x"", ( by, args ) => BoxkeeperResult.Done( args.Name ) );
				module.Page( ""main"", ""Hello"", ""waving_hand"", null, actor => new BoxkeeperTable { Title = ""For "" + actor.Name } );
				module.Setting( ""word"", ""Hello"", ""What to say."", value => value == ""rude"" ? ""That is rude."" : null );
				module.NumberSetting( ""size"", 5, 1, 10, ""A number."" );
				module.ChoiceSetting( ""mode"", ""on"", new List<string> { ""on"", ""off"" }, ""A choice."" );
				module.RankLimit( ""hats"", ""How many hats."" );
				module.EverySecond( () => seconds++ );
				module.OnEvent( e => heard.Add( e.Type ) );
				module.RefuseCommand( ( by, type, args ) => type == ""note"" ? ""No notes today."" : null );
				module.RefuseChat( ( player, text ) => null );
				module.RefuseJoin( player => ""Not today."" );
				module.Permission( ""selftest.more"", ""Do more."" );
				module.OnJoin( player => { } );
				module.OnLeave( ( steamId, name ) => heard.Add( name ) );
				module.OnChat( ( player, text ) => { } );
				module.Save( ""kept"" );
				module.Log( ""started"", null, ""It started with "" + module.Load() + "" and "" + module.LimitFor( ""hats"", """" ) );" );
			Check( "a module: " + module.Problem, module.State == "on" && module.Name == "Self test" && BoxkeeperModule.This() == null );
			Check( "its log", s.Bridge.Recent.Last().Type == "module.selftest.started" && s.Bridge.Recent.Last().Message == "It started with kept and -1" );
			foreach ( var run in module.Seconds ) run();
			Check( "its command", Do( s, User( Player ), "module.selftest.hello", null, text: "you" ).Message.StartsWith( "Hello you " ) && !Do( s, User( Player ), "module.selftest.hello", null, text: "you" ).Message.StartsWith( "Hello you 0" ) && new BoxkeeperChat( s ).Run( User( Player ), "!hi you" ).Ok );
			Check( "its permission", !Do( s, User( Mod ), "module.selftest.secret", Player ).Ok && Do( s, User( Owner ), "module.selftest.secret", Player ).Ok );
			Check( "its page", BoxkeeperViews.Menu( s, User( Player ), "module.selftest.main" ).Table.Title == "For Test" );
			Check( "its settings", s.Settings.Change( "selftest.word", "rude" ) == "That is rude." && s.Settings.Change( "Selftest.word", "Hey" ) == null && Do( s, Panel(), "module.selftest.hello", null, text: "" ).Message.StartsWith( "Hey" ) );
			Check( "a number", module.GetNumber( "size" ) == 5 && s.Settings.Change( "selftest.size", "11" ) != null && s.Settings.Change( "selftest.size", "7" ) == null && module.GetNumber( "size" ) == 7 );
			Check( "a choice", module.IsOn( "mode" ) && s.Settings.Change( "selftest.mode", "x" ) != null && s.Settings.Change( "selftest.mode", "off" ) == null && !module.IsOn( "mode" ) );
			Check( "a limit for ranks", s.Settings.Change( "limit.hats.player", "3" ) == null && module.LimitFor( "hats", Player ) == 3 && s.Settings.Describe().Any( x => x.Name == "limit.hats.moderator" && x.Value == "off" ) );
			Check( "it can refuse", Do( s, User( Mod ), "note", Player, text: "x" ).Message == "No notes today." && Do( s, Panel(), "note", Player, text: "x" ).Ok );
			Do( s, User( Mod ), "warn", Player, text: "x" );
			s.Modules.Tick();
			s.Modules.Left( Player, "Pat" );
			Check( "it hears", Do( s, Panel(), "module.selftest.hello", null, text: "" ).Message.EndsWith( "note,warn,Pat" ) );
			Check( "and does", module.Do( "warn", new BoxkeeperArgs { SteamId = Player, Reason = "x" } ).Ok && s.History.Of( Player )[0].By.Name == "Self test" );
			var about = BoxkeeperAbout.Describe( s );
			Check( "about it", about.Modules.Any( m => m.Id == "selftest" && m.State == "on" ) && about.Settings.Any( x => x.Name == "selftest.mode" && x.Choices.Count == 2 ) && about.Permissions.Any( p => p.Name == "selftest.secret" ) && about.Permissions.Any( p => p.Name == "selftest.more" && p.Help == "Do more." ) );
			Check( "nobody gets in", s.Modules.WhyNotJoin( null ) == "Not today." );
			Check( "without a player", Compiles( () => s.Modules.Joined( null ) ) && Compiles( () => s.Modules.Said( null, "" ) ) && s.Modules.WhyNotSay( null, "" ) == null );

			// Loading it again takes back what it added and keeps the values of its settings.
			module = Load( s, Begin + "module.Setting( \"word\", \"Hello\", \"x\" );" );
			Check( "loaded again", module.State == "on" && s.Commands.Find( "module.selftest.hello" ) == null && s.Commands.FindWord( "hi" ) == null && module.Get( "word" ) == "Hey" );
			Check( "old settings are gone", s.Settings.Change( "selftest.size", "7" ) != null && !s.Settings.Describe().Any( x => x.Name.StartsWith( "limit.hats" ) ) );
			Check( "and rules", s.Modules.WhyNotJoin( null ) == null && BoxkeeperAbout.Describe( s ).Permissions.All( p => p.Name != "selftest.more" ) );
			Check( "and pages", BoxkeeperViews.Menu( s, User( Player ), "module.selftest.main" ).Page == "players" );

			// Broken ones, each followed by a ban, because that has to go on working.
			void Broken( string what, string source, string problem, string file = null )
			{
				var broken = file == null ? Load( s, source ) : Load( s, source, file );
				Check( what + ": " + broken.State + " " + broken.Problem, broken.State == "failed" && broken.Problem.Contains( problem ) );
				Do( s, Panel(), "unban", Player );
				Check( what + ", and bans still work", Do( s, User( Mod ), "ban", Player, 10, "x" ).Ok && s.Bans.Find( Player ) != null && s.Commands.FindWord( "stays" ) == null );
			}
			var stays = "module.Command( \"stays\", \"\", null, \"x\", ( by, args ) => null );\n";
			Broken( "a mistake in the text", Begin + stays + "module.OnEvent( e => { ", "Expected" );
			Broken( "a mistake at the start", Begin + stays + "throw new Exception( \"on purpose\" );", "on purpose" );
			Broken( "a command that is taken", Begin + stays + "module.Command( \"ban\", \"\", null, \"x\", ( by, args ) => null );", "already is a command" );
			Broken( "bad module.json", Begin, "module.json", "{" );
			Broken( "one for a newer version", Begin, "newer version", "{\"rules\":99}" );

			module = Load( s, Begin + "module.Setting( \"a\", \"b\", \"x\" );\nmodule.Log( \"x\", null, new BoxkeeperServer().Text );\npublic sealed class BoxkeeperServer { public string Text => \"another one\"; }" );
			Check( "a class with a name that is taken: " + module.Problem, module.State == "on" && s.Bridge.Recent.Any( e => e.Message == "another one" ) );
			Do( s, Panel(), "unban", Player );
			Check( "and bans still work", Do( s, User( Mod ), "ban", Player, 10, "x" ).Ok );

			module = Load( s, Begin + stays + "module.OnEvent( e => throw new Exception( \"again\" ) );" );
			for ( var i = 0; i < 6; i++ )
			{
				Do( s, Panel(), "note", Player, text: "x" );
				s.Modules.Tick();
				if ( i == 0 ) Check( "one mistake is fine", module.State == "on" && module.Problem == "again" );
			}
			Check( "many aren't", module.State == "stopped" && s.Commands.FindWord( "stays" ) == null && s.Bridge.Recent.Any( e => e.Type == "addon.module" && e.Message.Contains( "again" ) ) );
			foreach ( var bad in new[] { "", "limit", "A", "a b", "../a", "1a", new string( 'a', 31 ), null } ) Check( "not a name " + bad, !BoxkeeperModules.IsId( bad ) );
			Check( "a name", BoxkeeperModules.IsId( "my-module2" ) );
		}
		finally { DeleteModule(); }
	}

	void IncludedModules()
	{
		var s = Make();
		for ( var count = s.Modules.Reload(); count > 0; count-- ) s.Modules.Tick();
		foreach ( var id in new[] { "welcome", "filter", "afk", "votes", "slots" } )
		{
			var module = s.Modules.All().FirstOrDefault( m => m.Id == id );
			Check( "module " + id + " " + module?.Problem, module?.State == "on" && module.Author == "Boxkeeper" );
			if ( module == null ) continue;
			foreach ( var run in module.Seconds ) run();
			foreach ( var run in module.Left ) run( Player, "Pat" );
			Check( id + " works without players " + module.Problem, module.State == "on" && module.Problem == null );
			foreach ( var run in module.Joined ) Check( id + " joined", Compiles( () => run( null ) ) );
			foreach ( var run in module.Said ) Check( id + " said", Compiles( () => run( null, "x" ) ) );
			foreach ( var rule in module.ChatRules ) Check( id + " chat", Compiles( () => rule( null, "x" ) ) );
		}

		Check( "nothing to vote on", Do( s, User( Player ), "module.votes.yes", null ).Message.StartsWith( "There is no vote" ) );
		Check( "not a question for players", !Do( s, User( Player ), "module.votes.vote", null, text: "x" ).Ok );
		Check( "a question", Do( s, User( Mod ), "module.votes.vote", null, text: "Change the map?" ).Ok && !Do( s, User( Mod ), "module.votes.vote", null, text: "Again?" ).Ok );
		Check( "only people who are here vote", Do( s, User( Player ), "module.votes.no", null ).Message.StartsWith( "Only players" ) );
		var kick = s.Commands.Find( "module.votes.votekick" );
		Check( "not twice at once", kick.Run( User( Player ), new BoxkeeperArgs { SteamId = Mod, Name = "M", Reason = "x" } ).Message.StartsWith( "There already" ) );
		var votes = s.Modules.All().First( m => m.Id == "votes" );
		s.Modules.Reload();
		for ( var i = 0; i < 4; i++ ) s.Modules.Tick();
		kick = s.Commands.Find( "module.votes.votekick" );
		Check( "not staff", kick.Run( User( Player ), new BoxkeeperArgs { SteamId = Mod, Name = "M", Reason = "x" } ).Message.Contains( "staff" ) );
		Check( "not without a reason", kick.Run( User( Player ), new BoxkeeperArgs { SteamId = Stranger, Name = "S", Reason = "" } ).Message.StartsWith( "Say why" ) );
		Check( "not with too few", kick.Run( User( Player ), new BoxkeeperArgs { SteamId = Stranger, Name = "S", Reason = "x" } ).Message.Contains( "at least " ) );
	}

	BoxkeeperServer _endless;
	BoxkeeperModule _never;

	/// <summary>The engine ends this one in a way that nothing can catch, so whatever comes after it in the same tick doesn't run.</summary>
	void CallEndless()
	{
		_endless = Make();
		_never = Load( _endless, Begin + "module.Command( \"endless\", \"\", null, \"x\", ( by, args ) => { while ( true ) { } } );" );
		DeleteModule();
		Do( _endless, Panel(), "module.selftest.endless", null );
		Log.Error( "[selftest] FAIL the endless module came back" );
	}

	void AfterEndless()
	{
		Check( "it is still on", _never != null && _never.State == "on" );
		_endless.Modules.Tick();
		Check( "it is stopped", _never.State == "stopped" && _never.Problem.Contains( "too long" ) && _endless.Commands.FindWord( "endless" ) == null );
		Check( "and bans still work", Do( _endless, User( Mod ), "ban", Player, 10, "x" ).Ok );
	}

	static string Hardware()
	{
		try { return BoxkeeperHardwareLink.Id( "x" ); }
		catch ( Exception ) { return null; }
	}

	/// <summary>The methods that need a player, called without one, because a method that can't compile only shows it when it runs.</summary>
	void Refusals()
	{
		var players = new BoxkeeperPlayers();
		Check( "no freeze", !players.IsFrozen( Player ) && !players.IsGod( null ) );
		players.HoldFrozen();
		players.EndWatching();
		players.SendHidden();
		Check( "nobody watches", !players.IsWatching( Player ) && !players.IsWatching( null ) );
		Check( "nothing to stop", !players.Stops( null, null ) );
		Check( "god", players.SetGod( Player, true ) && players.IsGod( Player ) && !players.SetGod( Player, true ) && players.SetGod( Player, false ) && !players.SetGod( Player, false ) );
		Check( "vanishing", players.SetVanished( Mod, true ) && !players.SetVanished( Mod, true ) && players.HasVanished( Mod ) && players.IsUnseen( Mod ) && !players.IsUnseen( Player ) && !players.IsUnseen( null ) );
		players.EndVanishing();
		Check( "it goes on", players.HasVanished( Mod ) );
		players.MayVanish = id => id != Mod;
		players.EndVanishing();
		Check( "until their rank doesn't allow it", !players.HasVanished( Mod ) && players.SetVanished( Mod, true ) );
		players.Left( Mod );
		Check( "or they leave", !players.IsUnseen( Mod ) );
		var staff = Make();
		staff.Players.SetVanished( Mod, true );
		Check( "staff see who has", staff.Flags( Mod ).Contains( "unseen" ) && staff.Players.MayVanish( Mod ) && !staff.Players.MayVanish( Player ) );
		Check( "only in the game", !Do( staff, User( Mod ), "vanish", null ).Ok && !Do( staff, User( Player ), "vanish", null ).Ok && !Do( staff, Panel(), "vanish", null ).Ok );
		staff.Players.SetVanished( Mod, false );
		var commands = Make().Commands;
		players.HoldJailed( new List<string> { Player }, null );
		players.HoldJailed( new List<string>(), new BoxkeeperPlace() );
		foreach ( var type in new[] { "freeze", "unfreeze", "god", "ungod" } )
			Check( type + " has a button for it", commands.FindWord( type ).Type == type && commands.Find( type ).Shown( Player ) == !type.StartsWith( "un" ) );
		players.Left( Player );

		var visits = Make().Visits;
		Check( "asking for the computer", Compiles( () => visits.Computer( null, null, null, null ) ) );
		Check( "a visit", Compiles( () => visits.Joined( null ) ) && Compiles( () => visits.Begin( null ) ) && Compiles( () => visits.Left( null ) ) && Compiles( () => visits.Check( null ) ) );
	}

	/// <summary>Whether a method works at all. Without a player it stops with another error.</summary>
	static bool Compiles( Action call )
	{
		try { call(); }
		catch ( Exception e ) { return !e.Message.Contains( "supported" ) && !e.Message.Contains( "unavailable" ); }
		return true;
	}
}
