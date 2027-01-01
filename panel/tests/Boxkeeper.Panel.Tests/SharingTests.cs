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

/// <summary>Sharing between servers, with a whole panel and pretend servers.</summary>
public sealed class SharingTests : IDisposable
{
	private const string Stranger = "76561197960265725", Two = "/api/servers/s002";
	private static readonly SharedKinds AllKinds = new(true, true, true), Nothing = new();

	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private static Task<HttpResponseMessage> ShareAsync(HttpClient browser, SharedKinds all, object[]? groups = null, string[]? onlyReceive = null, bool isCleaning = false) =>
		browser.PostAsJsonAsync("/api/sharing", new { all, groups = groups ?? [], onlyReceive = onlyReceive ?? [], isCleaning });

	private static async Task OkAsync(Task<HttpResponseMessage> request)
	{
		var response = await request;
		Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
	}

	private static async Task RefusedAsync(HttpStatusCode status, string message, Task<HttpResponseMessage> request)
	{
		var response = await request;
		Assert.Equal(status, response.StatusCode);
		Assert.Contains(message, await MessageOf(response), StringComparison.Ordinal);
	}

	private static Task<HttpResponseMessage> Command(HttpClient browser, string server, string type, object args) => browser.PostAsJsonAsync($"{server}/commands/{type}", args);

	private static Task<JsonElement> GetAsync(HttpClient browser, string address) => browser.GetFromJsonAsync<JsonElement>(address);

	private static bool Has(FakeAddon addon, string player) => addon.Bans.ToArray().Any(b => b.SteamId == player);

	[Fact]
	public async Task A_ban_on_one_server_counts_on_the_others()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		var mod = await _panel.SteamBrowserAsync(Mod);
		await OkAsync(Command(mod, One, "ban", new { steamId = Player, minutes = 60, reason = "Before" }));
		await Task.Delay(300);
		Assert.False(Has(two, Player)); // Nothing is shared until someone says so.

		await OkAsync(ShareAsync(owner, AllKinds));
		await Eventually(() => Has(two, Player));
		var ban = two.Bans.Single();
		Assert.Equal(("Fake server", Mod, "Before", 1L), (ban.From, ban.By!.SteamId, ban.Reason, ban.Number));

		await OkAsync(Command(owner, Two, "gag", new { steamId = Player, minutes = 0, reason = "Loud" }));
		await OkAsync(Command(owner, Two, "mute", new { steamId = Player, minutes = 0, reason = "Loud" }));
		await Eventually(() => _panel.Addon.Gags.Count == 1 && _panel.Addon.Mutes.Count == 1);
		await OkAsync(Command(owner, Two, "unban", new { steamId = Player }));
		await Eventually(() => !Has(_panel.Addon, Player));

