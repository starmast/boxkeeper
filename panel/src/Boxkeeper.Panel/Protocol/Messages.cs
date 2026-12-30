using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Boxkeeper.Panel.Protocol;

public static class ProtocolJson
{
	public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
	{
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	};
}

/// <summary>
/// Who asked for something. "user" is someone with a rank. "console" is the panel's recovery sign-in, which may do anything. "key" is one of the
/// owner's own programs, see <see cref="KeyRights"/>.
/// </summary>
public sealed record Actor(string Kind, string? SteamId, string? Name);

public sealed record CommandArgs(
	string? SteamId = null, string? Name = null, string? Reason = null, long? Minutes = null, string? Rank = null, long? Number = null, string? Text = null,
	Rank? NewRank = null)
{
	/// <summary>For "shared.punishments": "bans", "gags" or "mutes", and what is different there.</summary>
	public string? List { get; init; }

	public List<SharedChange>? Changes { get; init; }

	/// <summary>For "shared.staff": the ranks and staff that this server shares with others.</summary>
	public RankFile? Staff { get; init; }

	/// <summary>For "shared.computers".</summary>
	public ComputerNetwork? Network { get; init; }

	/// <summary>For "rank.earned": who has a rank because of how long they played.</summary>
	public ListStep<EarnedRank>? Earned { get; init; }

	/// <summary>For "announce" from the schedule: only a line in the chat, and nothing in the log.</summary>
	public bool? Quiet { get; init; }
}

/// <summary>Something that changed in a list that several servers share.</summary>
/// <param name="Over">The number of the entry that the panel saw there, or 0 when there was none. The addon does nothing if it is another one by now.</param>
/// <param name="Entry">The new entry, or null to take the old one away.</param>
/// <param name="By">Who lifted it, when there is no new entry.</param>
/// <param name="From">Where that was.</param>
public sealed record SharedChange(string SteamId, long Over, Punishment? Entry, Actor? By = null, string? From = null);

/// <summary>What servers that share their bans need to recognise the same computers.</summary>
/// <param name="Salt">Players' games mix it into the ID of their computer. Null when the server shouldn't do this any more.</param>
/// <param name="Secret">Only a server that knows it can make new saved IDs. Null for one that only receives.</param>
/// <param name="Rev">Which edition of the list this makes.</param>
/// <param name="Base">The edition that the changes belong to, or 0 to start with an empty list.</param>
public sealed record ComputerNetwork(string? Salt = null, string? Secret = null, long Rev = 0, long Base = 0, List<BannedComputer>? Add = null, List<BannedComputer>? Remove = null);

/// <summary>A computer that a banned player used.</summary>
/// <param name="Computer">Its ID, or only something to compare it with for a server that just receives.</param>
public sealed record BannedComputer(string Computer, string SteamId, string? Name = null, long? Last = null);

/// <summary>What a program with a key may do on a server.</summary>
/// <param name="Strength">It can act on people whose rank is weaker than this.</param>
/// <param name="May">The permissions it has.</param>
/// <param name="LongestBan">In minutes, or 0 for any length.</param>
public sealed record KeyRights(int Strength, List<string> May, long LongestBan);

/// <summary>One message about a list. Each builds on the one before. If one gets lost, the server refuses the next, and gets everything again.</summary>
/// <param name="Rev">Which edition of the list this makes.</param>
/// <param name="Base">The edition that the changes belong to, or 0 when the whole list follows.</param>
public sealed record ListStep<T>(long Rev, long Base, bool IsLast, List<T> Add, List<T> Remove);

/// <summary>Someone's rank for the time they played.</summary>
public sealed record EarnedRank(string SteamId, string Rank);

public sealed record Command(string Id, long Issued, long Expires, Actor Actor, string Type, CommandArgs Args)
{
	/// <summary>What the asker may do, when that is a program with a key. The addon checks it.</summary>
	public KeyRights? Key { get; init; }

	/// <summary>What the person asking reads, such as "de". The answer comes in it if the addon knows it.</summary>
	public string? Language { get; init; }
}

