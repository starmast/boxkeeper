/// <summary>The moderation commands. <see cref="BoxkeeperCommands"/> has already checked ranks before any of these run.</summary>
public sealed class BoxkeeperModeration
{
	/// <summary>Stands for the length a ban already has.</summary>
	const long Unchanged = -1;

	readonly BoxkeeperServer _server;
	readonly Dictionary<string, long> _lastReport = new();

	public BoxkeeperModeration( BoxkeeperServer server ) { _server = server; }

	public void Register()
	{
		Add( "kick", "boxkeeper.kick", "player reason", "Remove a player from the server.", Kick, "kick" );
		_server.Commands.Find( "kick" ).Online = true;
		Add( "ban", "boxkeeper.ban", "player length reason", "Ban a player. Lengths look like 30m, 2h, 1d, 2w or perm.", Ban, "ban" );
		Add( "ban.edit", "boxkeeper.ban", "player length? reason", "Change a ban's length or reason. It keeps its number, who gave it and when.", EditBan, "editban" );
		_server.Commands.Find( "ban.edit" ).NoLength = Unchanged;
		_server.Commands.Find( "ban.edit" ).Hint = "Leave a field empty to keep what it is now. The length counts from when the ban was given.";
		Add( "unban", "boxkeeper.unban", "player", "End a ban. Use their Steam ID.", Unban, "unban" );
		Add( "warn", "boxkeeper.warn", "player reason", "Warn a player. Too many warnings lead to a gag, kick or ban.", Warn, "warn" );
		Add( "gag", "boxkeeper.gag", "player length? reason", "Stop a player from using text chat.", Gag, "gag" );
		Add( "ungag", "boxkeeper.gag", "player", "Let a player use text chat again.", Ungag, "ungag" );
		Add( "mute", "boxkeeper.mute", "player length? reason", "Stop a player's voice from being heard.", Mute, "mute" );
		Add( "unmute", "boxkeeper.mute", "player", "Let a player be heard again.", Unmute, "unmute" );
		Add( "jail", "boxkeeper.freeze", "player length? reason", "Keep a player in one small place. They can't build or hurt anyone, and leaving doesn't end it.", Jail, "jail" );
		Add( "unjail", "boxkeeper.freeze", "player", "Let a player out of jail.", Unjail, "unjail" );
		Add( "jail.place", "boxkeeper.settings", "text?", "Jail players where you stand now, on this map. With off, they are jailed wherever they are.", JailPlace, "jailplace" );
		Add( "note", "boxkeeper.notes", "player text", "Add a note only staff can see.", Note, "note" );
		Add( "history", "boxkeeper.notes", "player", "Show a player's last punishments and notes.", History, "history" );
		Add( "record.remove", "boxkeeper.notes", "number", "Remove your own warning or note by its number. People who can unban can remove anyone's.", RemoveRecord, "unwarn delnote" );
		Add( "rank.set", "boxkeeper.ranks", "player rank length?", "Give a player a rank, for good or for a while.", SetRank, "rank" );
		Add( "whitelist.add", "boxkeeper.whitelist", "player", "Let someone join while the whitelist is on.", Allow, "allow" );
		Add( "whitelist.remove", "boxkeeper.whitelist", "player", "Take someone off the whitelist.", Disallow, "disallow" );
		Add( "settings.set", "boxkeeper.settings", "name value", "Change a setting, such as: !set whitelist on", Change, "set" );
		Add( "modules.load", "boxkeeper.settings", "", "Load the modules again, after their files were changed.", LoadModules, "reloadmodules" );
		Add( "report", null, "player text", "Tell staff about a player.", Report, "report" );
		Add( "alts", "boxkeeper.alts", "player", "See other accounts on a player's computer, and hear when a banned player may be back.", Alts, "alts" );
		Add( "report.claim", "boxkeeper.reports", "number", "Say that you're dealing with a report.", Claim, "claim" );
		Add( "report.close", "boxkeeper.reports", "number text?", "Finish a report. The player sees your answer.", Close, "close" );
		Add( "staff.say", "boxkeeper.staff", "text", "Talk to the other staff.", StaffSay, "staff s" );
		Add( "announce", "boxkeeper.announce", "text", "Show a message to everyone.", Announce, "announce" );
		_server.Commands.Add( new BoxkeeperCommandInfo { Type = "tell", Permission = "boxkeeper.announce", Takes = "player text", AnyRank = true, Online = true, Yourself = true, Help = "Show a message to one player.", Run = Tell } );

		var menu = _server.Commands;
		menu.ShowInMenu( "report", "Report", "flag", null );
		menu.ShowInMenu( "warn", "Warn", "warning", null );
		menu.ShowInMenu( "kick", "Kick", "logout", null );
		menu.ShowInMenu( "ban", "Ban", "block", id => _server.Bans.Find( id ) == null );
		menu.ShowInMenu( "ban.edit", "Change ban", "edit", id => _server.Bans.Find( id ) != null );
		menu.ShowInMenu( "unban", "Unban", "lock_open", id => _server.Bans.Find( id ) != null );
		menu.ShowInMenu( "gag", "Gag", "speaker_notes_off", id => _server.Gags.Find( id ) == null );
		menu.ShowInMenu( "ungag", "Ungag", "chat", id => _server.Gags.Find( id ) != null );
		menu.ShowInMenu( "mute", "Mute", "mic_off", id => _server.Mutes.Find( id ) == null );
		menu.ShowInMenu( "unmute", "Unmute", "mic", id => _server.Mutes.Find( id ) != null );
		menu.ShowInMenu( "jail", "Jail", "fence", id => _server.Jails.Find( id ) == null );
		menu.ShowInMenu( "unjail", "Let out of jail", "door_open", id => _server.Jails.Find( id ) != null );
		menu.ShowInMenu( "note", "Add note", "edit_note", null );
		menu.ShowInMenu( "rank.set", "Set rank", "military_tech", null );

		_server.Commands.Find( "jail" ).Online = true;
		foreach ( var type in new[] { "note", "history", "alts", "report" } ) _server.Commands.Find( type ).AnyRank = true;
	}

