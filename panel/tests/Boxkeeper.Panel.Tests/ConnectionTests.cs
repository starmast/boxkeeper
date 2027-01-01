using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FakeServer;
using Microsoft.Extensions.DependencyInjection;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>Who was on the server when, from which computer, and what Steam says about them.</summary>
public sealed class ConnectionTests : IDisposable
{
	private const string Sam = "76561197960265731", Casey = "76561197960265732", Helper = "76561197960265733";
	private const string Home = "0123456789abcdef0123456789abcdef", Cafe = "fedcba9876543210fedcba9876543210";

	private readonly PanelFixture _panel = new();

	public void Dispose() => _panel.Dispose();

	private static Task<JsonElement> Get(HttpClient browser, string path) => browser.GetFromJsonAsync<JsonElement>(One + path);

	private static async Task<List<JsonElement>> VisitsAsync(HttpClient browser, string steamId, string more = "") => [.. (await Get(browser, $"/players/{steamId}/visits{more}")).EnumerateArray()];

	/// <summary>Waits until the panel has read everything the addon wrote so far.</summary>
	private async Task CaughtUpAsync(FakeAddon? addon = null)
	{
		addon ??= _panel.Addon;
		var name = "Marker " + Guid.NewGuid().ToString("N");
		addon.Emit(Joined(name));
		await Eventually(() => _panel.Joins().Contains(name));
	}

	private static string? Text(JsonElement of, string name) => of.TryGetProperty(name, out var value) ? value.GetString() : null;

