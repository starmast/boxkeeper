/// <summary>
/// Starts Boxkeeper on the server and connects it to the engine's events. It only uses what every gamemode has. Anything that
/// belongs to one gamemode lives in addon/games.
/// </summary>
public sealed class BoxkeeperHost : GameObjectSystem, Component.INetworkListener, IChatEvent, Component.IDamageable.IEvents
{
	public const string Version = "0.9.0";

	BoxkeeperServer _server;
	BoxkeeperChat _chat;

	double _nextPoll;
	double _nextUrgent;
	double _nextSnapshot;
	double _nextTidy;
	string _lastError;
	bool _isNoted;
	readonly Dictionary<string, long> _refused = new();

	// Keep this to Listen only. An error thrown here stops the whole game from starting.
	public BoxkeeperHost( Scene scene ) : base( scene )
	{
		Listen( GameObjectSystem.Stage.StartUpdate, 0, Tick, "Boxkeeper" );
	}

	bool Ready => _chat != null;

	void Tick()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		var isTime = RealTime.NowDouble >= _nextPoll;
		if ( !isTime && !IsUrgent() ) return;
		if ( isTime ) _nextPoll = RealTime.NowDouble + 0.25;
		if ( Networking.IsActive && !Networking.IsHost ) return;
		_nextUrgent = RealTime.NowDouble + 0.05;
		Work();
		if ( Ready && isTime ) Attempt( "running the modules", _server.Modules.Tick ); // Last, because one that never comes back ends the tick.
	}

	/// <summary>Whether the panel has just asked for something, or would hear at once about what has just happened. Without a live connection, never.</summary>
	bool IsUrgent() =>
		BoxkeeperLive.TakeWake() || (Ready && _server.Bridge.IsWaiting && RealTime.NowDouble >= _nextUrgent && BoxkeeperLive.State() == "open");

	void Work()
	{
		if ( !Ready && !Attempt( "starting", Start ) )
		{
			// Less often, because each try reads the saved lists again.
			_nextPoll = RealTime.NowDouble + 2;
			Attempt( "telling the panel why", WriteProblem );
			Attempt( "writing the debug file", () => BoxkeeperDebug.SaveIfNeeded( null ) );
			return;
		}

		Attempt( "reading the inbox", ReadInbox );
		Attempt( "holding frozen players", _server.Players.HoldFrozen );
		Attempt( "ending jail times", LetOut );
		Attempt( "holding jailed players", _server.HoldJailed );
		Attempt( "looking after spectators", _server.Players.EndWatching );
		Attempt( "looking after vanished staff", _server.Players.EndVanishing );
		if ( RealTime.NowDouble >= _nextTidy )
		{
			_nextTidy = RealTime.NowDouble + 15;
			Attempt( "tidying up", Tidy );
		}

		// Save before telling the panel, so it never hears about a ban that isn't stored yet.
		Attempt( "saving the lists", _server.Save );
		Attempt( "deleting old logs", CleanUp );
		var before = _server.Bridge.Seq;
		var news = _server.Bridge.News;
		Attempt( "writing events", _server.Bridge.Flush );
		Attempt( "writing the debug file", () => BoxkeeperDebug.SaveIfNeeded( _server ) );

		if ( RealTime.NowDouble < _nextSnapshot && _server.Bridge.Seq == before ) return;
		_nextSnapshot = RealTime.NowDouble + 2;
		Attempt( "describing the server", _server.SaveAbout );
		if ( !Attempt( "writing the snapshot", WriteSnapshot ) || _server.Bridge.News == news ) return;

		// A panel that follows the console through a host reads the files when it sees this. Hosts write each look at a file in their own log, so
		// chat and the like don't count as news. It carries no data, so a player who manages to print the same line only causes a look.
		Log.Info( "[Boxkeeper] news " + _server.Bridge.Seq );
	}

	/// <summary>Runs one step. An error is logged once instead of four times a second, and never stops the other steps.</summary>
	/// <param name="what">What the step is for. A script can't find out where in it an error happened.</param>
	bool Attempt( string what, Action step )
	{
		try
		{
			step();
			return true;
		}
		catch ( Exception e )
		{
			BoxkeeperDebug.Error( e.Message + " (while " + what + ")" );
			_lastError = e.Message;
			return false;
		}
	}

	void Start()
	{
		BoxkeeperStore.CreateFolders();
		if ( !_isNoted ) BoxkeeperDebug.Start(); // Only once, because this is tried again and again when something is wrong.
		_isNoted = true;
		BoxkeeperStore.RefuseNewer();
		_server = new BoxkeeperServer();
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "addon.start", Message = BoxkeeperSay.It( "The server started with Boxkeeper {0}.", Version ) } );
		foreach ( var what in BoxkeeperStore.Lost ) _server.Bridge.Emit( new BoxkeeperEvent { Type = "addon.damaged", Message = what } );
		BoxkeeperStore.Lost.Clear();
		BoxkeeperLink.Set( _server );
		_chat = new BoxkeeperChat( _server );
		_server.Modules.Reload();
		Log.Info( "[Boxkeeper] " + Version + " is running in " + Game.Ident + "." );
	}

	void CleanUp() => _server.Bridge.DeleteOldLogs( _server.Settings.LogDays );

	void ReadInbox() => _server.Bridge.ReadInbox( _server.Commands.Run );

	/// <summary>Not in <see cref="Tidy"/>, because someone who waits for the end of their time should hear it right away.</summary>
	void LetOut()
	{
		foreach ( var jail in _server.Jails.TakeEnded() )
		{
			Ended( "jail.expired", jail.SteamId, jail.Name, "{0} is out of jail." );
			var player = BoxkeeperPlayers.Online( jail.SteamId );
			if ( player != null ) BoxkeeperNotice.Alert( player, "You are out of jail." );
		}
	}

	void Tidy()
	{
		foreach ( var ban in _server.Bans.TakeEnded() ) Ended( "ban.expired", "shared.bans", ban, "{0}'s ban ended." );
		foreach ( var gag in _server.Gags.TakeEnded() ) Ended( "gag.expired", "shared.gags", gag, "{0} can use chat again." );
		foreach ( var user in _server.Ranks.TakeEnded() ) Ended( "rank.expired", user.SteamId, user.Name, "{0}'s temporary rank ended." );
		var mutes = _server.Mutes.TakeEnded();
		foreach ( var mute in mutes ) Ended( "mute.expired", "shared.mutes", mute, "{0} can be heard again." );

		// Every time, because a game that was loading a map may have missed the last one.
		_server.SendMutes();
		_server.Players.SendHidden();
		_server.Visits.CheckAll();
		_server.Bridge.ForgetOld();
	}

	/// <param name="shared">The type for one from another server. That server says it too, and Discord should only hear it once.</param>
	void Ended( string type, string shared, BoxkeeperPunishment entry, string what ) => Ended( entry.From == null ? type : shared, entry.SteamId, entry.Name, what );

	void Ended( string type, string steamId, string name, string what ) =>
		_server.Bridge.Emit( new BoxkeeperEvent { Type = type, SteamId = steamId, Name = name, Message = BoxkeeperSay.It( what, name ) } );

	void WriteSnapshot()
	{
		var s = _server;
		var snapshot = new BoxkeeperSnapshot
		{
			Addon = Version,
			Epoch = s.Bridge.Epoch,
			At = BoxkeeperStore.Now(),
			Seq = s.Bridge.Seq,
			Server = Networking.ServerName,
			Game = Game.Ident,
			Map = Networking.MapName,
			MaxPlayers = Networking.MaxPlayers,
			BansRev = s.Bans.Rev,
			GagsRev = s.Gags.Rev,
			MutesRev = s.Mutes.Rev,
			JailsRev = s.Jails.Rev,
			RanksRev = s.Ranks.Rev,
			SharedRev = s.Ranks.SharedRev,
			ComputersRev = s.Visits.NetworkRev,
			EarnedRev = s.Ranks.EarnedRev,
			HistoryRev = s.History.Rev,
			ReportsRev = s.Reports.Rev,
			SettingsRev = s.Settings.Rev,
			AboutRev = s.AboutRev
		};
		foreach ( var player in Connection.All ) snapshot.Players.Add( Describe( player ) );
		BoxkeeperStore.Write( "snapshot.msg", JsonSerializer.Serialize( snapshot, BoxkeeperStore.Options ) );
	}

	/// <summary>Tells the panel why the addon isn't working, where it would otherwise see nothing at all.</summary>
	void WriteProblem() => BoxkeeperStore.Write( "snapshot.msg",
		JsonSerializer.Serialize( new BoxkeeperSnapshot { Addon = Version, At = BoxkeeperStore.Now(), Problem = BoxkeeperSay.It( "Boxkeeper couldn't start. {0}", _lastError ) }, BoxkeeperStore.Options ) );

	BoxkeeperOnlinePlayer Describe( Connection player )
	{
		var id = player.SteamId.ToString();

		// Someone who was here before the addon started is only noticed now. Someone who is still loading, or being refused, hasn't joined.
		var visit = _server.Visits.Of( id ) ?? (player.IsActive ? _server.Visits.Begin( player ) : null);
		return new BoxkeeperOnlinePlayer
		{
			SteamId = id,
			Name = player.DisplayName,
			Rank = _server.Ranks.Of( id ).Id,
			Ping = (int)player.Ping,
			JoinedAt = visit?.JoinedAt ?? BoxkeeperStore.Now(),
			Flags = _server.Flags( id ),
			Warnings = _server.History.Warnings( id, _server.Settings.WarningDays )
		};
	}

	/// <summary>The earliest point the engine tells every gamemode about someone, before they have loaded anything.</summary>
	void Component.INetworkListener.OnConnected( Connection player )
	{
		BoxkeeperPlayers.LookAgain();
		if ( !Networking.IsHost || (!Ready && !Attempt( "starting", Start )) ) return;
		Attempt( "looking at who joins", () => LookAt( player ) );
	}

	void LookAt( Connection player )
	{
		var id = player.SteamId.ToString();
		var ban = _server.Bans.Find( id );
		if ( ban != null )
		{
			player.Kick( BoxkeeperPunishments.BanNotice( ban, _server.Settings.Appeal ) );
			Refused( "ban.refused", id, BoxkeeperSay.It( "{0} tried to join but is banned.", _server.KnownName( id ) ) );
			return;
		}

		var lender = BoxkeeperVisits.LenderOf( player );
		var behind = _server.Settings.Evaders == "kick" ? _server.Visits.BanBehind( id, lender ) : null;
		if ( behind != null )
		{
			player.Kick( BoxkeeperSay.It( BoxkeeperVisits.Refusal ) );
			Refused( "evader.refused", id, BoxkeeperSay.Both( BoxkeeperVisits.Suspicion( _server.KnownName( id ), behind, lender ), BoxkeeperSay.It( "They were refused." ) ) );
			return;
		}

		if ( _server.Settings.Whitelist && !_server.Settings.IsAllowed( id ) && !_server.Ranks.Has( id, "boxkeeper.staff" ) && !player.HasPermission( "admin" ) )
		{
			player.Kick( BoxkeeperSay.It( "This server has a whitelist and you aren't on it." ) );
			Refused( "whitelist.refused", id, BoxkeeperSay.It( "{0} tried to join but isn't on the whitelist.", _server.KnownName( id ) ) );
			return;
		}

		var why = BoxkeeperSay.It( _server.Modules.WhyNotJoin( player ) );
		if ( string.IsNullOrEmpty( why ) ) return;
		player.Kick( BoxkeeperPunishments.Fit( "", why ) );
		Refused( "join.refused", id, BoxkeeperSay.It( "{0} tried to join but was told: {1}", _server.KnownName( id ), why ) );
	}

	/// <summary>Someone who keeps retrying should not fill the history.</summary>
	void Refused( string type, string id, string message )
	{
		if ( _refused.TryGetValue( id, out var last ) && BoxkeeperStore.Now() - last < 60 ) return;
		_refused[id] = BoxkeeperStore.Now();

		// The game doesn't know their name yet at this point, so use the last one we saw.
		_server.Bridge.Emit( new BoxkeeperEvent { Type = type, SteamId = id, Name = _server.KnownName( id ), Message = message } );
	}

	void Component.INetworkListener.OnActive( Connection player )
	{
		BoxkeeperPlayers.LookAgain();
		if ( !Networking.IsHost || !Ready ) return;
		Attempt( "noting who joined", () => _server.Visits.Joined( player ) );
		Attempt( "telling the modules who joined", () => _server.Modules.Joined( player ) );
	}

	void Component.INetworkListener.OnDisconnected( Connection player )
	{
		BoxkeeperPlayers.LookAgain();
		if ( Networking.IsHost && Ready ) Attempt( "noting who left", () => Left( player ) );
	}

	void Left( Connection player )
	{
		var id = player.SteamId.ToString();
		_server.Players.Left( id );
		BoxkeeperMenuServer.Forget( player );
		var wasHere = _server.Visits.Of( id )?.Connection == player.Id;
		_server.Visits.Left( player );
		if ( wasHere ) _server.Modules.Left( id, player.DisplayName );
	}

	void IChatEvent.OnChatMessage( ChatMessageEvent e )
	{
		// Notices such as "Sam joined" have no sender but contain a name the player chose, so they are never commands.
		if ( Ready && Networking.IsHost && e.Sender != null ) Attempt( "reading a chat message", () => Heard( e ) );
	}

	void Heard( ChatMessageEvent e )
	{
		if ( e.Message.StartsWith( "!" ) )
		{
			// On a server without a screen, this sender is whoever types "say" in its console. Otherwise the host is a player with a rank.
			var isServer = Networking.IsDedicatedServer && e.Sender.IsHost;
			var result = isServer ? _chat.RunAsServer( e.Message ) : _chat.Run( BoxkeeperActor.From( e.Sender ), e.Message );
			if ( result != null )
			{
				e.Suppress = true;
				if ( result.Message != "" ) BoxkeeperNotice.Tell( e.Sender, BoxkeeperSay.It( "[Boxkeeper] {0}", result.Message ) );
				return;
			}
		}

		var id = e.Sender.SteamId.ToString();
		var why = _server.WhyNotWrite( id, e.Message );
		if ( _server.Settings.Logs( "chat" ) ) _server.Bridge.Note( "chat", null, id, e.Sender.DisplayName, BoxkeeperSay.It( why == null ? "{0}: {1}" : "{0} (not shown): {1}", e.Sender.DisplayName, e.Message ) );
		if ( why == null )
		{
			_server.Modules.Said( e.Sender, e.Message );
			return;
		}
		e.Suppress = true;
		BoxkeeperNotice.Tell( e.Sender, BoxkeeperSay.It( "[Boxkeeper] {0}", why ) );
	}

	void Component.IDamageable.IEvents.OnDamaging( Component.IDamageable.DamageEvent e )
	{
		if ( Ready && _server.Players.Stops( e.Victim, e.DamageInfo?.Attacker ) ) e.Cancelled = true;
	}

	void Component.IDamageable.IEvents.OnDied( Component.IDamageable.DeathEvent e )
	{
		if ( Ready && Networking.IsHost && _server.Settings.Logs( "kills" ) ) Attempt( "noting who died", () => Died( e ) );
	}

	void Died( Component.IDamageable.DeathEvent e )
	{
		var victim = BoxkeeperPlayers.PlayerOf( e.Victim );
		var killer = BoxkeeperPlayers.PlayerOf( e.DamageInfo?.Attacker );
		if ( victim == null || killer == null || victim == killer ) return;
		var weapon = e.DamageInfo.Weapon;
		var with = weapon.IsValid() && weapon != e.DamageInfo.Attacker ? weapon.Name : null;
		_server.Bridge.Note( "kill", BoxkeeperActor.From( killer ), victim.SteamId.ToString(), victim.DisplayName,
			BoxkeeperSay.It( with == null ? "{0} killed {1}" : "{0} killed {1} with {2}", killer.DisplayName, victim.DisplayName, with ) );
	}
}