	void Add( string type, string permission, string takes, string help, Func<BoxkeeperActor, BoxkeeperArgs, BoxkeeperResult> run, string words ) =>
		_server.Commands.Add( new BoxkeeperCommandInfo { Type = type, Permission = permission, Takes = takes, Help = help, Run = run, Words = words.Split( ' ' ).ToList() } );

	static string CleanReason( string reason )
	{
		var clean = BoxkeeperText.Clean( reason, 200 );
		return clean == "" ? BoxkeeperSay.It( "No reason given" ) : clean;
	}

	static string For( long minutes ) => minutes == 0 ? BoxkeeperSay.It( "permanently" ) : BoxkeeperSay.It( "for {0}", BoxkeeperText.Length( minutes * 60 ) );
	static long End( long minutes ) => minutes == 0 ? 0 : BoxkeeperStore.Now() + minutes * 60;
	static bool BadLength( long minutes ) => minutes < 0 || minutes > BoxkeeperText.MaxMinutes;

	/// <summary>Writes it down everywhere it belongs: the event for the panel and log, and the player's own history. Returns its number there.</summary>
	long Record( string type, BoxkeeperActor by, BoxkeeperArgs args, string reason, long? until, string sentence )
	{
		var record = _server.History.Add( type, args.SteamId, args.Name, reason, by, until ?? 0 );
		_server.Bridge.Emit( new BoxkeeperEvent { Type = type, Actor = by, SteamId = args.SteamId, Name = args.Name, Reason = reason, Until = until, Number = record.Number, Message = sentence } );
		return record.Number;
	}

	BoxkeeperResult Kick( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var reason = CleanReason( args.Reason );
		Record( "kick", by, args, reason, null, BoxkeeperSay.It( "{0} kicked {1}. Reason: {2}", by.Name, args.Name, reason ) );
		_server.Visits.Ending( args.SteamId, "kicked" );
		BoxkeeperPlayers.Online( args.SteamId ).Kick( BoxkeeperPunishments.Fit( BoxkeeperSay.It( "You were kicked. Reason: {0}", "" ), reason ) );
		return BoxkeeperResult.Done( "Kicked {0}.", args.Name );
	}

	BoxkeeperPunishment Punishment( BoxkeeperActor by, BoxkeeperArgs args ) => new BoxkeeperPunishment
	{
		SteamId = args.SteamId, Name = args.Name, Reason = CleanReason( args.Reason ), By = by, At = BoxkeeperStore.Now(), Until = End( args.Minutes )
	};

	BoxkeeperResult Ban( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var problem = WhyLocked( _server.Bans, args.SteamId ) ?? WrongLength( by, args.Minutes );
		if ( problem != null ) return BoxkeeperResult.No( problem );

		var ban = Punishment( by, args );
		if ( CutsShort( by, ban ) ) return BoxkeeperResult.No( "They are already banned for longer. Only someone who can unban may shorten that." );
		ban.Number = Record( "ban", by, args, ban.Reason, ban.Until, BoxkeeperSay.It( "{0} banned {1} {2}. Reason: {3}", by.Name, args.Name, For( args.Minutes ), ban.Reason ) );
		_server.Bans.Add( ban );
		_server.Visits.Ending( args.SteamId, "banned" );
		BoxkeeperPlayers.Online( args.SteamId )?.Kick( BoxkeeperPunishments.BanNotice( ban, _server.Settings.Appeal ) );
		return BoxkeeperResult.Done( BoxkeeperSay.It( "Banned {0} {1}. It is ban #{2}.", args.Name, For( args.Minutes ), ban.Number ) );
	}

