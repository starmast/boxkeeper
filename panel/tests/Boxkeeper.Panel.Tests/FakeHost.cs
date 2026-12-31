using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Boxkeeper.Panel.Tests;

/// <summary>
/// A game host with a pretend Pterodactyl panel, written after the real one's source code. A folder on this computer is what
/// the customer sees as "/".
/// </summary>
public sealed class FakeHost : IAsyncDisposable
{
	public const string Key = "ptlc_0123456789abcdefghijklmnopqrstuvwxyzABCDEFGH", Server = "1a2b3c4d";

	private readonly string _root;
	private readonly int _port;
	private readonly ConcurrentDictionary<WebSocket, SemaphoreSlim> _listeners = new();
	private WebApplication _app;

	public string Address => $"http://127.0.0.1:{_port}";
	public string AcceptedKey { get; set; } = Key;
	public string State { get; private set; } = "running";
	public DateTimeOffset StartedAt { get; private set; } = DateTimeOffset.UtcNow.AddHours(-1);

	/// <summary>What the host's activity log would show.</summary>
	public ConcurrentQueue<string> Log { get; } = new();
	public ConcurrentQueue<string> Typed { get; } = new();
	public List<string> History { get; } = ["Loading game facepunch.sandbox"];
	public int Tickets => _tickets;
	private int _tickets;

	public bool HasOneServer { get; set; } = true;
	public bool AllowsConsole { get; set; } = true;
	public bool AllowsArchives { get; set; } = true;
	public bool IgnoresStop { get; set; }
	public TimeSpan Ahead { get; set; }
	public long LargestEdit { get; set; } = 4 * 1024 * 1024;

	/// <summary>How many requests are refused because there were too many.</summary>
	public int TooMany { get => _tooMany; set => _tooMany = value; }
	private int _tooMany;

	public Action? Started { get; set; }
	public Action? Stopped { get; set; }

	private FakeHost(string root, int port)
	{
		_root = root;
		_port = port;
		_app = Build();
	}

	public static async Task<FakeHost> StartAsync(string root)
	{
		int port;
		using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
		{
			probe.Start();
			port = ((IPEndPoint)probe.LocalEndpoint).Port;
		}
		var host = new FakeHost(root, port);
		await host._app.StartAsync();
		return host;
	}

	public async Task GoAwayAsync()
	{
		DropConsoles();
		await _app.DisposeAsync();
	}

	public async Task ComeBackAsync()
	{
		_app = Build();
		await _app.StartAsync();
	}

	/// <summary>Breaks the connections of everyone who follows the console. From then on they hear nothing, until they connect again.</summary>
	public void DropConsoles()
	{
		foreach (var socket in _listeners.Keys)
		{
			_listeners.TryRemove(socket, out _);
			socket.Abort();
		}
	}

	public bool IsHeard => !_listeners.IsEmpty;

