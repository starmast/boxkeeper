using System.Data.Common;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Tests;

/// <summary>Only runs where there is a database server for the tests.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class WithDatabaseServerAttribute : FactAttribute
{
	public WithDatabaseServerAttribute()
	{
		if (TestDatabase.IsFile) Skip = "Needs a database server. Run tools/test-linux.sh --database postgres.";
	}
}

/// <summary>
/// An empty database for one test, on the server that BOXKEEPER_TEST_DATABASE is the address of. Its user must be allowed to create databases.
/// Without that, every test uses a file. "tools/test-linux.sh --database postgres" starts a server and sets the address.
/// </summary>
public sealed class TestDatabase : IDisposable
{
	private static readonly string? Server = Environment.GetEnvironmentVariable("BOXKEEPER_TEST_DATABASE") is { Length: > 0 } server ? server : null;

	private readonly string _name = "test_" + Guid.NewGuid().ToString("N");

	public static bool IsFile => Server is null;

	/// <summary>How much later than usual everything arrives at the server, as if it was far away.</summary>
	public static TimeSpan Delay { get; } = TimeSpan.FromMilliseconds(double.TryParse(Environment.GetEnvironmentVariable("BOXKEEPER_TEST_DELAY"), out var delay) ? delay : 0);

	/// <summary>What an owner would enter.</summary>
	public string Address => new UriBuilder(Server!) { Path = _name }.Uri.AbsoluteUri;

	public TestDatabase() => Tell($"CREATE DATABASE {_name}");

	private bool _isGone;

	public void Dispose()
	{
		if (_isGone) return;
		_isGone = true;
		Tell($"DROP DATABASE {_name}{(DatabaseAddress.Parse(Server!).Kind == DatabaseKind.Postgres ? " WITH (FORCE)" : "")}");
	}

	private static void Tell(string sql)
	{
		using var db = Dialect.For(DatabaseAddress.Parse(Server!)).Connect();
		db.Open();
		using var command = db.CreateCommand();
		command.CommandText = sql;
		command.ExecuteNonQuery();
	}

	/// <summary>Does something in a database without the panel noticing.</summary>
	public static T In<T>(DatabaseAddress address, Func<Session, T> work)
	{
		var dialect = Dialect.For(address);
		using var db = dialect.Connect(isShared: false);
		db.Open();
		using var transaction = db.BeginTransaction();
		var result = work(new Session(db, transaction, dialect) { Longest = 0 });
		transaction.Commit();
		return result;
	}

	/// <summary>Opens a file like the panel does.</summary>
	public static Database Open(string file)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(file)!);
		var dialect = Dialect.For(DatabaseAddress.OfFile(file));
		using var db = dialect.Connect();
		db.Open();
		dialect.Prepare(new Session(db, null, dialect));
		return new Database(dialect, null);
	}

	/// <summary>Everything that is in the panel's tables, one line for each row.</summary>
	public static List<string> Rows(DatabaseAddress address) => In(address, db => Tables.All.SelectMany(t =>
	{
		var columns = t.Columns.Select(c => c.Name).ToList();
		return db.Rows($"SELECT {string.Join(", ", columns)} FROM [{t.Name}]", r => $"{t.Name}: {string.Join(" | ", columns.Select((_, i) => r.Value(i) ?? "nothing"))}").Order(StringComparer.Ordinal);
	}).ToList());
}
