/// <summary>A saved list with at most one entry per player: the bans, the gags or the voice mutes.</summary>
public sealed class BoxkeeperPunishments
{
	/// <summary>How many ended ones to remember for the panel. It usually reads them within seconds.</summary>
	const int MostLifted = 1000;

	readonly string _name;
	BoxkeeperPunishmentFile _file;
	bool _unsaved;

	/// <summary>The entries by player, or null when that has to be made again. Going through thousands of them for everyone who plays takes too long.</summary>
	Dictionary<string, BoxkeeperPunishment> _byPlayer;

	/// <summary>When the first of them ends, so that nobody has to go through all of them to see that nothing did. 0 when that has to be found again.</summary>
	long _firstEnd;

	public long Rev => _file.Rev;

	/// <param name="name">The file's name: "bans", "gags" or "mutes".</param>
	public BoxkeeperPunishments( string name )
	{
		_name = name;
		if ( BoxkeeperStore.LoadState( name, Read ) ) return;

		_file = new BoxkeeperPunishmentFile { Rev = BoxkeeperStore.Now() };
		_unsaved = true;
	}

	bool Read( string json )
	{
		_file = JsonSerializer.Deserialize<BoxkeeperPunishmentFile>( json, BoxkeeperStore.Options );
		if ( _file == null || _file.Entries == null || _file.Lifted == null ) return false;

		// Lists from before servers could share them don't have these numbers.
		foreach ( var entry in _file.Entries.Where( e => e.Changed == 0 ) ) entry.Changed = entry.At;
		_file.Last = Math.Max( _file.Last, _file.Entries.Select( e => e.Changed ).DefaultIfEmpty( 0 ).Max() );
		return true;
	}

	/// <summary>Saves if anything changed. A failed save is tried again on the next call.</summary>
	public void SaveIfNeeded()
	{
		if ( !_unsaved ) return;
		BoxkeeperStore.SaveState( _name, JsonSerializer.Serialize( _file, BoxkeeperStore.Options ) );
		_unsaved = false;
	}

	/// <summary>The player's entry, or null if there isn't one or it has ended.</summary>
	public BoxkeeperPunishment Find( string steamId )
	{
		if ( _byPlayer == null )
		{
			_byPlayer = new Dictionary<string, BoxkeeperPunishment>();
			foreach ( var one in _file.Entries ) _byPlayer.TryAdd( one.SteamId ?? "", one );
		}
		return _byPlayer.TryGetValue( steamId ?? "", out var entry ) && !HasEnded( entry ) ? entry : null;
	}

	/// <summary>Everything that is saved.</summary>
	public BoxkeeperPunishmentFile File() => _file;

	public List<BoxkeeperPunishment> All() => _file.Entries.Where( p => !HasEnded( p ) ).ToList();

	static bool HasEnded( BoxkeeperPunishment entry ) => entry.Until != 0 && entry.Until <= BoxkeeperStore.Now();

	/// <summary>Adds an entry that was made on this server, replacing any the player already has.</summary>
	public void Add( BoxkeeperPunishment entry )
	{
		entry.Changed = Next();
		entry.From = null;
		entry.Locked = false;
		_file.Entries.RemoveAll( p => p.SteamId == entry.SteamId );
		_file.Lifted.RemoveAll( l => l.SteamId == entry.SteamId );
		_file.Entries.Add( entry );
		Changed();
	}

	/// <summary>Ends an entry because someone on this server wants that.</summary>
	public void Remove( string steamId, BoxkeeperActor by = null )
	{
		if ( _file.Entries.RemoveAll( p => p.SteamId == steamId ) == 0 ) return;
		_file.Lifted.RemoveAll( l => l.SteamId == steamId );
		_file.Lifted.Add( new BoxkeeperLifted { SteamId = steamId, Changed = Next(), By = by } );
		if ( _file.Lifted.Count > MostLifted ) _file.Lifted.RemoveAt( 0 );
		Changed();
	}

	long Next()
	{
		_file.Last = Math.Max( BoxkeeperStore.Now(), _file.Last + 1 );
		return _file.Last;
	}

