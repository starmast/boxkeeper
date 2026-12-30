using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using FakeServer;
using Microsoft.Extensions.DependencyInjection;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>Banned players who ask for another look at their ban, and staff who answer.</summary>
public sealed class AppealTests : IDisposable
{
	private const string Sam = "76561197960265731", Kim = "76561197960265732", Two = "/api/servers/s002";

	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private static async Task Turn(HttpClient owner, bool isOn = true) => (await owner.PostAsJsonAsync("/api/panel/appeals", new { isOn })).EnsureSuccessStatusCode();

	private static async Task Ban(HttpClient staff, string server, string steamId, long minutes = 0) =>
		(await staff.PostAsJsonAsync($"{server}/commands/ban", new { steamId, name = "Pat", minutes, reason = "Prop spam" })).EnsureSuccessStatusCode();

	private static Task<JsonElement> GetAsync(HttpClient browser, string address) => browser.GetFromJsonAsync<JsonElement>(address);
	private static async Task<JsonElement> OwnBan(HttpClient player) => Assert.Single((await GetAsync(player, "/api/appeal")).GetProperty("bans").EnumerateArray());

	private static async Task<HttpResponseMessage> WriteAsync(HttpClient player, string text = "I didn't know. Sorry!")
	{
		var ban = await OwnBan(player);
		return await player.PostAsJsonAsync("/api/appeal", new { place = ban.GetProperty("place").GetString(), at = ban.GetProperty("at").GetInt64(), text });
	}

	private static async Task<List<JsonElement>> Waiting(HttpClient staff) => [.. (await GetAsync(staff, "/api/appeals")).EnumerateArray()];
	private static Task<HttpResponseMessage> AnswerAsync(HttpClient staff, long id, string action, long? minutes = null, string text = "") => staff.PostAsJsonAsync($"/api/appeals/{id}", new { action, minutes, text });
	private static long IdOf(JsonElement appeal) => appeal.GetProperty("id").GetInt64();
	private static string? State(JsonElement holder) => holder.GetProperty("appeal").GetProperty("state").GetString();

	/// <summary>A player with a ban from the moderator who has written an appeal.</summary>
	private async Task<(HttpClient Owner, HttpClient Player)> WithAppealAsync(long minutes = 0)
	{
		var owner = await _panel.SetUpAsync();
		await Turn(owner);
		await Ban(await _panel.SteamBrowserAsync(Mod), One, Player, minutes);
		await Eventually(() => _panel.Game.Bans!.Entries.Count == 1);
		var player = await _panel.SteamBrowserAsync(Player);
		Assert.Equal(HttpStatusCode.NoContent, (await WriteAsync(player)).StatusCode);
		return (owner, player);
	}

