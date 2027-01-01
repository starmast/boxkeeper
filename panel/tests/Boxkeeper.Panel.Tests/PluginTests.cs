using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using FakeServer;
using Microsoft.Extensions.DependencyInjection;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>Servers that call the panel with the compiled plugin.</summary>
public sealed class PluginTests : IDisposable
{
	private readonly PanelFixture _panel = new() { PublicUrl = "https://panel.example.com" };

	public void Dispose() => _panel.Dispose();

	private static async Task<JsonElement> GetAsync(HttpClient browser, string path) => await browser.GetFromJsonAsync<JsonElement>(path);

	private async Task<HttpClient> SetUpAsync()
	{
		_panel.Addon.Start();
		var browser = _panel.Browser();
		(await browser.PostAsJsonAsync("/api/setup", _panel.SetupBody())).EnsureSuccessStatusCode();
		(await browser.PostAsJsonAsync("/api/servers", new { name = "Far away", host = new { kind = "plugin" } })).EnsureSuccessStatusCode();
		return browser;
	}

	/// <summary>What an owner unpacks on the server.</summary>
	private static async Task<(string Address, string Key)> NewKeyAsync(HttpClient browser)
	{
		using var zip = new ZipArchive(await (await browser.PostAsync(One + "/plugin", null)).EnsureSuccessStatusCode().Content.ReadAsStreamAsync());
		Assert.Equal(["data/facepunch/sandbox/boxkeeper/link.json", "mounts/boxkeeper/Code/BoxkeeperSocket.cs", "mounts/boxkeeper/boxkeeper.sbproj", "mounts/boxkeeper/version.txt"],
			zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
		using var file = zip.GetEntry("data/facepunch/sandbox/boxkeeper/link.json")!.Open();
		var settings = await JsonSerializer.DeserializeAsync<JsonElement>(file);
		return (settings.GetProperty("address").GetString()!, settings.GetProperty("key").GetString()!);
	}

	private Task<FakePlugin> ConnectAsync(string key, string game = "facepunch.sandbox") => _panel.ConnectPluginAsync(key, game);

	[Fact]
	public async Task A_server_calls_the_panel_and_is_managed()
	{
		var browser = await SetUpAsync();
		Assert.Equal(ServerStatus.Unreachable, _panel.Game.Status);
		var (address, key) = await NewKeyAsync(browser);
		Assert.Equal("wss://panel.example.com/api/link", address);

		using (var plugin = await ConnectAsync(key))
		{
			await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.Game.About is not null);
			var server = await GetAsync(browser, One);
			Assert.Equal(("plugin", false), (server.GetProperty("kind").GetString(), server.GetProperty("canPower").GetBoolean()));

			var response = await CommandAsync(browser, "ban", new { steamId = Player, minutes = 60, reason = "Zoë 🎮" });
			Assert.Equal((HttpStatusCode.OK, "Banned Pat."), (response.StatusCode, await MessageOf(response)));
			await Eventually(() => _panel.Game.Bans!.Entries.Any(b => b.Reason == "Zoë 🎮"));
		}

		// The server ends, and comes back.
		await Eventually(() => _panel.Game.Status == ServerStatus.Unreachable);
		Assert.Contains("isn't connected", _panel.Game.Trouble?.ToString(), StringComparison.Ordinal);
		using var again = await ConnectAsync(key);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
	}

	/// <summary>Then the panel uses the server's files. It only does that for problems that it knows.</summary>
	[Fact]
	public async Task A_link_that_breaks_while_the_panel_asks_is_gone()
	{
		using var link = new PluginLink("facepunch.sandbox", PluginLinks.Live, new BrokenSocket(), TimeSpan.FromSeconds(1), () => { });
		var problem = await Assert.ThrowsAsync<ProblemException>(() => link.AskAsync(new PluginRequest(0, "write"), CancellationToken.None));
		Assert.Contains("disconnected", problem.Text.ToString(), StringComparison.Ordinal);
	}

