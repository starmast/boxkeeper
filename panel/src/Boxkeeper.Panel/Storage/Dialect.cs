using System.Data.Common;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;

namespace Boxkeeper.Panel.Storage;

/// <summary>
/// What is different between the databases. Everything else is written in the SQL that all of them understand, with the names of tables like
/// [activity], and "key" in double quotes because that is a word of MySQL's own.
/// </summary>
public abstract partial class Dialect(DatabaseAddress address)
{
	public DatabaseAddress Address { get; } = address;

	public static Dialect For(DatabaseAddress address) => address.Kind switch
	{
		DatabaseKind.Postgres => new PostgresDialect(address),
		DatabaseKind.MySql => new MySqlDialect(address),
		_ => new SqliteDialect(address),
	};

	/// <summary>Such as "PostgreSQL 18.1". Known once the database was prepared.</summary>
	public string Product { get; protected set; } = "";

	/// <summary>Whether it is a program of its own, which can be away while the panel runs.</summary>
	public bool IsServer => Address.Kind != DatabaseKind.File;

	/// <param name="isShared">Whether the connection goes back to the others afterwards, to be used again.</param>
	public abstract DbConnection Connect(bool isShared = true);

	/// <summary>Closes the connections that nobody is using, such as after the database was away.</summary>
	public abstract void CloseUnused();

	/// <summary>Checks that the panel can work with this database, and adds the tables that are missing.</summary>
	public abstract void Prepare(Session db);

	private const string Edition = "data.edition", OldestEdition = "data.oldest";

	private static int? EditionIn(Session db, string key) => int.TryParse(db.Text("SELECT value FROM [settings] WHERE \"key\" = @key", ("key", key)), out var number) ? number : null;

	/// <summary>Refuses data that a newer version of the panel changed too much for this one. Nothing may be changed before this.</summary>
	protected static void CheckEdition(Session db)
	{
		if (EditionIn(db, OldestEdition) > Tables.Edition)
			throw new DatabaseRefusedException("The panel's data was last used by a newer version of Boxkeeper, and this version can't work with it any more. Install the newest version of the panel. To stay with this one, put back a copy of the data from before the update.");
	}

	/// <summary>Writes down which panels can use the tables, unless a newer version already did.</summary>
	protected static void SetEdition(Session db)
	{
		if (EditionIn(db, Edition) >= Tables.Edition) return;
		foreach (var (key, number) in new[] { (Edition, Tables.Edition), (OldestEdition, Tables.OldestEdition) })
			db.Put("UPDATE [settings] SET value = @value WHERE \"key\" = @key", "INSERT INTO [settings] (\"key\", value) VALUES (@key, @value)", ("key", key), ("value", $"{number}"));
	}

	/// <summary>Whether something went wrong because the database is away or in trouble, and not because of what it was asked.</summary>
	public abstract bool IsAway(Exception e);

	/// <summary>Whether the database is there, but the panel isn't allowed to use it. When the panel starts, waiting doesn't help with that.</summary>
	public virtual bool IsLockedOut(Exception e) => false;

	/// <summary>The statement as this database wants it.</summary>
	public virtual string Say(string sql) => sql;

	/// <summary>Makes an INSERT answer with the number of the new row.</summary>
	public virtual string WithId(string insert) => insert + " RETURNING id";

	public virtual string Larger(string one, string other) => $"GREATEST({one}, {other})";

	/// <summary>Whether a column looks like a parameter that <see cref="Database"/> made with %, no matter if letters are capitals.</summary>
	public virtual string IsLike(string column, string parameter) => $"{column} LIKE {parameter} ESCAPE '!'";

	/// <summary>The value at a path such as "actor.name" in a line of JSON, as text.</summary>
	public abstract string Field(string path, string column = "json");

	/// <summary>The value at a path as it is written in the line, for a database that can't read every emoji in there. Null when it can.</summary>
	public virtual string? RawField(string path) => null;

	/// <summary>Whether the value at a path is true.</summary>
	public virtual string IsTrue(string path) => $"{Field(path)} = 'true'";

