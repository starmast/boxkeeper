/// <summary>
/// Whom each player lets grab, carry and drive what they spawned. It only counts in one direction: to build together, both have to add each other.
/// </summary>
public sealed class BoxkeeperFriends
{
	const string Setting = "sandbox.friends";
	const string Off = "Friends are off on this server.";
	const int Most = 50;
	const int MostPlayers = 2000;
	const long KeepFor = 400 * 86400L;

	/// <summary>The friends of the server that runs, for <see cref="BoxkeeperProtection.MayMove(BoxkeeperServer, string, bool, string)"/>.</summary>
	static readonly BoxkeeperFriends[] Running = new BoxkeeperFriends[1];

	readonly BoxkeeperModule _module;
	readonly BoxkeeperServer _server;
	readonly Dictionary<string, BoxkeeperFriendList> _lists = new();

	/// <summary>Who has heard from whom, so that adding and removing someone again and again doesn't bother them.</summary>
	readonly HashSet<string> _told = new();

	bool _unsaved;
	double _nextSave;

	public BoxkeeperFriends( BoxkeeperModule module )
	{
		_module = module;
		_server = module.Server;
		BoxkeeperStore.LoadState( "friends", Read );
		Running[0] = this;
	}

	bool Read( string json )
	{
		var lists = JsonSerializer.Deserialize<List<BoxkeeperFriendList>>( json, BoxkeeperStore.Options );
		if ( lists == null ) return false;
		foreach ( var list in lists.Where( l => l.At > BoxkeeperStore.Now() - KeepFor && l.SteamId != null && l.Friends != null ) ) _lists[list.SteamId] = list;
		return true;
	}

	public void Register()
	{
		_module.ChoiceSetting( "friends", "on", new List<string> { "on", "off" }, "Players can add friends, who may grab, carry and drive what they spawned. Tools still only work on their own things." );
		_module.Command( "friend.add", "friend", "player", null, "Let a player grab, carry and drive what you spawned.", Add ).AnyRank = true;
		_module.Command( "friend.remove", "unfriend", "player", null, "Stop a player from moving what you spawned.", Remove ).AnyRank = true;
		_module.Command( "friend.list", "friends", "", null, "Show who may move what you spawned.", List );
		_module.Page( "friends", "Friends", "handshake", null, Page );
		_module.OnJoin( player => { if ( _lists.TryGetValue( player.SteamId.ToString(), out var list ) ) list.At = BoxkeeperStore.Now(); } );
		_module.OnLeave( ( steamId, name ) => _told.RemoveWhere( pair => pair.StartsWith( steamId ) ) );
	}

	/// <summary>Whether a player lets this other one move their things.</summary>
	public static bool Lets( BoxkeeperServer server, string steamId, string other )
	{
		var friends = Running[0];
		return friends != null && friends._server == server && server.Settings.Of( Setting ) == "on" && friends.Has( steamId, other );
	}

	bool Has( string steamId, string other ) => steamId != null && _lists.TryGetValue( steamId, out var list ) && list.Friends.Any( f => f.SteamId == other );

	/// <summary>Saves if anything changed, but not too often, because everyone can change this. Runs every second.</summary>
	public void SaveIfNeeded()
	{
		if ( !_unsaved || RealTime.NowDouble < _nextSave ) return;
		_nextSave = RealTime.NowDouble + 10;
		BoxkeeperStore.SaveState( "friends", JsonSerializer.Serialize( _lists.Values.ToList(), BoxkeeperStore.Options ) );
		_unsaved = false;
	}

	BoxkeeperResult Add( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( by.SteamId == null ) return BoxkeeperResult.No( "You aren't a player." );
		if ( !_module.IsOn( "friends" ) ) return BoxkeeperResult.No( Off );
		if ( Has( by.SteamId, args.SteamId ) ) return BoxkeeperResult.No( "{0} already is your friend here.", args.Name );
		if ( !_lists.TryGetValue( by.SteamId, out var list ) )
		{
			if ( _lists.Count >= MostPlayers ) _lists.Remove( _lists.Values.OrderBy( l => l.At ).First().SteamId );
			_lists[by.SteamId] = list = new BoxkeeperFriendList { SteamId = by.SteamId };
		}
		if ( list.Friends.Count >= Most ) return BoxkeeperResult.No( "You can't have more than {0} friends here. Remove one first.", Most );
		list.Friends.Add( new BoxkeeperFriend { SteamId = args.SteamId, Name = args.Name } );
		list.At = BoxkeeperStore.Now();
		_unsaved = true;

		var isMutual = Has( args.SteamId, by.SteamId );
		var friend = BoxkeeperPlayers.Online( args.SteamId );
		if ( friend != null && _told.Add( by.SteamId + ">" + args.SteamId ) )
			BoxkeeperNotice.Tell( friend, BoxkeeperSay.It( isMutual ? "{0} added you as a friend too. You can move each other's things now." : "{0} added you as a friend, so you can move their things. For the other way round, add them too with !friend.", by.Name ) );
		return BoxkeeperResult.Done( isMutual ? "You and {0} can move each other's things now." : "{0} can move your things now. To move theirs, they have to add you too.", args.Name );
	}

