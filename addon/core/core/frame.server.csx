/// <summary>
/// The wrapper around every file the addon and panel exchange: a header with a version and a checksum, then the body, which
/// is compressed when it is long. See protocol/README.md.
/// </summary>
public static class BoxkeeperFrame
{
	/// <summary>Goes up only when a change would make the other side misunderstand a file. New fields don't need it.</summary>
	public const int Version = 1;

	const string Name = "BOXKEEPER";
	const int WorthPacking = 2048;
	const int LargestBody = 32 * 1024 * 1024;

	public static byte[] Encode( string body )
	{
		var stored = Encoding.UTF8.GetBytes( body );
		var kind = "json";
		if ( stored.Length > WorthPacking )
		{
			stored = Pack( stored );
			kind = "gzip";
		}
		var header = Encoding.UTF8.GetBytes( Header( kind, stored ) );
		return header.Concat( stored ).ToArray();
	}

	static string Header( string kind, byte[] stored ) =>
		Name + Version + " " + kind + " " + Convert.ToHexString( SHA256.HashData( stored ) ).ToLower() + "\n";

	/// <summary>Which version of the protocol a file was written with. Null when it isn't ours or that part hasn't arrived.</summary>
	/// <remarks>The first word looks the same in every version, so this also works for files from later ones.</remarks>
	public static int? VersionOf( byte[] file )
	{
		var start = Encoding.UTF8.GetString( file, 0, Math.Min( file.Length, Name.Length + 6 ) );
		var space = start.IndexOf( ' ' );
		if ( !start.StartsWith( Name ) || space <= Name.Length ) return null;
		var number = start.Substring( Name.Length, space - Name.Length );
		return number.All( c => c >= '0' && c <= '9' ) ? int.Parse( number ) : null;
	}

	/// <summary>The body, or null when the file is incomplete, damaged, not ours or from another version.</summary>
	public static string Decode( byte[] file )
	{
		var length = Header( "json", new byte[0] ).Length; // Every header is as long as this one.
		if ( file.Length < length ) return null;

		var header = Encoding.UTF8.GetString( file, 0, length );
		var stored = file.Skip( length ).ToArray();
		if ( header == Header( "json", stored ) ) return stored.Length > LargestBody ? null : Encoding.UTF8.GetString( stored );
		return header == Header( "gzip", stored ) ? Unpack( stored ) : null;
	}

	static byte[] Pack( byte[] bytes )
	{
		using var to = new System.IO.MemoryStream();
		using ( var zip = new System.IO.Compression.GZipStream( to, System.IO.Compression.CompressionLevel.Fastest ) ) zip.Write( bytes, 0, bytes.Length );
		return to.ToArray();
	}

	/// <summary>Null when it isn't compressed after all, or when it would become too large.</summary>
	static string Unpack( byte[] bytes )
	{
		try
		{
			using var from = new System.IO.MemoryStream( bytes );
			using var zip = new System.IO.Compression.GZipStream( from, System.IO.Compression.CompressionMode.Decompress );
			using var body = new System.IO.MemoryStream();
			var part = new byte[65536];
			int read;
			while ( (read = zip.Read( part, 0, part.Length )) > 0 )
			{
				if ( body.Length + read > LargestBody ) return null;
				body.Write( part, 0, read );
			}
			return Encoding.UTF8.GetString( body.ToArray() );
		}
		catch ( Exception ) { return null; }
	}
}
