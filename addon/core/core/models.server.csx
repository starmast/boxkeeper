/// <summary>
/// Who asked for something. "user" is a player with a rank. "console" is the server owner's recovery sign-in, the server's own console, or Boxkeeper itself,
/// and may do anything.
/// "key" is one of the owner's own programs, which goes through the panel. It has no Steam ID, and may only do what its key says.
/// </summary>
public sealed class BoxkeeperActor
{
	public string Kind { get; set; } = "user";
	public string SteamId { get; set; }
	public string Name { get; set; }

	/// <summary>What a "key" may do. It isn't kept with what it did.</summary>
	[System.Text.Json.Serialization.JsonIgnore]
	public BoxkeeperKey Key { get; set; }

	public static BoxkeeperActor From( Connection player ) =>
		new BoxkeeperActor { Kind = "user", SteamId = player.SteamId.ToString(), Name = player.DisplayName };

	/// <summary>Used when a rule acts on its own, such as a ban after too many warnings.</summary>
	public static BoxkeeperActor Automatic() => new BoxkeeperActor { Kind = "console", Name = "Boxkeeper" };

	/// <summary>Whoever uses the server's own console.</summary>
	public static BoxkeeperActor Server() => new BoxkeeperActor { Kind = "console", Name = "The server" };
}

/// <summary>What one of the owner's own programs may do. The panel sends it along with each of its requests.</summary>
public sealed class BoxkeeperKey
{
	/// <summary>It can act on people whose rank is weaker than this.</summary>
	public int Strength { get; set; }

	/// <summary>The permissions it has.</summary>
	public List<string> May { get; set; } = new();

	/// <summary>The longest ban it can give, in minutes, or 0 for any.</summary>
	public long LongestBan { get; set; }
}

/// <summary>One request, from the panel, the chat or the in-game menu.</summary>
public sealed class BoxkeeperCommand
{
	public string Id { get; set; }
	public long Issued { get; set; }
	public long Expires { get; set; }
	public BoxkeeperActor Actor { get; set; }
	public string Type { get; set; }
	public BoxkeeperArgs Args { get; set; }

	/// <summary>For an actor of the kind "key": what it may do.</summary>
	public BoxkeeperKey Key { get; set; }

	/// <summary>The language of whoever waits for the answer, such as "de", or null for the one of this server.</summary>
	public string Language { get; set; }
}

public sealed class BoxkeeperArgs
{
	public string SteamId { get; set; }
	public string Name { get; set; }
	public string Reason { get; set; }
	public long Minutes { get; set; }
	public string Rank { get; set; }

	/// <summary>A report or history number.</summary>
	public long Number { get; set; }

	public string Text { get; set; }

	/// <summary>For "announce" from the panel's schedule: only a line in the chat, and nothing in the log.</summary>
	public bool Quiet { get; set; }

	/// <summary>The rank to create or change, for "rank.save".</summary>
	public BoxkeeperRank NewRank { get; set; }

	/// <summary>For "shared.punishments": "bans", "gags" or "mutes", and what is different there.</summary>
	public string List { get; set; }

	public List<BoxkeeperSharedChange> Changes { get; set; }

	/// <summary>The ranks and staff that this server shares with others, for "shared.staff".</summary>
	public BoxkeeperRankFile Staff { get; set; }

	/// <summary>For "shared.computers": how to recognise computers on several servers, and which of them belong to banned players.</summary>
	public BoxkeeperNetwork Network { get; set; }

	/// <summary>For "rank.earned": who has a rank because of how long they played.</summary>
	public BoxkeeperEarnedChange Earned { get; set; }
}

/// <summary>Something that changed in a list that several servers share.</summary>
public sealed class BoxkeeperSharedChange
{
	public string SteamId { get; set; }

	/// <summary>
	/// The <see cref="BoxkeeperPunishment.Changed"/> of the entry that the panel saw here, or 0 when there was none. If it is another one by now,
	/// someone was quicker, and nothing happens. The panel looks again then.
	/// </summary>
	public long Over { get; set; }

