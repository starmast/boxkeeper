using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Microsoft.Extensions.DependencyInjection;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>Only runs where tools/test-linux.sh has started real file servers.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class WithFileServersAttribute : TheoryAttribute
{
	public static string? Host => Environment.GetEnvironmentVariable("BOXKEEPER_FILE_SERVERS");

	public WithFileServersAttribute()
	{
		if (Host is null) Skip = "Needs file servers. Run tools/test-linux.sh.";
	}
}

/// <summary>A server that is rented from a host that only offers SFTP or FTP.</summary>
public sealed class FileServerTests : IDisposable
{
	private const string Password = "only for tests";
	private PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	/// <summary>The folder with the server in it, as this file server shows it.</summary>
	private string FolderAt(int port) => (port == 2222 ? _panel.Folder : Path.GetRelativePath("/home/renter", _panel.Folder)).Trim('/');

	/// <summary>Ends the customer's connections, but not the file server. Returns whether there were any.</summary>
	private static async Task<bool> HangUpAsync(string kind)
	{
		using var end = Process.Start("pkill", ["-f", kind == "sftp" ? "^sshd[a-z-]*: renter" : "^vsftpd: .*renter"]);
		await end.WaitForExitAsync();
		return end.ExitCode == 0;
	}

	private object Access(string kind, int port, string password = Password, string? folder = null, string? fingerprint = null, bool? allowPlain = null, bool? trustNewKey = null) =>
		new { kind, address = WithFileServersAttribute.Host, port, user = "renter", secret = password, folder = folder ?? FolderAt(port), fingerprint, allowPlain = allowPlain ?? port == 2123, trustNewKey };

	private async Task<HttpClient> SetUpPanelAsync()
	{
		_panel.Addon.Start();
		await Eventually(() => File.Exists(Path.Combine(_panel.AddonFolder, "snapshot.msg")));
		var browser = _panel.Browser();
		(await browser.PostAsJsonAsync("/api/setup", _panel.SetupBody())).EnsureSuccessStatusCode();
		return browser;
	}

	private async Task<HttpClient> SetUpAsync(string kind, int port)
	{
		var browser = await SetUpPanelAsync();
		var look = await browser.PostAsJsonAsync("/api/servers/look", Access(kind, port));
		Assert.True(look.IsSuccessStatusCode, await look.Content.ReadAsStringAsync());
		var found = await look.Content.ReadFromJsonAsync<JsonElement>();
		var folder = found.GetProperty("folder").GetString()!;
		Assert.EndsWith("/server", folder);
		Assert.True(found.GetProperty("hasAddon").GetBoolean());
		var fingerprint = found.GetProperty("fingerprint").GetString()!;
		if (port == 2123) Assert.Equal("", fingerprint); else Assert.StartsWith("SHA256:", fingerprint);

		(await browser.PostAsJsonAsync("/api/servers", new { name = "Rented", host = Access(kind, port, folder: folder, fingerprint: fingerprint) })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game is { Status: ServerStatus.Online, Ranks: not null, About: not null });
		return browser;
	}

	[WithFileServers]
	[InlineData("sftp", 2222)]
	[InlineData("ftp", 2121)]
	public async Task The_live_connection_takes_over_and_gives_back(string kind, int port)
	{
		_panel.Dispose();
		_panel = new PanelFixture { PublicUrl = "https://panel.example.com", Waits = Impatient with { FilePoll = TimeSpan.FromSeconds(1) } };
		Directory.CreateDirectory(Path.Combine(_panel.ServerFolder, "mounts", "quake"));
		var browser = await SetUpAsync(kind, port);

		// The server runs, and only its host can stop it. The plugin waits there for the next start.
		(await browser.PostAsync(One + "/live-connection", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null, 30);
		Assert.Null(_panel.First.Control.Problem);
		var live = await browser.GetFromJsonAsync<JsonElement>(One + "/live-connection");
		Assert.Equal((true, false), (live.GetProperty("isAdded").GetBoolean(), live.GetProperty("isConnected").GetBoolean()));
		var key = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(_panel.AddonFolder, "link.json"))).GetProperty("key").GetString()!;