/// <summary>A ban, gag, voice mute or time in jail. Until is 0 when it never ends.</summary>
/// <param name="Number">A ban's number in the player's history. 0 for the others, and for bans from before there were numbers.</param>
public sealed record Punishment(string SteamId, string Name, string Reason, Actor? By, long At, long Until, long Number = 0)
{
	/// <summary>Goes up with every change. Usually the time of the change. 0 from an addon that can't share punishments.</summary>
	public long Changed { get; init; }

	/// <summary>The server it was given or last changed on, or null when that is this one.</summary>
	public string? From { get; init; }

	/// <summary>Whether this server may not change it, because it only receives shared punishments.</summary>
	public bool Locked { get; init; }
}

/// <summary>Someone whose punishment was ended by staff.</summary>
/// <param name="Changed">The same kind of number as in <see cref="Punishment"/>.</param>
public sealed record Lifted(string SteamId, long Changed, Actor? By);

/// <summary>Any saved list the addon keeps.</summary>
public interface IStateFile
{
	/// <summary>Changes whenever the list does.</summary>
	long Rev { get; }
}

public sealed record PunishmentFile(long Rev, List<Punishment> Entries) : IStateFile
{
	/// <summary>The last ones that staff ended. A shared punishment that is missing without being in here is sent again.</summary>
	public List<Lifted>? Lifted { get; init; }

	/// <summary>The highest number that this list has seen.</summary>
	public long Last { get; init; }
}

public sealed record Rank(string Id, string Name, int Immunity, string? Inherits, List<string> Permissions);

public sealed record RankedUser(string SteamId, string Name, string Rank, long Until = 0, string? After = null);

public sealed record RankFile(long Rev, List<Rank> Ranks, List<RankedUser> Users) : IStateFile;

/// <summary>One line of a player's history: a punishment, a warning or a staff note.</summary>
public sealed record HistoryRecord(long Number, string Type, string SteamId, string Name, string? Reason, Actor? By, long At, long Until);

public sealed record HistoryFile(long Rev, List<HistoryRecord> Entries) : IStateFile;

public sealed record Report(
	long Number, string State, Actor From, string SteamId, string Name, string Text, long At, Actor? Staff, string? Answer, long ClosedAt);

public sealed record ReportFile(long Rev, List<Report> Entries) : IStateFile;

public sealed record AllowedPlayer(string SteamId, string Name);

public sealed record WarningRule(int Warnings, string Action, long Minutes);

/// <summary>A reason that staff can pick, with the minutes that go with it, if any. 0 is for good.</summary>
public sealed record PresetReason(string Text, long? Minutes);

public sealed record SettingsFile(
	long Rev, bool Whitelist, List<AllowedPlayer> Allowed, int WarningDays, List<WarningRule> WarningRules, string MenuKey, Dictionary<string, int> Limits) : IStateFile
{
	public List<PresetReason>? Reasons { get; init; }

	/// <summary>After how many days chat, kills and building are deleted.</summary>
	public int LogDays { get; init; } = 30;
}

public sealed record OnlinePlayer(string SteamId, string Name, string Rank, int Ping, long JoinedAt)
{
	/// <summary>Any of "gagged", "muted", "jailed", "frozen", "god" and "possible ban evader".</summary>
	public List<string> Flags { get; init; } = [];

	public int Warnings { get; init; }
}

public sealed record Snapshot(string Addon, string Epoch, long At, long Seq, string? Server, string? Map, int MaxPlayers, List<OnlinePlayer> Players)
{
	/// <summary>The gamemode's ident, such as "facepunch.sandbox".</summary>
	public string? Game { get; init; }

	/// <summary>Why the addon couldn't start, or null when all is well. Little else in the snapshot means something then.</summary>
	public string? Problem { get; init; }

	public long BansRev { get; init; }
	public long GagsRev { get; init; }
	public long MutesRev { get; init; }
	public long JailsRev { get; init; }
	public long RanksRev { get; init; }
	public long HistoryRev { get; init; }
	public long ReportsRev { get; init; }
	public long SettingsRev { get; init; }
	public long AboutRev { get; init; }

