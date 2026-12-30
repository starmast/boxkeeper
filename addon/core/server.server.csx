/// <summary>
/// Everything Boxkeeper keeps track of on this server. Each part gets this object, and a gamemode module finds it through
/// <see cref="BoxkeeperLink"/>, so new parts don't need changes to the core.
/// </summary>
public sealed class BoxkeeperServer
{
	public readonly BoxkeeperBridge Bridge = new();
	public readonly BoxkeeperRanks Ranks = new();
	public readonly BoxkeeperPunishments Bans = new BoxkeeperPunishments( "bans" );
	public readonly BoxkeeperPunishments Gags = new BoxkeeperPunishments( "gags" );
	public readonly BoxkeeperPunishments Mutes = new BoxkeeperPunishments( "mutes" );
	public readonly BoxkeeperPunishments Jails = new BoxkeeperPunishments( "jails" );
	public readonly BoxkeeperHistory History = new();
	public readonly BoxkeeperReports Reports = new();
	public readonly BoxkeeperSettings Settings = new();
	public readonly BoxkeeperPlayers Players = new();
	public readonly BoxkeeperVisits Visits;
	public readonly BoxkeeperCommands Commands;
	public readonly BoxkeeperModules Modules;
	public readonly List<BoxkeeperPage> Pages = new();
	public readonly List<BoxkeeperChatLine> StaffChat = new();

	string _about;

	/// <summary>Changes when what this server can do changes, such as its settings.</summary>
	public long AboutRev { get; private set; }

	public BoxkeeperServer()
	{
		Commands = new BoxkeeperCommands( Ranks, KnownName );
		Settings.BanRanks = () => Ranks.All().Where( r => r.Id != "owner" && Ranks.Everything( r ).Any( p => p == "*" || p == "boxkeeper.ban" ) ).Select( r => r.Id ).ToList();
		Settings.AllRanks = () => Ranks.All().Select( r => r.Id ).ToList();
		Visits = new BoxkeeperVisits( this );
		Modules = new BoxkeeperModules( this );
		Commands.Objection = Modules.WhyNotDo;
		Players.IsJailed = id => id != null && Jails.Find( id ) != null;
		Players.MayVanish = id => Ranks.Has( id, "boxkeeper.spectate" );
		new BoxkeeperModeration( this ).Register();
		new BoxkeeperRankEditor( this ).Register();
		new BoxkeeperShared( this ).Register();
		new BoxkeeperPlayerCommands( this ).Register();
		new BoxkeeperPrivateMessages( this ).Register();
		new BoxkeeperHelpCommands( this ).Register();
		BoxkeeperViews.Register( this );
	}

	public void Save()
	{
		Bans.SaveIfNeeded();
		Gags.SaveIfNeeded();
		Mutes.SaveIfNeeded();
		Jails.SaveIfNeeded();
		Ranks.SaveIfNeeded();
		History.SaveIfNeeded();
		Reports.SaveIfNeeded();
		Settings.SaveIfNeeded();
		Visits.SaveIfNeeded();
	}

	/// <summary>Writes down what this server can do, if that changed. Modules add to it after the core has started, and can be taken out again.</summary>
	public void SaveAbout()
	{
		var about = JsonSerializer.Serialize( BoxkeeperAbout.Describe( this ), BoxkeeperStore.Options );
		if ( about == _about ) return;
		BoxkeeperStore.Write( "about.msg", about );
		_about = about;
		AboutRev++;
	}

	/// <summary>Everyone online who has a permission.</summary>
	public List<Connection> With( string permission ) => Connection.All.Where( c => Ranks.Has( c.SteamId.ToString(), permission ) ).ToList();

	/// <summary>
	/// Whether someone may see and handle reports about this player. Staff don't get the ones about themselves. Owners do, because a
	/// report about the only owner would otherwise reach nobody.
	/// </summary>
	public bool MayHandle( string staffId, string reportedId ) => staffId != reportedId || Ranks.Of( staffId ).Id == "owner";

	/// <summary>Whether someone may remove a warning or note: their own, or anyone's when they may also unban.</summary>
	public bool MayRemove( BoxkeeperActor actor, BoxkeeperRecord record ) =>
		(record.Type == "warn" || record.Type == "note") && Commands.May( actor, "boxkeeper.notes" )
		&& ((actor.SteamId != null && record.By?.SteamId == actor.SteamId) || Commands.May( actor, "boxkeeper.unban" ));

