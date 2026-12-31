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

/// <summary>What players say and do: who may read it, where it goes and when it is deleted.</summary>
public sealed class LogTests : IDisposable
{
	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private static readonly Actor Pat = new("user", Player, "Pat");

	private static AddonEvent Log(string kind, string message, long daysAgo = 0, Actor? by = null) =>
		new(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - daysAgo * 86400 - 5, "log." + kind, by, Player, "Pat", null, null, null, null, null, message);

	private static async Task<List<string>> MessagesAsync(HttpClient browser, string query) =>
		[.. (await browser.GetFromJsonAsync<List<JsonElement>>($"{One}/activity{query}"))!.Select(a => a.GetProperty("message").GetString()!)];

	private List<Activity> Stored(bool logs = true) => _panel.Services.GetRequiredService<Database>().FindActivity(new ActivityFilter("s001", Count: 100000, Logs: logs));

	[Fact]
	public async Task Chat_is_only_shown_to_people_who_ask_for_it_and_may_read_it()
	{
		var recovery = await _panel.SetUpAsync();
		_panel.Addon.Emit(Log("chat", "Pat: hello"));
		_panel.Addon.Emit(Log("pm", "Moe to Pat: psst", by: new Actor("user", Mod, "Moe")));
		_panel.Addon.Emit(Log("kill", "Moe killed Pat"));
		_panel.Addon.Emit(Log("spawn", "Pat spawned Wooden Crate"));
		_panel.Addon.Emit(new AddonEvent(0, 0, "warn", Pat, Player, "Pat", "x", null, null, null, null, "Pat was warned."));
		await Eventually(() => Stored().Count == 4);

		var admin = await _panel.SteamBrowserAsync(Admin);
		foreach (var browser in new[] { recovery, admin })
		{
			Assert.Equal(["Moe to Pat: psst", "Pat: hello"], await MessagesAsync(browser, "?group=chat"));
			Assert.Equal(["Moe killed Pat"], await MessagesAsync(browser, "?group=kills"));
			Assert.Equal(["Pat spawned Wooden Crate"], await MessagesAsync(browser, "?group=building"));
			Assert.Equal(4, (await MessagesAsync(browser, "?group=logs")).Count);
			Assert.Equal(["Moe to Pat: psst"], await MessagesAsync(browser, "?group=logs&search=" + Mod));
			Assert.Empty((await MessagesAsync(browser, "?search=psst")).Concat(await MessagesAsync(browser, "?search=hello")));
			Assert.Contains("Pat was warned.", await MessagesAsync(browser, ""));
			Assert.DoesNotContain("Pat: hello", await MessagesAsync(browser, ""));
		}

		var mod = await _panel.SteamBrowserAsync(Mod);
		foreach (var group in EventGroups.Logs.Keys) Assert.Equal(HttpStatusCode.Forbidden, (await mod.GetAsync($"{One}/activity?group={group}")).StatusCode);
		Assert.Empty(await MessagesAsync(mod, "?search=hello"));
	}

