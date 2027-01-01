using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Connections.Plugin;

/// <summary>What the panel asks of the plugin. See "Plugin link" in protocol/README.md.</summary>
public sealed record PluginRequest(long Id, string Do, string Path = "", string? Data = null, IReadOnlyList<string>? Names = null);

public sealed record PluginEntry(string Name, bool Folder, long Size);

/// <param name="Do">"push" when nobody asked for this: the server wrote this file just now.</param>
public sealed record PluginReply(long Id, string? Data = null, IReadOnlyList<PluginEntry>? Files = null, string? Error = null, string? Do = null, string? Path = null);

/// <summary>
/// The servers whose compiled plugin has called this panel. The plugin opens the link, because game servers can rarely be
/// reached from outside. After that the panel asks and the plugin answers. A plugin from version 2 on also sends what the addon writes, by itself.
/// </summary>
public sealed class PluginLinks(Patience patience, ILogger<PluginLinks> logger)
{
	/// <summary>The first version that sends files by itself.</summary>
	public const int Live = 2;

	private readonly ConcurrentDictionary<string, PluginLink> _links = new();

	public PluginLink? Find(string server) => _links.GetValueOrDefault(server);

	/// <summary>Raised with a server's ID when it is worth looking at: its link opened or closed, or a new snapshot arrived.</summary>
	public event Action<string>? News;
	public static string NewKey() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

	public static bool IsKey(string given, string key) =>
		key != "" && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(key)));

	/// <summary>
	/// Whether a plugin may not connect, because a newer kind is connected already. A server can have both, and then they would keep taking each
	/// other's place.
	/// </summary>
	public bool IsPassedOver(string server, int version) => GoesFirst(Find(server), version);

	private static bool GoesFirst(PluginLink? there, int version) => version < Live && there is { Version: >= Live };

	/// <summary>
	/// Uses a link until it closes. A later one for the same server takes its place, because the old one may be dead. A plugin that is passed over can
	/// still get here, when the newer kind connected at the same moment. Its link ends at once, and it is told why when it calls again.
	/// </summary>
	/// <param name="version">The version of the plugin.</param>
	public async Task ServeAsync(string server, string game, int version, WebSocket socket, CancellationToken cancel)
	{
		using var link = new PluginLink(game, version, socket, patience.Pushes, () => News?.Invoke(server));
		PluginLink? old = null;
		var used = _links.AddOrUpdate(server, link, (_, there) =>
		{
			old = GoesFirst(there, version) ? null : there;
			return old is null ? there : link;
		});
		if (used != link) return;
		old?.Close();
		logger.LogInformation("The plugin of {Server} connected, version {Version}.", server, version);
		News?.Invoke(server);
		try { await link.ListenAsync(cancel); }
		finally
		{
			_links.TryRemove(new KeyValuePair<string, PluginLink>(server, link));
			logger.LogInformation("The plugin of {Server} disconnected.", server);
			News?.Invoke(server);
		}
	}

	public void Close(string server) => Find(server)?.Close();
}

/// <summary>One open link to a server's plugin.</summary>
/// <param name="game">The gamemode it runs in, such as "facepunch.sandbox". The plugin only sees that one's data folder.</param>
/// <param name="lasts">For how long what the plugin sent counts, after it last sent something.</param>
/// <param name="hasNews">Called when a snapshot arrives. The addon writes that one last, so everything that it mentions has arrived by then.</param>
public sealed class PluginLink(string game, int version, WebSocket socket, TimeSpan lasts, Action hasNews) : IDisposable
{
	private const string Top = "boxkeeper/", Snapshot = Top + "snapshot.msg", Events = Top + "events/";

	/// <summary>What the addon sends by itself, next to the events. Nothing else is taken.</summary>
	private static readonly HashSet<string> Known =
	[
		Snapshot, Top + "about.msg",
		.. new[] { "ranks", "bans", "gags", "mutes", "jails", "history", "reports", "settings" }.Select(list => $"{Top}state/{list}.msg"),
	];

	/// <summary>The newest files with events that are kept. The panel reads each of them soon after it arrives.</summary>
	private const int KeepEvents = 5;

	/// <summary>The plugin sends no larger file by itself, in bytes.</summary>
	private const int LargestPush = 4 * 1024 * 1024;

	/// <summary>The plugin gives up on a panel that is silent for 30 seconds.</summary>
	private static readonly TimeSpan Hello = TimeSpan.FromSeconds(10);

	/// <summary>The largest file the plugin sends is 16 MB, which grows by a third on the way.</summary>
	private const int LargestMessage = 24 * 1024 * 1024;
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

	private readonly ConcurrentDictionary<long, TaskCompletionSource<PluginReply>> _waiting = new();
	private readonly SemaphoreSlim _sending = new(1, 1);
	private readonly CancellationTokenSource _closed = new();
	private readonly ConcurrentDictionary<string, byte[]> _pushed = new();
	private long _last;
	private long _pushedAt;

	public string Game => game;
	public int Version => version;

	/// <summary>
	/// Whether the addon sends its files by itself now. It writes a snapshot every 2 seconds, so when none came for a while, the copies here can't
	/// be trusted any more.
	/// </summary>
	public bool IsLive => Volatile.Read(ref _pushedAt) is not 0 and var at && Stopwatch.GetElapsedTime(at) < lasts;

