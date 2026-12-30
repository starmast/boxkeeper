/// <summary>Commands that act on players' characters. They work in any gamemode built on the engine's player controller.</summary>
public sealed class BoxkeeperPlayerCommands
{


	readonly BoxkeeperServer _server;

	public BoxkeeperPlayerCommands( BoxkeeperServer server ) { _server = server; }

	public void Register()
	{
		Add( "goto", "boxkeeper.goto", "player", "Go to a player.", Goto, "goto" ).AnyRank = true;
		Add( "bring", "boxkeeper.bring", "players", "Bring a player to you.", Bring, "bring" );
		Add( "return", "boxkeeper.goto", "players", "Send a player back to where they were.", Return, "return" ).Yourself = true;
		Add( "freeze", "boxkeeper.freeze", "players", "Hold a player still.", Freeze, "freeze" );
		Add( "unfreeze", "boxkeeper.freeze", "players", "Let a frozen player move again.", Unfreeze, "unfreeze" );
		Add( "spectate", "boxkeeper.spectate", "player", "Watch a player.", Spectate, "spectate" ).AnyRank = true;
		Add( "slay", "boxkeeper.slay", "players", "Kill a player.", Slay, "slay" ).Yourself = true;
		Add( "god", "boxkeeper.god", "players", "Make a player unable to be hurt.", God, "god" ).Yourself = true;
		Add( "ungod", "boxkeeper.god", "players", "Let a player be hurt again.", Ungod, "ungod" ).Yourself = true;

		var menu = _server.Commands;
		menu.ShowInMenu( "goto", "Go to", "near_me", null );
		menu.ShowInMenu( "bring", "Bring", "person_pin_circle", null );
		menu.ShowInMenu( "return", "Send back", "undo", id => _server.Players.CanReturn( id ) );
		menu.ShowInMenu( "freeze", "Freeze", "ac_unit", id => !_server.Players.IsFrozen( id ) );
		menu.ShowInMenu( "unfreeze", "Unfreeze", "directions_walk", id => _server.Players.IsFrozen( id ) );
		menu.ShowInMenu( "spectate", "Watch", "visibility", null );
		menu.ShowInMenu( "slay", "Slay", "dangerous", null );
		menu.ShowInMenu( "god", "God mode", "shield", id => !_server.Players.IsGod( id ) );
		menu.ShowInMenu( "ungod", "End god mode", "remove_moderator", id => _server.Players.IsGod( id ) );

		_server.Commands.Add( new BoxkeeperCommandInfo
		{
			Type = "spectate.stop", Words = new List<string> { "unspectate" }, Permission = "boxkeeper.spectate", Help = "Stop watching.", Run = StopSpectating
		} );
		_server.Commands.Add( new BoxkeeperCommandInfo
		{
			Type = "vanish", Words = new List<string> { "vanish" }, Permission = "boxkeeper.spectate", Help = "Walk around without being seen, or be seen again.", Run = Vanish
		} );
	}

	BoxkeeperCommandInfo Add( string type, string permission, string takes, string help, Func<BoxkeeperActor, BoxkeeperArgs, BoxkeeperResult> run, string words )
	{
		var command = new BoxkeeperCommandInfo { Type = type, Permission = permission, Takes = takes, Help = help, Run = run, Words = words.Split( ' ' ).ToList(), Online = true };
		_server.Commands.Add( command );
		return command;
	}

	/// <param name="sentence">With who did it and to whom.</param>
	/// <param name="yourself">The same for someone who did it to themselves, or null if that can't be.</param>
	void Log( string type, BoxkeeperActor by, BoxkeeperArgs args, string sentence, string yourself = null ) => _server.Bridge.Emit( new BoxkeeperEvent
	{
		Type = type, Actor = by, SteamId = args.SteamId, Name = args.Name, Message = BoxkeeperSay.It( yourself != null && by.SteamId == args.SteamId ? yourself : sentence, by.Name, args.Name )
	} );

	BoxkeeperResult Goto( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var staff = BoxkeeperPlayers.Online( by.SteamId );
		if ( staff == null ) return BoxkeeperResult.No( "You need to be in the game to do that." );
		if ( _server.Players.IsJailed( by.SteamId ) ) return BoxkeeperResult.No( "You are in jail." );
		if ( !_server.Players.MoveNextTo( staff, BoxkeeperPlayers.Online( args.SteamId ) ) ) return BoxkeeperResult.No( "You or {0} have no character right now. That happens when someone is dead, or when this gamemode has its own kind of player.", args.Name );
		Log( "goto", by, args, "{0} went to {1}." );
		return BoxkeeperResult.Done( "You are with {0}. Use !return to go back.", args.Name );
	}

