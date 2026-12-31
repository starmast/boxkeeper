/// <summary>!help, !menu and !debug.</summary>
public sealed class BoxkeeperHelpCommands
{
	readonly BoxkeeperServer _server;

	public BoxkeeperHelpCommands( BoxkeeperServer server ) { _server = server; }

	public void Register()
	{
		_server.Commands.Add( new BoxkeeperCommandInfo { Type = "help", Words = new List<string> { "help" }, Takes = "text?", Help = "List the commands you can use.", Run = Help } );
		_server.Commands.Add( new BoxkeeperCommandInfo { Type = "menu", Words = new List<string> { "menu", "boxkeeper" }, Help = "Open the Boxkeeper menu.", Run = Menu } );
		_server.Commands.Add( new BoxkeeperCommandInfo { Type = "debug", Permission = "boxkeeper.settings", Words = new List<string> { "debug" }, Help = "Write a file with details for a bug report.", Run = Debug } );
	}

	BoxkeeperResult Help( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var usable = _server.Commands.For( by ).Where( c => c.Words.Count > 0 ).ToList();
		var word = BoxkeeperText.Clean( args.Text, 30 ).TrimStart( '!' ).ToLower();
		var one = usable.FirstOrDefault( c => c.Words.Contains( word ) );
		if ( one != null ) return BoxkeeperResult.Done( "{0} - {1}", one.Usage(), BoxkeeperSay.It( one.Help ) );
		return BoxkeeperResult.Done( "Commands: {0}. Try !help and a command's name.", string.Join( " ", usable.Select( c => "!" + c.Words[0] ) ) );
	}

	BoxkeeperResult Menu( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var player = BoxkeeperPlayers.Online( by.SteamId );
		if ( player == null ) return BoxkeeperResult.No( "You need to be in the game to do that." );
		using ( Rpc.FilterInclude( player ) ) BoxkeeperNet.OpenMenu();
		return BoxkeeperResult.Done( "" );
	}

	/// <summary>The file is there anyway. This one also has what happened since it was last written.</summary>
	BoxkeeperResult Debug( BoxkeeperActor by, BoxkeeperArgs args )
	{
		BoxkeeperDebug.Save( _server );
		return BoxkeeperResult.Done( "The file is {0} in the server's folder. Add it to your bug report. After a crash, add the newest files from the folder logs too, but those have names and chat in them.",
			"data/" + Game.Ident.Replace( '.', '/' ) + "/" + BoxkeeperDebugLog.Path );
	}
}
