using System.Collections.Concurrent;
using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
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
/// <para>
/// It is in a file or in a database server, which can be away for a while. Everything here throws a <see cref="DatabaseException"/> then, except for what
/// the panel also has in memory: its settings, the commands that wait, and how far it read each server's events.
/// </para>
/// </summary>
public sealed class Database
{
	/// <summary>Stands in for a server's ID for things that belong to the panel as a whole.</summary>
	public const string PanelItself = "";

	private const int KeepDays = 400;

	/// <summary>How many lines of its own the panel keeps in memory while the database is away.</summary>
	private const int MostLines = 1000;

	/// <summary>How many rows are deleted at once, so that others don't have to wait for long.</summary>
	private const int FewRows = 5000;

	/// <summary>How long nothing is tried after a failure, and how long one try may keep the others waiting, in milliseconds.</summary>
	private const int Pause = 3000, LongestTry = 20_000;

	private static readonly JsonSerializerOptions Json = new(ProtocolJson.Options) { Converters = { new CleanText() } };

	private readonly Dialect _dialect;
	private readonly DatabaseGuard? _guard;

	/// <summary>Only one thing is written at a time. Among other things, that makes a higher ID always the later one for those who read along.</summary>
	private readonly Lock _writing = new();

	private readonly ConcurrentDictionary<string, string> _settings = new();
	private readonly ConcurrentDictionary<string, HeldCommand[]> _held = new();
	private readonly ConcurrentDictionary<(string Server, string Epoch), (long Seq, long Activity)> _runs = new();
	private readonly List<(string Server, AddonEvent Line)> _lines = [];
	private int _isAway;
	private long _nextTry;
	private Exception? _reason;
	private volatile bool _isReleased;

	/// <param name="dialect">A database that was prepared.</param>
	/// <param name="guard">Keeps other panels away from it. <see cref="DatabaseOpening"/> takes care of both.</param>
	public Database(Dialect dialect, DatabaseGuard? guard)
	{
		(_dialect, _guard) = (dialect, guard);
		Read(db =>
		{
			foreach (var (key, value) in db.Rows("SELECT \"key\", value FROM [settings]", r => (r.Text(0), r.Text(1)))) _settings[key] = value;
			foreach (var (server, epoch, seq, activity) in db.Rows("SELECT server, epoch, seq, activity FROM [runs]", r => (r.Text(0), r.Text(1), r.Number(2), r.Number(3)))) _runs[(server, epoch)] = (seq, activity);
			foreach (var server in db.Rows("SELECT server, file, json FROM [held] ORDER BY id", r => (Id: r.Text(0), File: r.Text(1), Command: Parse<Command>(r.Text(2)))).Where(h => h.Command is not null).GroupBy(h => h.Id))
				_held[server.Key] = [.. server.Select(h => new HeldCommand(h.File, h.Command!))];
			return true;
		});
	}

	/// <summary>Where the panel writes that the database is away, and that it is back.</summary>
	public ILogger? Logger { get; set; }

	/// <summary>Whether the data is in a file of the panel's own.</summary>
	public bool IsFile => !_dialect.IsServer;

	/// <summary>Such as "PostgreSQL 18.1".</summary>
	public string Product => _dialect.Product;

	/// <summary>The computer that the database is on, or the file.</summary>
	public string Place => _dialect.Address.Place;

	public DatabaseAddress Address => _dialect.Address;

	/// <summary>Lets go of the database, because the panel closes and another one may be about to use it. A server isn't used again after that.</summary>
	public void Release()
	{
		try { SaveLines(); }
		catch (DatabaseException) { }
		_isReleased = _dialect.IsServer;
		_guard?.Dispose();
		_dialect.CloseUnused();
	}

	private T Read<T>(Func<Session, T> work) => Use(work, isWrite: false);

	/// <summary>Changes something, all of it or nothing.</summary>
	private T Write<T>(Func<Session, T> work)
	{
		lock (_writing)
		{
			SaveLines();
			return Use(work, isWrite: true);
		}
	}

	private T Use<T>(Func<Session, T> work, bool isWrite, int? longest = null)
	{
		var began = Environment.TickCount64;
		for (var isFirst = true; ; isFirst = false)
		{
			if (_isReleased || !MayTry()) throw new DatabaseException(_reason);
			var (isOpen, isOver) = (false, false);
			try
			{
				_guard?.Hold();
				using var db = _dialect.Connect();
				db.Open();
				isOpen = true;
				using var transaction = isWrite ? db.BeginTransaction(IsolationLevel.ReadCommitted) : null;
				var result = work(new Session(db, transaction, _dialect) { Longest = longest });
				isOver = isWrite;
				transaction?.Commit();
				IsBack();
				return result;
			}
			catch (Exception e) when (e is DatabaseTakenException || _dialect.IsAway(e))
			{
				_guard?.Doubt();
				_dialect.CloseUnused();

				// The connection may have been left over from before the database was started again. Once more then, but not when the change may be in there already.
				if (isFirst && isOpen && !isOver && _dialect.IsServer && Environment.TickCount64 - began < Pause) continue;
				IsAway(e);
				throw new DatabaseException(e);
			}
		}
	}

	/// <summary>Whether the database is there as far as anyone knows, or it is time to see whether it is back.</summary>
	public bool IsWorthTrying => _isAway == 0 || !_dialect.IsServer || Environment.TickCount64 >= Volatile.Read(ref _nextTry);

	/// <summary>While the database is away, only one call at a time finds out whether it is back. The others fail at once, so that nobody waits for long.</summary>
	private bool MayTry()
	{
		if (_isAway == 0 || !_dialect.IsServer) return true;
		var (now, next) = (Environment.TickCount64, Volatile.Read(ref _nextTry));
		return now >= next && Interlocked.CompareExchange(ref _nextTry, now + LongestTry, next) == next;
	}

