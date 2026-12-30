/// <summary>What has happened to each player: punishments, warnings and staff notes.</summary>
public sealed class BoxkeeperHistory
{
	const int Most = 3000;

	BoxkeeperHistoryFile _file;
	bool _unsaved;

	/// <summary>The entries by player, the oldest first, or null when that has to be made again.</summary>
	Dictionary<string, List<BoxkeeperRecord>> _byPlayer;

	public long Rev => _file.Rev;

	public BoxkeeperHistory()
	{
		if ( BoxkeeperStore.LoadState( "history", Read ) ) return;

		_file = new BoxkeeperHistoryFile { Rev = BoxkeeperStore.Now() };
		_unsaved = true;
	}

	bool Read( string json )
	{
		_file = JsonSerializer.Deserialize<BoxkeeperHistoryFile>( json, BoxkeeperStore.Options );
		return _file != null && _file.Entries != null;
	}

	/// <summary>Saves if anything changed. A failed save is tried again on the next call.</summary>
	public void SaveIfNeeded()
	{
		if ( !_unsaved ) return;
		BoxkeeperStore.SaveState( "history", JsonSerializer.Serialize( _file, BoxkeeperStore.Options ) );
		_unsaved = false;
	}

	/// <summary>Everything that is saved.</summary>
	public BoxkeeperHistoryFile File() => _file;

	public BoxkeeperRecord Add( string type, string steamId, string name, string reason, BoxkeeperActor by, long until )
	{
		var record = new BoxkeeperRecord
		{
			Number = ++_file.Last, Type = type, SteamId = steamId, Name = name, Reason = reason, By = by, At = BoxkeeperStore.Now(), Until = until
		};
		_file.Entries.Add( record );

		// Notes were written to be kept, so the oldest of everything else goes first.
		if ( _file.Entries.Count > Most )
			_file.Entries.Remove( _file.Entries.FirstOrDefault( r => r.Type != "note" ) ?? _file.Entries[0] );
		Changed();
		return record;
	}

	/// <summary>A kind of entry, in words.</summary>
	public static string What( string type ) => type switch
	{
		"ban" => "Ban", "ban.edit" => "Ban changed", "unban" => "Unban", "kick" => "Kick", "warn" => "Warning", "note" => "Note",
		"gag" => "Gag", "ungag" => "Ungag", "mute" => "Mute", "unmute" => "Unmute", "jail" => "Jail", "unjail" => "Let out of jail", _ => type
	};

	/// <summary>Everything about one player, newest first.</summary>
	public List<BoxkeeperRecord> Of( string steamId ) => About( steamId ).OrderByDescending( r => r.Number ).ToList();

	List<BoxkeeperRecord> About( string steamId )
	{
		if ( _byPlayer == null )
		{
			_byPlayer = new Dictionary<string, List<BoxkeeperRecord>>();
			foreach ( var record in _file.Entries )
			{
				if ( !_byPlayer.TryGetValue( record.SteamId ?? "", out var list ) ) _byPlayer[record.SteamId ?? ""] = list = new List<BoxkeeperRecord>();
				list.Add( record );
			}
		}
		return _byPlayer.TryGetValue( steamId ?? "", out var found ) ? found : new List<BoxkeeperRecord>();
	}

	/// <summary>How many warnings still count.</summary>
	public int Warnings( string steamId, int days )
	{
		var since = BoxkeeperStore.Now() - days * 86400L;
		return About( steamId ).Count( r => r.Type == "warn" && r.At > since );
	}

	public BoxkeeperRecord Find( long number ) => _file.Entries.FirstOrDefault( r => r.Number == number );

	public void Remove( BoxkeeperRecord record )
	{
		if ( _file.Entries.Remove( record ) ) Changed();
	}

	void Changed()
	{
		_byPlayer = null;
		_file.Rev++;
		_unsaved = true;
	}
}
