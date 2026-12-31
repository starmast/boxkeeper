using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Security.Authentication;
using System.Text.RegularExpressions;

namespace Boxkeeper.Panel.Storage;

/// <summary>
/// Opens the panel's database when the panel starts. It waits for a server that isn't there yet, keeps other panels away, and brings the data along when
/// the owner chose another place for it.
/// <para>
/// The data is copied in one piece or not at all, and where it was, it stays. So whatever happens in between, the next start can begin again.
/// </para>
/// </summary>
/// <param name="data">The panel's data folder.</param>
/// <param name="say">Writes a line for whoever started the panel.</param>
/// <param name="stop">When the panel should close instead.</param>
public sealed partial class DatabaseOpening(string data, Action<string> say, CancellationToken stop = default)
{
	/// <summary>In both places: which move the data was part of.</summary>
	private const string Move = "moved.id";

	/// <summary>In the new place: where the data came from, and whether the old place still has to hear that it was moved.</summary>
	private const string From = "moved.from", IsOpen = "moved.open";

	/// <summary>In the old place, if that is a server: where the data went.</summary>
	private const string To = "moved.to";

	/// <summary>How long to wait for a server that can't be reached, such as one that starts together with the panel.</summary>
	public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(1);

	/// <summary>How long to wait for another panel. If the panel's computer broke down, the database only notices after a minute.</summary>
	public TimeSpan PatienceWithOthers { get; init; } = TimeSpan.FromSeconds(75);

	/// <summary>The panel's own file, which it uses unless the owner chose something else.</summary>
	private readonly string _file = Path.Combine(data, "boxkeeper.db");

	/// <summary>What that is called after its contents were moved.</summary>
	private readonly string _moved = Path.Combine(data, "boxkeeper-moved.db");

	/// <summary>Is there while the data is in a server, so that the panel doesn't come up with old bans, or empty, if the address gets lost.</summary>
	private readonly string _note = Path.Combine(data, "external-database.txt");

	/// <param name="chosen">The server that the owner chose, or null for the panel's own file.</param>
	/// <param name="from">Another server to bring the data from.</param>
	public Database Open(DatabaseAddress? chosen, DatabaseAddress? from = null)
	{
		if (chosen is null && from is null && File.Exists(_note))
			throw new DatabaseRefusedException(
				"The panel's data is in a database server, but the address of that is missing. Give it with BOXKEEPER_Database, or in the file database.txt in the data folder. To bring the data back into the data folder instead, start the panel with --CopyFrom and the address.");

		var to = chosen ?? DatabaseAddress.OfFile(_file);
		if (from?.Name == to.Name) from = null;
		var source = from ?? (chosen is not null && File.Exists(_file) ? DatabaseAddress.OfFile(_file) : null);
		using var target = Reach(to);
		if (source is not null) Bring(source, target, isAsked: from is not null);
		if (target.Setting(To) is { } place)
			throw new DatabaseRefusedException($"The data in this database is old, because it was moved to {place}. Use the address of that one. The guide on databases says how to go back to the old data.");

		if (chosen is not null) LeaveNote(target);
		else File.Delete(_note);
		return target.ToDatabase();
	}

	private void LeaveNote(Place target) => File.WriteAllText(_note, $"""
		The panel's data is in a database server: {target}. It isn't in this folder.
		While this file is here, the panel doesn't start without the address of a database. Otherwise it could come up with old bans, or empty.

		""");

	/// <summary>Brings the data to its new place, unless that was done before.</summary>
	private void Bring(DatabaseAddress address, Place target, bool isAsked)
	{
		var isSetUp = target.IsSetUp;
		if (isAsked && isSetUp && target.Setting(From) == address.Name && target.Setting(IsOpen) is null)
		{
			say("The data was copied at an earlier start, so --CopyFrom isn't needed any more.");
			return;
		}

		var source = Reach(address);
		try
		{
			if (!source.IsSetUp)
			{
				if (isAsked && !isSetUp) throw new DatabaseRefusedException($"There is no data of a panel in {source}, so there is nothing to copy.");
				return; // A file from a start that nothing came of.
			}
			if (isAsked && source.Setting(To) is { } place && !(isSetUp && target.Setting(Move) == source.Setting(Move)))
				throw new DatabaseRefusedException($"The data in {source} is old, because it was moved to {place}. Copy it from there. The guide on databases says how to go back to the old data.");
			if (!isSetUp) Copy(source, target);
			else if (target.Setting(To) is { } next) throw new DatabaseRefusedException($"The data in {target} is old, because it was moved to {next}. To bring newer data here, empty it first.");
			else if (target.Setting(From) != address.Name || target.Setting(Move) is not { } move || move != source.Setting(Move))
			{
				throw new DatabaseRefusedException(isAsked
					? $"There is already data of a panel in {target}, so nothing was copied. Empty it first, or start without --CopyFrom to go on with what is in there."
					: $"There is data of a panel in {target}, and also in the file {_file}. To go on with what is in the database, move that file somewhere else. To go on with the file, empty the database first.");
			}

			// From here on, the new place counts. If this ends in between, the next start does the rest.
			if (address.Kind != DatabaseKind.File)
			{
				source.Set(To, target.ToString());
				target.Set(IsOpen, null);
				return;
			}
			LeaveNote(target);
			source.Session().Text("PRAGMA wal_checkpoint(TRUNCATE)");
		}
		finally { source.Dispose(); }
		PutAway();
	}

