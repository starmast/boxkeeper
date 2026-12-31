/// <summary>Builds the core's menu pages. Each one only holds what the person looking at it may see and do.</summary>
public static class BoxkeeperViews
{
	public static void Register( BoxkeeperServer s )
	{
		Add( s, "players", "Players", "group", null, a => Players( s, a ) );
		Add( s, "reports", "Reports", "flag", null, a => Reports( s, a ) );
		Add( s, "staff", "Staff chat", "forum", "boxkeeper.staff", a => Staff( s ) );
		Add( s, "bans", "Bans", "block", "boxkeeper.ban", a => Bans( s, a ) );
		Add( s, "whitelist", "Whitelist", "checklist", "boxkeeper.whitelist", a => Whitelist( s, a ) );
		Add( s, "log", "Log", "history", "boxkeeper.log", a => Log( s, a ) );
		Add( s, "chat", "Chat and kills", "speaker_notes", "boxkeeper.log", a => Logged( s ) );
		Add( s, "settings", "Settings", "settings", "boxkeeper.settings", a => Settings( s ) );
		Add( s, "help", "Commands", "terminal", null, a => Help( s, a ) );
	}

	static void Add( BoxkeeperServer s, string id, string title, string icon, string permission, Func<BoxkeeperActor, BoxkeeperTable> build ) =>
		s.Pages.Add( new BoxkeeperPage { Id = id, Title = title, Icon = icon, Permission = permission, Build = build } );

	/// <summary>The tabs this person has and the page they asked for, or the first page when they may not see it.</summary>
	public static BoxkeeperMenuData Menu( BoxkeeperServer s, BoxkeeperActor actor, string page )
	{
		var allowed = s.Pages.Where( p => s.Commands.May( actor, p.Permission ) ).ToList();
		var data = new BoxkeeperMenuData { Page = page };
		foreach ( var p in allowed.Where( p => p.Parent == null ) ) data.Tabs.Add( new BoxkeeperTab { Id = p.Id, Title = p.Title, Icon = p.Icon } );
		if ( s.Commands.May( actor, "boxkeeper.staff" ) ) data.Reasons = s.Settings.Reasons.Select( r => new BoxkeeperChoice { Text = r.Text, Length = r.Length } ).ToList();

		if ( page.StartsWith( "players:" ) && BoxkeeperText.IsSteamId( page.Substring( 8 ) ) )
		{
			data.Table = Player( s, actor, page.Substring( 8 ) );
			return data;
		}

		var found = allowed.FirstOrDefault( p => p.Id == page ) ?? allowed[0];
		data.Page = found.Id;
		data.Table = found.Build( actor );
		return data;
	}

	/// <summary>
	/// Puts a page in the language of this server. Titles, buttons and everything else that is the same for all pages can be written in plain English,
	/// because it is looked up here. Only names of players stay as they are.
	/// </summary>
	public static BoxkeeperMenuData Translated( BoxkeeperMenuData data )
	{
		foreach ( var tab in data.Tabs ) tab.Title = BoxkeeperSay.It( tab.Title );
		var table = data.Table;
		if ( table.Back == null ) table.Title = BoxkeeperSay.It( table.Title );
		table.Note = BoxkeeperSay.It( table.Note );
		foreach ( var row in table.Rows )
		{
			if ( row.Avatar == null ) row.Title = BoxkeeperSay.It( row.Title );
			row.Detail = BoxkeeperSay.It( row.Detail );
		}
		foreach ( var button in table.Buttons.Concat( table.Rows.SelectMany( r => r.Buttons ) ) )
		{
			button.Text = BoxkeeperSay.It( button.Text );
			button.Hint = BoxkeeperSay.It( button.Hint );
		}
		data.Words = Words.ToDictionary( w => w, w => BoxkeeperSay.It( w ) );
		return data;
	}

	/// <summary>What the menu itself says in players' games.</summary>
	static readonly string[] Words =
	{
		"Back", "Cancel", "Type a command, such as !help", "How long: 30m, 2h, 1d, 2w or perm", "Reason", "Steam ID (17 digits)", "Rank", "New value", "Write here"
	};

	static BoxkeeperButton Button( string text, string icon, string type, string steamId, string name, string asks = "" ) => new BoxkeeperButton
	{
		Text = text, Icon = icon, Asks = asks.Split( ' ' ).Where( x => x != "" ).ToList(), Request = new BoxkeeperRequest { Type = type, SteamId = steamId, Name = name }
	};