	BoxkeeperResult Remove( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( by.SteamId == null ) return BoxkeeperResult.No( "You aren't a player." );
		if ( !Has( by.SteamId, args.SteamId ) ) return BoxkeeperResult.No( "{0} isn't your friend here.", args.Name );
		var list = _lists[by.SteamId];
		var name = list.Friends.First( f => f.SteamId == args.SteamId ).Name; // The server may have forgotten who that was.
		list.Friends.RemoveAll( f => f.SteamId == args.SteamId );
		if ( list.Friends.Count == 0 ) _lists.Remove( by.SteamId );
		_unsaved = true;
		return BoxkeeperResult.Done( "{0} can't move your things any more.", name );
	}

	BoxkeeperResult List( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( !_module.IsOn( "friends" ) ) return BoxkeeperResult.No( Off );
		var friends = Of( by.SteamId );
		return BoxkeeperResult.Done( friends.Count == 0 ? "Nobody else may move your things. Add someone with !friend." : "They may move your things: {0}", string.Join( ", ", friends.Select( f => f.Name ) ) );
	}

	/// <summary>Someone's friends, by the names they have now.</summary>
	List<BoxkeeperFriend> Of( string steamId )
	{
		if ( steamId == null || !_lists.TryGetValue( steamId, out var list ) ) return new List<BoxkeeperFriend>();
		foreach ( var friend in list.Friends ) friend.Name = BoxkeeperPlayers.Online( friend.SteamId )?.DisplayName ?? friend.Name;
		return list.Friends;
	}

	BoxkeeperTable Page( BoxkeeperActor actor )
	{
		var table = new BoxkeeperTable { Title = "Friends", Note = "Friends can grab, carry and drive what you spawned. Tools only work on your own things." };
		if ( !_module.IsOn( "friends" ) )
		{
			table.Note = Off;
			return table;
		}
		if ( _module.Get( "protection" ) != "on" ) table.Note = "Protection is off on this server, so everyone can move everything.";

		var friends = Of( actor.SteamId );
		foreach ( var friend in friends )
		{
			var isMutual = Has( friend.SteamId, actor.SteamId );
			table.Rows.Add( Row( friend, isMutual ? "You can move each other's things" : "Can move your things. You can't move theirs", "friend.remove", "Remove", "delete" ) );
		}
		foreach ( var player in Connection.All )
		{
			var id = player.SteamId.ToString();
			if ( id == actor.SteamId || friends.Any( f => f.SteamId == id ) ) continue;
			var other = new BoxkeeperFriend { SteamId = id, Name = player.DisplayName };
			table.Rows.Add( Row( other, Has( id, actor.SteamId ) ? "You can move their things. They can't move yours" : null, "friend.add", "Add", "add" ) );
		}
		if ( table.Rows.Count == 0 ) table.Rows.Add( new BoxkeeperRow { Title = "Nobody else is here" } );
		return table;
	}

	static BoxkeeperRow Row( BoxkeeperFriend who, string detail, string type, string text, string icon )
	{
		var row = new BoxkeeperRow { Title = who.Name, Detail = detail, Avatar = who.SteamId };
		row.Buttons.Add( new BoxkeeperButton { Text = text, Icon = icon, Request = new BoxkeeperRequest { Type = type, SteamId = who.SteamId, Name = who.Name } } );
		return row;
	}
}

/// <summary>One player's friends on this server.</summary>
public sealed class BoxkeeperFriendList
{
	public string SteamId { get; set; }

	/// <summary>When they last came here or added someone.</summary>
	public long At { get; set; }

	public List<BoxkeeperFriend> Friends { get; set; } = new();
}

public sealed class BoxkeeperFriend
{
	public string SteamId { get; set; }
	public string Name { get; set; }
}
