using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using FakeServer;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>Ranks that people get for playing long enough.</summary>
public sealed class PlaytimeTests : IDisposable
{
	private const string Sam = "76561197960265731", Kim = "76561197960265732", Two = "/api/servers/s002";
	private const long Hour = 3600;

	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private static Rank Regular(params string[] permissions) => new("regular", "Regular", 10, "player", [.. permissions]);

	private static void Played(FakeAddon addon, string steamId, string name, long hours)
	{
		var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		addon.Emit(Joined(name) with { SteamId = steamId, At = now - hours * Hour });
		addon.Emit(new AddonEvent(0, now, "player.leave", null, steamId, name, null, null, null, null, null, name + " left.") { Seconds = hours * Hour });
	}

	private static Task<HttpResponseMessage> SaveAsync(HttpClient browser, string rank, int hours, string? where = null, string? id = null, string server = One) =>
		browser.PostAsJsonAsync(server + "/playtime", new { id, rank, hours, where });

	private static async Task<JsonElement> ReadAsync(HttpClient browser, string address) => await browser.GetFromJsonAsync<JsonElement>(address);

	private static bool Has(FakeAddon addon, params string[] steamIds) => addon.Earned.Keys.Order().SequenceEqual(steamIds.Order());

	private static int Sent(FakeAddon addon) => addon.Received.ToArray().Count(c => c.Type == "rank.earned");

	private async Task<HttpClient> SetUpAsync()
	{
		_panel.Addon.Ranks.Add(Regular());
		return await _panel.SetUpAsync();
	}