	static string Ago( long at ) => BoxkeeperSay.It( "{0} ago", BoxkeeperText.Length( BoxkeeperStore.Now() - at ) );

	static BoxkeeperTable Players( BoxkeeperServer s, BoxkeeperActor actor )
	{
		var staff = s.Commands.May( actor, "boxkeeper.staff" );
		var table = new BoxkeeperTable { Title = "Players", Note = staff ? null : "Pick a player to report them to staff." };
		foreach ( var player in Connection.All )
		{
			var id = player.SteamId.ToString();
			var detail = s.Ranks.Of( id ).Name;
			if ( staff )
			{
				foreach ( var flag in s.Flags( id ) ) detail += ", " + BoxkeeperSay.It( flag );
				var warnings = s.History.Warnings( id, s.Settings.WarningDays );
				if ( warnings > 0 ) detail += ", " + BoxkeeperSay.Count( warnings, "1 warning", "{0} warnings" );
			}
			table.Rows.Add( new BoxkeeperRow { Title = player.DisplayName, Detail = detail, Avatar = id, Open = "players:" + id } );
		}
		foreach ( var gone in s.Visits.Gone.Where( g => BoxkeeperPlayers.Online( g.SteamId ) == null ) )
			table.Rows.Add( new BoxkeeperRow
			{
				Title = gone.Name, Detail = BoxkeeperSay.It( staff && s.Bans.Find( gone.SteamId ) != null ? "Left {0}, banned" : "Left {0}", Ago( gone.At ) ), Avatar = gone.SteamId, Open = "players:" + gone.SteamId
			} );
		return table;
	}

	static BoxkeeperTable Player( BoxkeeperServer s, BoxkeeperActor actor, string id )
	{
		var name = s.NameOf( id );
		var online = BoxkeeperPlayers.Online( id ) != null;
		var table = new BoxkeeperTable { Title = name, Note = BoxkeeperSay.It( online ? "{0}" : "{0}, not here now", s.Ranks.Of( id ).Name ), Back = "players" };

		foreach ( var command in s.Commands.All().Where( c => c.HasTarget && c.Title != null ) )
		{
			if ( command.Online && !online ) continue;
			if ( command.Shown != null && !command.Shown( id ) ) continue;
			if ( s.Commands.Refusal( actor, command, id ) != null ) continue;
			var asks = command.Takes.Split( ' ' ).Skip( 1 ).Select( t => t.Replace( "?", "" ) ).ToList();
			var button = Button( command.Title, command.Icon, command.Type, id, name, string.Join( " ", asks ) );
			button.Hint = command.Hint;
			if ( asks.Contains( "rank" ) ) button.Choices = RanksBelow( s, actor );
			table.Buttons.Add( button );
		}

		if ( s.Commands.May( actor, "boxkeeper.alts" ) )
		{
			var lender = s.Visits.Of( id )?.Owner;
			if ( lender != null ) table.Rows.Add( new BoxkeeperRow
			{
				Title = BoxkeeperSay.It( "Borrows the game from {0}", s.NameOf( lender ) ), Detail = s.Bans.Find( lender ) == null ? "Family sharing" : "Family sharing. That account is banned", Avatar = lender, Open = "players:" + lender
			} );
			foreach ( var other in s.Visits.Others( id ).Take( 20 ) )
				table.Rows.Add( new BoxkeeperRow { Title = BoxkeeperSay.It( "Same computer: {0}", other.Name ), Detail = BoxkeeperSay.It( s.Bans.Find( other.SteamId ) == null ? "Last there {0}" : "Banned, last there {0}", Ago( other.Last ) ), Avatar = other.SteamId, Open = "players:" + other.SteamId } );
		}

		if ( !s.Commands.May( actor, "boxkeeper.notes" ) ) return table;
		foreach ( var record in s.History.Of( id ).Take( 50 ) ) table.Rows.Add( Record( s, actor, record ) );
		if ( table.Rows.Count == 0 ) table.Rows.Add( new BoxkeeperRow { Title = "No history", Detail = "Nothing has been recorded about this player." } );
		return table;
	}

	static List<string> RanksBelow( BoxkeeperServer s, BoxkeeperActor actor )
	{
		var mine = actor.Kind == "console" ? int.MaxValue : s.Ranks.Of( actor.SteamId ).Immunity;
		return s.Ranks.All().Where( r => r.Immunity < mine ).Select( r => r.Id ).ToList();
	}