	[Fact]
	public async Task Nobody_can_appeal_until_it_is_turned_on()
	{
		var owner = await _panel.SetUpAsync();
		await Ban(owner, One, Player);
		var player = await _panel.SteamBrowserAsync(Player);
		var own = await GetAsync(player, "/api/appeal");
		Assert.False(own.GetProperty("isOn").GetBoolean());
		Assert.False(own.TryGetProperty("bans", out _));
		Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync("/api/appeal", new { place = "s001", at = 1, text = "Hi" })).StatusCode);
		Assert.False((await GetAsync(player, "/api/session")).GetProperty("appeals").GetBoolean());

		await Turn(owner);
		Assert.True((await GetAsync(player, "/api/session")).GetProperty("appeals").GetBoolean());
		Assert.Equal(JsonValueKind.Null, (await GetAsync(_panel.Browser(), "/api/appeal")).GetProperty("steamId").ValueKind);
		Assert.Equal(HttpStatusCode.Unauthorized, (await _panel.Browser().PostAsJsonAsync("/api/appeal", new { place = "s001", at = 1, text = "Hi" })).StatusCode);
	}

	[Fact]
	public async Task A_ban_can_be_lifted_after_an_appeal()
	{
		var (owner, player) = await WithAppealAsync();
		var page = await player.GetStringAsync("/api/appeal");
		Assert.True(page.Contains("Prop spam") && !page.Contains(Mod) && !page.Contains("Moe"));
		Assert.Equal("open", State(await OwnBan(player)));
		Assert.Equal(HttpStatusCode.BadRequest, (await WriteAsync(player, "Hello?")).StatusCode); // Once is enough.

		var admin = await _panel.SteamBrowserAsync(Admin);
		Assert.Equal((true, 1), ((await GetAsync(admin, "/api/appeals/waiting")).GetProperty("isShown").GetBoolean(), (await GetAsync(admin, "/api/appeals/waiting")).GetProperty("waiting").GetInt32()));
		var appeal = Assert.Single(await Waiting(admin));
		Assert.Equal(("I didn't know. Sorry!", "Prop spam", false, 1), (appeal.GetProperty("text").GetString(), appeal.GetProperty("ban").GetProperty("reason").GetString(), appeal.GetProperty("isOwnBan").GetBoolean(), appeal.GetProperty("bans").GetInt32()));
		Assert.Equal(Mod, appeal.GetProperty("ban").GetProperty("by").GetProperty("steamId").GetString());

		(await AnswerAsync(admin, IdOf(appeal), "lift", text: "Welcome back.")).EnsureSuccessStatusCode();
		Assert.Empty(_panel.Addon.Bans);
		Assert.Empty(await Waiting(admin));
		await Eventually(() => _panel.Game.Bans!.Entries.Count == 0);
		var own = await GetAsync(player, "/api/appeal");
		Assert.Empty(own.GetProperty("bans").EnumerateArray());
		var past = Assert.Single(own.GetProperty("past").EnumerateArray());
		Assert.Equal(("lifted", "Welcome back."), (State(past), past.GetProperty("appeal").GetProperty("answer").GetString()));
		Assert.DoesNotContain("Ada", own.ToString());

		var done = Assert.Single((await GetAsync(admin, "/api/appeals?answered=true")).EnumerateArray());
		Assert.Equal((Admin, false), (done.GetProperty("by").GetProperty("steamId").GetString(), done.GetProperty("wasOwnBan").GetBoolean()));
		var log = (await owner.GetFromJsonAsync<JsonElement>(One + "/activity?group=appeals")).EnumerateArray().Select(e => e.GetProperty("message").GetString()).ToList();
		Assert.Equal(["Ada lifted Pat's ban after an appeal. Answer: Welcome back.", "Pat appeals their ban: I didn't know. Sorry!"], log);
	}

	[Fact]
	public async Task After_a_no_they_have_to_wait()
	{
		var (owner, player) = await WithAppealAsync();
		var id = IdOf((await Waiting(owner)).Single());
		(await AnswerAsync(owner, id, "refuse", text: "No.\u0007\nReally.")).EnsureSuccessStatusCode();
		Assert.Equal(HttpStatusCode.Conflict, (await AnswerAsync(owner, id, "lift")).StatusCode);
		Assert.Single(_panel.Addon.Bans);
		var ban = await OwnBan(player);
		Assert.Equal(("refused", "No. \nReally.", false), (State(ban), ban.GetProperty("appeal").GetProperty("answer").GetString(), ban.GetProperty("canWrite").GetBoolean()));
		Assert.InRange(ban.GetProperty("nextAt").GetInt64() - DateTimeOffset.UtcNow.ToUnixTimeSeconds(), (30 * 86400) - 60, 30 * 86400);
		Assert.Equal(HttpStatusCode.BadRequest, (await WriteAsync(player)).StatusCode);

		var database = _panel.Services.GetRequiredService<Database>();
		var old = database.Appeals(id: id).Single();
		database.SaveAppeal(old with { AnsweredAt = old.AnsweredAt - (31 * 86400) });
		Assert.Equal(HttpStatusCode.NoContent, (await WriteAsync(player, "And now?")).StatusCode);
		Assert.Equal(1, (await Waiting(owner)).Single().GetProperty("earlier").GetInt32());
	}

	[Fact]
	public async Task A_ban_can_be_made_shorter()
	{
		var (_, player) = await WithAppealAsync(minutes: 20000);
		var admin = await _panel.SteamBrowserAsync(Admin);
		var id = IdOf((await Waiting(admin)).Single());
		foreach (var bad in new long?[] { null, 0, -5, 20001, long.MaxValue }) Assert.Equal(HttpStatusCode.BadRequest, (await AnswerAsync(admin, id, "shorten", bad)).StatusCode);
		Assert.Equal(HttpStatusCode.BadRequest, (await AnswerAsync(admin, id, "explode")).StatusCode);
		(await AnswerAsync(admin, id, "shorten", 1440)).EnsureSuccessStatusCode();
		Assert.InRange(_panel.Addon.Bans.Single().Until - DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 86400 - 90, 86400 + 90);
		await Eventually(() => OwnBan(player).Result is var ban && State(ban) == "shortened" && ban.GetProperty("until").GetInt64() == _panel.Addon.Bans.Single().Until);
	}

	[Fact]
	public async Task An_answer_stays_when_the_ban_ends_with_it()
	{
		var (owner, _) = await WithAppealAsync();
		var database = _panel.Services.GetRequiredService<Database>();

		// Someone looks at the open appeals just before the answer, and sees just after it that there is no ban any more.
		var open = database.Appeals(state: Appeal.Open).Single();
		(await AnswerAsync(owner, open.Id, "lift", text: "Welcome back.")).EnsureSuccessStatusCode();
		database.SaveAppeal(open with { State = Appeal.Over });
		var kept = database.Appeals(id: open.Id).Single();
		Assert.Equal((Appeal.Lifted, "Welcome back."), (kept.State, kept.Answer));
	}

	[Fact]
	public async Task People_only_reach_their_own_bans()
	{
		var (_, player) = await WithAppealAsync();
		var ban = await OwnBan(player);
		var stranger = await _panel.SteamBrowserAsync(Sam);
		Assert.Empty((await GetAsync(stranger, "/api/appeal")).GetProperty("bans").EnumerateArray());
		var taken = await stranger.PostAsJsonAsync("/api/appeal", new { place = "s001", at = ban.GetProperty("at").GetInt64(), text = "Mine" });
		var invented = await stranger.PostAsJsonAsync("/api/appeal", new { place = "s999", at = 5, text = "Mine" });
		Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (taken.StatusCode, invented.StatusCode));
		Assert.Equal(await MessageOf(taken), await MessageOf(invented)); // Nobody learns whether a ban exists.
		foreach (var text in new[] { "", " \n ", new string('x', 1001) }) Assert.Equal(HttpStatusCode.BadRequest, (await WriteAsync(player, text)).StatusCode);

		// Everything else in the panel is closed to them.
		foreach (var address in new[] { "/api/appeals", "/api/appeals/waiting", "/api/live", "/api/servers", "/api/shared", "/api/sharing/staff" })
			Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(address)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await AnswerAsync(player, 1, "lift")).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await player.PostAsJsonAsync("/api/panel/appeals", new { isOn = false })).StatusCode);
	}

	[Fact]
	public async Task Only_staff_who_can_unban_there_see_an_appeal()
	{
		var (owner, _) = await WithAppealAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two", a => a.Users.Add(new RankedUser(Kim, "Kim", "admin")));
		await Eventually(() => _panel.Servers.All[1].Game.RankOf(Kim)?.Id == "admin");
		var (mod, kim) = (await _panel.SteamBrowserAsync(Mod), await _panel.SteamBrowserAsync(Kim));
		var id = IdOf((await Waiting(owner)).Single());
		foreach (var browser in new[] { mod, kim })
		{
			Assert.Empty(await Waiting(browser));
			Assert.Equal(HttpStatusCode.NotFound, (await AnswerAsync(browser, id, "lift")).StatusCode);
		}
		Assert.False((await GetAsync(mod, "/api/appeals/waiting")).GetProperty("isShown").GetBoolean());
		Assert.DoesNotContain("appeal", await (await mod.GetAsync(One + "/activity")).Content.ReadAsStringAsync(), StringComparison.Ordinal);

		// Someone who is banned doesn't see their own, not even as staff who could end it. It says who banned them.
		_panel.Addon.Bans.Add(new Punishment(Admin, "Ada", "Rude", new Actor("user", Owner, "Olive"), 100, 0));
		_panel.Addon.Rev++;
		await Eventually(() => _panel.Game.Bans!.Entries.Count == 2);
		var admin = await _panel.SteamBrowserAsync(Admin);
		Assert.Equal(HttpStatusCode.NoContent, (await WriteAsync(admin)).StatusCode);
		Assert.Equal(2, (await Waiting(owner)).Count);
		var other = Assert.Single(await Waiting(admin));
		Assert.Equal(Player, other.GetProperty("steamId").GetString());
		var own = IdOf((await Waiting(owner)).Single(a => a.GetProperty("steamId").GetString() == Admin));
		Assert.Equal(HttpStatusCode.NotFound, (await AnswerAsync(admin, own, "lift")).StatusCode);
	}

	[Fact]
	public async Task It_shows_when_someone_answers_an_appeal_against_their_own_ban()
	{
		var owner = await _panel.SetUpAsync();
		await Turn(owner);
		var admin = await _panel.SteamBrowserAsync(Admin);
		await Ban(admin, One, Player);
		await Eventually(() => _panel.Game.Bans!.Entries.Count == 1);
		(await WriteAsync(await _panel.SteamBrowserAsync(Player))).EnsureSuccessStatusCode();
		var appeal = (await Waiting(admin)).Single();
		Assert.True(appeal.GetProperty("isOwnBan").GetBoolean());
		Assert.False((await Waiting(owner)).Single().GetProperty("isOwnBan").GetBoolean());
		(await AnswerAsync(admin, IdOf(appeal), "refuse")).EnsureSuccessStatusCode();
		Assert.True((await GetAsync(owner, "/api/appeals?answered=true"))[0].GetProperty("wasOwnBan").GetBoolean());
		Assert.Contains("Ada had given this ban.", await owner.GetStringAsync(One + "/activity?group=appeals"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task A_shared_ban_has_one_appeal()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two", a => a.Users.Add(new RankedUser(Kim, "Kim", "admin")));
		await Turn(owner);
		(await owner.PostAsJsonAsync("/api/sharing", new { all = new { bans = true }, groups = Array.Empty<object>(), onlyReceive = new[] { "s002" }, isCleaning = false })).EnsureSuccessStatusCode();
		await Ban(owner, One, Player);
		await Eventually(() => two.Bans.Count == 1);
		var player = await _panel.SteamBrowserAsync(Player);
		var ban = await OwnBan(player);
		Assert.Equal(("all", 2), (ban.GetProperty("place").GetString(), ban.GetProperty("servers").GetArrayLength()));
		(await WriteAsync(player)).EnsureSuccessStatusCode();

		// Kim is staff on a server that only receives, so it isn't for them to lift.
		await Eventually(() => _panel.Servers.All[1].Game.RankOf(Kim)?.Id == "admin");
		Assert.Empty(await Waiting(await _panel.SteamBrowserAsync(Kim)));

		var admin = await _panel.SteamBrowserAsync(Admin); // Staff on the first server, which gives.
		(await AnswerAsync(admin, IdOf((await Waiting(admin)).Single()), "lift")).EnsureSuccessStatusCode();
		await Eventually(() => two.Bans.Count == 0 && _panel.Addon.Bans.Count == 0);
		await Eventually(() => _panel.Services.GetRequiredService<Appeals>().BansOf(Player).Count == 0);

		// The owner does it for all of them at once.
		await Ban(owner, One, Sam);
		await Eventually(() => two.Bans.Count == 1);
		(await WriteAsync(await _panel.SteamBrowserAsync(Sam))).EnsureSuccessStatusCode();
		(await AnswerAsync(owner, IdOf((await Waiting(owner)).Single()), "shorten", 60)).EnsureSuccessStatusCode();
		await Eventually(() => two.Bans.Single().Until != 0 && _panel.Addon.Bans.Single().Until == two.Bans.Single().Until);
	}

	[Fact]
	public async Task An_appeal_stays_with_its_ban_when_sharing_changes()
	{
		var (owner, player) = await WithAppealAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		Task Share(bool bans) => owner.PostAsJsonAsync("/api/sharing", new { all = new { bans }, groups = Array.Empty<object>(), onlyReceive = Array.Empty<string>(), isCleaning = false });
		await Share(true);
		var appeals = _panel.Services.GetRequiredService<Appeals>();
		await Eventually(() => two.Bans.Count == 1 && appeals.BansOf(Player) is [{ Place: "all" }]);
		Assert.Equal("open", State(await OwnBan(player)));

		// One that they wrote about both stays that way when each server goes on with a ban of its own.
		await Ban(owner, One, Sam);
		await Eventually(() => two.Bans.Count == 2 && appeals.BansOf(Sam) is [{ Place: "all" }]);
		var sam = await _panel.SteamBrowserAsync(Sam);
		(await WriteAsync(sam)).EnsureSuccessStatusCode();
		await Share(false);
		await Eventually(() => appeals.BansOf(Sam) is [{ Place: "s001" }, { Place: "s002" }]);
		Assert.All((await GetAsync(sam, "/api/appeal")).GetProperty("bans").EnumerateArray(), b => Assert.Equal("open", State(b)));
		(await AnswerAsync(owner, IdOf((await Waiting(owner)).Single(a => a.GetProperty("steamId").GetString() == Sam)), "lift")).EnsureSuccessStatusCode();
		Assert.Equal([Player], _panel.Addon.Bans.Concat(two.Bans).Select(b => b.SteamId).Distinct());
	}

	[Fact]
	public async Task An_appeal_ends_with_the_ban()
	{
		var (owner, _) = await WithAppealAsync();
		(await owner.PostAsJsonAsync(One + "/commands/unban", new { steamId = Player })).EnsureSuccessStatusCode();
		await Eventually(() => Waiting(owner).Result.Count == 0);
		Assert.Equal("over", (await GetAsync(owner, "/api/appeals?answered=true"))[0].GetProperty("state").GetString());
	}

	[Fact]
	public async Task Only_one_answer_counts()
	{
		var (owner, _) = await WithAppealAsync();
		var admin = await _panel.SteamBrowserAsync(Admin);
		var id = IdOf((await Waiting(owner)).Single());
		var answers = await Task.WhenAll(AnswerAsync(owner, id, "lift"), AnswerAsync(admin, id, "refuse"), AnswerAsync(owner, id, "refuse"));
		Assert.Single(answers, a => a.IsSuccessStatusCode);
		Assert.All(answers.Where(a => !a.IsSuccessStatusCode), a => Assert.Equal(HttpStatusCode.Conflict, a.StatusCode));
	}

	[Fact]
	public async Task Steam_leads_back_to_the_page_and_players_dont_fill_the_log()
	{
		var owner = await _panel.SetUpAsync();
		await Turn(owner);
		var player = _panel.Browser();
		Assert.Equal("/appeal", (await SteamRoundTripAsync(player, Player, start: "?appeal=true")).Headers.Location!.ToString());
		Assert.Equal(Player, (await GetAsync(player, "/api/appeal")).GetProperty("steamId").GetString());
		Assert.Equal("/appeal?notice=steam-failed", (await SteamRoundTripAsync(_panel.Browser(), Player, start: "?appeal=true", tamper: r => r["openid.mode"] = "cancel")).Headers.Location!.ToString());
		await _panel.SteamBrowserAsync(Mod);
		var log = await owner.GetStringAsync("/api/panel/activity");
		Assert.True(log.Contains(Mod) && !log.Contains(Player));
	}

	[Fact]
	public async Task Strangers_cant_ask_all_the_time()
	{
		var owner = await _panel.SetUpAsync();
		await Turn(owner);
		var browser = _panel.Browser();
		for (var i = 0; i < 30; i++) (await browser.GetAsync("/api/appeal")).EnsureSuccessStatusCode();
		Assert.Equal(HttpStatusCode.TooManyRequests, (await browser.GetAsync("/api/appeal")).StatusCode);
		(await browser.GetAsync("/api/session")).EnsureSuccessStatusCode();
		for (var i = 0; i < 30; i++) await browser.GetAsync("/api/auth/steam/callback");
		Assert.Equal("/?notice=too-many", (await browser.GetAsync("/api/auth/steam/callback")).Headers.Location!.ToString());
	}

	[Fact]
	public async Task Discord_hears_about_appeals()
	{
		var owner = await _panel.SetUpAsync();
		await Turn(owner);
		(await owner.PostAsJsonAsync(One + "/webhooks", new { name = "appeals", url = "https://discord.com/api/webhooks/123456789/abcdefghijklmnopqrstuvwx", groups = new[] { "appeals" } })).EnsureSuccessStatusCode();
		await Ban(owner, One, Player);
		await Eventually(() => _panel.Game.Bans!.Entries.Count == 1);
		(await WriteAsync(await _panel.SteamBrowserAsync(Player), "@everyone [free](https://x.test)")).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Internet.Requests.Any(r => r.Url.Contains("discord")));
		var sent = JsonDocument.Parse(_panel.Internet.Requests.Single(r => r.Url.Contains("discord")).Body).RootElement.GetProperty("embeds")[0].GetProperty("description").GetString();
		Assert.Equal("Pat appeals their ban\\: \\@everyone \\[free\\]\\(https\\://x.test\\)", sent);
	}
}
