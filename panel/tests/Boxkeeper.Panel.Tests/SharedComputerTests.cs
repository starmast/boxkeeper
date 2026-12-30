using System.Net.Http.Json;
using System.Text.Json;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using FakeServer;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>How servers that share their bans learn which computers the banned players used.</summary>
public sealed class SharedComputerTests : IDisposable
{
	private const string Sam = "76561197960265731", Kim = "76561197960265732", Two = "/api/servers/s002";
	private const string Pc = "0123456789abcdef0123456789abcdef", Laptop = "abcdefabcdefabcdefabcdefabcdefab", Third = "33333333333333333333333333333333";

	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private static async Task ShareAsync(HttpClient owner, string[]? onlyReceive = null, bool? computers = null, object[]? groups = null) =>
		(await owner.PostAsJsonAsync("/api/sharing", new { all = new { bans = groups is null }, groups = groups ?? [], onlyReceive = onlyReceive ?? [], isCleaning = false, computers })).EnsureSuccessStatusCode();

	private static async Task Ban(HttpClient owner, string server, string steamId, string name = "P") =>
		(await owner.PostAsJsonAsync($"{server}/commands/ban", new { steamId, name, minutes = 0, reason = "Cheating" })).EnsureSuccessStatusCode();

	private static List<(string, string)> Known(FakeAddon addon) => [.. addon.Banned.ToArray().Select(b => (b.SteamId, b.Computer)).Order()];

	private static List<ComputerNetwork> Sent(FakeAddon addon) => [.. addon.Received.ToArray().Where(c => c.Type == "shared.computers").Select(c => c.Args.Network!)];

	[Fact]
	public async Task Other_servers_learn_which_computers_a_banned_player_used()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		await Task.Delay(300);
		Assert.Empty(Sent(two)); // Nothing is shared until someone says so.

		await ShareAsync(owner);
		await Eventually(() => two.Network is not null && _panel.Addon.Network is not null);
		Assert.Equal((_panel.Addon.Network!.Salt, _panel.Addon.Network.Secret), (two.Network!.Salt, two.Network.Secret));
		Assert.Matches("^[0-9a-f]{32}$", two.Network.Salt!);
		Assert.NotEqual(two.Network.Salt, two.Network.Secret);

		_panel.Addon.PlaysOn(Player, "Pat", Pc, saved: Laptop);
		_panel.Addon.PlaysOn(Kim, "Kim", Third);
		await Ban(owner, One, Player);
		await Eventually(() => Known(two).SequenceEqual([(Player, Pc), (Player, Laptop)]));

		// Only what is new after that.
		await Ban(owner, Two, Kim);
		await Eventually(() => Known(two).Count == 3 && Known(_panel.Addon).Count == 3);
		var last = Sent(two)[^1];
		Assert.True(last.Base != 0 && last.Add!.Single().SteamId == Kim && last.Remove!.Count == 0);

		(await owner.PostAsJsonAsync($"{One}/commands/unban", new { steamId = Player })).EnsureSuccessStatusCode();
		await Eventually(() => Known(two).SequenceEqual([(Kim, Third)]) && Known(_panel.Addon).SequenceEqual([(Kim, Third)]));

