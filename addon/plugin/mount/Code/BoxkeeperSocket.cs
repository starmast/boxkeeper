using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Sandbox;

/// <summary>
/// What the Boxkeeper addon may use of the link below. Scripts only see compiled classes that are marked like this one, and it works the same in
/// every gamemode. Without this folder the addon and the panel go on with files alone.
/// </summary>
[Library]
public static class BoxkeeperSocket
{
	/// <summary>Whether the panel can be told something now.</summary>
	public static bool IsOpen => BoxkeeperSocketSystem.IsOpen;

	/// <summary>Whether the panel has put something in the inbox since this was last asked.</summary>
	public static bool TakeWake() => BoxkeeperSocketSystem.TakeWake();

	/// <summary>Sends the panel a file that was just written, so that it needn't come and look.</summary>
	/// <param name="path">Where it is in this gamemode's data folder.</param>
	public static void Push( string path, byte[] data ) => BoxkeeperSocketSystem.Push( path, data );
}

/// <summary>
/// Optional. Keeps a link open between this server and a Boxkeeper panel, because Workshop addons can't. The server compiles everything in its
/// "mounts" folder when it starts, next to whatever gamemode it runs. Players don't download it.
///
/// It calls the panel, never the other way round, and passes along the files in this gamemode's data folder. It holds no password. The panel's
/// address and key are in data/(maker)/(game)/boxkeeper/link.json, which the panel makes. To remove it, delete the folder mounts/boxkeeper and
/// restart the server. See "Plugin link" in protocol/README.md.
/// </summary>
[Library]
public sealed class BoxkeeperSocketSystem : GameObjectSystem
{
	const string Version = "2";
	const string SettingsFile = "boxkeeper/link.json";
	const string Inbox = "boxkeeper/inbox/";
	const int LargestFile = 16 * 1024 * 1024;

	/// <summary>A larger file is only announced, and the panel fetches it if it wants to.</summary>
	const int LargestPush = 4 * 1024 * 1024;

	// What the panel sends is small. Never go above 4 MB here: the engine then refuses to make the socket, and cleaning up after
	// that crashes the whole server.
	const int LargestMessage = 1024 * 1024;

	/// <summary>The panel says something every 10 seconds. When it has been quiet for this long, the link is dead, whatever the socket says.</summary>
	const double Silence = 30;

	/// <summary>The longest wait between tries, in seconds.</summary>
	const double LongestWait = 30;

	sealed class LinkSettings
	{
		[JsonPropertyName( "address" )] public string Address { get; set; }
		[JsonPropertyName( "key" )] public string Key { get; set; }
	}

	sealed class Request
	{
		[JsonPropertyName( "id" )] public long Id { get; set; }
		[JsonPropertyName( "do" )] public string Do { get; set; }
		[JsonPropertyName( "path" )] public string Path { get; set; }
		[JsonPropertyName( "data" )] public string Data { get; set; }
		[JsonPropertyName( "names" )] public List<string> Names { get; set; }
	}

	sealed class Entry
	{
		[JsonPropertyName( "name" )] public string Name { get; set; }
		[JsonPropertyName( "folder" )] public bool Folder { get; set; }
		[JsonPropertyName( "size" )] public long Size { get; set; }
	}

	sealed class Reply
	{
		[JsonPropertyName( "id" )] public long Id { get; set; }
		[JsonPropertyName( "data" )] public string Data { get; set; }
		[JsonPropertyName( "files" )] public List<Entry> Files { get; set; }
		[JsonPropertyName( "error" )] public string Error { get; set; }
	}

	sealed class Pushed
	{
		[JsonPropertyName( "do" )] public string Do => "push";
		[JsonPropertyName( "path" )] public string Path { get; set; }
		[JsonPropertyName( "data" )] public string Data { get; set; }
	}

	// Shared, so that the link outlives a change of map.
	static WebSocket _socket;
	static string _game;
	static bool _connecting;
	static double _openedAt;
	static double _heardAt;
	static double _nextTry;
	static int _failures;
	static string _said;
	static bool _wake;

	/// <summary>Files on their way to the panel, in order. The engine itself only holds ten messages.</summary>
	static readonly List<(string Path, byte[] Data)> _waiting = new();
	static bool _sending;

