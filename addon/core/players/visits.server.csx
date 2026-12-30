/// <summary>
/// Who is here, since when and from which computer, and which accounts used the same computer before. That is how someone
/// who was banned is noticed when they come back with another account.
/// </summary>
public sealed class BoxkeeperVisits
{
	const int Most = 8000;
	const int MostPerPlayer = 40; // Up to four for each computer.
	const int MostShared = 5000;
	const long KeepFor = 400 * 86400L;
	const int MostGone = 20;

	/// <summary>
	/// What a player is told who may be getting around a ban. It doesn't say why, because that would help them to do it better.
	/// </summary>
	public const string Refusal = "You can't join this server. If you think that's a mistake, ask the staff.";

	readonly BoxkeeperServer _server;
	readonly Dictionary<string, BoxkeeperVisit> _here = new();
	BoxkeeperComputerFile _file;
	bool _unsaved;
	double _nextSave;

	/// <summary>
	/// The entries by player and by computer, and those from other servers by computer. Null until they are needed. Going through thousands of them for
	/// everyone who plays would stop the game for a moment.
	/// </summary>
	Dictionary<string, List<BoxkeeperComputer>> _byPlayer, _byComputer, _sharedByComputer;

	public BoxkeeperVisits( BoxkeeperServer server )
	{
		_server = server;
		if ( BoxkeeperStore.LoadState( "computers", Read ) ) return;

		_file = new BoxkeeperComputerFile { Salt = Guid.NewGuid().ToString( "N" ), Secret = Guid.NewGuid().ToString( "N" ) };
		_unsaved = true;
	}

	bool Read( string json )
	{
		_file = JsonSerializer.Deserialize<BoxkeeperComputerFile>( json, BoxkeeperStore.Options );
		return _file != null && _file.Entries != null && _file.Shared != null && !string.IsNullOrEmpty( _file.Salt ) && !string.IsNullOrEmpty( _file.Secret );
	}

	/// <summary>
	/// Saves if anything changed. A failed save is tried again on the next call. After a new map everyone comes back within seconds, and the list is long,
	/// so it waits a little between two saves.
	/// </summary>
	public void SaveIfNeeded()
	{
		if ( !_unsaved || RealTime.NowDouble < _nextSave ) return;
		_nextSave = RealTime.NowDouble + 10;
		BoxkeeperStore.SaveState( "computers", JsonSerializer.Serialize( _file, BoxkeeperStore.Options ) );
		_unsaved = false;
	}

	/// <summary>Everything that is saved.</summary>
	public BoxkeeperComputerFile File() => _file;

	/// <summary>Who left since the server started, the last one first.</summary>
	public readonly List<BoxkeeperGone> Gone = new();

	/// <summary>Players' games mix this into the ID of their hardware, so that the same computer has another one on every server.</summary>
	public string Salt => _file.Salt;

	/// <summary>Which edition of the shared computers this server has, or 0 when it has none.</summary>
	public long NetworkRev => _file.Network?.Rev ?? 0;

	/// <summary>Asks someone's game which computer it runs on. Servers that share their bans also ask for an ID that is the same on all of them.</summary>
	public void Ask( Connection player )
	{
		if ( !_server.Settings.ComputerIds || player.IsHost ) return; // A server without a screen runs players' code too, and it isn't a player.
		using ( Rpc.FilterInclude( player ) )
		{
			BoxkeeperNet.AskComputer( Salt );
			if ( _file.Network != null ) BoxkeeperNet.AskComputer( _file.Network.Salt );
		}
	}

	/// <summary>
	/// Takes over which computers belong to players who are banned on other servers. Returns false when the changes are for another edition than the
	/// one that is here. The panel sends everything then.
	/// </summary>
	public bool Share( BoxkeeperNetwork change )
	{
		if ( change.Salt != null && !IsComputer( change.Salt ) ) return false;
		if ( change.Salt != null && change.Base != 0 && (change.Base != NetworkRev || change.Salt != _file.Network.Salt) ) return false;

		_unsaved = true;
		if ( change.Salt == null || change.Base == 0 ) _file.Shared.Clear();
		if ( change.Salt == null )
		{
			_file.Network = null;
			_sharedByComputer = null;
			return true;
		}

		var isNew = _file.Network?.Salt != change.Salt;
		_file.Network = new BoxkeeperNetwork { Salt = change.Salt, Secret = change.Secret, Rev = change.Rev };
		var gone = (change.Remove ?? new()).Select( e => Key( e ) ).ToHashSet();
		if ( gone.Count > 0 ) _file.Shared.RemoveAll( e => gone.Contains( Key( e ) ) );
		_file.Shared.AddRange( (change.Add ?? new()).Where( e => IsComputer( e.Computer ) && BoxkeeperText.IsSteamId( e.SteamId ) ).Take( MostShared - _file.Shared.Count ) );

		_sharedByComputer = null;
		if ( isNew ) foreach ( var player in Connection.All.ToList() ) Ask( player );
		CheckAll();
		return true;
	}