	/// <summary>The new entry, or null to take the old one away.</summary>
	public BoxkeeperPunishment Entry { get; set; }

	/// <summary>Who lifted it and where, when there is no new entry.</summary>
	public BoxkeeperActor By { get; set; }

	public string From { get; set; }

	/// <summary>What was here before. A field, so that it isn't part of the message.</summary>
	public BoxkeeperPunishment Before;
}

/// <summary>A ban, gag or voice mute.</summary>
public sealed class BoxkeeperPunishment
{
	public string SteamId { get; set; }
	public string Name { get; set; }
	public string Reason { get; set; }
	public BoxkeeperActor By { get; set; }
	public long At { get; set; }

	/// <summary>When it ends. 0 means never.</summary>
	public long Until { get; set; }

	/// <summary>A ban's number, which is the one of its entry in the player's history. 0 for the others.</summary>
	public long Number { get; set; }

	/// <summary>
	/// Goes up with every change, so that the panel can tell which of two is newer. Usually the time of the change, but always higher than anything
	/// this list has seen, because the clocks of servers differ.
	/// </summary>
	public long Changed { get; set; }

	/// <summary>The server it was given or last changed on, or null when that is this one.</summary>
	public string From { get; set; }

	/// <summary>Whether this server may not change it, because it only receives shared punishments.</summary>
	public bool Locked { get; set; }
}

/// <summary>Someone whose punishment was ended by staff, for the panel.</summary>
public sealed class BoxkeeperLifted
{
	public string SteamId { get; set; }

	/// <summary>The same kind of number as <see cref="BoxkeeperPunishment.Changed"/>.</summary>
	public long Changed { get; set; }

	public BoxkeeperActor By { get; set; }
}

public sealed class BoxkeeperPunishmentFile
{
	public long Rev { get; set; }
	public List<BoxkeeperPunishment> Entries { get; set; } = new();

	/// <summary>The last ones that staff ended, oldest first. A shared punishment that is missing without being in here is sent again.</summary>
	public List<BoxkeeperLifted> Lifted { get; set; } = new();

	/// <summary>The highest <see cref="BoxkeeperPunishment.Changed"/> this list has seen.</summary>
	public long Last { get; set; }
}

public sealed class BoxkeeperRank
{
	public string Id { get; set; }
	public string Name { get; set; }

	/// <summary>Staff can only act on people with a lower number than their own.</summary>
	public int Immunity { get; set; }

	public string Inherits { get; set; }
	public List<string> Permissions { get; set; } = new();
}

public sealed class BoxkeeperRankedUser
{
	public string SteamId { get; set; }
	public string Name { get; set; }
	public string Rank { get; set; }

	/// <summary>When the rank ends. 0 means never.</summary>
	public long Until { get; set; }

	/// <summary>The rank they go back to when it ends.</summary>
	public string After { get; set; }
}

public sealed class BoxkeeperRankFile
{
	public long Rev { get; set; }
	public List<BoxkeeperRank> Ranks { get; set; } = new();
	public List<BoxkeeperRankedUser> Users { get; set; } = new();
}

/// <summary>Someone's rank for the time they played.</summary>
public sealed class BoxkeeperEarned
{
	public string SteamId { get; set; }
	public string Rank { get; set; }
}

/// <summary>What is different in the list of earned ranks. Long ones come in several messages.</summary>
public sealed class BoxkeeperEarnedChange
{
	/// <summary>Which edition of the list this makes.</summary>
	public long Rev { get; set; }

	/// <summary>The edition that the changes belong to, or 0 when the whole list follows.</summary>
	public long Base { get; set; }

	/// <summary>Whether this is the last message. Whoever isn't on the whole list by then has lost their rank.</summary>
	public bool IsLast { get; set; }

	public List<BoxkeeperEarned> Add { get; set; }
	public List<BoxkeeperEarned> Remove { get; set; }
}

public sealed class BoxkeeperEarnedFile
{
	public long Rev { get; set; }

	/// <summary>The ID of each player's rank, by their Steam ID.</summary>
	public Dictionary<string, string> People { get; set; } = new();
}

