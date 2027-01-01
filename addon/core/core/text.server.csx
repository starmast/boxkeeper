/// <summary>Small text helpers for names, reasons and lengths of time.</summary>
public static class BoxkeeperText
{
	public const long MaxMinutes = 10 * 365 * 24 * 60;

	/// <summary>Is this a normal player's 64-bit Steam ID?</summary>
	public static bool IsSteamId( string text ) =>
		text != null && text.Length == 17 && (text.StartsWith( "7656119" ) || text.StartsWith( "7656120" )) && text.All( c => c >= '0' && c <= '9' );

	/// <summary>One line, no control characters, and not too long.</summary>
	public static string Clean( string text, int maxLength )
	{
		if ( text == null ) return "";
		var clean = "";
		foreach ( var c in text )
			clean += c < ' ' ? ' ' : c;
		clean = clean.Trim();
		return clean.Length <= maxLength ? clean : clean.Substring( 0, maxLength );
	}

	/// <summary>Shortens text to a number of bytes, with dots where it was cut.</summary>
	public static string Cut( string text, int most )
	{
		if ( Encoding.UTF8.GetByteCount( text ) <= most ) return text;
		while ( text != "" && Encoding.UTF8.GetByteCount( text ) > most - 3 ) text = text.Substring( 0, text.Length - 1 );
		if ( text != "" && char.IsHighSurrogate( text[text.Length - 1] ) ) text = text.Substring( 0, text.Length - 1 );
		return text.TrimEnd() + "...";
	}

	/// <summary>Reads "30m", "2h", "1d", "2w" or "perm" as minutes. Returns -1 when it isn't a length of time.</summary>
	public static long ParseMinutes( string text )
	{
		if ( string.IsNullOrEmpty( text ) ) return -1;
		text = text.ToLower();
		if ( text == "0" || text == "perm" || text == "permanent" ) return 0;
		if ( text.Length < 2 || text.Length > 7 ) return -1;

		var unit = text[text.Length - 1];
		var each = unit == 'm' ? 1 : unit == 'h' ? 60 : unit == 'd' ? 1440 : unit == 'w' ? 10080 : 0;
		if ( each == 0 || !int.TryParse( text.Substring( 0, text.Length - 1 ), out var count ) || count <= 0 ) return -1;

		var minutes = (long)count * each;
		return minutes > MaxMinutes ? -1 : minutes;
	}

	/// <summary>Minutes the way people type them: "30m", "2h", "1d", "2w" or "perm".</summary>
	public static string Short( long minutes )
	{
		if ( minutes == 0 ) return "perm";
		if ( minutes % 10080 == 0 ) return minutes / 10080 + "w";
		if ( minutes % 1440 == 0 ) return minutes / 1440 + "d";
		return minutes % 60 == 0 ? minutes / 60 + "h" : minutes + "m";
	}

	/// <summary>"3 days", "1 hour" and so on, rounded up so that it never says 0.</summary>
	public static string Length( long seconds )
	{
		if ( seconds <= 90 * 60 ) return BoxkeeperSay.Count( Math.Max( 1, Up( seconds, 60 ) ), "1 minute", "{0} minutes" );
		if ( seconds <= 47 * 3600 ) return BoxkeeperSay.Count( Up( seconds, 3600 ), "1 hour", "{0} hours" );
		return BoxkeeperSay.Count( Up( seconds, 86400 ), "1 day", "{0} days" );
	}

	static long Up( long seconds, long each ) => (seconds + each - 1) / each;
}
