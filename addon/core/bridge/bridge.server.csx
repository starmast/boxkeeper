/// <summary>The addon's side of the file link with the panel. See protocol/README.md.</summary>
public sealed class BoxkeeperBridge
{
	/// <summary>Events in one file. The panel works out the files' names with this, so another number needs a new version of the protocol.</summary>
	public const int EventsPerFile = 100;

	/// <summary>
	/// What the panel can catch up on after it was away. Each start of the server begins a new file, so this has to be enough for one that
	/// keeps crashing too. Full files take about 3 KB.
	/// </summary>
	const int KeepFiles = 2000;

	/// <summary>A second copy of the newest file, which is the only one that is written more than once.</summary>
	const string Spare = "events/last.bak";

	/// <summary>How the types of chat, kills and building begin. There are many of them, and they are deleted after a while.</summary>
	const string Logs = "log.";

	/// <summary>What stays of one that was deleted. Its number has to stay, or the panel would think that something is missing.</summary>
	const string Deleted = "log.deleted";

	/// <summary>How many seconds those wait, so that they are written together and repeats become one.</summary>
	const double LogsWait = 10;

	const int KeepRecent = 100;
	const int KeepLogged = 200;
	const long GiveUpAfter = 30;
	const long LongestExpiry = 7 * 86400;

	BoxkeeperHandledFile _handled;
	readonly Queue<BoxkeeperEvent> _unsent = new();
	readonly Dictionary<string, long> _unreadable = new();

	/// <summary>What is in the newest file so far.</summary>
	List<BoxkeeperEvent> _written = new();

	/// <summary>The last things that happened, oldest first, for the in-game log.</summary>
	public readonly List<BoxkeeperEvent> Recent = new();

	/// <summary>The last chat, kills and building, oldest first. Apart from the others, because they would push those out.</summary>
	public readonly List<BoxkeeperEvent> Logged = new();

	readonly List<BoxkeeperEvent> _waitingLogs = new();
	double _logsSince;

	/// <summary>What the modules haven't been told yet.</summary>
	List<BoxkeeperEvent> _unheard = new();

	/// <summary>The files that may have something in them to delete, the oldest first, and the last one that has nothing left.</summary>
	Queue<string> _toClean;
	string _clean = "";
	double _nextClean;

	/// <summary>
	/// Stands for this run of the server. Event numbers start again with each one, so if a host puts back an older copy of the files,
	/// new events can't be mistaken for ones the panel already has. It starts with the time, so that sorting gives the order.
	/// </summary>
	public readonly string Epoch = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString( "D13" ) + Guid.NewGuid().ToString( "N" ).Substring( 0, 8 );

	/// <summary>The number of the last event that was written.</summary>
	public long Seq { get; private set; }

	/// <summary>The number of the last one that the panel should hear about at once, which chat and the like aren't worth.</summary>
	public long News { get; private set; }

	public BoxkeeperBridge()
	{
		if ( !BoxkeeperStore.LoadState( "handled", ReadHandled ) )
		{
			_handled = new BoxkeeperHandledFile();
			SaveHandled();
		}

		RepairNewest();

		// Read back what happened before the restart, newest first. A few files are enough, unless the server kept restarting.
		foreach ( var file in EventFiles().OrderByDescending( f => f ).Take( 50 ) )
		{
			if ( Recent.Count >= KeepRecent ) break;
			var events = ReadBack( file );
			Recent.InsertRange( 0, events.Where( e => IsForTheLog( e ) ) );
			Logged.InsertRange( 0, events.Where( e => IsLog( e ) && e.Type != Deleted ) );
		}
		if ( Recent.Count > KeepRecent ) Recent.RemoveRange( 0, Recent.Count - KeepRecent );
		if ( Logged.Count > KeepLogged ) Logged.RemoveRange( 0, Logged.Count - KeepLogged );
	}

	static List<string> EventFiles() => FileSystem.Data.FindFile( BoxkeeperStore.Root + "/events", "*.msg" ).ToList();

	static List<BoxkeeperEvent> ReadBack( string file ) => ReadFile( BoxkeeperStore.Root + "/events/" + file )?.Events ?? new();

	/// <summary>Null when the file is damaged.</summary>
	static BoxkeeperEventFile ReadFile( string path )
	{
		try
		{
			var body = BoxkeeperFrame.Decode( BoxkeeperStore.ReadBytes( path ) );
			if ( body != null ) return JsonSerializer.Deserialize<BoxkeeperEventFile>( body, BoxkeeperStore.Options );
		}
		catch ( Exception e ) { BoxkeeperDebug.Warn( "Couldn't read " + path + ": " + e.Message ); }
		return null;
	}

