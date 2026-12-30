/// <summary>!pm and !r: messages that only one other player sees, apart from staff who can read the log.</summary>
public sealed class BoxkeeperPrivateMessages
{
	const int MostPerMinute = 10;

	readonly BoxkeeperServer _server;
	readonly Dictionary<string, List<long>> _sent = new();

	/// <summary>Whom each player answers with !r.</summary>
	readonly Dictionary<string, string> _last = new();

	public BoxkeeperPrivateMessages( BoxkeeperServer server ) { _server = server; }

	public void Register()
	{
		_server.Commands.Add( new BoxkeeperCommandInfo
		{
			Type = "pm", Words = new List<string> { "pm" }, Takes = "player text", AnyRank = true, Online = true, Help = "Send a player a private message.", Run = Start
		} );
		_server.Commands.Add( new BoxkeeperCommandInfo { Type = "pm.reply", Words = new List<string> { "r", "reply" }, Takes = "text", Help = "Answer the last private message.", Run = Reply } );
		_server.Commands.ShowInMenu( "pm", "Message", "mail", _ => _server.Settings.PrivateMessages != "off" );
	}

	BoxkeeperResult Start( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( _server.Settings.PrivateMessages == "staff" && !_server.Commands.May( by, "boxkeeper.staff" ) )
			return BoxkeeperResult.No( "Only staff can start private messages here. You can answer them with !r." );
		return Send( by, args.SteamId, args.Text );
	}

	BoxkeeperResult Reply( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( by.SteamId == null || !_last.TryGetValue( by.SteamId, out var to ) ) return BoxkeeperResult.No( "Nobody has sent you a private message." );
		return Send( by, to, args.Text );
	}

	BoxkeeperResult Send( BoxkeeperActor by, string to, string text )
	{
		text = BoxkeeperText.Clean( text, 300 );
		if ( _server.Settings.PrivateMessages == "off" ) return BoxkeeperResult.No( "Private messages are off on this server." );
		if ( text == "" ) return BoxkeeperResult.No( "Write a message." );
		if ( IsTooMuch( by ) ) return BoxkeeperResult.No( "You are sending too many messages. Wait a moment." );
		var why = _server.WhyNotWrite( by.SteamId, text );
		if ( why != null ) return BoxkeeperResult.No( why );
		var player = BoxkeeperPlayers.Online( to );
		if ( player == null ) return BoxkeeperResult.No( "They aren't on the server any more." );

		if ( by.SteamId != null )
		{
			_last[to] = by.SteamId;
			_last[by.SteamId] = to;
		}
		BoxkeeperNotice.Tell( player, BoxkeeperSay.It( BoxkeeperPlayers.Online( by.SteamId ) == null ? "[Private] {0}: {1}" : "[Private] {0}: {1} (!r to answer)", by.Name, text ) );
		var isLogged = _server.Settings.Logs( "chat" );
		if ( isLogged ) _server.Bridge.Note( "pm", by, to, player.DisplayName, BoxkeeperSay.It( "{0} to {1}: {2}", by.Name, player.DisplayName, text ) );
		return BoxkeeperResult.Done( isLogged ? "To {0}: {1} (staff can read this)" : "To {0}: {1}", player.DisplayName, text );
	}

	bool IsTooMuch( BoxkeeperActor by )
	{
		if ( by.Kind == "console" ) return false;
		var now = BoxkeeperStore.Now();
		if ( !_sent.TryGetValue( by.SteamId, out var times ) ) _sent[by.SteamId] = times = new List<long>();
		times.RemoveAll( t => t <= now - 60 );
		if ( times.Count >= MostPerMinute ) return true;
		times.Add( now );
		return false;
	}
}