	private void IsAway(Exception e)
	{
		_reason = e;
		Volatile.Write(ref _nextTry, Environment.TickCount64 + Pause);
		if (Interlocked.Exchange(ref _isAway, 1) == 0)
			Logger?.LogWarning("The panel can't use its database at the moment, and tries again until it can. {Reason}", Dialect.Reason(e));
	}

	private void IsBack()
	{
		if (_isAway == 1 && Interlocked.Exchange(ref _isAway, 0) == 1) Logger?.LogInformation("The panel can use its database again.");
	}

	/// <summary>Writes a complete copy of everything into another file, and replaces one that is there. Only for data that is in a file.</summary>
	public void CopyTo(string file)
	{
		File.Delete(file);
		using var db = _dialect.Connect();
		db.Open();
		new Session(db, null, _dialect) { Longest = 0 }.Execute("VACUUM INTO @file", ("file", file));
	}

	/// <summary>What the panel itself writes in, such as its own history. Each server has a language of its own for that.</summary>
	public string Language => GetSetting(Settings.Language) is { } chosen && Texts.IsKnown(chosen) ? chosen : Texts.English;

	public string? GetSetting(string key) => _settings.GetValueOrDefault(key);

	private const string UpdateSetting = "UPDATE [settings] SET value = @value WHERE \"key\" = @key", InsertSetting = "INSERT INTO [settings] (\"key\", value) VALUES (@key, @value)";

	/// <summary>Stores a setting, or removes it when the value is null.</summary>
	public void SetSetting(string key, string? value)
	{
		lock (_writing)
		{
			if (GetSetting(key) == value) return;
			if (value is null) Write(db => db.Execute("DELETE FROM [settings] WHERE \"key\" = @key", ("key", key)));
			else Put(UpdateSetting, InsertSetting, ("key", key), ("value", value));
			if (value is null) _settings.TryRemove(key, out _);
			else _settings[key] = value;
		}
	}

	private void Put(string update, string insert, params (string, object?)[] values) => Write(db =>
	{
		db.Put(update, insert, values);
		return true;
	});

	public List<string> Servers() => Read(db => db.Rows("SELECT json FROM [servers] ORDER BY position", r => r.Text(0)));

	public void SaveServer(string id, string json) => Write(db =>
	{
		if (db.Execute("UPDATE [servers] SET json = @json WHERE id = @id", ("id", id), ("json", json)) > 0) return true;
		var last = db.Number("SELECT MAX(position) FROM [servers]") ?? 0;
		db.Execute("INSERT INTO [servers] (id, position, json) VALUES (@id, @position, @json)", ("id", id), ("position", last + 1), ("json", json));
		return true;
	});

	public void RemoveServer(string id)
	{
		DeleteFrom("activity", $"server = @server AND {_dialect.IsLog}", ("server", id));
		DeleteFrom("activity", $"server = @server AND {_dialect.IsNoLog}", ("server", id));
		DeleteFrom("visits", "server = @server", ("server", id));
		lock (_writing)
		{
			Write(db => db.Execute($"""
				DELETE FROM [servers] WHERE id = @id; DELETE FROM [activity] WHERE server = @id; DELETE FROM [runs] WHERE server = @id; DELETE FROM [players] WHERE server = @id;
				DELETE FROM [shared_seen] WHERE server = @id; DELETE FROM [samples] WHERE server = @id; DELETE FROM [visits] WHERE server = @id; DELETE FROM [warned] WHERE server = @id;
				DELETE FROM [held] WHERE server = @id; DELETE FROM [remembered] WHERE server = @id; DELETE FROM [appeals] WHERE {_dialect.Field("place")} = @id
				""", ("id", id)));
			_held.TryRemove(id, out _);
			foreach (var run in _runs.Keys.Where(r => r.Server == id)) _runs.TryRemove(run, out _);
		}
	}

	/// <summary>Deletes everything that is older than the panel keeps things. <see cref="Upkeep"/> does this at the start and once a day.</summary>
	public void DeleteOld(DateTimeOffset now)
	{
		var old = now.AddDays(-KeepDays).ToUnixTimeSeconds();

		// This reads all of both, although the oldest rows mostly come first. A server with a wrong clock can write any time, and one such row must not keep the ones after it.
		DeleteFrom("activity", "at < @old", ("old", old));
		DeleteFrom("visits", "joinedAt < @old", ("old", old));
		Write(db => db.Execute("DELETE FROM [samples] WHERE at < @old; DELETE FROM [accounts] WHERE checkedAt < @old; DELETE FROM [appeals] WHERE at < @old", ("old", old)));
	}

	/// <summary>Deletes what may be hundreds of thousands of rows, a few at a time.</summary>
	private void DeleteFrom(string table, string which, params (string, object?)[] values)
	{
		while (true)
		{
			var last = Read(db => db.Number($"SELECT MAX(id) FROM (SELECT id FROM [{table}] WHERE {which} ORDER BY id LIMIT {FewRows}) few", values));
			if (last is null) return;
			Write(db => db.Execute($"DELETE FROM [{table}] WHERE {which} AND id <= @last", [.. values, ("last", last)]));
		}
	}

	/// <summary>Keeps a copy of one of the addon's lists, or forgets it when there is none.</summary>
	public void Remember<T>(string server, string name, T? list) where T : class
	{
		if (list is null) Write(db => db.Execute("DELETE FROM [remembered] WHERE server = @server AND name = @name", ("server", server), ("name", name)));
		else Put("UPDATE [remembered] SET json = @json WHERE server = @server AND name = @name", "INSERT INTO [remembered] (server, name, json) VALUES (@server, @name, @json)",
			("server", server), ("name", name), ("json", JsonSerializer.Serialize(list, Json)));
	}

