/// <summary>Who has which rank, and what each rank may do.</summary>
public sealed class BoxkeeperRanks
{
	BoxkeeperRankFile _file;
	bool _unsaved;

	/// <summary>
	/// The ranks and staff that several servers have in common. The panel keeps that list, and this is this server's copy. It lies on top of the
	/// server's own list, which comes back unchanged when they aren't shared any more.
	/// </summary>
	BoxkeeperRankFile _shared = new();
	bool _unsavedShared;

	/// <summary>Who has a rank for the time they played. The panel adds that up, on all servers where it counts, and this is what it found.</summary>
	BoxkeeperEarnedFile _earned = new();
	bool _unsavedEarned;

	/// <summary>While a whole new list arrives: who was on the old one and hasn't come up yet.</summary>
	readonly HashSet<string> _notYet = new();

	/// <summary>The IDs of the ranks that people can earn, or null when that has to be worked out again.</summary>
	HashSet<string> _earnable;

	/// <summary>Who was given a rank here, and on several servers, by player. Null when that has to be made again.</summary>
	Dictionary<string, BoxkeeperRankedUser> _own;
	Dictionary<string, List<BoxkeeperRankedUser>> _common;

	const int MostEarned = 5000;

	public long Rev => _file.Rev;

	/// <summary>Which edition of the shared list this is. 0 when there is none.</summary>
	public long SharedRev => _shared.Rev;

	/// <summary>Which edition of the ranks for playing this is. 0 when there are none.</summary>
	public long EarnedRev => _earned.Rev;

	public BoxkeeperRanks()
	{
		if ( !BoxkeeperStore.LoadState( "shared", ReadShared ) ) _shared = new BoxkeeperRankFile();
		if ( !BoxkeeperStore.LoadState( "earned", ReadEarned ) ) _earned = new BoxkeeperEarnedFile();
		if ( BoxkeeperStore.LoadState( "ranks", Read ) ) return;

		_file = new BoxkeeperRankFile { Rev = BoxkeeperStore.Now(), Ranks = Defaults() };
		_unsaved = true;
	}

	bool Read( string json )
	{
		_file = JsonSerializer.Deserialize<BoxkeeperRankFile>( json, BoxkeeperStore.Options );
		return _file != null && _file.Ranks != null && _file.Users != null && _file.Ranks.Count > 0;
	}

	bool ReadShared( string json )
	{
		_shared = JsonSerializer.Deserialize<BoxkeeperRankFile>( json, BoxkeeperStore.Options );
		return _shared != null && _shared.Ranks != null && _shared.Users != null;
	}

	bool ReadEarned( string json )
	{
		_earned = JsonSerializer.Deserialize<BoxkeeperEarnedFile>( json, BoxkeeperStore.Options );
		return _earned != null && _earned.People != null;
	}

	/// <summary>Takes over another edition of the shared list. Every server has its own Player rank, and Owner is the same everywhere.</summary>
	public void Share( BoxkeeperRankFile shared )
	{
		_shared = shared;
		_shared.Ranks.RemoveAll( r => r.Id == "owner" || r.Id == "player" );
		_unsavedShared = true;
		_earnable = null;
		_common = null;
	}

	/// <summary>Whether a rank comes from the panel's shared list, so that it can't be changed here.</summary>
	public bool IsShared( string id ) => _shared.Ranks.Any( r => r.Id == id );

	/// <summary>The people on the shared list.</summary>
	public List<BoxkeeperRankedUser> SharedUsers() => _shared.Users;

	public static List<BoxkeeperRank> Defaults() => new List<BoxkeeperRank>
	{
		new BoxkeeperRank { Id = "owner", Name = "Owner", Immunity = 100, Permissions = new List<string> { "*" } },
		new BoxkeeperRank
		{
			Id = "admin", Name = "Admin", Immunity = 75, Inherits = "moderator",
			Permissions = new List<string>
			{
				"boxkeeper.unban", "boxkeeper.ranks", "boxkeeper.whitelist", "boxkeeper.slay", "boxkeeper.god", "boxkeeper.props.all", "boxkeeper.log", "boxkeeper.announce",
				"panel.server"
			}
		},
		new BoxkeeperRank
		{
			Id = "moderator", Name = "Moderator", Immunity = 50, Inherits = "player",
			Permissions = new List<string>
			{
				"panel.access", "boxkeeper.staff", "boxkeeper.kick", "boxkeeper.ban", "boxkeeper.warn", "boxkeeper.gag", "boxkeeper.mute", "boxkeeper.notes", "boxkeeper.alts",
				"boxkeeper.reports", "boxkeeper.goto", "boxkeeper.bring", "boxkeeper.freeze", "boxkeeper.spectate", "boxkeeper.noclip", "boxkeeper.props"
			}
		},
		new BoxkeeperRank { Id = "player", Name = "Player", Immunity = 0 }
	};

