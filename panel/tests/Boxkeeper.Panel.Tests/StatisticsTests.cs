using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using Microsoft.Extensions.DependencyInjection;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>The charts, and what staff did.</summary>
public sealed class StatisticsTests : IDisposable
{
	private const string Stranger = "76561197960265725", Two = "/api/servers/s002";

	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private Database Data => _panel.Services.GetRequiredService<Database>();
	private static Task<JsonElement> GetAsync(HttpClient browser, string address) => browser.GetFromJsonAsync<JsonElement>(address);
	private static async Task<List<JsonElement>> PointsAsync(HttpClient browser, string more = "") => [.. (await GetAsync(browser, One + "/samples" + more)).GetProperty("points").EnumerateArray()];

	[Fact]
	public async Task Writes_down_how_busy_a_server_is_with_a_gap_while_it_is_off()
	{
		var browser = await _panel.SetUpAsync();
		var before = _panel.Addon.Players.Count;
		var start = DateTimeOffset.FromUnixTimeSeconds((_panel.Clock.GetUtcNow().ToUnixTimeSeconds() / Samples.Step * Samples.Step) + (Samples.Step * 10));
		async Task Minutes(int minutes) { _panel.Clock.MoveTo(start.AddMinutes(minutes)); await Task.Delay(300); }

		// The highest number counts, not the last one.
		await Minutes(0);
		_panel.Addon.Players.Add(new OnlinePlayer(Stranger, "Robin", "player", 20, 0));
		await Eventually(() => _panel.Game.Snapshot?.Players.Count == before + 1);
		await Task.Delay(200);
		_panel.Addon.Players.Clear();
		await Eventually(() => _panel.Game.Snapshot?.Players.Count == 0);
		await Minutes(5);
		_panel.Addon.Silent = true;
		await Eventually(() => _panel.Game.Status != ServerStatus.Online);
		await Minutes(10);
		await Minutes(15);
		_panel.Addon.Silent = false;
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		await Minutes(20);
		await Minutes(25);

		var at = start.ToUnixTimeSeconds();
		var points = (await PointsAsync(browser)).Where(p => p.GetProperty("at").GetInt64() >= at).ToDictionary(p => p.GetProperty("at").GetInt64() - at, p => p.GetProperty("players").GetInt32());
		Assert.Equal(before + 1, points[0]);
		Assert.Equal(0, points[300]);
		Assert.DoesNotContain(600, points.Keys);
		Assert.Equal(0, points[1200]);
		Assert.All(await PointsAsync(browser), p => Assert.Equal(JsonValueKind.Null, p.GetProperty("cpu").ValueKind)); // The panel didn't start this one.
	}

