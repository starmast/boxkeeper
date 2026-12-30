using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Connections.Pterodactyl;

/// <summary>Starts, stops and follows a server through the host's panel. Its console arrives over a WebSocket.</summary>
public sealed class PterodactylPower(HostPanel host, string server, Patience patience, ILogger logger) : IServerPower, IAsyncDisposable
{
	private const string Offline = "offline";
	private const int LongestMessage = 1024 * 1024;

	private readonly CancellationTokenSource _closing = new();
	private readonly Lock _lock = new();
	private Task? _following;
	private string? _state;
	private DateTimeOffset _lookedAt;
	private bool _hasHistory;

	/// <summary>What the host said about the server's use of its computer since that was last asked for.</summary>
	private (double Cpu, int Count, long Memory) _used;

	private string Address(string what) => $"/servers/{Uri.EscapeDataString(server)}/{what}";

	public event Action<string>? Line;
	public event Action? ConsoleBack;

	/// <summary>Never raised. The host notices crashes and starts the server again by itself.</summary>
	public event Action? Crashed { add { } remove { } }

	public bool IsRunning => _state is not (null or Offline);
	public bool SeesEverything => _state is not null;
	public bool HearsConsole { get; private set; }
	public DateTimeOffset? StartedAt { get; private set; }
	public DateTimeOffset? StoppedAt { get; private set; }
	public Text? LastFailure => null;
	public bool NeedsRestart => false;

	private void UseState(string state, TimeSpan? uptime = null)
	{
		lock (_lock)
		{
			if (state == _state) return;
			var now = DateTimeOffset.UtcNow;
			if (state == Offline) StoppedAt = _state is null ? null : now;
			else if (_state is null or Offline) StartedAt = _state is null ? now - (uptime ?? TimeSpan.Zero) : now;
			_state = state;
		}
	}

	/// <summary>Remembers one of the host's reports, which come every second while the console can be followed.</summary>
	private void Note(JsonElement used)
	{
		if (used.ValueKind != JsonValueKind.Object || !used.TryGetProperty("cpu_absolute", out var cpu) || !cpu.TryGetDouble(out var percent)
			|| !used.TryGetProperty("memory_bytes", out var memory) || !memory.TryGetInt64(out var bytes)) return;
		lock (_lock) _used = (_used.Cpu + percent, _used.Count + 1, Math.Max(_used.Memory, bytes));
	}

	public Usage? Measure()
	{
		lock (_lock)
		{
			var used = _used;
			_used = default;
			return used.Count == 0 || !IsRunning ? null : new Usage(used.Cpu / used.Count, used.Memory);
		}
	}

	/// <summary>Asks how the server is doing, unless the WebSocket is already saying so.</summary>
	public async Task LookAsync(CancellationToken cancel)
	{
		if (_state is null || (!HearsConsole && DateTimeOffset.UtcNow - _lookedAt > patience.HostState))
		{
			var stats = await host.GetAsync(Address("resources"), a => a.GetProperty("attributes"), cancel);
			_lookedAt = DateTimeOffset.UtcNow;
			UseState(stats.GetProperty("current_state").GetString()!, TimeSpan.FromMilliseconds(stats.GetProperty("resources").GetProperty("uptime").GetInt64()));
			Note(stats.GetProperty("resources"));
		}
		lock (_lock) _following ??= Task.Run(() => FollowAsync(_closing.Token), CancellationToken.None);
	}

	public async Task StartAsync(CancellationToken cancel)
	{
		if (IsRunning) return;
		await SignalAsync("start", cancel);
		if (!await UntilAsync(() => IsRunning, patience.HostStart, cancel)) throw new ProblemException($"The host didn't start the server. Its own panel may say why.");
	}

	public async Task StopAsync(CancellationToken cancel)
	{
		if (!IsRunning) return;
		await SignalAsync("stop", cancel);
		if (await UntilAsync(() => !IsRunning, patience.HostStop, cancel)) return;

		logger.LogWarning("The server at the host didn't stop in time, so it was ended.");
		await SignalAsync("kill", cancel);
		if (!await UntilAsync(() => !IsRunning, patience.HostStop, cancel)) throw new ProblemException($"The host couldn't stop the server. Look at it in the host's own panel.");
	}

	private Task SignalAsync(string signal, CancellationToken cancel) => host.PostAsync(Address("power"), new { signal }, cancel);

