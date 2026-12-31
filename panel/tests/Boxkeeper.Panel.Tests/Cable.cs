using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Boxkeeper.Panel.Tests;

/// <summary>
/// The way to a database server. It can be cut and mended, and be a long one. It has threads of its own, because the panel's calls to the database keep
/// the shared ones busy. On those, the answers that the panel waits for would have to wait for the panel.
/// </summary>
public sealed class Cable : IDisposable
{
	private readonly Uri _to;
	private readonly Lock _lock = new();
	private readonly List<TcpClient> _ends = [];
	private TcpListener? _listener;
	private int _port;

	/// <param name="address">The address of the database.</param>
	public Cable(string address)
	{
		_to = new Uri(address);
		Mend();
	}

	/// <summary>The address of the database at this end.</summary>
	public string Address => new UriBuilder(_to) { Host = "127.0.0.1", Port = _port }.Uri.AbsoluteUri;

	/// <summary>How much later everything arrives at the database.</summary>
	public TimeSpan Delay { get; init; }

	/// <summary>How many connections were made.</summary>
	public int Connections { get; private set; }

	/// <summary>From now on, connections are refused and the open ones are broken, as when a database is stopped.</summary>
	public void Cut()
	{
		lock (_lock)
		{
			_listener?.Stop();
			_listener = null;
			foreach (var end in _ends) end.Close();
			_ends.Clear();
		}
	}

	public void Mend()
	{
		lock (_lock)
		{
			if (_listener is not null) return;
			_listener = new TcpListener(IPAddress.Loopback, _port);
			_listener.Start();
			_port = ((IPEndPoint)_listener.LocalEndpoint).Port;
			var listener = _listener;
			Start(() => Listen(listener));
		}
	}

	private static void Start(Action work) => new Thread(() => work()) { IsBackground = true }.Start();

	private void Listen(TcpListener listener)
	{
		try
		{
			while (true)
			{
				var here = listener.AcceptTcpClient();
				Start(() => Join(listener, here));
			}
		}
		catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { }
	}

	private void Join(TcpListener listener, TcpClient here)
	{
		var there = new TcpClient { NoDelay = true };
		here.NoDelay = true;
		try
		{
			lock (_lock)
			{
				if (_listener != listener) { here.Dispose(); there.Dispose(); return; }
				_ends.Add(here);
				_ends.Add(there);
				Connections++;
			}
			there.Connect(_to.Host, _to.Port > 0 ? _to.Port : _to.Scheme.StartsWith("postgres", StringComparison.Ordinal) ? 5432 : 3306);
			Start(() => Copy(there, here, TimeSpan.Zero));
			Copy(here, there, Delay);
		}
		catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException) { }
		finally { Close(here, there); }
	}

	/// <summary>Passes on what comes from one end until either of them closes, and then closes both. All of it arrives later, and not more slowly.</summary>
	private void Copy(TcpClient from, TcpClient to, TimeSpan delay)
	{
		using var onTheWay = new BlockingCollection<(long Sent, byte[] Data)>();
		var sending = new Thread(() => Quietly(() =>
		{
			foreach (var (sent, data) in onTheWay.GetConsumingEnumerable())
			{
				if (delay - Stopwatch.GetElapsedTime(sent) is var left && left > TimeSpan.Zero) Thread.Sleep(left);
				to.GetStream().Write(data);
			}
		})) { IsBackground = true };
		sending.Start();
		Quietly(() =>
		{
			var some = new byte[64 * 1024];
			while (from.GetStream().Read(some) is > 0 and var count) onTheWay.Add((Stopwatch.GetTimestamp(), some[..count]));
		});
		onTheWay.CompleteAdding();
		sending.Join();
		Close(from, to);
	}

	private static void Quietly(Action work)
	{
		try { work(); }
		catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException) { }
	}

	private void Close(TcpClient one, TcpClient other)
	{
		one.Dispose();
		other.Dispose();
		lock (_lock)
		{
			_ends.Remove(one);
			_ends.Remove(other);
		}
	}

	public void Dispose() => Cut();
}
