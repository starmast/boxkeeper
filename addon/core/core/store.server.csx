/// <summary>Reads and writes the addon's files. Works on JSON text, because scripts can't declare generic methods.</summary>
public static class BoxkeeperStore
{
	public const string Root = "boxkeeper";

	public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
	};

	public static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	public static void CreateFolders()
	{
		foreach ( var folder in new[] { "inbox", "events", "state" } )
			FileSystem.Data.CreateDirectory( Root + "/" + folder );
	}

	/// <summary>Writes one framed file. The panel ignores it until it is complete.</summary>
	public static void Write( string name, string json )
	{
		var file = BoxkeeperFrame.Encode( json );
		FileSystem.Data.WriteAllBytes( Root + "/" + name, file );
		BoxkeeperLive.Push( name, file );
	}

	public static byte[] ReadBytes( string path ) => FileSystem.Data.ReadAllBytes( path ).ToArray();

	/// <summary>
	/// Throws when a saved list comes from a later version of Boxkeeper. It isn't damaged, but this version can't read it. To go on
	/// without it would lose it at the next save, so call this before loading anything.
	/// </summary>
	public static void RefuseNewer()
	{
		foreach ( var kind in new[] { ".msg", ".bak" } )
			foreach ( var file in FileSystem.Data.FindFile( Root + "/state", "*" + kind ) )
				if ( !file.Contains( "-damaged-" ) && BoxkeeperFrame.VersionOf( ReadBytes( Root + "/state/" + file ) ) > BoxkeeperFrame.Version )
					throw new Exception( BoxkeeperSay.It( "The saved data ({0}) comes from a newer version of Boxkeeper than this one ({1}). Install the newer version again, then restart the server. Nothing was changed.", file.Replace( kind, "" ), BoxkeeperHost.Version ) );
	}

	/// <summary>
	/// Saves a list we can't afford to lose. The backup is written second, so a crash part way through either write leaves
	/// one good copy.
	/// </summary>
	public static void SaveState( string name, string json )
	{
		var file = BoxkeeperFrame.Encode( json );
		FileSystem.Data.WriteAllBytes( Root + "/state/" + name + ".msg", file );
		FileSystem.Data.WriteAllBytes( Root + "/state/" + name + ".bak", file );
		BoxkeeperLive.Push( "state/" + name + ".msg", file );
	}

	/// <summary>What to tell people about lists that couldn't be loaded.</summary>
	public static readonly List<string> Lost = new();

	/// <summary>
	/// Loads a saved list by passing its JSON to <paramref name="read"/>, which returns whether it could use it. Returns
	/// false when there is nothing saved. When a file exists but neither copy is readable, keeps it under another name so
	/// that the next save can't destroy it.
	/// </summary>
	public static bool LoadState( string name, Func<string, bool> read )
	{
		var found = false;
		foreach ( var extension in new[] { ".msg", ".bak" } )
		{
			var path = Root + "/state/" + name + extension;
			if ( !FileSystem.Data.FileExists( path ) ) continue;
			found = true;

			try
			{
				var body = BoxkeeperFrame.Decode( ReadBytes( path ) );
				if ( body != null && read( body ) ) return true;
			}
			catch ( Exception e ) { BoxkeeperDebug.Warn( "Couldn't read " + path + ": " + e.Message ); }
			BoxkeeperDebug.Warn( path + " is damaged." );
		}

		if ( found ) KeepDamaged( name );
		return false;
	}

	static void KeepDamaged( string name )
	{
		var kept = name + "-damaged-" + Now();
		foreach ( var extension in new[] { ".msg", ".bak" } )
		{
			var path = Root + "/state/" + name + extension;
			if ( FileSystem.Data.FileExists( path ) ) FileSystem.Data.WriteAllBytes( Root + "/state/" + kept + extension, ReadBytes( path ) );
		}
		var what = BoxkeeperSay.It( "The saved data ({0}) could not be read, so Boxkeeper started without it. The damaged file was kept in {1}/state as {2}.", name, Root, kept );
		BoxkeeperDebug.Error( "The saved data (" + name + ") could not be read, so Boxkeeper started without it. The damaged file was kept as " + kept + "." );
		Lost.Add( what );
	}
}
