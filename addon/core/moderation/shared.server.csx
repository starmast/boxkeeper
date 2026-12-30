/// <summary>
/// What this server has in common with others: bans, gags, voice mutes, ranks and staff. The servers can't reach each other, so the panel compares
/// their lists and sends each one what it misses. Everything here comes from the panel, and nobody in the game can send it.
/// </summary>
public sealed class BoxkeeperShared
{
	/// <summary>With more changes than this at once, such as when a server starts to share its bans, the log gets one line for all of them.</summary>
	const int MostLines = 5;

	readonly BoxkeeperServer _server;

	public BoxkeeperShared( BoxkeeperServer server ) { _server = server; }

	public void Register()
	{
		Add( "shared.punishments", "Take over punishments from other servers.", Punishments );
		Add( "shared.staff", "Take over the ranks and staff that several servers share.", Staff );
		Add( "shared.computers", "Take over which computers belong to players who are banned on other servers.", Computers );
		Add( "rank.earned", "Take over who has a rank for the time they played.", Earned );
	}

	void Add( string type, string help, Func<BoxkeeperActor, BoxkeeperArgs, BoxkeeperResult> run ) =>
		_server.Commands.Add( new BoxkeeperCommandInfo { Type = type, OnlyPanel = true, Help = help, Run = run } );

	/// <summary>How to write about each list. All of them are whole sentences, because other languages change more than one word.</summary>
	sealed class Words
	{
		public BoxkeeperPunishments List { get; set; }

		/// <summary>With who got it, by whom, when it ends and why.</summary>
		public string New { get; set; }
		public string Changed { get; set; }

		/// <summary>With who lifted it, whose it was, and on which server.</summary>
		public string Lifted { get; set; }
		public string LiftedIn { get; set; }

		/// <summary>With whose it was.</summary>
		public string Gone { get; set; }

		public Func<long, string> ManyNew { get; set; }
		public Func<long, string> ManyGone { get; set; }

		/// <summary>What the player is told, with the reason and when it ends. Null for bans, which end with a kick.</summary>
		public string Notice { get; set; }
	}

	Words About( string list )
	{
		if ( list == "bans" ) return new Words
		{
			List = _server.Bans, New = "{0} is banned here too, by {1}. {2} Reason: {3}", Changed = "{0}'s ban was changed, by {1}. {2} Reason: {3}",
			Lifted = "{0} unbanned {1}. That counts here too.", LiftedIn = "{0} unbanned {1} in {2}. That counts here too.", Gone = "{0}'s shared ban was taken away.",
			ManyNew = n => BoxkeeperSay.Count( n, "1 ban was taken over from other servers.", "{0} bans were taken over from other servers." ),
			ManyGone = n => BoxkeeperSay.Count( n, "1 shared ban was taken away.", "{0} shared bans were taken away." )
		};
		if ( list == "gags" ) return new Words
		{
			List = _server.Gags, New = "{0} is gagged here too, by {1}. {2} Reason: {3}", Changed = "{0}'s gag was changed, by {1}. {2} Reason: {3}",
			Lifted = "{0} ungagged {1}. That counts here too.", LiftedIn = "{0} ungagged {1} in {2}. That counts here too.", Gone = "{0}'s shared gag was taken away.",
			ManyNew = n => BoxkeeperSay.Count( n, "1 gag was taken over from other servers.", "{0} gags were taken over from other servers." ),
			ManyGone = n => BoxkeeperSay.Count( n, "1 shared gag was taken away.", "{0} shared gags were taken away." ), Notice = "You can't use chat. Reason: {0}. {1}"
		};
		if ( list == "mutes" ) return new Words
		{
			List = _server.Mutes, New = "{0} is muted here too, by {1}. {2} Reason: {3}", Changed = "{0}'s mute was changed, by {1}. {2} Reason: {3}",
			Lifted = "{0} unmuted {1}. That counts here too.", LiftedIn = "{0} unmuted {1} in {2}. That counts here too.", Gone = "{0}'s shared mute was taken away.",
			ManyNew = n => BoxkeeperSay.Count( n, "1 mute was taken over from other servers.", "{0} mutes were taken over from other servers." ),
			ManyGone = n => BoxkeeperSay.Count( n, "1 shared mute was taken away.", "{0} shared mutes were taken away." ), Notice = "Nobody can hear your voice. Reason: {0}. {1}"
		};
		return null;
	}

	BoxkeeperResult Punishments( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var words = About( args.List );
		if ( words == null || args.Changes == null ) return BoxkeeperResult.No( "There is no such list." );

		var done = words.List.Share( args.Changes, args.Number );
		var news = done.Where( c => IsNews( c ) ).ToList();
		foreach ( var change in news.Where( c => c.Entry != null ) ) Tell( words, change.Entry );
		if ( args.List == "mutes" && news.Count > 0 ) _server.SendMutes();

		if ( news.Count > MostLines ) Write( args.List, null, Count( news, words ) );
		else foreach ( var change in news ) Write( args.List, change, Sentence( change, words ) );
		return new BoxkeeperResult { Ok = true, Message = BoxkeeperSay.It( "Took over {0} of {1}.", done.Count, args.Changes.Count ), Count = done.Count };
	}

	/// <summary>Whether people would notice. Where an entry comes from, or whether it may be changed here, makes no difference to them.</summary>
	static bool IsNews( BoxkeeperSharedChange change ) =>
		change.Entry == null || change.Before == null || change.Entry.Until != change.Before.Until || change.Entry.Reason != change.Before.Reason;