	/// <summary>Whether the addon sends this file by itself. The path is as the plugin knows it, such as "boxkeeper/snapshot.msg".</summary>
	public static bool IsSent(string path) => Known.Contains(path) || (path.StartsWith(Events, StringComparison.Ordinal) && EventFile.Parse(path[Events.Length..]) is not null);

	/// <summary>The newest copy of a file that the addon sent, or null.</summary>
	public byte[]? Pushed(string path) => IsLive ? _pushed.GetValueOrDefault(path) : null;

	public void Close()
	{
		try { _closed.Cancel(); }
		catch (ObjectDisposedException) { } // It closed by itself just now.
	}

	public void Dispose()
	{
		foreach (var waiting in _waiting.Values) waiting.TrySetException(Gone());
		_closed.Dispose();
	}

	private static ProblemException Gone() => new($"The server's plugin disconnected.");

	/// <param name="most">How long to wait for the answer, if not as long as usual.</param>
	public async Task<PluginReply> AskAsync(PluginRequest request, CancellationToken cancel, TimeSpan? most = null)
	{
		request = request with { Id = Interlocked.Increment(ref _last) };
		var waiting = _waiting[request.Id] = new TaskCompletionSource<PluginReply>(TaskCreationOptions.RunContinuationsAsynchronously);
		try
		{
			// A message can't be stopped halfway without breaking the link, so whoever gives up doesn't stop it.
			await _sending.WaitAsync(cancel);
			try { await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(request, ProtocolJson.Options), WebSocketMessageType.Text, true, _closed.Token); }
			finally { _sending.Release(); }
			var reply = await waiting.Task.WaitAsync(most ?? Patience, cancel);
			return reply.Error is { } error ? throw new ProblemException($"The server's plugin says: {(error.Length > 200 ? error[..200] : error)}") : reply;
		}
		catch (TimeoutException e) { throw new ProblemException($"The server's plugin didn't answer in time.", e); }
		catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException or InvalidOperationException || (e is OperationCanceledException && !cancel.IsCancellationRequested)) { throw Gone(); }
		finally { _waiting.TryRemove(request.Id, out _); }
	}

	/// <summary>Hands out answers until the link closes.</summary>
	public async Task ListenAsync(CancellationToken cancel)
	{
		using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancel, _closed.Token);
		var greeting = version >= PluginLinks.Live ? GreetAsync(ending.Token) : Task.CompletedTask;
		var part = new byte[64 * 1024];
		using var message = new MemoryStream();
		try
		{
			while (true)
			{
				var received = await socket.ReceiveAsync(part, ending.Token);
				if (received.MessageType == WebSocketMessageType.Close) break;
				if (message.Length + received.Count > LargestMessage) break;
				message.Write(part, 0, received.Count);
				if (!received.EndOfMessage) continue;

				Hand(message.GetBuffer().AsSpan(0, (int)message.Length));
				message.SetLength(0);
			}
			using var goodbye = new CancellationTokenSource(TimeSpan.FromSeconds(2));
			await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, goodbye.Token);
		}
		catch (Exception e) when (e is WebSocketException or OperationCanceledException) { }
		finally
		{
			await ending.CancelAsync();
			await greeting;
		}
	}

	/// <summary>Lets the plugin hear something now and then, so that it can tell a quiet panel from one that is gone.</summary>
	private async Task GreetAsync(CancellationToken cancel)
	{
		while (!cancel.IsCancellationRequested)
		{
			try
			{
				await AskAsync(new PluginRequest(0, "hello"), cancel);
				await Task.Delay(Hello, cancel);
			}
			catch (OperationCanceledException) { }
			catch (ProblemException) { await Task.Delay(1000, CancellationToken.None); } // The game may be loading a map. If the link is gone, this ends.
		}
	}

	private void Hand(ReadOnlySpan<byte> message)
	{
		try
		{
			if (JsonSerializer.Deserialize<PluginReply>(message, ProtocolJson.Options) is not { } reply) return;
			if (reply.Do == "push") Take(reply);
			else if (_waiting.TryRemove(reply.Id, out var waiting)) waiting.TrySetResult(reply);
		}
		catch (JsonException) { } // Whoever asked runs out of patience.
	}

	/// <summary>Keeps a file that the addon sent by itself.</summary>
	private void Take(PluginReply sent)
	{
		if (sent.Path is not { } path || !IsSent(path)) return;
		byte[]? contents = null;
		try { contents = sent.Data is null || sent.Data.Length > LargestPush / 3 * 4 + 4 ? null : Convert.FromBase64String(sent.Data); }
		catch (FormatException) { }

		// Without contents it is too large to send along. What is here is old then, so the panel has to fetch it.
		if (contents is null) _pushed.TryRemove(path, out _);
		else _pushed[path] = contents;
		if (path.StartsWith(Events, StringComparison.Ordinal))
			foreach (var old in _pushed.Keys.Where(k => k.StartsWith(Events, StringComparison.Ordinal)).OrderDescending(StringComparer.Ordinal).Skip(KeepEvents)) _pushed.TryRemove(old, out _);
		if (path != Snapshot) return;
		Volatile.Write(ref _pushedAt, Stopwatch.GetTimestamp());
		hasNews();
	}
}