	private WebApplication Build()
	{
		var builder = WebApplication.CreateSlimBuilder();
		builder.Logging.ClearProviders();
		builder.WebHost.UseUrls(Address);
		var app = builder.Build();
		app.UseWebSockets();
		app.Use(async (context, next) =>
		{
			if (!context.Request.Path.StartsWithSegments("/api/client")) { await next(); return; }
			if (Interlocked.Decrement(ref _tooMany) >= 0) { context.Response.Headers.RetryAfter = "1"; await Refuse(429, "Too Many Attempts.").ExecuteAsync(context); }
			else if (context.Request.Headers.Authorization != "Bearer " + AcceptedKey) await Refuse(401, "Unauthenticated.").ExecuteAsync(context);
			else await next();
		});

		app.MapGet("/api/client", () => Results.Json(new
		{
			@object = "list",
			data = new[] { (Server, "My s&box server"), ("99999999", "Something else") }.Take(HasOneServer ? 1 : 2).Select(s => new { @object = "server", attributes = new { identifier = s.Item1, name = s.Item2, node = "node1" } }),
			meta = new { pagination = new { total = 1, total_pages = 1 } },
		}));

		var server = app.MapGroup("/api/client/servers/" + Server);
		server.MapGet("/resources", () => new { attributes = new { current_state = State, resources = new { uptime = State == "offline" ? 0 : (long)(DateTimeOffset.UtcNow - StartedAt).TotalMilliseconds, memory_bytes = State == "offline" ? 0 : 700, cpu_absolute = State == "offline" ? 0 : 7.5 } } });
		server.MapGet("/websocket", () => AllowsConsole ? Results.Json(new { data = new { token = "ticket" + Interlocked.Increment(ref _tickets), socket = $"ws://127.0.0.1:{_port}/ws" } }) : Refuse(403, "This action is unauthorized."));
		server.MapPost("/command", async (JsonElement body) =>
		{
			if (State == "offline") return Refuse(502, "Server must be online in order to send commands.");
			var line = body.GetProperty("command").GetString()!;
			Log.Enqueue("command " + line);
			Typed.Enqueue(line);
			await SayAsync("Unknown command: " + line);
			return Results.NoContent();
		});
		server.MapPost("/power", async (JsonElement body) =>
		{
			var signal = body.GetProperty("signal").GetString()!;
			Log.Enqueue("power " + signal);
			if (signal == "start") await StartServerAsync();
			else if (signal == "kill" || !IgnoresStop) await StopServerAsync();
			return Results.NoContent();
		});

		server.MapGet("/files/list", (string? directory) =>
		{
			var folder = new DirectoryInfo(Real(directory ?? "/"));
			return folder.Exists ? Results.Json(new { @object = "list", data = folder.EnumerateFileSystemInfos().ToList().Where(f => f.Exists).Select(Describe) }) : Missing();
		});
		server.MapGet("/files/contents", (string file) =>
		{
			Log.Enqueue("read " + file);
			try
			{
				if (!File.Exists(Real(file))) return Missing();
				var contents = File.ReadAllBytes(Real(file));
				return contents.Length > LargestEdit ? Refuse(400, "The file is too large to edit.") : Results.Bytes(contents, "text/plain");
			}
			catch (IOException) { return Missing(); } // Being replaced right now. That only happens on Windows.
		});
		server.MapGet("/files/download", (string file) =>
		{
			Log.Enqueue("download " + file);
			return Results.Json(new { attributes = new { url = $"{Address}/download?file={Uri.EscapeDataString(file)}&token=signed" } });
		});
		app.MapGet("/download", (string file, string token) => token == "signed" ? Results.File(File.ReadAllBytes(Real(file)), "application/octet-stream") : Results.StatusCode(403));
		server.MapPost("/files/write", async (string file, HttpRequest request) =>
		{
			Log.Enqueue("write " + file);
			Directory.CreateDirectory(Path.GetDirectoryName(Real(file))!);
			await using var stream = File.Create(Real(file));
			await request.Body.CopyToAsync(stream);
			return Results.NoContent();
		});
		server.MapPost("/files/delete", (JsonElement body) =>
		{
			Log.Enqueue("delete");
			foreach (var file in body.GetProperty("files").EnumerateArray()) File.Delete(Real(body.GetProperty("root").GetString() + "/" + file.GetString()));
			return Results.NoContent();
		});
		server.MapPost("/files/compress", async (JsonElement body) =>
		{
			if (!AllowsArchives) return Refuse(403, "This action is unauthorized.");
			Log.Enqueue("compress");
			var folder = Real(body.GetProperty("root").GetString()!);
			var wanted = body.GetProperty("files").EnumerateArray().Select(f => f.GetString()!).ToList();
			var archive = Path.Combine(folder, "archive-2026-12-27T000000Z.tar.gz");
			await using (var zip = new GZipStream(File.Create(archive), CompressionLevel.Fastest))
			await using (var tar = new TarWriter(zip))
				foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList())
				{
					var name = Path.GetRelativePath(folder, file).Replace('\\', '/');
					if (!wanted.Any(w => name == w || name.StartsWith(w + "/", StringComparison.Ordinal))) continue;
					try { await tar.WriteEntryAsync(file, name); }
					catch (IOException) { } // Replaced or gone since it was listed.
				}
			return Results.Json(Describe(new FileInfo(archive)));
		});