/// <summary>One line of a player's history: a punishment, a warning or a staff note.</summary>
public sealed class BoxkeeperRecord
{
	public long Number { get; set; }
	public string Type { get; set; }
	public string SteamId { get; set; }
	public string Name { get; set; }
	public string Reason { get; set; }
	public BoxkeeperActor By { get; set; }
	public long At { get; set; }
	public long Until { get; set; }
}

public sealed class BoxkeeperHistoryFile
{
	public long Rev { get; set; }
	public long Last { get; set; }
	public List<BoxkeeperRecord> Entries { get; set; } = new();
}

/// <summary>An account that was used on a computer.</summary>
public sealed class BoxkeeperComputer
{
	public string Computer { get; set; }
	public string SteamId { get; set; }
	public string Name { get; set; }
	public long First { get; set; }
	public long Last { get; set; }
}

public sealed class BoxkeeperComputerFile
{
	/// <summary>Random, and different on every server. Players' games are told this.</summary>
	public string Salt { get; set; }

	/// <summary>Random as well, but it never leaves the server. Without it nobody can make up an ID that the server believes.</summary>
	public string Secret { get; set; }

	public List<BoxkeeperComputer> Entries { get; set; } = new();

	/// <summary>What the panel sent so that computers are recognised on several servers, or null. The lists in it are empty here.</summary>
	public BoxkeeperNetwork Network { get; set; }

	/// <summary>Computers of players who are banned on the servers that share their bans.</summary>
	public List<BoxkeeperComputer> Shared { get; set; } = new();
}

/// <summary>What servers that share their bans need to recognise the same computers.</summary>
public sealed class BoxkeeperNetwork
{
	/// <summary>Like <see cref="BoxkeeperComputerFile.Salt"/>, but the same on all of these servers. Null when they stop to do this.</summary>
	public string Salt { get; set; }

	/// <summary>Like <see cref="BoxkeeperComputerFile.Secret"/>. Null on a server that only receives, which can compare IDs but not make any.</summary>
	public string Secret { get; set; }

	/// <summary>Which edition of the list this makes.</summary>
	public long Rev { get; set; }

	/// <summary>The edition that the changes belong to, or 0 to start with an empty list.</summary>
	public long Base { get; set; }

	public List<BoxkeeperComputer> Add { get; set; }
	public List<BoxkeeperComputer> Remove { get; set; }
}

public sealed class BoxkeeperReport
{
	public long Number { get; set; }

	/// <summary>"open", "claimed" or "closed".</summary>
	public string State { get; set; } = "open";

	public BoxkeeperActor From { get; set; }
	public string SteamId { get; set; }
	public string Name { get; set; }
	public string Text { get; set; }
	public long At { get; set; }
	public BoxkeeperActor Staff { get; set; }
	public string Answer { get; set; }
	public long ClosedAt { get; set; }
}

public sealed class BoxkeeperReportFile
{
	public long Rev { get; set; }
	public long Last { get; set; }
	public List<BoxkeeperReport> Entries { get; set; } = new();
}

public sealed class BoxkeeperChatLine
{
	public string From { get; set; }
	public string Text { get; set; }
	public long At { get; set; }
}

/// <summary>What happens when someone reaches a number of warnings.</summary>
public sealed class BoxkeeperWarningRule
{
	public int Warnings { get; set; }

	/// <summary>"gag", "kick" or "ban".</summary>
	public string Action { get; set; }

	public long Minutes { get; set; }
}

public sealed class BoxkeeperAllowed
{
	public string SteamId { get; set; }
	public string Name { get; set; }
}

public sealed class BoxkeeperSettingsFile
{
	public long Rev { get; set; }

	/// <summary>When on, only staff and the people in <see cref="Allowed"/> can join.</summary>
	public bool Whitelist { get; set; }

	public List<BoxkeeperAllowed> Allowed { get; set; } = new();

	/// <summary>Warnings older than this no longer count towards <see cref="WarningRules"/>.</summary>
	public int WarningDays { get; set; } = 30;