	/// <summary>Why a player's entry can't be changed here, or null. That is so when this server only receives shared punishments.</summary>
	static string WhyLocked( BoxkeeperPunishments list, string steamId )
	{
		var entry = list.Find( steamId );
		return entry == null || !entry.Locked ? null : "That counts on several servers, and this one may not change it. Use the shared list in the panel, or another server.";
	}

	/// <summary>Why this person can't give a ban of this length, or null.</summary>
	string WrongLength( BoxkeeperActor by, long minutes )
	{
		if ( BadLength( minutes ) ) return BoxkeeperSay.It( "That isn't a valid length for a ban." );
		if ( by.Kind == "key" )
			return by.Key.LongestBan > 0 && (minutes == 0 || minutes > by.Key.LongestBan) ? BoxkeeperSay.It( "This key can ban for up to {0}.", BoxkeeperText.Length( by.Key.LongestBan * 60 ) ) : null;
		var longest = by.Kind == "console" ? -1 : _server.Settings.LongestBan( _server.Ranks.Of( by.SteamId ).Id );
		return longest >= 0 && (minutes == 0 || minutes > longest) ? BoxkeeperSay.It( "Your rank can ban for up to {0}.", BoxkeeperText.Length( longest * 60L ) ) : null;
	}

	BoxkeeperResult EditBan( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var ban = _server.Bans.Find( args.SteamId );
		if ( ban == null ) return BoxkeeperResult.No( "That player isn't banned." );

		// Someone who could end it now may also let it end sooner, however long it was.
		var isSooner = !BadLength( args.Minutes ) && args.Minutes > 0 && EndsSooner( ban.At + args.Minutes * 60, ban.Until ) && _server.Commands.May( by, "boxkeeper.unban" );
		var problem = WhyLocked( _server.Bans, args.SteamId ) ?? (args.Minutes == Unchanged || isSooner ? null : WrongLength( by, args.Minutes ));
		if ( problem != null ) return BoxkeeperResult.No( problem );

		var reason = BoxkeeperText.Clean( args.Reason, 200 );
		var next = new BoxkeeperPunishment
		{
			SteamId = ban.SteamId, Name = ban.Name, By = ban.By, At = ban.At, Number = ban.Number, Reason = reason == "" ? ban.Reason : reason,
			Until = args.Minutes == Unchanged ? ban.Until : args.Minutes == 0 ? 0 : ban.At + args.Minutes * 60
		};
		if ( next.Until == ban.Until && next.Reason == ban.Reason ) return BoxkeeperResult.No( "That changes nothing." );
		if ( next.Until != 0 && next.Until <= BoxkeeperStore.Now() ) return BoxkeeperResult.No( "The length counts from when the ban was given, so it would be over already. Unban them instead." );
		if ( CutsShort( by, next ) ) return BoxkeeperResult.No( "Only someone who can unban may shorten this ban." );

		_server.Bans.Add( next );
		args.Name = ban.Name;
		var what = next.Until == ban.Until ? BoxkeeperSay.It( "the reason from \"{0}\" to \"{1}\"", ban.Reason, next.Reason )
			: next.Reason == ban.Reason ? BoxkeeperSay.It( "the length from {0} to {1}", Long( ban ), Long( next ) )
			: BoxkeeperSay.It( "the length from {0} to {1}, and the reason from \"{2}\" to \"{3}\"", Long( ban ), Long( next ), ban.Reason, next.Reason );
		Record( "ban.edit", by, args, next.Reason, next.Until,
			ban.Number == 0 ? BoxkeeperSay.It( "{0} changed {1}'s ban: {2}.", by.Name, ban.Name, what ) : BoxkeeperSay.It( "{0} changed {1}'s ban (#{3}): {2}.", by.Name, ban.Name, what, ban.Number ) );
		return BoxkeeperResult.Done( ban.Number == 0 ? BoxkeeperSay.It( "Changed {0}'s ban. {1}", ban.Name, BoxkeeperPunishments.Ends( next ) ) : BoxkeeperSay.It( "Changed {0}'s ban (#{2}). {1}", ban.Name, BoxkeeperPunishments.Ends( next ), ban.Number ) );
	}

	static string Long( BoxkeeperPunishment ban ) => ban.Until == 0 ? BoxkeeperSay.It( "permanent" ) : BoxkeeperText.Length( ban.Until - ban.At );

	static bool EndsSooner( long until, long than ) => until != 0 && (than == 0 || until < than);

	/// <summary>Whether two people are the same one. Keys and the console have no Steam ID, so nobody can tell with those.</summary>
	static bool IsBy( BoxkeeperActor one, BoxkeeperActor other ) => other.SteamId != null && one?.SteamId == other.SteamId;