	private async Task<bool> UntilAsync(Func<bool> condition, TimeSpan most, CancellationToken cancel)
	{
		var until = DateTimeOffset.UtcNow + most;
		while (!condition())
		{
			if (DateTimeOffset.UtcNow > until) return false;
			await Task.Delay(TimeSpan.FromMilliseconds(250), cancel);
			await LookAsync(cancel);
		}
		return true;
	}

	public async Task SendAsync(string line, CancellationToken cancel)
	{
		if (!IsRunning) throw new ProblemException($"The server isn't running.");
		try { await host.PostAsync(Address("command"), new { command = line }, cancel); }
		catch (HostRefusedException e) when (e.Status == HttpStatusCode.BadGateway) { throw new ProblemException($"The server isn't running.", e); }
	}

	// The console

	private async Task FollowAsync(CancellationToken cancel)
	{
		for (var failures = 0; !cancel.IsCancellationRequested;)
		{
			try
			{
				await ListenAsync(() => failures = 0, cancel);
			}
			catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
			catch (Exception e) when (e is ProblemException or WebSocketException or HttpRequestException or IOException or JsonException or KeyNotFoundException or InvalidOperationException or UriFormatException or OperationCanceledException)
			{
				logger.LogDebug("Lost the console of a server at a host: {Message}", e.Message);
			}
			finally { HearsConsole = false; }

			failures = Math.Min(failures + 1, 8);
			try { await Task.Delay(patience.HostConsole * Math.Pow(2, failures - 1), cancel); }
			catch (OperationCanceledException) { return; }
		}
	}

	private async Task ListenAsync(Action connected, CancellationToken cancel)
	{
		var (token, address) = await TicketAsync(cancel);
		using var socket = new ClientWebSocket();
		socket.Options.SetRequestHeader("Origin", host.Address.GetLeftPart(UriPartial.Authority)); // The host only answers its own panel's pages.
		socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
		socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);
		using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel))
		{
			limit.CancelAfter(TimeSpan.FromSeconds(20));
			await socket.ConnectAsync(address, limit.Token);
		}
		await TellAsync(socket, "auth", token, cancel);

		while (await HearAsync(socket, cancel) is { } message)
		{
			var text = message.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Array && args.GetArrayLength() > 0 ? args[0].ToString() : "";
			switch (message.GetProperty("event").GetString())
			{
				case "auth success":
					connected();
					var isBack = !HearsConsole; // A new pass is confirmed in the same way.
					HearsConsole = true;
					if (isBack) ConsoleBack?.Invoke();
					if (!_hasHistory) await TellAsync(socket, "send logs", null, cancel);
					_hasHistory = true;
					break;
				case "status":
					UseState(text);
					break;
				case "stats":
					Note(JsonSerializer.Deserialize<JsonElement>(text));
					break;
				case "console output":
					foreach (var line in text.Split('\n')) Line?.Invoke(line);
					break;
				case "token expiring" or "token expired":
					await TellAsync(socket, "auth", (await TicketAsync(cancel)).Token, cancel);
					break;
				case "jwt error":
					return; // Start again with a new ticket.
			}
		}
	}

	/// <summary>A pass that lasts a few minutes, and where to use it.</summary>
	private Task<(string Token, Uri Address)> TicketAsync(CancellationToken cancel) =>
		host.GetAsync(Address("websocket"), a => (a.GetProperty("data").GetProperty("token").GetString()!, new Uri(a.GetProperty("data").GetProperty("socket").GetString()!)), cancel);

	private static async Task TellAsync(ClientWebSocket socket, string what, string? argument, CancellationToken cancel) =>
		await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { @event = what, args = new[] { argument } }), WebSocketMessageType.Text, true, cancel);

	/// <summary>The next message, or null when the host hung up.</summary>
	private static async Task<JsonElement?> HearAsync(ClientWebSocket socket, CancellationToken cancel)
	{
		var buffer = new byte[16 * 1024];
		using var message = new MemoryStream();
		while (true)
		{
			var part = await socket.ReceiveAsync(buffer.AsMemory(), cancel);
			if (part.MessageType == WebSocketMessageType.Close) return null;
			message.Write(buffer, 0, part.Count);
			if (message.Length > LongestMessage) throw new WebSocketException("The host sent a message that is too long.");
			if (part.EndOfMessage) return JsonSerializer.Deserialize<JsonElement>(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
		}
	}

	public async ValueTask DisposeAsync()
	{
		await _closing.CancelAsync();
		if (_following is not null) await _following;
		_closing.Dispose();
	}
}