	/// <summary>Something to select from, with a column "value": the texts in a parameter that is a JSON list.</summary>
	public abstract string List(string parameter, string name = "list");

	/// <summary>Whether a line of history is about what players say and do. There is an index for each answer.</summary>
	public abstract string IsLog { get; }
	public abstract string IsNoLog { get; }

	/// <summary>Joins a table with an index for every row of what is on the left. Some databases go the long way round if they can choose.</summary>
	public virtual string ThenJoin => "JOIN";

	/// <summary>Goes before a part of a query that is used more than once, so that it is only worked out once.</summary>
	public virtual string Once => "MATERIALIZED";

	/// <summary>The most parameters in one statement, for adding many rows. A database that is on another computer gets as many as it can at once.</summary>
	public virtual int MostValues => 4000;

	/// <summary>Counts what is in the tables, so that the database finds the quickest way to it. Otherwise it only does that some time after many rows were added.</summary>
	public virtual void Count(Session db) => db.Execute(string.Join("; ", Tables.All.Select(t => $"ANALYZE {CountWhat} [{t.Name}]")));
	protected virtual string CountWhat => "";

	/// <summary>The highest number that a row of this table ever had. Programs that use the panel's API remember those.</summary>
	public abstract long LastId(Session db, Table table);

	/// <summary>Makes the next row's number higher than this. MySQL can't take that back, so it isn't part of any larger change.</summary>
	public abstract void StartIdsAfter(Session db, Table table, long last);

	/// <summary>Takes the lock that keeps other panels away, for as long as the connection is open. Returns whether it was free.</summary>
	public abstract bool Lock(Session db);

	/// <summary>What went wrong, as one line of whole sentences, for the owner.</summary>
	public static string Reason(Exception problem)
	{
		var all = "";
		for (var e = problem; e is not null; e = e.InnerException)
		{
			var one = string.Join(' ', (e is PostgresException { MessageText: var text } ? text : e.Message).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
			if (one != "" && !all.Contains(one, StringComparison.Ordinal)) all += (all == "" ? "" : " ") + one + (one[^1] is '.' or '!' or '?' ? "" : ".");
		}
		return all;
	}
}

/// <summary>A file in the panel's data folder.</summary>
public sealed class SqliteDialect(DatabaseAddress address) : Dialect(address)
{
	private readonly string _connection = new SqliteConnectionStringBuilder { DataSource = address.Place, DefaultTimeout = 10 }.ToString();
	private readonly string _alone = new SqliteConnectionStringBuilder { DataSource = address.Place, DefaultTimeout = 10, Pooling = false }.ToString();

	public override DbConnection Connect(bool isShared = true) => new SqliteConnection(isShared ? _connection : _alone);

	public override void CloseUnused()
	{
		using var db = new SqliteConnection(_connection);
		SqliteConnection.ClearPool(db);
	}

	// Busy, locked, only for reading, broken, full, and can't be opened.
	public override bool IsAway(Exception e) => e is SqliteException { SqliteErrorCode: 5 or 6 or 8 or 10 or 13 or 14 };

	public override string Larger(string one, string other) => $"MAX({one}, {other})";
	public override string Field(string path, string column = "json") => $"json_extract({column}, '$.{path}')";
	public override string IsTrue(string path) => $"{Field(path)} = 1";
	public override string List(string parameter, string name = "list") => $"json_each({parameter}) AS {name}";
	public override string IsLog => "type GLOB 'log.*'";
	public override string IsNoLog => "type NOT GLOB 'log.*'";
	public override string ThenJoin => "CROSS JOIN";
	public override int MostValues => 500; // It looks for each one from the start of the list.
	public override void Count(Session db) { }

