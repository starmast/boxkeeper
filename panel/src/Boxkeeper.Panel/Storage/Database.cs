using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Storage;

/// <summary>One line of history, from the addon or from the panel itself.</summary>
public sealed record Activity(
	long Id, long At, string Type, Actor? Actor, string? SteamId, string? Name, string? Reason, long? Until, string? Rank, string? Message)
{
	/// <summary>Whether the message names the account that lent them the game.</summary>
	[JsonIgnore]
	public bool NamesLender { get; init; }
}

/// <param name="Types">A * at the end stands for anything.</param>
/// <param name="NoReportsAbout">Leaves out reports about this player, and what was done with them.</param>
/// <param name="Logs">Look through chat, kills and building, which aren't in the rest of the history.</param>
public sealed record ActivityFilter(
	string Server, IReadOnlyList<string>? Types = null, string? Search = null, long Before = long.MaxValue, int Count = 50, string? NoReportsAbout = null, bool Logs = false);

/// <summary>Someone who has played on a server.</summary>
public sealed record KnownPlayer(string SteamId, string Name, long FirstSeen, long LastSeen, long Seconds, long Visits);

/// <summary>One time that someone was on a server, or tried to be.</summary>
/// <param name="LeftAt">Null while they are still there.</param>
/// <param name="Ending">
/// "kicked", "banned", "stopped" when the server did, or the event that says why they were refused. Null when they left by themselves or lost the connection.
/// </param>
/// <param name="Owner">The account that lent them the game, if any.</param>
/// <param name="Computer">The ID of their computer on this server, if their game gave one.</param>
public sealed record Visit(long Id, string Name, long JoinedAt, long? LeftAt, string? Ending, string? Owner, string? Computer);

/// <summary>Another account that was used on the same computer.</summary>
public sealed record OtherAccount(string SteamId, string Name, long LastSeen);

/// <summary>A command that waits in the panel until the server can be reached, and the name its file will get.</summary>
public sealed record HeldCommand(string File, Command Command)
{
	/// <summary>When it was asked for. The name starts with that.</summary>
	public long At => long.Parse(File.AsSpan(0, 13)) / 1000;
}

/// <summary>
/// The panel's own data: settings, servers and history. Bans and ranks belong to the addon. What is kept of them here is only for when the panel
/// starts while it can't reach the server.
/// </summary>
public sealed class Database
{
	/// <summary>Stands in for a server's ID for things that belong to the panel as a whole.</summary>
	public const string PanelItself = "";

	private const int KeepDays = 400;
	private readonly string _connection;

