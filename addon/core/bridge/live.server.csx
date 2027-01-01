/// <summary>
/// The live connection to the panel, on servers that have it. It only makes things faster: everything is in the files first, and the panel reads
/// those when there is no link.
/// </summary>
public static class BoxkeeperLive
{
	/// <summary>What the panel reads. The rest is nobody else's business, such as the secret that computer IDs are made with.</summary>
	static readonly HashSet<string> Pushed = new()
	{
		"snapshot.msg", "about.msg", "state/ranks.msg", "state/bans.msg", "state/gags.msg", "state/mutes.msg", "state/jails.msg", "state/history.msg",
		"state/reports.msg", "state/settings.msg"
	};

	/// <summary>Empty until it was tried. A list, because a static class can't have a field that changes.</summary>
	static readonly List<bool> Found = new();

	/// <summary>Whether this server has the compiled part. That can't change while it runs, so it is only tried once.</summary>
	static bool IsThere()
	{
		if ( Found.Count > 0 ) return Found[0];
		var isThere = false;
		try
		{
			BoxkeeperSocketLink.IsOpen();
			isThere = true;
		}
		catch ( Exception ) { }
		Found.Add( isThere );
		return isThere;
	}

	/// <summary>"open", "closed", or "none" on a server without the compiled part.</summary>
	public static string State() => !IsThere() ? "none" : BoxkeeperSocketLink.IsOpen() ? "open" : "closed";

	/// <summary>Whether the panel has put something in the inbox since this was last asked.</summary>
	public static bool TakeWake() => IsThere() && BoxkeeperSocketLink.TakeWake();

	/// <summary>Sends the panel a file that is on the disk now, if that is one it reads.</summary>
	/// <param name="name">Such as "state/bans.msg".</param>
	public static void Push( string name, byte[] file )
	{
		if ( IsPushed( name ) && IsThere() ) BoxkeeperSocketLink.Push( BoxkeeperStore.Root + "/" + name, file );
	}

	public static bool IsPushed( string name ) => Pushed.Contains( name ) || (name.StartsWith( "events/" ) && name.EndsWith( ".msg" ));
}