	static string Key( BoxkeeperComputer entry ) => entry.Computer + entry.SteamId;

	/// <summary>The visit of someone who is here, or null.</summary>
	public BoxkeeperVisit Of( string steamId ) => _here.TryGetValue( steamId, out var visit ) ? visit : null;

	/// <summary>The account that lends them the game through Steam's family sharing, or null when it is their own.</summary>
	public static string LenderOf( Connection player )
	{
		var owner = player.OwnerSteamId.ToString();
		return BoxkeeperText.IsSteamId( owner ) && owner != player.SteamId.ToString() ? owner : null;
	}

	/// <summary>Starts keeping track of someone, unless that already happened. Someone can be back before their old connection is gone.</summary>
	public BoxkeeperVisit Begin( Connection player )
	{
		var id = player.SteamId.ToString();
		var visit = Of( id );
		if ( visit != null && visit.Connection == player.Id ) return visit;
		if ( visit != null ) End( id, player.DisplayName );
		_here[id] = new BoxkeeperVisit { Connection = player.Id, JoinedAt = BoxkeeperStore.Now(), Owner = LenderOf( player ) };
		return _here[id];
	}

	public void Joined( Connection player )
	{
		var visit = Begin( player );
		visit.JoinedAt = BoxkeeperStore.Now();
		_server.Bridge.Emit( new BoxkeeperEvent
		{
			Type = "player.join", SteamId = player.SteamId.ToString(), Name = player.DisplayName, Owner = visit.Owner,
			Message = visit.Owner == null ? BoxkeeperSay.It( "{0} joined.", player.DisplayName ) : BoxkeeperSay.It( "{0} joined, with the game borrowed from {1}.", player.DisplayName, _server.NameOf( visit.Owner ) )
		} );
		Check( player );
	}

	/// <summary>Says why someone is about to leave, such as "kicked". Forgotten if they are still here a little later.</summary>
	public void Ending( string steamId, string how )
	{
		var visit = steamId == null ? null : Of( steamId );
		if ( visit == null ) return;
		visit.Ending = how;
		visit.EndingAt = BoxkeeperStore.Now();
	}

	/// <summary>Someone who was refused never joined, so they can't leave either.</summary>
	public void Left( Connection player )
	{
		var id = player.SteamId.ToString();
		if ( Of( id )?.Connection == player.Id ) End( id, player.DisplayName );
	}

	public void End( string steamId, string name )
	{
		if ( !_here.Remove( steamId, out var visit ) ) return;
		Gone.RemoveAll( g => g.SteamId == steamId );
		Gone.Insert( 0, new BoxkeeperGone { SteamId = steamId, Name = name, At = BoxkeeperStore.Now() } );
		if ( Gone.Count > MostGone ) Gone.RemoveAt( MostGone );
		var seconds = Math.Max( 0, BoxkeeperStore.Now() - visit.JoinedAt );
		var how = visit.Ending != null && BoxkeeperStore.Now() - visit.EndingAt <= 10 ? visit.Ending : null;
		_server.Bridge.Emit( new BoxkeeperEvent
		{
			Type = "player.leave", SteamId = steamId, Name = name, Reason = how, Seconds = seconds,
			Message = how == null ? BoxkeeperSay.It( "{0} left after {1}.", name, BoxkeeperText.Length( seconds ) ) : BoxkeeperSay.It( "{0} left after {1} ({2}).", name, BoxkeeperText.Length( seconds ), InWords( how ) )
		} );
	}

	/// <summary>How a visit ended, for people to read. Both words are written out here so that <c>tools/languages.mjs</c> finds them.</summary>
	public static string InWords( string how ) => how == "kicked" ? BoxkeeperSay.It( "kicked" ) : how == "banned" ? BoxkeeperSay.It( "banned" ) : how;

