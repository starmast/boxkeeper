/// <summary>Answers players' menus. Every message comes from a player's own machine, so nothing in it is trusted.</summary>
public static class BoxkeeperMenuServer
{
	const int Burst = 20;
	const double PerSecond = 8;

	static readonly Dictionary<Guid, double> Used = new();

	/// <summary>
	/// The person who sent a message, or null when it should be ignored: Boxkeeper isn't running yet, or they send far more than a
	/// menu ever would.
	/// </summary>
	static BoxkeeperActor Sender( Connection caller )
	{
		if ( caller == null || BoxkeeperLink.Current() == null ) return null;

		// "Used" is the time at which this player's allowance is full again.
		var now = RealTime.NowDouble;
		var full = Math.Max( now, Used.TryGetValue( caller.Id, out var before ) ? before : 0 ) + 1 / PerSecond;
		if ( full - now > Burst / PerSecond ) return null;
		Used[caller.Id] = full;
		return BoxkeeperActor.From( caller );
	}

	public static void Forget( Connection player ) => Used.Remove( player.Id );

	public static void Ready( Connection caller )
	{
		if ( Sender( caller ) == null ) return;
		var server = BoxkeeperLink.Current();
		using ( Rpc.FilterInclude( caller ) ) BoxkeeperNet.Welcome( server.Settings.MenuKey );
		server.Visits.Ask( caller );
		server.SendMutes( caller );
		server.Players.SendHidden( caller );
		server.Players.Rejoined( caller );
		server.TellJailed( caller );
	}

	public static void Computer( Connection caller, string salt, string saved, string hardware )
	{
		if ( Sender( caller ) != null ) BoxkeeperLink.Current().Visits.Computer( caller, salt, saved, hardware );
	}

	public static void Page( Connection caller, string page )
	{
		var actor = Sender( caller );
		if ( actor == null ) return;
		var data = BoxkeeperViews.Menu( BoxkeeperLink.Current(), actor, BoxkeeperText.Clean( page, 60 ) );
		using ( Rpc.FilterInclude( caller ) ) BoxkeeperNet.ShowPage( JsonSerializer.Serialize( BoxkeeperViews.Translated( data ), BoxkeeperNet.Options ) );
	}

	public static void Type( Connection caller, string line )
	{
		var actor = Sender( caller );
		if ( actor == null ) return;
		line = BoxkeeperText.Clean( line, 500 );
		if ( !line.StartsWith( "!" ) ) line = "!" + line;
		Answer( caller, new BoxkeeperChat( BoxkeeperLink.Current() ).Run( actor, line ) ?? BoxkeeperResult.No( "There is no such command. Try !help." ) );
	}

	public static void Request( Connection caller, string json )
	{
		var actor = Sender( caller );
		if ( actor == null || json == null || json.Length > 8000 ) return;

		var request = Read( json );
		if ( request != null ) Answer( caller, Run( actor, request ) );
	}

	static BoxkeeperRequest Read( string json )
	{
		try { return JsonSerializer.Deserialize<BoxkeeperRequest>( json, BoxkeeperNet.Options ); }
		catch ( Exception ) { return null; }
	}

	public static BoxkeeperResult Run( BoxkeeperActor actor, BoxkeeperRequest request )
	{
		var minutes = BoxkeeperLink.Current().Commands.Find( request.Type )?.NoLength ?? 0;
		if ( !string.IsNullOrWhiteSpace( request.Length ) )
		{
			minutes = BoxkeeperText.ParseMinutes( request.Length.Trim() );
			if ( minutes < 0 ) return BoxkeeperResult.No( "Write the length like 30m, 2h, 1d, 2w or perm." );
		}
		else if ( request.Type == "ban" ) return BoxkeeperResult.No( "Say how long the ban is: 30m, 2h, 1d, 2w or perm." );

		var args = new BoxkeeperArgs
		{
			SteamId = request.SteamId?.Trim(), Name = request.Name, Reason = request.Reason, Minutes = minutes,
			Rank = request.Rank?.Trim(), Number = request.Number, Text = request.Text
		};
		return BoxkeeperLink.Current().Commands.Run( new BoxkeeperCommand { Actor = actor, Type = request.Type, Args = args } );
	}

	static void Answer( Connection caller, BoxkeeperResult result )
	{
		using ( Rpc.FilterInclude( caller ) ) BoxkeeperNet.Reply( result.Ok, result.Message );
	}
}
