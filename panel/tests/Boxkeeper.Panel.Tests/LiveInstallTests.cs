using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Servers;
using Microsoft.Extensions.DependencyInjection;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>Putting the plugin for the live connection on a server, which only happens when someone asks for it.</summary>
public sealed class LiveInstallTests : IDisposable
{
	private PanelFixture _panel = new();

	public void Dispose() => _panel.Dispose();

	private string Mounts => Path.Combine(_panel.ServerFolder, "mounts");
	private string Plugin => Path.Combine(Mounts, "boxkeeper");
	private string Settings => Path.Combine(_panel.AddonFolder, "link.json");

	private sealed record Live(bool IsAdded, bool IsConnected, bool IsOld, bool IsUnfit, string? Problem);

	private static async Task<Live> LookAsync(HttpClient browser) => (await browser.GetFromJsonAsync<Live>(One + "/live-connection"))!;

	private async Task DoAsync(HttpClient browser, HttpMethod method)
	{
		(await browser.SendAsync(new HttpRequestMessage(method, One + "/live-connection"))).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null);
	}

	private (string Address, string Key) Read()
	{
		var settings = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Settings));
		return (settings.GetProperty("address").GetString()!, settings.GetProperty("key").GetString()!);
	}

	private static bool IsOpen(int port)
	{
		using var client = new TcpClient();
		try { client.Connect(IPAddress.Loopback, port); }
		catch (SocketException) { return false; }
		return true;
	}

	/// <summary>Calls the panel at a real port, as the game does.</summary>
	private static async Task<ClientWebSocket> CallAsync(string address, string key)
	{
		var socket = new ClientWebSocket();
		socket.Options.SetRequestHeader("Authorization", "Bearer " + key);
		socket.Options.SetRequestHeader("X-Boxkeeper-Game", "facepunch.sandbox");
		socket.Options.SetRequestHeader("X-Boxkeeper-Plugin", "2");
		await socket.ConnectAsync(new Uri(address), CancellationToken.None);
		return socket;
	}

	[Fact]
	public async Task Nothing_is_added_before_someone_asks()
	{
		Directory.CreateDirectory(Mounts);
		var browser = await _panel.SetUpAsync(addonRunning: false);
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		(await browser.PostAsync(One + "/restart", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null && _panel.Game.Status == ServerStatus.Online);
		Assert.Equal(new Live(false, false, false, false, null), await LookAsync(browser));
		Assert.False(Directory.Exists(Plugin));
		Assert.False(File.Exists(Settings));
		using var client = new TcpClient();
		await Assert.ThrowsAnyAsync<SocketException>(() => client.ConnectAsync(IPAddress.Loopback, _panel.DoorPorts[0]));
		(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();
	}

	[Fact]
	public async Task Is_added_used_and_removed()
	{
		Directory.CreateDirectory(Mounts);
		var browser = await _panel.SetUpAsync(addonRunning: false);
		await DoAsync(browser, HttpMethod.Post);
		Assert.Null(_panel.First.Control.Problem);
		Assert.Equal(new Live(true, false, false, false, null), await LookAsync(browser));
		Assert.Contains("class BoxkeeperSocketSystem", File.ReadAllText(Path.Combine(Plugin, "Code", "BoxkeeperSocket.cs")), StringComparison.Ordinal);
		Assert.Equal("mount", JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(Plugin, "boxkeeper.sbproj"))).GetProperty("Type").GetString());

		// The panel has no name on the internet here, and doesn't need one.
		var (address, key) = Read();
		Assert.Equal($"ws://localhost:{_panel.DoorPorts[0]}/api/link", address);
		using (var socket = await CallAsync(address, key))
		{
			await Eventually(() => LookAsync(browser).Result is { IsConnected: true, IsOld: false });
			Assert.Equal(WebSocketState.Open, socket.State);
		}
		await Assert.ThrowsAsync<WebSocketException>(() => CallAsync(address, "wrong"));
		using (var http = new HttpClient())
		{
			foreach (var page in new[] { "", "api/session", "api/servers", "index.html" })
				Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"http://localhost:{_panel.DoorPorts[0]}/{page}")).StatusCode);
		}

		await DoAsync(browser, HttpMethod.Delete);
		await Eventually(() => LookAsync(browser).Result is { IsConnected: false }); // The link takes a moment to end.
		Assert.Equal(new Live(false, false, false, false, null), await LookAsync(browser));
		Assert.Empty(Directory.GetFiles(Plugin, "*", SearchOption.AllDirectories));
		Assert.False(File.Exists(Settings));
		Assert.Equal("", _panel.Game.Config.LinkKey);
		await Assert.ThrowsAsync<WebSocketException>(() => CallAsync(address, key));
		Assert.Equal(2, (await browser.GetFromJsonAsync<JsonElement>(One + "/activity?search=live+connection")).GetArrayLength());
	}

	[Fact]
	public async Task The_panel_can_be_called_again_after_it_restarts()
	{
		Directory.CreateDirectory(Mounts);
		var browser = await _panel.SetUpAsync(addonRunning: false);
		await DoAsync(browser, HttpMethod.Post);
		var (address, key) = Read();

		// The old one still has the port, so the new one needs another, as when some other program took it.
		await using var later = await _panel.RestartAsync();
		await Eventually(() => later.Services.GetRequiredService<LocalDoor>().Problem is not null);
		Assert.Equal(address, Read().Address);
		Assert.Contains("use the ports", later.Services.GetRequiredService<LocalDoor>().Problem?.ToString(), StringComparison.Ordinal);

		await later.DisposeAsync(); // Only one panel can use a database.
		await _panel.Services.GetRequiredService<LocalDoor>().DisposeAsync();
		await using var last = await _panel.RestartAsync();
		_ = last.Services;
		await Eventually(() => IsOpen(_panel.DoorPorts[0]));
		using var socket = await CallAsync(address, key);
		Assert.Equal(WebSocketState.Open, socket.State);
	}

	[Fact]
	public async Task Uses_the_next_port_when_one_is_taken()
	{
		using var other = new TcpListener(IPAddress.Loopback, 0);
		other.Start();
		_panel.Dispose();
		_panel = new PanelFixture { DoorPorts = [((IPEndPoint)other.LocalEndpoint).Port, _panel.DoorPorts[0]] };
		Directory.CreateDirectory(Mounts);
		var browser = await _panel.SetUpAsync(addonRunning: false);
		await DoAsync(browser, HttpMethod.Post);
		Assert.Null(_panel.First.Control.Problem);
		Assert.Equal($"ws://localhost:{_panel.DoorPorts[1]}/api/link", Read().Address);
	}

	[Fact]
	public async Task Is_updated_with_the_panel_but_never_put_back()
	{
		Directory.CreateDirectory(Mounts);
		var browser = await _panel.SetUpAsync(addonRunning: false);
		await DoAsync(browser, HttpMethod.Post);
		var before = Read();
		var code = Path.Combine(Plugin, "Code", "BoxkeeperSocket.cs");
		File.WriteAllText(code, "old");
		File.WriteAllText(Path.Combine(Plugin, "Code", "LeftOver.cs"), "old");
		File.WriteAllText(Path.Combine(Plugin, "version.txt"), "0.1.0 abc");
		File.WriteAllText(Settings, "{}");

		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		Assert.NotEqual("old", File.ReadAllText(code));
		Assert.False(File.Exists(Path.Combine(Plugin, "Code", "LeftOver.cs")));
		Assert.Equal(PluginInstaller.Label, File.ReadAllText(Path.Combine(Plugin, "version.txt")).Trim());
		Assert.Equal(before, Read());
		(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();

		// Whoever deletes the folder doesn't want it any more.
		Directory.Delete(Plugin, recursive: true);
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		Assert.False(Directory.Exists(Plugin));
		Assert.False((await LookAsync(browser)).IsAdded);
		(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();
	}

	[Fact]
	public async Task A_running_server_restarts_and_runs_again_even_if_it_fails()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		var started = _panel.Game.Power!.StartedAt;

		// An old server. That is noticed before it stops.
		Assert.Contains("no folder named mounts", (await LookAsync(browser)).Problem, StringComparison.Ordinal);
		await DoAsync(browser, HttpMethod.Post);
		Assert.Contains("no folder named mounts", _panel.First.Control.Problem?.ToString(), StringComparison.Ordinal);
		Assert.Equal(started, _panel.Game.Power.StartedAt);

		// A file is where a folder has to be.
		Directory.CreateDirectory(Mounts);
		File.WriteAllText(Plugin, "");
		var looksDone = false;
		_panel.Game.Changed += Look;
		await DoAsync(browser, HttpMethod.Post);
		_panel.Game.Changed -= Look;
		Assert.NotNull(_panel.First.Control.Problem);
		Assert.False(looksDone);
		Assert.True(_panel.Game.Power.IsRunning);
		Assert.NotEqual(started, _panel.Game.Power.StartedAt);
		Assert.Equal("", _panel.Game.Config.LinkKey);

		File.Delete(Plugin);
		await DoAsync(browser, HttpMethod.Post);
		Assert.Null(_panel.First.Control.Problem);
		Assert.True(_panel.Game.Power.IsRunning);
		Assert.True((await LookAsync(browser)).IsAdded);
		(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();

		void Look(string part) => looksDone |= _panel.First.Control is { Busy: null, Problem: null };
	}

	[Fact]
	public async Task Says_when_it_does_not_fit_the_game_and_goes_on_with_the_files()
	{
		Directory.CreateDirectory(Mounts);
		var browser = await _panel.SetUpAsync(addonRunning: false);
		await DoAsync(browser, HttpMethod.Post);
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { Extra = "+unfit" });
		for (var i = 0; i < 2; i++)
		{
			(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
			await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.First.Control.IsPluginUnfit);
			Assert.Equal(new Live(true, false, false, true, null), await LookAsync(browser));
			Assert.Equal(HttpStatusCode.OK, (await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 })).StatusCode);
			(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();
		}
		Assert.Equal(1, (await browser.GetFromJsonAsync<JsonElement>(One + "/activity?search=live+connection+doesn%27t+fit")).GetArrayLength());
	}

	[Theory]
	[InlineData("00:48:25 Generic  Failed to compile mount: Boxkeeper", true)]
	[InlineData("Failed to compile mount: Boxkeeper", true)]
	[InlineData("00:48:25 Generic  Failed to compile mount: Quake", false)]
	[InlineData("00:48:25 Generic  Sam: Failed to compile mount: Boxkeeper", false)]
	public void Knows_the_line_for_a_plugin_that_does_not_fit(string line, bool isOne) => Assert.Equal(isOne, PluginInstaller.IsCompileError(line));

	[Fact]
	public void Leaves_your_own_game_alone()
	{
		var game = Path.Combine(_panel.Folder, "steamapps", "common", "sbox");
		Directory.CreateDirectory(game);
		Assert.Null(PluginInstaller.Problem(new ServerConfig { Id = "s", Folder = game }));
		File.WriteAllText(Path.Combine(_panel.Folder, "steamapps", "appmanifest_590830.acf"), "");
		Assert.Contains("your own s&box game", PluginInstaller.Problem(new ServerConfig { Id = "s", Folder = game })?.ToString(), StringComparison.Ordinal);
	}

	[Fact]
	public async Task Only_those_who_may_change_the_server_can_add_it()
	{
		await _panel.SetUpAsync();
		var mod = await _panel.SteamBrowserAsync(Mod);
		Assert.Equal(HttpStatusCode.Forbidden, (await mod.GetAsync(One + "/live-connection")).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await mod.PostAsync(One + "/live-connection", null)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await mod.DeleteAsync(One + "/live-connection")).StatusCode);
	}
}
