/// <summary>
/// Optional parts that owners add. Each is a folder in boxkeeper/modules with a module.json and a module.csx. Its script runs apart from everyone
/// else's, so one that is broken, or uses a name that is taken, can't stop Boxkeeper from working. See docs/modules.md.
/// </summary>
public sealed class BoxkeeperModules
{
	/// <summary>The version of what docs/modules.md promises. It goes up when something is added that a module may need.</summary>
	public const int Rules = 1;

	public const string Folder = BoxkeeperStore.Root + "/modules";

	/// <summary>After this many mistakes a module is stopped.</summary>
	const int MostErrors = 5;

	static readonly BoxkeeperModule[] Now = new BoxkeeperModule[1];

	readonly BoxkeeperServer _server;
	readonly List<BoxkeeperModule> _all = new();
	readonly Queue<string> _waiting = new();

	/// <summary>
	/// The module that is running. The engine ends a script that runs for too long in a way that nothing can catch, so whoever is still in here
	/// at the next tick never came back.
	/// </summary>
	BoxkeeperModule _inside;

	double _nextSecond;

	public BoxkeeperModules( BoxkeeperServer server ) { _server = server; }

	/// <summary>The module whose script is starting, or null.</summary>
	public static BoxkeeperModule Starting() => Now[0];

	public List<BoxkeeperModule> All() => _all;

	/// <summary>Takes every module out and looks at the folder again. They start one by one in the next ticks. Returns how many there are.</summary>
	public int Reload()
	{
		foreach ( var module in _all ) TakeOut( module );
		_all.Clear();
		_waiting.Clear();
		if ( FileSystem.Data.DirectoryExists( Folder ) )
			foreach ( var id in FileSystem.Data.FindDirectory( Folder ).OrderBy( f => f ) )
				if ( FileSystem.Data.FindFile( Folder + "/" + id, "module.*" ).Any() ) _waiting.Enqueue( id ); // The panel can't delete folders, only what is in them.
		return _waiting.Count;
	}

	/// <summary>Runs last in each of Boxkeeper's ticks, so that a module that never comes back holds up nothing else.</summary>
	public void Tick()
	{
		if ( _inside != null )
		{
			var stuck = _inside;
			_inside = null;
			Now[0] = null;
			Stop( stuck, "stopped", "It ran for too long." );
		}
		if ( _waiting.Count > 0 ) Start( _waiting.Dequeue() );

		foreach ( var e in _server.Bridge.TakeHeard() )
			foreach ( var module in Running() )
				if ( module.Prefix == "" || !e.Type.StartsWith( module.Prefix ) )
					foreach ( var run in module.Heard.ToList() ) Call( module, () => run( e ) );

		if ( RealTime.NowDouble < _nextSecond ) return;
		_nextSecond = RealTime.NowDouble + 1;
		foreach ( var module in Running() )
			foreach ( var run in module.Seconds.ToList() ) Call( module, run );
	}

	List<BoxkeeperModule> Running() => _all.Where( m => m.State == "on" ).ToList();