	public override void Prepare(Session db)
	{
		Product = "SQLite";
		var there = db.Rows("SELECT name FROM sqlite_master WHERE type = 'table'", r => r.Text(0)).ToHashSet();
		if (there.Contains("settings")) CheckEdition(db);
		db.Execute($"""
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
			CREATE INDEX IF NOT EXISTS activity_logs ON activity (server, id) WHERE {IsLog};
			CREATE INDEX IF NOT EXISTS activity_rest ON activity (server, id) WHERE {IsNoLog};
			CREATE INDEX IF NOT EXISTS activity_work ON activity (server, at) WHERE {Tables.IsWork};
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

		foreach (var table in Tables.All.Where(t => there.Contains(t.Name)))
		{
			var columns = db.Rows("SELECT name FROM pragma_table_info(@table)", r => r.Text(0), ("table", table.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
			foreach (var column in table.Columns.Where(c => !columns.Contains(c.Name.Trim('"')))) db.Execute($"ALTER TABLE {table.Name} ADD COLUMN {column.Name} {Kind(column)}");
		}

		// These may be on columns that were only just added.
		db.Execute("CREATE INDEX IF NOT EXISTS visits_sharedComputer ON visits (sharedComputer); CREATE INDEX IF NOT EXISTS visits_sharedSaved ON visits (sharedSaved)");

		// How far each run of a server was read. The first versions worked that out from the history.
		if (there.Contains("activity") && !there.Contains("runs"))
			db.Execute("INSERT INTO runs SELECT server, epoch, MAX(seq), MAX(id) FROM activity WHERE epoch IS NOT NULL GROUP BY server, epoch");
		SetEdition(db);
	}

	private static string Kind(Column column) => column.Kind switch { ColumnKind.Text => "TEXT", ColumnKind.Real => "REAL", _ => "INTEGER" };

	public override long LastId(Session db, Table table) => db.Number("SELECT MAX(seq) FROM sqlite_sequence WHERE name = @name", ("name", table.Name)) ?? 0;

	public override void StartIdsAfter(Session db, Table table, long last) =>
		db.Execute("DELETE FROM sqlite_sequence WHERE name = @name; INSERT INTO sqlite_sequence (name, seq) VALUES (@name, @last)", ("name", table.Name), ("last", last));

	/// <summary>Two panels don't share a data folder by accident, and SQLite keeps the file in one piece if they do.</summary>
	public override bool Lock(Session db) => true;
}

/// <summary>What the two kinds of database server have in common.</summary>
public abstract partial class ServerDialect(DatabaseAddress address) : Dialect(address)
{
	[GeneratedRegex(@"\[([a-z_]+)\]")]
	private static partial Regex TableNames { get; }

	[GeneratedRegex(@"^\d+(\.\d+)*")]
	private static partial Regex Numbers { get; }

	/// <summary>The expression for where the tables are.</summary>
	protected abstract string Schema { get; }

	public override string Say(string sql) => TableNames.Replace(sql, Tables.Prefix + "$1");

	public override void Prepare(Session db)
	{
		Check(db);
		var there = db.Rows($"SELECT table_name, column_name FROM information_schema.columns WHERE table_schema = {Schema}", r => (Table: r.Text(0).ToLowerInvariant(), Column: r.Text(1).ToLowerInvariant()))
			.ToLookup(c => c.Table, c => c.Column);
		if (there.Contains(Tables.Prefix + "settings")) CheckEdition(db);
		var indexes = Indexes(db).Select(i => i.ToLowerInvariant()).ToHashSet();
		var missing = new List<string>();
		foreach (var table in Tables.All)
		{
			var name = Tables.Prefix + table.Name;
			if (!there.Contains(name)) missing.Add(Create(table));
			else missing.AddRange(table.Columns.Where(c => !there[name].Contains(c.Name.Trim('"').ToLowerInvariant())).Select(c => $"ALTER TABLE [{table.Name}] ADD COLUMN {Describe(c)}"));
			missing.AddRange(table.Indexes.Where(i => !indexes.Contains($"{name}_{i.Name}")).Select(i => Create(table, i)).OfType<string>());
		}
		if (missing.Count > 0) db.Execute(string.Join(";\n", missing));
		SetEdition(db);
	}

	/// <summary>Refuses a database that is too old, or set up in a way that the panel can't work with.</summary>
	protected abstract void Check(Session db);

	/// <summary>The names of the indexes that are there.</summary>
	protected abstract List<string> Indexes(Session db);

	protected abstract string Create(Table table);

	/// <summary>Null when this database does without it.</summary>
	protected abstract string? Create(Table table, TableIndex index);

	protected abstract string KindOf(Column column);

	protected string Describe(Column column) => $"{column.Name} {KindOf(column)}{(column.IsOptional ? "" : " NOT NULL")}";

	/// <summary>Remembers what the database is, and refuses one that is too old.</summary>
	protected void Is(string name, string version, Version oldest)
	{
		version = Numbers.Match(version).Value;
		Product = $"{name} {version}";
		if (Version.TryParse(version.Contains('.') ? version : version + ".0", out var number) && number < oldest)
			throw new DatabaseRefusedException($"The database is {Product}, but the panel needs {name} {(oldest.Minor == 0 && oldest.Major > 10 ? oldest.Major : oldest)} or newer.");
	}

	/// <summary>Whether the driver lost its connection or never had one.</summary>
	protected static bool IsLost(Exception e)
	{
		for (var at = e; at is not null; at = at.InnerException)
			if (at is SocketException or IOException or TimeoutException) return true;
		return false;
	}
}

public sealed class PostgresDialect(DatabaseAddress address) : ServerDialect(address)
{
	/// <summary>Has to be the same in the indexes and in what is asked.</summary>
	public const string Logs = "type LIKE 'log.%'", NoLogs = "type NOT LIKE 'log.%'";

	private readonly string _connection = address.Connection, _alone = new NpgsqlConnectionStringBuilder(address.Connection) { Pooling = false }.ConnectionString;

	public override DbConnection Connect(bool isShared = true) => new NpgsqlConnection(isShared ? _connection : _alone);

	public override void CloseUnused()
	{
		using var db = new NpgsqlConnection(_connection);
		NpgsqlConnection.ClearPool(db);
	}

	public override bool IsAway(Exception e) => e switch
	{
		// Broken connections, nothing left (such as space or connections), shutting down or taking too long, broken disks, a copy that is only for
		// reading, deadlocks, and a password or name that doesn't work any more.
		PostgresException { SqlState: var state } => state[..2] is "08" or "53" or "57" or "58" or "40" or "28" || state is "25006" or "3D000",
		NpgsqlException => true,
		_ => IsLost(e),
	};

	public override bool IsLockedOut(Exception e) => e is PostgresException { SqlState: "28000" or "28P01" or "3D000" or "42501" } || e.InnerException is AuthenticationException;

	public override string IsLog => Logs;
	public override string IsNoLog => NoLogs;
	public override string IsLike(string column, string parameter) => $"{column} ILIKE {parameter} ESCAPE '!'";
	public override string Field(string path, string column = "json") => $"(CAST({column} AS json) #>> '{{{path.Replace('.', ',')}}}')";
	public override string List(string parameter, string name = "list") => $"json_array_elements_text(CAST({parameter} AS json)) AS {name}(value)";
	protected override string Schema => "current_schema()";
	protected override string KindOf(Column column) => column.Kind switch
	{
		ColumnKind.Id => "BIGINT GENERATED BY DEFAULT AS IDENTITY",
		ColumnKind.Number => "BIGINT",
		ColumnKind.Real => "DOUBLE PRECISION",
		_ => "TEXT COLLATE \"C\"", // Sorts and compares by the characters themselves, however the database was set up.
	};

	protected override void Check(Session db)
	{
		Is("PostgreSQL", db.Text("SHOW server_version")!, new Version(14, 0));
		if (db.Text("SHOW server_encoding") is not "UTF8") throw new DatabaseRefusedException("The database doesn't keep every kind of character. Create one with ENCODING 'UTF8'.");
		if (db.Text("SELECT current_schema()") is null) throw new DatabaseRefusedException("The database has no schema that the panel's user can use. Make that user the owner of the database.");
	}

	protected override List<string> Indexes(Session db) => db.Rows("SELECT indexname FROM pg_indexes WHERE schemaname = current_schema()", r => r.Text(0));

	protected override string Create(Table table) => $"CREATE TABLE [{table.Name}] ({string.Join(", ", table.Columns.Select(Describe))}, PRIMARY KEY ({table.Key}))";

	protected override string? Create(Table table, TableIndex index) =>
		$"CREATE {(index.IsUnique ? "UNIQUE " : "")}INDEX {Tables.Prefix}{table.Name}_{index.Name} ON [{table.Name}] ({index.Columns}){(index.Only is null ? "" : " WHERE " + index.Only)}";

	private static string IdsOf(Table table) => $"CAST(pg_get_serial_sequence('[{table.Name}]', 'id') AS regclass)";

	public override long LastId(Session db, Table table) => db.Number($"SELECT pg_sequence_last_value({IdsOf(table)})") ?? 0;

	public override void StartIdsAfter(Session db, Table table, long last)
	{
		if (last > 0) db.Number($"SELECT setval({IdsOf(table)}, @last)", ("last", last));
	}

	/// <summary>The database ends the connection, and with it the lock, when nothing was heard from this panel for a minute.</summary>
	public override bool Lock(Session db)
	{
		db.Execute("SET idle_session_timeout = '60s'");
		return db.Number("SELECT CASE WHEN pg_try_advisory_lock(1651472491, hashtext(current_schema())) THEN 1 ELSE 0 END") == 1;
	}
}

/// <summary>MySQL and MariaDB.</summary>
public sealed partial class MySqlDialect(DatabaseAddress address) : ServerDialect(address)
{
	private const int SmallestPacket = 16 * 1024 * 1024;

	private string _connection = address.Connection;
	private bool _isMariaDb;

	[GeneratedRegex(@"\bAUTO_INCREMENT=(\d+)")]
	private static partial Regex NextId { get; }

	public override DbConnection Connect(bool isShared = true) => new MySqlConnection(isShared ? _connection : new MySqlConnectionStringBuilder(_connection) { Pooling = false }.ConnectionString);

	public override void CloseUnused()
	{
		using var db = new MySqlConnection(_connection);
		MySqlConnection.ClearPool(db);
	}

	public override bool IsAway(Exception e) => e switch
	{
		MySqlException problem => problem.ErrorCode is MySqlErrorCode.None or MySqlErrorCode.UnableToConnectToHost or MySqlErrorCode.ConnectionCountError or MySqlErrorCode.TooManyUserConnections
			or MySqlErrorCode.UserLimitReached or MySqlErrorCode.HostIsBlocked or MySqlErrorCode.HostNotPrivileged or MySqlErrorCode.AccessDenied or MySqlErrorCode.DatabaseAccessDenied
			or MySqlErrorCode.UnknownDatabase or MySqlErrorCode.CommandTimeoutExpired or MySqlErrorCode.QueryInterrupted or MySqlErrorCode.QueryTimeout or MySqlErrorCode.ServerShutdown
			or MySqlErrorCode.LockWaitTimeout or MySqlErrorCode.LockDeadlock or MySqlErrorCode.DiskFull or MySqlErrorCode.RecordFileFull or MySqlErrorCode.OptionPreventsStatement
			|| (int)problem.ErrorCode < 0 || problem.IsTransient || IsLost(problem),
		MySqlProtocolException => true,
		_ => IsLost(e),
	};

	public override bool IsLockedOut(Exception e) => e.InnerException is AuthenticationException || e is MySqlException
	{
		ErrorCode: MySqlErrorCode.AccessDenied or MySqlErrorCode.DatabaseAccessDenied or MySqlErrorCode.UnknownDatabase or MySqlErrorCode.HostNotPrivileged or MySqlErrorCode.TableAccessDenied
	};

	public override string Say(string sql) => base.Say(sql).Replace('"', '`');
	public override string WithId(string insert) => insert + "; SELECT LAST_INSERT_ID()";
	public override string IsLike(string column, string parameter) => $"LOWER({column}) LIKE LOWER({parameter}) ESCAPE '!'";
	public override string Field(string path, string column = "json") => $"JSON_UNQUOTE(JSON_EXTRACT({column}, '$.{path}'))";
	public override string? RawField(string path) => _isMariaDb ? $"JSON_EXTRACT(json, '$.{path}')" : null;
	public override string List(string parameter, string name = "list") => $"JSON_TABLE({parameter}, '$[*]' COLUMNS (value VARCHAR(190) CHARACTER SET utf8mb4 PATH '$')) AS {name}";
	public override string IsLog => "isLog = 1";
	public override string IsNoLog => "isLog = 0";
	public override string ThenJoin => "STRAIGHT_JOIN";
	protected override string CountWhat => "TABLE";
	public override string Once => "";
	protected override string Schema => "DATABASE()";
	protected override string KindOf(Column column) => column.Kind switch
	{
		ColumnKind.Id => "BIGINT AUTO_INCREMENT",
		ColumnKind.Number => "BIGINT",
		ColumnKind.Real => "DOUBLE",
		_ => column.Longest is { } longest ? $"VARCHAR({longest})" : "LONGTEXT",
	};

	protected override void Check(Session db)
	{
		var version = db.Text("SELECT VERSION()")!;
		_isMariaDb = version.Contains("MariaDB", StringComparison.OrdinalIgnoreCase);
		if (_isMariaDb) Is("MariaDB", version, new Version(10, 6));
		else Is("MySQL", version, new Version(8, 0));
		if (db.Number("SELECT @@max_allowed_packet") < SmallestPacket)
			throw new DatabaseRefusedException("The database takes in too little at once for long ban lists. Set max_allowed_packet to 16M or more in its settings.");

		// Then a \ in a text only means itself, which the driver has to know when it writes one.
		if (db.Text("SELECT @@sql_mode")!.Contains("NO_BACKSLASH_ESCAPES", StringComparison.Ordinal))
			_connection = new MySqlConnectionStringBuilder(_connection) { NoBackslashEscapes = true }.ConnectionString;
	}

	protected override List<string> Indexes(Session db) => db.Rows("SELECT DISTINCT index_name FROM information_schema.statistics WHERE table_schema = DATABASE()", r => r.Text(0));

	protected override string Create(Table table)
	{
		var isLog = table.Name == "activity" ? ", isLog TINYINT GENERATED ALWAYS AS (type LIKE 'log.%') STORED" : "";
		return $"CREATE TABLE [{table.Name}] ({string.Join(", ", table.Columns.Select(Describe))}{isLog}, PRIMARY KEY ({table.Key})) ENGINE=InnoDB ROW_FORMAT=DYNAMIC DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_bin";
	}

	protected override string? Create(Table table, TableIndex index) =>
		index.InMySql == "" ? null : $"CREATE {(index.IsUnique ? "UNIQUE " : "")}INDEX {Tables.Prefix}{table.Name}_{index.Name} ON [{table.Name}] ({index.InMySql ?? index.Columns})";

	public override long LastId(Session db, Table table) =>
		NextId.Match(db.Rows($"SHOW CREATE TABLE [{table.Name}]", r => r.Text(1)).Single()) is { Success: true } next ? long.Parse(next.Groups[1].Value) - 1 : 0;

	public override void StartIdsAfter(Session db, Table table, long last) => db.Execute($"ALTER TABLE [{table.Name}] AUTO_INCREMENT = {last + 1}");

	/// <summary>The database ends the connection, and with it the lock, when nothing was heard from this panel for a minute.</summary>
	public override bool Lock(Session db)
	{
		db.Execute("SET SESSION wait_timeout = 60");
		return db.Number("SELECT GET_LOCK(CONCAT('boxkeeper:', LEFT(SHA2(DATABASE(), 256), 32)), 0)") == 1;
	}
}