	/// <summary>The copy of a list, or null when there is none that this version can read.</summary>
	public T? Remembered<T>(string server, string name) where T : class
	{
		var json = Read(db => db.Text("SELECT json FROM [remembered] WHERE server = @server AND name = @name", ("server", server), ("name", name)));
		return json is null ? null : Parse<T>(json);
	}

	private static T? Parse<T>(string json) where T : class
	{
		try { return JsonSerializer.Deserialize<T>(json, Json); }
		catch (JsonException) { return null; }
	}

	/// <summary>The punishments that servers have in common, by where they count and their kind.</summary>
	public Dictionary<(string Pool, string Kind), Dictionary<string, SharedEntry>> Shared() =>
		Read(db => db.Rows("SELECT pool, kind, steamId, json FROM [shared]", r => (Place: (r.Text(0), r.Text(1)), SteamId: r.Text(2), Entry: JsonSerializer.Deserialize<SharedEntry>(r.Text(3), Json)!)))
			.GroupBy(e => e.Place).ToDictionary(g => g.Key, g => g.ToDictionary(e => e.SteamId, e => e.Entry));

	/// <summary>Which edition of each shared punishment a server had when the panel last looked.</summary>
	public Dictionary<(string Server, string Kind), Dictionary<string, long>> SharedSeen() =>
		Read(db => db.Rows("SELECT server, kind, steamId, changed FROM [shared_seen]", r => (Place: (r.Text(0), r.Text(1)), SteamId: r.Text(2), Changed: r.Number(3))))
			.GroupBy(e => e.Place).ToDictionary(g => g.Key, g => g.ToDictionary(e => e.SteamId, e => e.Changed));

	/// <summary>Saves what changed in the shared lists, all of it or nothing. A null means that it is gone.</summary>
	public void SaveShared(IEnumerable<(string Pool, string Kind, string SteamId, SharedEntry? Entry)> entries, IEnumerable<(string Server, string Kind, string SteamId, long? Changed)> seen)
	{
		// The last word on each one counts.
		var newEntries = entries.GroupBy(e => (e.Pool, e.Kind, e.SteamId)).Select(g => g.Last()).ToList();
		var newSeen = seen.GroupBy(e => (e.Server, e.Kind, e.SteamId)).Select(g => g.Last()).ToList();
		if (newEntries.Count == 0 && newSeen.Count == 0) return;
		Write(db =>
		{
			foreach (var place in newEntries.GroupBy(e => (e.Pool, e.Kind)))
				db.Execute($"DELETE FROM [shared] WHERE pool = @pool AND kind = @kind AND steamId IN {Among("ids")}", ("pool", place.Key.Pool), ("kind", place.Key.Kind), ("ids", ListOf(place.Select(e => e.SteamId))));
			foreach (var place in newSeen.GroupBy(e => (e.Server, e.Kind)))
				db.Execute($"DELETE FROM [shared_seen] WHERE server = @server AND kind = @kind AND steamId IN {Among("ids")}", ("server", place.Key.Server), ("kind", place.Key.Kind), ("ids", ListOf(place.Select(e => e.SteamId))));
			db.Insert("[shared] (pool, kind, steamId, json)", newEntries.Where(e => e.Entry is not null).Select(e => new object?[] { e.Pool, e.Kind, e.SteamId, JsonSerializer.Serialize(e.Entry, Json) }));
			db.Insert("[shared_seen] (server, kind, steamId, changed)", newSeen.Where(e => e.Changed is not null).Select(e => new object?[] { e.Server, e.Kind, e.SteamId, e.Changed }));
			return true;
		});
	}

	/// <summary>For "IN": the texts in a parameter from <see cref="ListOf"/>. There can be more of them than a statement can have parameters.</summary>
	private string Among(string parameter) => $"(SELECT value FROM {_dialect.List("@" + parameter)})";

	private static string ListOf(IEnumerable<string> texts) => JsonSerializer.Serialize(texts, Json);

	/// <summary>Stores a setting, and with it forgets shared lists that no server uses any more and what servers had of a list that they don't take part in.</summary>
	public void SetSetting(string key, string value, IEnumerable<(string Pool, string Kind)> unused, IEnumerable<(string Server, string Kind)> left)
	{
		lock (_writing)
		{
			Write(db =>
			{
				foreach (var (pool, kind) in unused) db.Execute("DELETE FROM [shared] WHERE pool = @pool AND kind = @kind", ("pool", pool), ("kind", kind));
				foreach (var (server, kind) in left) db.Execute("DELETE FROM [shared_seen] WHERE server = @server AND kind = @kind", ("server", server), ("kind", kind));
				db.Put(UpdateSetting, InsertSetting, ("key", key), ("value", value));
				return true;
			});
			_settings[key] = value;
		}
	}

	/// <summary>Stores an appeal, and gives it its number.</summary>
	public Appeal AddAppeal(Appeal appeal) => appeal with
	{
		Id = Write(db => db.Add("INSERT INTO [appeals] (steamId, at, state, json) VALUES (@steamId, @at, @state, @json)",
			("steamId", appeal.SteamId), ("at", appeal.At), ("state", appeal.State), ("json", JsonSerializer.Serialize(appeal, Json)))),
	};

	/// <summary>Stores an answer, or that the ban is over. The second never replaces an answer that someone gave a moment ago.</summary>
	public void SaveAppeal(Appeal appeal) => Write(db => db.Execute("UPDATE [appeals] SET state = @state, json = @json WHERE id = @id AND (state = 'open' OR @state <> 'over')",
		("state", appeal.State), ("json", JsonSerializer.Serialize(appeal, Json)), ("id", appeal.Id)));