	/// <summary>Which edition of the shared ranks and staff the server has, or 0 for none. Null from an addon that can't share anything.</summary>
	public long? SharedRev { get; init; }

	/// <summary>Which edition of the banned players' computers the server has, or 0 for none. Null from an addon that doesn't know about them.</summary>
	public long? ComputersRev { get; init; }

	/// <summary>Which edition of the ranks for playing the server has, or 0 for none. Null from an addon that doesn't know about them.</summary>
	public long? EarnedRev { get; init; }
}

public sealed record AddonEvent(
	long Seq, long At, string Type, Actor? Actor, string? SteamId, string? Name, string? Reason, long? Until, string? Rank,
	string? Command, bool? Ok, string? Message, long? Number = null)
{
	/// <summary>The account that lends the player the game, if any.</summary>
	public string? Owner { get; init; }

	/// <summary>The ID of the player's computer: the one made from its hardware, or else the saved one. It means nothing on other servers.</summary>
	public string? Computer { get; init; }

	/// <summary>The ID that the server gave the computer and that the player's game keeps.</summary>
	public string? Saved { get; init; }

	/// <summary>How long a visit lasted.</summary>
	public long? Seconds { get; init; }

	/// <summary>How much was done, in the answer to a command that changes several things.</summary>
	public long? Count { get; init; }
}

/// <summary>Up to 100 events from one run of the server.</summary>
/// <param name="Epoch">Stands for that run. Sorting by it gives the order in which the server ran.</param>
public sealed partial record EventFile(string Epoch, List<AddonEvent> Events)
{
	public const int Size = 100;

	[GeneratedRegex(@"^([0-9a-z]{1,64})-(\d{6,9})\.msg\z")]
	private static partial Regex Pattern { get; }

	/// <summary>The name of the file that an event is in.</summary>
	public static string NameOf(string epoch, long seq) => $"{epoch}-{(seq - 1) / Size:D6}.msg";

	/// <summary>Which run a file is from, and the number of the last event that fits in it. Null for a file that isn't one of these.</summary>
	public static (string Epoch, long Last)? Parse(string name) =>
		Pattern.Match(name) is { Success: true } match ? (match.Groups[1].Value, (long.Parse(match.Groups[2].Value) + 1) * Size) : null;
}

/// <summary>What the addon can do in this gamemode, so that the panel doesn't need to know any gamemode.</summary>
public sealed record About(List<AboutCommand> Commands, List<AboutSetting> Settings, List<AboutRight> Permissions)
{
	public List<AboutModule>? Modules { get; init; }

	/// <summary>Whether the addon understands requests from a program with a key. Null from one that doesn't know them.</summary>
	public bool? Keys { get; init; }
}

/// <param name="State">"on", "failed" when it couldn't start, or "stopped" when it made too many mistakes.</param>
/// <param name="Problem">What went wrong last, if anything.</param>
public sealed record AboutModule(string Id, string? Name, string? Version, string? Author, string State, string? Problem);

/// <param name="Permission">Null when anyone may use it.</param>
/// <param name="Takes">What it needs, such as "player length reason".</param>
/// <param name="Title">Its button on a player's page, or null.</param>
/// <param name="Online">Whether the player has to be on the server.</param>
/// <param name="Hint">Something to know while filling in its form, or null.</param>
public sealed record AboutCommand(string Type, string? Permission, string Takes, string? Title, string? Help, bool Online, string? Hint = null);

/// <param name="Choices">Every value it can have, or null when it can be more than a few.</param>
public sealed record AboutSetting(string Name, string Value, string? Help, List<string>? Choices = null)
{
	/// <summary>What people read instead of the name, or null.</summary>
	public string? Title { get; init; }

	/// <summary>The heading it goes under, such as "Sandbox: Limits", or null.</summary>
	public string? Group { get; init; }

	/// <summary>The most characters it can hold, or null for the usual 500.</summary>
	public int? Longest { get; init; }
}

/// <param name="Help">What it allows, one sentence on each line.</param>
/// <param name="Pages">The titles of the pages in the game's menu that it opens.</param>
public sealed record AboutRight(string Name, string? Help, List<string>? Pages = null);