		using (var plugin = await _panel.ConnectPluginAsync(key, version: 2, addon: _panel.Addon))
		{
			await Eventually(() => _panel.Services.GetRequiredService<PluginLinks>().Find("s001") is { IsLive: true });
			await HangUpAsync(kind);
			Assert.Equal(HttpStatusCode.OK, (await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 })).StatusCode);
		}
		var unban = await CommandAsync(browser, "unban", new { steamId = Player });
		Assert.Equal((HttpStatusCode.OK, $"Unbanned {Player}."), (unban.StatusCode, await MessageOf(unban)));
		Assert.Equal(["ban", "unban"], _panel.Addon.Received.Select(c => c.Type));

		(await browser.DeleteAsync(One + "/live-connection")).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null, 30);
		Assert.Empty(Directory.GetFiles(Path.Combine(_panel.ServerFolder, "mounts"), "*", SearchOption.AllDirectories));
		Assert.False(File.Exists(Path.Combine(_panel.AddonFolder, "link.json")));
	}

	[WithFileServers]
	[InlineData("sftp", 2222)]
	[InlineData("ftp", 2121)]
	public async Task Installs_the_addon_once_the_server_is_off(string kind, int port)
	{
		var gamemode = Directory.CreateDirectory(Path.Combine(_panel.ServerFolder, "addons", "sandbox")).FullName;
		File.WriteAllText(Path.Combine(gamemode, "sandbox.sbproj"), "{}");
		var browser = await SetUpAsync(kind, port);
		(await browser.PostAsync(One + "/addon", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control is { Busy: null, Problem: not null });
		Assert.Contains("Stop the server at your host first", _panel.First.Control.Problem?.ToString(), StringComparison.Ordinal);
		Assert.False(Directory.Exists(Path.Combine(gamemode, "Assets")));

		_panel.Addon.Dispose(); // No more heartbeats.
		await Eventually(() => _panel.Game.Status == ServerStatus.Offline, 20);
		(await browser.PostAsync(One + "/addon", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null, 30);
		Assert.Null(_panel.First.Control.Problem);
		Assert.Equal("current", (await browser.GetFromJsonAsync<JsonElement>(One + "/addon")).GetProperty("state").GetString());
		Assert.True(File.Exists(Path.Combine(gamemode, "Assets", "boxkeeper", "core", "frame.server.csx")));
	}

	[WithFileServers]
	[InlineData("sftp", 2222)]
	[InlineData("sftp", 2223)]
	[InlineData("ftp", 2121)]
	[InlineData("ftp", 2123)]
	public async Task Staff_can_run_a_server_through_its_files(string kind, int port)
	{
		var saves = Path.Combine(_panel.ServerFolder, "data", "facepunch", "sandbox", "saves");
		Directory.CreateDirectory(saves);
		File.WriteAllText(Path.Combine(saves, "a castle ü.json"), "one");
		var large = new byte[3 * 1024 * 1024];
		Random.Shared.NextBytes(large);
		File.WriteAllBytes(Path.Combine(saves, "large.bin"), large);

		var logs = Directory.CreateDirectory(Path.Combine(_panel.ServerFolder, "logs")).FullName;
		foreach (var log in new[] { "sbox-server.log", "sbox-server-2026-12-31.9.log", "sbox-server-2026-12-31.10.log" }) File.WriteAllText(Path.Combine(logs, log), $"This is {log}\t\r\n");

		var browser = await SetUpAsync(kind, port);
		Assert.Equal(3, (await browser.GetFromJsonAsync<JsonElement>(One + "/logs")).GetArrayLength());
		Assert.Equal("This is sbox-server-2026-12-31.10.log\n", (await browser.GetFromJsonAsync<JsonElement>(One + "/logs/sbox-server-2026-12-31.10.log")).GetProperty("text").GetString());
		var mod = await _panel.SteamBrowserAsync(Mod);
		var response = await CommandAsync(mod, "ban", new { steamId = Player, minutes = 60, reason = "Prop spam" });
		Assert.Equal((HttpStatusCode.OK, "Banned Pat."), (response.StatusCode, await MessageOf(response)));
		Assert.Empty(Directory.GetFiles(Path.Combine(_panel.AddonFolder, "inbox")));

		_panel.Addon.Emit(new AddonEvent(0, 0, "player.join", null, Mod, "Moe", null, null, null, null, null, "Moe joined."));
		await Eventually(() => browser.GetStringAsync(One + "/activity").Result.Contains("Moe joined.", StringComparison.Ordinal));

		// Nothing that needs the program itself
		var server = await browser.GetFromJsonAsync<JsonElement>(One);
		Assert.False(server.GetProperty("canPower").GetBoolean());
		foreach (var part in new[] { "/start", "/stop", "/restart", "/update" }) Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync(One + part, null)).StatusCode);

		(await browser.PostAsync(One + "/backups", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null);
		var name = (await browser.GetFromJsonAsync<JsonElement>(One + "/backups"))[0].GetProperty("name").GetString()!;
		File.WriteAllText(Path.Combine(saves, "a castle ü.json"), "two");
		File.Delete(Path.Combine(saves, "large.bin"));
		_panel.Addon.Silent = true;
		await Eventually(() => _panel.Game.Status == ServerStatus.Offline);
		(await browser.PostAsync($"{One}/backups/{name}/restore", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null, 20);
		Assert.Equal("one", File.ReadAllText(Path.Combine(saves, "a castle ü.json")));
		Assert.Equal(large, File.ReadAllBytes(Path.Combine(saves, "large.bin")));
		Assert.DoesNotContain(Directory.GetFiles(saves), f => f.EndsWith(".tmp", StringComparison.Ordinal));
		Assert.Null(_panel.Game.Trouble);
	}

	[WithFileServers]
	[InlineData("sftp", 2222)]
	[InlineData("ftp", 2121)]
	public async Task Connects_again_after_the_host_hung_up(string kind, int port)
	{
		var browser = await SetUpAsync(kind, port);
		Assert.True(await HangUpAsync(kind));
		var response = await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 });
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
	}

	[WithFileServers]
	[InlineData("sftp", 2222)]
	[InlineData("ftp", 2121)]
	public async Task Nothing_is_lost_when_the_connection_keeps_dropping(string kind, int port)
	{
		await SetUpAsync(kind, port);
		await Eventually(() => _panel.Joins().Count == 1); // Pat, who is there from the start.
		var (addon, joined) = _panel.LiveOnWithoutPanel();
		using (addon)
		{
			var cut = 0;
			for (var i = 0; i < 12; i++)
			{
				if (await HangUpAsync(kind)) cut++;
				await Task.Delay(150);
			}
			Assert.InRange(cut, 2, 12);
			await Eventually(() => _panel.Joins().Count >= joined.Count + 1, 60);
			Assert.Equal(joined, _panel.Joins().Skip(1));
			await Eventually(() => _panel.Game.Bans!.Entries.Count == 1 && _panel.Game.Status == ServerStatus.Online);
		}
	}

	[WithFileServers]
	[InlineData("sftp", 2222)]
	[InlineData("sftp", 2223)]
	[InlineData("ftp", 2121)]
	public async Task A_wrong_password_says_so(string kind, int port)
	{
		var browser = await SetUpPanelAsync();
		var response = await browser.PostAsJsonAsync("/api/servers/look", Access(kind, port, password: "wrong"));
		Assert.Equal((HttpStatusCode.Conflict, "The host doesn't accept this username or password."), (response.StatusCode, await MessageOf(response)));
	}

	[WithFileServers]
	[InlineData("sftp", 2222)]
	[InlineData("ftp", 2121)]
	public async Task Another_key_than_last_time_is_refused(string kind, int port)
	{
		var browser = await SetUpPanelAsync();
		var folder = FolderAt(port) + "/server";
		(await browser.PostAsJsonAsync("/api/servers", new { host = Access(kind, port, folder: folder, fingerprint: "SHA256:something") })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Unreachable);
		Assert.Contains("isn't the one from last time", _panel.Game.Trouble?.ToString());

		Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsJsonAsync(One + "/connection", Access(kind, port, folder: folder))).StatusCode);
		var trusted = await browser.PostAsJsonAsync(One + "/connection", Access(kind, port, password: "", folder: folder, trustNewKey: true));
		Assert.True(trusted.IsSuccessStatusCode, await trusted.Content.ReadAsStringAsync());
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
	}

	[WithFileServers]
	[InlineData(false)]
	public async Task Ftp_without_encryption_is_only_used_when_asked_for(bool allowPlain)
	{
		var browser = await SetUpPanelAsync();
		var response = await browser.PostAsJsonAsync("/api/servers/look", Access("ftp", 2123, allowPlain: allowPlain));
		Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
		Assert.Contains("no encryption", await MessageOf(response));
	}

	[WithFileServers]
	[InlineData("ftp", 2122)]
	public async Task Ftp_that_wants_the_same_tls_session_points_to_sftp(string kind, int port)
	{
		var browser = await SetUpPanelAsync();
		var response = await browser.PostAsJsonAsync("/api/servers/look", Access(kind, port));
		Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
		Assert.Contains("TLS session reuse", await MessageOf(response));
	}

	[WithFileServers]
	[InlineData("sftp", 2222)]
	public async Task Looks_where_the_username_starts(string kind, int port)
	{
		var folder = Directory.CreateDirectory("/home/renter/a-server");
		File.WriteAllText(Path.Combine(folder.FullName, "sbox-server.exe"), "");
		var browser = await SetUpPanelAsync();
		var found = await (await browser.PostAsJsonAsync("/api/servers/look", Access(kind, port, folder: ""))).Content.ReadFromJsonAsync<JsonElement>();
		Assert.Equal(("home/renter/a-server", false), (found.GetProperty("folder").GetString(), found.GetProperty("hasAddon").GetBoolean()));
	}
}
