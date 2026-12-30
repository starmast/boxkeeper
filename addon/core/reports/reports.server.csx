/// <summary>Reports from players, and what staff did about them.</summary>
public sealed class BoxkeeperReports
{
	const int KeepClosed = 200;

	BoxkeeperReportFile _file;
	bool _unsaved;

	public long Rev => _file.Rev;

	public BoxkeeperReports()
	{
		if ( BoxkeeperStore.LoadState( "reports", Read ) ) return;

		_file = new BoxkeeperReportFile { Rev = BoxkeeperStore.Now() };
		_unsaved = true;
	}

	bool Read( string json )
	{
		_file = JsonSerializer.Deserialize<BoxkeeperReportFile>( json, BoxkeeperStore.Options );
		return _file != null && _file.Entries != null;
	}

	/// <summary>Saves if anything changed. A failed save is tried again on the next call.</summary>
	public void SaveIfNeeded()
	{
		if ( !_unsaved ) return;
		BoxkeeperStore.SaveState( "reports", JsonSerializer.Serialize( _file, BoxkeeperStore.Options ) );
		_unsaved = false;
	}

	/// <summary>Unfinished reports first, then the newest closed ones.</summary>
	public List<BoxkeeperReport> All() => _file.Entries.OrderBy( r => r.State == "closed" ).ThenByDescending( r => r.Number ).ToList();

	public BoxkeeperReport Find( long number ) => _file.Entries.FirstOrDefault( r => r.Number == number );

	public List<BoxkeeperReport> By( string steamId ) => _file.Entries.Where( r => r.From.SteamId == steamId ).OrderByDescending( r => r.Number ).ToList();

	public BoxkeeperReport Open( BoxkeeperActor from, string steamId, string name, string text )
	{
		var report = new BoxkeeperReport { Number = ++_file.Last, From = from, SteamId = steamId, Name = name, Text = text, At = BoxkeeperStore.Now() };
		_file.Entries.Add( report );
		var closed = _file.Entries.Where( r => r.State == "closed" ).ToList();
		if ( closed.Count > KeepClosed ) _file.Entries.Remove( closed[0] );
		Changed();
		return report;
	}

	public void Claim( BoxkeeperReport report, BoxkeeperActor staff )
	{
		report.State = "claimed";
		report.Staff = staff;
		Changed();
	}

	public void Close( BoxkeeperReport report, BoxkeeperActor staff, string answer )
	{
		report.State = "closed";
		report.Staff = staff;
		report.Answer = answer;
		report.ClosedAt = BoxkeeperStore.Now();
		Changed();
	}

	void Changed()
	{
		_file.Rev++;
		_unsaved = true;
	}
}