	[Fact]
	public async Task Programs_see_the_rank_of_someone_who_isnt_there()
	{
		var owner = await SetUpAsync();
		Played(_panel.Addon, Sam, "Sam", 21);
		(await SaveAsync(owner, "regular", 20)).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon, Sam));

		var made = await owner.PostAsJsonAsync("/api/keys", new { name = "Bot", servers = new[] { "all" }, may = new[] { "records" }, strength = 0, longestBan = 0, days = 0 });
		var program = _panel.Browser();
		program.DefaultRequestHeaders.Authorization = new("Bearer", (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString());
		Assert.Equal("Regular", (await ReadAsync(program, $"/api/v1/servers/s001/players/{Sam}")).GetProperty("rank").GetProperty("name").GetString());
	}

	[Fact]
	public async Task People_get_a_rank_for_the_time_they_played()
	{
		var owner = await SetUpAsync();
		Played(_panel.Addon, Player, "Pat", 12);
		Played(_panel.Addon, Player, "Pat", 9);
		Played(_panel.Addon, Sam, "Sam", 19);
		await Eventually(() => _panel.Joins().Count == 4); // One was there from the start.
		await Task.Delay(300);
		Assert.Equal(0, Sent(_panel.Addon)); // Nobody made a rule yet.

		Assert.Equal(1, (await ReadAsync(owner, One + "/playtime/count?hours=20")).GetProperty("people").GetInt32());
		(await SaveAsync(owner, "regular", 20)).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon, Player));
		Assert.Equal("regular", _panel.Addon.Earned[Player]);

		// Someone who plays now gets it as soon as they have enough, not when they leave.
		_panel.Addon.Players.Add(new OnlinePlayer(Sam, "Sam", "player", 20, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - Hour - 5));
		await Eventually(() => Has(_panel.Addon, Player, Sam));

		var page = await ReadAsync(owner, One + "/playtime");
		var rule = page.GetProperty("rules")[0];
		Assert.Equal(("Regular", 20, 2), (rule.GetProperty("rankName").GetString(), rule.GetProperty("hours").GetInt32(), rule.GetProperty("people").GetInt32()));
		Assert.Equal("regular", (await ReadAsync(owner, $"{One}/players/{Player}")).GetProperty("rank").GetString());

		var count = Sent(_panel.Addon);
		await Task.Delay(500);
		Assert.Equal(count, Sent(_panel.Addon));

		// With more hours, or without the rule, they lose it again.
		(await SaveAsync(owner, "regular", 21, id: rule.GetProperty("id").GetString())).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon, Player));
		var id = (await ReadAsync(owner, One + "/playtime")).GetProperty("rules").EnumerateArray().Single().GetProperty("id").GetString();
		(await owner.DeleteAsync($"{One}/playtime/{id}")).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon) && _panel.Game.Snapshot!.EarnedRev == 0);
		Assert.Equal(3, (await ReadAsync(owner, One + "/activity?group=changes")).EnumerateArray().Count(a => a.GetProperty("type").GetString() == "panel.playtime"));
	}

	[Fact]
	public async Task The_strongest_rank_they_played_long_enough_for_counts()
	{
		_panel.Addon.Ranks.Add(new Rank("veteran", "Veteran", 20, "regular", ["slots.use"]));
		var owner = await SetUpAsync();
		Played(_panel.Addon, Player, "Pat", 100);
		Played(_panel.Addon, Sam, "Sam", 30);
		Played(_panel.Addon, Mod, "Mo", 100);
		(await SaveAsync(owner, "veteran", 100)).EnsureSuccessStatusCode();
		(await SaveAsync(owner, "regular", 20)).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon, Player, Sam, Mod));
		Assert.Equal(("veteran", "regular"), (_panel.Addon.Earned[Player], _panel.Addon.Earned[Sam]));
		Assert.Equal("moderator", (await ReadAsync(owner, $"{One}/players/{Mod}")).GetProperty("rank").GetString());
	}

	[Fact]
	public async Task Hours_on_several_servers_are_added_up()
	{
		var owner = await SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two", a => a.Ranks.Add(Regular()));
		Played(_panel.Addon, Player, "Pat", 12);
		Played(two, Player, "Pat", 9);
		Played(_panel.Addon, Sam, "Sam", 25);
		await Eventually(() => _panel.Joins().Count == 3);

		// A rank that only one server has can't count on both.
		Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(owner, "regular", 20, "all")).StatusCode);
		(await owner.PostAsJsonAsync("/api/sharing/ranks", new { rank = new { id = "friend", name = "Friend", immunity = 12, inherits = "player", permissions = Array.Empty<string>() }, where = "all" })).EnsureSuccessStatusCode();
		await Eventually(() => two.Shared.Ranks.Count > 0 && _panel.Addon.Shared.Ranks.Count > 0);
		(await SaveAsync(owner, "friend", 20, "all")).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon, Player, Sam) && Has(two, Player)); // Sam was never on the other one.

		Assert.Equal("friend", (await ReadAsync(owner, Two + "/playtime")).GetProperty("rules")[0].GetProperty("rank").GetString());
		(await owner.DeleteAsync("/api/servers/s002")).EnsureSuccessStatusCode();
		Assert.True(Has(two));
		await Eventually(() => Has(_panel.Addon, Sam));
	}

	[Fact]
	public async Task Nobody_becomes_staff_by_playing()
	{
		var owner = await SetUpAsync();
		Played(_panel.Addon, Player, "Pat", 50);
		foreach (var rank in new[] { "moderator", "owner", "player", "nothing" }) Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(owner, rank, 20)).StatusCode);

		_panel.Addon.Ranks.Add(new Rank("strong", "Strong", 60, "player", []));
		_panel.Addon.Rev++;
		await Eventually(() => _panel.Game.FindRank("strong") is not null);
		Assert.Contains("weaker than Moderator", await MessageOf(await SaveAsync(owner, "strong", 20)), StringComparison.Ordinal);

		(await SaveAsync(owner, "regular", 20)).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon, Player));

		// The rank gets a permission for staff after that.
		(await CommandAsync(owner, "rank.save", new { newRank = Regular("boxkeeper.kick") })).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon));
		Assert.Contains("meant for staff", (await ReadAsync(owner, One + "/playtime")).GetProperty("rules")[0].GetProperty("problem").GetString(), StringComparison.Ordinal);
		(await CommandAsync(owner, "rank.save", new { newRank = Regular("boxkeeper.noclip", "slots.use") })).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon, Player));
	}

	[Fact]
	public async Task Staff_can_decide_that_someone_gets_none()
	{
		var owner = await SetUpAsync();
		var admin = await _panel.SteamBrowserAsync(Admin);
		var moderator = await _panel.SteamBrowserAsync(Mod);
		Played(_panel.Addon, Player, "Pat", 50);
		Played(_panel.Addon, Mod, "Mo", 50);
		(await SaveAsync(owner, "regular", 20)).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon, Player, Mod));

		static Task<HttpResponseMessage> Exclude(HttpClient browser, string steamId, bool isExcluded = true, bool everywhere = false) =>
			browser.PostAsJsonAsync($"{One}/players/{steamId}/playtime", new { isExcluded, everywhere });
		Assert.Equal(HttpStatusCode.Forbidden, (await Exclude(moderator, Player)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await Exclude(admin, Owner)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await Exclude(admin, Player, everywhere: true)).StatusCode);
		Assert.Equal(HttpStatusCode.BadRequest, (await Exclude(admin, "123")).StatusCode);
		(await Exclude(admin, Player)).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon, Mod));

		var excluded = (await ReadAsync(admin, One + "/playtime")).GetProperty("excluded").EnumerateArray().Single();
		Assert.Equal((Player, "Pat", true), (excluded.GetProperty("steamId").GetString(), excluded.GetProperty("name").GetString(), excluded.GetProperty("canChange").GetBoolean()));
		Assert.True((await ReadAsync(admin, $"{One}/players/{Player}")).GetProperty("isExcluded").GetBoolean());

		(await Exclude(admin, Player, isExcluded: false)).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon, Player, Mod));
		(await Exclude(owner, Player, everywhere: true)).EnsureSuccessStatusCode();
		await Eventually(() => Has(_panel.Addon, Mod));
	}

	[Fact]
	public async Task Only_those_who_may_change_ranks_can_make_rules()
	{
		var owner = await SetUpAsync();
		await _panel.AddServerAsync(owner, "Two", a => a.Ranks.Add(Regular()));
		var admin = await _panel.SteamBrowserAsync(Admin);
		Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(admin, "regular", 20)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(One + "/playtime/count?hours=1")).StatusCode);
		Assert.Empty((await ReadAsync(admin, One + "/playtime")).GetProperty("places").EnumerateArray());

		var rank = _panel.Addon.Ranks.FindIndex(r => r.Id == "admin");
		_panel.Addon.Ranks[rank] = _panel.Addon.Ranks[rank] with { Permissions = [.. _panel.Addon.Ranks[rank].Permissions, "boxkeeper.ranks.edit"] };
		_panel.Addon.Rev++;
		await Eventually(() => _panel.Game.PermissionsOf(Admin).Contains("boxkeeper.ranks.edit"));
		Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(admin, "regular", 20, "all")).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(admin, "regular", 20, "s002")).StatusCode);
		Assert.NotEqual(HttpStatusCode.OK, (await admin.GetAsync(One + "/playtime/count?hours=1&where=s002")).StatusCode);
		Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(admin, "regular", 0)).StatusCode);
		(await SaveAsync(admin, "regular", 20)).EnsureSuccessStatusCode();
		Assert.Equal(HttpStatusCode.Conflict, (await SaveAsync(admin, "regular", 30)).StatusCode);
	}

	[Fact]
	public async Task An_older_addon_is_left_alone()
	{
		_panel.Addon.KnowsEarned = false;
		var owner = await SetUpAsync();
		Played(_panel.Addon, Player, "Pat", 50);
		(await SaveAsync(owner, "regular", 20)).EnsureSuccessStatusCode();
		await Task.Delay(400);
		Assert.Equal(0, Sent(_panel.Addon));
		Assert.False((await ReadAsync(owner, One + "/playtime")).GetProperty("isKnown").GetBoolean());
	}

	[Fact]
	public void Long_lists_come_in_parts()
	{
		var editions = new ListEditions<string>(s => s);
		static CommandArgs Message(ListStep<string> step) => new(Text: string.Join(' ', step.Add) + "|" + string.Join(' ', step.Remove)) { Earned = new ListStep<EarnedRank>(step.Rev, step.Base, step.IsLast, [], []) };
		var list = Enumerable.Range(0, 1200).Select(i => "n" + i).ToList();
		var all = editions.MessagesFor("a", 7, 100, list, Message);
		Assert.Equal([false, false, true], all.Select(m => m.Earned!.IsLast));
		Assert.Equal((0, 100), (all[0].Earned!.Base, all[2].Earned!.Rev));
		Assert.Equal((all[0].Earned!.Rev, all[1].Earned!.Rev), (all[1].Earned!.Base, all[2].Earned!.Base));

		Assert.Equal("x|n0", Assert.Single(editions.MessagesFor("a", 100, 101, [.. list.Skip(1), "x"], Message)).Text);
		Assert.Equal("x y|n0", Assert.Single(editions.MessagesFor("a", 100, 102, [.. list.Skip(1), "x", "y"], Message)).Text); // The one before got lost.
		Assert.Equal(3, editions.MessagesFor("a", 5, 103, list, Message).Count);
	}
}
