/// <summary>Taking weapons, setting health, and keeping jailed players from getting out with noclip or a car.</summary>
public sealed class BoxkeeperCharacter
{
	readonly BoxkeeperModule _module;
	readonly BoxkeeperServer _server;

	public BoxkeeperCharacter( BoxkeeperModule module )
	{
		_module = module;
		_server = module.Server;
	}

	public void Register()
	{
		Add( "strip", "players", "boxkeeper.slay", "Take a player's weapons and tools. They can get new ones.", Strip );
		_server.Commands.ShowInMenu( "strip", "Take weapons", "backpack", null );
		var health = Add( "hp", "players value", "boxkeeper.god", "Set a player's health, from 1 to 1000.", Health );
		health.Example = "!hp player 100";
		health.Hint = "From 1 to 1000. Players usually have 100.";
		_server.Commands.ShowInMenu( "hp", "Set health", "favorite", null );
	}

	BoxkeeperCommandInfo Add( string word, string takes, string permission, string help, Func<BoxkeeperActor, BoxkeeperArgs, BoxkeeperResult> run )
	{
		var command = _module.Command( word, takes, permission, help, run );
		command.Online = true;
		command.Yourself = true;
		return command;
	}

	static Player Find( string steamId )
	{
		var connection = BoxkeeperPlayers.Online( steamId );
		var player = connection == null ? null : Player.FindForConnection( connection );
		return player.IsValid() ? player : null;
	}

	BoxkeeperResult Strip( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var player = Find( args.SteamId );
		var inventory = player == null ? null : player.GetComponent<PlayerInventory>();
		if ( !inventory.IsValid() ) return BoxkeeperResult.No( "{0} has no character right now.", args.Name );
		var weapons = inventory.Weapons.ToList();
		if ( weapons.Count == 0 ) return BoxkeeperResult.No( "{0} has no weapons.", args.Name );
		foreach ( var weapon in weapons ) inventory.Remove( weapon );
		_module.Log( "strip", by, args.SteamId, BoxkeeperSay.It( by.SteamId == args.SteamId ? "{0} took the weapons of their own character." : "{0} took the weapons of {1}.", by.Name, args.Name ) );
		return BoxkeeperResult.Done( "Took the weapons of {0}.", args.Name );
	}

	BoxkeeperResult Health( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( !int.TryParse( args.Text, out var health ) || health < 1 || health > 1000 ) return BoxkeeperResult.No( "Use a number from 1 to 1000." );
		var player = Find( args.SteamId );
		if ( player == null ) return BoxkeeperResult.No( "{0} has no character right now.", args.Name );
		player.Health = health;
		_module.Log( "hp", by, args.SteamId, BoxkeeperSay.It( by.SteamId == args.SteamId ? "{0} set their own health to {2}." : "{0} set the health of {1} to {2}.", by.Name, args.Name, health ) );
		return BoxkeeperResult.Done( "{0} has {1} health.", args.Name, health );
	}

	/// <summary>
	/// Boxkeeper pulls jailed players back, but that doesn't work on someone who sits in a car, and noclip makes it a tug of war. Their own game ends
	/// both, as if they had pressed the key. Runs every second.
	/// </summary>
	public void HoldJailed()
	{
		foreach ( var jail in _server.Jails.All() )
		{
			var connection = BoxkeeperPlayers.Online( jail.SteamId );
			var player = connection == null ? null : Player.FindForConnection( connection );
			if ( !player.IsValid() ) continue;
			var key = player.Driving.IsValid() || IsSeated( player ) ? "use" : player.IsNoclipping ? "noclip" : null;
			if ( key != null ) using ( Rpc.FilterInclude( connection ) ) BoxkeeperNet.Press( key );
		}
	}

	static bool IsSeated( Player player ) => player.GameObject.Parent.IsValid() && player.GameObject.Parent != player.Scene;
}
