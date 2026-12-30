/// <summary>!help and !menu.</summary>
public sealed class BoxkeeperHelpCommands
{
	readonly BoxkeeperServer _server;

	public BoxkeeperHelpCommands( BoxkeeperServer server ) { _server = server; }

	public void Register()
	{
		_server.Commands.Add( new BoxkeeperCommandInfo { Type = "help", Words = new List<string> { "help" }, Takes = "text?", Help = "List the commands you can use.", Run = Help } );
		_server.Commands.Add( new BoxkeeperCommandInfo { Type = "menu", Words = new List<string> { "menu", "boxkeeper" }, Help = "Open the Boxkeeper menu.", Run = Menu } );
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
}