	[Fact]
	public async Task Keeps_every_visit_and_how_it_ended()
	{
		var browser = await _panel.SetUpAsync();
		_panel.Addon.Join(Sam, "Sam", Home);
		_panel.Addon.Leave(Sam, "Sam");
		_panel.Addon.Join(Sam, "Sam", Cafe, owner: Casey);
		_panel.Addon.Leave(Sam, "Sammy", "kicked");
		_panel.Addon.Emit(new AddonEvent(0, 0, "ban.refused", null, Sam, "Sam", null, null, null, null, null, "Sam tried to join but is banned."));
		_panel.Addon.Join(Sam, "Sam");
		await CaughtUpAsync();

		var visits = await VisitsAsync(browser, Sam);
		Assert.Equal([null, "ban.refused", "kicked", null], visits.Select(v => Text(v, "ending")));
		Assert.Equal([null, null, "FEDCBA98", "01234567"], visits.Select(v => Text(v, "computer")));
		Assert.Equal([null, null, Casey, null], visits.Select(v => Text(v, "owner")));
		Assert.Equal(["Sam", "Sam", "Sammy", "Sam"], visits.Select(v => Text(v, "name")));
		Assert.Equal([false, true, true, true], visits.Select(v => v.GetProperty("leftAt").ValueKind == JsonValueKind.Number));

		// The whole ID stays in the panel.
		Assert.DoesNotContain(Cafe, await browser.GetStringAsync($"{One}/players/{Sam}/visits"), StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("plays on computer", await browser.GetStringAsync(One + "/activity"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task Visits_end_when_the_server_does()
	{
		var browser = await _panel.SetUpAsync();
		_panel.Addon.Join(Sam, "Sam", Home);
		await CaughtUpAsync();
		_panel.Addon.Dispose();
		using var next = new FakeAddon(_panel.ServerFolder);
		next.Users.AddRange(_panel.Addon.Users);
		next.Start();
		next.Leave(Casey, "Casey", seconds: 3600); // Was there before the addon.
		await CaughtUpAsync(next);

		var visit = Assert.Single(await VisitsAsync(browser, Sam));
		Assert.Equal("stopped", Text(visit, "ending"));
		Assert.True(visit.GetProperty("leftAt").GetInt64() >= visit.GetProperty("joinedAt").GetInt64());
		var unseen = Assert.Single(await VisitsAsync(browser, Casey));
		Assert.Equal(3600, unseen.GetProperty("leftAt").GetInt64() - unseen.GetProperty("joinedAt").GetInt64());
	}

	[Fact]
	public void A_visit_lasts_until_the_panel_saw_the_server_stop()
	{
		var database = _panel.Services.GetRequiredService<Database>();
		var earlier = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 10_000; // Not years ago. The panel deletes what is that old, and it does so right after the start.
		void Add(string epoch, long seq, long at, string type) => database.AddEvents("s009", epoch, [new AddonEvent(seq, at, type, null, Sam, "Sam", null, null, null, null, null, null)]);
		Add("a", 1, earlier + 100, "player.join");
		Add("a", 2, earlier + 160, "kick");
		Add("b", 1, earlier + 900, "addon.start");
		Add("b", 2, earlier + 1000, "player.join");
		var stopped = database.AddPanelActivity("s009", "panel.stop", null, $"The panel stopped the server.").At;
		Add("c", 1, stopped + 500, "addon.start");
		Assert.Equal([stopped, earlier + 160], database.Visits("s009", Sam, long.MaxValue, 10).Select(v => v.LeftAt!.Value));
	}

	[Fact]
	public async Task Being_refused_during_a_visit_is_one_visit()
	{
		var browser = await _panel.SetUpAsync();
		_panel.Addon.Join(Sam, "Sam", Home);
		_panel.Addon.Emit(new AddonEvent(0, 0, "evader.refused", null, Sam, "Sam", null, null, null, null, null, "Sam may be getting around a ban."));
		_panel.Addon.Leave(Sam, "Sam", "kicked");
		await CaughtUpAsync();
		Assert.Equal("kicked", Text(Assert.Single(await VisitsAsync(browser, Sam)), "ending"));
	}

	[Fact]
	public async Task Shows_older_visits_on_request()
	{
		var browser = await _panel.SetUpAsync();
		for (var i = 0; i < 30; i++)
		{
			_panel.Addon.Join(Sam, "Sam");
			_panel.Addon.Leave(Sam, "Sam");
		}
		await CaughtUpAsync();
		var newest = await VisitsAsync(browser, Sam);
		var older = await VisitsAsync(browser, Sam, "?before=" + newest[^1].GetProperty("id").GetInt64());
		Assert.Equal((25, 5), (newest.Count, older.Count));
	}

	[Fact]
	public async Task Shows_other_accounts_on_the_same_computer_to_staff_who_may_know()
	{
		_panel.Addon.Ranks.Add(new Rank("helper", "Helper", 10, "player", ["panel.access"]));
		_panel.Addon.Users.Add(new RankedUser(Helper, "Hal", "helper"));
		_panel.Addon.Bans.Add(new Punishment(Casey, "Casey", "Griefing", null, 1, 0));
		var browser = await _panel.SetUpAsync();
		_panel.Addon.Join(Casey, "Casey", Home);
		_panel.Addon.Leave(Casey, "Casey", "banned");
		_panel.Addon.Join(Sam, "Sam", Home);
		_panel.Addon.Join(Helper, "Hal", Cafe);
		_panel.Addon.Emit(new AddonEvent(0, 0, "evader.found", null, Sam, "Sam", "Griefing", null, null, null, null, "Sam may be getting around a ban."));
		await CaughtUpAsync();

		var moderator = await _panel.SteamBrowserAsync(Mod);
		var other = Assert.Single((await Get(moderator, "/players/" + Sam)).GetProperty("others").EnumerateArray().ToList());
		Assert.Equal((Casey, "Casey", true), (Text(other, "steamId"), Text(other, "name"), other.GetProperty("isBanned").GetBoolean()));
		Assert.Empty((await Get(browser, "/players/" + Helper)).GetProperty("others").EnumerateArray());

		var helper = await _panel.SteamBrowserAsync(Helper);
		var hidden = await Get(helper, "/players/" + Sam);
		Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (hidden.GetProperty("others").ValueKind, hidden.GetProperty("account").ValueKind));
		Assert.Null(Text(Assert.Single(await VisitsAsync(helper, Sam)), "computer"));
		Assert.Equal(HttpStatusCode.OK, (await helper.GetAsync(One + "/activity")).StatusCode);
		Assert.DoesNotContain("getting around", await helper.GetStringAsync(One + "/activity?group=bans"), StringComparison.Ordinal);
		Assert.Contains("getting around", await browser.GetStringAsync(One + "/activity?group=bans"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task Knows_a_computer_by_either_of_its_IDs()
	{
		const string New = "00112233445566778899aabbccddeeff", Given = "ffeeddccbbaa99887766554433221100";
		await _panel.SetUpAsync();
		_panel.Addon.Join(Casey, "Casey", Home, saved: Given);
		_panel.Addon.Join(Sam, "Sam", New, saved: Given); // Another graphics card.
		_panel.Addon.Join(Helper, "Hal", Home, saved: Cafe); // The saved one was deleted.
		await CaughtUpAsync();
		var database = _panel.Services.GetRequiredService<Database>();
		Assert.Equal([Sam, Helper], database.OnSameComputer("s001", Casey).Select(o => o.SteamId).Order());
		Assert.Equal([Casey], database.OnSameComputer("s001", Sam).Select(o => o.SteamId));
		Assert.Equal(Home[..8], Assert.Single(database.Visits("s001", Casey, long.MaxValue, 10)).Computer![..8]);
	}

	[Fact]
	public async Task Another_servers_computers_stay_apart_and_go_with_the_server()
	{
		var browser = await _panel.SetUpAsync();
		_panel.Addon.Join(Sam, "Sam", Home);
		await CaughtUpAsync();
		var database = _panel.Services.GetRequiredService<Database>();
		database.AddEvents("s002", "x", [new AddonEvent(1, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "player.computer", null, Casey, "Casey", null, null, null, null, null, null) { Computer = Home }]);
		Assert.Empty(database.OnSameComputer("s001", Sam));
		Assert.Empty(database.OnSameComputer("s002", Casey));

		(await browser.DeleteAsync(One)).EnsureSuccessStatusCode();
		Assert.Empty(database.Visits("s001", Sam, long.MaxValue, 10));
		Assert.Single(database.Visits("s002", Casey, long.MaxValue, 10));
	}

	private const string Fresh = "<visibilityState>3</visibilityState><vacBanned>1</vacBanned><tradeBanState>None</tradeBanState><isLimitedAccount>1</isLimitedAccount>";

	private string Made(int daysAgo) => $"<memberSince>{_panel.Clock.GetUtcNow().AddDays(-daysAgo).ToString("MMMM d, yyyy", CultureInfo.InvariantCulture)}</memberSince>";

	private List<string> Warnings() => [.. _panel.Services.GetRequiredService<Database>().FindActivity(new ActivityFilter("s001", ["player.account"])).Select(a => a.Message!)];

	[Fact]
	public async Task Warns_once_about_a_new_account()
	{
		_panel.Internet.Profiles[Player] = FakeInternet.Profile(Player, Fresh + Made(3));
		_panel.Internet.BusyFor = 1;
		var browser = await _panel.SetUpAsync();
		await Eventually(() => Warnings().Count == 1);
		Assert.Equal("Pat's Steam account: Made 3 days ago, VAC ban.", Warnings()[0]);

		var flags = (await Get(browser, "")).GetProperty("players")[0].GetProperty("flags").EnumerateArray().Select(f => f.GetString());
		Assert.Equal(["new account", "VAC ban"], flags);
		var account = (await Get(browser, "/players/" + Player)).GetProperty("account");
		Assert.True(account.GetProperty("isLimited").GetBoolean() && account.GetProperty("isVacBanned").GetBoolean() && !account.GetProperty("isPrivate").GetBoolean());

		// Coming back doesn't ask Steam or tell staff again.
		_panel.Addon.Join(Player, "Pat");
		_panel.Addon.Join(Sam, "Sam");
		await Eventually(() => _panel.Internet.LookedUp.Contains(Sam));
		Assert.Equal([Player, Player, Sam], _panel.Internet.LookedUp);
		Assert.Single(Warnings());
	}

	[Fact]
	public async Task Someone_without_a_profile_holds_nobody_up()
	{
		_panel.Internet.Profiles[Player] = "<!DOCTYPE html><html><p>The specified profile could not be found.";
		await _panel.SetUpAsync();
		_panel.Addon.Join(Sam, "Sam");
		await Eventually(() => _panel.Services.GetRequiredService<Database>().Accounts([Sam]).Count == 1);
		Assert.Equal([Player, Sam], _panel.Internet.LookedUp);
	}

	[Fact]
	public async Task Only_asks_Steam_about_real_IDs()
	{
		await _panel.SetUpAsync();
		_panel.Addon.Join("../../login/logout", "Someone");
		_panel.Addon.Join(Sam, "Sam");
		await Eventually(() => _panel.Internet.LookedUp.Contains(Sam));
		Assert.Equal([Player, Sam], _panel.Internet.LookedUp);
	}

	[Fact]
	public async Task Owners_can_turn_the_check_off()
	{
		var browser = await _panel.SetUpAsync();
		Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync("/api/panel/accounts", new { newDays = -1 })).StatusCode);
		(await browser.PostAsJsonAsync("/api/panel/accounts", new { isOn = true, newDays = 0 })).EnsureSuccessStatusCode();
		_panel.Internet.Profiles[Sam] = FakeInternet.Profile(Sam, "<visibilityState>3</visibilityState>" + Made(1));
		_panel.Addon.Join(Sam, "Sam");
		await Eventually(() => _panel.Services.GetRequiredService<Database>().Accounts([Sam]).Count == 1);
		Assert.Empty(Warnings());

		(await browser.PostAsJsonAsync("/api/panel/accounts", new { isOn = false })).EnsureSuccessStatusCode();
		var asked = _panel.Internet.LookedUp.Count;
		_panel.Addon.Join(Casey, "Casey");
		await CaughtUpAsync();
		await Task.Delay(100);
		Assert.Equal(asked, _panel.Internet.LookedUp.Count);
		Assert.Equal(JsonValueKind.Null, (await Get(browser, "/players/" + Sam)).GetProperty("account").ValueKind);
		var settings = (await browser.GetFromJsonAsync<JsonElement>("/api/panel")).GetProperty("accounts");
		Assert.Equal((false, 0), (settings.GetProperty("isOn").GetBoolean(), settings.GetProperty("newDays").GetInt32()));

		var admin = await _panel.SteamBrowserAsync(Admin);
		Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/panel/accounts", new { isOn = true })).StatusCode);
	}

	[Theory]
	[InlineData("<memberSince>September 12, 2003</memberSince>", "2003-09-12")]
	[InlineData("<memberSince>March 4</memberSince>", "2026-03-04")]
	[InlineData("<memberSince>December 30</memberSince>", "2025-12-30")]
	[InlineData("<memberSince>soon</memberSince>", null)]
	[InlineData("", null)]
	public void Reads_when_an_account_was_made(string about, string? made)
	{
		var account = SteamAccounts.Read(Sam, FakeInternet.Profile(Sam, about), new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero))!;
		Assert.Equal(made, account.MadeAt is { } at ? DateTimeOffset.FromUnixTimeSeconds(at).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null);
	}

	[Fact]
	public void Reads_only_the_profile_that_was_asked_for()
	{
		var now = DateTimeOffset.UtcNow;
		var hidden = SteamAccounts.Read(Sam, FakeInternet.Profile(Sam, "<visibilityState>1</visibilityState><tradeBanState>Probation</tradeBanState>"), now)!;
		Assert.Equal((true, "Probation", false, false), (hidden.IsPrivate, hidden.TradeBan, hidden.IsVacBanned, hidden.IsLimited));
		Assert.Null(SteamAccounts.Read(Sam, FakeInternet.Profile(Casey, ""), now));
		Assert.Null(SteamAccounts.Read(Sam, "<response><error>Failed loading profile data, please try again later.</error></response>", now));
		Assert.Null(SteamAccounts.Read(Sam, $"<!DOCTYPE x [<!ENTITY a \"b\">]><profile><steamID64>{Sam}</steamID64></profile>", now));
		Assert.Null(SteamAccounts.Read(Sam, "<!DOCTYPE html><html><p>The specified profile could not be found.", now));
		Assert.NotNull(SteamAccounts.Read(Sam, FakeInternet.Profile(Sam, "<steamID><![CDATA[S\u0003am]]></steamID>"), now));
	}
}