	/// <summary>Saves if anything changed. A failed save is tried again on the next call.</summary>
	public void SaveIfNeeded()
	{
		if ( _unsaved ) BoxkeeperStore.SaveState( "ranks", JsonSerializer.Serialize( _file, BoxkeeperStore.Options ) );
		_unsaved = false;
		if ( _unsavedShared ) BoxkeeperStore.SaveState( "shared", JsonSerializer.Serialize( _shared, BoxkeeperStore.Options ) );
		_unsavedShared = false;
		if ( _unsavedEarned ) BoxkeeperStore.SaveState( "earned", JsonSerializer.Serialize( _earned, BoxkeeperStore.Options ) );
		_unsavedEarned = false;
	}

	public BoxkeeperRank Find( string id ) => _shared.Ranks.FirstOrDefault( r => r.Id == id ) ?? _file.Ranks.FirstOrDefault( r => r.Id == id );

	/// <summary>The people who were given a rank on this server.</summary>
	public List<BoxkeeperRankedUser> Users() => _file.Users;

	/// <summary>Everyone who has a rank for playing.</summary>
	public BoxkeeperEarnedFile EarnedFile() => _earned;

	/// <summary>How many ranks this server has of its own.</summary>
	public int OwnCount() => _file.Ranks.Count;

	public List<BoxkeeperRank> All() => _file.Ranks.Where( r => !IsShared( r.Id ) ).Concat( _shared.Ranks ).OrderByDescending( r => r.Immunity ).ToList();

	/// <summary>A player's rank: the strongest of the one they have here, the ones they have on several servers and the one they earned by playing.</summary>
	public BoxkeeperRank Of( string steamId )
	{
		var given = GivenTo( steamId );
		var earned = EarnedBy( steamId );
		return earned != null && earned.Immunity > given.Immunity ? earned : given;
	}

	/// <summary>The rank that someone has for the time they played, or null. It only counts when it is stronger than what they were given.</summary>
	public BoxkeeperRank EarnedBy( string steamId ) => steamId != null && _earned.People.TryGetValue( steamId, out var id ) && CanBeEarned( id ) ? Find( id ) : null;

	/// <summary>
	/// Whether playing long enough may be all it takes to get a rank. Nobody chose these people, so it can't be one that lets them do what staff do,
	/// or that protects them from staff. The panel asks the same, but a rank can also change later.
	/// </summary>
	public bool CanBeEarned( string id )
	{
		if ( _earnable == null )
		{
			var everyones = Everything( Lowest() );
			var ranks = All().Select( r => new { r.Id, r.Immunity, IsStaff = Everything( r ).Any( p => IsForStaff( p ) && !everyones.Contains( p ) ) } ).ToList();
			var weakest = ranks.Where( r => r.IsStaff ).Select( r => r.Immunity ).DefaultIfEmpty( 101 ).Min();
			_earnable = ranks.Where( r => r.Id != "player" && r.Immunity < weakest ).Select( r => r.Id ).ToHashSet();
		}
		return _earnable.Contains( id );
	}

	static bool IsForStaff( string permission ) => permission == "*" || permission.StartsWith( "panel." ) || (permission.StartsWith( "boxkeeper." ) && permission != "boxkeeper.noclip");

	/// <summary>Takes over who earned a rank. Returns false when the changes are for another edition than the one that is here. The panel sends everything then.</summary>
	public bool Earn( BoxkeeperEarnedChange change )
	{
		if ( change.Base != 0 && change.Base != _earned.Rev ) return false;
		if ( change.Base == 0 )
		{
			_notYet.Clear();
			foreach ( var id in _earned.People.Keys ) _notYet.Add( id );
		}
		foreach ( var one in change.Remove ?? new List<BoxkeeperEarned>() ) _earned.People.Remove( one.SteamId ?? "" );
		foreach ( var one in change.Add ?? new List<BoxkeeperEarned>() )
		{
			if ( !BoxkeeperText.IsSteamId( one.SteamId ) || one.Rank == null ) continue;
			_notYet.Remove( one.SteamId );
			if ( _earned.People.Count < MostEarned + _notYet.Count || _earned.People.ContainsKey( one.SteamId ) ) _earned.People[one.SteamId] = one.Rank;
		}
		_earned.Rev = change.Rev;
		if ( !change.IsLast ) return true; // It isn't saved until it is complete. If the server stops before that, the panel starts again.

		foreach ( var id in _notYet ) _earned.People.Remove( id );
		_notYet.Clear();
		_unsavedEarned = true;
		return true;
	}

