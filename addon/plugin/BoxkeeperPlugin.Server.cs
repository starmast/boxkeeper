using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Sandbox;

/// <summary>
/// Optional. Lets a Boxkeeper panel somewhere else reach this server directly, without SFTP or the host's panel. Workshop addons
/// can't open web links, so this has to be compiled together with the gamemode: put it in the gamemode's Code folder.
///
/// It calls the panel, never the other way round, and passes along the files in this gamemode's data folder. It holds no
/// password. The panel's address and key are in data/(maker)/(game)/boxkeeper/link.json, which the panel makes for you.
/// To remove it, delete this file and restart the server. The Boxkeeper addon works the same without it.
/// </summary>
public sealed class BoxkeeperPlugin : GameObjectSystem
{
	const string Version = "1";
	const string SettingsFile = "boxkeeper/link.json";
	const int LargestFile = 16 * 1024 * 1024;

	// What the panel sends is small. Never go above 4 MB here: the engine then refuses to make the socket, and cleaning up after
	// that crashes the whole server.
	const int LargestMessage = 1024 * 1024;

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

	// Shared, so that the link outlives a change of map.
	static WebSocket _socket;
	static bool _connecting;
	static double _nextTry;
	static int _failures;
	static string _said;

	public BoxkeeperPlugin( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 0, Tick, "BoxkeeperPlugin" );
	}

	void Tick()
	{
		if ( !Application.IsDedicatedServer || _connecting || RealTime.NowDouble < _nextTry ) return;
		_nextTry = RealTime.NowDouble + 5;
		if ( _socket is { IsConnected: true } ) return;
		if ( _socket != null ) Say( "The link to the panel closed. Connecting again." );
		_socket?.Dispose();
		_socket = null;
		_ = Connect();
	}

	static async Task Connect()
	{
		_connecting = true;
		WebSocket socket = null;
		try
		{
			if ( ReadSettings() is not { } settings ) return;
			socket = new WebSocket( LargestMessage );
			socket.OnMessageReceived += message => Answer( socket, message );
			await socket.Connect( settings.Address, new Dictionary<string, string>
			{
				["Authorization"] = "Bearer " + settings.Key,
				["X-Boxkeeper-Game"] = Game.Ident,
				["X-Boxkeeper-Plugin"] = Version,
			} );
			_socket = socket;
			_failures = 0;
			Say( "Connected to the panel." );
		}
		catch ( Exception e )
		{
			socket?.Dispose();

			// Up to a minute between tries, so that a panel that is off doesn't fill the log or get flooded when it returns.
			_nextTry = RealTime.NowDouble + Math.Min( 60, 5 << Math.Min( ++_failures, 4 ) );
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

	static void Answer( WebSocket socket, string message )
	{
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
