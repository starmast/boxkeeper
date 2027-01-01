using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FakeServer;
using Microsoft.Extensions.DependencyInjection;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>A server that is rented from a host with a Pterodactyl panel.</summary>
public sealed class HostedTests : IAsyncLifetime, IDisposable
{
	private PanelFixture _panel = new();
	private FakeHost _host = null!;

	public async Task InitializeAsync()
	{
		_host = await FakeHost.StartAsync(_panel.Folder);
		_panel.Addon.Said += line => _ = _host.SayAsync(line);
		_host.Started = () => _panel.Addon.Silent = false;
		_host.Stopped = () => _panel.Addon.Silent = true;
	}

	public async Task DisposeAsync() => await _host.DisposeAsync();

	public void Dispose() => _panel.Dispose();

	private object Access(string? key = FakeHost.Key, string? serverId = null, string? folder = null, string? address = null) =>
		new { kind = "pterodactyl", address = address ?? _host.Address, secret = key, serverId, folder };

	private async Task<HttpClient> SetUpAsync(bool isOnline = true)
	{
		_panel.Addon.Start();
		var browser = _panel.Browser();
		(await browser.PostAsJsonAsync("/api/setup", _panel.SetupBody())).EnsureSuccessStatusCode();
		(await browser.PostAsJsonAsync("/api/servers", new { name = "Rented", host = Access(serverId: FakeHost.Server, folder: "server") })).EnsureSuccessStatusCode();
		if (isOnline) await Eventually(() => _panel.Game is { Status: ServerStatus.Online, Ranks: not null, About: not null, Power.HearsConsole: true });
		return browser;
	}

	private static async Task<JsonElement> GetAsync(HttpClient browser, string address) => await browser.GetFromJsonAsync<JsonElement>(address);
	private int Reads => _host.Log.Count(l => l.StartsWith("read ", StringComparison.Ordinal));

	/// <summary>The host says that the server runs, so without a sign of life from the addon it would look unprotected.</summary>
	[Fact]
	public async Task Bans_count_as_enforced_while_the_panel_catches_up()
	{
		await SetUpAsync();
		await Eventually(() => _panel.Joins().Count == 1); // Pat, who is there from the start.
		Assert.Equal([ServerStatus.Online], await _panel.CatchUpAsync(1200, 5));
		Assert.Equal(1201, _panel.Joins().Count);
		Assert.DoesNotContain("panel.unprotected", _panel.PanelLines());
	}

	[Fact]
	public async Task Knows_how_much_the_server_uses()
	{
		var browser = await SetUpAsync();
		await _host.UseAsync(50, 1000);
		await _host.UseAsync(150, 3000);
		await _host.SayAsync("Done");
		var start = DateTimeOffset.FromUnixTimeSeconds((_panel.Clock.GetUtcNow().ToUnixTimeSeconds() / Samples.Step * Samples.Step) + (Samples.Step * 2));
		await Task.Delay(300);
		_panel.Clock.MoveTo(start);
		await Task.Delay(300);

		async Task<JsonElement> At(long at) => (await GetAsync(browser, One + "/samples")).GetProperty("points").EnumerateArray().Single(p => p.GetProperty("at").GetInt64() == at);
		var first = (await GetAsync(browser, One + "/samples")).GetProperty("points")[0];
		Assert.Equal(3000, first.GetProperty("memory").GetInt64());
		Assert.InRange(first.GetProperty("cpu").GetDouble(), 7.5, 150);

		// Without the console, the panel asks now and then.
		_host.AllowsConsole = false;
		_host.DropConsoles();
		await Eventually(() => _panel.Game.Power is { HearsConsole: false });
		_panel.Clock.MoveTo(start.AddMinutes(5));
		await Task.Delay(1500);
		_panel.Clock.MoveTo(start.AddMinutes(10));
		await Task.Delay(300);
		var second = await At(start.AddMinutes(5).ToUnixTimeSeconds());
		Assert.Equal((7.5, 700L), (second.GetProperty("cpu").GetDouble(), second.GetProperty("memory").GetInt64()));

		// Zeros from a server that is off aren't worth a point.
		await _host.StopServerAsync();
		await _host.UseAsync(0, 0);
		await Eventually(() => _panel.Game.Power is { IsRunning: false } && _panel.Game.Status != ServerStatus.Online);
		Assert.Null(_panel.Game.Power!.Measure());
	}