	public string NameOf( string steamId ) => BoxkeeperPlayers.Online( steamId )?.DisplayName ?? KnownName( steamId );

	/// <summary>The last name we saw for someone who isn't here, or their Steam ID.</summary>
	public string KnownName( string steamId ) =>
		Visits.Gone.FirstOrDefault( g => g.SteamId == steamId )?.Name ?? Bans.Find( steamId )?.Name ?? History.Of( steamId ).FirstOrDefault()?.Name ?? Ranks.Users().Concat( Ranks.SharedUsers() ).FirstOrDefault( u => u.SteamId == steamId )?.Name
		?? Visits.NameOf( steamId ) ?? steamId;

	/// <summary>What is going on with a player right now, in words the menu and panel can show.</summary>
	public List<string> Flags( string steamId )
	{
		// texts: gagged, muted, jailed, frozen, god, unseen, possible ban evader
		var flags = new List<string>();
		if ( Gags.Find( steamId ) != null ) flags.Add( "gagged" );
		if ( Mutes.Find( steamId ) != null ) flags.Add( "muted" );
		if ( Jails.Find( steamId ) != null ) flags.Add( "jailed" );
		if ( Players.IsFrozen( steamId ) ) flags.Add( "frozen" );
		if ( Players.IsGod( steamId ) ) flags.Add( "god" );
		if ( Players.IsUnseen( steamId ) ) flags.Add( "unseen" );
		if ( Visits.IsSuspect( steamId ) ) flags.Add( "possible ban evader" );
		return flags;
	}

	/// <summary>Why someone may not write this for others to read, or null: they are gagged, or a module objects.</summary>
	public string WhyNotWrite( string steamId, string text )
	{
		var gag = steamId == null ? null : Gags.Find( steamId );
		if ( gag != null ) return BoxkeeperSay.It( "You can't use chat. Reason: {0}. {1}", gag.Reason, BoxkeeperPunishments.Ends( gag ) );
		var player = BoxkeeperPlayers.Online( steamId );
		var why = player == null ? null : Modules.WhyNotSay( player, text );
		return string.IsNullOrEmpty( why ) ? null : why;
	}

	/// <summary>Keeps jailed players near their place. It has to run often.</summary>
	public void HoldJailed() => Players.HoldJailed( Jails.All().Select( j => j.SteamId ).ToList(), Settings.JailPlace( Networking.MapName ) );

	/// <summary>Tells someone why they can't get away, if they are in jail.</summary>
	public void TellJailed( Connection player )
	{
		var jail = Jails.Find( player.SteamId.ToString() );
		if ( jail != null ) BoxkeeperNotice.Alert( player, BoxkeeperSay.It( "You are in jail. Reason: {0}. {1}", jail.Reason, BoxkeeperPunishments.Ends( jail ) ) );
	}

	public void TellStaff( string text )
	{
		foreach ( var staff in With( "boxkeeper.staff" ) ) BoxkeeperNotice.Tell( staff, text );
	}

	/// <summary>Sends the list of muted players, because each listener's game does the muting.</summary>
	/// <param name="only">Who gets it, or null for everyone.</param>
	public void SendMutes( Connection only = null )
	{
		var muted = string.Join( ",", Connection.All.Select( c => c.SteamId.ToString() ).Where( id => Mutes.Find( id ) != null ) );
		if ( only == null ) BoxkeeperNet.Mutes( muted );
		else using ( Rpc.FilterInclude( only ) ) BoxkeeperNet.Mutes( muted );
	}
}

/// <summary>Where a gamemode's own part finds the running server.</summary>
public static class BoxkeeperLink
{
	static readonly BoxkeeperServer[] Running = new BoxkeeperServer[1];

	public static BoxkeeperServer Current() => Running[0];
	public static void Set( BoxkeeperServer server ) => Running[0] = server;
}

/// <summary>A page a module or the core adds to the menu. It is described by the server, so it needs no code on players' machines.</summary>
public sealed class BoxkeeperPage
{
	public string Id { get; set; }
	public string Title { get; set; }
	public string Icon { get; set; }
	public string Permission { get; set; }
	public Func<BoxkeeperActor, BoxkeeperTable> Build { get; set; }

	/// <summary>The page whose buttons lead here, for a page that has no tab of its own.</summary>
	public string Parent { get; set; }

	/// <summary>The module it belongs to, or null.</summary>
	public BoxkeeperModule Module { get; set; }
}