	/// <summary>
	/// Whether this ban would end one from someone else early, which takes the right to unban. Making someone's ban longer replaces it, and
	/// others can change one's own, so the history is asked as well. Otherwise it could then be cut to a minute.
	/// </summary>
	bool CutsShort( BoxkeeperActor by, BoxkeeperPunishment ban )
	{
		var current = _server.Bans.Find( ban.SteamId );
		if ( current == null || _server.Commands.May( by, "boxkeeper.unban" ) ) return false;

		// This server doesn't know who else had a hand in one from another server.
		if ( current.From != null || !IsBy( current.By, by ) ) return EndsSooner( ban.Until, current.Until );

		var other = _server.History.Of( ban.SteamId ).TakeWhile( r => r.Type != "unban" ).FirstOrDefault( r => (r.Type == "ban" || r.Type == "ban.edit") && !IsBy( r.By, by ) );
		return other != null && EndsSooner( ban.Until, other.Until );
	}

	BoxkeeperResult Unban( BoxkeeperActor by, BoxkeeperArgs args ) => Lift( _server.Bans, "unban", by, args, "That player isn't banned.", "{0} unbanned {1}.", "Unbanned {0}." );

	/// <param name="missing">What to say when there is nothing to lift.</param>
	/// <param name="sentence">For the log, with who did it and for whom.</param>
	/// <param name="done">The answer, with the player's name.</param>
	BoxkeeperResult Lift( BoxkeeperPunishments list, string type, BoxkeeperActor by, BoxkeeperArgs args, string missing, string sentence, string done )
	{
		var entry = list.Find( args.SteamId );
		if ( entry == null ) return BoxkeeperResult.No( missing );
		var locked = WhyLocked( list, args.SteamId );
		if ( locked != null ) return BoxkeeperResult.No( locked );

		list.Remove( args.SteamId, by );
		args.Name = entry.Name;
		Record( type, by, args, null, null, BoxkeeperSay.It( sentence, by.Name, args.Name ) );
		return BoxkeeperResult.Done( BoxkeeperSay.It( done, args.Name ) );
	}

	BoxkeeperResult Warn( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var reason = CleanReason( args.Reason );
		Record( "warn", by, args, reason, null, BoxkeeperSay.It( "{0} warned {1}. Reason: {2}", by.Name, args.Name, reason ) );

		var count = _server.History.Warnings( args.SteamId, _server.Settings.WarningDays );
		var player = BoxkeeperPlayers.Online( args.SteamId );
		if ( player != null ) BoxkeeperNotice.Alert( player, BoxkeeperSay.It( "You were warned. Reason: {0}", reason ) );

		var done = BoxkeeperSay.Count( count, "Warned {1}. They have 1 warning.", "Warned {1}. They have {0} warnings.", args.Name );
		var rule = _server.Settings.RuleFor( count );
		if ( rule == null || (rule.Action == "kick" && player == null) ) return BoxkeeperResult.Done( done );

		// Whatever lasts longer stays.
		var current = rule.Action == "ban" ? _server.Bans.Find( args.SteamId ) : rule.Action == "gag" ? _server.Gags.Find( args.SteamId ) : null;
		if ( current != null && EndsSooner( End( rule.Minutes ), current.Until ) )
			return BoxkeeperResult.Done( BoxkeeperSay.Both( done, rule.Action == "ban" ? BoxkeeperSay.It( "They are already banned for longer." ) : BoxkeeperSay.It( "They are already gagged for longer." ) ) );

		// The rules act for the server, so a moderator's warning can lead to a ban even though the rule set the length.
		var next = new BoxkeeperArgs { SteamId = args.SteamId, Name = args.Name, Minutes = rule.Minutes, Reason = BoxkeeperSay.Count( count, "1 warning. The last was: {1}", "{0} warnings. The last was: {1}", reason ) };
		var server = BoxkeeperActor.Automatic();
		var result = rule.Action == "ban" ? Ban( server, next ) : rule.Action == "gag" ? Gag( server, next ) : Kick( server, next );
		return BoxkeeperResult.Done( BoxkeeperSay.Both( done, result.Message ) );
	}

	BoxkeeperResult Gag( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( BadLength( args.Minutes ) ) return BoxkeeperResult.No( "That isn't a valid length." );
		var locked = WhyLocked( _server.Gags, args.SteamId );
		if ( locked != null ) return BoxkeeperResult.No( locked );
		var gag = Punishment( by, args );
		_server.Gags.Add( gag );
		var player = BoxkeeperPlayers.Online( args.SteamId );
		if ( player != null ) BoxkeeperNotice.Alert( player, BoxkeeperSay.It( "You can't use chat. Reason: {0}. {1}", gag.Reason, BoxkeeperPunishments.Ends( gag ) ) );
		Record( "gag", by, args, gag.Reason, gag.Until, BoxkeeperSay.It( "{0} gagged {1} {2}. Reason: {3}", by.Name, args.Name, For( args.Minutes ), gag.Reason ) );
		return BoxkeeperResult.Done( "Gagged {0} {1}.", args.Name, For( args.Minutes ) );
	}