	/// <summary>Gives the panel's file another name, now that something else counts.</summary>
	private void PutAway()
	{
		try
		{
			foreach (var part in new[] { "-wal", "-shm" })
			{
				File.Delete(_moved + part);
				File.Delete(_file + part); // Empty by now.
			}
			File.Move(_file, _moved, overwrite: true);

			// If a new version of the panel didn't start, this would come back as the panel's file.
			File.Delete(Path.Combine(data, "before-update.db"));
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException)
		{
			throw new DatabaseRefusedException($"The panel's data is in the database now, but the old file couldn't be renamed: {e.Message} Close what is using {_file} and start the panel again.");
		}
	}

	private void Copy(Place source, Place target)
	{
		say($"Copying the panel's data from {source} to {target}. The old data stays where it is.");
		try
		{
			source.Set(Move, Guid.NewGuid().ToString("N"));

			// So that no number is used twice. Programs that use the panel's API remember those. Not every database can do this as part of something larger.
			foreach (var table in Tables.All.Where(t => t.HasId)) target.Dialect.StartIdsAfter(target.Session(), table, source.Dialect.LastId(source.Session(), table));

			using var reading = source.Connection.BeginTransaction(IsolationLevel.RepeatableRead);
			using var writing = target.Connection.BeginTransaction(IsolationLevel.ReadCommitted);
			var (from, to) = (source.Session(reading), target.Session(writing));
			var total = Tables.All.Sum(t => Count(from, t));
			var (done, leftOut) = (0L, 0L);
			var said = Stopwatch.StartNew();
			foreach (var table in Tables.All) to.Execute($"DELETE FROM [{table.Name}]");
			foreach (var table in Tables.All)
			{
				var columns = string.Join(", ", table.Columns.Select(c => c.Name));
				var before = leftOut;
				to.Insert($"[{table.Name}] ({columns})", from.Each($"SELECT {columns} FROM [{table.Name}]{(table.HasId ? " ORDER BY id" : "")}", row =>
				{
					stop.ThrowIfCancellationRequested();
					done++;
					if (said.Elapsed.TotalSeconds >= 3)
					{
						say(string.Create(CultureInfo.InvariantCulture, $"Copied {done:N0} of {total:N0} rows."));
						said.Restart();
					}
					var values = Fit(table, row);
					if (values is null) leftOut++;
					return values;
				}).OfType<object?[]>());

				var (there, here) = (Count(from, table) - (leftOut - before), Count(to, table));
				if (there != here) throw new DatabaseRefusedException($"Something went wrong while copying: {here} of {there} rows arrived in {table.Name}. Nothing was changed.");
			}
			Set(to, From, source.Dialect.Address.Name);
			Set(to, IsOpen, source.Dialect.IsServer ? "yes" : null);
			writing.Commit();
			target.Dialect.Count(target.Session());
			say(string.Create(CultureInfo.InvariantCulture, $"Copied all {done:N0} rows.{(leftOut == 0 ? "" : $" {leftOut:N0} of them were left out, because no real server or player has names like that.")}"));
		}
		catch (Exception e) when (e is DbException || source.Dialect.IsAway(e) || target.Dialect.IsAway(e))
		{
			throw new DatabaseRefusedException($"The panel's data couldn't be copied: {Dialect.Reason(e)} Nothing was changed. The next start tries again.") { IsAway = source.Dialect.IsAway(e) || target.Dialect.IsAway(e) };
		}
	}

	private static long Count(Session db, Table table) => db.Number($"SELECT COUNT(*) FROM [{table.Name}]")!.Value;

	/// <summary>A NUL in a line of JSON. A database server can't read the line then.</summary>
	[GeneratedRegex(@"(?<!\\)((?:\\\\)*)\\u0000")]
	private static partial Regex Nul { get; }