	/// <summary>Applies it to someone who is playing now.</summary>
	void Tell( Words words, BoxkeeperPunishment entry )
	{
		var player = BoxkeeperPlayers.Online( entry.SteamId );
		if ( player == null || HasEnded( entry ) ) return;
		if ( words.Notice == null )
		{
			_server.Visits.Ending( entry.SteamId, "banned" );
			player.Kick( BoxkeeperPunishments.BanNotice( entry, _server.Settings.Appeal ) );
		}
		else BoxkeeperNotice.Alert( player, BoxkeeperSay.It( words.Notice, entry.Reason, BoxkeeperPunishments.Ends( entry ) ) );
	}

	static bool HasEnded( BoxkeeperPunishment entry ) => entry.Until != 0 && entry.Until <= BoxkeeperStore.Now();

	static string Sentence( BoxkeeperSharedChange change, Words words )
	{
		var entry = change.Entry;
		if ( entry != null )
			return BoxkeeperSay.It( change.Before == null ? words.New : words.Changed, entry.Name, BoxkeeperPunishments.Giver( entry ), BoxkeeperPunishments.Ends( entry ), entry.Reason );
		if ( change.By == null ) return BoxkeeperSay.It( words.Gone, change.Before.Name );
		return BoxkeeperSay.It( string.IsNullOrEmpty( change.From ) || change.From == BoxkeeperPunishments.ThePanel ? words.Lifted : words.LiftedIn, change.By.Name, change.Before.Name, change.From );
	}

	static string Count( List<BoxkeeperSharedChange> news, Words words )
	{
		var ended = news.Count( c => c.Entry == null );
		if ( ended == 0 ) return words.ManyNew( news.Count );
		return ended == news.Count ? words.ManyGone( ended ) : BoxkeeperSay.Both( words.ManyNew( news.Count - ended ), words.ManyGone( ended ) );
	}

	void Write( string list, BoxkeeperSharedChange change, string sentence )
	{
		var entry = change?.Entry ?? change?.Before;
		_server.Bridge.Emit( new BoxkeeperEvent
		{
			Type = "shared." + list, Actor = change?.Entry?.By ?? change?.By, SteamId = entry?.SteamId, Name = entry?.Name, Reason = change?.Entry?.Reason, Until = change?.Entry?.Until, Message = sentence
		} );
	}

	BoxkeeperResult Computers( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( args.Network == null ) return BoxkeeperResult.No( "There is no list." );
		return _server.Visits.Share( args.Network ) ? BoxkeeperResult.Done( "Took over the computers." ) : BoxkeeperResult.No( "That doesn't belong to the list that this server has." );
	}

	BoxkeeperResult Earned( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( args.Earned == null ) return BoxkeeperResult.No( "There is no list." );
		var ranks = _server.Ranks;
		var before = new Dictionary<string, int>();
		foreach ( var player in Connection.All ) before[player.SteamId.ToString()] = ranks.Of( player.SteamId.ToString() ).Immunity;
		if ( !ranks.Earn( args.Earned ) ) return BoxkeeperResult.No( "That doesn't belong to the list that this server has." );

		// Only people who are here hear about it, and nobody loses anything that they would have to know about now.
		foreach ( var player in Connection.All )
		{
			var id = player.SteamId.ToString();
			var rank = ranks.Of( id );
			if ( rank.Immunity <= before[id] || ranks.EarnedBy( id )?.Id != rank.Id ) continue;
			BoxkeeperNotice.Alert( player, BoxkeeperSay.It( "You have played here a lot, so you are now {0}. Thank you!", rank.Name ) );
			_server.Bridge.Emit( new BoxkeeperEvent { Type = "rank.earned", SteamId = id, Name = player.DisplayName, Rank = rank.Id, Message = BoxkeeperSay.It( "{0} is now {1}, for the time they played.", player.DisplayName, rank.Name ) } );
		}
		return BoxkeeperResult.Done( "Took over the ranks for playing." );
	}

	BoxkeeperResult Staff( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( args.Staff == null || args.Staff.Ranks == null || args.Staff.Users == null ) return BoxkeeperResult.No( "There is no list." );

		var ranks = _server.Ranks;
		var people = ranks.SharedUsers().Concat( args.Staff.Users ).GroupBy( u => u.SteamId ).Select( g => g.Last() ).ToList();
		var before = people.ToDictionary( u => u.SteamId, u => ranks.Of( u.SteamId ).Id );
		ranks.Share( args.Staff );

		var changed = people.Where( u => ranks.Of( u.SteamId ).Id != before[u.SteamId] ).ToList();
		if ( changed.Count > MostLines ) _server.Bridge.Emit( new BoxkeeperEvent { Type = "shared.staff", Message = BoxkeeperSay.Count( changed.Count, "The shared staff list changed the rank of 1 person here.", "The shared staff list changed the ranks of {0} people here." ) } );
		else foreach ( var user in changed )
		{
			var rank = ranks.Of( user.SteamId );
			_server.Bridge.Emit( new BoxkeeperEvent { Type = "shared.staff", SteamId = user.SteamId, Name = user.Name, Rank = rank.Id, Message = BoxkeeperSay.It( "{0} is now {1} here, because of the shared staff list.", user.Name, rank.Name ) } );
		}
		return BoxkeeperResult.Done( "Took over the shared ranks." );
	}
}
