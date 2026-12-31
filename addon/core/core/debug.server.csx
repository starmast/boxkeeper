/// <summary>
/// What goes wrong in Boxkeeper itself. It is said in the server's console, and kept for boxkeeper/debug.txt, which the owner can add to a bug report.
/// </summary>
public static class BoxkeeperDebug
{
	static readonly BoxkeeperDebugLog Own = new();

	public static void Error( string message )
	{
		if ( Own.Add( message ) ) Log.Error( "[Boxkeeper] " + message );
	}

	public static void Warn( string message )
	{
		if ( Own.Add( message ) ) Log.Warning( "[Boxkeeper] " + message );
	}

	public static void Start() => Own.Start();

	/// <param name="server">Null when Boxkeeper couldn't start.</param>
	public static void SaveIfNeeded( BoxkeeperServer server ) => Own.SaveIfNeeded( server );

	public static void Save( BoxkeeperServer server ) => Own.Save( server );
}

/// <summary>
/// Writes debug.txt by itself after each start and when something new goes wrong, because after a crash nobody can ask for it. It is always in English, and
/// says nothing about who plays here. It has to work when nothing else does, so it doesn't rely on the rest of Boxkeeper.
/// </summary>
public sealed class BoxkeeperDebugLog
{
	/// <summary>For people.</summary>
	public const string Path = BoxkeeperStore.Root + "/debug.txt";

	/// <summary>The same as data, for after the next start.</summary>
	const string Memory = "debug.msg";

	const int MostProblems = 30;
	const int MostStarts = 10;
	const int MostEvents = 50;
	const int Longest = 500;

	/// <summary>How many seconds the same problem isn't said again. Some would come four times a second.</summary>
	const long Quiet = 600;

	/// <summary>How many seconds a problem that only came again waits until it is written down.</summary>
	const long Wait = 60;

	BoxkeeperDebugFile _file = new();
	readonly Dictionary<string, long> _said = new();
	bool _isNew;
	bool _isOlder;
	long _notBefore;

	/// <summary>Reads what the last run left, and notes that a new one began.</summary>
	public void Start()
	{
		var before = _file.Problems;
		BoxkeeperDebugFile kept = null;
		try { kept = JsonSerializer.Deserialize<BoxkeeperDebugFile>( Read( Memory ), BoxkeeperStore.Options ); }
		catch ( Exception ) { }
		_file = kept?.Problems == null || kept.Starts == null ? new BoxkeeperDebugFile() : kept;
		_file.Problems.AddRange( before );
		Shorten();

		var last = _file.Starts.LastOrDefault();
		if ( last != null ) last.Seen = Math.Max( last.Seen, LastSign() );
		_file.Starts.Add( new BoxkeeperDebugStart { At = BoxkeeperStore.Now(), Version = BoxkeeperHost.Version, Game = Game.Ident } );
		while ( _file.Starts.Count > MostStarts ) _file.Starts.RemoveAt( 0 );
		_isNew = true;
	}

	/// <summary>The addon's heartbeat is written every two seconds, so the old one says until when the last run went on.</summary>
	static long LastSign()
	{
		try { return JsonSerializer.Deserialize<BoxkeeperSnapshot>( Read( "snapshot.msg" ), BoxkeeperStore.Options )?.At ?? 0; }
		catch ( Exception ) { return 0; }
	}

	/// <summary>"null" when the file isn't there or is damaged.</summary>
	static string Read( string name )
	{
		var path = BoxkeeperStore.Root + "/" + name;
		return (FileSystem.Data.FileExists( path ) ? BoxkeeperFrame.Decode( BoxkeeperStore.ReadBytes( path ) ) : null) ?? "null";
	}