	/// <summary>
	/// A row as every database takes it. A file accepts anything, also what a server made up to do harm. Null when the row can't be told from others
	/// after that, so it is left out.
	/// </summary>
	private static object?[]? Fit(Table table, Row row)
	{
		var values = new object?[table.Columns.Length];
		for (var i = 0; i < values.Length; i++)
		{
			var column = table.Columns[i];
			values[i] = column.Kind switch
			{
				ColumnKind.Real => row.RealOrNull(i),
				ColumnKind.Text => row.TextOrNull(i),
				_ => row.NumberOrNull(i),
			};
			if (values[i] is not string text) continue;
			var fit = column.Longest is { } longest ? Session.Cut(Session.Clean(text), longest) : text.Contains("\\u0000", StringComparison.Ordinal) ? Nul.Replace(text, "$1") : text;
			if (fit != text && table.IsUnique(column)) return null;
			values[i] = fit;
		}
		return values;
	}

	private static void Set(Session db, string key, string? value)
	{
		db.Execute("DELETE FROM [settings] WHERE \"key\" = @key", ("key", key));
		if (value is not null) db.Execute("INSERT INTO [settings] (\"key\", value) VALUES (@key, @value)", ("key", key), ("value", value));
	}

	/// <summary>Connects to a database, and makes sure that the panel's tables are there and nobody else is using them.</summary>
	private Place Reach(DatabaseAddress address)
	{
		if (address.Kind == DatabaseKind.File) Directory.CreateDirectory(Path.GetDirectoryName(address.Place)!);
		var dialect = Dialect.For(address);
		var guard = dialect.IsServer ? new DatabaseGuard(dialect) : null;
		DbConnection? connection = null;
		var (waited, isTold) = (Stopwatch.StartNew(), false);
		try
		{
			while (true)
			{
				try
				{
					guard?.Hold();
					connection = dialect.Connect(isShared: false);
					connection.Open();
					dialect.Prepare(new Session(connection, null, dialect) { Longest = 0 });
					return new Place(dialect, guard, connection);
				}
				catch (DatabaseTakenException)
				{
					if (waited.Elapsed >= PatienceWithOthers) throw new DatabaseRefusedException($"Another panel is using the database on {address.Place}. Every panel needs a database of its own.");
					if (!isTold) say($"Another panel is using the database on {address.Place}. This one waits a moment, in case the other one is only just closing.");
				}
				catch (Exception e) when (dialect.IsServer && dialect.IsAway(e) && !dialect.IsLockedOut(e))
				{
					if (waited.Elapsed >= Patience) throw new DatabaseRefusedException($"The panel can't reach the database on {address.Place}: {Dialect.Reason(e)}") { IsAway = true };
					if (!isTold) say($"The panel can't reach the database on {address.Place} yet, and waits a moment for it: {Dialect.Reason(e)}");
				}
				catch (Exception e) when (dialect.IsServer && (e is DbException || dialect.IsAway(e)))
				{
					throw new DatabaseRefusedException(e.InnerException is AuthenticationException
						? $"The panel can't trust the certificate of the database on {address.Place}, so it doesn't connect. Either that isn't the right computer, or the certificate comes from an authority that this one doesn't know. The guide on databases says how to add that."
						: dialect.IsLockedOut(e)
						? $"The database on {address.Place} doesn't let the panel in, or not do everything it has to: {Dialect.Reason(e)} The panel needs a user that may do everything in this one database."
						: $"The panel can't set up its tables in the database on {address.Place}: {Dialect.Reason(e)}");
				}
				isTold = true;
				connection?.Dispose();
				connection = null;
				if (stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(1))) throw new OperationCanceledException(stop);
			}
		}
		catch
		{
			connection?.Dispose();
			guard?.Dispose();
			throw;
		}
	}

	/// <summary>A database that is open, with the panel's tables in it.</summary>
	private sealed class Place(Dialect dialect, DatabaseGuard? guard, DbConnection connection) : IDisposable
	{
		private bool _isKept;

		public Dialect Dialect => dialect;
		public DbConnection Connection => connection;

		public Session Session(DbTransaction? transaction = null) => new(connection, transaction, dialect) { Longest = 0 };

		/// <summary>Whether a panel was set up in here. Starting one is not enough.</summary>
		public bool IsSetUp => Session().Number("SELECT COUNT(*) FROM [settings] WHERE \"key\" IN ('password', 'owners')") > 0 || Session().Number("SELECT COUNT(*) FROM [servers]") > 0;

		public string? Setting(string key) => Session().Text("SELECT value FROM [settings] WHERE \"key\" = @key", ("key", key));

		public void Set(string key, string? value) => DatabaseOpening.Set(Session(), key, value);

		public Database ToDatabase()
		{
			guard?.Claim();
			var database = new Database(dialect, guard);
			_isKept = true;
			return database;
		}

		/// <summary>What people read, such as "PostgreSQL 18.1 on db.example.com".</summary>
		public override string ToString() => dialect.IsServer ? $"{dialect.Product} on {dialect.Address.Place}" : "the panel's data folder";

		public void Dispose()
		{
			connection.Dispose();
			if (!_isKept) guard?.Dispose();
		}
	}
}