	[Fact]
	public async Task The_first_look_finds_the_server()
	{
		_panel.Addon.Start();
		var browser = _panel.Browser();
		(await browser.PostAsJsonAsync("/api/setup", _panel.SetupBody())).EnsureSuccessStatusCode();

		var wrong = await browser.PostAsJsonAsync("/api/servers/look", Access(key: "ptlc_wrong"));
		Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
		Assert.Contains("doesn't accept this API key", await MessageOf(wrong));

		_host.HasOneServer = false;
		var several = await (await browser.PostAsJsonAsync("/api/servers/look", Access())).Content.ReadFromJsonAsync<JsonElement>();
		Assert.Equal([FakeHost.Server, "99999999"], several.GetProperty("servers").EnumerateArray().Select(s => s.GetProperty("id").GetString()));

		await Eventually(() => File.Exists(Path.Combine(_panel.AddonFolder, "snapshot.msg")));
		var found = await (await browser.PostAsJsonAsync("/api/servers/look", Access(serverId: FakeHost.Server))).Content.ReadFromJsonAsync<JsonElement>();
		Assert.Equal(("My s&box server", "server", true), (found.GetProperty("name").GetString(), found.GetProperty("folder").GetString(), found.GetProperty("hasAddon").GetBoolean()));
		Assert.DoesNotContain(FakeHost.Key, found.ToString());
		Assert.Empty(_host.Log); // Looking around leaves nothing in the host's log.
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task A_server_without_the_addon_is_no_problem_for_the_host(bool isNewer)
	{
		_host.IsNewer = isNewer;
		var browser = _panel.Browser();
		(await browser.PostAsJsonAsync("/api/setup", _panel.SetupBody())).EnsureSuccessStatusCode();
		Directory.Delete(Path.Combine(_panel.ServerFolder, "data"), recursive: true);
		(await browser.PostAsJsonAsync("/api/servers", new { name = "Rented", host = Access(serverId: FakeHost.Server, folder: "server") })).EnsureSuccessStatusCode();
		await Eventually(() => _host.IsHeard);
		Assert.Null(_panel.Game.Trouble);
		var before = _host.Log.Count;
		await Task.Delay(2000);
		Assert.InRange(_host.Log.Count - before, 0, 1); // It doesn't fill the host's log with errors.
	}

	[Theory]
	[InlineData("http://panel.example.com")] // The key would travel in the open.
	[InlineData("ftp://127.0.0.1")]
	[InlineData("https://someone@panel.example.com")]
	[InlineData("")]
	public async Task Unsafe_addresses_are_refused(string address)
	{
		var browser = _panel.Browser();
		(await browser.PostAsJsonAsync("/api/setup", _panel.SetupBody())).EnsureSuccessStatusCode();
		Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync("/api/servers/look", Access(address: address))).StatusCode);
		Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync("/api/servers", new { host = Access(address: address, serverId: "x") })).StatusCode);
	}

	[Fact]
	public async Task Staff_can_run_a_rented_server()
	{
		var browser = await SetUpAsync();
		var mod = await _panel.SteamBrowserAsync(Mod);
		var response = await CommandAsync(mod, "ban", new { steamId = Player, minutes = 60, reason = "Prop spam" });
		Assert.Equal((HttpStatusCode.OK, "Banned Pat."), (response.StatusCode, await MessageOf(response)));
		await Eventually(() => _panel.Game.Bans!.Entries.Count == 1);

		// The key is for the panel only.
		foreach (var address in new[] { One, One + "/config", "/api/servers", "/api/panel" }) Assert.DoesNotContain(FakeHost.Key, (await GetAsync(browser, address)).ToString());
		var owner = await _panel.SteamBrowserAsync(Owner);
		Assert.Equal(JsonValueKind.Null, (await GetAsync(owner, One + "/config")).GetProperty("host").ValueKind);
		Assert.DoesNotContain(FakeHost.Key, _panel.Saved(), StringComparison.Ordinal);

		Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync(One + "/update", null)).StatusCode);
	}

	/// <summary>The files come from the host. Its key and address must not end up in public.</summary>
	[Fact]
	public async Task Debug_logs_have_the_files_of_a_rented_server()
	{
		var browser = await SetUpAsync();
		Directory.CreateDirectory(Path.Combine(_panel.ServerFolder, "logs"));
		File.WriteAllText(Path.Combine(_panel.ServerFolder, "logs", "sbox-server.log"), $"2026/12/31 21:00:57.8487\t[Console] Welcome\t\n2026/12/31 21:00:58.8487\t[Generic] Pat: my key is {FakeHost.Key}\t\nAsking {_host.Address}/api with {FakeHost.Key}\n");
		await _host.SayAsync("21:23:24 Generic  Pat: hello there");
		await Eventually(() => _panel.Game.Console.Since(0).Any(l => l.Text.Contains("hello there", StringComparison.Ordinal)));

		using var zip = new ZipArchive(new MemoryStream(await browser.GetByteArrayAsync("/api/panel/debug")));
		string Read(string name)
		{
			using var reader = new StreamReader(zip.GetEntry(name)!.Open());
			return reader.ReadToEnd();
		}
		Assert.Equal("2026/12/31 21:00:57.8487\t[Console] Welcome\t\n2026/12/31 21:00:58.8487\t[Generic] [player]: (chat)\nAsking http://127.0.0.1/… with [secret]\n", Read("s001/logs/sbox-server.log"));
		Assert.Contains("Generic  [player]: (chat)", Read("s001/console.txt"));
		Assert.StartsWith("s001: pterodactyl, Sandbox, online", Read("s001/server.txt"));
		Assert.DoesNotContain("Couldn't be read", Read("s001/server.txt"));
		foreach (var entry in zip.Entries)
			foreach (var secret in new[] { FakeHost.Key, FakeHost.Server, "Rented", "hello there" }) Assert.False(Read(entry.FullName).Contains(secret, StringComparison.Ordinal), $"{secret} is in {entry.FullName}");
	}

	[Fact]
	public async Task Logs_of_a_rented_server_can_be_read()
	{
		var browser = await SetUpAsync();
		Assert.Equal(0, (await GetAsync(browser, One + "/logs")).GetArrayLength());
		var logs = Directory.CreateDirectory(Path.Combine(_panel.ServerFolder, "logs")).FullName;
		File.WriteAllText(Path.Combine(logs, "sbox-server.log"), $"2026/12/31 21:00:57.8487\t[Console] Welcome\t\nMy key is {FakeHost.Key}\n");
		using (var large = File.Create(Path.Combine(logs, "sbox-server-2026-12-31.log"))) large.SetLength(30_000_001);

		Assert.Equal(2, (await GetAsync(browser, One + "/logs")).GetArrayLength());
		Assert.Equal("2026/12/31 21:00:57.8487\t[Console] Welcome\nMy key is •••\n", (await GetAsync(browser, One + "/logs/sbox-server.log")).GetProperty("text").GetString());
		var tooLong = await browser.GetAsync(One + "/logs/sbox-server-2026-12-31.log");
		Assert.Equal((HttpStatusCode.Conflict, "This log is too long to get it from your host here. Download it there instead."), (tooLong.StatusCode, await MessageOf(tooLong)));
	}

	[Fact]
	public async Task The_addon_follows_the_panel_at_the_next_start()
	{
		var gamemode = Directory.CreateDirectory(Path.Combine(_panel.ServerFolder, "addons", "sandbox")).FullName;
		File.WriteAllText(Path.Combine(gamemode, "sandbox.sbproj"), "{}");
		var addon = Directory.CreateDirectory(Path.Combine(gamemode, "Assets", "boxkeeper")).FullName;
		File.WriteAllText(Path.Combine(addon, "version.txt"), "0.1.0 abc");
		File.WriteAllText(Path.Combine(addon, "host.server.csx"), "old");
		var browser = await SetUpAsync();
		(await browser.PostAsync(One + "/restart", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null && _panel.Game.Status == ServerStatus.Online, 20);
		Assert.Null(_panel.First.Control.Problem);
		Assert.StartsWith(AddonInstaller.Version, File.ReadAllText(Path.Combine(addon, "version.txt")), StringComparison.Ordinal);
		Assert.NotEqual("old", File.ReadAllText(Path.Combine(addon, "host.server.csx")));
	}

	[Fact]
	public async Task The_live_connection_needs_a_panel_that_the_server_can_reach()
	{
		Directory.CreateDirectory(Path.Combine(_panel.ServerFolder, "mounts"));
		var browser = await SetUpAsync();
		Assert.Contains("has to be able to reach this panel", (await GetAsync(browser, One + "/live-connection")).GetProperty("problem").GetString(), StringComparison.Ordinal);
		(await browser.PostAsync(One + "/live-connection", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control is { Busy: null, Problem: not null });
		Assert.False(Directory.Exists(Path.Combine(_panel.ServerFolder, "mounts", "boxkeeper")));
		Assert.DoesNotContain(_host.Log, l => l.Contains("stop", StringComparison.Ordinal));
	}

	[Fact]
	public async Task With_a_live_connection_the_host_has_nothing_to_log()
	{
		_panel.Dispose();
		await _host.DisposeAsync();
		_panel = new PanelFixture { PublicUrl = "https://panel.example.com" };
		await InitializeAsync();
		Directory.CreateDirectory(Path.Combine(_panel.ServerFolder, "mounts"));
		var browser = await SetUpAsync();
		(await browser.PostAsync(One + "/live-connection", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null && _panel.Game.Status == ServerStatus.Online, 20);
		Assert.Null(_panel.First.Control.Problem);
		Assert.True(File.Exists(Path.Combine(_panel.ServerFolder, "mounts", "boxkeeper", "version.txt")));
		var settings = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(_panel.AddonFolder, "link.json")));
		Assert.Equal("wss://panel.example.com/api/link", settings.GetProperty("address").GetString());

		using var plugin = await _panel.ConnectPluginAsync(settings.GetProperty("key").GetString()!, version: 2, addon: _panel.Addon);
		await Eventually(() => GetAsync(browser, One + "/live-connection").Result.GetProperty("isConnected").GetBoolean());
		await Task.Delay(1000);
		var before = _host.Log.Count;
		_panel.Addon.Emit(Joined("Sam"));
		Assert.Equal(HttpStatusCode.OK, (await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 })).StatusCode);
		await Eventually(() => _panel.Joins().Contains("Sam") && _panel.Game.Bans!.Entries.Count == 1);
		await Task.Delay(1000);
		Assert.Equal([], _host.Log.Skip(before).Where(l => l.StartsWith("read ", StringComparison.Ordinal) || l.StartsWith("write ", StringComparison.Ordinal)));
	}

	[Fact]
	public async Task Files_are_only_read_when_there_is_news()
	{
		await SetUpAsync();
		await Task.Delay(500); // Let it finish reading what was there.
		var before = Reads;
		await Task.Delay(2500);
		Assert.Equal(before, Reads);
		Assert.Equal(ServerStatus.Online, _panel.Game.Status);

		_panel.Addon.Emit(new AddonEvent(0, 0, "player.join", null, Mod, "Moe", null, null, null, null, null, "Moe joined."));
		await Eventually(() => Reads > before, 3);
		Assert.InRange(Reads - before, 1, 4);
		Assert.DoesNotContain(_panel.Game.Console.Since(0), l => l.Text.Contains("news", StringComparison.Ordinal));
	}

	[Fact]
	public async Task Chat_does_not_make_the_panel_read_more()
	{
		var browser = await SetUpAsync();
		await Task.Delay(300);
		var before = Reads;
		for (var i = 0; i < 40; i++)
		{
			_panel.Addon.Emit(new AddonEvent(0, 0, "log.chat", null, Player, "Pat", null, null, null, null, null, "Pat: hello " + i));
			await Task.Delay(10);
		}
		Assert.InRange(Reads - before, 0, 4); // One look, which can come at any time.

		// They arrive with the next thing that matters.
		_panel.Addon.Emit(Joined("Moe"));
		await Eventually(() => GetAsync(browser, One + "/activity?group=chat").Result.GetArrayLength() == 40);
	}

	[Fact]
	public async Task Works_without_the_console()
	{
		_host.AllowsConsole = false;
		await SetUpAsync(isOnline: false);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.Game.Ranks is not null);
		var owner = await _panel.SteamBrowserAsync(Owner);
		Assert.Equal(HttpStatusCode.OK, (await CommandAsync(owner, "kick", new { steamId = Player })).StatusCode);

		_panel.Addon.Emit(new AddonEvent(0, 0, "player.join", null, Mod, "Moe", null, null, null, null, null, "Moe joined again."));
		await Eventually(() => GetAsync(owner, One + "/activity").Result.ToString().Contains("Moe joined again.", StringComparison.Ordinal));
	}

	[Fact]
	public async Task Nothing_waits_when_the_console_was_gone_for_a_moment()
	{
		await SetUpAsync();
		for (var i = 1; i <= 5; i++)
		{
			_panel.Addon.Emit(Joined("Heard " + i));
			await Eventually(() => _panel.Joins().Contains("Heard " + i));
			_host.DropConsoles();
			_panel.Addon.Emit(Joined("Missed " + i)); // Nobody hears the addon say that there is news.
			await Eventually(() => _panel.Joins().Contains("Missed " + i), 5);
		}
	}

	[Fact]
	public async Task The_console_and_power_buttons_work()
	{
		var browser = await SetUpAsync();
		Assert.Contains(_panel.Game.Console.Since(0), l => l.Text == "Loading game facepunch.sandbox");
		(await browser.PostAsJsonAsync(One + "/console", new { command = "status" })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Console.Since(0).Any(l => l.Text == "Unknown command: status"));

		await _host.ExpireAsync();
		await Eventually(() => _host.Tickets == 2);
		_host.DropConsoles();
		await Eventually(() => _host.Tickets == 3 && _host.IsHeard);
		await _host.SayAsync("Still here");
		await Eventually(() => _panel.Game.Console.Since(0).Any(l => l.Text == "Still here"));
		Assert.Single(_panel.Game.Console.Since(0), l => l.Text == "Loading game facepunch.sandbox"); // Not repeated after connecting again.

		(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Offline && _panel.First.Control.Busy is null);
		Assert.Equal(HttpStatusCode.Accepted, (await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 })).StatusCode);

		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.Game.Bans!.Entries.Count == 1);

		_host.IgnoresStop = true;
		(await browser.PostAsync(One + "/restart", null)).EnsureSuccessStatusCode();
		await Eventually(() => _host.Log.Contains("power kill") && _panel.Game.Status == ServerStatus.Online && _panel.First.Control.Busy is null);
		Assert.Equal(["power stop", "power start", "power stop", "power kill", "power start"], _host.Log.Where(l => l.StartsWith("power", StringComparison.Ordinal)));
	}

	[Fact]
	public async Task Closing_the_panel_leaves_the_server_running()
	{
		await SetUpAsync();
		_panel.Dispose();
		Assert.Equal("running", _host.State);
		Assert.DoesNotContain(_host.Log, l => l.StartsWith("power", StringComparison.Ordinal));
	}

	[Fact]
	public async Task A_host_that_is_gone_is_not_a_server_that_is_off()
	{
		var browser = await SetUpAsync();
		await _host.GoAwayAsync();
		await Eventually(() => _panel.Game.Status == ServerStatus.Unreachable);
		Assert.Contains("can't be reached", (await GetAsync(browser, One)).GetProperty("problem").GetString());
		Assert.Equal(HttpStatusCode.Conflict, (await CommandAsync(browser, "kick", new { steamId = Player })).StatusCode);
		Assert.NotEmpty(_panel.Game.PermissionsOf(Mod)); // Staff can still sign in.

		await Eventually(() => GetAsync(browser, One + "/activity").Result.ToString().Contains("lost touch", StringComparison.Ordinal));
		await _host.ComeBackAsync();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
	}

	[Fact]
	public async Task Nothing_is_lost_while_the_host_is_gone()
	{
		await SetUpAsync();
		await Eventually(() => _panel.Joins().Count == 1); // Pat, who is there from the start.
		await _host.GoAwayAsync();
		await Eventually(() => _panel.Game.Status == ServerStatus.Unreachable);
		var (addon, joined) = _panel.LiveOnWithoutPanel();
		using (addon)
		{
			await _host.ComeBackAsync();
			await Eventually(() => _panel.Joins().Count >= joined.Count + 1, 30);
			Assert.Equal(joined, _panel.Joins().Skip(1));
			await Eventually(() => _panel.Game.Bans!.Entries.Count == 1 && _panel.Game.Status == ServerStatus.Online);
		}
	}

	[Fact]
	public async Task What_staff_ask_for_while_the_host_is_gone_happens_later()
	{
		var owner = await SetUpAsync();
		var (mod, admin) = (await _panel.SteamBrowserAsync(Mod), await _panel.SteamBrowserAsync(Admin));
		await _host.GoAwayAsync();
		await Eventually(() => _panel.Game.Status == ServerStatus.Unreachable);

		var response = await CommandAsync(mod, "ban", new { steamId = Player, name = "Pat", minutes = 60, reason = "Prop spam" });
		Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
		Assert.Contains("This is saved", await MessageOf(response), StringComparison.Ordinal);
		await CommandAsync(mod, "note", new { steamId = Player, name = "Pat", text = "Asked nicely first" });
		await CommandAsync(admin, "unban", new { steamId = Player, name = "Pat" });
		await CommandAsync(owner, "rank.set", new { steamId = Player, name = "Pat", rank = "moderator" });
		await CommandAsync(owner, "gag", new { steamId = Player, name = "Pat", minutes = 5 });

		// These would be out of place later, or could undo what someone changed in the game by then.
		Assert.Equal(HttpStatusCode.Conflict, (await CommandAsync(mod, "kick", new { steamId = Player })).StatusCode);
		Assert.Equal(HttpStatusCode.Conflict, (await CommandAsync(owner, "settings.set", new { name = "whitelist", text = "on" })).StatusCode);
		Assert.Equal(HttpStatusCode.Conflict, (await CommandAsync(owner, "rank.delete", new { rank = "admin" })).StatusCode);

		// Everyone sees what they may do themselves, and can take back their own.
		static string[] What(JsonElement list) => [.. list.EnumerateArray().Select(w => w.GetProperty("what").GetString()!)];
		var all = await GetAsync(owner, One + "/waiting");
		Assert.Equal(["Ban Pat", "Add a note about Pat", "Unban Pat", "Set the rank of Pat to moderator", "Gag Pat"], What(all));
		Assert.Equal(["Ban Pat", "Add a note about Pat", "Gag Pat"], What(await GetAsync(mod, One + "/waiting")));
		string Id(int index) => all[index].GetProperty("id").GetString()!;
		Assert.Equal(HttpStatusCode.Forbidden, (await mod.DeleteAsync($"{One}/waiting/{Id(4)}")).StatusCode);
		Assert.Equal(HttpStatusCode.NoContent, (await mod.DeleteAsync($"{One}/waiting/{Id(1)}")).StatusCode);
		Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{One}/waiting/{Id(4)}")).StatusCode);
		Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync($"{One}/waiting/{Id(4)}")).StatusCode);

		// The panel restarts in the meantime.
		string[] stillWaiting = ["ban", "unban", "rank.set"];
		if (TestDatabase.IsFile)
		{
			await using var again = _panel.WithWebHostBuilder(_ => { }); // The first one goes on too. That mustn't do anything twice.
			Assert.Equal(stillWaiting, again.Services.GetRequiredService<ServerList>().All[0].Game.Held.Select(h => h.Command.Type));
		}
		else Assert.Equal(stillWaiting, TestDatabase.In(_panel.Address, db => db.Rows("SELECT json FROM [held] ORDER BY id", r => JsonSerializer.Deserialize<Command>(r.Text(0), ProtocolJson.Options)!.Type)));

		await _host.ComeBackAsync();
		await Eventually(() => _panel.Addon.Received.Count == 3 && _panel.Game.Status == ServerStatus.Online);
		Assert.Equal([("ban", Mod), ("unban", Admin), ("rank.set", null)], _panel.Addon.Received.Select(c => (c.Type, c.Actor.SteamId)));
		await Eventually(() => GetAsync(owner, One + "/activity").Result.ToString().Contains("Moe banned Pat. Reason: Prop spam", StringComparison.Ordinal));
		Assert.Equal(0, (await GetAsync(owner, One + "/waiting")).GetArrayLength());
		await Task.Delay(500);
		Assert.Equal(3, _panel.Addon.Received.Count);
	}

	[Fact]
	public async Task Staff_can_go_on_when_the_panel_restarts_while_the_host_is_gone()
	{
		var before = await SetUpAsync();
		(await CommandAsync(before, "ban", new { steamId = "76561197960265801", name = "Alex", minutes = 0 })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Bans!.Entries.Count == 1);
		await _host.GoAwayAsync();
		await using var again = await _panel.RestartAsync();
		var game = again.Services.GetRequiredService<ServerList>().All[0].Game;

		var mod = await _panel.SteamBrowserAsync(Mod, again);
		Assert.Equal("signed-in", await StateOf(mod));
		Assert.Equal("Alex", (await GetAsync(mod, One + "/bans"))[0].GetProperty("name").GetString());
		Assert.Contains("\"type\":\"ban\"", (await GetAsync(mod, One)).ToString(), StringComparison.Ordinal);
		Assert.Equal(HttpStatusCode.Accepted, (await CommandAsync(mod, "ban", new { steamId = Player, name = "Pat", minutes = 60, reason = "Prop spam" })).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await CommandAsync(mod, "unban", new { steamId = "76561197960265801" })).StatusCode);
		Assert.Equal("no-access", await StateOf(await _panel.SteamBrowserAsync(Player, again)));

		// Someone took away their rank in the game in the meantime. That counts as soon as the panel hears of it.
		_panel.Addon.Users.RemoveAll(u => u.SteamId == Mod);
		_panel.Addon.Rev++;
		await _host.ComeBackAsync();
		await Eventually(() => game.Status == ServerStatus.Online && game.PermissionsOf(Mod).Count == 0);
		Assert.Equal("no-access", await StateOf(mod));
	}

	[Fact]
	public async Task Someone_who_is_demoted_while_the_host_is_gone_loses_access_at_once()
	{
		await SetUpAsync();
		var (owner, admin, mod) = (await _panel.SteamBrowserAsync(Owner), await _panel.SteamBrowserAsync(Admin), await _panel.SteamBrowserAsync(Mod));
		await _host.GoAwayAsync();
		await Eventually(() => _panel.Game.Status == ServerStatus.Unreachable);
		async Task SetRankAsync(HttpClient by, string steamId, string rank) =>
			Assert.Equal(HttpStatusCode.Accepted, (await CommandAsync(by, "rank.set", new { steamId, rank })).StatusCode);

		await SetRankAsync(admin, Mod, "Player");
		Assert.Equal("no-access", await StateOf(mod));
		Assert.Equal(HttpStatusCode.Accepted, (await CommandAsync(owner, "rank.set", new { steamId = Mod, rank = "moderator" })).StatusCode);
		Assert.Equal("signed-in", await StateOf(mod)); // Taken back, so nothing changes in the end.

		// The addon would refuse these, so they don't count here either.
		await SetRankAsync(admin, Owner, "player");
		await SetRankAsync(admin, Admin, "player");
		Assert.Equal("signed-in", await StateOf(owner));
		Assert.Equal("signed-in", await StateOf(admin));

		// More rights only come from the server.
		await SetRankAsync(owner, Player, "admin");
		Assert.Equal("no-access", await StateOf(await _panel.SteamBrowserAsync(Player)));

		// It also holds after a restart, and ends when it is cancelled.
		await SetRankAsync(owner, Admin, "player");
		await using var again = await _panel.RestartAsync();
		var game = again.Services.GetRequiredService<ServerList>().All[0].Game;
		Assert.Empty(game.PermissionsOf(Admin));
		Assert.NotEmpty(game.PermissionsOf(Mod));
		Assert.True(await game.LetGoAsync(game.Held[^1].Command.Id, CancellationToken.None));
		Assert.NotEmpty(game.PermissionsOf(Admin));
	}

	[Fact]
	public async Task Something_new_never_overtakes_what_was_waiting()
	{
		var browser = await SetUpAsync();
		await _host.GoAwayAsync();
		await Eventually(() => _panel.Game.Status == ServerStatus.Unreachable);
		for (var i = 0; i < 10; i++) await CommandAsync(browser, "ban", new { steamId = $"765611979602658{i:D2}", minutes = 0 });
		await _host.ComeBackAsync();
		for (var i = 0; i < 10; i++) await CommandAsync(browser, "unban", new { steamId = $"765611979602658{i:D2}" });
		await Eventually(() => _panel.Addon.Received.Count == 20 && _panel.Game.Held.Count == 0);
		Assert.Equal([.. Enumerable.Repeat("ban", 10), .. Enumerable.Repeat("unban", 10)], _panel.Addon.Received.Select(c => c.Type));
		Assert.Empty(_panel.Addon.Bans);
	}

	[Fact]
	public async Task The_key_can_be_replaced()
	{
		var browser = await SetUpAsync();
		_host.AcceptedKey = "ptlc_new";
		await Eventually(() => _panel.Game.Trouble is not null);
		Assert.Contains("doesn't accept this API key", _panel.Game.Trouble?.ToString());

		// The saved key is never sent somewhere else.
		var elsewhere = await browser.PostAsJsonAsync(One + "/connection", Access(key: "", folder: "server", address: "https://evil.example.com"));
		Assert.Equal(HttpStatusCode.BadRequest, elsewhere.StatusCode);

		Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsJsonAsync(One + "/connection", Access(key: "ptlc_other", folder: "server"))).StatusCode);
		(await browser.PostAsJsonAsync(One + "/connection", Access(key: "ptlc_new", folder: "server"))).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.Game.Trouble is null);
		Assert.Equal("s001", Assert.Single(_panel.Servers.All).Game.Id);
	}

	[Fact]
	public async Task Waits_when_the_host_says_there_were_too_many_requests()
	{
		var browser = await SetUpAsync();
		_host.TooMany = 2;
		Assert.Equal(HttpStatusCode.OK, (await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 })).StatusCode);
		Assert.Null(_panel.Game.Trouble);
	}

	[Theory]
	[InlineData(3600)]
	[InlineData(-3600)]
	public async Task A_wrong_clock_at_the_host_does_no_harm(int seconds)
	{
		_host.Ahead = _panel.Addon.Ahead = TimeSpan.FromSeconds(seconds);
		var browser = await SetUpAsync(isOnline: false);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		await Task.Delay(1500); // Until the second heartbeat, which shows what their clock says.
		var response = await CommandAsync(browser, "kick", new { steamId = Player });
		Assert.Equal((HttpStatusCode.OK, "Kicked Pat."), (response.StatusCode, await MessageOf(response)));

		_panel.Addon.Silent = true;
		await Eventually(() => _panel.Game.Status == ServerStatus.Unprotected);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Backups_come_from_the_host(bool allowsArchives)
	{
		_host.AllowsArchives = allowsArchives;
		var saves = Path.Combine(_panel.ServerFolder, "data", "facepunch", "sandbox", "saves");
		Directory.CreateDirectory(saves);
		for (var i = 0; i < 20; i++) File.WriteAllText(Path.Combine(saves, $"castle {i}.json"), "one");
		var large = new byte[5 * 1024 * 1024];
		Random.Shared.NextBytes(large);
		File.WriteAllBytes(Path.Combine(saves, "large.bin"), large);
		var browser = await SetUpAsync();
		var before = _host.Log.Count;

		(await browser.PostAsync(One + "/backups", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null && GetAsync(browser, One + "/backups").Result.GetArrayLength() == 1);
		if (allowsArchives)
		{
			// One archive, no matter how many files. "error" is the folder "config", which this server doesn't have.
			var asked = _host.Log.Skip(before).Select(l => l.Split(' ')[0]).Where(l => l is not ("read" or "error"));
			Assert.Equal(["compress", "download", "delete"], asked);
		}
		Assert.Empty(Directory.GetFiles(_panel.ServerFolder, "archive*"));

		var name = (await GetAsync(browser, One + "/backups"))[0].GetProperty("name").GetString()!;
		using (var zip = new ZipArchive(await browser.GetStreamAsync($"{One}/backups/{name}")))
		{
			Assert.Equal(large.Length, zip.GetEntry("data/facepunch/sandbox/saves/large.bin")!.Length);
			Assert.NotNull(zip.GetEntry("data/facepunch/sandbox/boxkeeper/state/bans.msg"));
			Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("events", StringComparison.Ordinal) || e.FullName.Contains("sbox-server", StringComparison.Ordinal));
		}

		File.WriteAllText(Path.Combine(saves, "castle 1.json"), "two");
		var inbox = Path.Combine(_panel.AddonFolder, "inbox");
		for (var i = 0; i < 20; i++) File.WriteAllText(Path.Combine(inbox, $"waiting {i}"), "");
		var deleted = _host.Log.Count(l => l == "delete");
		(await browser.PostAsync($"{One}/backups/{name}/restore", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null, 30);
		Assert.InRange(_host.Log.Count(l => l == "delete") - deleted, 1, 5); // What was waiting goes together.
		Assert.Empty(Directory.GetFiles(inbox, "waiting*"));
		Assert.Equal("one", File.ReadAllText(Path.Combine(saves, "castle 1.json")));
		Assert.Equal(large, File.ReadAllBytes(Path.Combine(saves, "large.bin")));
	}

	[Fact]
	public async Task The_same_server_is_not_added_twice()
	{
		var browser = await SetUpAsync();
		Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync("/api/servers", new { host = Access(serverId: FakeHost.Server, folder: "server") })).StatusCode);
	}
}