	/// <summary>Keeps a problem. Returns whether it should be said too, or was a moment ago.</summary>
	public bool Add( string message )
	{
		var now = BoxkeeperStore.Now();
		message = Hide( BoxkeeperText.Clean( message, Longest ) );
		var known = _file.Problems.FirstOrDefault( p => p.Message == message && p.Version == BoxkeeperHost.Version );
		if ( known == null )
		{
			_file.Problems.Add( new BoxkeeperDebugProblem { First = now, Last = now, Count = 1, Message = message, Version = BoxkeeperHost.Version } );
			Shorten();
			_isNew = true;
		}
		else
		{
			known.Last = now;
			known.Count++;
			_isOlder = true;
		}

		if ( _said.TryGetValue( message, out var said ) && now - said < Quiet ) return false;
		if ( _said.Count > 200 ) _said.Clear();
		_said[message] = now;
		return true;
	}

	/// <summary>Forgets those that didn't come up for the longest time.</summary>
	void Shorten()
	{
		while ( _file.Problems.Count > MostProblems ) _file.Problems.Remove( _file.Problems.OrderBy( p => p.Last ).First() );
	}

	public void SaveIfNeeded( BoxkeeperServer server )
	{
		var now = BoxkeeperStore.Now();
		if ( now < _notBefore || (!_isNew && !_isOlder) ) return;
		if ( !_isNew && _file.Problems.Count > 0 && now - _file.Written < Wait ) return;
		Save( server );
	}

	public void Save( BoxkeeperServer server )
	{
		// If this fails, not again at once. The problem is kept, and would be a reason to write.
		_notBefore = BoxkeeperStore.Now() + Wait;
		_file.Written = BoxkeeperStore.Now();
		BoxkeeperStore.Write( Memory, JsonSerializer.Serialize( _file, BoxkeeperStore.Options ) );
		FileSystem.Data.WriteAllText( Path, Text( server ) );
		_isNew = false;
		_isOlder = false;
		_notBefore = 0;
	}

	/// <summary>What is in debug.txt.</summary>
	public string Text( BoxkeeperServer server )
	{
		var now = BoxkeeperStore.Now();
		var text = new List<string>
		{
			"Boxkeeper's debug file, for a bug report. It leaves out who plays here and what they said.",
			"If the server crashed, its own log helps too: the newest files in the server's folder \"logs\". Those have names, Steam IDs and chat in them.",
			"",
			"Written: " + Time( now ),
			"Boxkeeper: " + BoxkeeperHost.Version + ", files of version " + BoxkeeperFrame.Version,
			"Gamemode: " + Game.Ident,
			"Map: " + Networking.MapName,
			"Players: " + Connection.All.Count() + " of " + Networking.MaxPlayers
		};
		if ( server == null ) text.Add( "Boxkeeper couldn't start. The last problem below says why." );
		else
		{
			Part( text, "Modules", () => Modules( server ) );
			Part( text, "Settings", () => Settings( server ) );
		}
		Part( text, "Saved files", () => SavedFiles() );
		Part( text, "Starts", () => _file.Starts.Select( s => Describe( s, now ) ).ToList() );
		Part( text, "What went wrong lately", () => _file.Problems.OrderBy( p => p.Last ).Select( p => Describe( p ) ).ToList() );
		if ( server != null )
			Part( text, "What happened lately, without who and why", () => server.Bridge.Recent.TakeLast( MostEvents ).Select( e => Time( e.At ) + "  " + e.Type ).ToList() );
		return string.Join( "\n", text ) + "\n";
	}

	/// <summary>One that doesn't work must not take the others with it.</summary>
	static void Part( List<string> text, string title, Func<List<string>> lines )
	{
		text.Add( "" );
		text.Add( title + ":" );
		try
		{
			var all = lines();
			foreach ( var line in all ) text.Add( "- " + line );
			if ( all.Count == 0 ) text.Add( "- none" );
		}
		catch ( Exception e ) { text.Add( "- unknown, because of: " + Hide( BoxkeeperText.Clean( e.Message, Longest ) ) ); }
	}

	static List<string> Modules( BoxkeeperServer server ) => server.Modules.All()
		.Select( m => m.Id + " " + m.Version + ", " + m.State + (string.IsNullOrEmpty( m.Problem ) ? "" : ": " + Hide( BoxkeeperText.Clean( m.Problem, Longest ) )) ).ToList();