	BoxkeeperResult Bring( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var staff = BoxkeeperPlayers.Online( by.SteamId );
		if ( staff == null ) return BoxkeeperResult.No( "You need to be in the game to do that." );
		if ( !_server.Players.MoveNextTo( BoxkeeperPlayers.Online( args.SteamId ), staff ) ) return BoxkeeperResult.No( "You or {0} have no character right now. That happens when someone is dead, or when this gamemode has its own kind of player.", args.Name );
		Log( "bring", by, args, "{0} brought {1}." );
		return BoxkeeperResult.Done( "Brought {0}.", args.Name );
	}

	BoxkeeperResult Return( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( by.SteamId == args.SteamId && _server.Players.IsJailed( by.SteamId ) ) return BoxkeeperResult.No( "You are in jail." );
		if ( !_server.Players.Return( BoxkeeperPlayers.Online( args.SteamId ) ) ) return BoxkeeperResult.No( "{0} hasn't been moved.", args.Name );
		Log( "return", by, args, "{0} sent {1} back.", "{0} went back." );
		return BoxkeeperResult.Done( "Sent {0} back.", args.Name );
	}

	BoxkeeperResult Freeze( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( _server.Players.IsFrozen( args.SteamId ) ) return BoxkeeperResult.No( "{0} is already frozen.", args.Name );
		var player = BoxkeeperPlayers.Online( args.SteamId );
		if ( !_server.Players.Freeze( player ) ) return BoxkeeperResult.No( "{0} has no character right now. They may be dead, or this gamemode has its own kind of player.", args.Name );
		BoxkeeperNotice.Alert( player, "Staff have frozen you. Please wait." );
		Log( "freeze", by, args, "{0} froze {1}." );
		return BoxkeeperResult.Done( "Froze {0}.", args.Name );
	}

	BoxkeeperResult Unfreeze( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( !_server.Players.Unfreeze( BoxkeeperPlayers.Online( args.SteamId ) ) ) return BoxkeeperResult.No( "{0} isn't frozen.", args.Name );
		Log( "unfreeze", by, args, "{0} unfroze {1}." );
		return BoxkeeperResult.Done( "Unfroze {0}.", args.Name );
	}

	BoxkeeperResult Slay( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( !_server.Players.Slay( BoxkeeperPlayers.Online( args.SteamId ) ) ) return BoxkeeperResult.No( "{0} can't be killed right now.", args.Name );
		Log( "slay", by, args, "{0} slayed {1}.", "{0} slayed their own character." );
		return BoxkeeperResult.Done( "Slayed {0}.", args.Name );
	}

	BoxkeeperResult God( BoxkeeperActor by, BoxkeeperArgs args ) => SetGod( by, args, true );

	BoxkeeperResult Ungod( BoxkeeperActor by, BoxkeeperArgs args ) => SetGod( by, args, false );

	BoxkeeperResult SetGod( BoxkeeperActor by, BoxkeeperArgs args, bool on )
	{
		if ( !_server.Players.SetGod( args.SteamId, on ) ) return BoxkeeperResult.No( on ? "God mode is already on for {0}." : "God mode is already off for {0}.", args.Name );
		if ( on ) Log( "god", by, args, "{0} turned on god mode for {1}.", "{0} turned on god mode for their own character." );
		else Log( "ungod", by, args, "{0} turned off god mode for {1}.", "{0} turned off god mode for their own character." );
		return BoxkeeperResult.Done( on ? "God mode is on for {0}." : "God mode is off for {0}.", args.Name );
	}

	BoxkeeperResult Spectate( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var staff = BoxkeeperPlayers.Online( by.SteamId );
		if ( staff == null ) return BoxkeeperResult.No( "You need to be in the game to do that." );
		if ( !BoxkeeperPlayers.Body( staff ).IsValid() ) return BoxkeeperResult.No( "You can't watch anyone right now. If you died, wait until you're back." );
		_server.Players.Watch( staff, BoxkeeperPlayers.Online( args.SteamId ) );
		Log( "spectate", by, args, "{0} started watching {1}." );
		return BoxkeeperResult.Done( "Watching {0}. Others can't see you. Use !unspectate or the menu to stop.", args.Name );
	}

	BoxkeeperResult StopSpectating( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var staff = BoxkeeperPlayers.Online( by.SteamId );
		if ( staff == null ) return BoxkeeperResult.No( "You need to be in the game to do that." );
		_server.Players.Watch( staff, null );
		return BoxkeeperResult.Done( "You stopped watching." );
	}

	BoxkeeperResult Vanish( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( BoxkeeperPlayers.Online( by.SteamId ) == null ) return BoxkeeperResult.No( "You need to be in the game to do that." );
		var on = !_server.Players.HasVanished( by.SteamId );
		_server.Players.SetVanished( by.SteamId, on );
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "vanish", Actor = by, Message = BoxkeeperSay.It( on ? "{0} vanished." : "{0} can be seen again.", by.Name ) } );
		return BoxkeeperResult.Done( on ? "Others can't see you now, or bump into you. Until you use !vanish again, you can't hurt anyone and nobody can hurt you." : "Others can see you again." );
	}
}
