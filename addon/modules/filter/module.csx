// Hides messages with blocked words, messages that come too fast, and the same message again and again. Staff are left alone.
var module = BoxkeeperModule.This();
module.Setting( "words", "off", "Words that nobody may write, with commas between them. With * at an end, whatever follows counts too: spam* also stops spammer. Use off for none." );
module.ChoiceSetting( "action", "hide", new List<string> { "hide", "warn", "gag" }, "What happens after a blocked word. The message is always hidden." );
module.NumberSetting( "gag", 10, 1, 10080, "For how many minutes gag stops someone from using chat." );
module.NumberSetting( "slow", 0, 0, 600, "How many seconds people have to wait between two messages. 0 for no wait." );
module.NumberSetting( "repeats", 3, 0, 20, "How often someone may send the same message within a minute. 0 for no limit." );

var recent = new Dictionary<string, List<FilterLine>>();

// Small letters and numbers only, with one space between words, so that dots or capitals don't get a word past.
string Plain( string text )
{
	var plain = "";
	foreach ( var c in text.ToLower() ) plain += char.IsLetterOrDigit( c ) || c == '*' ? c : ' ';
	return string.Join( " ", plain.Split( ' ' ).Where( w => w != "" ) );
}

bool IsBlocked( string text )
{
	if ( module.Get( "words" ) == "off" ) return false;
	var plain = " " + Plain( text ).Replace( "*", "" ) + " ";
	foreach ( var entry in module.Get( "words" ).Split( ',' ) )
	{
		var word = Plain( entry );
		var bare = word.Trim( '*' );
		if ( bare != "" && plain.Contains( (word.StartsWith( "*" ) ? "" : " ") + bare + (word.EndsWith( "*" ) ? "" : " ") ) ) return true;
	}
	return false;
}

module.OnLeave( ( steamId, name ) => recent.Remove( steamId ) );

module.RefuseChat( ( player, text ) =>
{
	if ( module.May( player, "boxkeeper.staff" ) ) return null;
	var steamId = player.SteamId.ToString();
	if ( IsBlocked( text ) )
	{
		var args = new BoxkeeperArgs { SteamId = steamId, Reason = BoxkeeperSay.It( "Blocked words in chat" ), Minutes = module.GetNumber( "gag" ) };
		if ( module.Get( "action" ) != "hide" ) module.Do( module.Get( "action" ), args );
		return "That message has a word that isn't allowed here.";
	}

	var now = RealTime.NowDouble;
	if ( !recent.TryGetValue( steamId, out var lines ) ) recent[steamId] = lines = new List<FilterLine>();
	lines.RemoveAll( l => now - l.At > 600 );
	var wait = lines.Count == 0 ? 0 : module.GetNumber( "slow" ) - (now - lines[lines.Count - 1].At);
	if ( wait > 0 ) return BoxkeeperSay.Count( (long)Math.Ceiling( wait ), "Slow down. You can write again in 1 second.", "Slow down. You can write again in {0} seconds." );

	var most = module.GetNumber( "repeats" );
	var plain = Plain( text );
	if ( most > 0 && lines.Count( l => l.Text == plain && now - l.At < 60 ) >= most ) return "You already said that.";
	lines.Add( new FilterLine { At = now, Text = plain } );
	return null;
} );

public sealed class FilterLine
{
	public double At { get; set; }
	public string Text { get; set; }
}