	/// <summary>
	/// A player's game says which computer it runs on. Only the first answer in a visit counts. A computer that has no saved ID yet,
	/// or not a real one, gets one.
	/// </summary>
	/// <param name="salt">What the server asked with.</param>
	public void Computer( Connection player, string salt, string saved, string hardware )
	{
		if ( !_server.Settings.ComputerIds || player.IsHost ) return;
		if ( salt == Salt ) OwnComputer( player, saved, hardware );
		else if ( _file.Network != null && salt == _file.Network.Salt ) SharedComputer( player, saved, hardware );
	}

	void OwnComputer( Connection player, string saved, string hardware )
	{
		var visit = Begin( player );
		if ( visit.Computer != null ) return;

		var id = player.SteamId.ToString();
		var name = player.DisplayName;
		var wasChanged = !string.IsNullOrEmpty( saved ) && !IsIssued( saved );
		if ( !IsIssued( saved ) )
		{
			saved = Issue( id );
			using ( Rpc.FilterInclude( player ) ) BoxkeeperNet.KeepComputer( Salt, saved );
		}
		if ( !IsComputer( hardware ) ) hardware = null;

		visit.Computer = hardware ?? saved;
		Remember( id, name, saved );
		if ( hardware != null ) Remember( id, name, hardware );
		_server.Bridge.Emit( new BoxkeeperEvent
		{
			Type = "player.computer", SteamId = id, Name = name, Computer = visit.Computer, Saved = saved,
			Message = BoxkeeperSay.It( "{0} plays on computer {1}.", name, visit.Computer.Substring( 0, 8 ).ToUpper() )
		} );
		if ( wasChanged ) TellChanged( player );
		Check( player );
	}

	/// <summary>The same for the ID that several servers have in common. The panel hears about it, so that the others know it after a ban.</summary>
	void SharedComputer( Connection player, string saved, string hardware )
	{
		var visit = Begin( player );
		if ( visit.IsShared ) return;
		visit.IsShared = true;

		var id = player.SteamId.ToString();
		var name = player.DisplayName;
		var secret = _file.Network.Secret;
		if ( !IsComputer( hardware ) ) hardware = null;
		if ( secret == null )
		{
			// This server can't tell whether the saved one is real. It is only compared here, and nobody else hears of it. The panel doesn't trust
			// this server with the IDs of banned players, so it only has their prints.
			saved = IsComputer( saved ) ? PrintOf( saved ) : null;
			if ( hardware != null ) hardware = PrintOf( hardware );
		}
		else if ( !IsIssued( saved, secret ) )
		{
			if ( !string.IsNullOrEmpty( saved ) ) TellChanged( player );
			saved = Issue( id, secret );
			using ( Rpc.FilterInclude( player ) ) BoxkeeperNet.KeepComputer( _file.Network.Salt, saved );
		}

		if ( saved != null ) Remember( id, name, saved );
		if ( hardware != null ) Remember( id, name, hardware );
		if ( secret != null ) _server.Bridge.Emit( new BoxkeeperEvent
		{
			Type = "player.computer.shared", SteamId = id, Name = name, Computer = hardware ?? saved, Saved = saved,
			Message = BoxkeeperSay.It( "{0} plays on computer {1}.", name, (hardware ?? saved).Substring( 0, 8 ).ToUpper() )
		} );
		Check( player );
	}

	/// <summary>Only once in a visit, because someone who changes one saved ID often changes both.</summary>
	void TellChanged( Connection player )
	{
		var id = player.SteamId.ToString();
		var visit = Of( id );
		if ( visit.IsChanged ) return;
		visit.IsChanged = true;
		Tell( "evader.changed", id, player.DisplayName, null, BoxkeeperSay.It( "{0}'s saved computer ID was changed or damaged. That can be an attempt to get around a ban.", player.DisplayName ) );
	}

	/// <summary>
	/// The saved ID for a computer that this account is the first to use. It always gives the same one, so deleting it doesn't help
	/// the same account. The second part proves that it came from this server, or from one that knows the same secret.
	/// </summary>
	public static string Issue( string steamId, string secret )
	{
		var id = Hash( "computer " + steamId, secret ).Substring( 0, 20 );
		return id + Hash( "proof " + id, secret ).Substring( 0, 12 );
	}