	/// <summary>Appeals, the newest first, but the open ones for staff the oldest first.</summary>
	public List<Appeal> Appeals(long? id = null, string? steamId = null, string? state = null, bool isAnswered = false, long before = long.MaxValue, int count = 500)
	{
		var values = new List<(string, object?)> { ("before", before), ("count", count) };
		var sql = "SELECT id, json FROM [appeals] WHERE id < @before";
		if (id is not null) { sql += " AND id = @id"; values.Add(("id", id)); }
		if (steamId is not null) { sql += " AND steamId = @steamId"; values.Add(("steamId", steamId)); }
		if (state is not null) { sql += " AND state = @state"; values.Add(("state", state)); }
		if (isAnswered) sql += " AND state <> 'open'";
		sql += $" ORDER BY id {(state is null ? "DESC" : "ASC")} LIMIT @count";
		return Read(db => db.Rows(sql, r => JsonSerializer.Deserialize<Appeal>(r.Text(1), Json)! with { Id = r.Number(0) }, [.. values]));
	}

	/// <summary>Keeps a command until the server can be reached.</summary>
	public void Hold(string server, HeldCommand held)
	{
		lock (_writing)
		{
			Write(db => db.Execute("INSERT INTO [held] (server, command, file, json) VALUES (@server, @command, @file, @json)",
				("server", server), ("command", held.Command.Id), ("file", held.File), ("json", JsonSerializer.Serialize(held.Command, Json))));
			_held[server] = [.. Held(server), held];
		}
	}

	/// <summary>The commands that wait for a server, in the order they were given.</summary>
	public IReadOnlyList<HeldCommand> Held(string server) => _held.GetValueOrDefault(server) ?? [];

	/// <summary>Forgets a waiting command. Returns whether it was there.</summary>
	public bool LetGo(string server, string command)
	{
		lock (_writing)
		{
			if (!Held(server).Any(h => h.Command.Id == command)) return false;
			Write(db => db.Execute("DELETE FROM [held] WHERE server = @server AND command = @command", ("server", server), ("command", command)));
			_held[server] = [.. Held(server).Where(h => h.Command.Id != command)];
			return true;
		}
	}

	/// <summary>The run of the server that the newest event is from, or null when there are none.</summary>
	public string? LastEpoch(string server) =>
		_runs.Where(r => r.Key.Server == server).OrderByDescending(r => r.Value.Activity).ThenByDescending(r => r.Key.Epoch, StringComparer.Ordinal).Select(r => r.Key.Epoch).FirstOrDefault();

	/// <summary>The last event that was read from this run of the server. 0 when there are none.</summary>
	public long LastSeq(string server, string epoch) => _runs.GetValueOrDefault((server, NameOf(epoch))).Seq;

	/// <summary>A run of a server as the database keeps it.</summary>
	private static string NameOf(string epoch) => Session.Cut(Session.Clean(epoch), Tables.LongestEpoch)!;

	/// <summary>Stores events from one run of the server. Returns the ones that weren't here yet.</summary>
	/// <param name="before">A line of the panel's own that goes before them, if any.</param>
	public List<AddonEvent> AddEvents(string server, string epoch, IEnumerable<AddonEvent> events, AddonEvent? before = null)
	{
		epoch = NameOf(epoch);
		var all = events.ToList();
		if (all.Count == 0) return [];
		var last = all.Max(e => e.Seq);
		lock (_writing)
		{
			var (added, newest) = Write(db =>
			{
				var known = db.Rows("SELECT seq FROM [activity] WHERE server = @server AND epoch = @epoch AND seq >= @first AND seq <= @last",
					r => r.Number(0), ("server", server), ("epoch", epoch), ("first", all.Min(e => e.Seq)), ("last", last)).ToHashSet();
				var added = all.Where(e => e.Type != EventGroups.DeletedLog && known.Add(e.Seq)).ToList();
				if (before is not null) AddLines(db, [(server, before)]);
				db.Insert("[activity] (server, epoch, seq, at, type, json)", added.Select(e => new object?[] { server, epoch, e.Seq, TimeOf(e), Session.Cut(e.Type, Tables.LongestType), JsonSerializer.Serialize(e, Json) }));
				foreach (var e in added)
				{
					CountVisit(db, server, e);
					KeepVisit(db, server, epoch, e);
				}

				var run = (Seq: Math.Max(last, LastSeq(server, epoch)), Activity: db.Number("SELECT MAX(id) FROM [activity]") ?? 0);
				if (last > 0)
					db.Put("UPDATE [runs] SET seq = @seq, activity = @activity WHERE server = @server AND epoch = @epoch", "INSERT INTO [runs] (server, epoch, seq, activity) VALUES (@server, @epoch, @seq, @activity)",
						("server", server), ("epoch", epoch), ("seq", run.Seq), ("activity", run.Activity));
				return (added, run);
			});
			if (last > 0) _runs[(server, epoch)] = newest;
			if (added.Any(e => e.Type.StartsWith("player.computer", StringComparison.Ordinal))) Interlocked.Increment(ref _computersEdition);
			return added;
		}
	}

	/// <summary>When it happened. Something far from any real time can't be calculated with.</summary>
	private static long TimeOf(AddonEvent e) => Math.Clamp(e.At, 0, 1_000_000_000_000);

	/// <summary>Deletes chat, kills and building from before this time.</summary>
	public void DeleteLogs(string server, long before) => DeleteFrom("activity", $"server = @server AND {_dialect.IsLog} AND at < @before", ("server", server), ("before", before));

