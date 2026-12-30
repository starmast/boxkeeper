// Keeps the last places on a busy server for staff and for ranks that may use them. Nobody who is already here has to leave.
var module = BoxkeeperModule.This();
module.NumberSetting( "places", 2, 1, 256, "How many places are kept free. The game itself turns everyone away once all are taken, so other players can only fill the ones before these." );
module.Permission( "slots.use", "Join when only the reserved places are left." );

module.RefuseJoin( player =>
{
	var most = Networking.MaxPlayers;
	var others = Connection.All.Count( c => c != player );
	if ( most == 0 || others < most - module.GetNumber( "places" ) ) return null;
	if ( player != null && (player.HasPermission( "admin" ) || module.May( player, "boxkeeper.staff" ) || module.May( player, "slots.use" )) ) return null;
	return "The last places are kept for staff and supporters.";
} );