	/// <summary>Fails like the sockets of ASP.NET's test server do when the other end is gone.</summary>
	private sealed class BrokenSocket : WebSocket
	{
		public override WebSocketCloseStatus? CloseStatus => null;
		public override string? CloseStatusDescription => null;
		public override WebSocketState State => WebSocketState.Open;
		public override string? SubProtocol => null;
		public override void Abort() { }
		public override void Dispose() { }
		public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken cancel) => throw new IOException();
		public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken cancel) => throw new IOException();
		public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancel) => throw new IOException();
		public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool isEnd, CancellationToken cancel) => throw new IOException();
	}

	[Fact]
	public async Task Nothing_is_lost_while_the_link_is_down()
	{
		var browser = await SetUpAsync();
		var (_, key) = await NewKeyAsync(browser);
		using (await ConnectAsync(key)) await Eventually(() => _panel.Joins().Count == 1); // Pat, who is there from the start.
		await Eventually(() => _panel.Game.Status == ServerStatus.Unreachable);
		var (addon, joined) = _panel.LiveOnWithoutPanel();
		using (addon)
		{
			// The link breaks again while the panel is catching up.
			using (await ConnectAsync(key)) await Eventually(() => _panel.Joins().Count > 300);
			using var again = await ConnectAsync(key);
			await Eventually(() => _panel.Joins().Count >= joined.Count + 1, 30);
			Assert.Equal(joined, _panel.Joins().Skip(1));
			await Eventually(() => _panel.Game.Bans!.Entries.Count == 1 && _panel.Game.Status == ServerStatus.Online);
		}
	}

	[Fact]
	public async Task Sends_what_was_waiting_once_the_link_is_there()
	{
		var browser = await SetUpAsync();
		var (_, key) = await NewKeyAsync(browser);
		using (await ConnectAsync(key)) await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.Game.About is not null);
		await Eventually(() => _panel.Game.Trouble is not null);
		_panel.Addon.Version = 2;
		Assert.Equal(HttpStatusCode.Accepted, (await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 })).StatusCode);

		// Something from more than a week ago
		var old = _panel.Game.Held[0];
		var tooLate = old.Command with { Id = "0123456789", Expires = 1, Args = new CommandArgs(Mod, "Moe") };
		_panel.Services.GetRequiredService<Database>().Hold("s001", new HeldCommand(old.File, tooLate));

		// The addon was updated in the meantime, and the panel wasn't. It would refuse everything now.
		await Eventually(() => Frame.VersionOf(File.ReadAllBytes(Path.Combine(_panel.AddonFolder, "snapshot.msg"))) == 2);
		using var again = await ConnectAsync(key);
		await Eventually(() => _panel.Game.Status == ServerStatus.Outdated);
		await Task.Delay(300);
		Assert.Equal(2, _panel.Game.Held.Count);

		_panel.Addon.Version = Frame.Version;
		await Eventually(() => _panel.Game.Held.Count == 0 && _panel.Addon.Bans.Count == 1);
		Assert.Equal(Player, _panel.Addon.Received.Single().Args.SteamId);
		Assert.Contains("so this wasn't done: Ban Moe.", await browser.GetStringAsync(One + "/activity"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task Does_not_keep_what_the_server_will_not_take()
	{
		var browser = await SetUpAsync();
		var (_, key) = await NewKeyAsync(browser);
		using var plugin = await ConnectAsync(key);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.Game.About is not null);
		plugin.Instead = r => r.Do == "write" ? $$"""{"id":{{r.Id}},"error":"Disk full"}""" : null;
		var response = await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 });
		Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
		Assert.Contains("Disk full", await MessageOf(response), StringComparison.Ordinal);
		Assert.Empty(_panel.Game.Held);
		Assert.Equal(ServerStatus.Online, _panel.Game.Status);

		// The link breaks at just that moment.
		plugin.Instead = r => { if (r.Do == "write") plugin.Dispose(); return null; };
		Assert.Equal(HttpStatusCode.Accepted, (await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 })).StatusCode);
		Assert.Single(_panel.Game.Held);
		using var again = await ConnectAsync(key);
		await Eventually(() => _panel.Game.Held.Count == 0 && _panel.Game.Bans!.Entries.Count == 1);
	}

	[Fact]
	public async Task Only_the_newest_key_works()
	{
		var browser = await SetUpAsync();
		var (_, old) = await NewKeyAsync(browser);
		using var plugin = await ConnectAsync(old);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);

		var (_, key) = await NewKeyAsync(browser);
		await Eventually(() => plugin.IsClosed);
		foreach (var wrong in new[] { old, "", "nonsense", key[..^1] }) await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(wrong));
		await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(key, game: "../../etc"));
		using var again = await ConnectAsync(key);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);

		// Signing in doesn't open this door, and the key isn't shown anywhere.
		Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/link")).StatusCode);
		Assert.DoesNotContain(key, await browser.GetStringAsync(One + "/config"), StringComparison.Ordinal);
		Assert.DoesNotContain(key, await browser.GetStringAsync(One), StringComparison.Ordinal);
	}

	[Fact]
	public async Task Backs_up_but_leaves_out_the_key()
	{
		var browser = await SetUpAsync();
		var (_, key) = await NewKeyAsync(browser);
		File.WriteAllText(Path.Combine(_panel.AddonFolder, "link.json"), key);
		var saves = Directory.CreateDirectory(Path.Combine(_panel.AddonFolder, "..", "saves"));
		File.WriteAllText(Path.Combine(saves.FullName, "castle.json"), "one");
		using var plugin = await ConnectAsync(key);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);

		(await browser.PostAsync(One + "/backups", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null && GetAsync(browser, One + "/backups").Result.GetArrayLength() == 1);
		var name = (await GetAsync(browser, One + "/backups"))[0].GetProperty("name").GetString();
		using var zip = new System.IO.Compression.ZipArchive(await browser.GetStreamAsync($"{One}/backups/{name}"));
		Assert.NotNull(zip.GetEntry("data/facepunch/sandbox/saves/castle.json"));
		Assert.NotNull(zip.GetEntry("data/facepunch/sandbox/boxkeeper/state/bans.msg"));
		Assert.DoesNotContain(zip.Entries, e => e.FullName.EndsWith("link.json", StringComparison.Ordinal));

		var restore = await browser.PostAsync($"{One}/backups/{name}/restore", null);
		Assert.Equal(HttpStatusCode.Conflict, restore.StatusCode);
		Assert.Contains("only works while the server runs", await MessageOf(restore), StringComparison.Ordinal);
	}

	[Fact]
	public async Task Survives_a_plugin_that_misbehaves()
	{
		var browser = await SetUpAsync();
		var (_, key) = await NewKeyAsync(browser);
		using var plugin = await ConnectAsync(key);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		foreach (var bad in new Func<PluginRequest, string>[]
		{
			_ => "not json", r => $$"""{"id":{{r.Id}},"data":"***"}""", r => $$"""{"id":{{r.Id}},"error":"Disk full"}""", _ => """{"id":-5}""",
			r => $$"""{"id":{{r.Id}},"files":[{"name":"../../x","size":1},{"name":null}]}""",
		})
		{
			plugin.Instead = bad;
			await Task.Delay(200);
			Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(One)).StatusCode);
		}
		plugin.Instead = null;
		await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.Game.Trouble is null, 25);
	}

	[Fact]
	public async Task The_panel_hands_out_the_plugin()
	{
		var browser = await SetUpAsync();
		using (var zip = new ZipArchive(await (await browser.PostAsync(One + "/plugin", null)).Content.ReadAsStreamAsync()))
		using (var code = new StreamReader(zip.GetEntry("mounts/boxkeeper/Code/BoxkeeperSocket.cs")!.Open()))
			Assert.Contains("class BoxkeeperSocketSystem", await code.ReadToEndAsync(), StringComparison.Ordinal);
		Assert.Equal(HttpStatusCode.Unauthorized, (await _panel.Browser().PostAsync(One + "/plugin", null)).StatusCode);

		// The panel can't put it there by itself.
		Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync(One + "/live-connection", null)).StatusCode);
		Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsJsonAsync("/api/servers/look", new { kind = "plugin", secret = "x" })).StatusCode);
	}

	[Theory]
	[InlineData("https://panel.example.com", "wss://panel.example.com/api/link")]
	[InlineData("https://panel.example.com:8443", "wss://panel.example.com:8443/api/link")]
	[InlineData("http://localhost:8080", "ws://localhost:8080/api/link")]
	[InlineData("http://localhost:40125", null)]
	[InlineData("http://panel.example.com", null)] // The key would travel in the open.
	[InlineData("https://203.0.113.5", null)]
	[InlineData(null, null)]
	public void Knows_whether_servers_can_reach_it(string? publicUrl, string? link)
	{
		var address = new PluginAddress(publicUrl is null ? null : new Uri(publicUrl), null!);
		Assert.Equal((link, link is null), (address.Link, address.Problem is not null));
	}
}

