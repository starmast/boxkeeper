// Makes room on a busy server by removing people who aren't really there. Staff are left alone.
var module = BoxkeeperModule.This();
module.NumberSetting( "minutes", 15, 2, 1440, "How many minutes someone can do nothing before they are kicked. They are warned a minute earlier." );
module.NumberSetting( "full", 80, 0, 100, "Only when at least this many percent of the places are taken. With 0 it is always on." );

var people = new Dictionary<string, AfkPerson>();

AfkPerson Of( Connection player )
{
	var steamId = player.SteamId.ToString();
	if ( !people.TryGetValue( steamId, out var person ) ) people[steamId] = person = new AfkPerson { Since = RealTime.NowDouble };
	return person;
}

void IsBack( AfkPerson person )
{
	person.Since = RealTime.NowDouble;
	person.IsWarned = false;
}

module.OnJoin( player => IsBack( Of( player ) ) );
module.OnLeave( ( steamId, name ) => people.Remove( steamId ) );
module.OnChat( ( player, text ) => IsBack( Of( player ) ) );

module.EverySecond( () =>
{
	var isBusy = Connection.All.Count * 100 >= module.GetNumber( "full" ) * Networking.MaxPlayers;
	foreach ( var player in Connection.All.ToList() )
	{
		var person = Of( player );
		var body = BoxkeeperPlayers.Body( player );
		if ( body.IsValid() )
		{
			var place = body.WorldPosition;
			var looks = body.EyeAngles.Forward;
			if ( place.Distance( person.Place ) > 8 || looks.Distance( person.Looks ) > 0.02f ) IsBack( person );
			person.Place = place;
			person.Looks = looks;
		}

		var left = module.GetNumber( "minutes" ) * 60 - (RealTime.NowDouble - person.Since);
		if ( !isBusy || left > 60 || player.IsHost || module.May( player, "boxkeeper.staff" ) ) continue;
		if ( !person.IsWarned )
		{
			// Always a whole minute to come back, also when the server only became busy now.
			person.IsWarned = true;
			person.Since = RealTime.NowDouble - (module.GetNumber( "minutes" ) - 1) * 60;
			BoxkeeperNotice.Alert( player, "Are you still there? You will be kicked in a minute, because the server is nearly full. Move or say something to stay." );
		}
		else if ( left <= 0 ) module.Do( "kick", new BoxkeeperArgs { SteamId = player.SteamId.ToString(), Reason = BoxkeeperSay.It( "Away for too long" ) } );
	}
} );

public sealed class AfkPerson
{
	public double Since { get; set; }
	public bool IsWarned { get; set; }
	public Vector3 Place { get; set; }
	public Vector3 Looks { get; set; }
}