	public static bool IsIssued( string saved, string secret ) => IsComputer( saved ) && saved.Substring( 20 ) == Hash( "proof " + saved.Substring( 0, 20 ), secret ).Substring( 0, 12 );

	public string Issue( string steamId ) => Issue( steamId, _file.Secret );
	public bool IsIssued( string saved ) => IsIssued( saved, _file.Secret );

	static string Hash( string text, string secret ) => Convert.ToHexString( SHA256.HashData( Encoding.UTF8.GetBytes( secret + " " + text + " " + secret ) ) ).ToLower();

	/// <summary>What a server that only receives keeps in place of an ID. The panel makes it in the same way.</summary>
	public static string PrintOf( string computer ) => Convert.ToHexString( SHA256.HashData( Encoding.UTF8.GetBytes( "print " + computer ) ) ).Substring( 0, 32 ).ToLower();

	public static bool IsComputer( string text ) => text != null && text.Length == 32 && text.All( c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') );

	public void Remember( string steamId, string name, string computer )
	{
		var now = BoxkeeperStore.Now();
		MakeIndex();
		var known = In( _byPlayer, steamId ).FirstOrDefault( e => e.Computer == computer );
		if ( known != null ) Drop( known );
		var entry = new BoxkeeperComputer { Computer = computer, SteamId = steamId, Name = name, First = known == null ? now : known.First, Last = now };
		_file.Entries.Add( entry );
		Put( _byPlayer, steamId, entry );
		Put( _byComputer, computer, entry );
		_unsaved = true;

		// The list is in the order in which they were last used. What belongs to a banned player is worth the most, so that goes last.
		var mine = In( _byPlayer, steamId );
		foreach ( var old in mine.Take( mine.Count - MostPerPlayer ).ToList() ) Drop( old );
		foreach ( var old in _file.Entries.TakeWhile( e => now - e.Last > KeepFor ).Where( e => _server.Bans.Find( e.SteamId ) == null ).ToList() ) Drop( old );
		if ( _file.Entries.Count > Most ) Drop( _file.Entries.FirstOrDefault( e => _server.Bans.Find( e.SteamId ) == null ) ?? _file.Entries[0] );
	}

	void MakeIndex()
	{
		if ( _byPlayer == null )
		{
			_byPlayer = new Dictionary<string, List<BoxkeeperComputer>>();
			_byComputer = new Dictionary<string, List<BoxkeeperComputer>>();
			foreach ( var entry in _file.Entries )
			{
				Put( _byPlayer, entry.SteamId, entry );
				Put( _byComputer, entry.Computer, entry );
			}
		}
		if ( _sharedByComputer != null ) return;
		_sharedByComputer = new Dictionary<string, List<BoxkeeperComputer>>();
		foreach ( var entry in _file.Shared ) Put( _sharedByComputer, entry.Computer, entry );
	}

	static List<BoxkeeperComputer> In( Dictionary<string, List<BoxkeeperComputer>> index, string key ) => index.TryGetValue( key ?? "", out var list ) ? list : new List<BoxkeeperComputer>();

	static void Put( Dictionary<string, List<BoxkeeperComputer>> index, string key, BoxkeeperComputer entry )
	{
		if ( !index.TryGetValue( key ?? "", out var list ) ) index[key ?? ""] = list = new List<BoxkeeperComputer>();
		list.Add( entry );
	}

	void Drop( BoxkeeperComputer entry )
	{
		_file.Entries.Remove( entry );
		Take( _byPlayer, entry.SteamId, entry );
		Take( _byComputer, entry.Computer, entry );
	}

	static void Take( Dictionary<string, List<BoxkeeperComputer>> index, string key, BoxkeeperComputer entry )
	{
		var list = In( index, key );
		list.Remove( entry );
		if ( list.Count == 0 ) index.Remove( key ?? "" );
	}

	/// <summary>The name that went with an account, or null if it isn't known.</summary>
	public string NameOf( string steamId )
	{
		MakeIndex();
		return In( _byPlayer, steamId ).LastOrDefault()?.Name;
	}

	/// <summary>Other accounts that used a computer which this one used too, the most recent first. Also those who are banned on other servers.</summary>
	public List<BoxkeeperComputer> Others( string steamId )
	{
		if ( !_server.Settings.ComputerIds ) return new List<BoxkeeperComputer>();
		var others = new Dictionary<string, BoxkeeperComputer>();
		MakeIndex();
		foreach ( var mine in In( _byPlayer, steamId ) )
		{
			foreach ( var other in In( _byComputer, mine.Computer ).Concat( In( _sharedByComputer, mine.Computer ) ) )
			{
				if ( other.SteamId == steamId || (others.TryGetValue( other.SteamId ?? "", out var known ) && known.Last >= other.Last) ) continue;
				others[other.SteamId ?? ""] = other;
			}
		}
		return others.Values.OrderByDescending( e => e.Last ).ToList();
	}

	/// <summary>
	/// The ban that someone may be getting around, or null: one of another account on the same computer, or of the account that
	/// lends them the game. Staff and people on the whitelist are trusted, because brothers and sisters often share a computer.
	/// </summary>
	public BoxkeeperPunishment BanBehind( string steamId, string owner )
	{
		if ( _server.Settings.Evaders == "off" || _server.Settings.IsAllowed( steamId ) || _server.Ranks.Has( steamId, "boxkeeper.staff" ) ) return null;
		var lender = owner == null ? null : _server.Bans.Find( owner );
		return lender ?? Others( steamId ).Select( o => _server.Bans.Find( o.SteamId ) ).FirstOrDefault( b => b != null );
	}

	/// <summary>Whether staff were told about this player during this visit, and the ban still stands.</summary>
	public bool IsSuspect( string steamId )
	{
		var visit = steamId == null ? null : Of( steamId );
		return visit?.Suspected != null && BanBehind( steamId, visit.Owner ) != null;
	}

	/// <summary>Tells staff once per visit about someone who may be getting around a ban, or removes them if the server is set to.</summary>
	public void Check( Connection player )
	{
		var id = player.SteamId.ToString();
		var visit = Of( id );
		var ban = visit == null ? null : BanBehind( id, visit.Owner );
		var kick = _server.Settings.Evaders == "kick";
		if ( ban == null || (visit.Suspected == ban.SteamId && !kick) ) return;

		visit.Suspected = ban.SteamId;
		var message = Suspicion( player.DisplayName, ban, visit.Owner );
		Tell( kick ? "evader.refused" : "evader.found", id, player.DisplayName, ban.Reason, kick ? BoxkeeperSay.Both( message, BoxkeeperSay.It( "They were kicked." ) ) : message );
		if ( !kick ) return;
		Ending( id, "kicked" );
		player.Kick( BoxkeeperSay.It( Refusal ) );
	}

	/// <summary>Writes it down and tells the staff who are here.</summary>
	void Tell( string type, string steamId, string name, string reason, string message )
	{
		_server.Bridge.Emit( new BoxkeeperEvent { Type = type, SteamId = steamId, Name = name, Reason = reason, Message = message } );
		foreach ( var staff in _server.With( "boxkeeper.alts" ) ) BoxkeeperNotice.Alert( staff, message );
	}

	/// <summary>Looks at everyone again, because someone else may have been banned since they joined.</summary>
	public void CheckAll()
	{
		foreach ( var player in Connection.All.ToList() ) Check( player );
	}

	public static string Suspicion( string name, BoxkeeperPunishment ban, string owner ) => BoxkeeperSay.It( ban.SteamId == owner
		? "{0} may be getting around a ban. They borrow the game from {1}, who is banned."
		: "{0} may be getting around a ban. They use the same computer as {1}, who is banned.", name, ban.Name );
}

/// <summary>Someone who left a while ago.</summary>
public sealed class BoxkeeperGone
{
	public string SteamId { get; set; }
	public string Name { get; set; }
	public long At { get; set; }
}

/// <summary>Someone who is on the server now.</summary>
public sealed class BoxkeeperVisit
{
	public Guid Connection { get; set; }
	public long JoinedAt { get; set; }

	/// <summary>The account that lends them the game, or null when it is their own.</summary>
	public string Owner { get; set; }

	public string Computer { get; set; }

	/// <summary>Whether their game gave the ID that several servers have in common.</summary>
	public bool IsShared { get; set; }

	/// <summary>Whether staff heard that a saved ID was changed.</summary>
	public bool IsChanged { get; set; }

	/// <summary>The banned player that staff were told about.</summary>
	public string Suspected { get; set; }

	public string Ending { get; set; }
	public long EndingAt { get; set; }
}