	public List<BoxkeeperWarningRule> WarningRules { get; set; } = new();

	/// <summary>Reasons that staff can pick instead of typing them.</summary>
	public List<BoxkeeperReason> Reasons { get; set; } = new();

	/// <summary>Where banned players can ask about their ban. Empty for nowhere.</summary>
	public string Appeal { get; set; } = "";

	/// <summary>Who can start private messages: "everyone", "staff" or nobody ("off").</summary>
	public string PrivateMessages { get; set; } = "everyone";

	/// <summary>What is written down about players: any of "chat", "kills" and "building".</summary>
	public List<string> Logs { get; set; } = new List<string> { "chat", "kills", "building" };

	/// <summary>After how many days that is deleted.</summary>
	public int LogDays { get; set; } = 30;

	/// <summary>One of <see cref="BoxkeeperLanguages.All"/>.</summary>
	public string Language { get; set; } = "en";

	/// <summary>The key that opens Boxkeeper's menu.</summary>
	public string MenuKey { get; set; } = "F8";

	/// <summary>Whether players' games are asked for an ID of their computer.</summary>
	public bool ComputerIds { get; set; } = true;

	/// <summary>What happens when someone may be getting around a ban: "tell" the staff, "kick" them, or "off".</summary>
	public string Evaders { get; set; } = "tell";

	/// <summary>Where players are jailed, for the maps where that isn't wherever they stand.</summary>
	public List<BoxkeeperPlace> JailPlaces { get; set; } = new();

	/// <summary>Limits for ranks: "ban.moderator" is their longest ban in minutes, and modules have their own, such as "props.player".</summary>
	public Dictionary<string, int> Limits { get; set; } = new();

	/// <summary>The settings of modules, such as "welcome.text". They stay when a module is taken out.</summary>
	public Dictionary<string, string> Modules { get; set; } = new();
}

/// <summary>A reason that staff can pick, with the length that goes with it, if any.</summary>
public sealed class BoxkeeperReason
{
	public string Text { get; set; }

	/// <summary>As people type it, such as "1d", or null.</summary>
	public string Length { get; set; }

	/// <summary>The same in minutes, for the panel. 0 is for good.</summary>
	public long? Minutes { get; set; }

	/// <summary>Reads "Prop spam 1d, Rude names".</summary>
	public static List<BoxkeeperReason> Read( string text )
	{
		var reasons = new List<BoxkeeperReason>();
		foreach ( var part in text.Split( ',' ) )
		{
			var whole = part.Trim();
			if ( whole == "" ) continue;
			var space = whole.LastIndexOf( ' ' );
			var last = whole.Substring( space + 1 );
			var hasLength = space > 0 && last != "0" && BoxkeeperText.ParseMinutes( last ) >= 0;
			reasons.Add( new BoxkeeperReason { Text = hasLength ? whole.Substring( 0, space ).Trim() : whole, Length = hasLength ? last.ToLower() : null, Minutes = hasLength ? BoxkeeperText.ParseMinutes( last ) : null } );
		}
		return reasons;
	}
}

/// <summary>Something that happened, for the panel's history and the in-game log.</summary>
public sealed class BoxkeeperEvent
{
	public long Seq { get; set; }
	public long At { get; set; }
	public string Type { get; set; }
	public BoxkeeperActor Actor { get; set; }
	public string SteamId { get; set; }
	public string Name { get; set; }
	public string Reason { get; set; }
	public long? Until { get; set; }
	public string Rank { get; set; }
	public long? Number { get; set; }
	public string Command { get; set; }
	public bool? Ok { get; set; }

	/// <summary>The account that lends the player the game, if any.</summary>
	public string Owner { get; set; }

	/// <summary>
	/// The ID of the player's computer: the one made from its hardware, or else the saved one. It means nothing on other servers.
	/// </summary>
	public string Computer { get; set; }

	/// <summary>The ID that this server gave the computer and that the player's game keeps.</summary>
	public string Saved { get; set; }

	/// <summary>How long a visit lasted.</summary>
	public long? Seconds { get; set; }