	private void CountVisit(Session db, string server, AddonEvent e)
	{
		// Nobody is still playing from before a restart. How long they played then isn't known if the server crashed.
		if (e.Type == "addon.start") db.Execute("UPDATE [players] SET joinedAt = NULL WHERE server = @server AND joinedAt IS NOT NULL", ("server", server));
		if (e.SteamId is null) return;

		const string Here = "WHERE server = @server AND steamId = @id";
		(string, object?)[] values = [("server", server), ("id", Session.Cut(e.SteamId, Tables.LongestSteamId)), ("name", NameOf(e)), ("at", TimeOf(e))];
		if (e.Type == "player.join")
			db.Put($"UPDATE [players] SET name = @name, lastSeen = @at, visits = visits + 1, joinedAt = @at {Here}",
				"INSERT INTO [players] (server, steamId, name, firstSeen, lastSeen, seconds, visits, joinedAt) VALUES (@server, @id, @name, @at, @at, 0, 1, @at)", values);
		else if (e.Type == "player.leave")
			db.Execute($"UPDATE [players] SET name = @name, lastSeen = @at, seconds = seconds + {_dialect.Larger("0", "@at - COALESCE(joinedAt, @at)")}, joinedAt = NULL {Here}", values);
	}

	private static string? NameOf(AddonEvent e) => Session.Cut(e.Name ?? e.SteamId, Tables.LongestName);

	/// <summary>Keeps track of when each player was here, how it ended and from which computer.</summary>
	private void KeepVisit(Session db, string server, string epoch, AddonEvent e)
	{
		// The game doesn't say that players leave when the server ends. They were there until the panel saw that, or at least until the last event.
		if (e.Type == "addon.start")
		{
			var end = db.Number("""
				SELECT at FROM [activity] WHERE server = @server AND (epoch <> @epoch OR type IN ('panel.stop', 'panel.restart', 'panel.crash', 'panel.down')) ORDER BY id DESC LIMIT 1
				""", ("server", server), ("epoch", epoch));
			db.Execute($"UPDATE [visits] SET ending = 'stopped', leftAt = {_dialect.Larger("joinedAt", "@end")} WHERE server = @server AND leftAt IS NULL", ("server", server), ("end", end ?? 0));
		}
		if (e.SteamId is null) return;

		const string Open = "WHERE server = @server AND steamId = @id AND leftAt IS NULL";
		const string Add = "INSERT INTO [visits] (server, steamId, name, joinedAt, leftAt, ending, owner, computer, saved, sharedComputer, sharedSaved)";
		var at = TimeOf(e);
		(string, object?)[] values =
		[
			("server", server), ("id", Session.Cut(e.SteamId, Tables.LongestSteamId)), ("name", NameOf(e)), ("at", at), ("began", at - Math.Clamp(e.Seconds ?? 0, 0, at)),
			("ending", Session.Cut(e.Reason, Tables.LongestEnding)), ("owner", Session.Cut(e.Owner, Tables.LongestSteamId)), ("type", Session.Cut(e.Type, Tables.LongestEnding)),
			("computer", Session.Cut(e.Computer, Tables.LongestComputer)), ("saved", Session.Cut(e.Saved, Tables.LongestComputer)),
		];
		switch (e.Type)
		{
			case "player.join":
				db.Execute($"UPDATE [visits] SET leftAt = @at {Open}", values);
				db.Execute($"{Add} VALUES (@server, @id, @name, @at, NULL, NULL, @owner, NULL, NULL, NULL, NULL)", values);
				break;

			// Someone who was there before the addon started has no beginning.
			case "player.computer":
				db.Put($"UPDATE [visits] SET computer = @computer, saved = @saved {Open}", $"{Add} VALUES (@server, @id, @name, @at, NULL, NULL, NULL, @computer, @saved, NULL, NULL)", values);
				break;
			case "player.computer.shared":
				db.Put($"UPDATE [visits] SET sharedComputer = @computer, sharedSaved = @saved {Open}", $"{Add} VALUES (@server, @id, @name, @at, NULL, NULL, NULL, NULL, NULL, @computer, @saved)", values);
				break;
			case "player.leave":
				db.Put($"UPDATE [visits] SET leftAt = @at, ending = @ending, name = @name {Open}", $"{Add} VALUES (@server, @id, @name, @began, @at, @ending, NULL, NULL, NULL, NULL, NULL)", values);
				break;

			// Someone can also be refused after they joined. Then the visit ends with a "player.leave" of its own.
			case "ban.refused" or "whitelist.refused" or "evader.refused" or "join.refused":
				if (db.Number($"SELECT COUNT(*) FROM [visits] {Open}", values) == 0) db.Execute($"{Add} VALUES (@server, @id, @name, @at, @at, @type, NULL, NULL, NULL, NULL, NULL)", values);
				break;
		}
	}

	/// <summary>When someone was here, newest first.</summary>
	public List<Visit> Visits(string server, string steamId, long before, int count) => Read(db => db.Rows("""
		SELECT id, name, joinedAt, leftAt, ending, owner, computer FROM [visits] WHERE server = @server AND steamId = @id AND id < @before ORDER BY id DESC LIMIT @count
		""", r => new Visit(r.Number(0), r.Text(1), r.Number(2), r.NumberOrNull(3), r.TextOrNull(4), r.TextOrNull(5), r.TextOrNull(6)),
		("server", server), ("id", steamId), ("before", before), ("count", count)));

	/// <summary>Keeps how busy a server was. The panel can have looked at the same minutes before, if it was started again.</summary>
	public void AddSample(string server, Sample sample)
	{
		string Most(string column) => _dialect.Larger($"COALESCE({column}, @{column})", $"COALESCE(@{column}, {column})");
		Put($"UPDATE [samples] SET players = {Most("players")}, cpu = (COALESCE(cpu, @cpu) + COALESCE(@cpu, cpu)) / 2, memory = {Most("memory")} WHERE server = @server AND at = @at",
			"INSERT INTO [samples] (server, at, players, cpu, memory) VALUES (@server, @at, @players, @cpu, @memory)",
			("server", server), ("at", sample.At), ("players", sample.Players), ("cpu", sample.Cpu), ("memory", sample.Memory));
	}