	static BoxkeeperRow Record( BoxkeeperServer s, BoxkeeperActor actor, BoxkeeperRecord record )
	{
		var what = BoxkeeperSay.It( BoxkeeperHistory.What( record.Type ) );
		var title = what + (string.IsNullOrEmpty( record.Reason ) ? "" : ": " + record.Reason);
		var row = new BoxkeeperRow { Title = title, Detail = BoxkeeperSay.It( "#{0} by {1}, {2}", record.Number, record.By?.Name ?? "?", Ago( record.At ) ) };
		if ( !s.MayRemove( actor, record ) ) return row;

		var remove = Button( "Remove", "delete", "record.remove", null, what + " #" + record.Number );
		remove.Request.Number = record.Number;
		remove.Confirm = true;
		row.Buttons.Add( remove );
		return row;
	}

	static BoxkeeperTable Reports( BoxkeeperServer s, BoxkeeperActor actor )
	{
		var staff = s.Commands.May( actor, "boxkeeper.reports" );
		var reports = staff ? s.Reports.All().Where( r => s.MayHandle( actor.SteamId, r.SteamId ) ).ToList() : s.Reports.By( actor.SteamId );
		var table = new BoxkeeperTable { Title = staff ? "Reports" : "Your reports", Note = staff ? null : "To report someone, pick them on the Players page." };

		foreach ( var report in reports.Take( 50 ) )
		{
			var state = BoxkeeperSay.It( report.State == "open" ? "Waiting" : report.State == "claimed" ? "With {0}" : "Closed by {0}", report.Staff?.Name ?? "?" );
			var detail = BoxkeeperSay.It( string.IsNullOrEmpty( report.Answer ) ? "{0}, from {1}, {2}" : "{0}, from {1}, {2}. Answer: {3}", state, report.From.Name, Ago( report.At ), report.Answer );
			var row = new BoxkeeperRow { Title = "#" + report.Number + " " + report.Name + ": " + report.Text, Detail = detail };
			table.Rows.Add( row );
			if ( !staff ) continue;

			row.Buttons.Add( new BoxkeeperButton { Text = "Player", Icon = "person", Open = "players:" + report.SteamId } );
			if ( report.State == "closed" ) continue;
			var claim = Button( "Take", "front_hand", "report.claim", null, null );
			claim.Request.Number = report.Number;
			if ( report.State == "open" ) row.Buttons.Add( claim );
			var close = Button( "Close", "check", "report.close", null, BoxkeeperSay.It( "Report #{0}", report.Number ), "text" );
			close.Request.Number = report.Number;
			row.Buttons.Add( close );
		}
		if ( table.Rows.Count == 0 ) table.Rows.Add( new BoxkeeperRow { Title = "No reports" } );
		return table;
	}

	static BoxkeeperTable Staff( BoxkeeperServer s )
	{
		var table = new BoxkeeperTable { Title = "Staff chat", Note = BoxkeeperSay.It( "Online: {0}", string.Join( ", ", s.With( "boxkeeper.staff" ).Select( c => c.DisplayName ) ) ) };
		table.Buttons.Add( Button( "Write", "edit", "staff.say", null, null, "text" ) );
		foreach ( var line in s.StaffChat.OrderByDescending( l => l.At ).Take( 50 ) )
			table.Rows.Add( new BoxkeeperRow { Title = line.Text, Detail = line.From + ", " + Ago( line.At ) } );
		return table;
	}

	static BoxkeeperTable Bans( BoxkeeperServer s, BoxkeeperActor actor )
	{
		var table = new BoxkeeperTable { Title = "Bans" };
		table.Buttons.Add( Button( "Ban by Steam ID", "block", "ban", null, null, "steamid length reason" ) );
		foreach ( var ban in s.Bans.All().OrderByDescending( b => b.At ).Take( 100 ) )
		{
			var by = BoxkeeperSay.It( ban.Number == 0 ? "By {1}, {2}." : "#{0} by {1}, {2}.", ban.Number, BoxkeeperPunishments.Giver( ban ), Ago( ban.At ) );
			var row = new BoxkeeperRow { Title = ban.Name + ": " + ban.Reason, Detail = BoxkeeperSay.Both( by, BoxkeeperPunishments.Ends( ban ) ), Avatar = ban.SteamId, Open = "players:" + ban.SteamId };
			table.Rows.Add( row );
		}
		if ( table.Rows.Count == 0 ) table.Rows.Add( new BoxkeeperRow { Title = "Nobody is banned" } );
		return table;
	}