	/// <summary>All of Boxkeeper's own, and those from modules and the gamemode that someone changed. What the owner wrote for players isn't shown.</summary>
	static List<string> Settings( BoxkeeperServer server )
	{
		var lines = new List<string>();
		foreach ( var setting in server.Settings.Describe() )
		{
			var isOwn = !setting.Name.Contains( '.' ) || setting.Name.StartsWith( "limit." );
			if ( !isOwn && !server.Settings.IsChanged( setting.Name ) ) continue;
			var isPlain = isOwn ? setting.Name != "appeal" && setting.Name != "reasons" : setting.Choices != null || double.TryParse( setting.Value, out var number );
			lines.Add( setting.Name + ": " + (isPlain || setting.Value == "off" || setting.Value == "" ? setting.Value : "(set)") );
		}
		return lines;
	}

	static List<string> SavedFiles() => FileSystem.Data.FindFile( BoxkeeperStore.Root + "/state", "*.msg" ).OrderBy( f => f ).ToList();

	string Describe( BoxkeeperDebugStart start, long now )
	{
		var line = Time( start.At ) + "  Boxkeeper " + start.Version + ", " + start.Game;
		if ( start == _file.Starts.Last() ) return line + ", running for " + Length( now - start.At );
		return line + (start.Seen < start.At ? ", no sign of life" : ", last sign of life after " + Length( start.Seen - start.At ));
	}

	static string Describe( BoxkeeperDebugProblem p ) =>
		Time( p.Last ) + "  " + p.Message + (p.Count > 1 ? " (" + p.Count + " times since " + Time( p.First ) + ")" : "") + (p.Version == BoxkeeperHost.Version ? "" : " (Boxkeeper " + p.Version + ")");

	static string Time( long at ) => DateTimeOffset.FromUnixTimeSeconds( at ).ToString( "yyyy-MM-dd HH:mm:ss" ) + " UTC";

	static string Length( long seconds ) => seconds < 120 ? seconds + " s" : seconds < 7200 ? seconds / 60 + " min" : seconds / 3600 + " h " + seconds % 3600 / 60 + " min";

	/// <summary>Takes out what says who or where someone is.</summary>
	public static string Hide( string text )
	{
		text = Regex.Replace( text, "[a-zA-Z][a-zA-Z0-9+.-]*://[^ \"'<>]+", "[address]" );
		text = Regex.Replace( text, "7656119[0-9]{10}", "[Steam ID]" );
		text = Regex.Replace( text, "(?<![0-9.])[0-9]{1,3}([.][0-9]{1,3}){3}(?![0-9.]*[0-9])", "[IP]" );
		foreach ( var name in Connection.All.Select( c => c.DisplayName ).Where( n => n != null && n.Length > 2 ).OrderByDescending( n => n.Length ).ToList() )
			text = Regex.Replace( text, "(?<![a-zA-Z0-9_])" + Regex.Escape( name ) + "(?![a-zA-Z0-9_])", "[player]" );
		return text;
	}
}

public sealed class BoxkeeperDebugFile
{
	public long Written { get; set; }

	/// <summary>The last one is this run.</summary>
	public List<BoxkeeperDebugStart> Starts { get; set; } = new();

	public List<BoxkeeperDebugProblem> Problems { get; set; } = new();
}

public sealed class BoxkeeperDebugStart
{
	public long At { get; set; }

	/// <summary>When this run last wrote its heartbeat. The next one fills it in.</summary>
	public long Seen { get; set; }

	public string Version { get; set; }
	public string Game { get; set; }
}

public sealed class BoxkeeperDebugProblem
{
	public long First { get; set; }
	public long Last { get; set; }
	public long Count { get; set; }
	public string Message { get; set; }

	/// <summary>The version of Boxkeeper that it happened with.</summary>
	public string Version { get; set; }
}
