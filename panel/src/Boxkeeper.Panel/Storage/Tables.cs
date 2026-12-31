namespace Boxkeeper.Panel.Storage;

public enum ColumnKind { Id, Number, Real, Text }

/// <summary>A column of one of the panel's tables.</summary>
/// <param name="Longest">For text that isn't JSON: the most characters. A database server can't sort any more than that into an index.</param>
/// <param name="IsOptional">Whether it can be null.</param>
public sealed record Column(string Name, ColumnKind Kind, int? Longest = null, bool IsOptional = false);

/// <param name="Columns">In order, such as "server, id".</param>
/// <param name="Only">Which rows are in it. MySQL has no such indexes.</param>
/// <param name="InMySql">The columns it has there instead, or "" if MySQL does without it.</param>
public sealed record TableIndex(string Name, string Columns, string? Only = null, string? InMySql = null, bool IsUnique = false);

/// <param name="Key">What makes a row the only one of its kind.</param>
public sealed record Table(string Name, string Key, Column[] Columns)
{
	public TableIndex[] Indexes { get; init; } = [];

	/// <summary>Whether the database counts the rows. The first column is their number then.</summary>
	public bool HasId => Columns[0].Kind == ColumnKind.Id;

	/// <summary>Whether a column is part of what makes a row the only one of its kind.</summary>
	public bool IsUnique(Column column) => Indexes.Where(i => i.IsUnique).Select(i => i.Columns).Append(Key).Any(c => c.Split(", ").Contains(column.Name));
}

/// <summary>
/// The panel's tables, as they are on a database server, and what there is to copy when the data moves. The ones in a file are the same,
/// see <see cref="SqliteDialect"/>.
/// <para>
/// Only ever add tables, optional columns and indexes here. When a new version of the panel doesn't start, the one before it goes on with the same
/// tables, so it must still be able to use them. What is missing in a database is added at the start.
/// </para>
/// </summary>
public static class Tables
{
	/// <summary>Other programs may use the same database, so there the names of the panel's tables start with this.</summary>
	public const string Prefix = "boxkeeper_";

	/// <summary>
	/// The edition of the tables that this version makes, and the oldest one whose panels can still work with them. Both are written into the database, so that
	/// a panel that is too old says so, where it would otherwise lose or misread something.
	/// <para>
	/// Count <see cref="Edition"/> up when something is added here. Only change <see cref="OldestEdition"/> when there is no other way: nobody can go back to
	/// a version from before that without a copy of the old data.
	/// </para>
	/// </summary>
	public const int Edition = 1, OldestEdition = 1;

	/// <summary>
	/// The longest kind of event, Steam ID and so on that is kept. Nothing that is really one is longer, but a game server can write what it likes, and
	/// a database server refuses what doesn't fit.
	/// </summary>
	public const int LongestType = 100, LongestSteamId = 64, LongestComputer = 100, LongestEnding = 200, LongestName = 200, LongestEpoch = 64;

	/// <summary>Punishments and finished reports. The index for them needs these words exactly.</summary>
	public const string IsWork = "type IN ('ban', 'kick', 'warn', 'gag', 'mute', 'report.close', 'shared.ban', 'shared.gag', 'shared.mute')";

	private static readonly Column Id = new("id", ColumnKind.Id), Server = Word("server"), SteamId = Word("steamId", LongestSteamId), At = Number("at"), Json = new("json", ColumnKind.Text);

	private static Column Word(string name, int longest = 64, bool isOptional = false) => new(name, ColumnKind.Text, longest, isOptional);
	private static Column Number(string name, bool isOptional = false) => new(name, ColumnKind.Number, null, isOptional);

	public static readonly Table[] All =
	[
		new("settings", "\"key\"", [Word("\"key\"", 190), new("value", ColumnKind.Text)]),
		new("servers", "id", [Word("id"), Number("position"), Json]),
		new("activity", "id", [Id, Server, Word("epoch", LongestEpoch, true), Number("seq", true), At, Word("type", LongestType), Json])
		{
			Indexes =
			[
				new("seq", "server, epoch, seq", IsUnique: true),
				new("logs", "server, id", PostgresDialect.Logs, "server, isLog, id"),
				new("rest", "server, id", PostgresDialect.NoLogs, ""),
				new("work", "server, at", IsWork, "server, type, at"),
			],
		},
		new("runs", "server, epoch", [Server, Word("epoch", LongestEpoch), Number("seq"), Number("activity")]),
		new("players", "server, steamId", [Server, SteamId, Word("name", LongestName), Number("firstSeen"), Number("lastSeen"), Number("seconds"), Number("visits"), Number("joinedAt", true)]),
		new("visits", "id",
		[
			Id, Server, SteamId, Word("name", LongestName), Number("joinedAt"), Number("leftAt", true), Word("ending", LongestEnding, true), Word("owner", LongestSteamId, true),
			Word("computer", LongestComputer, true), Word("saved", LongestComputer, true), Word("sharedComputer", LongestComputer, true), Word("sharedSaved", LongestComputer, true),
		])
		{
			Indexes =
			[
				new("player", "server, steamId, id"), new("computer", "server, computer"), new("saved", "server, saved"),
				new("shared_computer", "sharedComputer"), new("shared_saved", "sharedSaved"),
			],
		},
		new("accounts", "steamId", [SteamId, Number("checkedAt"), Json]),
		new("warned", "server, steamId, kind", [Server, SteamId, Word("kind")]),
		new("held", "id", [Id, Server, Word("command"), Word("file", 190), Json]) { Indexes = [new("command", "command", IsUnique: true)] },
		new("remembered", "server, name", [Server, Word("name"), Json]),
		new("shared", "pool, kind, steamId", [Word("pool"), Word("kind"), SteamId, Json]),
		new("shared_seen", "server, kind, steamId", [Server, Word("kind"), SteamId, Number("changed")]),
		new("appeals", "id", [Id, SteamId, At, Word("state"), Json]) { Indexes = [new("player", "steamId, id"), new("state", "state, id")] },
		new("samples", "server, at", [Server, At, Number("players", true), new("cpu", ColumnKind.Real, IsOptional: true), Number("memory", true)]),
	];
}
