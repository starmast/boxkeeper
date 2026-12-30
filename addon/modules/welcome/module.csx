// Greets people who join, and repeats messages every so many minutes.
var module = BoxkeeperModule.This();
module.Setting( "text", "Welcome to the server, {name}!", "What people see when they join. {name} becomes their name. Use off for nothing." );
module.Setting( "tips", "Type !report and a name to tell the staff about someone.", "Messages for everyone, one after another. Put | between them. Use off for none." );
module.NumberSetting( "minutes", 10, 1, 1440, "How many minutes there are between two tips." );

var joined = new Dictionary<string, double>();
var next = 0;
var last = RealTime.NowDouble;

// A few seconds later, because the game is still loading at first.
module.OnJoin( player => joined[player.SteamId.ToString()] = RealTime.NowDouble + 5 );
module.OnLeave( ( steamId, name ) => joined.Remove( steamId ) );

module.EverySecond( () =>
{
	foreach ( var steamId in joined.Where( j => j.Value <= RealTime.NowDouble ).Select( j => j.Key ).ToList() )
	{
		joined.Remove( steamId );
		var player = BoxkeeperPlayers.Online( steamId );
		if ( player != null && module.Get( "text" ) != "off" ) BoxkeeperNotice.Alert( player, BoxkeeperSay.It( module.Get( "text" ) ).ToString().Replace( "{name}", player.DisplayName ) );
	}

	if ( RealTime.NowDouble - last < module.GetNumber( "minutes" ) * 60 ) return;
	last = RealTime.NowDouble;
	var tips = module.Get( "tips" ).Split( '|' ).Select( t => t.Trim() ).Where( t => t != "" && t != "off" ).ToList();
	if ( tips.Count > 0 && Connection.All.Count > 0 ) BoxkeeperNotice.Everyone( tips[next++ % tips.Count] );
} );