	/// <summary>
	/// Takes over what the panel says changed on other servers. Leaves out anyone whose entry here isn't the one that the panel saw. Returns what
	/// it did.
	/// </summary>
	/// <param name="seen">The highest number that the panel knows of. The next change here gets a higher one.</param>
	public List<BoxkeeperSharedChange> Share( List<BoxkeeperSharedChange> changes, long seen )
	{
		// Looked up once, because a list of a thousand bans for each of a hundred changes would take too long.
		var here = new Dictionary<string, BoxkeeperPunishment>();
		foreach ( var entry in _file.Entries ) here[entry.SteamId] = entry;
		var done = new Dictionary<string, BoxkeeperSharedChange>();
		foreach ( var change in changes.Where( c => BoxkeeperText.IsSteamId( c.SteamId ) && (c.Entry == null || c.Entry.SteamId == c.SteamId) ) )
		{
			change.Before = here.GetValueOrDefault( change.SteamId );
			if ( (change.Before?.Changed ?? 0) == change.Over && (change.Before != null || change.Entry != null) ) done[change.SteamId] = change;
		}
		_file.Last = Math.Max( _file.Last, seen );
		if ( done.Count == 0 ) return new List<BoxkeeperSharedChange>();

		_file.Entries.RemoveAll( e => done.ContainsKey( e.SteamId ) );
		_file.Lifted.RemoveAll( l => done.ContainsKey( l.SteamId ) );
		_file.Entries.AddRange( done.Values.Where( c => c.Entry != null ).Select( c => c.Entry ) );
		Changed();
		return done.Values.ToList();
	}

	/// <summary>Removes entries that have ended and returns them.</summary>
	public List<BoxkeeperPunishment> TakeEnded()
	{
		if ( _firstEnd == 0 ) _firstEnd = _file.Entries.Where( p => p.Until != 0 ).Select( p => p.Until ).DefaultIfEmpty( long.MaxValue ).Min();
		var now = BoxkeeperStore.Now(); // Asked once, because there can be thousands of them.
		if ( now < _firstEnd ) return new List<BoxkeeperPunishment>();
		var ended = _file.Entries.Where( p => p.Until != 0 && p.Until <= now ).ToList();
		foreach ( var entry in ended ) _file.Entries.Remove( entry );
		if ( ended.Count > 0 ) Changed();
		return ended;
	}

	void Changed()
	{
		_byPlayer = null;
		_firstEnd = 0;
		_file.Rev++;
		_unsaved = true;
	}

	/// <summary>"It ends in 2 days." or "It is permanent."</summary>
	public static string Ends( BoxkeeperPunishment entry ) =>
		entry.Until == 0 ? BoxkeeperSay.It( "It is permanent." ) : BoxkeeperSay.It( "It ends in {0}.", BoxkeeperText.Length( entry.Until - BoxkeeperStore.Now() ) );

	/// <summary>What the panel puts in the place of a server's name when someone did it there.</summary>
	public const string ThePanel = "the panel"; // not a text

	/// <summary>Who gave it, and on which server if that was another one.</summary>
	public static string Giver( BoxkeeperPunishment entry )
	{
		var name = entry.By?.Name ?? "?";
		if ( string.IsNullOrEmpty( entry.From ) ) return name;
		return entry.From == ThePanel ? BoxkeeperSay.It( "{0}, in the panel", name ) : BoxkeeperSay.It( "{0}, from {1}", name, entry.From );
	}

	/// <summary>Steam cuts off what a kicked player is told after about 128 characters, and some letters count as several.</summary>
	const int NoticeBytes = 125;

	/// <summary>What a banned player is told when they try to join. If it is too long, the end of the reason goes.</summary>
	/// <param name="appeal">Where they can ask about it, or empty.</param>
	public static string BanNotice( BoxkeeperPunishment ban, string appeal )
	{
		var left = BoxkeeperText.Length( ban.Until - BoxkeeperStore.Now() );
		var notice = ban.Until == 0 ? BoxkeeperSay.It( ban.Number == 0 ? "Banned for good." : "Banned for good (#{0}).", ban.Number )
			: BoxkeeperSay.It( ban.Number == 0 ? "Banned, {0} left." : "Banned, {0} left (#{1}).", left, ban.Number );
		if ( !string.IsNullOrEmpty( appeal ) ) notice = BoxkeeperSay.Both( notice, BoxkeeperSay.It( "Appeal: {0}.", appeal ) );
		return Fit( BoxkeeperSay.Both( notice, BoxkeeperSay.It( "Reason: {0}", "" ) ), ban.Reason );
	}

	/// <summary>Adds the reason to what a kicked player is told, as far as it fits.</summary>
	public static string Fit( string notice, string reason )
	{
		var room = NoticeBytes - Encoding.UTF8.GetByteCount( notice );
		return room < 8 ? notice.TrimEnd() : notice + BoxkeeperText.Cut( reason, room );
	}
}