	/// <summary>How busy a server was since a moment, in steps of this many seconds from there. Steps without anything are left out.</summary>
	public List<Sample> Samples(string server, long from, long step) => Read(db => db.Rows("""
		SELECT at - (at - @from) % @step AS begins, MAX(players), AVG(cpu), MAX(memory) FROM [samples] WHERE server = @server AND at >= @from GROUP BY begins ORDER BY begins
		""", r => new Sample(r.Number(0), (int?)r.NumberOrNull(1), r.RealOrNull(2) is { } cpu ? Math.Round(cpu, 1, MidpointRounding.AwayFromZero) : null, r.NumberOrNull(3)),
		("server", server), ("from", from), ("step", step)));

	/// <summary>How often each person punished someone or finished a report, by kind.</summary>
	public List<(string SteamId, string Name, string Type, long Count)> StaffWork(string server, long since) => Read(db => db.Rows($"""
		SELECT work.who, work.type, work.done, newest.json FROM (
			SELECT {_dialect.Field("actor.steamId")} AS who, type, COUNT(*) AS done, MAX(id) AS last FROM [activity] WHERE server = @server AND at >= @since AND {Tables.IsWork} GROUP BY who, type) work
		JOIN [activity] newest ON newest.id = work.last WHERE work.who IS NOT NULL ORDER BY work.who, work.type
		""", r => (r.Text(0), JsonSerializer.Deserialize<AddonEvent>(r.Text(3), Json)!.Actor?.Name ?? r.Text(0), r.Text(1), r.Number(2)),
		("server", server), ("since", since)));

	/// <summary>How long these people were on a server since a moment.</summary>
	/// <param name="until">When the server was last known to run. Those who haven't left were there until then.</param>
	public List<(string SteamId, long Seconds)> SecondsHere(string server, IEnumerable<string> steamIds, long since, long until) => Read(db => db.Rows($"""
		SELECT steamId, SUM({_dialect.Larger("0", $"COALESCE(leftAt, @until) - {_dialect.Larger("joinedAt", "@since")}")}) FROM [visits]
		WHERE server = @server AND steamId IN {Among("ids")} AND COALESCE(leftAt, @until) > @since GROUP BY steamId
		""", r => (r.Text(0), r.Number(1)), ("server", server), ("ids", ListOf(steamIds)), ("since", since), ("until", until)));

	/// <summary>The people who were on a server and have played for long enough, those who were there last first.</summary>
	/// <param name="servers">Where their time counts. It is added up.</param>
	public List<string> Played(string server, IEnumerable<string> servers, long seconds, int count) => Read(db => db.Rows($"""
		SELECT here.steamId FROM [players] here JOIN [players] there ON there.steamId = here.steamId AND there.server IN {Among("servers")}
		WHERE here.server = @server GROUP BY here.steamId HAVING SUM(there.seconds) >= @seconds ORDER BY MAX(here.lastSeen) DESC, here.steamId LIMIT @count
		""", r => r.Text(0), ("server", server), ("servers", ListOf(servers)), ("seconds", seconds), ("count", count)));

	/// <summary>How long these people have played on some servers, without the visit that is still going on.</summary>
	public Dictionary<string, long> SecondsPlayed(IEnumerable<string> servers, IEnumerable<string> steamIds) => Read(db => db.Rows($"""
		SELECT steamId, SUM(seconds) FROM [players] WHERE server IN {Among("servers")} AND steamId IN {Among("ids")} GROUP BY steamId
		""", r => (SteamId: r.Text(0), Seconds: r.Number(1)), ("servers", ListOf(servers)), ("ids", ListOf(steamIds)))).ToDictionary(p => p.SteamId, p => p.Seconds);

	/// <summary>Other accounts that used any of this player's computers, the most recent first.</summary>
	public List<OtherAccount> OnSameComputer(string server, string steamId) => Read(db => db.Rows($"""
		WITH mine (computerId) AS (
			SELECT computer FROM [visits] WHERE server = @server AND steamId = @id AND computer IS NOT NULL
			UNION SELECT saved FROM [visits] WHERE server = @server AND steamId = @id AND saved IS NOT NULL),
		others AS (
			SELECT v.id, v.steamId, v.name, v.joinedAt FROM mine {_dialect.ThenJoin} [visits] v ON v.server = @server AND v.computer = mine.computerId
			UNION ALL SELECT v.id, v.steamId, v.name, v.joinedAt FROM mine {_dialect.ThenJoin} [visits] v ON v.server = @server AND v.saved = mine.computerId)
		SELECT steamId, name, joinedAt FROM (
			SELECT steamId, name, joinedAt, ROW_NUMBER() OVER (PARTITION BY steamId ORDER BY joinedAt DESC, id DESC) AS place FROM others WHERE steamId <> @id) newest
		WHERE place = 1 ORDER BY joinedAt DESC, steamId LIMIT 50
		""", r => new OtherAccount(r.Text(0), r.Text(1), r.Number(2)), ("server", server), ("id", steamId)));