	/// <summary>If the server ended while it was writing the newest file, puts back what was in it. The panel may not have read that yet.</summary>
	static void RepairNewest()
	{
		var spare = BoxkeeperStore.Root + "/" + Spare;
		if ( !FileSystem.Data.FileExists( spare ) ) return;
		var good = ReadFile( spare );
		if ( good?.Events == null || good.Events.Count == 0 ) return;

		var newest = BoxkeeperStore.Root + "/" + EventPath( good.Epoch, good.Events[0].Seq );
		if ( !FileSystem.Data.FileExists( newest ) || ReadFile( newest ) != null ) return;
		try { FileSystem.Data.WriteAllBytes( newest, BoxkeeperStore.ReadBytes( spare ) ); }
		catch ( Exception e ) { BoxkeeperDebug.Warn( "Couldn't repair " + newest + ": " + e.Message ); }
	}

	/// <summary>
	/// Replies to the panel's own requests repeat what the event for the action already says, and the computer comes with every visit.
	/// </summary>
	static bool IsForTheLog( BoxkeeperEvent e ) => e != null && !string.IsNullOrEmpty( e.Message ) && !e.Type.StartsWith( "command." ) && !IsLog( e ) && !e.Type.StartsWith( "player.computer" );

	static bool IsLog( BoxkeeperEvent e ) => e?.Type != null && e.Type.StartsWith( Logs );

	bool ReadHandled( string json )
	{
		_handled = JsonSerializer.Deserialize<BoxkeeperHandledFile>( json, BoxkeeperStore.Options );
		return _handled != null && _handled.Ids != null;
	}

	void SaveHandled() => BoxkeeperStore.SaveState( "handled", JsonSerializer.Serialize( _handled, BoxkeeperStore.Options ) );

	/// <summary>Records something that happened. It is written on the next <see cref="Flush"/>.</summary>
	public void Emit( BoxkeeperEvent e )
	{
		e.At = BoxkeeperStore.Now();
		_unsent.Enqueue( e );
		if ( !IsForTheLog( e ) ) return;
		Recent.Add( e );
		if ( Recent.Count > KeepRecent ) Recent.RemoveAt( 0 );
		if ( _unheard.Count < 200 ) _unheard.Add( e );
	}

	/// <summary>What happened since the last time this was asked.</summary>
	public List<BoxkeeperEvent> TakeHeard()
	{
		var heard = _unheard;
		_unheard = new List<BoxkeeperEvent>();
		return heard;
	}

	/// <summary>
	/// Records chat, a kill or something that was built. It waits a little before it is written, and if the same happens again until then, it only
	/// counts up. If the server crashes, the last ones are lost.
	/// </summary>
	public void Note( string kind, BoxkeeperActor by, string steamId, string name, string message )
	{
		message = BoxkeeperText.Clean( message, 400 );
		var same = _waitingLogs.FirstOrDefault( l => l.Type == Logs + kind && l.SteamId == steamId && l.Actor?.SteamId == by?.SteamId && l.Message == message );
		if ( same != null )
		{
			same.Count = (same.Count ?? 1) + 1;
			return;
		}
		if ( _waitingLogs.Count == 0 ) _logsSince = RealTime.NowDouble;
		var e = new BoxkeeperEvent { At = BoxkeeperStore.Now(), Type = Logs + kind, Actor = by, SteamId = steamId, Name = name, Message = message };
		_waitingLogs.Add( e );
		Logged.Add( e );
		if ( Logged.Count > KeepLogged ) Logged.RemoveAt( 0 );
	}

	/// <summary>Puts them before what is about to be written, because they happened before it.</summary>
	void TakeWaitingLogs()
	{
		if ( _waitingLogs.Count == 0 || (_unsent.Count == 0 && RealTime.NowDouble - _logsSince < LogsWait) ) return;
		var others = _unsent.ToList();
		_unsent.Clear();
		foreach ( var log in _waitingLogs )
		{
			if ( log.Count > 1 ) log.Message += " × " + log.Count;
			_unsent.Enqueue( log );
		}
		foreach ( var other in others ) _unsent.Enqueue( other );
		_waitingLogs.Clear();
	}

	/// <summary>Whether something happened that isn't written yet. Chat and the like don't count, because those wait on purpose.</summary>
	public bool IsWaiting => _unsent.Count > 0;