		app.Map("/ws", ListenAsync);
		return app;
	}

	private string Real(string path)
	{
		var full = Path.GetFullPath(Path.Combine(_root, path.TrimStart('/')));
		return full.StartsWith(Path.GetFullPath(_root), StringComparison.Ordinal) ? full : throw new InvalidOperationException("Outside the server: " + path);
	}

	private object Describe(FileSystemInfo f) => new
	{
		@object = "file_object",
		attributes = new
		{
			name = f.Name, size = f is FileInfo file ? file.Length : 4096, is_file = f is FileInfo, is_symlink = false,
			modified_at = (f.LastWriteTimeUtc + Ahead).ToString("yyyy-MM-ddTHH:mm:ss+00:00"),
		},
	};

	private static IResult Refuse(int status, string detail) => Results.Json(new { errors = new[] { new { code = "HttpException", status = status.ToString(), detail } } }, statusCode: status);

	/// <summary>Pterodactyl 1 calls a missing file an error of the server and logs it. Newer ones say that it wasn't found.</summary>
	public bool IsNewer { get; set; }

	private IResult Missing()
	{
		Log.Enqueue("error");
		return IsNewer
			? Refuse(404, "An error occurred on the remote host: The requested resource was not found on the system.. (request id: x)")
			: Refuse(500, "There was an error while communicating with the machine running this server. This error has been logged, please try again. (code: 500) (request_id: x)");
	}

	public async Task StartServerAsync()
	{
		StartedAt = DateTimeOffset.UtcNow;
		await UseStateAsync("starting");
		Started?.Invoke();
		await UseStateAsync("running");
	}

	public async Task StopServerAsync()
	{
		await UseStateAsync("stopping");
		Stopped?.Invoke();
		await UseStateAsync("offline");
	}

	private Task UseStateAsync(string state)
	{
		State = state;
		return TellAllAsync("status", state);
	}

	public Task SayAsync(string line) => TellAllAsync("console output", line);

	/// <summary>Says how much of its computer the server uses, as a host does every second.</summary>
	public Task UseAsync(double cpu, long memory) => TellAllAsync("stats", JsonSerializer.Serialize(new { memory_bytes = memory, memory_limit_bytes = 1L << 33, cpu_absolute = cpu, uptime = 5000, state = State, disk_bytes = 1 }));

	/// <summary>Tells everyone that their pass runs out soon.</summary>
	public Task ExpireAsync() => TellAllAsync("token expiring");

	private async Task TellAllAsync(string what, params string[] args)
	{
		foreach (var (socket, turn) in _listeners)
		{
			try { await TellAsync(socket, turn, what, args); }
			catch (Exception e) when (e is WebSocketException or InvalidOperationException or OperationCanceledException) { }
		}
	}

	private static async Task TellAsync(WebSocket socket, SemaphoreSlim turn, string what, params string[] args)
	{
		await turn.WaitAsync();
		try { await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { @event = what, args }), WebSocketMessageType.Text, true, CancellationToken.None); }
		finally { turn.Release(); }
	}

	private async Task ListenAsync(HttpContext context)
	{
		if (context.Request.Headers.Origin != Address) { context.Response.StatusCode = 403; return; }
		using var socket = await context.WebSockets.AcceptWebSocketAsync();
		using var turn = new SemaphoreSlim(1, 1);
		var buffer = new byte[4096];
		try
		{
			while (await socket.ReceiveAsync(buffer, CancellationToken.None) is { MessageType: WebSocketMessageType.Text } part)
			{
				var message = JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, part.Count));
				switch (message.GetProperty("event").GetString())
				{
					case "auth" when message.GetProperty("args")[0].GetString() == "ticket" + Tickets:
						_listeners[socket] = turn;
						await TellAsync(socket, turn, "auth success");
						await TellAsync(socket, turn, "status", State);
						break;
					case "auth":
						await TellAsync(socket, turn, "jwt error", "invalid token");
						break;
					case "send logs" when State != "offline":
						foreach (var line in History) await TellAsync(socket, turn, "console output", line);
						break;
				}
			}
		}
		catch (WebSocketException) { }
		finally { _listeners.TryRemove(socket, out _); }
	}

	public async ValueTask DisposeAsync() => await GoAwayAsync();
}