	/// <summary>Accounts that used any of this player's computers on other servers, for servers that recognise the same computers.</summary>
	/// <param name="servers">Where to look, also for the player's own computers.</param>
	/// <param name="except">The server whose accounts aren't needed.</param>
	public List<(string Server, OtherAccount Account)> OnSameComputerElsewhere(IEnumerable<string> servers, string except, string steamId) => Read(db => db.Rows($"""
		WITH mine (computerId) AS (
			SELECT sharedComputer FROM [visits] WHERE server IN {Among("servers")} AND steamId = @id AND sharedComputer IS NOT NULL
			UNION SELECT sharedSaved FROM [visits] WHERE server IN {Among("servers")} AND steamId = @id AND sharedSaved IS NOT NULL),
		others AS (
			SELECT v.id, v.server, v.steamId, v.name, v.joinedAt FROM mine {_dialect.ThenJoin} [visits] v ON v.sharedComputer = mine.computerId
			UNION ALL SELECT v.id, v.server, v.steamId, v.name, v.joinedAt FROM mine {_dialect.ThenJoin} [visits] v ON v.sharedSaved = mine.computerId)
		SELECT server, steamId, name, joinedAt FROM (
			SELECT server, steamId, name, joinedAt, ROW_NUMBER() OVER (PARTITION BY server, steamId ORDER BY joinedAt DESC, id DESC) AS place FROM others
			WHERE steamId <> @id AND server <> @except AND server IN {Among("servers")}) newest
		WHERE place = 1 ORDER BY joinedAt DESC, server, steamId LIMIT 50
		""", r => (r.Text(0), new OtherAccount(r.Text(1), r.Text(2), r.Number(3))), ("servers", ListOf(servers)), ("except", except), ("id", steamId)));

	/// <summary>
	/// The computers that these players used on these servers, by the ID that the servers have in common. Someone who was last there before the servers
	/// had one is found through the server's own ID, once anyone plays on that computer there again.
	/// </summary>
	public List<(string SteamId, string Computer, long Last)> ComputersOf(IEnumerable<string> servers, IEnumerable<string> steamIds) => Read(db => db.Rows($"""
		WITH theirs AS {_dialect.Once} (
			SELECT DISTINCT v.steamId, v.server, v.computer, v.saved, v.sharedComputer, v.sharedSaved
			FROM {_dialect.List("@servers", "s")} CROSS JOIN {_dialect.List("@ids", "p")} {_dialect.ThenJoin} [visits] v ON v.server = s.value AND v.steamId = p.value),
		seen AS (
			SELECT t.steamId, v.sharedComputer, v.sharedSaved, v.joinedAt FROM theirs t {_dialect.ThenJoin} [visits] v ON v.server = t.server AND v.computer = t.computer
			UNION ALL SELECT t.steamId, v.sharedComputer, v.sharedSaved, v.joinedAt FROM theirs t {_dialect.ThenJoin} [visits] v ON v.server = t.server AND v.saved = t.saved
			UNION ALL SELECT steamId, sharedComputer, sharedSaved, 0 FROM theirs)
		SELECT steamId, computer, MAX(joinedAt) FROM (
			SELECT steamId, sharedComputer AS computer, joinedAt FROM seen WHERE sharedComputer IS NOT NULL
			UNION ALL SELECT steamId, sharedSaved, joinedAt FROM seen WHERE sharedSaved IS NOT NULL) used
		GROUP BY steamId, computer
		""", r => (r.Text(0), r.Text(1), r.Number(2)), ("servers", ListOf(servers)), ("ids", ListOf(steamIds))));

	/// <summary>Goes up whenever someone's computer is written down, so that a list made from them can be kept until then.</summary>
	public long ComputersEdition => Volatile.Read(ref _computersEdition);
	private long _computersEdition;

	/// <summary>What Steam said about these accounts, for the ones that were looked up.</summary>
	public Dictionary<string, SteamAccount> Accounts(IEnumerable<string> steamIds) =>
		Read(db => db.Rows($"SELECT json FROM [accounts] WHERE steamId IN {Among("ids")}", r => JsonSerializer.Deserialize<SteamAccount>(r.Text(0), Json)!, ("ids", ListOf(steamIds)))).ToDictionary(a => a.SteamId);

	public void SaveAccount(SteamAccount account) =>
		Put("UPDATE [accounts] SET checkedAt = @at, json = @json WHERE steamId = @id", "INSERT INTO [accounts] (steamId, checkedAt, json) VALUES (@id, @at, @json)",
			("id", account.SteamId), ("at", account.CheckedAt), ("json", JsonSerializer.Serialize(account, Json)));

	/// <summary>Remembers what staff were warned about. Returns whether any of it is new.</summary>
	public bool Warned(string server, string steamId, IEnumerable<string> kinds) => Write(db =>
	{
		var known = db.Rows("SELECT kind FROM [warned] WHERE server = @server AND steamId = @id", r => r.Text(0), ("server", server), ("id", steamId)).ToHashSet();
		var added = kinds.Where(known.Add).Select(k => new object?[] { server, steamId, k }).ToList();
		db.Insert("[warned] (server, steamId, kind)", added);
		return added.Count > 0;
	});

