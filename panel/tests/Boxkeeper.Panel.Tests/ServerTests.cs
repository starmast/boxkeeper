using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FakeServer;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using Microsoft.Extensions.DependencyInjection;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

public sealed class ServerTests : IDisposable
{
	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private static async Task<List<JsonElement>> ListAsync(HttpClient browser, string address) => (await browser.GetFromJsonAsync<List<JsonElement>>(address))!;

	[Fact]
	public async Task A_moderator_can_ban_a_player()
	{
		await _panel.SetUpAsync();
		var mod = await _panel.SteamBrowserAsync(Mod);
		var response = await CommandAsync(mod, "ban", new { steamId = Player, minutes = 60, reason = "Prop spam" });
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal("Banned Pat.", await MessageOf(response));

		var sent = Assert.Single(_panel.Addon.Received);
		Assert.Equal(new Actor("user", Mod, "Moe"), sent.Actor);
		await Eventually(() => _panel.Game.Bans!.Entries.Count == 1);
		Assert.Equal("Prop spam", (await ListAsync(mod, One + "/bans"))[0].GetProperty("reason").GetString());
		Assert.Contains(await ListAsync(await _panel.SteamBrowserAsync(Admin), One + "/activity"), a => a.GetProperty("type").GetString() == "ban");
	}