		// Then it is quiet.
		await Eventually(() => _panel.Services.GetRequiredService<SharedLists>().OpenFor("s001") == 0);
		await Task.Delay(300);
		var count = _panel.Addon.Received.Count + two.Received.Count;
		await Task.Delay(500);
		Assert.Equal(count, _panel.Addon.Received.Count + two.Received.Count);
	}

	/// <summary>Steam runs out of numbers that start with 7656119.</summary>
	[Fact]
	public async Task Accounts_with_higher_numbers_can_sign_in_and_be_banned()
	{
		const string Newer = "76561200000012345", Newest = "76561202255233023";
		var recovery = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(recovery, "Two");
		await OkAsync(recovery.PostAsJsonAsync("/api/panel/owners", new { steamId = Newest, name = "Nora" }));

		var owner = await _panel.SteamBrowserAsync(Newest);
		foreach (var server in new[] { One, Two }) await OkAsync(owner.PostAsync(server + "/claim", null)); // Owning the panel alone gives no rank in the game.
		await OkAsync(ShareAsync(owner, AllKinds));
		await OkAsync(Command(owner, One, "ban", new { steamId = Newer, minutes = 0, reason = "Spam" }));
		await Eventually(() => Has(_panel.Addon, Newer) && Has(two, Newer));
		await OkAsync(Command(owner, Two, "unban", new { steamId = Newer }));
		await Eventually(() => !Has(_panel.Addon, Newer) && !Has(two, Newer));
	}

	[Fact]
	public async Task Groups_keep_to_themselves()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		var (three, _) = await _panel.AddServerAsync(owner, "Three");
		await OkAsync(ShareAsync(owner, new SharedKinds(Gags: true), [new { name = "Pair", shares = AllKinds, servers = new[] { "s001", "s002" } }]));
		await OkAsync(Command(owner, One, "ban", new { steamId = Player, minutes = 0 }));
		await OkAsync(Command(owner, One, "gag", new { steamId = Stranger, minutes = 0 }));
		await Eventually(() => Has(two, Player) && two.Gags.Count == 1 && three.Gags.Count == 1);
		Assert.Empty(three.Bans);

		var lists = (await GetAsync(owner, "/api/shared")).GetProperty("lists").EnumerateArray().Select(l => $"{l.GetProperty("name")} {l.GetProperty("kind")}");
		Assert.Equal(["All servers gags", "Pair bans", "Pair mutes"], lists);
	}

	[Fact]
	public async Task The_groups_someone_sends_are_checked()
	{
		var owner = await _panel.SetUpAsync();
		object Group(string name, params string[] servers) => new { name, shares = AllKinds, servers };
		await RefusedAsync(HttpStatusCode.BadRequest, "one group", ShareAsync(owner, Nothing, [Group("A", "s001"), Group("B", "s001")]));
		await RefusedAsync(HttpStatusCode.BadRequest, "name", ShareAsync(owner, Nothing, [Group(" ")]));
		await RefusedAsync(HttpStatusCode.BadRequest, "more than one", ShareAsync(owner, Nothing, [Group("A"), Group("a")]));
		await RefusedAsync(HttpStatusCode.BadRequest, "more than one", ShareAsync(owner, Nothing, [Group("All servers")]));
		await OkAsync(ShareAsync(owner, Nothing, [Group("A", "s001", "s999")]));
		Assert.Equal("s001", Assert.Single((await GetAsync(owner, "/api/sharing")).GetProperty("groups")[0].GetProperty("servers").EnumerateArray()).GetString());

		var admin = await _panel.SteamBrowserAsync(Admin);
		foreach (var address in new[] { "/api/sharing", "/api/sharing/preview", "/api/sharing/ranks", "/api/sharing/ranks/copy" })
			Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(address, new { })).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/sharing")).StatusCode);
		Assert.Equal(HttpStatusCode.Unauthorized, (await _panel.Browser().GetAsync("/api/shared")).StatusCode);
		Assert.Equal(HttpStatusCode.Unauthorized, (await _panel.Browser().PostAsJsonAsync("/api/shared/all/bans/" + Player, new { })).StatusCode);
	}

	[Fact]
	public async Task The_preview_says_what_will_happen()
	{
		var owner = await _panel.SetUpAsync();
		for (var i = 0; i < 80; i++) _panel.Addon.Bans.Add(new Punishment((76561197961000000 + i).ToString(), "A" + i, "x", null, 5, 0));
		_panel.Addon.Rev++;
		await _panel.AddServerAsync(owner, "Two", a =>
		{
			for (var i = 60; i < 125; i++) a.Bans.Add(new Punishment((76561197961000000 + i).ToString(), "A" + i, "x", null, 9, i < 70 ? 4_000_000_000 : 0));
		});
		await Eventually(() => _panel.Game.Bans?.Entries.Count == 80);

		var effects = await (await owner.PostAsJsonAsync("/api/sharing/preview", new { all = new SharedKinds(Bans: true) })).Content.ReadFromJsonAsync<List<SharingEffect>>();
		var bans = effects!.Where(e => e.Kind == "bans").OrderBy(e => e.Server).ToList();
		Assert.Equal((45, 80), (bans[0].Gets, bans[0].Gives));
		Assert.Equal((60, 45, 10), (bans[1].Gets, bans[1].Gives, bans[1].Changes)); // Ten of its own were shorter.
		Assert.Equal(80, _panel.Addon.Bans.Count);
	}

	[Fact]
	public async Task A_thousand_bans_arrive_in_parts()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		for (var i = 0; i < 1000; i++) _panel.Addon.Bans.Add(new Punishment((76561197961000000 + i).ToString(), "A" + i, "Reason " + i, null, 5, 0));
		_panel.Addon.Rev++;
		await OkAsync(ShareAsync(owner, AllKinds));
		await Eventually(() => two.Bans.Count == 1000, 20);
		var messages = two.Received.Where(c => c.Type == "shared.punishments").ToList();
		Assert.Equal(10, messages.Count);
		Assert.All(messages, m => Assert.True(m.Args.Changes!.Count <= 100));
	}

	[Fact]
	public async Task Servers_that_are_off_get_it_later_and_an_old_addon_is_named()
	{
		var owner = await _panel.SetUpAsync();
		var (two, game) = await _panel.AddServerAsync(owner, "Two");
		var (old, oldGame) = await _panel.AddServerAsync(owner, "Old", a => a.Shares = false);
		old.Bans.Add(new Punishment(Stranger, "S", "Old", null, 5, 0));
		old.Rev++;
		await OkAsync(ShareAsync(owner, AllKinds));
		two.Silent = true;
		await Eventually(() => game.Status != ServerStatus.Online);
		await OkAsync(owner.PostAsJsonAsync("/api/shared/all/bans", new { steamId = Player, minutes = 0, reason = "From the panel", name = "Pat" }));
		await Eventually(() => Has(_panel.Addon, Player));
		var entry = Assert.Single((await GetAsync(owner, "/api/shared/all/bans")).EnumerateArray());
		Assert.Contains("Two", entry.GetProperty("missingOn").EnumerateArray().Select(n => n.GetString()));

		two.Silent = false;
		await Eventually(() => Has(two, Player));
		Assert.Equal("the panel", two.Bans.Single().From);

		// It neither gets nor gives anything.
		await Eventually(() => oldGame.CanShare == false);
		Assert.DoesNotContain(old.Received, c => c.Type.StartsWith("shared.", StringComparison.Ordinal));
		Assert.False(Has(two, Stranger));
		var server = (await GetAsync(owner, "/api/sharing")).GetProperty("servers").EnumerateArray().Last();
		Assert.False(server.GetProperty("canShare").GetBoolean());
	}

	[Fact]
	public async Task A_server_that_only_receives_cannot_change_shared_bans()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		await OkAsync(ShareAsync(owner, AllKinds, onlyReceive: ["s002"]));
		await OkAsync(Command(owner, Two, "ban", new { steamId = Stranger, minutes = 0 }));
		await OkAsync(Command(owner, One, "ban", new { steamId = Player, minutes = 0 }));
		await Eventually(() => Has(two, Player));
		Assert.False(Has(_panel.Addon, Stranger));
		await RefusedAsync(HttpStatusCode.Conflict, "may not change", Command(owner, Two, "unban", new { steamId = Player }));

		await OkAsync(ShareAsync(owner, AllKinds));
		await Eventually(() => Has(_panel.Addon, Stranger) && two.Bans.All(b => !b.Locked));
		await OkAsync(Command(owner, Two, "unban", new { steamId = Player }));
		await Eventually(() => !Has(_panel.Addon, Player));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task A_server_can_leave_with_or_without_the_bans_it_got(bool isCleaning)
	{
		var owner = await _panel.SetUpAsync();
		var (two, game) = await _panel.AddServerAsync(owner, "Two", a => a.Bans.Add(new Punishment(Stranger, "S", "Own", null, 5, 0)));
		await OkAsync(ShareAsync(owner, AllKinds, onlyReceive: ["s002"]));
		await OkAsync(Command(owner, One, "ban", new { steamId = Player, minutes = 0 }));
		await Eventually(() => game.Bans!.Entries.Any(b => b.Locked)); // The panel has to have read it for the preview.

		var effects = await (await owner.PostAsJsonAsync("/api/sharing/preview", new { isCleaning })).Content.ReadFromJsonAsync<List<SharingEffect>>();
		Assert.Equal(isCleaning ? 1 : 0, effects!.Single(e => e is { Server: "s002", Kind: "bans" }).Loses);
		await OkAsync(ShareAsync(owner, Nothing, isCleaning: isCleaning));
		await Eventually(() => two.Bans.All(b => !b.Locked) && Has(two, Player) != isCleaning);
		Assert.True(Has(two, Stranger));
		Assert.True(Has(_panel.Addon, Player));

		// What is lifted after that doesn't come back when they share again.
		await OkAsync(Command(owner, One, "unban", new { steamId = Player }));
		if (!isCleaning) await OkAsync(Command(owner, Two, "unban", new { steamId = Player }));
		await Eventually(() => !Has(two, Player) && _panel.Game.Bans!.Entries.Count == 0 && game.Bans!.Entries.All(b => b.SteamId != Player));
		await OkAsync(ShareAsync(owner, AllKinds));
		await Eventually(() => Has(_panel.Addon, Stranger));
		Assert.False(Has(_panel.Addon, Player) || Has(two, Player));
	}

	[Fact]
	public async Task A_server_that_is_removed_from_the_panel_is_let_go()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		await OkAsync(ShareAsync(owner, AllKinds, onlyReceive: ["s002"]));
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/staff", new { steamId = Stranger, name = "S", rank = "owner", where = "all" }));
		await OkAsync(Command(owner, One, "ban", new { steamId = Player, minutes = 0 }));
		await Eventually(() => two.Bans.Any(b => b.Locked) && two.Shared.Users.Count == 1);
		await OkAsync(owner.DeleteAsync(Two));
		await Eventually(() => two.Bans.Count == 1 && !two.Bans[0].Locked && two.Shared.Users.Count == 0);
	}

	[Fact]
	public async Task It_goes_on_after_the_panel_restarts()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		await OkAsync(ShareAsync(owner, AllKinds));
		await OkAsync(Command(owner, One, "ban", new { steamId = Player, minutes = 0 }));
		await Eventually(() => Has(two, Player) && _panel.Services.GetRequiredService<SharedLists>().OpenFor("s002") == 0);

		await _panel.Services.GetRequiredService<SharedLists>().StopAsync(CancellationToken.None);
		using var again = await _panel.RestartAsync();
		two.Lifted["bans"].Add(new Lifted(Player, two.Last + 1, new Actor("user", Admin, "Ada"))); // While the panel was off.
		two.Bans.Clear();
		two.Rev++;
		_ = again.Services;
		await Eventually(() => !Has(_panel.Addon, Player));
		Assert.False(Has(two, Player));
	}

	// All servers at once

	[Fact]
	public async Task Everyone_only_sees_the_servers_they_can_open()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		var mod = await _panel.SteamBrowserAsync(Mod);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		var all = (await GetAsync(owner, "/api/servers")).EnumerateArray().ToList();
		Assert.Equal(2, all.Count);
		Assert.All(all, s => Assert.Equal("online", s.GetProperty("status").GetString()));
		Assert.NotNull(all[0].GetProperty("map").GetString());

		Assert.Equal(1, (await GetAsync(mod, "/api/servers")).GetArrayLength());
		two.Users.Add(new RankedUser(Mod, "M", "moderator"));
		two.Rev++;
		await Eventually(() => GetAsync(mod, "/api/servers").Result.GetArrayLength() == 2);
		Assert.Equal("s001", (await GetAsync(mod, "/api/servers"))[0].GetProperty("id").GetString());
	}

	[Fact]
	public async Task A_players_page_shows_what_other_servers_know()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		await OkAsync(Command(owner, Two, "warn", new { steamId = Player, reason = "Rude" }));
		await OkAsync(Command(owner, Two, "note", new { steamId = Player, text = "Watch them" }));
		await OkAsync(Command(owner, Two, "ban", new { steamId = Player, minutes = 0, reason = "There" }));
		var address = $"{One}/players/{Player}/elsewhere";
		await Eventually(() => GetAsync(owner, address).Result is var found && found.GetArrayLength() == 1 && found[0].GetProperty("count").GetInt32() == 3);
		var there = (await GetAsync(owner, address))[0];
		Assert.Equal(("s002", 1, "There"), (there.GetProperty("id").GetString(), there.GetProperty("warnings").GetInt32(), there.GetProperty("ban").GetProperty("reason").GetString()));
		var here = Assert.Single((await GetAsync(owner, $"{Two}/players/{Player}/elsewhere")).EnumerateArray()); // They play there, and that's all.
		Assert.Equal((0, JsonValueKind.Null), (here.GetProperty("count").GetInt32(), here.GetProperty("ban").ValueKind));

		// Notes only for those who may read them there, and nothing at all from a server that they can't open.
		two.Ranks.RemoveAll(r => r.Id == "moderator");
		two.Ranks.Add(new Rank("moderator", "Moderator", 50, "player", ["panel.access"]));
		two.Users.Add(new RankedUser(Mod, "M", "moderator"));
		two.Rev++;
		var mod = await _panel.SteamBrowserAsync(Mod);
		await Eventually(() => GetAsync(mod, address).Result is var found && found.GetArrayLength() == 1 && found[0].GetProperty("count").GetInt32() == 2);
		two.Users.RemoveAll(u => u.SteamId == Mod);
		two.Rev++;
		await Eventually(() => GetAsync(mod, address).Result.GetArrayLength() == 0);

		// A shared ban is on the page already.
		await OkAsync(ShareAsync(owner, AllKinds));
		await Eventually(() => Has(_panel.Addon, Player) && _panel.Game.Bans!.Entries.Count == 1);
		Assert.Equal(JsonValueKind.Null, (await GetAsync(owner, address))[0].GetProperty("ban").ValueKind);
	}

	[Fact]
	public async Task The_page_hears_about_other_servers_and_what_they_share()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		var mod = await _panel.SteamBrowserAsync(Mod);
		Assert.Equal(HttpStatusCode.NotFound, (await mod.GetAsync(Two)).StatusCode);
		using var one = new StreamReader(await owner.GetStreamAsync(One + "/live"));
		using var none = new StreamReader(await owner.GetStreamAsync("/api/live"));
		using var theirs = new StreamReader(await mod.GetStreamAsync(One + "/live"));
		Assert.Equal(HttpStatusCode.Unauthorized, (await _panel.Browser().GetAsync("/api/live")).StatusCode);

		await OkAsync(Command(owner, Two, "ban", new { steamId = Player, minutes = 0 }));
		await HearAsync(one, "data: others");
		await HearAsync(none, "data: others");
		await OkAsync(ShareAsync(owner, AllKinds));
		await HearAsync(one, "data: shared");
		await HearAsync(none, "data: shared");
		Assert.DoesNotContain("data: others", await HearAsync(theirs, "data: shared"));
	}

	/// <summary>Reads until this line arrives. Returns everything up to there.</summary>
	private static async Task<List<string>> HearAsync(StreamReader stream, string line)
	{
		var heard = new List<string>();
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
		while (heard.LastOrDefault() != line) heard.Add((await stream.ReadLineAsync(timeout.Token))!);
		return heard;
	}

	// Shared ranks and staff

	private static object RankBody(string id, int immunity, string[] permissions, string where = "all", string? inherits = "player") =>
		new { rank = new Rank(id, char.ToUpperInvariant(id[0]) + id[1..], immunity, inherits, [.. permissions]), where };

	private static Task<HttpResponseMessage> GiveAsync(HttpClient browser, string steamId, string rank, string where = "all", long minutes = 0) =>
		browser.PostAsJsonAsync("/api/sharing/staff", new { steamId, name = "Someone", rank, where, minutes });

	[Fact]
	public async Task The_strongest_rank_counts_on_each_server()
	{
		var owner = await _panel.SetUpAsync();
		var (two, game) = await _panel.AddServerAsync(owner, "Two");
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/ranks", RankBody("helper", 20, ["panel.access", "boxkeeper.kick"])));
		await OkAsync(GiveAsync(owner, Admin, "helper"));
		await OkAsync(GiveAsync(owner, Stranger, "helper"));
		await Eventually(() => two.Shared.Users.Count == 2 && _panel.Addon.Shared.Ranks.Count == 1);
		Assert.Equal("admin", _panel.Game.RankOf(Admin)!.Id);
		Assert.Equal("helper", game.RankOf(Admin)!.Id);
		Assert.Contains("boxkeeper.kick", game.PermissionsOf(Stranger));

		var stranger = await _panel.SteamBrowserAsync(Stranger);
		Assert.Equal("signed-in", await StateOf(stranger));
		Assert.Equal(HttpStatusCode.OK, (await stranger.GetAsync(Two)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await Command(stranger, Two, "ban", new { steamId = Player, minutes = 5 })).StatusCode);

		// It counts at once, also while a server is off, and stops at once.
		two.Silent = true;
		await Eventually(() => game.Status != ServerStatus.Online);
		await OkAsync(owner.DeleteAsync("/api/sharing/staff/all/" + Stranger));
		Assert.Equal("player", game.RankOf(Stranger)!.Id);
		Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(Two)).StatusCode);
		two.Silent = false;
		await Eventually(() => two.Shared.Users.Count == 1);
	}

	[Fact]
	public async Task A_shared_rank_replaces_the_servers_own_for_as_long_as_it_is_shared()
	{
		var owner = await _panel.SetUpAsync();
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/ranks", RankBody("moderator", 40, ["panel.access"])));
		await Eventually(() => _panel.Addon.Shared.Ranks.Count == 1);
		Assert.DoesNotContain("boxkeeper.ban", _panel.Game.PermissionsOf(Mod));
		var ranks = (await GetAsync(owner, One + "/ranks")).GetProperty("ranks").EnumerateArray().Where(r => r.GetProperty("id").GetString() == "moderator");
		Assert.Equal(40, Assert.Single(ranks).GetProperty("immunity").GetInt32());

		await OkAsync(owner.DeleteAsync("/api/sharing/ranks/moderator"));
		await Eventually(() => _panel.Addon.Shared.Rev == 0);
		Assert.Contains("boxkeeper.ban", _panel.Game.PermissionsOf(Mod));
	}

	[Fact]
	public async Task Shared_ranks_are_checked()
	{
		var owner = await _panel.SetUpAsync();
		await OkAsync(ShareAsync(owner, Nothing, [new { name = "Pair", shares = AllKinds, servers = new[] { "s001" } }]));
		Task<HttpResponseMessage> Save(string id, int immunity, string where = "all", string? inherits = "player") => owner.PostAsJsonAsync("/api/sharing/ranks", RankBody(id, immunity, ["boxkeeper.kick"], where, inherits));
		foreach (var bad in new[] { "owner", "player", "A b", "" }) Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/sharing/ranks", new { rank = new Rank(bad, "x", 5, null, []) })).StatusCode);
		foreach (var strength in new[] { 0, 100 }) await RefusedAsync(HttpStatusCode.BadRequest, "strength", Save("x", strength));
		await RefusedAsync(HttpStatusCode.BadRequest, "no such group", Save("x", 5, "g9"));
		await RefusedAsync(HttpStatusCode.BadRequest, "only build on", Save("x", 5, inherits: "moderator"));
		await OkAsync(Save("local", 10, "g1"));
		await RefusedAsync(HttpStatusCode.BadRequest, "everywhere", Save("x", 20, inherits: "local"));
		await RefusedAsync(HttpStatusCode.BadRequest, "stronger", Save("x", 10, "g1", "local"));
		await OkAsync(Save("x", 20, "g1", "local"));
		await RefusedAsync(HttpStatusCode.BadRequest, "builds on this", Save("local", 25, "g1"));
		await RefusedAsync(HttpStatusCode.Conflict, "builds on this", owner.DeleteAsync("/api/sharing/ranks/local"));
		await RefusedAsync(HttpStatusCode.Forbidden, "count there", GiveAsync(owner, Stranger, "local"));
		await OkAsync(GiveAsync(owner, Stranger, "local", "g1"));
		await RefusedAsync(HttpStatusCode.Conflict, "still has", owner.DeleteAsync("/api/sharing/ranks/local"));
		await RefusedAsync(HttpStatusCode.BadRequest, "still has", ShareAsync(owner, Nothing));

		await OkAsync(owner.PostAsJsonAsync("/api/sharing/ranks/copy", new { server = "s001", where = "all" }));
		var ranks = (await GetAsync(owner, "/api/sharing")).GetProperty("ranks").EnumerateArray().Select(r => r.GetProperty("rank").GetProperty("id").GetString());
		Assert.Equal(["admin", "moderator", "x", "local"], ranks);
		Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/sharing/ranks/copy", new { server = "s001" })).StatusCode);
	}

	[Fact]
	public async Task Only_a_shared_rank_lets_someone_give_shared_ranks()
	{
		var owner = await _panel.SetUpAsync();
		await OkAsync(ShareAsync(owner, Nothing, [new { name = "Pair", shares = AllKinds, servers = new[] { "s001" } }]));
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/ranks", RankBody("helper", 20, ["panel.access"])));
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/ranks", RankBody("tech", 30, ["panel.console"])));
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/ranks", RankBody("lead", 60, ["boxkeeper.ranks"], inherits: "helper")));

		// Admins of one server may give ranks there, but that doesn't count here. The server could make anyone its owner.
		var gameOwner = await _panel.SteamBrowserAsync(Owner);
		Assert.Equal(HttpStatusCode.Forbidden, (await GiveAsync(gameOwner, Stranger, "helper")).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await gameOwner.GetAsync("/api/sharing/staff")).StatusCode);

		await OkAsync(GiveAsync(owner, Admin, "lead", "g1"));
		var lead = await _panel.SteamBrowserAsync(Admin);
		Assert.Equal(HttpStatusCode.Forbidden, (await GiveAsync(lead, Stranger, "helper")).StatusCode); // Theirs only counts in the group.
		await OkAsync(GiveAsync(lead, Stranger, "helper", "g1"));
		foreach (var rank in new[] { "tech", "lead", "owner", "nothing" }) Assert.Equal(HttpStatusCode.Forbidden, (await GiveAsync(lead, Stranger, rank, "g1")).StatusCode);
		await OkAsync(GiveAsync(owner, Mod, "owner", "g1"));
		await RefusedAsync(HttpStatusCode.Forbidden, "same as yours", lead.DeleteAsync("/api/sharing/staff/g1/" + Mod));
		await RefusedAsync(HttpStatusCode.Forbidden, "same as yours", lead.DeleteAsync("/api/sharing/staff/g1/" + Admin));
		await OkAsync(lead.DeleteAsync("/api/sharing/staff/g1/" + Stranger));

		var place = Assert.Single((await GetAsync(lead, "/api/sharing/staff")).GetProperty("places").EnumerateArray());
		Assert.Equal("Pair", place.GetProperty("name").GetString());
		Assert.Equal("helper", Assert.Single(place.GetProperty("ranks").EnumerateArray()).GetProperty("id").GetString());
	}

	[Fact]
	public async Task A_temporary_shared_rank_ends()
	{
		var owner = await _panel.SetUpAsync();
		var store = _panel.Services.GetRequiredService<SharingStore>();
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/ranks", RankBody("helper", 20, ["panel.access"])));
		await OkAsync(GiveAsync(owner, Stranger, "helper", minutes: 5));
		Assert.Equal("helper", _panel.Game.RankOf(Stranger)!.Id);
		store.Change(c => c with { Staff = [.. c.Staff.Select(s => s with { Until = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 1 })] });
		Assert.Equal("player", _panel.Game.RankOf(Stranger)!.Id);
		await Eventually(() => store.Config.Staff.Count == 0);
	}

	// The page for all servers

	[Fact]
	public async Task Staff_with_a_shared_rank_can_ban_on_all_servers_at_once()
	{
		const string Hook = "https://discord.com/api/webhooks/123456789012345678/abcdefghijklmnopqrstuvwxyz";
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		foreach (var server in _panel.Servers.All.ToList()) await _panel.Servers.ChangeAsync(server, c => c with { Webhooks = [new Webhook { Id = "w", Name = "Bans", Url = Hook, Groups = ["bans"] }] });
		await OkAsync(ShareAsync(owner, new SharedKinds(Bans: true)));
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/ranks", RankBody("helper", 20, ["panel.access", "boxkeeper.ban"])));
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/ranks", RankBody("lead", 60, ["boxkeeper.unban"], inherits: "helper")));
		await OkAsync(GiveAsync(owner, Stranger, "helper"));
		await OkAsync(GiveAsync(owner, Admin, "lead"));
		var (helper, lead, mod) = (await _panel.SteamBrowserAsync(Stranger), await _panel.SteamBrowserAsync(Admin), await _panel.SteamBrowserAsync(Mod));

		Assert.Equal(HttpStatusCode.NotFound, (await mod.GetAsync("/api/shared/all/bans")).StatusCode); // Only a moderator of one server.
		Assert.Equal(HttpStatusCode.NotFound, (await helper.GetAsync("/api/shared/all/gags")).StatusCode);
		await RefusedAsync(HttpStatusCode.Forbidden, "same as yours", helper.PostAsJsonAsync("/api/shared/all/bans", new { steamId = Admin, minutes = 5 }));
		await RefusedAsync(HttpStatusCode.BadRequest, "how long", helper.PostAsJsonAsync("/api/shared/all/bans", new { steamId = Player }));
		await OkAsync(helper.PostAsJsonAsync("/api/shared/all/bans", new { steamId = Player, name = "Pat", minutes = 0, reason = "Spam" }));
		await Eventually(() => Has(two, Player) && Has(_panel.Addon, Player));
		Assert.Equal(Stranger, two.Bans.Single().By!.SteamId);

		await RefusedAsync(HttpStatusCode.Forbidden, "shorter", helper.PostAsJsonAsync("/api/shared/all/bans/" + Player, new { minutes = 60 }));
		Assert.Equal(HttpStatusCode.Forbidden, (await helper.DeleteAsync("/api/shared/all/bans/" + Player)).StatusCode);
		await OkAsync(lead.PostAsJsonAsync("/api/shared/all/bans/" + Player, new { minutes = 60, reason = "Less" }));
		await Eventually(() => two.Bans.Single().Reason == "Less" && two.Bans.Single().Until > 0);
		Assert.Equal(Stranger, two.Bans.Single().By!.SteamId);
		await OkAsync(lead.DeleteAsync("/api/shared/all/bans/" + Player));
		await Eventually(() => !Has(two, Player) && !Has(_panel.Addon, Player));
		Assert.Equal(HttpStatusCode.Conflict, (await lead.DeleteAsync("/api/shared/all/bans/" + Player)).StatusCode);

		await Eventually(() => _panel.Internet.Requests.Count(r => r.Url == Hook) >= 3);
		await Task.Delay(300);
		Assert.Equal(3, _panel.Internet.Requests.Count(r => r.Url == Hook)); // Given, changed and lifted, each once.
	}

	[Fact]
	public async Task The_shortest_limit_of_the_servers_counts()
	{
		var owner = await _panel.SetUpAsync();
		_panel.Addon.Limits["ban.helper"] = 1440;
		_panel.Addon.Rev++;
		await _panel.AddServerAsync(owner, "Two", a => a.Limits["ban.helper"] = 60);
		await OkAsync(ShareAsync(owner, AllKinds));
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/ranks", RankBody("helper", 20, ["panel.access", "boxkeeper.ban"])));
		await OkAsync(GiveAsync(owner, Stranger, "helper"));
		var helper = await _panel.SteamBrowserAsync(Stranger);
		await RefusedAsync(HttpStatusCode.Forbidden, "1 hour", helper.PostAsJsonAsync("/api/shared/all/bans", new { steamId = Player, minutes = 61 }));
		await RefusedAsync(HttpStatusCode.Forbidden, "1 hour", helper.PostAsJsonAsync("/api/shared/all/bans", new { steamId = Player, minutes = 0 }));
		await OkAsync(helper.PostAsJsonAsync("/api/shared/all/bans", new { steamId = Player, minutes = 60 }));
	}

	[Fact]
	public async Task Staff_of_another_server_are_only_banned_there_by_someone_stronger()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two", a => a.Users.Add(new RankedUser(Stranger, "S", "admin")));
		await OkAsync(ShareAsync(owner, AllKinds));
		var mod = await _panel.SteamBrowserAsync(Mod);
		await OkAsync(Command(mod, One, "ban", new { steamId = Stranger, minutes = 0 }));
		await OkAsync(Command(mod, One, "ban", new { steamId = Player, minutes = 0 }));
		await Eventually(() => Has(two, Player));
		Assert.False(Has(two, Stranger));
		Assert.True(Has(_panel.Addon, Stranger));

		// The panel's owner is stronger than anyone.
		await OkAsync(owner.PostAsJsonAsync("/api/shared/all/bans", new { steamId = Stranger, minutes = 0 }));
		await Eventually(() => Has(two, Stranger));
	}

	[Fact]
	public async Task What_a_server_took_over_does_not_go_to_Discord()
	{
		Assert.Equal("bans", EventGroups.Of("shared.bans"));
		var owner = await _panel.SetUpAsync();
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { Webhooks = [new Webhook { Id = "w", Name = "Bans", Url = "https://discord.com/api/webhooks/123456789012345678/abcdefghijklmnopqrstuvwxyz", Groups = ["bans"] }] });
		var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		_panel.Addon.Emit(new AddonEvent(0, now, "shared.bans", null, Player, "Pat", null, null, null, null, null, "Pat is banned here too."));
		_panel.Addon.Emit(new AddonEvent(0, now, "ban.refused", null, Player, "Pat", null, null, null, null, null, "Pat tried to join."));
		await Eventually(() => !_panel.Internet.Requests.IsEmpty);
		await Task.Delay(200);
		Assert.Contains("tried to join", Assert.Single(_panel.Internet.Requests).Body, StringComparison.Ordinal);
		Assert.Contains((await GetAsync(owner, One + "/activity?group=bans")).EnumerateArray(), a => a.GetProperty("type").GetString() == "shared.bans");
	}
}