	static BoxkeeperTable Whitelist( BoxkeeperServer s, BoxkeeperActor actor )
	{
		var table = new BoxkeeperTable { Title = "Whitelist", Note = s.Settings.Whitelist ? "On. Only staff and these people can join." : "Off. Anyone can join." };
		if ( s.Commands.May( actor, "boxkeeper.settings" ) )
		{
			var turn = Button( s.Settings.Whitelist ? "Turn off" : "Turn on", "power_settings_new", "settings.set", null, "whitelist" );
			turn.Request.Text = s.Settings.Whitelist ? "off" : "on";
			table.Buttons.Add( turn );
		}
		table.Buttons.Add( Button( "Add by Steam ID", "add", "whitelist.add", null, null, "steamid" ) );
		foreach ( var person in s.Settings.Allowed() )
		{
			var row = new BoxkeeperRow { Title = person.Name, Detail = person.SteamId, Avatar = person.SteamId };
			row.Buttons.Add( Button( "Remove", "delete", "whitelist.remove", person.SteamId, person.Name ) );
			table.Rows.Add( row );
		}
		return table;
	}

	static BoxkeeperTable Log( BoxkeeperServer s, BoxkeeperActor actor )
	{
		var table = new BoxkeeperTable { Title = "Log", Note = "The last 100 things that happened. The panel keeps the full history." };
		for ( var i = s.Bridge.Recent.Count - 1; i >= 0; i-- )
		{
			var e = s.Bridge.Recent[i];
			var needed = e.Type == "note" ? "boxkeeper.notes" : e.Type == "staff.chat" ? "boxkeeper.staff" : e.Type.StartsWith( "report" ) ? "boxkeeper.reports"
				: e.Type.StartsWith( "evader" ) ? "boxkeeper.alts" : null;
			if ( !s.Commands.May( actor, needed ) || (e.Type.StartsWith( "report" ) && !s.MayHandle( actor.SteamId, e.SteamId )) ) continue;
			table.Rows.Add( new BoxkeeperRow { Title = e.Message, Detail = Ago( e.At ) } );
		}
		return table;
	}

	static BoxkeeperTable Logged( BoxkeeperServer s )
	{
		var since = BoxkeeperStore.Now() - s.Settings.LogDays * 86400L;
		var table = new BoxkeeperTable
		{
			Title = "Chat and kills",
			Note = BoxkeeperSay.Count( s.Settings.LogDays, "The last 200 things that players said, did to each other and built. The panel keeps them for 1 day.",
				"The last 200 things that players said, did to each other and built. The panel keeps them for {0} days." )
		};
		foreach ( var e in s.Bridge.Logged.Where( e => e.At > since ).Reverse() )
			table.Rows.Add( new BoxkeeperRow { Title = e.Message, Detail = Ago( e.At ), Open = e.SteamId == null ? null : "players:" + (e.Actor?.SteamId ?? e.SteamId) } );
		if ( table.Rows.Count == 0 ) table.Rows.Add( new BoxkeeperRow { Title = "Nothing yet", Detail = "The setting \"logs\" says what is written down." } );
		return table;
	}

	static BoxkeeperTable Settings( BoxkeeperServer s )
	{
		var table = new BoxkeeperTable { Title = "Settings" };
		foreach ( var setting in s.Settings.Describe().Where( x => x.Group == null ) )
		{
			var value = setting.Value.Length > 150 ? setting.Value.Substring( 0, 150 ) + "…" : setting.Value;
			var row = new BoxkeeperRow { Title = setting.Name + ": " + value, Detail = BoxkeeperSay.Lines( setting.Help ) };
			var change = Button( "Change", "edit", "settings.set", null, setting.Name, "value" );
			change.Choices = setting.Choices ?? new List<string>();
			row.Buttons.Add( change );
			table.Rows.Add( row );
		}
		table.Buttons.Add( Button( "Debug file", "bug_report", "debug", null, null ) );
		return table;
	}

	static BoxkeeperTable Help( BoxkeeperServer s, BoxkeeperActor actor )
	{
		var table = new BoxkeeperTable { Title = "Commands", Note = "Type these in chat, or in the box below." };
		foreach ( var command in s.Commands.For( actor ).Where( c => c.Words.Count > 0 ) )
			table.Rows.Add( new BoxkeeperRow { Title = command.Usage(), Detail = BoxkeeperSay.It( command.Help ) } );
		return table;
	}
}