	/// <summary>Writes waiting events. If a write fails, they stay in the queue for next time.</summary>
	public void Flush()
	{
		TakeWaitingLogs();
		while ( _unsent.Count > 0 )
		{
			var isNewFile = Seq % EventsPerFile == 0;
			var events = isNewFile ? new List<BoxkeeperEvent>() : _written.ToList();
			var added = _unsent.Take( EventsPerFile - events.Count ).ToList();
			for ( var i = 0; i < added.Count; i++ ) added[i].Seq = Seq + 1 + i;
			events.AddRange( added );

			var file = JsonSerializer.Serialize( new BoxkeeperEventFile { Epoch = Epoch, Events = events }, BoxkeeperStore.Options );
			BoxkeeperStore.Write( EventPath( Epoch, Seq + 1 ), file );
			BoxkeeperStore.Write( Spare, file ); // Second, so that one of the two is always whole.
			_written = events;
			Seq += added.Count;
			if ( added.Any( e => !IsLog( e ) ) ) News = Seq;
			for ( var i = 0; i < added.Count; i++ ) _unsent.Dequeue();
			if ( isNewFile ) DeleteOldEvents();
		}
	}

	/// <summary>Files from this run count as the newest, even if the server's clock was set back.</summary>
	void DeleteOldEvents()
	{
		foreach ( var file in EventFiles().OrderByDescending( f => f.StartsWith( Epoch ) ).ThenByDescending( f => f ).Skip( KeepFiles ).ToList() )
			FileSystem.Data.DeleteFile( BoxkeeperStore.Root + "/events/" + file );
	}

	/// <summary>
	/// Deletes chat, kills and building that are older than this many days. It looks at one file each time, because there can be many. Once it has
	/// seen them all, it waits for an hour.
	/// </summary>
	public void DeleteOldLogs( int days )
	{
		if ( _toClean == null )
		{
			if ( RealTime.NowDouble < _nextClean ) return;
			_nextClean = RealTime.NowDouble + 3600;
			_toClean = new Queue<string>();
			foreach ( var name in EventFiles().Where( f => string.CompareOrdinal( f, _clean ) > 0 ).OrderBy( f => f ) ) _toClean.Enqueue( name );
		}
		if ( _toClean.Count == 0 )
		{
			_toClean = null;
			return;
		}

		var file = _toClean.Dequeue();
		var path = "events/" + file;
		var isNewest = Seq > 0 && path == EventPath( Epoch, Seq );
		var events = isNewest ? _written : ReadBack( file );
		if ( events.Count == 0 ) return;
		var before = BoxkeeperStore.Now() - days * 86400L;
		var old = events.Where( e => IsLog( e ) && e.Type != Deleted && e.At < before ).ToList();
		if ( old.Count > 0 )
		{
			var rest = events.Select( e => old.Contains( e ) ? new BoxkeeperEvent { Seq = e.Seq, At = e.At, Type = Deleted } : e ).ToList();
			var contents = JsonSerializer.Serialize( new BoxkeeperEventFile { Epoch = file.Substring( 0, file.LastIndexOf( '-' ) ), Events = rest }, BoxkeeperStore.Options );
			BoxkeeperStore.Write( path, contents );
			if ( isNewest )
			{
				BoxkeeperStore.Write( Spare, contents );
				_written = rest;
			}
		}
		if ( events[events.Count - 1].At >= before ) _toClean.Clear(); // The files after it are newer still.
		else if ( !isNewest ) _clean = file;
	}

	/// <summary>The file that an event belongs in.</summary>
	public static string EventPath( string epoch, long seq ) => "events/" + epoch + "-" + ((seq - 1) / EventsPerFile).ToString( "D6" ) + ".msg";

	/// <summary>Reads the inbox in the order things were sent and runs each command once.</summary>
	public void ReadInbox( Func<BoxkeeperCommand, BoxkeeperResult> run )
	{
		var folder = BoxkeeperStore.Root + "/inbox";
		foreach ( var file in FileSystem.Data.FindFile( folder, "*.msg" ).OrderBy( f => f ).ToList() )
		{
			// Each file on its own: one that is locked or damaged must not hold up the rest.
			try { ReadOne( folder + "/" + file, file, run ); }
			catch ( Exception e ) { TryAgainLater( folder + "/" + file, file, e.Message ); }
		}
	}