	public BoxkeeperSocketSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 0, Tick, "BoxkeeperSocket" );
	}

	internal static bool IsOpen => _socket is { IsConnected: true };

	internal static bool TakeWake()
	{
		var wake = _wake;
		_wake = false;
		return wake;
	}

	void Tick()
	{
		if ( !Application.IsDedicatedServer || _connecting ) return;
		if ( _socket != null )
		{
			if ( !_socket.IsConnected ) Drop( "The link to the panel closed. Connecting again." );
			else if ( RealTime.NowDouble - _heardAt > Silence ) Drop( "The panel went silent. Connecting again." );
			else if ( _game != Game.Ident ) Drop( "Another gamemode started. Connecting again." ); // It has another data folder.
		}
		if ( _socket == null && RealTime.NowDouble >= _nextTry ) _ = Connect();
	}

	static void Drop( string why )
	{
		Say( why );
		_socket.Dispose();
		_socket = null;
		_waiting.Clear(); // The panel looks at everything again after a gap.

		// A link that lasted was a good one. One that keeps ending at once, such as when two servers have the same key, has to slow down.
		if ( RealTime.NowDouble - _openedAt > Silence ) _failures = 0;
		WaitLonger();
	}

	/// <summary>1, 2, 4 and so on up to 30 seconds. Not exactly, so that many servers don't all call at once when a panel returns.</summary>
	static void WaitLonger() =>
		_nextTry = RealTime.NowDouble + Math.Min( LongestWait, 1 << Math.Min( _failures++, 5 ) ) * Game.Random.Float( 0.75f, 1.25f );

	static async Task Connect()
	{
		_connecting = true;
		WebSocket socket = null;
		try
		{
			if ( ReadSettings() is not { } settings )
			{
				_nextTry = RealTime.NowDouble + 5;
				return;
			}
			_game = Game.Ident;
			socket = new WebSocket( LargestMessage );
			socket.OnMessageReceived += message => Answer( socket, message );
			await socket.Connect( settings.Address, new Dictionary<string, string>
			{
				["Authorization"] = "Bearer " + settings.Key,
				["X-Boxkeeper-Game"] = _game,
				["X-Boxkeeper-Plugin"] = Version,
			} );
			_socket = socket;
			_openedAt = _heardAt = RealTime.NowDouble;
			Say( "Connected to the panel." );
		}
		catch ( Exception e )
		{
			socket?.Dispose();
			WaitLonger();
			Say( "Couldn't connect to the panel: " + e.Message );
		}
		finally { _connecting = false; }
	}

	static LinkSettings ReadSettings()
	{
		if ( !FileSystem.Data.FileExists( SettingsFile ) )
		{
			Say( "Waiting for " + SettingsFile + " in this gamemode's data folder. The panel makes it for you." );
			return null;
		}
		var settings = JsonSerializer.Deserialize<LinkSettings>( FileSystem.Data.ReadAllText( SettingsFile ) );
		if ( !string.IsNullOrWhiteSpace( settings?.Address ) && !string.IsNullOrWhiteSpace( settings.Key ) ) return settings;
		Say( SettingsFile + " has no address or key. Copy it from the panel again." );
		return null;
	}

	/// <summary>Says each thing once, not at every try.</summary>
	static void Say( string what )
	{
		if ( _said == what ) return;
		_said = what;
		Log.Info( "[Boxkeeper plugin] " + what );
	}

	internal static void Push( string path, byte[] data )
	{
		if ( !IsOpen || data == null ) return;

		// The newest copy is enough. It goes to the end, because the panel reads the others once it gets the snapshot, which is always written last.
		_waiting.RemoveAll( w => w.Path == path );
		_waiting.Add( (path, data) );
		if ( !_sending ) _ = Send( _socket );
	}

	/// <summary>Sends what is waiting. When the engine can't take more, this waits too.</summary>
	static async Task Send( WebSocket socket )
	{
		_sending = true;
		try
		{
			while ( _waiting.Count > 0 && socket == _socket && socket.IsConnected )
			{
				var (path, data) = _waiting[0];
				_waiting.RemoveAt( 0 );
				await socket.Send( JsonSerializer.Serialize( new Pushed { Path = path, Data = data.Length > LargestPush ? null : Convert.ToBase64String( data ) } ) );
			}
		}
		catch ( Exception ) { } // The link closed, which the next tick notices.
		finally { _sending = false; }
	}

	static void Answer( WebSocket socket, string message )
	{
		_heardAt = RealTime.NowDouble;
		var reply = new Reply();
		try
		{
			var request = JsonSerializer.Deserialize<Request>( message );
			reply.Id = request.Id;
			Do( request, reply );
		}
		catch ( Exception e ) { reply.Error = e.Message; }
		if ( socket.IsConnected ) _ = socket.Send( JsonSerializer.Serialize( reply ) );
	}

	/// <summary>FileSystem.Data can't leave this gamemode's data folder, whatever the path says.</summary>
	static void Do( Request request, Reply reply )
	{
		var data = FileSystem.Data;
		var path = request.Path ?? "";
		switch ( request.Do )
		{
			case "hello": return;

			case "read":
				if ( !data.FileExists( path ) || data.FileSize( path ) > LargestFile ) return;
				reply.Data = Convert.ToBase64String( data.ReadAllBytes( path ).ToArray() );
				return;

			case "list":
				reply.Files = new();
				if ( path != "" && !data.DirectoryExists( path ) ) return;
				reply.Files.AddRange( data.FindDirectory( path ).Select( name => new Entry { Name = name, Folder = true } ) );
				reply.Files.AddRange( data.FindFile( path ).Select( name => new Entry { Name = name, Size = data.FileSize( path == "" ? name : path + "/" + name ) } ) );
				return;

			case "write":
				var slash = path.LastIndexOf( '/' );
				if ( slash > 0 ) data.CreateDirectory( path[..slash] );
				using ( var file = data.OpenWrite( path, FileMode.Create ) )
				{
					var bytes = Convert.FromBase64String( request.Data ?? "" );
					file.Write( bytes, 0, bytes.Length );
				}
				if ( path.StartsWith( Inbox ) ) _wake = true;
				return;

			case "delete":
				foreach ( var name in request.Names ?? new() )
				{
					var file = path == "" ? name : path + "/" + name;
					if ( data.FileExists( file ) ) data.DeleteFile( file );
				}
				return;

			default: throw new Exception( "This plugin is too old for that." );
		}
	}
}