	[Fact]
	public async Task Chat_never_goes_to_Discord()
	{
		var browser = await _panel.SetUpAsync();
		const string Url = "https://discord.com/api/webhooks/123456789012345678/abcdefghijklmnopqrstuvwxyz";
		foreach (var group in EventGroups.Logs.Keys)
			Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync($"{One}/webhooks", new { name = "x", url = Url, groups = new[] { "bans", group } })).StatusCode);

		// Not even with a setting that nobody can make here.
		(await browser.PostAsJsonAsync($"{One}/webhooks", new { name = "x", url = Url, groups = EventGroups.All.Keys })).EnsureSuccessStatusCode();
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { Webhooks = [.. c.Webhooks.Select(w => w with { Groups = [.. w.Groups, .. EventGroups.Logs.Keys] })] });
		_panel.Addon.Emit(Log("chat", "Pat: secret"));
		_panel.Addon.Emit(Log("pm", "Pat to Moe: secret"));
		_panel.Addon.Emit(new AddonEvent(0, 0, "module.votes.start", Pat, null, null, null, null, null, null, null, "Pat started a vote"));
		await Eventually(() => _panel.Internet.Requests.Any(r => r.Body.Contains("started a vote", StringComparison.Ordinal)));
		Assert.DoesNotContain(_panel.Internet.Requests, r => r.Body.Contains("secret", StringComparison.Ordinal));
	}

	[Fact]
	public async Task Old_chat_is_deleted_and_not_read_again()
	{
		await _panel.SetUpAsync();
		_panel.Addon.Settings["logdays"] = "7";
		_panel.Addon.Rev++;
		await Eventually(() => _panel.Game.Settings?.LogDays == 7);
		_panel.Addon.Emit(new AddonEvent(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 20 * 86400, "ban", Pat, Player, "Pat", "x", 0, null, null, null, "An old ban"));
		_panel.Addon.Emit(Log("chat", "Pat: new", 6));
		_panel.Addon.Emit(Log("chat", "Pat: old", 8)); // The last one, so that how far the panel has read can't be seen in its history.
		await Eventually(() => Stored().Count == 2);

		_panel.Addon.Settings["logdays"] = "5";
		_panel.Addon.Rev++;
		await Eventually(() => Stored().Count == 0);
		Assert.Contains(Stored(logs: false), a => a.Message == "An old ban");

		_panel.Addon.Emit(Log("chat", "Pat: now"));
		await Eventually(() => Stored().Count == 1);
		await using var again = await _panel.RestartAsync();
		var database = again.Services.GetRequiredService<Database>();
		_panel.Addon.Emit(Joined("After"));
		await Eventually(() => database.FindActivity(new ActivityFilter("s001", ["player.join"])).Any(a => a.Name == "After"));
		Assert.Equal(["Pat: now"], database.FindActivity(new ActivityFilter("s001", Logs: true)).Select(a => a.Message));
		Assert.DoesNotContain(database.FindActivity(new ActivityFilter("s001", Count: 1000)), a => a.Type == "panel.gap");
	}

	[Fact]
	public async Task What_the_server_deleted_is_no_gap()
	{
		// The panel first looks when the oldest chat has already been deleted there.
		for (var i = 0; i < 130; i++) _panel.Addon.Emit(new AddonEvent(0, 0, "log.deleted", null, null, null, null, null, null, null, null, null));
		await _panel.SetUpAsync();
		_panel.Addon.Emit(Joined("After"));
		await Eventually(() => _panel.Joins().Contains("After"));
		Assert.Empty(Stored());
		Assert.DoesNotContain(Stored(logs: false), a => a.Type is "panel.gap" or "log.deleted");
		Assert.Equal(2, _panel.Joins().Count);
	}

	[Fact]
	public void An_older_panels_history_still_says_how_far_it_has_read()
	{
		var file = Path.Combine(_panel.Folder, "old", "boxkeeper.db");
		var database = TestDatabase.Open(file);
		database.AddEvents("s001", "b", [Joined("A") with { Seq = 7, At = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }]);
		database.AddEvents("s001", "a", [Joined("B") with { Seq = 3, At = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }]);
		using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + file))
		{
			db.Open();
			using var drop = db.CreateCommand();
			drop.CommandText = "DROP TABLE runs";
			drop.ExecuteNonQuery();
		}
		database = TestDatabase.Open(file);
		Assert.Equal((7, 3, 0, "a"), (database.LastSeq("s001", "b"), database.LastSeq("s001", "a"), database.LastSeq("s002", "a"), database.LastEpoch("s001")));
		database.Release();
	}

	[Fact]
	public async Task A_ban_can_be_changed_and_keeps_its_number()
	{
		await _panel.SetUpAsync();
		var mod = await _panel.SteamBrowserAsync(Mod);
		(await CommandAsync(mod, "ban", new { steamId = Player, minutes = 60, reason = "spam" })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Bans!.Entries.Count == 1);
		var ban = _panel.Game.Bans!.Entries[0];
		Assert.True(ban.Number > 0);

		// Without a length the addon would take it as permanent, so the panel asks for one.
		Assert.Equal(HttpStatusCode.BadRequest, (await CommandAsync(mod, "ban.edit", new { steamId = Player, reason = "prop spam" })).StatusCode);
		(await CommandAsync(mod, "ban.edit", new { steamId = Player, minutes = -1, reason = "prop spam" })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Bans!.Entries[0].Reason == "prop spam");
		var changed = _panel.Game.Bans!.Entries[0];
		Assert.True(changed.Changed > ban.Changed);
		Assert.Equal(ban with { Reason = "prop spam", Changed = changed.Changed }, changed);
		Assert.Equal(["Prop spam", "Rude names"], (await mod.GetFromJsonAsync<JsonElement>(One)).GetProperty("reasons").EnumerateArray().Select(r => r.GetProperty("text").GetString()));
	}

	[Fact]
	public async Task Changing_a_ban_can_wait_for_a_server_that_is_off()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		_panel.Addon.Bans.Add(new Punishment(Player, "Pat", "spam", null, 1, 0, 5));
		Assert.Equal(HttpStatusCode.Accepted, (await CommandAsync(browser, "ban.edit", new { steamId = Player, minutes = -1, reason = "later" })).StatusCode);
		_panel.Addon.Start();
		await Eventually(() => _panel.Game.Bans?.Entries.SingleOrDefault()?.Reason == "later");
	}
}
