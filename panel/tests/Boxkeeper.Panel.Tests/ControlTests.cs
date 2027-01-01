using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

public sealed class ControlTests : IDisposable
{
	private const string Hook = "https://discord.com/api/webhooks/123456789012345678/abcdefghijklmnopqrstuvwxyz-ABCDEFGHIJ_0123456789";

	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private static async Task<JsonElement> GetAsync(HttpClient browser, string address) => await browser.GetFromJsonAsync<JsonElement>(address);

	private async Task<HttpClient> RunningAsync(string extra = "")
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { Extra = extra });
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.Game.About is not null);
		return browser;
	}

	private Task IdleAsync() => Eventually(() => _panel.First.Control.Busy is null);

	// Who may do what

	/// <summary>Every address, so that a new one can't be forgotten.</summary>
	private List<(string Method, string Address)> Everything() =>
	[
		.. _panel.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
			.Where(e => e.RoutePattern.RawText!.StartsWith("/api/", StringComparison.Ordinal))
			.SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (m, e.RoutePattern.RawText!)))
			.Select(e => (e.m, e.Item2.TrimEnd('/').Replace("{server}", "s001").Replace("{type}", "ban").Replace("{steamId}", Player).Replace("{name}", "x.zip").Replace("{id}", "x").Replace("{id:long}", "1").Replace("{item}", "123456"))),
	];

	private static async Task<HttpStatusCode> TryAsync(HttpClient browser, string method, string address)
	{
		using var request = new HttpRequestMessage(new HttpMethod(method), address);
		if (method == "POST") request.Content = JsonContent.Create(new { });
		using var response = await browser.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
		return response.StatusCode;
	}

	/// <summary>Someone who tries too often there has to wait, so this only looks at the first few answers. PublicApiTests has the rest.</summary>
	private static bool IsForKeys(string address) => address.StartsWith("/api/v1/", StringComparison.Ordinal);

	[Fact]
	public async Task Only_the_sign_in_pages_are_open_to_strangers()
	{
		await _panel.SetUpAsync();
		var stranger = _panel.Browser();
		string[] open = ["/api/session", "/api/setup", "/api/setup/check", "/api/login", "/api/logout", "/api/auth/steam", "/api/auth/steam/callback", "/api/appeal"];
		var closed = Everything().Where(e => !open.Contains(e.Address)).ToList();
		Assert.True(closed.Count > 40, $"Only found {closed.Count} addresses.");
		foreach (var (method, address) in closed) Assert.True(HttpStatusCode.Unauthorized == await TryAsync(stranger, method, address) || IsForKeys(address), $"{method} {address}");

		// Anyone can sign in with Steam. Without a rank, that opens nothing more.
		var player = await _panel.SteamBrowserAsync(Player);
		foreach (var (method, address) in closed.Where(e => !IsForKeys(e.Address))) Assert.True(await TryAsync(player, method, address) is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Unauthorized, $"{method} {address} for someone without a rank");
	}

	[Fact]
	public async Task Moderators_and_other_owners_cannot_run_the_panel()
	{
		await _panel.SetUpAsync();
		var mod = await _panel.SteamBrowserAsync(Mod);
		foreach (var part in new[] { "/console", "/config", "/workshop", "/backups", "/schedule", "/webhooks", "/update", "/permissions" })
			Assert.True(HttpStatusCode.Forbidden == await TryAsync(mod, "GET", One + part), part);

		// An owner in the game controls that server, but not the panel.
		var owner = await _panel.SteamBrowserAsync(Owner);
		Assert.Equal(HttpStatusCode.OK, await TryAsync(owner, "GET", One + "/config"));
		foreach (var (method, address) in new[] { ("GET", "/api/panel"), ("POST", "/api/panel/owners"), ("POST", "/api/panel/password"), ("POST", "/api/servers"), ("DELETE", One) })
			Assert.True(HttpStatusCode.Forbidden == await TryAsync(owner, method, address), address);
		Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync(One + "/config", new { extra = "+exec evil" })).StatusCode);
		Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(One + "/config", new { game = Path.Combine(_panel.Folder, "x.sbproj") })).StatusCode);
		Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(One + "/config", new { name = "New name" })).StatusCode);
	}

	[Fact]
	public async Task Staff_of_one_server_cannot_see_another()
	{
		var recovery = await _panel.SetUpAsync();
		var folder = Path.Combine(_panel.Folder, "second");
		Directory.CreateDirectory(folder);
		foreach (var file in Directory.GetFiles(_panel.ServerFolder, "sbox-server*")) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
		(await recovery.PostAsJsonAsync("/api/servers", new { folder })).EnsureSuccessStatusCode();
		Assert.Equal(HttpStatusCode.BadRequest, (await recovery.PostAsJsonAsync("/api/servers", new { folder })).StatusCode); // twice

		Assert.Equal(2, (await GetAsync(recovery, "/api/servers")).GetArrayLength());
		var second = _panel.Servers.Find("s002")!.Game.Config;
		Assert.Equal((27017, 27018), (second.Port, second.QueryPort));

		var mod = await _panel.SteamBrowserAsync(Mod);
		Assert.Equal(1, (await GetAsync(mod, "/api/servers")).GetArrayLength());
		Assert.Equal(HttpStatusCode.NotFound, await TryAsync(mod, "GET", "/api/servers/s002"));
		Assert.Equal(HttpStatusCode.NotFound, await TryAsync(mod, "GET", "/api/servers/s999"));

		Assert.Equal(HttpStatusCode.NoContent, await TryAsync(recovery, "DELETE", "/api/servers/s002"));
		Assert.True(File.Exists(Path.Combine(folder, "sbox-server.dll")));
		Assert.Equal(1, (await GetAsync(recovery, "/api/servers")).GetArrayLength());
	}

	[Fact]
	public async Task Panel_owners_and_the_password_can_change()
	{
		var recovery = await _panel.SetUpAsync();
		var other = _panel.Browser();
		(await other.PostAsJsonAsync("/api/login", new { password = Password })).EnsureSuccessStatusCode();

		Assert.Equal(HttpStatusCode.BadRequest, (await recovery.PostAsJsonAsync("/api/panel/password", new { current = "wrong", password = "a new password" })).StatusCode);
		(await recovery.PostAsJsonAsync("/api/panel/password", new { current = Password, password = "a new password" })).EnsureSuccessStatusCode();
		Assert.Equal("signed-in", await StateOf(recovery));
		Assert.Equal("signed-out", await StateOf(other));

		var player = await _panel.SteamBrowserAsync(Player);
		Assert.Equal("no-access", await StateOf(player));
		(await recovery.PostAsJsonAsync("/api/panel/owners", new { steamId = Player, name = "Pat" })).EnsureSuccessStatusCode();
		Assert.Equal("signed-in", await StateOf(player));

		// Owning the panel doesn't give a rank in the game until they ask for it.
		Assert.Equal(HttpStatusCode.Forbidden, (await CommandAsync(player, "ban", new { steamId = Mod, minutes = 0 })).StatusCode);
		(await player.PostAsync(One + "/claim", null)).EnsureSuccessStatusCode();
		Assert.Equal(HttpStatusCode.OK, (await CommandAsync(player, "ban", new { steamId = Mod, minutes = 0 })).StatusCode);

		(await recovery.DeleteAsync("/api/panel/owners/" + Player)).EnsureSuccessStatusCode();
		Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(player, "GET", "/api/panel"));
	}

	[Fact]
	public async Task Commands_follow_what_the_addon_says_it_can_do()
	{
		var browser = await _panel.SetUpAsync();
		Assert.Equal(HttpStatusCode.NotFound, (await CommandAsync(browser, "teapot.boil")).StatusCode);
		Assert.Equal(HttpStatusCode.Conflict, (await CommandAsync(browser, "goto", new { steamId = Player })).StatusCode);
		Assert.Equal(HttpStatusCode.Conflict, (await CommandAsync(browser, "report", new { steamId = Player, text = "x" })).StatusCode);
		Assert.Empty(_panel.Addon.Received);

		Assert.Equal(HttpStatusCode.OK, (await CommandAsync(browser, "props.freezeall")).StatusCode);
		Assert.Equal(HttpStatusCode.OK, (await CommandAsync(browser, "note", new { steamId = Player, text = "Friendly" })).StatusCode);
		await Eventually(() => _panel.Game.History!.Entries.Count == 1);
		Assert.Equal("Friendly", (await GetAsync(browser, $"{One}/players/{Player}")).GetProperty("records")[0].GetProperty("reason").GetString());
	}

	[Fact]
	public async Task The_log_can_be_searched_and_hides_what_someone_may_not_read()
	{
		var browser = await _panel.SetUpAsync();
		await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0, reason = "100%_sure" });
		await CommandAsync(browser, "note", new { steamId = Player, text = "secret note" });
		await _panel.Servers.ChangeAsync(_panel.First, c => c);
		_panel.Game.Log("panel.console", null, $"secret command");

		async Task<int> Count(HttpClient who, string query) => (await GetAsync(who, $"{One}/activity?{query}")).GetArrayLength();
		Assert.Equal(1, await Count(browser, "group=bans"));
		Assert.Equal(1, await Count(browser, "search=100%25_s"));
		Assert.Equal(0, await Count(browser, "search=1%25sure"));
		Assert.Equal(1, await Count(browser, "search=secret+note"));
		Assert.Equal(1, await Count(browser, "search=secret+command"));

		var admin = await _panel.SteamBrowserAsync(Admin);
		Assert.Equal(1, await Count(admin, "search=secret+note"));
		Assert.Equal(0, await Count(admin, "search=secret+command"));
		Assert.Equal(0, await Count(admin, "group=changes&search=secret"));
		Assert.Equal(HttpStatusCode.BadRequest, await TryAsync(admin, "GET", One + "/activity?group=nothing"));

		// Moderators can't read the log in the game either. Staff chat is their own.
		await CommandAsync(browser, "staff.say", new { text = "hello staff" });
		await Eventually(() => Count(browser, "search=hello").Result == 1);
		var mod = await _panel.SteamBrowserAsync(Mod);
		Assert.Equal(1, await Count(mod, ""));
		Assert.Equal(1, await Count(mod, "group=staff"));
		Assert.Equal(0, await Count(mod, "group=bans"));
		Assert.False((await GetAsync(mod, One)).GetProperty("canReadLog").GetBoolean());
		Assert.True((await GetAsync(admin, One)).GetProperty("canReadLog").GetBoolean());
	}

	[Fact]
	public async Task A_lost_password_for_joining_keeps_the_server_from_starting_open()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		(await browser.PostAsJsonAsync(One + "/config", new { password = "friends", startWithPanel = true })).EnsureSuccessStatusCode();

		// The panel's keys are gone, as on another computer.
		var database = _panel.Services.GetRequiredService<Database>();
		await _panel.Servers.StopAsync(CancellationToken.None);
		var saved = System.Text.Json.Nodes.JsonNode.Parse(database.Servers()[0])!;
		saved["password"] = "written with other keys";
		database.SaveServer("s001", saved.ToJsonString());
		await _panel.Servers.StartAsync(CancellationToken.None);

		await Eventually(() => _panel.First.Control is { Busy: null, Problem: not null });
		Assert.Contains("password for joining", _panel.First.Control.Problem?.ToString(), StringComparison.Ordinal);
		Assert.False(_panel.Game.Power!.IsRunning);

		// Changing something else doesn't make it forget.
		(await browser.PostAsJsonAsync(One + "/config", new { maxPlayers = 8 })).EnsureSuccessStatusCode();
		Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync(One + "/start", null)).StatusCode);
		(await browser.PostAsJsonAsync(One + "/config", new { password = "" })).EnsureSuccessStatusCode();
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();
	}

	[Fact]
	public async Task Remembers_who_played_and_for_how_long()
	{
		var browser = await _panel.SetUpAsync();
		var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		void Say(string type, string id, string name, long at) => _panel.Addon.Emit(new AddonEvent(0, at, type, null, id, name, null, null, null, null, null, name));
		Say("player.join", Mod, "Quinn", now - 1000);
		Say("player.leave", Mod, "Quinn", now - 400);
		Say("player.join", Mod, "Quinn the 2nd", now - 100);
		await Eventually(() => GetAsync(browser, One + "/players?search=2nd").Result.GetArrayLength() == 1);
		var found = (await GetAsync(browser, One + "/players?search=" + Mod))[0];
		Assert.Equal((600, 2), (found.GetProperty("seconds").GetInt32(), found.GetProperty("visits").GetInt32()));
		Assert.Equal(0, (await GetAsync(browser, One + "/players?search=%25")).GetArrayLength());
	}

	// Console and settings

	[Fact]
	public async Task The_console_works_and_never_shows_the_password()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		(await browser.PostAsJsonAsync(One + "/config", new { password = "hunter2hunter2", token = "ABCDEF0123456789" })).EnsureSuccessStatusCode();
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		foreach (var command in new[] { "status", "sv_password", "sv_password other", "say hunter2hunter2" })
			Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsJsonAsync(One + "/console", new { command })).StatusCode);
		await Eventually(() => _panel.Game.Console.Since(0).Any(l => l.Text.StartsWith("Unknown command: say", StringComparison.Ordinal)));

		var lines = string.Join('\n', _panel.Game.Console.Since(0).Select(l => l.Text));
		Assert.Contains("> status", lines);
		Assert.Contains("sv_password = \"•••\"", lines);
		foreach (var secret in new[] { "hunter2", "ABCDEF", "other" }) Assert.DoesNotContain(secret, lines);
		Assert.DoesNotContain("hunter2", (await GetAsync(browser, One + "/activity")).ToString());
		Assert.DoesNotContain("hunter2", (await GetAsync(browser, One + "/config")).ToString());

		foreach (var bad in new[] { "", " ", "say hi\nquit", new string('x', 501) })
			Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync(One + "/console", new { command = bad })).StatusCode);
	}

	[Fact]
	public async Task Console_lines_arrive_live_for_those_who_may_see_them()
	{
		var browser = await RunningAsync();
		using var stream = new StreamReader(await browser.GetStreamAsync(One + "/live"));
		await browser.PostAsJsonAsync(One + "/console", new { command = "status" });
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		while (!(await stream.ReadLineAsync(timeout.Token))!.Contains("players", StringComparison.Ordinal)) { }
	}

	[Theory]
	[InlineData("name", "+sv_password x")]
	[InlineData("name", "a\"b")]
	[InlineData("name", " ")]
	[InlineData("game", "sandbox")]
	[InlineData("game", "../../evil.sbproj")]
	[InlineData("map", "a map")]
	[InlineData("password", "two words")]
	[InlineData("password", "-flag")]
	[InlineData("token", "abc def")]
	public async Task Settings_that_could_break_the_command_line_are_refused(string name, string value)
	{
		var browser = await _panel.SetUpAsync();
		var before = _panel.Game.Config;
		Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync(One + "/config", new Dictionary<string, string> { [name] = value })).StatusCode);
		Assert.Equal(before, _panel.Game.Config);
	}

	[Fact]
	public async Task Changed_settings_are_used_at_the_next_start_and_survive_a_restart_of_the_panel()
	{
		var browser = await RunningAsync();
		Assert.False((await GetAsync(browser, One)).GetProperty("needsRestart").GetBoolean());
		(await browser.PostAsJsonAsync(One + "/config", new { name = "Better name", maxPlayers = 12, password = "openSesame", port = 30000 })).EnsureSuccessStatusCode();
		Assert.True((await GetAsync(browser, One)).GetProperty("needsRestart").GetBoolean());

		Assert.Equal(HttpStatusCode.Accepted, (await browser.PostAsync(One + "/restart", null)).StatusCode);
		await Eventually(() => _panel.Game.Console.Since(0).Any(l => l.Text.Contains("+hostname Better name +maxplayers 12 +sv_password ••• +port 30000", StringComparison.Ordinal)), 20);

		Assert.DoesNotContain("openSesame", _panel.Saved(), StringComparison.Ordinal);
		await using var again = await _panel.RestartAsync();
		Assert.Equal("openSesame", again.Services.GetRequiredService<ServerList>().All[0].Game.Config.Password);
	}

	[Fact]
	public async Task A_crashed_server_comes_back_but_not_for_ever()
	{
		var browser = await RunningAsync();
		await browser.PostAsJsonAsync(One + "/console", new { command = "crash" });
		await Eventually(() => _panel.Game.Power!.StartedAt > _panel.Game.Power.StoppedAt && _panel.Game.Power.IsRunning);

		await browser.PostAsync(One + "/stop", null);
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { Extra = "+crash" });
		await browser.PostAsync(One + "/start", null);
		await Eventually(() => GetAsync(browser, One + "/activity?search=keeps+stopping").Result.GetArrayLength() == 1);
		await Task.Delay(500);
		Assert.False(_panel.Game.Power!.IsRunning);
	}

	[Fact]
	public async Task A_server_that_crashes_while_the_panel_is_busy_comes_back_afterwards()
	{
		var browser = await RunningAsync();
		var done = new TaskCompletionSource();
		Assert.Null(_panel.First.Control.Begin($"Backing up", _ => done.Task));
		await browser.PostAsJsonAsync(One + "/console", new { command = "crash" });
		await Eventually(() => !_panel.Game.Power!.IsRunning);
		await Task.Delay(400); // Longer than the panel waits after a crash.
		Assert.False(_panel.Game.Power!.IsRunning);
		done.SetResult();
		await Eventually(() => _panel.Game.Power!.IsRunning);
	}

	/// <summary>The real server sometimes crashes after it has closed everything.</summary>
	[Fact]
	public async Task A_server_that_crashes_while_it_closes_stays_off()
	{
		var browser = await RunningAsync("+badquit");
		foreach (var how in new[] { "quit", "status; Quit" })
		{
			await browser.PostAsJsonAsync(One + "/console", new { command = how });
			await Eventually(() => !_panel.Game.Power!.IsRunning);
			await Task.Delay(500); // Longer than the panel waits after a crash.
			Assert.False(_panel.Game.Power!.IsRunning, how);
			Assert.Null(_panel.Game.Power.LastFailure);
			await browser.PostAsync(One + "/start", null);
			await Eventually(() => _panel.Game.Power!.IsRunning);
		}
		Assert.Equal(0, (await GetAsync(browser, One + "/activity?search=by+itself")).GetArrayLength());

		// After a new start, a crash is a crash again.
		await browser.PostAsJsonAsync(One + "/console", new { command = "crash" });
		await Eventually(() => _panel.Game.Power!.StartedAt > _panel.Game.Power.StoppedAt && _panel.Game.Power.IsRunning);
	}

	[Fact]
	public async Task A_closed_page_leaves_nothing_behind()
	{
		var browser = await _panel.SetUpAsync();
		object[] sources = [_panel.Servers, _panel.Game, _panel.Services.GetRequiredService<SharingStore>(), _panel.Services.GetRequiredService<SharedLists>(),
			_panel.Services.GetRequiredService<Playtime>(), _panel.Services.GetRequiredService<Appeals>()];
		List<int> Listeners() => [.. sources.Select(s => (s.GetType().GetField("Changed", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(s) as Delegate)?.GetInvocationList().Length ?? 0)];
		var before = Listeners();
		using (var stream = new StreamReader(await browser.GetStreamAsync(One + "/live")))
		{
			await stream.ReadLineAsync();
			Assert.All(Listeners().Zip(before), pair => Assert.True(pair.First > pair.Second));
		}
		await Eventually(() => Listeners().SequenceEqual(before));
	}

	// Backups

	[Fact]
	public async Task Backups_bring_back_what_was_there()
	{
		var browser = await RunningAsync();
		var save = Path.Combine(_panel.ServerFolder, "data", "facepunch", "sandbox", "save.json");
		var users = Path.Combine(_panel.ServerFolder, "config", "users.json");
		Directory.CreateDirectory(Path.GetDirectoryName(users)!);
		File.WriteAllText(save, "before");
		File.WriteAllText(users, "[]");
		File.WriteAllText(Path.Combine(_panel.ServerFolder, "config", "video.json"), "mine");

		Assert.Equal(HttpStatusCode.Accepted, (await browser.PostAsync(One + "/backups", null)).StatusCode);
		await Eventually(() => GetAsync(browser, One + "/backups").Result.GetArrayLength() == 1);
		await IdleAsync();
		var name = (await GetAsync(browser, One + "/backups"))[0].GetProperty("name").GetString()!;
		using (var zip = new ZipArchive(await browser.GetStreamAsync($"{One}/backups/{name}")))
		{
			var names = zip.Entries.Select(e => e.FullName).ToList();
			Assert.Contains("data/facepunch/sandbox/boxkeeper/state/bans.msg", names);
			Assert.Contains("config/users.json", names);
			Assert.DoesNotContain(names, n => n.Contains("inbox") || n.Contains("events") || n.Contains("snapshot") || n.Contains("video"));
		}

		File.WriteAllText(save, "after");
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { KeepBackups = 1 });
		Assert.Equal(HttpStatusCode.Accepted, (await browser.PostAsync($"{One}/backups/{name}/restore", null)).StatusCode);
		await Eventually(() => File.ReadAllText(save) == "before", 20);
		await IdleAsync();
		Assert.True(_panel.Game.Power!.IsRunning);
		var kinds = (await GetAsync(browser, One + "/backups")).EnumerateArray().Select(b => b.GetProperty("kind").GetString()).ToList();
		Assert.Contains("before-restore", kinds);
		Assert.Null(_panel.First.Control.Problem);

		foreach (var bad in new[] { "..%2F..%2Fboxkeeper.db", "nothing.zip" }) Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{One}/backups/{bad}")).StatusCode);
	}

	[Fact]
	public async Task A_tampered_backup_cannot_write_outside_the_server()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		var place = Path.Combine(_panel.Folder, "panel", "backups", "s001");
		Directory.CreateDirectory(place);
		Directory.CreateDirectory(Path.Combine(_panel.ServerFolder, "data", "x"));
		File.WriteAllText(Path.Combine(_panel.ServerFolder, "data", "x", "old"), "old");
		const string Name = "2026-01-02_03-04-05_manual.zip";
		await using (var zip = await ZipFile.OpenAsync(Path.Combine(place, Name), ZipArchiveMode.Create))
			foreach (var path in new[] { "data/../../escaped", "data/ok.txt", "sbox-server.exe", "../escaped", "config/evil.json", "data/x/../../../escaped" })
				await using (var writer = new StreamWriter(await zip.CreateEntry(path).OpenAsync())) await writer.WriteAsync("evil");

		await browser.PostAsync($"{One}/backups/{Name}/restore", null);
		await Eventually(() => File.Exists(Path.Combine(_panel.ServerFolder, "data", "ok.txt")));
		await IdleAsync();
		Assert.Empty(Directory.GetFiles(_panel.Folder, "escaped*", SearchOption.AllDirectories));
		Assert.False(File.Exists(Path.Combine(_panel.ServerFolder, "config", "evil.json")));
		Assert.True(new FileInfo(Path.Combine(_panel.ServerFolder, "sbox-server.dll")).Length > 100);
	}

	// Schedule

	[Theory]
	[InlineData("04:00", new int[0], "2026-12-27T03:00:00Z", "2026-12-27T04:00:00Z")]
	[InlineData("04:00", new int[0], "2026-12-27T04:00:00Z", "2026-12-28T04:00:00Z")]
	[InlineData("04:00", new[] { 3 }, "2026-12-27T03:00:00Z", "2026-12-30T04:00:00Z")]
	[InlineData("04:00", new[] { 0 }, "2026-12-27T05:00:00Z", "2027-01-03T04:00:00Z")]
	public void Finds_the_next_time(string time, int[] days, string after, string expected) =>
		Assert.Equal(DateTimeOffset.Parse(expected), new ScheduledJob { Time = time, Days = [.. days] }.Next(DateTimeOffset.Parse(after), TimeZoneInfo.Utc));

	[Fact]
	public void Clock_changes_do_not_lose_or_repeat_a_restart()
	{
		var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
		var job = new ScheduledJob { Time = "02:30" };

		// 29 March 2026: 02:30 doesn't exist. 25 October 2026: it happens twice.
		var spring = job.Next(DateTimeOffset.Parse("2026-03-28T12:00:00Z"), berlin);
		Assert.Equal(DateTimeOffset.Parse("2026-03-29T01:30:00Z"), spring);
		var autumn = job.Next(DateTimeOffset.Parse("2026-10-24T12:00:00Z"), berlin);
		Assert.Equal(DateTimeOffset.Parse("2026-10-26T01:30:00Z"), job.Next(autumn, berlin));
	}

	[Theory]
	[InlineData(15, new int[0], "2026-12-27T03:00:00Z", "2026-12-27T03:15:00Z")]
	[InlineData(15, new int[0], "2026-12-27T03:14:59Z", "2026-12-27T03:15:00Z")]
	[InlineData(1, new int[0], "2026-12-27T03:14:59Z", "2026-12-27T03:15:00Z")]
	[InlineData(7, new int[0], "2026-12-27T23:58:00Z", "2026-12-28T00:00:00Z")] // It starts again at midnight.
	[InlineData(360, new int[0], "2026-12-27T07:00:00Z", "2026-12-27T12:00:00Z")]
	[InlineData(1440, new int[0], "2026-12-27T07:00:00Z", "2026-12-28T00:00:00Z")]
	[InlineData(60, new[] { 3 }, "2026-12-27T07:00:00Z", "2026-12-30T00:00:00Z")]
	[InlineData(60, new[] { 0 }, "2026-12-27T23:30:00Z", "2027-01-03T00:00:00Z")]
	public void Finds_the_next_time_of_something_that_repeats(int every, int[] days, string after, string expected) =>
		Assert.Equal(DateTimeOffset.Parse(expected), new ScheduledJob { Every = every, Time = "", Days = [.. days] }.Next(DateTimeOffset.Parse(after), TimeZoneInfo.Utc));

	[Theory]
	[InlineData("2026-03-28T22:00:00Z", 23)]
	[InlineData("2026-10-24T21:00:00Z", 25)]
	public void Something_that_repeats_has_no_gap_when_the_clocks_change(string midnight, int hours)
	{
		var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
		var job = new ScheduledJob { Every = 30 };
		var at = DateTimeOffset.Parse(midnight);
		for (var i = 0; i < (hours * 2) + 10; i++)
		{
			var next = job.Next(at, berlin);
			Assert.Equal(TimeSpan.FromMinutes(30), next - at);
			at = next;
		}
	}

	[Fact]
	public async Task Messages_take_turns_and_stay_out_of_the_log()
	{
		var browser = await _panel.SetUpAsync();
		_panel.Addon.Players.Clear();
		_panel.Addon.Rev++;
		var now = _panel.Clock.GetUtcNow();
		var start = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
		_panel.Clock.MoveTo(start);
		(await browser.PostAsJsonAsync(One + "/schedule", new { kind = "message", every = 10, messages = new[] { "First", "Second" } })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Snapshot is { Players.Count: 0 });
		await Task.Delay(300);
		List<string?> Told() => [.. _panel.Addon.Received.ToArray().Where(c => c.Type == "announce" && c.Args.Quiet == true).Select(c => c.Args.Text)];

		// Nobody is there to read the first ones.
		_panel.Clock.MoveTo(start.AddMinutes(10).AddSeconds(1));
		await Task.Delay(300);
		Assert.Empty(Told());
		_panel.Addon.Players.Add(new OnlinePlayer(Player, "Pat", "player", 20, 0));
		await Eventually(() => _panel.Game.Snapshot is { Players.Count: 1 });
		for (var i = 2; i < 5; i++)
		{
			_panel.Clock.MoveTo(start.AddMinutes(i * 10).AddSeconds(1));
			await Eventually(() => Told().Count == i - 1);
		}
		Assert.Equal(["First", "Second", "First"], Told());
		Assert.Equal(0, (await GetAsync(browser, One + "/activity?group=staff")).GetArrayLength());

		// Nobody else can hide what they tell everyone.
		(await browser.PostAsJsonAsync(One + "/commands/announce", new { text = "Hello", quiet = true })).EnsureSuccessStatusCode();
		await Eventually(() => GetAsync(browser, One + "/activity?group=staff").Result.GetArrayLength() == 1);

		foreach (var bad in new object[]
		{
			new { kind = "message", every = 10 }, new { kind = "message", every = 10, messages = new[] { " " } }, new { kind = "message", every = 10, messages = new[] { new string('x', 201) } }, new { kind = "message", every = -1, messages = new[] { "x" } },
			new { kind = "message", every = 1441, messages = new[] { "x" } }, new { kind = "restart", every = 59 }, new { kind = "backup", every = 5 },
		})
			Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync(One + "/schedule", bad)).StatusCode);
	}

	[Fact]
	public async Task A_scheduled_restart_warns_players_first()
	{
		var browser = await RunningAsync();
		var now = _panel.Clock.GetUtcNow();
		var due = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero).AddMinutes(20);
		var job = new { kind = "restart", time = due.ToString("HH:mm"), days = Array.Empty<int>(), enabled = true, warnings = new[] { 10, 1 }, update = true };
		(await browser.PostAsJsonAsync(One + "/schedule", job)).EnsureSuccessStatusCode();
		await Task.Delay(300);
		int Announcements() => GetAsync(browser, One + "/activity?group=staff").Result.GetArrayLength();
		Assert.Equal(0, Announcements());

		_panel.Clock.MoveTo(due.AddMinutes(-10));
		await Eventually(() => Announcements() == 1);
		_panel.Clock.MoveTo(due.AddMinutes(-1));
		await Eventually(() => Announcements() == 2);
		await Task.Delay(300);
		Assert.Equal(2, Announcements());
		Assert.Contains("The server restarts in 1 minute.", (await GetAsync(browser, One + "/activity?group=staff"))[0].GetProperty("message").GetString());

		var started = _panel.Game.Power!.StartedAt;
		_panel.Clock.MoveTo(due.AddSeconds(1));
		await Eventually(() => _panel.Game.Power.StartedAt > started && _panel.Game.Power.IsRunning, 20);
	}

	[Fact]
	public async Task The_schedule_leaves_a_stopped_server_alone_and_skips_what_is_long_past()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		foreach (var kind in new[] { "restart", "backup" })
			(await browser.PostAsJsonAsync(One + "/schedule", new { kind, time = "12:00", enabled = true })).EnsureSuccessStatusCode();
		var noon = new DateTimeOffset(_panel.Clock.GetUtcNow().UtcDateTime.Date.AddDays(2).AddHours(12), TimeSpan.Zero);
		_panel.Clock.MoveTo(noon.AddMinutes(-1));
		await Task.Delay(300);
		_panel.Clock.MoveTo(noon.AddHours(2)); // Asleep in between.
		await Task.Delay(300);
		Assert.Equal(0, (await GetAsync(browser, One + "/activity?group=server")).GetArrayLength());

		_panel.Clock.MoveTo(noon.AddDays(1).AddSeconds(-1));
		await Eventually(() => GetAsync(browser, One + "/activity?group=server").Result.GetArrayLength() == 1); // Nothing to back up, which is said.
		Assert.False(_panel.Game.Power!.IsRunning);

		foreach (var bad in new object[] { new { kind = "explode" }, new { kind = "restart", time = "25:00" }, new { kind = "command", time = "01:00", command = "" }, new { kind = "restart", time = "01:00", days = new[] { 9 } }, new { kind = "restart", time = "01:00", warnings = new[] { -5 } } })
			Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync(One + "/schedule", bad)).StatusCode);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Starts_a_server_with_the_panel_unless_it_is_still_running(bool isStillRunning)
	{
		var browser = await _panel.SetUpAsync();
		(await browser.PostAsJsonAsync(One + "/config", new { startWithPanel = true })).EnsureSuccessStatusCode();

		// The panel restarts. The last heartbeat is only a moment old, whether or not the server is still there.
		await _panel.Servers.StopAsync(CancellationToken.None);
		if (!isStillRunning) _panel.Addon.Dispose();
		await _panel.Servers.StartAsync(CancellationToken.None);
		Assert.Equal(ServerStatus.Online, _panel.Game.Status);
		await Eventually(() => _panel.First.Control.Busy is null);
		Assert.Null(_panel.First.Control.Problem);
		Assert.Equal(!isStillRunning, _panel.Game.Power!.IsRunning);
	}

	// Installing and updating

	[Fact]
	public async Task Installs_a_new_server_and_starts_it()
	{
		var browser = await _panel.SetUpAsync();
		var folder = Path.Combine(_panel.Folder, "new", "needs-two-tries");
		Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync("/api/servers", new { folder })).StatusCode);
		Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync("/api/servers", new { folder = _panel.Folder, install = true })).StatusCode); // not empty
		(await browser.PostAsJsonAsync("/api/servers", new { folder, install = true, name = "Fresh" })).EnsureSuccessStatusCode();

		var server = _panel.Servers.Find("s002")!;
		await Eventually(() => server.Game.Status == ServerStatus.Online, 20);
		Assert.Contains(server.Game.Console.Since(0), l => l.Text.Contains("progress: 60.00", StringComparison.Ordinal));
		var versions = await GetAsync(browser, "/api/servers/s002/update");
		Assert.Equal(("200", "200"), (versions.GetProperty("installed").GetString(), versions.GetProperty("latest").GetString()));
		Assert.False((await GetAsync(browser, One + "/update")).GetProperty("managed").GetBoolean());
	}

	[Fact]
	public async Task A_new_version_of_the_game_is_noticed_and_installed_when_nobody_is_playing()
	{
		var browser = await _panel.SetUpAsync();
		var folder = Path.Combine(_panel.Folder, "auto");
		(await browser.PostAsJsonAsync("/api/servers", new { folder, install = true })).EnsureSuccessStatusCode();
		var server = _panel.Servers.Find("s002")!;
		await Eventually(() => server.Game.Status == ServerStatus.Online && server.Control.Busy is null, 20);
		Assert.True(server.Game.Config.AutoUpdate);

		// People are playing, so it only says so.
		var manifest = Path.Combine(folder, "steamapps", "appmanifest_1892930.acf");
		File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("200", "150", StringComparison.Ordinal));
		await Eventually(() => server.Control.NewVersion == "200");
		await Task.Delay(1500);
		Assert.Contains("150", File.ReadAllText(manifest), StringComparison.Ordinal);
		var shown = await GetAsync(browser, "/api/servers/s002");
		Assert.Equal(("200", true), (shown.GetProperty("newVersion").GetString(), shown.GetProperty("autoUpdate").GetBoolean()));
		Assert.Equal(1, (await GetAsync(browser, "/api/servers/s002/activity?search=new+version+of+the+game")).GetArrayLength());

		await _panel.Servers.ChangeAsync(server, c => c with { Extra = "+empty" });
		(await browser.PostAsync("/api/servers/s002/restart", null)).EnsureSuccessStatusCode();
		await Eventually(() => File.ReadAllText(manifest).Contains("200", StringComparison.Ordinal) && server.Control is { Busy: null, NewVersion: null } && server.Game.Status == ServerStatus.Online, 30);
		Assert.Equal(1, (await GetAsync(browser, "/api/servers/s002/activity?search=The+panel+updated")).GetArrayLength());
	}

	[Fact]
	public async Task A_failed_update_brings_the_server_back_and_isnt_tried_again()
	{
		var browser = await _panel.SetUpAsync();
		var folder = Path.Combine(_panel.Folder, "full");
		(await browser.PostAsJsonAsync("/api/servers", new { folder, install = true })).EnsureSuccessStatusCode();
		var server = _panel.Servers.Find("s002")!;
		await Eventually(() => server.Game.Status == ServerStatus.Online && server.Control.Busy is null, 20);
		File.WriteAllText(Path.Combine(folder, "disk-full"), "");
		var manifest = Path.Combine(folder, "steamapps", "appmanifest_1892930.acf");
		File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("200", "150", StringComparison.Ordinal));
		await _panel.Servers.ChangeAsync(server, c => c with { Extra = "+empty" });
		(await browser.PostAsync("/api/servers/s002/restart", null)).EnsureSuccessStatusCode();
		await Eventually(() => server.Control.Problem?.ToString().Contains("started again as it was", StringComparison.Ordinal) == true && server.Game.Status == ServerStatus.Online, 30);
		var started = server.Game.Power!.StartedAt;
		await Task.Delay(1500);
		Assert.Equal(started, server.Game.Power.StartedAt);
	}

	[Fact]
	public async Task An_update_keeps_the_owners_list_of_admins()
	{
		var browser = await _panel.SetUpAsync();
		var folder = Path.Combine(_panel.Folder, "updated");
		(await browser.PostAsJsonAsync("/api/servers", new { folder, install = true })).EnsureSuccessStatusCode();
		var server = _panel.Servers.Find("s002")!;
		await Eventually(() => server.Game.Status == ServerStatus.Online && server.Control.Busy is null, 20);

		var users = Path.Combine(folder, "config", "users.json");
		File.WriteAllText(users, "[ /* my admins */ ]");
		(await browser.PostAsync("/api/servers/s002/update", null)).EnsureSuccessStatusCode();
		await Eventually(() => server.Control.Busy is null, 20);
		Assert.Null(server.Control.Problem);
		Assert.Equal("[ /* my admins */ ]", File.ReadAllText(users));
	}

	[Theory]
	[InlineData("Update state (0x61) downloading, progress: 36.00 (3419461924 / 9498788542)", "36% downloaded")]
	[InlineData("Update state (0x5) verifying install, progress: 9.24 (4962632197 / 9498788542)", "9% checked")]
	[InlineData("Update state (0x0) unknown, progress: 0.00 (0 / 0)", null)]
	[InlineData("Success! App '1892930' fully installed.", null)]
	public void Reads_how_far_an_install_is(string line, string? progress) => Assert.Equal(progress, SteamCmd.ProgressIn(line)?.ToString());

	[Fact]
	public async Task A_failed_install_says_so()
	{
		var browser = await _panel.SetUpAsync();
		(await browser.PostAsJsonAsync("/api/servers", new { folder = Path.Combine(_panel.Folder, "never-works"), install = true })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Servers.Find("s002")!.Control.Problem is not null, 20);
		Assert.Contains("SteamCMD couldn't install", (await GetAsync(browser, "/api/servers/s002")).GetProperty("problem").GetString());
	}

	// Workshop and Discord

	[Fact]
	public async Task Workshop_items_go_into_the_servers_own_file()
	{
		var browser = await _panel.SetUpAsync();
		var file = Path.Combine(_panel.ServerFolder, "config", "workshop.json");
		Directory.CreateDirectory(Path.GetDirectoryName(file)!);
		File.WriteAllText(file, "[ /* Rust */ 3840940270, \"3828570091\", ]");
		Assert.Equal(["Item 3840940270", "Item 3828570091"], (await GetAsync(browser, One + "/workshop")).EnumerateArray().Select(i => i.GetProperty("title").GetString()));

		async Task<HttpStatusCode> Add(string item) => (await browser.PostAsJsonAsync(One + "/workshop", new { item })).StatusCode;
		Assert.Equal(HttpStatusCode.OK, await Add("https://steamcommunity.com/sharedfiles/filedetails/?id=1234567&searchtext=x"));
		Assert.Equal(HttpStatusCode.Conflict, await Add("1234567"));
		foreach (var bad in new[] { "", "hello", "99999999999999999999", "https://evil.example/?id=1234567", "https://steamcommunity.com/id/someone" }) Assert.Equal(HttpStatusCode.BadRequest, await Add(bad));
		(await browser.DeleteAsync(One + "/workshop/3828570091")).EnsureSuccessStatusCode();
		Assert.Equal([3840940270, 1234567], JsonSerializer.Deserialize<long[]>(File.ReadAllText(file))!);

		// Steam says that it doesn't know an unlisted item, but the server can install it.
		Assert.Equal(HttpStatusCode.OK, await Add("1234404"));
		var unlisted = (await GetAsync(browser, One + "/workshop")).EnumerateArray().Last();
		Assert.Equal("1234404", unlisted.GetProperty("id").GetString());
		Assert.True(unlisted.GetProperty("missing").GetBoolean());

		File.WriteAllText(file, "{ broken");
		Assert.Equal(HttpStatusCode.Conflict, await Add("7654321"));
		Assert.Equal("{ broken", File.ReadAllText(file));
	}

	[Fact]
	public async Task Discord_hears_about_what_was_chosen()
	{
		var browser = await _panel.SetUpAsync();
		foreach (var bad in new[] { "http://discord.com/api/webhooks/123456789012345678/abcdefghijklmnopqrstuvwxyz", "https://discord.com.evil.example/api/webhooks/123456789012345678/abcdefghijklmnopqrstuvwxyz", "https://127.0.0.1/api/webhooks/1/2", "" })
			Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync(One + "/webhooks", new { url = bad, groups = new[] { "bans" } })).StatusCode);
		(await browser.PostAsJsonAsync(One + "/webhooks", new { name = "Staff", url = Hook, groups = new[] { "bans" } })).EnsureSuccessStatusCode();
		var id = (await GetAsync(browser, One + "/webhooks"))[0].GetProperty("id").GetString();
		Assert.DoesNotContain("abcdefghij", (await GetAsync(browser, One + "/webhooks")).ToString());

		_panel.Internet.Failures.Enqueue(HttpStatusCode.InternalServerError);
		await CommandAsync(browser, "warn", new { steamId = Player, reason = "not sent" });
		await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0, reason = "@everyone [x](https://evil.example) **bold**" });
		await Eventually(() => _panel.Internet.Requests.Count == 2); // once more after the failure
		var (url, body) = _panel.Internet.Requests.Last();
		Assert.Equal(Hook, url);
		var sent = JsonDocument.Parse(body).RootElement;
		Assert.Equal(0, sent.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength());
		Assert.Contains(@"\@everyone \[x\]\(https\://evil.example\) \*\*bold\*\*", sent.GetProperty("embeds")[0].GetProperty("description").GetString());

		_panel.Internet.Failures.Enqueue(HttpStatusCode.NotFound);
		var test = await browser.PostAsync($"{One}/webhooks/{id}/test", null);
		Assert.Contains("deleted", await MessageOf(test));
		(await browser.PostAsync($"{One}/webhooks/{id}/test", null)).EnsureSuccessStatusCode();
	}
}