	[Fact]
	public async Task Puts_longer_periods_together()
	{
		var browser = await _panel.SetUpAsync();
		var today = new DateTimeOffset(_panel.Clock.GetUtcNow().UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
		_panel.Clock.MoveTo(today.AddHours(12));
		var midnight = today.ToUnixTimeSeconds();
		Data.AddSample("s001", new Sample(midnight - 600, 7, 50, 1000));
		Data.AddSample("s001", new Sample(midnight + 300, 3, 100, 3000));
		Data.AddSample("s001", new Sample(midnight + 600, 5, 200, 2000));
		Data.AddSample("s001", new Sample(midnight + 900, null, null, null));
		Data.AddSample("s002", new Sample(midnight + 600, 99, 1, 1));

		Assert.Equal([midnight - 600, midnight + 300, midnight + 600, midnight + 900], (await PointsAsync(browser)).Select(p => p.GetProperty("at").GetInt64()).Where(a => a >= midnight - 600 && a <= midnight + 900));
		var days = (await PointsAsync(browser, "?period=year")).Where(p => p.GetProperty("at").GetInt64() >= midnight).ToList();
		Assert.Equal((midnight, 5, 150.0, 3000L), (days[0].GetProperty("at").GetInt64(), days[0].GetProperty("players").GetInt32(), days[0].GetProperty("cpu").GetDouble(), days[0].GetProperty("memory").GetInt64()));

		// Where it is already an hour later, all of this was on the same day.
		var ahead = (await PointsAsync(browser, "?period=year&offset=60")).Single(p => p.GetProperty("at").GetInt64() == midnight - 3600);
		Assert.Equal(7, ahead.GetProperty("players").GetInt32());

		// The same minutes again, after the panel was started again.
		Data.AddSample("s001", new Sample(midnight + 900, 2, 10, null));
		Data.AddSample("s001", new Sample(midnight + 900, 1, 30, 500));
		Assert.Equal(new Sample(midnight + 900, 2, 20, 500), Data.Samples("s001", midnight, 300).Single(s => s.At == midnight + 900));

		Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync(One + "/samples?period=decade")).StatusCode);
		Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(One + "/samples?period=month&offset=2000000000")).StatusCode);
		(await browser.DeleteAsync(One)).EnsureSuccessStatusCode();
		Assert.Empty(Data.Samples("s001", 0, 300));
		Assert.Single(Data.Samples("s002", 0, 300));
	}

	private static Actor Who(string id, string name) => new("user", id, name);

	[Fact]
	public async Task Counts_what_staff_did()
	{
		var browser = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(browser, "Two", a => a.Users.Add(new RankedUser(Mod, "Moe", "moderator")));
		var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		void Did(FakeServer.FakeAddon addon, string type, Actor? by, long daysAgo = 0) =>
			addon.Emit(new AddonEvent(0, now - (daysAgo * 86400) - 60, type, by, Player, "Pat", "x", null, null, null, null, null));
		var moe = Who(Mod, "Moe");
		Did(_panel.Addon, "ban", moe);
		Did(_panel.Addon, "ban", moe, daysAgo: 20);
		Did(_panel.Addon, "ban", moe, daysAgo: 60);
		foreach (var type in new[] { "kick", "warn", "gag", "mute", "report.close", "ban.edit", "unban", "report.claim" }) Did(_panel.Addon, type, moe);
		Did(_panel.Addon, "kick", new Actor("console", null, "Boxkeeper")); // By itself.
		Did(_panel.Addon, "warn", Who(Stranger, "Robin")); // Was staff at the time.
		Did(two, "ban", moe);
		_panel.Addon.Emit(new AddonEvent(0, now - 7200, "player.join", null, Mod, "Moe", null, null, null, null, null, null));
		_panel.Addon.Emit(new AddonEvent(0, now - 3600, "player.leave", null, Mod, "Moe", null, null, null, null, null, null) { Seconds = 3600 });
		await Eventually(() => Data.StaffWork("s002", 0).Count > 0 && Data.SecondsHere("s001", [Mod], 0, 0).Count > 0);

		async Task<Dictionary<string, JsonElement>> WorkAsync(HttpClient who, string more) => (await GetAsync(who, One + "/work" + more)).EnumerateArray().ToDictionary(r => r.GetProperty("steamId").GetString()!);
		static long[] Of(JsonElement row) => [.. new[] { "bans", "kicks", "warnings", "silences", "reports" }.Select(k => row.GetProperty(k).GetInt64())];
		var month = await WorkAsync(browser, "");
		var first = Of(month[Mod]);
		Assert.Equal("Moe", month[Mod].GetProperty("name").GetString());
		Assert.InRange(month[Mod].GetProperty("seconds").GetInt64(), 3590, 3610);
		Assert.Equal([0, 0, 1, 0, 0], Of(month[Stranger]));
		Assert.Equal([0, 0, 0, 0, 0], Of(month[Admin])); // Did nothing.
		Assert.DoesNotContain(Player, month.Keys);
		Assert.Equal([2, 1, 1, 2, 1], first);
		Assert.Equal(1, Of((await WorkAsync(browser, "?days=7"))[Mod])[0]);
		Assert.Equal(3, Of((await WorkAsync(browser, "?days=90"))[Mod])[0]);
		Assert.Equal(3, Of((await WorkAsync(browser, "?all=true"))[Mod])[0]);

		// A shared ban counts once, for who gave it. The one from the panel belongs to no server.
		(await browser.PostAsJsonAsync("/api/sharing", new { all = new { bans = true, gags = false, mutes = false }, groups = Array.Empty<object>(), onlyReceive = Array.Empty<string>() })).EnsureSuccessStatusCode();
		var owner = await _panel.SteamBrowserAsync(Owner);
		(await browser.PostAsJsonAsync("/api/panel/owners", new { steamId = Owner, name = "Olive" })).EnsureSuccessStatusCode();
		(await owner.PostAsJsonAsync("/api/shared/all/bans", new { steamId = Stranger, name = "Robin", minutes = 0, reason = "x" })).EnsureSuccessStatusCode();
		(await owner.PostAsJsonAsync("/api/shared/all/bans/" + Stranger, new { minutes = 60, reason = "Shorter" })).EnsureSuccessStatusCode();
		await Eventually(() => two.Bans.ToArray().Any(b => b.SteamId == Stranger));
		Assert.Equal(1, Of((await WorkAsync(owner, "?all=true"))[Owner])[0]);
		Assert.Equal(0, Of((await WorkAsync(owner, ""))[Owner])[0]);

		// Only for those who can give ranks, and only from where they can.
		var admin = await _panel.SteamBrowserAsync(Admin);
		var mod = await _panel.SteamBrowserAsync(Mod);
		Assert.Equal(HttpStatusCode.Forbidden, (await mod.GetAsync(One + "/work")).StatusCode);
		Assert.False((await GetAsync(mod, One)).GetProperty("canSeeWork").GetBoolean());
		Assert.True((await GetAsync(owner, Two)).GetProperty("canSeeWork").GetBoolean());
		if ((await GetAsync(admin, One)).GetProperty("canSeeWork").GetBoolean())
			Assert.Equal(first[0], Of((await WorkAsync(admin, "?all=true"))[Mod])[0]);
		else Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(One + "/work")).StatusCode);
		Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync(One + "/work?days=1000")).StatusCode);
	}
}