/// <summary>Does what the plugin does in the game, for a folder on this computer.</summary>
public sealed class FakePlugin : IDisposable
{
	private readonly WebSocket _socket;
	private readonly string _folder;
	private readonly FakeAddon? _addon;
	private readonly CancellationTokenSource _ending = new();
	private readonly SemaphoreSlim _sending = new(1, 1);

	public bool IsClosed { get; private set; }

	/// <summary>Gives other answers than the right one, unless it returns null.</summary>
	public Func<PluginRequest, string?>? Instead { get; set; }

	/// <summary>How many times the panel said hello, and how many files it asked for.</summary>
	public int Hellos { get; private set; }
	public int Reads { get; private set; }

	/// <param name="addon">The addon whose files it sends by itself, for a plugin of version 2.</param>
	public FakePlugin(WebSocket socket, string folder, FakeAddon? addon = null)
	{
		(_socket, _folder, _addon) = (socket, folder, addon);
		if (_addon is not null) _addon.Wrote += Push;
		_ = Task.Run(RunAsync);
	}

	private void Push(string name, byte[] contents) => _ = PushAsync("boxkeeper/" + name, Convert.ToBase64String(contents));

	/// <summary>Sends a file that nobody asked for.</summary>
	public async Task PushAsync(string path, string? data)
	{
		try { await SendAsync(JsonSerializer.Serialize(new { @do = "push", path, data })); }
		catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException) { }
	}

	/// <summary>Stops sending what the addon writes, as when that part is broken.</summary>
	public void StopPushing()
	{
		if (_addon is not null) _addon.Wrote -= Push;
	}

	private async Task SendAsync(string message)
	{
		await _sending.WaitAsync(_ending.Token);
		try { await _socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, _ending.Token); }
		finally { _sending.Release(); }
	}

	private async Task RunAsync()
	{
		var part = new byte[64 * 1024];
		using var message = new MemoryStream();
		try
		{
			while (true)
			{
				var received = await _socket.ReceiveAsync(part, _ending.Token);
				if (received.MessageType == WebSocketMessageType.Close) break;
				message.Write(part, 0, received.Count);
				if (!received.EndOfMessage) continue;
				var request = JsonSerializer.Deserialize<PluginRequest>(message.ToArray(), JsonSerializerOptions.Web)!;
				message.SetLength(0);
				PluginReply answer;
				try { answer = Answer(request); }
				catch (Exception e) when (e is IOException or UnauthorizedAccessException) { answer = new PluginReply(request.Id, Error: e.Message); } // As the real one does.
				var reply = Instead?.Invoke(request) ?? JsonSerializer.Serialize(answer, JsonSerializerOptions.Web);
				await SendAsync(reply);
			}
		}
		catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException) { }
		finally { IsClosed = true; }
	}

	private PluginReply Answer(PluginRequest request)
	{
		var full = Path.Combine(_folder, request.Path);
		switch (request.Do)
		{
			case "hello" when _addon is not null:
				Hellos++;
				return new PluginReply(request.Id);
			case "read":
				Reads++;
				try { return new PluginReply(request.Id, File.Exists(full) ? Convert.ToBase64String(File.ReadAllBytes(full)) : null); }
				catch (IOException) { return new PluginReply(request.Id); }
			case "list":
				var folder = new DirectoryInfo(full);
				return new PluginReply(request.Id, Files: folder.Exists ? [.. folder.EnumerateFileSystemInfos().ToList().Where(f => f.Exists).Select(f => new PluginEntry(f.Name, f is DirectoryInfo, (f as FileInfo)?.Length ?? 0))] : []);
			case "write":
				Directory.CreateDirectory(Path.GetDirectoryName(full)!);
				File.WriteAllBytes(full, Convert.FromBase64String(request.Data!));
				return new PluginReply(request.Id);
			case "delete":
				foreach (var name in request.Names!) File.Delete(Path.Combine(full, name));
				return new PluginReply(request.Id);
			default: return new PluginReply(request.Id, Error: "?");
		}
	}

	public void Dispose()
	{
		StopPushing();
		_ending.Cancel();
		_socket.Dispose();
	}
}