	/// <summary>Something that happened in the panel just now.</summary>
	public static AddonEvent LineOf(string type, Actor? actor, Text message, string language, string? steamId = null, string? name = null) =>
		new(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), type, actor, steamId, name, null, null, null, null, null, message.In(language));

	/// <summary>Stores something that happened in the panel. While the database is away, the line is kept in memory and saved later.</summary>
	/// <param name="steamId">The player it is about, if any.</param>
	/// <param name="language">The server's, or null for the panel's own.</param>
	public AddonEvent AddPanelActivity(string server, string type, Actor? actor, Text message, string? steamId = null, string? name = null, string? language = null)
	{
		var e = LineOf(type, actor, message, language ?? Language, steamId, name);
		lock (_lines)
		{
			if (_lines.Count == MostLines) _lines.RemoveAt(0);
			_lines.Add((server, e));
		}
		try { SaveLines(); }
		catch (DatabaseException) { }
		return e;
	}

	private static void AddLines(Session db, IEnumerable<(string Server, AddonEvent Line)> lines) =>
		db.Insert("[activity] (server, at, type, json)", lines.Select(l => new object?[] { l.Server, l.Line.At, l.Line.Type, JsonSerializer.Serialize(l.Line, Json) }));

	/// <summary>Saves the panel's own lines that wait in memory.</summary>
	private void SaveLines()
	{
		lock (_writing)
		{
			(string Server, AddonEvent Line)[] lines;
			lock (_lines) lines = [.. _lines];
			if (lines.Length == 0) return;
			Use(db =>
			{
				AddLines(db, lines);
				return true;
			}, isWrite: true);
			var saved = lines.Select(l => l.Line).ToHashSet<AddonEvent>(ReferenceEqualityComparer.Instance);
			lock (_lines) _lines.RemoveAll(l => saved.Contains(l.Line));
		}
	}

	/// <summary>Makes % and _ in what someone typed mean themselves.</summary>
	private static string Contains(string text) => "%" + StartsWith(text);
	private static string StartsWith(string text) => text.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%";

	/// <summary>
	/// Recent history, newest first. Successful command replies are left out, since the action itself is listed. So are players' computers, which
	/// are listed with their visits, and what players say and do, which is a list of its own.
	/// </summary>
	public List<Activity> FindActivity(ActivityFilter filter)
	{
		var values = new List<(string, object?)> { ("server", filter.Server), ("before", filter.Before), ("count", filter.Count) };
		string With(string name, string value)
		{
			values.Add((name, value));
			return "@" + name;
		}

		var sql = $"SELECT id, json FROM [activity] WHERE server = @server AND id < @before AND {(filter.Logs ? _dialect.IsLog : _dialect.IsNoLog)} AND type NOT IN ('player.computer', 'player.computer.shared') AND NOT (type = 'command.result' AND {_dialect.IsTrue("ok")})";
		if (filter.Types is { } types)
		{
			var one = types.Select((t, i) => t.EndsWith('*') ? $"type LIKE {With("type" + i, StartsWith(t[..^1]))} ESCAPE '!'" : $"type = {With("type" + i, t)}").ToList();
			sql += $" AND ({(one.Count == 0 ? "1 = 0" : string.Join(" OR ", one))})";
		}
		if (filter.NoReportsAbout is { } about) sql += $" AND NOT (type LIKE 'report.%' AND COALESCE({_dialect.Field("steamId")}, '') = {With("about", about)})";
		if (filter.Search?.Trim() is { Length: > 0 } search)
		{
			// Most lines are ruled out by looking for it anywhere in them, which is a lot faster than taking them apart.
			var fields = new[] { "steamId", "name", "reason", "message", "actor.name", "actor.steamId" };
			sql += $" AND {_dialect.IsLike("json", With("anywhere", Contains(JsonSerializer.Serialize(search, Json)[1..^1])))}";
			With("search", Contains(search));
			var hasEmoji = search.Any(char.IsSurrogate);
			sql += $" AND ({string.Join(" OR ", fields.Select(f => hasEmoji && _dialect.RawField(f) is { } raw ? _dialect.IsLike(raw, "@anywhere") : _dialect.IsLike(_dialect.Field(f), "@search")))})";
		}
		return ReadAll(sql + " ORDER BY id DESC LIMIT @count", [.. values]);
	}

	/// <summary>What happened after an event, the oldest first, or the newest ones when there is none.</summary>
	public List<Activity> EventsAfter(string server, IEnumerable<string> types, long? after, int count)
	{
		(string Name, object? Type)[] kinds = [.. types.Select((t, i) => ("type" + i, (object?)t))];
		if (kinds.Length == 0) return [];
		var rows = ReadAll($"""
			SELECT id, json FROM [activity] WHERE server = @server AND id > @after AND type IN ({string.Join(", ", kinds.Select(k => "@" + k.Name))}) ORDER BY id {(after is null ? "DESC" : "ASC")} LIMIT @count
			""", [("server", server), ("after", after ?? 0), ("count", count), .. kinds]);
		if (after is null) rows.Reverse();
		return rows;
	}

	private List<Activity> ReadAll(string sql, (string, object?)[] values)
	{
		SaveLines();
		return Read(db => db.Rows(sql, r =>
		{
			var e = JsonSerializer.Deserialize<AddonEvent>(r.Text(1), Json)!;
			return new Activity(r.Number(0), e.At, e.Type, e.Actor, e.SteamId, e.Name, e.Reason, e.Until, e.Rank, e.Message) { NamesLender = e.Owner is not null };
		}, values));
	}

	/// <summary>People who have played here, most recent first.</summary>
	public List<KnownPlayer> FindPlayers(string server, string? search, int count)
	{
		search = search?.Trim() ?? "";
		return Read(db => db.Rows($"""
			SELECT steamId, name, firstSeen, lastSeen, seconds, visits FROM [players]
			WHERE server = @server {(search == "" ? "" : $"AND ({_dialect.IsLike("name", "@like")} OR steamId = @search)")} ORDER BY lastSeen DESC, steamId LIMIT @count
			""", r => new KnownPlayer(r.Text(0), r.Text(1), r.Number(2), r.Number(3), r.Number(4), r.Number(5)), ("server", server), ("search", search), ("like", Contains(search)), ("count", count)));
	}

	/// <summary>Writes texts so that every database can keep them and look into the JSON again.</summary>
	private sealed class CleanText : JsonConverter<string>
	{
		public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetString();
		public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(Session.Clean(value));
		public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetString()!;
		public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WritePropertyName(Session.Clean(value));
	}
}