	/// <summary>The rank that staff gave someone, here or on several servers.</summary>
	BoxkeeperRank GivenTo( string steamId )
	{
		var best = OwnOf( steamId );
		if ( _common == null )
		{
			_common = new Dictionary<string, List<BoxkeeperRankedUser>>();
			foreach ( var one in _shared.Users )
			{
				if ( !_common.TryGetValue( one.SteamId ?? "", out var list ) ) _common[one.SteamId ?? ""] = list = new List<BoxkeeperRankedUser>();
				list.Add( one );
			}
		}
		if ( !_common.TryGetValue( steamId ?? "", out var ranks ) ) return best;
		foreach ( var user in ranks )
		{
			if ( HasEnded( user ) ) continue;
			var rank = Find( user.Rank );
			if ( rank != null && rank.Immunity > best.Immunity ) best = rank;
		}
		return best;
	}

	/// <summary>Someone's entry on this server's own list, or null.</summary>
	BoxkeeperRankedUser Own( string steamId )
	{
		if ( _own == null )
		{
			_own = new Dictionary<string, BoxkeeperRankedUser>();
			foreach ( var one in _file.Users ) _own.TryAdd( one.SteamId ?? "", one );
		}
		return _own.TryGetValue( steamId ?? "", out var user ) ? user : null;
	}

	/// <summary>
	/// The rank someone has on this server alone. Someone without one who already has the game's own "admin" permission counts as an admin, so a
	/// server's existing admins keep working.
	/// </summary>
	BoxkeeperRank OwnOf( string steamId )
	{
		var user = Own( steamId );
		var rank = user == null ? null : Find( HasEnded( user ) ? user.After : user.Rank );
		if ( rank != null ) return rank;

		var online = BoxkeeperPlayers.Online( steamId );
		if ( online != null )
		{
			if ( online.HasPermission( "boxkeeper.owner" ) ) return Find( "owner" ) ?? Lowest();
			if ( online.HasPermission( "admin" ) ) return Find( "admin" ) ?? Lowest();
		}
		return Lowest();
	}

	static bool HasEnded( BoxkeeperRankedUser user ) => user.Until != 0 && user.Until <= BoxkeeperStore.Now();

	BoxkeeperRank Lowest() => Find( "player" ) ?? new BoxkeeperRank { Id = "player", Name = "Player" };

	public bool Has( string steamId, string permission )
	{
		var rank = Of( steamId );
		for ( var depth = 0; rank != null && depth < 10; depth++ )
		{
			if ( rank.Permissions.Contains( "*" ) || rank.Permissions.Contains( permission ) ) return true;
			rank = rank.Inherits == null ? null : Find( rank.Inherits );
		}
		return false;
	}

	/// <summary>Every permission a rank has, with the ones from the ranks it builds on.</summary>
	public List<string> Everything( BoxkeeperRank rank )
	{
		var all = new List<string>();
		for ( var depth = 0; rank != null && depth < 10; depth++ )
		{
			all.AddRange( rank.Permissions );
			rank = rank.Inherits == null ? null : Find( rank.Inherits );
		}
		return all;
	}

	public void Save( BoxkeeperRank rank )
	{
		_file.Ranks.RemoveAll( r => r.Id == rank.Id );
		_file.Ranks.Add( rank );
		Changed();
	}

	public void Delete( string id )
	{
		_file.Ranks.RemoveAll( r => r.Id == id );
		Changed();
	}

	/// <summary>Gives a rank. With <paramref name="minutes"/> above 0 it ends, and they go back to the rank they had.</summary>
	public void Set( string steamId, string name, string rank, long minutes )
	{
		var before = Own( steamId );
		var after = before == null ? null : before.Until == 0 ? before.Rank : before.After;
		_file.Users.RemoveAll( u => u.SteamId == steamId );

		if ( rank != "player" || minutes > 0 )
			_file.Users.Add( new BoxkeeperRankedUser
			{
				SteamId = steamId,
				Name = name,
				Rank = rank,
				Until = minutes == 0 ? 0 : BoxkeeperStore.Now() + minutes * 60,
				After = minutes == 0 ? null : after
			} );
		Changed();
	}

	/// <summary>The rank that someone goes back to when their temporary one ends, or null.</summary>
	public BoxkeeperRank ComesBack( string steamId )
	{
		var user = Own( steamId );
		return user == null || user.Until == 0 || user.After == null ? null : Find( user.After );
	}

	/// <summary>Moves people whose temporary rank has ended to the rank they had before, and returns them.</summary>
	public List<BoxkeeperRankedUser> TakeEnded()
	{
		var ended = _file.Users.Where( u => HasEnded( u ) ).ToList();
		foreach ( var user in ended )
		{
			_file.Users.Remove( user );
			if ( user.After != null ) _file.Users.Add( new BoxkeeperRankedUser { SteamId = user.SteamId, Name = user.Name, Rank = user.After } );
		}
		if ( ended.Count > 0 ) Changed();
		return ended;
	}

	void Changed()
	{
		_earnable = null;
		_own = null;
		_file.Rev++;
		_unsaved = true;
	}
}