	public Database(string file)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(file)!);
		_connection = ConnectionTo(file);
		using var db = Open();
		Execute(db, """
			PRAGMA journal_mode = WAL;
			CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
			CREATE TABLE IF NOT EXISTS servers (id TEXT PRIMARY KEY, position INTEGER NOT NULL, json TEXT NOT NULL);
			CREATE TABLE IF NOT EXISTS activity (
				id INTEGER PRIMARY KEY AUTOINCREMENT,
				server TEXT NOT NULL,
				epoch TEXT, seq INTEGER,
				at INTEGER NOT NULL,
				type TEXT NOT NULL,
				json TEXT NOT NULL,
				UNIQUE (server, epoch, seq));
			DROP INDEX IF EXISTS activity_server;
			CREATE INDEX IF NOT EXISTS activity_logs ON activity (server, id) WHERE type GLOB 'log.*';
			CREATE INDEX IF NOT EXISTS activity_rest ON activity (server, id) WHERE type NOT GLOB 'log.*';
			CREATE INDEX IF NOT EXISTS activity_work ON activity (server, at) WHERE type IN ('ban', 'kick', 'warn', 'gag', 'mute', 'report.close', 'shared.ban', 'shared.gag', 'shared.mute');
			CREATE TABLE IF NOT EXISTS runs (
				server TEXT NOT NULL,
				epoch TEXT NOT NULL,
				seq INTEGER NOT NULL,
				activity INTEGER NOT NULL,
				PRIMARY KEY (server, epoch));
			CREATE TABLE IF NOT EXISTS players (
				server TEXT NOT NULL,
				steamId TEXT NOT NULL,
				name TEXT NOT NULL,
				firstSeen INTEGER NOT NULL,
				lastSeen INTEGER NOT NULL,
				seconds INTEGER NOT NULL DEFAULT 0,
				visits INTEGER NOT NULL DEFAULT 1,
				joinedAt INTEGER,
				PRIMARY KEY (server, steamId));
			CREATE TABLE IF NOT EXISTS visits (
				id INTEGER PRIMARY KEY AUTOINCREMENT,
				server TEXT NOT NULL,
				steamId TEXT NOT NULL,
				name TEXT NOT NULL,
				joinedAt INTEGER NOT NULL,
				leftAt INTEGER,
				ending TEXT, owner TEXT, computer TEXT, saved TEXT, sharedComputer TEXT, sharedSaved TEXT);
			CREATE INDEX IF NOT EXISTS visits_player ON visits (server, steamId, id);
			CREATE INDEX IF NOT EXISTS visits_computer ON visits (server, computer);
			CREATE INDEX IF NOT EXISTS visits_saved ON visits (server, saved);
			CREATE TABLE IF NOT EXISTS accounts (steamId TEXT PRIMARY KEY, checkedAt INTEGER NOT NULL, json TEXT NOT NULL);
			CREATE TABLE IF NOT EXISTS warned (server TEXT NOT NULL, steamId TEXT NOT NULL, kind TEXT NOT NULL, PRIMARY KEY (server, steamId, kind));
			CREATE TABLE IF NOT EXISTS held (
				id INTEGER PRIMARY KEY AUTOINCREMENT,
				server TEXT NOT NULL,
				command TEXT NOT NULL UNIQUE,
				file TEXT NOT NULL,
				json TEXT NOT NULL);
			CREATE TABLE IF NOT EXISTS remembered (server TEXT NOT NULL, name TEXT NOT NULL, json TEXT NOT NULL, PRIMARY KEY (server, name));
			CREATE TABLE IF NOT EXISTS shared (pool TEXT NOT NULL, kind TEXT NOT NULL, steamId TEXT NOT NULL, json TEXT NOT NULL, PRIMARY KEY (pool, kind, steamId));
			CREATE TABLE IF NOT EXISTS shared_seen (server TEXT NOT NULL, kind TEXT NOT NULL, steamId TEXT NOT NULL, changed INTEGER NOT NULL, PRIMARY KEY (server, kind, steamId));
			CREATE TABLE IF NOT EXISTS appeals (id INTEGER PRIMARY KEY AUTOINCREMENT, steamId TEXT NOT NULL, at INTEGER NOT NULL, state TEXT NOT NULL, json TEXT NOT NULL);
			CREATE INDEX IF NOT EXISTS appeals_player ON appeals (steamId, id);
			CREATE INDEX IF NOT EXISTS appeals_state ON appeals (state, id);
			CREATE TABLE IF NOT EXISTS samples (server TEXT NOT NULL, at INTEGER NOT NULL, players INTEGER, cpu REAL, memory INTEGER, PRIMARY KEY (server, at)) WITHOUT ROWID;
			""");

		foreach (var column in new[] { "sharedComputer", "sharedSaved" })
		{
			using var has = Command(db, "SELECT COUNT(*) FROM pragma_table_info('visits') WHERE name = $name", ("$name", column));
			if ((long)has.ExecuteScalar()! == 0) Execute(db, $"ALTER TABLE visits ADD COLUMN {column} TEXT");
			Execute(db, $"CREATE INDEX IF NOT EXISTS visits_{column} ON visits ({column})");
		}

		// How far each run of a server was read. Older versions worked that out from the history, but not everything stays in there.
		Execute(db, """
			INSERT INTO runs SELECT server, epoch, MAX(seq), MAX(id) FROM activity WHERE epoch IS NOT NULL GROUP BY server, epoch
			ON CONFLICT DO UPDATE SET seq = MAX(seq, excluded.seq), activity = MAX(activity, excluded.activity)
			""");
		Execute(db, "DELETE FROM activity WHERE at < $old; DELETE FROM visits WHERE joinedAt < $old; DELETE FROM samples WHERE at < $old; DELETE FROM accounts WHERE checkedAt < $old; DELETE FROM appeals WHERE at < $old", ("$old", DateTimeOffset.UtcNow.AddDays(-KeepDays).ToUnixTimeSeconds()));
	}

	private static string ConnectionTo(string file) => new SqliteConnectionStringBuilder { DataSource = file, DefaultTimeout = 10 }.ToString();

	/// <summary>Lets go of a database that nothing uses any more. Connections stay open for a while otherwise.</summary>
	public static void Release(string file)
	{
		using var db = new SqliteConnection(ConnectionTo(file));
		SqliteConnection.ClearPool(db);
	}

	private SqliteConnection Open()
	{
		var db = new SqliteConnection(_connection);
		db.Open();
		return db;
	}

	private static SqliteCommand Command(SqliteConnection db, string sql, params (string Name, object? Value)[] values)
	{
		var command = db.CreateCommand();
		command.CommandText = sql;
		foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
		return command;
	}

	private static int Execute(SqliteConnection db, string sql, params (string Name, object? Value)[] values)
	{
		using var command = Command(db, sql, values);
		return command.ExecuteNonQuery();
	}

	/// <summary>Writes a complete copy of everything into another file, and replaces one that is there.</summary>
	public void CopyTo(string file)
	{
		File.Delete(file);
		using var db = Open();
		Execute(db, "VACUUM INTO $file", ("$file", file));
	}

	/// <summary>What the panel itself writes in, such as its own history. Each server has a language of its own for that.</summary>
	public string Language => GetSetting(Settings.Language) is { } chosen && Texts.IsKnown(chosen) ? chosen : Texts.English;

	public string? GetSetting(string key)
	{
		using var db = Open();
		using var command = Command(db, "SELECT value FROM settings WHERE key = $key", ("$key", key));
		return command.ExecuteScalar() as string;
	}

	/// <summary>Stores a setting, or removes it when the value is null.</summary>
	public void SetSetting(string key, string? value)
	{
		using var db = Open();
		if (value is null) Execute(db, "DELETE FROM settings WHERE key = $key", ("$key", key));
		else Execute(db, "INSERT INTO settings VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = $value", ("$key", key), ("$value", value));
	}

	public List<string> Servers()
	{
		using var db = Open();
		using var command = Command(db, "SELECT json FROM servers ORDER BY position");
		using var reader = command.ExecuteReader();
		var all = new List<string>();
		while (reader.Read()) all.Add(reader.GetString(0));
		return all;
	}

	public void SaveServer(string id, string json)
	{
		using var db = Open();
		Execute(db, """
			INSERT INTO servers VALUES ($id, (SELECT COALESCE(MAX(position), 0) + 1 FROM servers), $json)
			ON CONFLICT (id) DO UPDATE SET json = $json
			""", ("$id", id), ("$json", json));
	}

	public void RemoveServer(string id)
	{
		using var db = Open();
		Execute(db, "DELETE FROM servers WHERE id = $id; DELETE FROM activity WHERE server = $id; DELETE FROM runs WHERE server = $id; DELETE FROM players WHERE server = $id; DELETE FROM shared_seen WHERE server = $id; DELETE FROM samples WHERE server = $id; DELETE FROM visits WHERE server = $id; DELETE FROM warned WHERE server = $id; DELETE FROM held WHERE server = $id; DELETE FROM remembered WHERE server = $id; DELETE FROM appeals WHERE json_extract(json, '$.place') = $id",
			("$id", id));
	}

	/// <summary>Keeps a copy of one of the addon's lists, or forgets it when there is none.</summary>
	public void Remember<T>(string server, string name, T? list) where T : class
	{
		using var db = Open();
		if (list is null) Execute(db, "DELETE FROM remembered WHERE server = $server AND name = $name", ("$server", server), ("$name", name));
		else Execute(db, "INSERT INTO remembered VALUES ($server, $name, $json) ON CONFLICT (server, name) DO UPDATE SET json = $json",
			("$server", server), ("$name", name), ("$json", JsonSerializer.Serialize(list, ProtocolJson.Options)));
	}

	/// <summary>The copy of a list, or null when there is none that this version can read.</summary>
	public T? Remembered<T>(string server, string name) where T : class
	{
		using var db = Open();
		using var command = Command(db, "SELECT json FROM remembered WHERE server = $server AND name = $name", ("$server", server), ("$name", name));
		if (command.ExecuteScalar() is not string json) return null;
		try { return JsonSerializer.Deserialize<T>(json, ProtocolJson.Options); }
		catch (JsonException) { return null; }
	}

	/// <summary>The punishments that servers have in common, by where they count and their kind.</summary>
	public Dictionary<(string Pool, string Kind), Dictionary<string, SharedEntry>> Shared()
	{
		using var db = Open();
		using var command = Command(db, "SELECT pool, kind, steamId, json FROM shared");
		using var reader = command.ExecuteReader();
		var all = new Dictionary<(string, string), Dictionary<string, SharedEntry>>();
		while (reader.Read())
		{
			var place = (reader.GetString(0), reader.GetString(1));
			if (!all.TryGetValue(place, out var list)) all[place] = list = [];
			list[reader.GetString(2)] = JsonSerializer.Deserialize<SharedEntry>(reader.GetString(3), ProtocolJson.Options)!;
		}
		return all;
	}

	/// <summary>Which edition of each shared punishment a server had when the panel last looked.</summary>
	public Dictionary<(string Server, string Kind), Dictionary<string, long>> SharedSeen()
	{
		using var db = Open();
		using var command = Command(db, "SELECT server, kind, steamId, changed FROM shared_seen");
		using var reader = command.ExecuteReader();
		var all = new Dictionary<(string, string), Dictionary<string, long>>();
		while (reader.Read())
		{
			var place = (reader.GetString(0), reader.GetString(1));
			if (!all.TryGetValue(place, out var list)) all[place] = list = [];
			list[reader.GetString(2)] = reader.GetInt64(3);
		}
		return all;
	}

	/// <summary>Saves what changed in the shared lists, all of it or nothing. A null means that it is gone.</summary>
	public void SaveShared(IEnumerable<(string Pool, string Kind, string SteamId, SharedEntry? Entry)> entries, IEnumerable<(string Server, string Kind, string SteamId, long? Changed)> seen)
	{
		using var db = Open();
		using var transaction = db.BeginTransaction();
		foreach (var (pool, kind, steamId, entry) in entries)
			Execute(db, entry is null ? "DELETE FROM shared WHERE pool = $pool AND kind = $kind AND steamId = $id" : "INSERT OR REPLACE INTO shared VALUES ($pool, $kind, $id, $json)",
				("$pool", pool), ("$kind", kind), ("$id", steamId), ("$json", entry is null ? null : JsonSerializer.Serialize(entry, ProtocolJson.Options)));
		foreach (var (server, kind, steamId, changed) in seen)
			Execute(db, changed is null ? "DELETE FROM shared_seen WHERE server = $server AND kind = $kind AND steamId = $id" : "INSERT OR REPLACE INTO shared_seen VALUES ($server, $kind, $id, $changed)",
				("$server", server), ("$kind", kind), ("$id", steamId), ("$changed", changed));
		transaction.Commit();
	}

	/// <summary>Forgets a whole shared list, because no server uses it any more.</summary>
	public void ForgetShared(string pool, string kind)
	{
		using var db = Open();
		Execute(db, "DELETE FROM shared WHERE pool = $pool AND kind = $kind", ("$pool", pool), ("$kind", kind));
	}

	/// <summary>Forgets what a server had of a shared list, because it doesn't take part any more.</summary>
	public void ForgetSeen(string server, string kind)
	{
		using var db = Open();
		Execute(db, "DELETE FROM shared_seen WHERE server = $server AND kind = $kind", ("$server", server), ("$kind", kind));
	}

	/// <summary>Stores an appeal, and gives it its number.</summary>
	public Appeal AddAppeal(Appeal appeal)
	{
		using var db = Open();
		using var command = Command(db, "INSERT INTO appeals (steamId, at, state, json) VALUES ($steamId, $at, $state, $json) RETURNING id",
			("$steamId", appeal.SteamId), ("$at", appeal.At), ("$state", appeal.State), ("$json", JsonSerializer.Serialize(appeal, ProtocolJson.Options)));
		return appeal with { Id = (long)command.ExecuteScalar()! };
	}

	/// <summary>Stores an answer, or that the ban is over. The second never replaces an answer that someone gave a moment ago.</summary>
	public void SaveAppeal(Appeal appeal)
	{
		using var db = Open();
		Execute(db, "UPDATE appeals SET state = $state, json = $json WHERE id = $id AND (state = 'open' OR $state != 'over')", ("$state", appeal.State), ("$json", JsonSerializer.Serialize(appeal, ProtocolJson.Options)), ("$id", appeal.Id));
	}

	/// <summary>Appeals, the newest first, but the open ones for staff the oldest first.</summary>
	public List<Appeal> Appeals(long? id = null, string? steamId = null, string? state = null, bool isAnswered = false, long before = long.MaxValue, int count = 500)
	{
		using var db = Open();
		using var command = Command(db, $"""
			SELECT id, json FROM appeals WHERE id < $before {(id is null ? "" : "AND id = $id")} {(steamId is null ? "" : "AND steamId = $steamId")} {(state is null ? "" : "AND state = $state")} {(isAnswered ? "AND state != 'open'" : "")}
			ORDER BY id {(state is null ? "DESC" : "ASC")} LIMIT $count
			""", ("$before", before), ("$count", count));
		if (id is not null) command.Parameters.AddWithValue("$id", id);
		if (steamId is not null) command.Parameters.AddWithValue("$steamId", steamId);
		if (state is not null) command.Parameters.AddWithValue("$state", state);
		using var reader = command.ExecuteReader();
		var all = new List<Appeal>();
		while (reader.Read()) all.Add(JsonSerializer.Deserialize<Appeal>(reader.GetString(1), ProtocolJson.Options)! with { Id = reader.GetInt64(0) });
		return all;
	}

	/// <summary>Keeps a command until the server can be reached.</summary>
	public void Hold(string server, HeldCommand held)
	{
		using var db = Open();
		Execute(db, "INSERT INTO held (server, command, file, json) VALUES ($server, $command, $file, $json)",
			("$server", server), ("$command", held.Command.Id), ("$file", held.File), ("$json", JsonSerializer.Serialize(held.Command, ProtocolJson.Options)));
	}

	/// <summary>The commands that wait for a server, in the order they were given.</summary>
	public List<HeldCommand> Held(string server)
	{
		using var db = Open();
		using var command = Command(db, "SELECT file, json FROM held WHERE server = $server ORDER BY id", ("$server", server));
		using var reader = command.ExecuteReader();
		var all = new List<HeldCommand>();
		while (reader.Read()) all.Add(new HeldCommand(reader.GetString(0), JsonSerializer.Deserialize<Command>(reader.GetString(1), ProtocolJson.Options)!));
		return all;
	}

	/// <summary>Forgets a waiting command. Returns whether it was there.</summary>
	public bool LetGo(string server, string command)
	{
		using var db = Open();
		return Execute(db, "DELETE FROM held WHERE server = $server AND command = $command", ("$server", server), ("$command", command)) > 0;
	}

	/// <summary>The run of the server that the newest event is from, or null when there are none.</summary>
	public string? LastEpoch(string server)
	{
		using var db = Open();
		using var command = Command(db, "SELECT epoch FROM runs WHERE server = $server ORDER BY activity DESC, epoch DESC LIMIT 1", ("$server", server));
		return command.ExecuteScalar() as string;
	}

	/// <summary>The last event that was read from this run of the server. 0 when there are none.</summary>
	public long LastSeq(string server, string epoch)
	{
		using var db = Open();
		using var command = Command(db, "SELECT COALESCE(MAX(seq), 0) FROM runs WHERE server = $server AND epoch = $epoch", ("$server", server), ("$epoch", epoch));
		return (long)command.ExecuteScalar()!;
	}

	/// <summary>Stores events from one run of the server. Returns the ones that weren't here yet.</summary>
	public List<AddonEvent> AddEvents(string server, string epoch, IEnumerable<AddonEvent> events)
	{
		using var db = Open();
		using var transaction = db.BeginTransaction();
		var added = new List<AddonEvent>();
		var hasComputers = false;
		var last = 0L;
		foreach (var e in events)
		{
			last = Math.Max(last, e.Seq);
			if (e.Type == EventGroups.DeletedLog) continue;
			if (Execute(db, "INSERT OR IGNORE INTO activity (server, epoch, seq, at, type, json) VALUES ($server, $epoch, $seq, $at, $type, $json)",
				("$server", server), ("$epoch", epoch), ("$seq", e.Seq), ("$at", e.At), ("$type", e.Type), ("$json", JsonSerializer.Serialize(e, ProtocolJson.Options))) == 0) continue;
			CountVisit(db, server, e);
			KeepVisit(db, server, epoch, e);
			added.Add(e);
			if (e.Type.StartsWith("player.computer", StringComparison.Ordinal)) hasComputers = true;
		}
		if (last > 0)
			Execute(db, """
				INSERT INTO runs VALUES ($server, $epoch, $seq, (SELECT COALESCE(MAX(id), 0) FROM activity))
				ON CONFLICT DO UPDATE SET seq = MAX(seq, $seq), activity = excluded.activity
				""", ("$server", server), ("$epoch", epoch), ("$seq", last));
		transaction.Commit();
		if (hasComputers) Interlocked.Increment(ref _computersEdition);
		return added;
	}

	/// <summary>Deletes chat, kills and building from before this time.</summary>
	public void DeleteLogs(string server, long before)
	{
		using var db = Open();
		Execute(db, "DELETE FROM activity WHERE server = $server AND type GLOB 'log.*' AND at < $before", ("$server", server), ("$before", before));
	}

	private static void CountVisit(SqliteConnection db, string server, AddonEvent e)
	{
		// Nobody is still playing from before a restart. How long they played then isn't known if the server crashed.
		if (e.Type == "addon.start") Execute(db, "UPDATE players SET joinedAt = NULL WHERE server = $server", ("$server", server));
		if (e.SteamId is null) return;

		(string, object?)[] values = [("$server", server), ("$id", e.SteamId), ("$name", e.Name ?? e.SteamId), ("$at", e.At)];
		if (e.Type == "player.join")
			Execute(db, """
				INSERT INTO players (server, steamId, name, firstSeen, lastSeen, joinedAt) VALUES ($server, $id, $name, $at, $at, $at)
				ON CONFLICT DO UPDATE SET name = $name, lastSeen = $at, visits = visits + 1, joinedAt = $at
				""", values);
		else if (e.Type == "player.leave")
			Execute(db, """
				UPDATE players SET name = $name, lastSeen = $at, seconds = seconds + MAX(0, $at - COALESCE(joinedAt, $at)), joinedAt = NULL
				WHERE server = $server AND steamId = $id
				""", values);
	}

	/// <summary>Keeps track of when each player was here, how it ended and from which computer.</summary>
	private static void KeepVisit(SqliteConnection db, string server, string epoch, AddonEvent e)
	{
		// The game doesn't say that players leave when the server ends. They were there until the panel saw that, or at least until the last event.
		if (e.Type == "addon.start")
			Execute(db, """
				UPDATE visits SET ending = 'stopped', leftAt = MAX(joinedAt, COALESCE(
					(SELECT at FROM activity WHERE server = $server AND (epoch <> $epoch OR type IN ('panel.stop', 'panel.restart', 'panel.crash', 'panel.down'))
						ORDER BY id DESC LIMIT 1), joinedAt))
				WHERE server = $server AND leftAt IS NULL
				""", ("$server", server), ("$epoch", epoch));
		if (e.SteamId is null) return;

		const string Open = "server = $server AND steamId = $id AND leftAt IS NULL";
		const string Add = "INSERT INTO visits (server, steamId, name, joinedAt, leftAt, ending, owner, computer)";
		(string, object?)[] values =
		[
			("$server", server), ("$id", e.SteamId), ("$name", e.Name ?? e.SteamId), ("$at", e.At), ("$ending", e.Reason), ("$seconds", e.Seconds ?? 0),
			("$owner", e.Owner), ("$computer", e.Computer), ("$saved", e.Saved), ("$type", e.Type),
		];
		switch (e.Type)
		{
			case "player.join":
				Execute(db, $"UPDATE visits SET leftAt = $at WHERE {Open}; {Add} VALUES ($server, $id, $name, $at, NULL, NULL, $owner, NULL)", values);
				break;

			// Someone who was there before the addon started has no beginning.
			case "player.computer":
				Execute(db, $"{Add} SELECT $server, $id, $name, $at, NULL, NULL, NULL, NULL WHERE NOT EXISTS (SELECT 1 FROM visits WHERE {Open}); UPDATE visits SET computer = $computer, saved = $saved WHERE {Open}", values);
				break;
			case "player.computer.shared":
				Execute(db, $"{Add} SELECT $server, $id, $name, $at, NULL, NULL, NULL, NULL WHERE NOT EXISTS (SELECT 1 FROM visits WHERE {Open}); UPDATE visits SET sharedComputer = $computer, sharedSaved = $saved WHERE {Open}", values);
				break;
			case "player.leave":
				Execute(db, $"{Add} SELECT $server, $id, $name, $at - $seconds, NULL, NULL, NULL, NULL WHERE NOT EXISTS (SELECT 1 FROM visits WHERE {Open}); UPDATE visits SET leftAt = $at, ending = $ending, name = $name WHERE {Open}", values);
				break;

			// Someone can also be refused after they joined. Then the visit ends with a "player.leave" of its own.
			case "ban.refused" or "whitelist.refused" or "evader.refused" or "join.refused":
				Execute(db, $"{Add} SELECT $server, $id, $name, $at, $at, $type, NULL, NULL WHERE NOT EXISTS (SELECT 1 FROM visits WHERE {Open})", values);
				break;
		}
	}

	/// <summary>When someone was here, newest first.</summary>
	public List<Visit> Visits(string server, string steamId, long before, int count)
	{
		using var db = Open();
		using var command = Command(db, """
			SELECT id, name, joinedAt, leftAt, ending, owner, computer FROM visits WHERE server = $server AND steamId = $id AND id < $before ORDER BY id DESC LIMIT $count
			""", ("$server", server), ("$id", steamId), ("$before", before), ("$count", count));
		using var reader = command.ExecuteReader();
		string? Text(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
		var rows = new List<Visit>();
		while (reader.Read()) rows.Add(new Visit(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetInt64(3), Text(4), Text(5), Text(6)));
		return rows;
	}

	/// <summary>Keeps how busy a server was. The panel can have looked at the same minutes before, if it was started again.</summary>
	public void AddSample(string server, Sample sample)
	{
		using var db = Open();
		Execute(db, """
			INSERT INTO samples VALUES ($server, $at, $players, $cpu, $memory) ON CONFLICT DO UPDATE SET
				players = MAX(COALESCE(players, excluded.players), COALESCE(excluded.players, players)),
				cpu = (COALESCE(cpu, excluded.cpu) + COALESCE(excluded.cpu, cpu)) / 2,
				memory = MAX(COALESCE(memory, excluded.memory), COALESCE(excluded.memory, memory))
			""", ("$server", server), ("$at", sample.At), ("$players", sample.Players), ("$cpu", sample.Cpu), ("$memory", sample.Memory));
	}

	/// <summary>How busy a server was since a moment, in steps of this many seconds from there. Steps without anything are left out.</summary>
	public List<Sample> Samples(string server, long from, long step)
	{
		using var db = Open();
		using var command = Command(db, """
			SELECT $from + (at - $from) / $step * $step AS start, MAX(players), ROUND(AVG(cpu), 1), MAX(memory) FROM samples
			WHERE server = $server AND at >= $from GROUP BY start ORDER BY start
			""", ("$server", server), ("$from", from), ("$step", step));
		using var reader = command.ExecuteReader();
		var rows = new List<Sample>();
		while (reader.Read())
			rows.Add(new Sample(reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetDouble(2), reader.IsDBNull(3) ? null : reader.GetInt64(3)));
		return rows;
	}

	/// <summary>How often each person punished someone or finished a report, by kind.</summary>
	public List<(string SteamId, string Name, string Type, long Count)> StaffWork(string server, long since)
	{
		using var db = Open();

		// The list of types has to be the one of the index. With MAX(id), the name is the one from the newest line.
		using var command = Command(db, """
			SELECT json_extract(json, '$.actor.steamId') AS who, json_extract(json, '$.actor.name'), type, COUNT(*), MAX(id) FROM activity
			WHERE server = $server AND at >= $since AND type IN ('ban', 'kick', 'warn', 'gag', 'mute', 'report.close', 'shared.ban', 'shared.gag', 'shared.mute') AND who IS NOT NULL
			GROUP BY who, type
			""", ("$server", server), ("$since", since));
		using var reader = command.ExecuteReader();
		var rows = new List<(string, string, string, long)>();
		while (reader.Read()) rows.Add((reader.GetString(0), reader.IsDBNull(1) ? reader.GetString(0) : reader.GetString(1), reader.GetString(2), reader.GetInt64(3)));
		return rows;
	}

	/// <summary>How long these people were on a server since a moment.</summary>
	/// <param name="until">When the server was last known to run. Those who haven't left were there until then.</param>
	public List<(string SteamId, long Seconds)> SecondsHere(string server, IEnumerable<string> steamIds, long since, long until)
	{
		using var db = Open();
		using var command = Command(db, """
			SELECT steamId, SUM(MAX(0, COALESCE(leftAt, $until) - MAX(joinedAt, $since))) FROM visits
			WHERE server = $server AND steamId IN (SELECT value FROM json_each($ids)) AND COALESCE(leftAt, $until) > $since GROUP BY steamId
			""", ("$server", server), ("$ids", JsonSerializer.Serialize(steamIds)), ("$since", since), ("$until", until));
		using var reader = command.ExecuteReader();
		var rows = new List<(string, long)>();
		while (reader.Read()) rows.Add((reader.GetString(0), reader.GetInt64(1)));
		return rows;
	}

	/// <summary>The people who were on a server and have played for long enough, those who were there last first.</summary>
	/// <param name="servers">Where their time counts. It is added up.</param>
	public List<string> Played(string server, IEnumerable<string> servers, long seconds, int count)
	{
		using var db = Open();
		using var command = Command(db, """
			SELECT here.steamId FROM players here JOIN players there ON there.steamId = here.steamId AND there.server IN (SELECT value FROM json_each($servers))
			WHERE here.server = $server GROUP BY here.steamId HAVING SUM(there.seconds) >= $seconds ORDER BY here.lastSeen DESC LIMIT $count
			""", ("$server", server), ("$servers", JsonSerializer.Serialize(servers)), ("$seconds", seconds), ("$count", count));
		using var reader = command.ExecuteReader();
		var rows = new List<string>();
		while (reader.Read()) rows.Add(reader.GetString(0));
		return rows;
	}

	/// <summary>How long these people have played on some servers, without the visit that is still going on.</summary>
	public Dictionary<string, long> SecondsPlayed(IEnumerable<string> servers, IEnumerable<string> steamIds)
	{
		using var db = Open();
		using var command = Command(db, """
			SELECT steamId, SUM(seconds) FROM players
			WHERE server IN (SELECT value FROM json_each($servers)) AND steamId IN (SELECT value FROM json_each($ids)) GROUP BY steamId
			""", ("$servers", JsonSerializer.Serialize(servers)), ("$ids", JsonSerializer.Serialize(steamIds)));
		using var reader = command.ExecuteReader();
		var rows = new Dictionary<string, long>();
		while (reader.Read()) rows[reader.GetString(0)] = reader.GetInt64(1);
		return rows;
	}

	/// <summary>Other accounts that used any of this player's computers, the most recent first.</summary>
	public List<OtherAccount> OnSameComputer(string server, string steamId)
	{
		using var db = Open();
		using var command = Command(db, """
			WITH mine (id) AS (
				SELECT computer FROM visits WHERE server = $server AND steamId = $id AND computer IS NOT NULL
				UNION SELECT saved FROM visits WHERE server = $server AND steamId = $id AND saved IS NOT NULL)
			SELECT steamId, name, MAX(joinedAt) FROM visits
			WHERE server = $server AND steamId <> $id AND (computer IN (SELECT id FROM mine) OR saved IN (SELECT id FROM mine))
			GROUP BY steamId ORDER BY MAX(joinedAt) DESC LIMIT 50
			""", ("$server", server), ("$id", steamId));
		using var reader = command.ExecuteReader();
		var rows = new List<OtherAccount>();
		while (reader.Read()) rows.Add(new OtherAccount(reader.GetString(0), reader.GetString(1), reader.GetInt64(2)));
		return rows;
	}

	/// <summary>Accounts that used any of this player's computers on other servers, for servers that recognise the same computers.</summary>
	/// <param name="servers">Where to look, also for the player's own computers.</param>
	/// <param name="except">The server whose accounts aren't needed.</param>
	public List<(string Server, OtherAccount Account)> OnSameComputerElsewhere(IEnumerable<string> servers, string except, string steamId)
	{
		using var db = Open();
		using var command = Command(db, """
			WITH places (id) AS (SELECT value FROM json_each($servers)),
			mine (id) AS (
				SELECT sharedComputer FROM visits WHERE server IN (SELECT id FROM places) AND steamId = $id AND sharedComputer IS NOT NULL
				UNION SELECT sharedSaved FROM visits WHERE server IN (SELECT id FROM places) AND steamId = $id AND sharedSaved IS NOT NULL)
			SELECT server, steamId, name, MAX(joinedAt) FROM visits
			WHERE server IN (SELECT id FROM places) AND server <> $except AND steamId <> $id AND (sharedComputer IN (SELECT id FROM mine) OR sharedSaved IN (SELECT id FROM mine))
			GROUP BY server, steamId ORDER BY MAX(joinedAt) DESC LIMIT 50
			""", ("$servers", JsonSerializer.Serialize(servers)), ("$except", except), ("$id", steamId));
		using var reader = command.ExecuteReader();
		var rows = new List<(string, OtherAccount)>();
		while (reader.Read()) rows.Add((reader.GetString(0), new OtherAccount(reader.GetString(1), reader.GetString(2), reader.GetInt64(3))));
		return rows;
	}

	/// <summary>
	/// The computers that these players used on these servers, by the ID that the servers have in common. Someone who was last there before the servers
	/// had one is found through the server's own ID, once anyone plays on that computer there again.
	/// </summary>
	public List<(string SteamId, string Computer, long Last)> ComputersOf(IEnumerable<string> servers, IEnumerable<string> steamIds)
	{
		using var db = Open();
		using var command = Command(db, """
			WITH theirs AS MATERIALIZED (
				SELECT DISTINCT v.steamId, v.server, v.computer, v.saved, v.sharedComputer, v.sharedSaved
				FROM json_each($servers) s CROSS JOIN json_each($ids) p CROSS JOIN visits v ON v.server = s.value AND v.steamId = p.value),
			rows AS (
				SELECT t.steamId, v.sharedComputer, v.sharedSaved, v.joinedAt FROM theirs t CROSS JOIN visits v ON v.server = t.server AND v.computer = t.computer
				UNION ALL SELECT t.steamId, v.sharedComputer, v.sharedSaved, v.joinedAt FROM theirs t CROSS JOIN visits v ON v.server = t.server AND v.saved = t.saved
				UNION ALL SELECT steamId, sharedComputer, sharedSaved, 0 FROM theirs)
			SELECT steamId, computer, MAX(joinedAt) FROM (
				SELECT steamId, sharedComputer AS computer, joinedAt FROM rows WHERE sharedComputer IS NOT NULL
				UNION ALL SELECT steamId, sharedSaved, joinedAt FROM rows WHERE sharedSaved IS NOT NULL)
			GROUP BY steamId, computer
			""", ("$servers", JsonSerializer.Serialize(servers)), ("$ids", JsonSerializer.Serialize(steamIds)));
		using var reader = command.ExecuteReader();
		var all = new List<(string, string, long)>();
		while (reader.Read()) all.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2)));
		return all;
	}

	/// <summary>Goes up whenever someone's computer is written down, so that a list made from them can be kept until then.</summary>
	public long ComputersEdition => Volatile.Read(ref _computersEdition);
	private long _computersEdition;

	/// <summary>What Steam said about these accounts, for the ones that were looked up.</summary>
	public Dictionary<string, SteamAccount> Accounts(IEnumerable<string> steamIds)
	{
		using var db = Open();
		using var command = Command(db, "SELECT json FROM accounts WHERE steamId IN (SELECT value FROM json_each($ids))", ("$ids", JsonSerializer.Serialize(steamIds)));
		using var reader = command.ExecuteReader();
		var all = new Dictionary<string, SteamAccount>();
		while (reader.Read())
		{
			var account = JsonSerializer.Deserialize<SteamAccount>(reader.GetString(0), ProtocolJson.Options)!;
			all[account.SteamId] = account;
		}
		return all;
	}

	public void SaveAccount(SteamAccount account)
	{
		using var db = Open();
		Execute(db, "INSERT INTO accounts VALUES ($id, $at, $json) ON CONFLICT DO UPDATE SET checkedAt = $at, json = $json",
			("$id", account.SteamId), ("$at", account.CheckedAt), ("$json", JsonSerializer.Serialize(account, ProtocolJson.Options)));
	}

	/// <summary>Remembers what staff were warned about. Returns whether any of it is new.</summary>
	public bool Warned(string server, string steamId, IEnumerable<string> kinds)
	{
		using var db = Open();
		return Execute(db, "INSERT OR IGNORE INTO warned SELECT $server, $id, value FROM json_each($kinds)",
			("$server", server), ("$id", steamId), ("$kinds", JsonSerializer.Serialize(kinds))) > 0;
	}

	/// <summary>Stores something that happened in the panel.</summary>
	/// <param name="steamId">The player it is about, if any.</param>
	/// <param name="language">The server's, or null for the panel's own.</param>
	public AddonEvent AddPanelActivity(string server, string type, Actor? actor, Text message, string? steamId = null, string? name = null, string? language = null)
	{
		var at = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		var e = new AddonEvent(0, at, type, actor, steamId, name, null, null, null, null, null, message.In(language ?? Language));
		using var db = Open();
		Execute(db, "INSERT INTO activity (server, at, type, json) VALUES ($server, $at, $type, $json)",
			("$server", server), ("$at", at), ("$type", type), ("$json", JsonSerializer.Serialize(e, ProtocolJson.Options)));
		return e;
	}

	/// <summary>Makes % and _ in what someone typed mean themselves.</summary>
	private static string Contains(string text) => "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

	/// <summary>
	/// Recent history, newest first. Successful command replies are left out, since the action itself is listed. So are players' computers, which
	/// are listed with their visits, and what players say and do, which is a list of its own.
	/// </summary>
	public List<Activity> FindActivity(ActivityFilter filter)
	{
		var values = new List<(string, object?)> { ("$server", filter.Server), ("$before", filter.Before), ("$count", filter.Count) };
		var sql = $"SELECT id, json FROM activity WHERE server = $server AND id < $before AND type {(filter.Logs ? "" : "NOT ")}GLOB 'log.*' AND type NOT IN ('player.computer', 'player.computer.shared') AND NOT (type = 'command.result' AND json_extract(json, '$.ok') = 1)";
		if (filter.Types is { } types)
		{
			sql += $" AND ({string.Join(" OR ", types.Select((_, i) => "type GLOB $type" + i).DefaultIfEmpty("0"))})";
			values.AddRange(types.Select((t, i) => ("$type" + i, (object?)t)));
		}
		if (filter.NoReportsAbout is { } about)
		{
			sql += " AND NOT (type LIKE 'report.%' AND json_extract(json, '$.steamId') IS $about)";
			values.Add(("$about", about));
		}
		if (!string.IsNullOrWhiteSpace(filter.Search))
		{
			var fields = new[] { "steamId", "name", "reason", "message", "actor.name", "actor.steamId" };
			sql += $" AND ({string.Join(" OR ", fields.Select(f => $"json_extract(json, '$.{f}') LIKE $search ESCAPE '\\'"))})";
			values.Add(("$search", Contains(filter.Search.Trim())));
		}

		using var db = Open();
		using var command = Command(db, sql + " ORDER BY id DESC LIMIT $count", [.. values]);
		using var reader = command.ExecuteReader();
		var rows = new List<Activity>();
		while (reader.Read()) rows.Add(Read(reader));
		return rows;
	}

	/// <summary>What happened after an event, the oldest first, or the newest ones when there is none.</summary>
	public List<Activity> EventsAfter(string server, IEnumerable<string> types, long? after, int count)
	{
		using var db = Open();
		using var command = Command(db, $"""
			SELECT id, json FROM activity WHERE server = $server AND id > $after AND type IN (SELECT value FROM json_each($types))
			ORDER BY id {(after is null ? "DESC" : "ASC")} LIMIT $count
			""", ("$server", server), ("$after", after ?? 0), ("$types", JsonSerializer.Serialize(types)), ("$count", count));
		using var reader = command.ExecuteReader();
		var rows = new List<Activity>();
		while (reader.Read()) rows.Add(Read(reader));
		if (after is null) rows.Reverse();
		return rows;
	}

	private static Activity Read(SqliteDataReader reader)
	{
		var e = JsonSerializer.Deserialize<AddonEvent>(reader.GetString(1), ProtocolJson.Options)!;
		return new Activity(reader.GetInt64(0), e.At, e.Type, e.Actor, e.SteamId, e.Name, e.Reason, e.Until, e.Rank, e.Message) { NamesLender = e.Owner is not null };
	}

	/// <summary>People who have played here, most recent first.</summary>
	public List<KnownPlayer> FindPlayers(string server, string? search, int count)
	{
		using var db = Open();
		using var command = Command(db, """
			SELECT steamId, name, firstSeen, lastSeen, seconds, visits FROM players
			WHERE server = $server AND ($search = '' OR name LIKE $like ESCAPE '\' OR steamId = $search)
			ORDER BY lastSeen DESC LIMIT $count
			""", ("$server", server), ("$search", search?.Trim() ?? ""), ("$like", Contains(search?.Trim() ?? "")), ("$count", count));
		using var reader = command.ExecuteReader();
		var rows = new List<KnownPlayer>();
		while (reader.Read())
			rows.Add(new KnownPlayer(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5)));
		return rows;
	}
}