	/// <summary>How often it happened in a row, when that is more than once. The message says so too. For answers to commands: how much was done.</summary>
	public long? Count { get; set; }

	/// <summary>A ready-made sentence, so that readers can show event types they have never heard of.</summary>
	public string Message { get; set; }
}

/// <summary>Events that belong together in one file, from one run of the server.</summary>
public sealed class BoxkeeperEventFile
{
	public string Epoch { get; set; }
	public List<BoxkeeperEvent> Events { get; set; } = new();
}

public sealed class BoxkeeperPlace
{
	public string Map { get; set; }
	public float X { get; set; }
	public float Y { get; set; }
	public float Z { get; set; }

	/// <summary>The place itself. A method, so that it isn't saved a second time.</summary>
	public Vector3 Spot() => new Vector3( X, Y, Z );
}

public sealed class BoxkeeperOnlinePlayer
{
	public string SteamId { get; set; }
	public string Name { get; set; }
	public string Rank { get; set; }
	public int Ping { get; set; }
	public long JoinedAt { get; set; }

	/// <summary>Any of "gagged", "muted", "frozen", "god", "unseen" and "possible ban evader".</summary>
	public List<string> Flags { get; set; } = new();

	public int Warnings { get; set; }
}

public sealed class BoxkeeperSnapshot
{
	public string Addon { get; set; }
	public string Epoch { get; set; }
	public long At { get; set; }
	public long Seq { get; set; }
	public string Server { get; set; }

	/// <summary>The gamemode's ident, such as "facepunch.sandbox".</summary>
	public string Game { get; set; }

	public string Map { get; set; }
	public int MaxPlayers { get; set; }

	public long BansRev { get; set; }
	public long GagsRev { get; set; }
	public long MutesRev { get; set; }
	public long JailsRev { get; set; }
	public long RanksRev { get; set; }
	public long HistoryRev { get; set; }
	public long ReportsRev { get; set; }
	public long SettingsRev { get; set; }

	/// <summary>Changes when "about.msg" does.</summary>
	public long AboutRev { get; set; }

	/// <summary>Which edition of the ranks and staff of several servers this one has. 0 when there are none.</summary>
	public long SharedRev { get; set; }

	/// <summary>Which edition of the shared computers this server has, or 0 for none.</summary>
	public long ComputersRev { get; set; }

	/// <summary>Which edition of the ranks for playing this server has, or 0 for none.</summary>
	public long EarnedRev { get; set; }

	/// <summary>Why the addon couldn't start, or null when all is well.</summary>
	public string Problem { get; set; }

	public List<BoxkeeperOnlinePlayer> Players { get; set; } = new();
}

/// <summary>Commands already handled, by ID, with the time each can be forgotten.</summary>
public sealed class BoxkeeperHandledFile
{
	public Dictionary<string, long> Ids { get; set; } = new();
}

/// <summary>How a command went.</summary>
public sealed class BoxkeeperResult
{
	public bool Ok { get; set; }

	/// <summary>What to tell whoever asked.</summary>
	public string Message { get; set; }

	/// <summary>How much was done, for the panel. Null when there is nothing to count.</summary>
	public long? Count { get; set; }

	public static BoxkeeperResult Done( string text ) => new BoxkeeperResult { Ok = true, Message = BoxkeeperSay.It( text ) };
	public static BoxkeeperResult Done( string text, object a ) => new BoxkeeperResult { Ok = true, Message = BoxkeeperSay.It( text, a ) };
	public static BoxkeeperResult Done( string text, object a, object b ) => new BoxkeeperResult { Ok = true, Message = BoxkeeperSay.It( text, a, b ) };
	public static BoxkeeperResult No( string text ) => new BoxkeeperResult { Ok = false, Message = BoxkeeperSay.It( text ) };
	public static BoxkeeperResult No( string text, object a ) => new BoxkeeperResult { Ok = false, Message = BoxkeeperSay.It( text, a ) };
	public static BoxkeeperResult No( string text, object a, object b ) => new BoxkeeperResult { Ok = false, Message = BoxkeeperSay.It( text, a, b ) };
}
