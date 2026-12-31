using System.Data.Common;
using System.Runtime.ExceptionServices;

namespace Boxkeeper.Panel.Storage;

/// <summary>Another panel uses the database, or did in the meantime.</summary>
public sealed class DatabaseTakenException(string message) : Exception(message);

/// <summary>
/// Keeps other panels away from a database server. Two of them would undo each other's work, because each one has part of the data in memory.
/// <para>
/// It holds a lock that lasts as long as one connection. The database ends that when it hasn't heard from the panel for a minute, so this says something
/// more often than that. When the connection broke, it takes the lock again before anything else is done.
/// </para>
/// </summary>
public sealed class DatabaseGuard : IDisposable
{
	/// <summary>The setting with a word that every start of a panel makes up, so that it can tell whether another one was here.</summary>
	public const string Holder = "database.holder";

	/// <summary>How long the others go by a failure instead of trying themselves, in milliseconds.</summary>
	private const int Same = 1000;

	private readonly Dialect _dialect;
	private readonly Lock _lock = new();
	private readonly Timer _timer;
	private readonly string _word = Guid.NewGuid().ToString("N");
	private DbConnection? _connection;
	private Exception? _failure;
	private long _failedAt;
	private bool _hasClaimed, _isOver;
	private volatile bool _isSure;

	public DatabaseGuard(Dialect dialect, TimeSpan? pace = null)
	{
		_dialect = dialect;
		var every = pace ?? TimeSpan.FromSeconds(15);
		_timer = new Timer(_ => Say(), null, every, every);
	}

	private Session Session(DbConnection connection) => new(connection, null, _dialect) { Longest = 5 };

	/// <summary>Makes sure that this panel has the database to itself. Throws when it can't be reached, or when another panel has it.</summary>
	public void Hold()
	{
		if (_isSure) return;
		lock (_lock)
		{
			if (_isSure) return;
			if (_isOver) throw new DatabaseTakenException("Another panel has used it in the meantime. Only one can, so close one of them for good, and then start this one again.");
			if (_failure is not null && Environment.TickCount64 - _failedAt < Same) ExceptionDispatchInfo.Throw(_failure);
			try
			{
				if (_connection is null || !IsAlive(_connection)) Take();
				(_isSure, _failure) = (true, null);
			}
			catch (Exception e)
			{
				(_failure, _failedAt) = (e, Environment.TickCount64);
				throw;
			}
		}
	}

	private void Take()
	{
		LetGo();
		var connection = _dialect.Connect(isShared: false);
		try
		{
			connection.Open();
			if (!_dialect.Lock(Session(connection))) throw new DatabaseTakenException("Another panel is using it.");

			// What this panel has in memory doesn't count any more if another one was here.
			if (_hasClaimed && Session(connection).Text("SELECT value FROM [settings] WHERE \"key\" = @key", ("key", Holder)) is { } word && word != _word)
			{
				_isOver = true;
				throw new DatabaseTakenException("Another panel has used it in the meantime. Only one can, so close one of them for good, and then start this one again.");
			}
			_connection = connection;
		}
		catch
		{
			connection.Dispose();
			throw;
		}
	}

	/// <summary>Leaves this panel's word in the database, before the panel reads anything.</summary>
	public void Claim()
	{
		Hold();
		lock (_lock)
		{
			Session(_connection!).Put("UPDATE [settings] SET value = @value WHERE \"key\" = @key", "INSERT INTO [settings] (\"key\", value) VALUES (@key, @value)", ("key", Holder), ("value", _word));
			_hasClaimed = true;
		}
	}

	/// <summary>Something went wrong with the database, so the lock may be gone too.</summary>
	public void Doubt() => _isSure = false;

	private void Say()
	{
		if (!_lock.TryEnter()) return;
		try
		{
			if (_connection is not null && !IsAlive(_connection)) LetGo();
		}
		finally { _lock.Exit(); }
	}

	private bool IsAlive(DbConnection connection)
	{
		try { return Session(connection).Number("SELECT 1") == 1; }
		catch (Exception e) when (e is DbException or InvalidOperationException || _dialect.IsAway(e)) { return false; }
	}

	private void LetGo()
	{
		_isSure = false;
		_connection?.Dispose();
		_connection = null;
	}

	/// <summary>Lets go of the database for good, so that the next panel doesn't have to wait.</summary>
	public void Dispose()
	{
		_timer.Dispose();
		lock (_lock)
		{
			_isOver = true;
			LetGo();
		}
	}
}
