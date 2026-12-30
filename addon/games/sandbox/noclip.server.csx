/// <summary>Staff can always use noclip, even when Sandbox has it off for everyone, and can turn it on for others.</summary>
public sealed class BoxkeeperNoclip
{
	static readonly HashSet<string> Given = new();

	readonly BoxkeeperModule _module;
	readonly BoxkeeperServer _server;

	public BoxkeeperNoclip( BoxkeeperModule module )
	{
		_module = module;
		_server = module.Server;
	}

	public static bool Allowed( BoxkeeperServer server, Connection player )
	{
		var id = player.SteamId.ToString();
		return !server.Players.IsJailed( id ) && (Given.Contains( id ) || server.Ranks.Has( id, "boxkeeper.noclip" ));
	}

	public void Register()
	{
		var command = _module.Command( "noclip", "players", "boxkeeper.noclip", "Turn noclip on or off for a player.", Toggle );
		command.Online = true;
		command.Yourself = true;
		_server.Commands.ShowInMenu( "noclip", "Noclip", "flight", null );
	}

	BoxkeeperResult Toggle( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var connection = BoxkeeperPlayers.Online( args.SteamId );
		var player = Player.FindForConnection( connection );
		if ( !player.IsValid() ) return BoxkeeperResult.No( "{0} has no character right now.", args.Name );

		// The player's own game switches it on, as if they had pressed the key, and only if it knows they are allowed.
		var on = !player.IsNoclipping;
		if ( on && _server.Players.IsJailed( args.SteamId ) ) return BoxkeeperResult.No( "{0} is in jail.", args.Name );
		if ( on )
		{
			Given.Add( args.SteamId );
			var known = PlayerData.For( connection ).Permissions;
			if ( !known.Contains( "sandbox.noclip" ) ) known.Add( "sandbox.noclip" );
		}
		else Given.Remove( args.SteamId );
		using ( Rpc.FilterInclude( connection ) ) BoxkeeperNet.Press( "noclip" );

		var isOwn = by.SteamId == args.SteamId;
		_server.Bridge.Emit( new BoxkeeperEvent
		{
			Type = "noclip", Actor = by, SteamId = args.SteamId, Name = args.Name,
			Message = on ? BoxkeeperSay.It( isOwn ? "{0} turned on noclip for their own character." : "{0} turned on noclip for {1}.", by.Name, args.Name )
				: BoxkeeperSay.It( isOwn ? "{0} turned off noclip for their own character." : "{0} turned off noclip for {1}.", by.Name, args.Name )
		} );
		return BoxkeeperResult.Done( on ? "Noclip is on for {0}." : "Noclip is off for {0}.", args.Name );
	}
}