	[Theory]
	[InlineData("unban")]
	[InlineData("rank.set")]
	public async Task A_moderator_cannot_do_an_admins_job(string action)
	{
		await _panel.SetUpAsync();
		var mod = await _panel.SteamBrowserAsync(Mod);
		Assert.Equal(HttpStatusCode.Forbidden, (await CommandAsync(mod, action, new { steamId = Player, rank = "admin" })).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await mod.PostAsync($"{One}/stop", null)).StatusCode);
		Assert.Empty(_panel.Addon.Received);
	}

	[Fact]
	public async Task A_moderator_can_jail_a_player_and_let_them_out()
	{
		await _panel.SetUpAsync();
		var (mod, admin) = (await _panel.SteamBrowserAsync(Mod), await _panel.SteamBrowserAsync(Admin));
		async Task<JsonElement> Jail() => (await mod.GetFromJsonAsync<JsonElement>($"{One}/players/{Player}")).GetProperty("jail");

		Assert.Equal(HttpStatusCode.BadRequest, (await CommandAsync(mod, "jail", new { steamId = Player })).StatusCode); // For how long?
		Assert.Equal(HttpStatusCode.OK, (await CommandAsync(mod, "jail", new { steamId = Player, minutes = 5, reason = "Prop spam" })).StatusCode);
		await Eventually(() => _panel.Game.Jails?.Entries.Count == 1);
		Assert.Equal("Prop spam", (await Jail()).GetProperty("reason").GetString());
		Assert.Equal(Player, Assert.Single(await ListAsync(mod, One + "/jails")).GetProperty("steamId").GetString());
		await Eventually(() => ListAsync(admin, One + "/activity?group=punishments").Result.Any(a => a.GetProperty("type").GetString() == "jail"));

		Assert.Equal(HttpStatusCode.OK, (await CommandAsync(mod, "unjail", new { steamId = Player })).StatusCode);
		await Eventually(() => _panel.Game.Jails!.Entries.Count == 0);
		Assert.Equal(JsonValueKind.Null, (await Jail()).ValueKind);
	}

	[Fact]
	public async Task Settings_keep_their_headings_and_long_values()
	{
		await _panel.SetUpAsync();
		var owner = await _panel.SteamBrowserAsync(Owner);
		await Eventually(() => _panel.Game.About is not null);
		JsonElement Setting(string name) => owner.GetFromJsonAsync<JsonElement>(One + "/settings").Result.GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("name").GetString() == name);

		var thrusters = Setting("sandbox.limit.thrusters");
		Assert.Equal(("Max Thrusters", "Sandbox: Limits"), (thrusters.GetProperty("title").GetString(), thrusters.GetProperty("group").GetString()));
		Assert.Equal(6000, Setting("sandbox.blocked").GetProperty("longest").GetInt32());

		var blocked = string.Join(", ", Enumerable.Range(1, 200).Select(i => $"models/props/thing{i}.vmdl admin"));
		Assert.Equal(HttpStatusCode.OK, (await CommandAsync(owner, "settings.set", new { name = "sandbox.blocked", text = blocked })).StatusCode);
		await Eventually(() => Setting("sandbox.blocked").GetProperty("value").GetString() == blocked);
	}

	[Theory]
	[InlineData("jail.expired", "punishments")]
	[InlineData("lag", "server")]
	[InlineData("blocks.add", "changes")]
	[InlineData("props.leftovers", "actions")]
	public void What_the_addon_does_by_itself_has_a_group(string type, string group) => Assert.Equal(group, EventGroups.Of(type));

	[Fact]
	public async Task The_addons_refusal_reaches_the_browser()
	{
		await _panel.SetUpAsync();
		var mod = await _panel.SteamBrowserAsync(Mod);
		var response = await CommandAsync(mod, "ban", new { steamId = Admin, minutes = 0 });
		Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
		Assert.Equal("Their rank is the same as yours or higher.", await MessageOf(response));
	}

	[Fact]
	public async Task Staff_dont_get_reports_about_themselves()
	{
		const string Other = "76561197960265799";
		var pat = new Actor("user", Player, "Pat");
		foreach (var (number, about) in new[] { (1, Admin), (2, Owner), (3, Other) })
		{
			_panel.Addon.Reports.Add(new Report(number, "open", pat, about, "Someone", "Report " + number, 1, null, null, 0));
			_panel.Addon.Emit(new AddonEvent(0, 0, "report.open", pat, about, "Someone", "Report " + number, null, null, null, null, "Pat reported someone."));
		}
		_panel.Addon.Emit(new AddonEvent(0, 0, "warn", pat, Admin, "Ada", "Not a report", null, null, null, null, "Ada was warned."));
		var recovery = await _panel.SetUpAsync();
		await Eventually(() => _panel.Game.Reports is not null && ListAsync(recovery, One + "/activity").Result.Count(a => a.GetProperty("type").GetString() is "report.open" or "warn") == 4);

		async Task Sees(HttpClient browser, params string[] reports)
		{
			Assert.Equal(reports, (await ListAsync(browser, One + "/reports")).Select(r => r.GetProperty("text").GetString()));
			Assert.Equal(reports.Length, (await browser.GetFromJsonAsync<JsonElement>(One)).GetProperty("openReports").GetInt32());
			foreach (var address in new[] { "/activity", "/activity?group=reports", "/activity?search=Report" })
				Assert.Equal(reports, (await ListAsync(browser, One + address)).Where(a => a.GetProperty("type").GetString() == "report.open").Select(a => a.GetProperty("reason").GetString()));
		}
		var admin = await _panel.SteamBrowserAsync(Admin);
		await Sees(admin, "Report 3", "Report 2");
		Assert.Contains(await ListAsync(admin, One + "/activity"), a => a.GetProperty("type").GetString() == "warn"); // Only reports are hidden.
		await Sees(await _panel.SteamBrowserAsync(Owner), "Report 3", "Report 2", "Report 1");
		await Sees(recovery, "Report 3", "Report 2", "Report 1");
	}

	[Theory]
	[InlineData("123", 5)]
	[InlineData("..%2F..%2Fevil", 5)]
	[InlineData("7656119796026572x", 5)]
	[InlineData("76561210000000000", 5)]
	[InlineData(Player, null)]
	public async Task Bad_requests_are_never_sent(string steamId, int? minutes)
	{
		var browser = await _panel.SetUpAsync();
		var status = (await CommandAsync(browser, "ban", new { steamId = steamId, minutes })).StatusCode;
		Assert.True(status is HttpStatusCode.BadRequest or HttpStatusCode.NotFound, status.ToString());
		Assert.Empty(_panel.Addon.Received);
	}

	[Fact]
	public async Task Bans_made_while_the_server_is_off_wait_and_happen_once()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		var response = await CommandAsync(browser, "ban", new { steamId = Player, name = "Pat", minutes = 0 });
		Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
		Assert.Equal(HttpStatusCode.Conflict, (await CommandAsync(browser, "kick", new { steamId = Player })).StatusCode);

		_panel.Addon.Start();
		await Eventually(() => _panel.Game.Bans?.Entries.Count == 1);
		await Task.Delay(300);
		Assert.Single(_panel.Addon.Received);
	}

	[Fact]
	public async Task Commands_sent_together_keep_their_order()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		for (var i = 0; i < 20; i++) await CommandAsync(browser, i % 2 == 0 ? "ban" : "unban", new { steamId = Player, minutes = i });
		_panel.Addon.Start();
		await Eventually(() => _panel.Addon.Received.Count == 20);
		Assert.Equal(Enumerable.Range(0, 20).Select(i => i % 2 == 0 ? "ban" : "unban"), _panel.Addon.Received.Select(c => c.Type));
	}

	[Fact]
	public async Task A_reset_addon_starts_a_new_history()
	{
		var browser = await _panel.SetUpAsync();
		await Eventually(() => ListAsync(browser, One + "/activity").Result.Any(a => a.GetProperty("type").GetString() == "addon.start"));
		_panel.Addon.Dispose();
		Directory.Delete(Path.Combine(_panel.AddonFolder, "events"), recursive: true);

		using var second = new FakeAddon(_panel.ServerFolder);
		second.Start();
		await Eventually(() => ListAsync(browser, One + "/activity").Result.Count(a => a.GetProperty("type").GetString() == "addon.start") == 2);
	}

	private List<string> Joins() => _panel.Joins();

	[Fact]
	public async Task Every_event_arrives_once_and_in_order()
	{
		await _panel.SetUpAsync();
		await Eventually(() => Joins().Count == 1); // Pat, who is there from the start.
		var names = Enumerable.Range(1, 730).Select(i => "Guest " + i).ToList();
		foreach (var name in names.Take(330)) _panel.Addon.Emit(Joined(name)); // Too much for one look.
		foreach (var name in names.Skip(330).Take(50))
		{
			_panel.Addon.Emit(Joined(name)); // Some while the panel is reading the same file.
			await Task.Delay(5);
		}
		foreach (var name in names.Skip(380)) _panel.Addon.Emit(Joined(name));
		await Eventually(() => Joins().Count == 731);
		Assert.Equal(names, Joins().Skip(1));
	}

	[Fact]
	public async Task Events_from_before_a_restart_are_not_lost()
	{
		// The first run ends before the panel ever looks.
		for (var i = 1; i <= 120; i++) _panel.Addon.Emit(Joined("Early " + i));
		_panel.Addon.Dispose();
		await _panel.SetUpAsync(addonRunning: false);

		using var second = new FakeAddon(_panel.ServerFolder);
		second.Emit(Joined("Late"));
		second.Start();
		await Eventually(() => Joins().Count == 121);
		Assert.Equal([.. Enumerable.Range(1, 120).Select(i => "Early " + i), "Late"], Joins());
	}

	/// <summary>That can take longer than a server may be silent, and says nothing about the server.</summary>
	[Fact]
	public async Task A_server_stays_online_while_the_panel_catches_up()
	{
		await _panel.SetUpAsync();
		await Eventually(() => Joins().Count == 1); // Pat, who is there from the start.
		Assert.Equal([ServerStatus.Online], await _panel.CatchUpAsync(1200, 5));
		Assert.Equal(1201, Joins().Count);
		Assert.DoesNotContain("panel.down", _panel.PanelLines());
	}

	[Fact]
	public async Task One_slow_list_is_no_reason_to_call_a_server_offline()
	{
		await _panel.SetUpAsync();
		var isDone = false;
		_panel.Game.Changed += part =>
		{
			if (part != "bans" || isDone) return;
			Thread.Sleep(5000);
			isDone = true;
		};
		_panel.Addon.Bans.Add(new Punishment(Admin, "Ada", "Cheating", null, 1, 0));
		_panel.Addon.Rev++;
		await Eventually(() => isDone);
		await Task.Delay(300);
		Assert.DoesNotContain("panel.down", _panel.PanelLines());
	}

	[Fact]
	public async Task A_server_that_stops_while_the_panel_catches_up_is_offline()
	{
		await _panel.SetUpAsync();
		await Eventually(() => Joins().Count == 1);
		Assert.Contains(ServerStatus.Offline, await _panel.CatchUpAsync(1200, 5, () => _panel.Addon.Silent = true));
		await Eventually(() => _panel.PanelLines().Contains("panel.down"));
		Assert.Single(_panel.PanelLines(), "panel.down");
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task What_the_panel_remembers_gives_way_to_the_server(bool isGone)
	{
		await _panel.SetUpAsync();
		_panel.Addon.Dispose();
		await using var again = await _panel.RestartAsync();
		if (isGone) Directory.Delete(Path.Combine(_panel.AddonFolder, "state"), recursive: true);
		else
		{
			using var changed = new FakeAddon(_panel.ServerFolder);
			changed.Users.Add(new RankedUser(Owner, "Olive", "owner"));
			changed.Tick();
		}
		var game = again.Services.GetRequiredService<ServerList>().All[0].Game;
		Assert.Empty(game.PermissionsOf(Mod));
		Assert.Equal(isGone, game.PermissionsOf(Owner).Count == 0);
	}

	/// <summary>Such as on a drive that isn't there yet when the computer starts.</summary>
	[Fact]
	public async Task A_missing_folder_changes_nothing_that_the_panel_remembers()
	{
		await _panel.SetUpAsync();
		_panel.Addon.Dispose();
		await using var again = await _panel.RestartAsync();
		Directory.Move(_panel.ServerFolder, _panel.ServerFolder + "-away");
		var game = again.Services.GetRequiredService<ServerList>().All[0].Game;
		await game.RefreshAsync(CancellationToken.None);
		Assert.NotNull(game.Trouble);
		Assert.NotEmpty(game.PermissionsOf(Mod));
		Assert.NotNull(again.Services.GetRequiredService<Database>().Remembered<RankFile>("s001", "ranks"));

		Directory.Move(_panel.ServerFolder + "-away", _panel.ServerFolder);
		File.Delete(Path.Combine(_panel.AddonFolder, "state", "ranks.msg"));
		await game.RefreshAsync(CancellationToken.None);
		Assert.Null(game.Trouble);
		Assert.Empty(game.PermissionsOf(Mod)); // Now the server has the say again.
	}

	[Fact]
	public async Task Runs_of_the_server_stay_in_order()
	{
		// The heartbeat is still from the first run when the second one has already written something.
		for (var i = 1; i <= 450; i++) _panel.Addon.Emit(Joined("First " + i));
		_panel.Addon.Tick();
		_panel.Addon.Dispose();
		using var second = new FakeAddon(_panel.ServerFolder);
		for (var i = 1; i <= 30; i++) second.Emit(Joined("Second " + i));
		await _panel.SetUpAsync(addonRunning: false);
		await Eventually(() => Joins().Count >= 450);
		second.Start();
		await Eventually(() => Joins().Count == 480);
		Assert.Equal([.. Enumerable.Range(1, 450).Select(i => "First " + i), .. Enumerable.Range(1, 30).Select(i => "Second " + i)], Joins());
	}

	[Theory]
	[InlineData("nothing", 0)]
	[InlineData("the end of the run it knew", 1)]
	[InlineData("a file", 1)]
	[InlineData("two files", 2)]
	[InlineData("a damaged file", 1)]
	public async Task Says_when_events_are_missing(string missing, int notes)
	{
		await _panel.SetUpAsync();
		_panel.Addon.Emit(Joined("Before"));
		await Eventually(() => Joins().Contains("Before"));
		_panel.Addon.Dispose();

		using var second = new FakeAddon(_panel.ServerFolder);
		for (var i = 1; i <= 450; i++) second.Emit(Joined("Guest " + i));
		string FileOf(string epoch, long seq) => Path.Combine(_panel.AddonFolder, "events", EventFile.NameOf(epoch, seq));
		if (missing == "the end of the run it knew") File.Delete(FileOf(_panel.Addon.Epoch, 1));
		if (missing is "a file" or "two files") File.Delete(FileOf(second.Epoch, 101));
		if (missing == "two files") File.Delete(FileOf(second.Epoch, 301));
		if (missing == "a damaged file") File.WriteAllText(FileOf(second.Epoch, 101), "BOXKEEPER1 js");
		second.Start();
		await Eventually(() => Joins().Contains("Guest 450"), 20);

		var log = _panel.Services.GetRequiredService<Database>().FindActivity(new ActivityFilter("s001", ["player.join", "panel.gap"], Count: 1000));
		Assert.Equal(notes, log.Count(a => a.Type == "panel.gap"));
		if (missing == "a file") Assert.Equal(["Guest 201", null, "Guest 100"], log.SkipWhile(a => a.Name != "Guest 201").Take(3).Select(a => a.Name)); // Newest first.
	}

	[Fact]
	public async Task Goes_on_when_the_host_puts_back_older_files()
	{
		var browser = await _panel.SetUpAsync();
		_panel.Addon.Emit(Joined("Before"));
		await Eventually(() => Joins().Contains("Before"));
		var rev = _panel.Addon.Rev;
		var older = Directory.GetFiles(_panel.AddonFolder, "*.msg", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);

		for (var i = 0; i < 20; i++) _panel.Addon.Emit(Joined("Forgotten " + i));
		(await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 })).EnsureSuccessStatusCode();
		await Eventually(() => Joins().Contains("Forgotten 19") && _panel.Game.Bans!.Entries.Count == 1);
		_panel.Addon.Dispose();
		await Task.Delay(200);
		foreach (var file in Directory.GetFiles(_panel.AddonFolder, "*.msg", SearchOption.AllDirectories)) File.Delete(file);
		foreach (var (file, contents) in older) File.WriteAllBytes(file, contents);

		// The lists even get the same revision as before, with something else in them.
		using var second = new FakeAddon(_panel.ServerFolder) { Rev = rev + 1 };
		second.Bans.Add(new Punishment(Mod, "Moe", "Someone else", null, 1, 0));
		second.Emit(Joined("After"));
		second.Start();
		await Eventually(() => Joins().Contains("After"));
		await Eventually(() => _panel.Game.Bans!.Entries.SingleOrDefault()?.SteamId == Mod);
		var answer = await CommandAsync(browser, "staff.say", new { text = "hello" });
		Assert.Equal((HttpStatusCode.OK, "Sent."), (answer.StatusCode, await MessageOf(answer)));
		Assert.Equal(Joins().Distinct(), Joins());
	}

	[Theory]
	[InlineData(2, "Update the panel.")]
	[InlineData(0, "Update the addon")]
	public async Task Says_which_side_is_too_old(int version, string advice)
	{
		var browser = await _panel.SetUpAsync();
		_panel.Addon.Version = version;
		await Eventually(() => _panel.Game.Status == ServerStatus.Outdated);
		var server = await browser.GetFromJsonAsync<JsonElement>(One);
		Assert.Equal("outdated", server.GetProperty("status").GetString());
		Assert.Contains(advice, server.GetProperty("addonProblem").GetString());

		foreach (var (type, args) in new (string, object)[] { ("ban", new { steamId = Player, minutes = 0 }), ("kick", new { steamId = Player }) })
		{
			var response = await CommandAsync(browser, type, args);
			Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
			Assert.Contains(advice, await MessageOf(response));
		}
		Assert.Empty(_panel.Addon.Received);
		await Eventually(() => ListAsync(browser, One + "/activity").Result.Any(a => a.GetProperty("type").GetString() == "panel.outdated"));

		_panel.Addon.Version = Frame.Version;
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		Assert.Equal(JsonValueKind.Null, (await browser.GetFromJsonAsync<JsonElement>(One)).GetProperty("addonProblem").ValueKind);
	}

	[Fact]
	public async Task Shows_why_the_addon_could_not_start()
	{
		var browser = await _panel.SetUpAsync();
		_panel.Addon.Problem = "The saved data (bans) comes from a newer version.";
		await Eventually(() => _panel.Game.Status == ServerStatus.Unprotected);
		Assert.Equal(_panel.Addon.Problem, (await browser.GetFromJsonAsync<JsonElement>(One)).GetProperty("addonProblem").GetString());
		await Eventually(() => ListAsync(browser, One + "/activity").Result.Any(a =>
			a.GetProperty("type").GetString() == "panel.unprotected" && a.GetProperty("message").GetString()!.Contains("newer version", StringComparison.Ordinal)));

		// What can wait does, and what can't is refused with the reason.
		Assert.Equal(HttpStatusCode.Conflict, (await CommandAsync(browser, "kick", new { steamId = Player })).StatusCode);
		var ban = await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 });
		Assert.Equal(HttpStatusCode.Accepted, ban.StatusCode);
		Assert.Contains("isn't working", await MessageOf(ban));
		_panel.Addon.Problem = null;
		await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.Addon.Bans.Count == 1);
	}

	[Fact]
	public async Task Follows_the_server_to_another_gamemode()
	{
		await _panel.SetUpAsync();
		Assert.Equal("facepunch.sandbox", _panel.Game.Snapshot!.Game);
		_panel.Addon.Silent = true;
		await Task.Delay(1100); // Heartbeats are in whole seconds, so let the clock move on.

		using var other = new FakeAddon(_panel.ServerFolder, game: "someone.racing");
		other.Users.Add(new RankedUser(Owner, "Olive", "owner"));
		other.Start();
		await Eventually(() => _panel.Game.Snapshot?.Game == "someone.racing");

		var browser = await _panel.SteamBrowserAsync(Owner);
		(await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 })).EnsureSuccessStatusCode();
		Assert.Single(other.Bans);
		Assert.Empty(_panel.Addon.Bans);
	}

	[Fact]
	public async Task Damaged_events_are_skipped()
	{
		// Written before the panel looks, so that it never sees them whole.
		foreach (var name in new[] { "First", "Also first" })
			_panel.Addon.Emit(new AddonEvent(0, 0, "player.join", null, Player, name, null, null, null, null, null, null));
		foreach (var file in Directory.GetFiles(Path.Combine(_panel.AddonFolder, "events"))) File.WriteAllText(file, "BOXKEEPER1 damaged");

		var browser = await _panel.SetUpAsync();
		_panel.Addon.Emit(new AddonEvent(0, 0, "player.join", null, Player, "Second", null, null, null, null, null, null));
		await Eventually(() => ListAsync(browser, One + "/activity").Result.Any(a => a.TryGetProperty("name", out var n) && n.GetString() == "Second"));
	}

	[Fact]
	public async Task Starts_and_stops_a_server()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		Assert.Equal(ServerStatus.Offline, _panel.Game.Status);
		Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync($"{One}/start", null)).StatusCode);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		Assert.Equal(3, _panel.Game.Snapshot!.Players.Count);
		Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync($"{One}/start", null)).StatusCode);

		Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync($"{One}/stop", null)).StatusCode);
		Assert.False(_panel.Game.Power!.IsRunning);
		Assert.Null(_panel.Game.Power.LastFailure);

		// Straight away, not once the last heartbeat has gone stale, so that a quick restart works.
		await Eventually(() => _panel.Game.Status == ServerStatus.Offline, seconds: 1);
		Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync($"{One}/start", null)).StatusCode);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
	}

	[Fact]
	public async Task Two_people_can_press_stop()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		(await browser.PostAsync($"{One}/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => _panel.Game.Power!.StopAsync(CancellationToken.None)));
		Assert.False(_panel.Game.Power!.IsRunning);
		Assert.Null(_panel.Game.Power.LastFailure);
	}

	[Fact]
	public async Task A_crash_is_explained()
	{
		await _panel.SetUpAsync(addonRunning: false);
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { Extra = "+crash", RestartAfterCrash = false });
		await _panel.Game.Power!.StartAsync(CancellationToken.None);
		await Eventually(() => _panel.Game.Power.LastFailure is not null);
		Assert.Contains("code 3", _panel.Game.Power.LastFailure?.ToString());
	}

	[Fact]
	public async Task A_running_server_with_a_silent_addon_raises_the_alarm()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { Extra = "+silent" });
		await _panel.Game.Power!.StartAsync(CancellationToken.None);
		await Eventually(() => _panel.Game.Status == ServerStatus.Starting);
		await Eventually(() => _panel.Game.Status == ServerStatus.Unprotected);
		await Eventually(() => ListAsync(browser, One + "/activity").Result.Any(a => a.GetProperty("type").GetString() == "panel.unprotected"));
	}

	[Fact]
	public async Task The_page_is_told_about_changes()
	{
		var browser = await _panel.SetUpAsync();
		using var stream = new StreamReader(await browser.GetStreamAsync(One + "/live"));
		await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 });
		(await browser.PostAsJsonAsync(One + "/schedule", new { kind = "backup", time = "04:00" })).EnsureSuccessStatusCode();
		var seen = new HashSet<string>();
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		while (!seen.IsSupersetOf(["data: hello", "data: bans", "data: activity", "data: servers"])) seen.Add((await stream.ReadLineAsync(timeout.Token))!);
	}
}