	void ReadOne( string path, string file, Func<BoxkeeperCommand, BoxkeeperResult> run )
	{
		var contents = BoxkeeperStore.ReadBytes( path );
		var other = WrongVersion( BoxkeeperFrame.VersionOf( contents ) );
		if ( other != null )
		{
			FileSystem.Data.DeleteFile( path );
			Emit( new BoxkeeperEvent { Type = "command.result", Command = IdIn( file ), Ok = false, Message = BoxkeeperSay.It( other ) } );
			return;
		}

		var body = BoxkeeperFrame.Decode( contents );
		if ( body == null )
		{
			TryAgainLater( path, file, BoxkeeperSay.It( "the file is incomplete or damaged" ) );
			return;
		}
		_unreadable.Remove( file );

		var command = Understand( body, BoxkeeperStore.Now(), out var problem );
		if ( command == null )
		{
			FileSystem.Data.DeleteFile( path );
			Emit( new BoxkeeperEvent { Type = "command.rejected", Message = BoxkeeperSay.It( problem ) } );
			return;
		}

		if ( _handled.Ids.ContainsKey( command.Id ) )
		{
			FileSystem.Data.DeleteFile( path );
			return;
		}

		// Remember it before acting. If the server dies in between, the panel sees no reply, which is safer than a command
		// that runs again after every crash.
		_handled.Ids[command.Id] = command.Expires;
		try { SaveHandled(); }
		catch ( Exception )
		{
			_handled.Ids.Remove( command.Id );
			throw;
		}

		if ( command.Language != null ) BoxkeeperSay.Remember();
		var result = command.Expires < BoxkeeperStore.Now() ? BoxkeeperResult.No( "It arrived too late, so nothing was done." ) : Attempt( run, command );
		Emit( new BoxkeeperEvent
		{
			Type = "command.result", Actor = command.Actor, Command = command.Id, Ok = result.Ok, Count = result.Count, Message = BoxkeeperSay.Again( result.Message, command.Language )
		} );
		FileSystem.Data.DeleteFile( path );
	}

	/// <summary>Why a command from another version can't be used, or null when the version is right or not known yet.</summary>
	public static string WrongVersion( int? version )
	{
		if ( version == null || version == BoxkeeperFrame.Version ) return null;
		return version > BoxkeeperFrame.Version
			? "Nothing was done, because the panel is newer than the addon on the server. Update the addon."
			: "Nothing was done, because the panel is older than the addon on the server. Update the panel.";
	}

	/// <summary>The ID in a command's file name, which looks like "(time)-(ID).msg". Null when there is none.</summary>
	public static string IdIn( string file )
	{
		var id = file.Substring( file.IndexOf( '-' ) + 1 ).Replace( ".msg", "" );
		return IsId( id ) ? id : null;
	}

	static BoxkeeperResult Attempt( Func<BoxkeeperCommand, BoxkeeperResult> run, BoxkeeperCommand command )
	{
		try { return run( command ); }
		catch ( Exception e )
		{
			BoxkeeperDebug.Error( "The command " + command.Type + " failed: " + e.Message );
			return BoxkeeperResult.No( "The addon hit an error: {0}", e.Message );
		}
	}

	/// <summary>Reads a command and checks its shape. Returns null and the problem when it can't be used.</summary>
	public static BoxkeeperCommand Understand( string body, long now, out string problem )
	{
		BoxkeeperCommand command = null;
		try { command = JsonSerializer.Deserialize<BoxkeeperCommand>( body, BoxkeeperStore.Options ); }
		catch ( Exception ) { }

		problem = null;
		if ( command == null ) problem = "It isn't a command.";
		else if ( !IsId( command.Id ) ) problem = "Its ID isn't valid.";
		else if ( command.Actor == null || string.IsNullOrEmpty( command.Type ) ) problem = "It doesn't say who sent it or what to do.";
		else if ( command.Expires - command.Issued > LongestExpiry || command.Expires - now > LongestExpiry ) problem = "It expires too far in the future.";
		if ( problem != null ) return null;
		command.Actor.Key = command.Key;
		return command;
	}

	static bool IsId( string id ) =>
		id != null && id.Length >= 8 && id.Length <= 64 && id.All( c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') );

	void TryAgainLater( string path, string file, string why )
	{
		if ( !_unreadable.TryGetValue( file, out var since ) )
		{
			_unreadable[file] = BoxkeeperStore.Now();
			return;
		}
		if ( BoxkeeperStore.Now() - since < GiveUpAfter ) return;

		try { FileSystem.Data.DeleteFile( path ); }
		catch ( Exception ) { return; }
		_unreadable.Remove( file );
		Emit( new BoxkeeperEvent { Type = "command.rejected", Message = BoxkeeperSay.It( "Gave up on {0}: {1}", file, why ) } );
	}

	/// <summary>Forgets command IDs that have expired, since those can't run again anyway.</summary>
	public void ForgetOld()
	{
		var old = _handled.Ids.Where( x => x.Value < BoxkeeperStore.Now() - 60 ).Select( x => x.Key ).ToList();
		if ( old.Count == 0 ) return;
		foreach ( var id in old ) _handled.Ids.Remove( id );
		SaveHandled();
	}
}