	/// <summary>Whether a folder's name can stand for a module. "limit" would meet the names of Boxkeeper's own settings.</summary>
	public static bool IsId( string id ) =>
		!string.IsNullOrEmpty( id ) && id.Length <= 30 && id != "limit" && id[0] >= 'a' && id[0] <= 'z' && id.All( c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' );

	void Start( string id )
	{
		var module = new BoxkeeperModule( _server, id, "module." + id + "." );
		_all.Add( module );
		var path = Folder + "/" + id + "/";
		string problem = null;
		if ( !IsId( id ) ) problem = "The folder's name can only have small letters, numbers and -, and has to start with a letter.";
		else if ( !FileSystem.Data.FileExists( path + "module.json" ) || !FileSystem.Data.FileExists( path + "module.csx" ) ) problem = "A module needs the files module.json and module.csx.";
		else
		{
			try
			{
				problem = Read( module, FileSystem.Data.ReadAllText( path + "module.json" ) );
				if ( problem == null ) problem = RunScript( module, FileSystem.Data.ReadAllText( path + "module.csx" ) );
			}
			catch ( Exception e ) { problem = e.Message; }
		}

		if ( problem != null ) Stop( module, "failed", problem );
		else Log.Info( "[Boxkeeper] The module \"" + module.Name + "\" " + module.Version + " is on." );
	}

	/// <summary>Reads module.json. Returns why the module can't be used, or null.</summary>
	public static string Read( BoxkeeperModule module, string json )
	{
		BoxkeeperModuleFile file = null;
		try { file = JsonSerializer.Deserialize<BoxkeeperModuleFile>( json, BoxkeeperStore.Options ); }
		catch ( Exception ) { }
		if ( file == null ) return "Its module.json can't be read.";
		var name = BoxkeeperText.Clean( file.Name, 40 );
		if ( name != "" ) module.Name = name;
		module.Version = BoxkeeperText.Clean( file.Version, 20 );
		module.Author = BoxkeeperText.Clean( file.Author, 40 );
		return file.Rules > Rules ? "It needs a newer version of Boxkeeper." : null;
	}

	/// <summary>Runs a module's script, which is when it adds its things. Returns what went wrong, or null.</summary>
	public string RunScript( BoxkeeperModule module, string source )
	{
		_inside = module;
		Now[0] = module;
		string problem = null;
		try
		{
			module.Script = Game.Scripting.CreateScript( source );
			if ( !module.Script.Run() ) problem = "" + module.Script.LastError;
		}
		catch ( Exception e ) { problem = e.Message; }
		Now[0] = null;
		_inside = null;
		return problem == "" ? "Its script didn't start." : problem;
	}

	/// <summary>
	/// Runs a piece of a module. Returns whether it worked. There is no "finally" here, because that would also run when the engine ends the script,
	/// and then nobody would notice.
	/// </summary>
	public bool Call( BoxkeeperModule module, Action run )
	{
		if ( module.State != "on" ) return false;
		var before = _inside;
		_inside = module;
		try
		{
			run();
			_inside = before;
			return true;
		}
		catch ( Exception e )
		{
			_inside = before;
			Failed( module, e.Message );
			return false;
		}
	}

	void Failed( BoxkeeperModule module, string message )
	{
		if ( module.Problem != message ) Log.Error( "[Boxkeeper] The module \"" + module.Name + "\" made a mistake: " + message );
		module.Problem = message;
		module.Errors++;
		if ( module.Errors >= MostErrors ) Stop( module, "stopped", message );
	}

	void Stop( BoxkeeperModule module, string state, string problem )
	{
		TakeOut( module );
		module.State = state;
		module.Problem = BoxkeeperText.Clean( problem, 300 );
		var sentence = BoxkeeperSay.It( state == "failed" ? "The module \"{0}\" couldn't start: {1}" : "The module \"{0}\" was turned off: {1}", module.Name, BoxkeeperSay.It( module.Problem ) );
		Log.Error( "[Boxkeeper] " + module.Name + ": " + module.Problem );
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "addon.module", Message = sentence } );
		_server.TellStaff( BoxkeeperSay.It( "[Boxkeeper] {0}", sentence ) );
	}

	/// <summary>Takes back everything a module added. Its settings keep their values for when it returns.</summary>
	void TakeOut( BoxkeeperModule module )
	{
		_server.Commands.All().RemoveAll( c => c.Module == module );
		_server.Pages.RemoveAll( p => p.Module == module );
		_server.Settings.TakeOut( module );
		module.State = "stopped";
	}

	// What the rest of Boxkeeper tells and asks them

	public void Joined( Connection player )
	{
		foreach ( var module in Running() )
			foreach ( var run in module.Joined.ToList() ) Call( module, () => run( player ) );
	}

	public void Left( string steamId, string name )
	{
		foreach ( var module in Running() )
			foreach ( var run in module.Left.ToList() ) Call( module, () => run( steamId, name ) );
	}

	public void Said( Connection player, string text )
	{
		foreach ( var module in Running() )
			foreach ( var run in module.Said.ToList() ) Call( module, () => run( player, text ) );
	}

	/// <summary>Why someone who connects may not join, or null.</summary>
	public string WhyNotJoin( Connection player )
	{
		string why = null;
		foreach ( var module in Running() )
			foreach ( var rule in module.JoinRules.ToList() )
				if ( string.IsNullOrEmpty( why ) ) Call( module, () => why = rule( player ) );
		return why;
	}

	/// <summary>Why a chat message may not be shown, or null.</summary>
	public string WhyNotSay( Connection player, string text )
	{
		string why = null;
		foreach ( var module in Running() )
			foreach ( var rule in module.ChatRules.ToList() )
				if ( why == null ) Call( module, () => why = rule( player, text ) );
		return why;
	}

	/// <summary>Why a command may not be done, or null.</summary>
	public string WhyNotDo( BoxkeeperActor by, string type, BoxkeeperArgs args )
	{
		string why = null;
		foreach ( var module in Running() )
			foreach ( var rule in module.CommandRules.ToList() )
				if ( why == null ) Call( module, () => why = rule( by, type, args ) );
		return why;
	}
}

/// <summary>What module.json says.</summary>
public sealed class BoxkeeperModuleFile
{
	public string Id { get; set; }
	public string Name { get; set; }
	public string Version { get; set; }
	public string Author { get; set; }

	/// <summary>The <see cref="BoxkeeperModules.Rules"/> it was written for.</summary>
	public int Rules { get; set; }
}