		// Then it is quiet, and nobody sees the secret.
		var count = Sent(two).Count + Sent(_panel.Addon).Count;
		await Task.Delay(500);
		Assert.Equal(count, Sent(two).Count + Sent(_panel.Addon).Count);
		var page = await owner.GetStringAsync("/api/sharing");
		Assert.True(page.Contains("\"computers\":true") && !page.Contains(two.Network.Secret!) && !page.Contains(two.Network.Salt!));
	}

	[Fact]
	public async Task Someone_banned_earlier_is_known_once_their_computer_is_seen_again()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		_panel.Addon.Join(Player, "Pat", computer: "aaaa", saved: "bbbb");
		_panel.Addon.Leave(Player, "Pat", "banned");
		await Ban(owner, One, Player);
		await ShareAsync(owner);
		await Eventually(() => two.Network is not null);
		Assert.Empty(two.Banned);

		_panel.Addon.Join(Sam, "Sam", computer: "cccc", saved: "bbbb");
		_panel.Addon.PlaysOn(Sam, "Sam", Pc);
		await Eventually(() => Known(two).SequenceEqual([(Player, Pc)]));
	}

	[Fact]
	public async Task A_server_that_only_receives_gets_no_secret_and_is_not_believed()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		await ShareAsync(owner, onlyReceive: ["s002"]);
		await Eventually(() => two.Network is not null && _panel.Addon.Network?.Secret is not null);
		Assert.Null(two.Network!.Secret);
		Assert.Equal(_panel.Addon.Network!.Salt, two.Network.Salt);

		two.PlaysOn(Player, "Pat", Laptop); // It could make this up.
		_panel.Addon.PlaysOn(Player, "Pat", Pc);
		await Ban(owner, One, Player);
		await Eventually(() => Known(two).Count == 1 && Known(_panel.Addon).Count == 1);
		await Task.Delay(300);
		Assert.Equal([(Player, Pc)], Known(_panel.Addon));

		// It could put the real ID into someone else's game, so it doesn't get that. The addon's self test has the same example.
		Assert.Equal([(Player, SharedComputers.PrintOf(Pc))], Known(two));
		Assert.Equal("1f8b9c92c1654f11b0dc4277191d6f2c", SharedComputers.PrintOf("0123456789abcdef0123456789abcdef"));

		// Once it is trusted, it gets the secret, and what it saw counts.
		await ShareAsync(owner);
		await Eventually(() => two.Network!.Secret is not null && Known(_panel.Addon).Count == 2 && Known(two).SequenceEqual(Known(_panel.Addon)));
	}

	[Fact]
	public async Task It_can_be_turned_off()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		_panel.Addon.PlaysOn(Player, "Pat", Pc);
		await Ban(owner, One, Player);
		await ShareAsync(owner);
		await Eventually(() => Known(two).Count == 1);

		await ShareAsync(owner, computers: false);
		await Eventually(() => two.Network is null && _panel.Addon.Network is null);
		Assert.Empty(two.Banned);
		await ShareAsync(owner); // Saving something else leaves it off.
		await Task.Delay(300);
		Assert.Null(two.Network);

		// One server that doesn't want any IDs doesn't get these either.
		two.Settings["computerids"] = "off";
		two.Rev++;
		await Eventually(() => _panel.Servers.Find("s002")!.Game.About?.Settings.Any(x => x is { Name: "computerids", Value: "off" }) == true);
		await ShareAsync(owner, computers: true);
		await Eventually(() => _panel.Addon.Network is not null);
		await Task.Delay(300);
		Assert.Null(two.Network);
	}

	[Fact]
	public async Task An_old_addon_is_left_alone_and_a_removed_server_forgets()
	{
		var owner = await _panel.SetUpAsync();
		var (old, _) = await _panel.AddServerAsync(owner, "Two", a => a.KnowsComputers = false);
		var (three, _) = await _panel.AddServerAsync(owner, "Three");
		await ShareAsync(owner);
		await Eventually(() => three.Network is not null);
		Assert.Empty(Sent(old));

		(await owner.DeleteAsync("/api/servers/s003")).EnsureSuccessStatusCode();
		Assert.Null(three.Network);
	}

	[Fact]
	public async Task Groups_keep_to_themselves()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		var (three, _) = await _panel.AddServerAsync(owner, "Three");
		await ShareAsync(owner, groups: [new { name = "A", shares = new { bans = true }, servers = new[] { "s001", "s002" } }, new { name = "B", shares = new { bans = true }, servers = new[] { "s003" } }]);
		_panel.Addon.PlaysOn(Player, "Pat", Pc);
		three.PlaysOn(Player, "Pat", Laptop);
		await Ban(owner, One, Player);
		await Eventually(() => Known(two).SequenceEqual([(Player, Pc)]) && three.Network is not null);
		await Task.Delay(300);
		Assert.Empty(three.Banned);
	}

	[Fact]
	public async Task Many_computers_arrive_in_parts()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		for (var i = 0; i < 700; i++)
		{
			var id = (76561197961000000 + i).ToString();
			_panel.Addon.Bans.Add(new Punishment(id, "A" + i, "Reason", null, 5 + i, 0));
			_panel.Addon.PlaysOn(id, "A" + i, i.ToString("x32"));
		}
		_panel.Addon.Rev++;
		await ShareAsync(owner);
		await Eventually(() => two.Banned.Count == 700, 30);
		Assert.All(Sent(two), n => Assert.True(n.Add!.Count + n.Remove!.Count <= 500));
	}

	[Fact]
	public async Task A_players_page_lists_accounts_on_other_servers_for_staff_there()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		await ShareAsync(owner);
		_panel.Addon.PlaysOn(Player, "Pat", Pc);
		two.PlaysOn(Sam, "Sam", Pc);
		two.PlaysOn(Kim, "Kim", Laptop);
		await Ban(owner, Two, Sam);

		static async Task<JsonElement> Others(HttpClient browser) => (await browser.GetFromJsonAsync<JsonElement>($"{One}/players/{Player}")).GetProperty("othersElsewhere");
		await Eventually(() => Others(owner).Result is { ValueKind: JsonValueKind.Array } others && others.GetArrayLength() == 1 && others[0].GetProperty("isBanned").GetBoolean());
		var found = (await Others(owner))[0];
		Assert.Equal((Sam, "Sam", "s002"), (found.GetProperty("steamId").GetString(), found.GetProperty("name").GetString(), found.GetProperty("server").GetString()));

		// Someone who is staff only here learns nothing about the other server.
		var mod = await _panel.SteamBrowserAsync(Mod);
		two.Users.RemoveAll(u => u.SteamId == Mod);
		two.Rev++;
		await Eventually(() => Others(mod).Result is { ValueKind: JsonValueKind.Array } others && others.GetArrayLength() == 0);
	}
}