	BoxkeeperResult Ungag( BoxkeeperActor by, BoxkeeperArgs args ) => Lift( _server.Gags, "ungag", by, args, "That player isn't gagged.", "{0} ungagged {1}.", "Ungagged {0}." );

	BoxkeeperResult Mute( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( BadLength( args.Minutes ) ) return BoxkeeperResult.No( "That isn't a valid length." );
		var locked = WhyLocked( _server.Mutes, args.SteamId );
		if ( locked != null ) return BoxkeeperResult.No( locked );

		var mute = Punishment( by, args );
		_server.Mutes.Add( mute );
		_server.SendMutes();
		var player = BoxkeeperPlayers.Online( args.SteamId );
		if ( player != null ) BoxkeeperNotice.Alert( player, BoxkeeperSay.It( "Nobody can hear your voice. Reason: {0}. {1}", mute.Reason, BoxkeeperPunishments.Ends( mute ) ) );
		Record( "mute", by, args, mute.Reason, mute.Until, BoxkeeperSay.It( "{0} muted {1} {2}. Reason: {3}", by.Name, args.Name, For( args.Minutes ), mute.Reason ) );

		var done = BoxkeeperSay.It( "Muted {0} {1}.", args.Name, For( args.Minutes ) );
		return BoxkeeperResult.Done( player == null || HasVoice( player ) ? done
			: BoxkeeperSay.Both( done, "Warning: this gamemode may use s&box's built-in voice chat, which addons can't mute. Gag or kick them if they carry on." ) );
	}

	static bool HasVoice( Connection player ) => Game.ActiveScene.GetAllComponents<Voice>().Any( v => v.Network.Owner == player );

	BoxkeeperResult Unmute( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var result = Lift( _server.Mutes, "unmute", by, args, "That player isn't muted.", "{0} unmuted {1}.", "Unmuted {0}." );
		if ( result.Ok ) _server.SendMutes();
		return result;
	}

	BoxkeeperResult Jail( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( BadLength( args.Minutes ) ) return BoxkeeperResult.No( "That isn't a valid length." );
		var jail = Punishment( by, args );
		_server.Jails.Add( jail );
		var player = BoxkeeperPlayers.Online( args.SteamId );
		_server.TellJailed( player );
		Record( "jail", by, args, jail.Reason, jail.Until, BoxkeeperSay.It( "{0} jailed {1} {2}. Reason: {3}", by.Name, args.Name, For( args.Minutes ), jail.Reason ) );
		var done = BoxkeeperSay.It( "Jailed {0} {1}.", args.Name, For( args.Minutes ) );
		return BoxkeeperResult.Done( BoxkeeperPlayers.Body( player ).IsValid() ? done
			: BoxkeeperSay.Both( done, "They have no character right now, so it starts when they get one. In gamemodes with their own kind of player it does nothing." ) );
	}

	BoxkeeperResult Unjail( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var result = Lift( _server.Jails, "unjail", by, args, "That player isn't in jail.", "{0} let {1} out of jail.", "Let {0} out of jail." );
		var player = result.Ok ? BoxkeeperPlayers.Online( args.SteamId ) : null;
		if ( player != null ) BoxkeeperNotice.Alert( player, BoxkeeperSay.It( "You are out of jail." ) );
		return result;
	}

