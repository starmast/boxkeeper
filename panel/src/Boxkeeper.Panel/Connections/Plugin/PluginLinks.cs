using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Boxkeeper.Panel.Protocol;

namespace Boxkeeper.Panel.Connections.Plugin;

/// <summary>What the panel asks of the plugin. See protocol/README.md.</summary>
public sealed record PluginRequest(long Id, string Do, string Path = "", string? Data = null, IReadOnlyList<string>? Names = null);

public sealed record PluginEntry(string Name, bool Folder, long Size);

public sealed record PluginReply(long Id, string? Data = null, IReadOnlyList<PluginEntry>? Files = null, string? Error = null);

/// <summary>
/// The servers whose compiled plugin has called this panel. The plugin opens the link, because game servers can rarely be
/// reached from outside. After that the panel asks and the plugin answers.
/// </summary>
public sealed class PluginLinks(ILogger<PluginLinks> logger)
{
	private readonly ConcurrentDictionary<string, PluginLink> _links = new();

	public PluginLink? Find(string server) => _links.GetValueOrDefault(server);

	public static string NewKey() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

	public static bool IsKey(string given, string key) =>
		key != "" && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(key)));

	/// <summary>Uses a link until it closes. A newer one for the same server takes its place, because the old one may be dead.</summary>
	public async Task ServeAsync(string server, string game, WebSocket socket, CancellationToken cancel)
	{
		using var link = new PluginLink(game, socket);
		PluginLink? old = null;
		_links.AddOrUpdate(server, link, (_, before) => { old = before; return link; });
		old?.Close();
		logger.LogInformation("The plugin of {Server} connected.", server);
		try { await link.ListenAsync(cancel); }
		finally
		{
			_links.TryRemove(new KeyValuePair<string, PluginLink>(server, link));
			logger.LogInformation("The plugin of {Server} disconnected.", server);
		}
	}

	public void Close(string server) => Find(server)?.Close();
}

/// <summary>One open link to a server's plugin.</summary>
/// <param name="game">The gamemode it runs in, such as "facepunch.sandbox". The plugin only sees that one's data folder.</param>
public sealed class PluginLink(string game, WebSocket socket) : IDisposable
{
	/// <summary>The largest file the plugin sends is 16 MB, which grows by a third on the way.</summary>
	private const int LargestMessage = 24 * 1024 * 1024;
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

	private readonly ConcurrentDictionary<long, TaskCompletionSource<PluginReply>> _waiting = new();
	private readonly SemaphoreSlim _sending = new(1, 1);
	private readonly CancellationTokenSource _closed = new();
	private long _last;

	public string Game => game;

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

	public async Task<PluginReply> AskAsync(PluginRequest request, CancellationToken cancel)
	{
		request = request with { Id = Interlocked.Increment(ref _last) };
		var waiting = _waiting[request.Id] = new TaskCompletionSource<PluginReply>(TaskCreationOptions.RunContinuationsAsynchronously);
		try
		{
			// A message can't be stopped halfway without breaking the link, so whoever gives up doesn't stop it.
			await _sending.WaitAsync(cancel);
			try { await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(request, ProtocolJson.Options), WebSocketMessageType.Text, true, _closed.Token); }
			finally { _sending.Release(); }
			var reply = await waiting.Task.WaitAsync(Patience, cancel);
			return reply.Error is { } error ? throw new ProblemException($"The server's plugin says: {(error.Length > 200 ? error[..200] : error)}") : reply;
		}
		catch (TimeoutException e) { throw new ProblemException($"The server's plugin didn't answer in time.", e); }
		catch (Exception e) when (e is WebSocketException or ObjectDisposedException or InvalidOperationException || (e is OperationCanceledException && !cancel.IsCancellationRequested)) { throw Gone(); }
		finally { _waiting.TryRemove(request.Id, out _); }
	}

	/// <summary>Hands out answers until the link closes.</summary>
	public async Task ListenAsync(CancellationToken cancel)
	{
		using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancel, _closed.Token);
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
	}

	private void Hand(ReadOnlySpan<byte> message)
	{
		try
		{
			if (JsonSerializer.Deserialize<PluginReply>(message, ProtocolJson.Options) is { } reply && _waiting.TryRemove(reply.Id, out var waiting)) waiting.TrySetResult(reply);
		}
		catch (JsonException) { } // Whoever asked runs out of patience.
	}
}