	BoxkeeperResult JailPlace( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var map = Networking.MapName;
		BoxkeeperPlace place = null;
		if ( args.Text?.Trim().ToLower() != "off" )
		{
			var player = BoxkeeperPlayers.Online( by.SteamId );
			var body = player == null ? null : BoxkeeperPlayers.Body( player );
			if ( !body.IsValid() ) return BoxkeeperResult.No( "Stand where the jail should be, and type it there. Or use !jailplace off." );
			var spot = body.WorldPosition;
			place = new BoxkeeperPlace { Map = map, X = spot.x, Y = spot.y, Z = spot.z };
		}
		else if ( _server.Settings.JailPlace( map ) == null ) return BoxkeeperResult.No( "This map has no jail." );

		_server.Settings.SetJailPlace( map, place );
		_server.Players.ForgetCells();
		var sentence = place == null ? BoxkeeperSay.It( "{0} took away the jail of the map {1}.", by.Name, map ) : BoxkeeperSay.It( "{0} chose a place for the jail on the map {1}.", by.Name, map );
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "jail.place", Actor = by, Message = sentence } );
		return BoxkeeperResult.Done( place == null ? "Players are now jailed wherever they are." : "Players are now jailed here, on this map." );
	}

	BoxkeeperResult Note( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var text = BoxkeeperText.Clean( args.Text, 300 );
		if ( text == "" ) return BoxkeeperResult.No( "Write something in the note." );
		Record( "note", by, args, text, null, BoxkeeperSay.It( "{0} added a note about {1}: {2}", by.Name, args.Name, text ) );
		return BoxkeeperResult.Done( "Added a note about {0}.", args.Name );
	}

	BoxkeeperResult History( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var records = _server.History.Of( args.SteamId );
		if ( records.Count == 0 ) return BoxkeeperResult.Done( "{0} has no history.", args.Name );
		var lines = records.Take( 5 ).Select( r => Reasoned( BoxkeeperSay.It( "#{0} {1} by {2}, {3} ago", r.Number, BoxkeeperSay.It( BoxkeeperHistory.What( r.Type ) ), r.By?.Name ?? "?", BoxkeeperText.Length( BoxkeeperStore.Now() - r.At ) ), r.Reason ) );
		return BoxkeeperResult.Done( "{0}: {1}", args.Name, string.Join( " | ", lines ) );
	}

	static string Reasoned( string text, string reason ) => string.IsNullOrEmpty( reason ) ? text : text + ": " + reason;

	BoxkeeperResult Alts( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( !_server.Settings.ComputerIds ) return BoxkeeperResult.No( "The setting computerids is off." );
		var others = _server.Visits.Others( args.SteamId );
		if ( others.Count == 0 ) return BoxkeeperResult.Done( "No other accounts are known on {0}'s computer.", args.Name );
		var names = others.Take( 8 ).Select( o => _server.Bans.Find( o.SteamId ) == null ? o.Name : BoxkeeperSay.It( "{0} (banned)", o.Name ) );
		return BoxkeeperResult.Done( "On the same computer as {0}: {1}", args.Name, string.Join( ", ", names ) );
	}

	BoxkeeperResult RemoveRecord( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var record = _server.History.Find( args.Number );
		if ( record == null || (record.Type != "warn" && record.Type != "note") ) return BoxkeeperResult.No( "There is no warning or note with that number." );
		if ( !_server.MayRemove( by, record ) ) return BoxkeeperResult.No( "You can only remove your own warnings and notes." );
		_server.History.Remove( record );

		// More people can read this than may read notes.
		var isNote = record.Type == "note";
		_server.Bridge.Emit( new BoxkeeperEvent
		{
			Type = "record.remove", Actor = by, SteamId = record.SteamId, Name = record.Name, Number = record.Number, Reason = isNote ? null : record.Reason,
			Message = isNote ? BoxkeeperSay.It( "{0} removed a note about {1}.", by.Name, record.Name ) : BoxkeeperSay.It( "{0} removed a warning from {1}: {2}", by.Name, record.Name, record.Reason )
		} );
		return BoxkeeperResult.Done( "Removed it." );
	}

	BoxkeeperResult SetRank( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var rank = _server.Ranks.Find( args.Rank?.ToLower() );
		if ( rank == null ) return BoxkeeperResult.No( "There is no such rank." );
		if ( BadLength( args.Minutes ) ) return BoxkeeperResult.No( "That isn't a valid length." );
		if ( by.Kind != "console" && rank.Immunity >= _server.Ranks.Of( by.SteamId ).Immunity )
			return BoxkeeperResult.No( "You can only give out ranks below your own." );

		// Someone above them made this one weaker for a while. A new rank would end that sooner, or take away what comes back.
		var later = by.Kind == "console" ? null : _server.Ranks.ComesBack( args.SteamId );
		if ( later != null && later.Immunity >= _server.Ranks.Of( by.SteamId ).Immunity )
			return BoxkeeperResult.No( "{0} gets the rank {1} back later, and that isn't below your own.", args.Name, later.Name );

		// Otherwise a friend or a second account could get more than this person has. Everyone may be made a normal player again.
		var had = _server.Ranks.Everything( _server.Ranks.Of( args.SteamId ) );
		var extra = by.Kind == "console" || rank.Id == "player" ? null : _server.Ranks.Everything( rank ).FirstOrDefault( p => !had.Contains( p ) && !_server.Ranks.Has( by.SteamId, p ) );
		if ( extra != null ) return BoxkeeperResult.No( "{0} can do something that you can't: {1}.", rank.Name, extra );

		_server.Ranks.Set( args.SteamId, args.Name, rank.Id, args.Minutes );
		_server.Bridge.Emit( new BoxkeeperEvent
		{
			Type = "rank.set", Actor = by, SteamId = args.SteamId, Name = args.Name, Rank = rank.Id, Until = args.Minutes == 0 ? null : End( args.Minutes ),
			Message = args.Minutes == 0 ? BoxkeeperSay.It( "{0} made {1} {2}.", by.Name, args.Name, rank.Name ) : BoxkeeperSay.It( "{0} made {1} {2} {3}.", by.Name, args.Name, rank.Name, For( args.Minutes ) )
		} );
		var done = args.Minutes == 0 ? BoxkeeperSay.It( "{0} is now {1}.", args.Name, rank.Name ) : BoxkeeperSay.It( "{0} is now {1} {2}.", args.Name, rank.Name, For( args.Minutes ) );

		// A rank that counts on several servers, or that they earned, stays, and the strongest one wins.
		var still = _server.Ranks.Of( args.SteamId );
		if ( still.Immunity <= rank.Immunity ) return BoxkeeperResult.Done( done );
		var why = _server.Ranks.EarnedBy( args.SteamId )?.Id == still.Id ? "They still count as {0}, because they played long enough for that rank. That can only be changed in the panel."
			: "They still count as {0}, because they have that rank on several servers. That can only be changed in the panel.";
		return BoxkeeperResult.Done( BoxkeeperSay.Both( done, BoxkeeperSay.It( why, still.Name ) ) );
	}

	BoxkeeperResult Announce( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var text = BoxkeeperText.Clean( args.Text, 200 );
		if ( text == "" ) return BoxkeeperResult.No( "Write something to say." );

		// Messages that come every few minutes would fill the log. Nobody in the game can ask for that.
		var isQuiet = args.Quiet && by.Kind == "console";
		BoxkeeperNet.Notice( text, !isQuiet );
		if ( !isQuiet ) _server.Bridge.Emit( new BoxkeeperEvent { Type = "announce", Actor = by, Reason = text, Message = BoxkeeperSay.It( "{0} told everyone: {1}", by.Name, text ) } );
		return BoxkeeperResult.Done( "Sent to everyone." );
	}

	/// <summary>For programs that use a key, such as a shop that says what someone bought. It is in the log where private messages are.</summary>
	BoxkeeperResult Tell( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var text = BoxkeeperText.Clean( args.Text, 200 );
		if ( text == "" ) return BoxkeeperResult.No( "Write something to say." );
		BoxkeeperNotice.Alert( BoxkeeperPlayers.Online( args.SteamId ), text );
		if ( _server.Settings.Logs( "chat" ) ) _server.Bridge.Note( "pm", by, args.SteamId, args.Name, BoxkeeperSay.It( "{0} to {1}: {2}", by.Name, args.Name, text ) );
		return BoxkeeperResult.Done( "Sent to {0}.", args.Name );
	}

	BoxkeeperResult Allow( BoxkeeperActor by, BoxkeeperArgs args )
	{
		_server.Settings.Allow( args.SteamId, args.Name );
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "whitelist.add", Actor = by, SteamId = args.SteamId, Name = args.Name, Message = BoxkeeperSay.It( "{0} added {1} to the whitelist.", by.Name, args.Name ) } );
		return BoxkeeperResult.Done( _server.Settings.Whitelist ? "Added {0} to the whitelist." : "Added {0} to the whitelist. It is off at the moment.", args.Name );
	}

	BoxkeeperResult Disallow( BoxkeeperActor by, BoxkeeperArgs args )
	{
		if ( !_server.Settings.Disallow( args.SteamId ) ) return BoxkeeperResult.No( "They aren't on the whitelist." );
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "whitelist.remove", Actor = by, SteamId = args.SteamId, Name = args.Name, Message = BoxkeeperSay.It( "{0} took {1} off the whitelist.", by.Name, args.Name ) } );
		return BoxkeeperResult.Done( "Took {0} off the whitelist.", args.Name );
	}

	BoxkeeperResult Change( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var problem = _server.Settings.Change( args.Name, args.Text );
		if ( problem != null ) return BoxkeeperResult.No( problem );
		BoxkeeperNet.Welcome( _server.Settings.MenuKey );
		var value = BoxkeeperText.Clean( args.Text, BoxkeeperSettings.Longest ) + (args.Text.Length > BoxkeeperSettings.Longest ? "…" : "");
		var name = BoxkeeperText.Clean( args.Name, 60 ).ToLower();
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "settings.set", Actor = by, Message = BoxkeeperSay.It( "{0} set {1} to {2}.", by.Name, name, value ) } );
		return BoxkeeperResult.Done( "Set {0} to {1}.", name, value );
	}

	BoxkeeperResult LoadModules( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var count = _server.Modules.Reload();
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "modules.load", Actor = by, Message = BoxkeeperSay.It( "{0} loaded the modules again.", by.Name ) } );
		return BoxkeeperResult.Done( count == 0 ? BoxkeeperSay.It( "There are no modules." ) : BoxkeeperSay.Count( count, "Loading 1 module.", "Loading {0} modules." ) );
	}

	BoxkeeperResult Report( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var text = BoxkeeperText.Clean( args.Text, 300 );
		if ( by.Kind != "user" ) return BoxkeeperResult.No( "Only players can send reports." );
		if ( text == "" ) return BoxkeeperResult.No( "Say what happened." );
		if ( _lastReport.TryGetValue( by.SteamId, out var last ) && BoxkeeperStore.Now() - last < 30 ) return BoxkeeperResult.No( "You just sent a report. Wait a moment before sending another." );
		if ( _server.Reports.By( by.SteamId ).Count( r => r.State != "closed" ) >= 3 ) return BoxkeeperResult.No( "You already have 3 open reports. Staff will get to them." );

		_lastReport[by.SteamId] = BoxkeeperStore.Now();
		var report = _server.Reports.Open( by, args.SteamId, args.Name, text );
		var sentence = BoxkeeperSay.It( "{0} reported {1}: {2}", by.Name, args.Name, text );
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "report.open", Actor = by, SteamId = args.SteamId, Name = args.Name, Reason = text, Number = report.Number, Message = sentence } );

		var staff = _server.With( "boxkeeper.reports" ).Where( c => _server.MayHandle( c.SteamId.ToString(), args.SteamId ) ).ToList();
		foreach ( var person in staff ) BoxkeeperNotice.Alert( person, BoxkeeperSay.It( "Report #{0}. {1}", report.Number, sentence ) );
		return BoxkeeperResult.Done( staff.Count > 0 ? "Thank you. Staff have been told." : "Thank you. No staff are on right now, but they will see it." );
	}

	/// <summary>An unfinished report, or null. To the person it is about, it looks as if there is none.</summary>
	BoxkeeperReport Unfinished( BoxkeeperActor by, long number )
	{
		var report = _server.Reports.Find( number );
		return report == null || report.State == "closed" || !_server.MayHandle( by.SteamId, report.SteamId ) ? null : report;
	}

	BoxkeeperResult Claim( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var report = Unfinished( by, args.Number );
		if ( report == null ) return BoxkeeperResult.No( "There is no open report with that number." );
		if ( report.State == "claimed" && report.Staff?.SteamId == by.SteamId ) return BoxkeeperResult.No( "You already have that report." );

		_server.Reports.Claim( report, by );
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "report.claim", Actor = by, SteamId = report.SteamId, Name = report.Name, Number = report.Number, Message = BoxkeeperSay.It( "{0} took report #{1}.", by.Name, report.Number ) } );
		TellReporter( report, BoxkeeperSay.It( "{0} is looking into your report about {1}.", by.Name, report.Name ) );
		return BoxkeeperResult.Done( "Report #{0} is yours.", report.Number );
	}

	BoxkeeperResult Close( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var report = Unfinished( by, args.Number );
		if ( report == null ) return BoxkeeperResult.No( "There is no open report with that number." );

		var answer = BoxkeeperText.Clean( args.Text, 300 );
		_server.Reports.Close( report, by, answer );
		_server.Bridge.Emit( new BoxkeeperEvent
		{
			Type = "report.close", Actor = by, SteamId = report.SteamId, Name = report.Name, Number = report.Number, Reason = answer,
			Message = answer == "" ? BoxkeeperSay.It( "{0} closed report #{1}.", by.Name, report.Number ) : BoxkeeperSay.It( "{0} closed report #{1}: {2}", by.Name, report.Number, answer )
		} );
		TellReporter( report, answer == "" ? BoxkeeperSay.It( "Your report about {0} was closed.", report.Name ) : BoxkeeperSay.It( "Your report about {0} was closed. {1} says: {2}", report.Name, by.Name, answer ) );
		return BoxkeeperResult.Done( "Closed report #{0}.", report.Number );
	}

	static void TellReporter( BoxkeeperReport report, string text )
	{
		var reporter = BoxkeeperPlayers.Online( report.From.SteamId );
		if ( reporter != null ) BoxkeeperNotice.Alert( reporter, text );
	}

	BoxkeeperResult StaffSay( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var text = BoxkeeperText.Clean( args.Text, 300 );
		if ( text == "" ) return BoxkeeperResult.No( "Write a message." );

		_server.StaffChat.Add( new BoxkeeperChatLine { From = by.Name, Text = text, At = BoxkeeperStore.Now() } );
		if ( _server.StaffChat.Count > 100 ) _server.StaffChat.RemoveAt( 0 );
		_server.TellStaff( BoxkeeperSay.It( "[Staff] {0}: {1}", by.Name, text ) );
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "staff.chat", Actor = by, Reason = text, Message = BoxkeeperSay.It( "{0} to staff: {1}", by.Name, text ) } );
		return BoxkeeperResult.Done( "" );
	}
}
