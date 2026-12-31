using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>What happens while the panel can't reach its database.</summary>
public sealed class OutageTests : IDisposable
{
	private const string Away = "can't use its database", Two = "/api/servers/s002";

	private readonly PanelFixture _panel = new() { HasCable = true };
	public void Dispose() => _panel.Dispose();

	private Database Database => _panel.Services.GetRequiredService<Database>();

	private static async Task<JsonElement> GetAsync(HttpClient browser, string address) => await browser.GetFromJsonAsync<JsonElement>(address);

	private static async Task AwayAsync(Task<HttpResponseMessage> request)
	{
		var response = await request;
		Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
		Assert.Contains(Away, await MessageOf(response), StringComparison.Ordinal);
	}

	/// <summary>How often the panel's log says something.</summary>
	private int Said(string what) => _panel.Log.Split('\n').Count(l => l.Contains(what, StringComparison.Ordinal));

	[WithDatabaseServer]
	public async Task The_servers_and_the_panel_go_on()
	{
		var owner = await _panel.SetUpAsync();
		var mod = await _panel.SteamBrowserAsync(Mod);
		var about = (await GetAsync(owner, "/api/panel")).GetProperty("database");
		Assert.Matches(@"^(PostgreSQL|MySQL|MariaDB) \d+\.\d+", about.GetProperty("product").GetString());
		Assert.Equal("127.0.0.1", about.GetProperty("place").GetString());
		_panel.Cable.Cut();

		// Pages that need it say so, and quickly. The others work, and nobody is signed out.
		await AwayAsync(mod.GetAsync(One + "/activity"));
		var began = Environment.TickCount64;
		for (var i = 0; i < 20; i++) await AwayAsync(mod.GetAsync(One + "/activity"));
		Assert.InRange(Environment.TickCount64 - began, 0, 3000);
		Assert.Equal("signed-in", await StateOf(mod));
		Assert.Equal(1, (await GetAsync(mod, "/api/servers")).GetArrayLength());

		// What changes on the server shows, and staff can still do their work.
		_panel.Addon.Bans.Add(new Punishment(Admin, "Ada", "Cheating", null, 1, 0));
		_panel.Addon.Rev++;
		await Eventually(() => _panel.Game.Bans!.Entries.Count == 1);
		var names = Enumerable.Range(1, 250).Select(i => "Guest " + i).ToList();
		foreach (var name in names.Take(180)) _panel.Addon.Emit(Joined(name));
		var kick = await CommandAsync(mod, "kick", new { steamId = Player, reason = "Loud" });
		Assert.Equal(HttpStatusCode.OK, kick.StatusCode);
		foreach (var name in names.Skip(180)) _panel.Addon.Emit(Joined(name));
		await Task.Delay(500);
		Assert.Equal((ServerStatus.Online, null), (_panel.Game.Status, _panel.Game.Trouble));

		// Nothing got lost or came twice, and the log says what happened once.
		_panel.Cable.Mend();
		await Eventually(() => Try(() => _panel.Joins().Count >= names.Count));
		await Task.Delay(300);
		Assert.Equal(names, _panel.Joins().Where(n => n != "Pat"));
		Assert.Single(_panel.Addon.Received);
		Assert.Single(Database.Remembered<PunishmentFile>("s001", "bans")!.Entries);
		Assert.Equal((1, 1), (Said("can't use its database at the moment"), Said("can use its database again")));
		Assert.Equal(0, Said(" Error "));
	}

	/// <summary>Whether something is so, and not while the database is away.</summary>
	private static bool Try(Func<bool> condition)
	{
		try { return condition(); }
		catch (DatabaseException) { return false; }
	}

	[WithDatabaseServer]
	public async Task A_crashed_server_comes_back_and_the_log_says_so_later()
	{
		var owner = await _panel.SetUpAsync(addonRunning: false);
		(await owner.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.First.Control.Busy is null);
		_panel.Cable.Cut();
		var before = _panel.Game.Power!.StartedAt;
		(await owner.PostAsJsonAsync(One + "/console", new { command = "crash" })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Power!.IsRunning && _panel.Game.Power.StartedAt > _panel.Game.Power.StoppedAt);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.First.Control.Busy is null);
		(await owner.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();
		await Eventually(() => !_panel.Game.Power!.IsRunning && _panel.First.Control.Busy is null);

		_panel.Cable.Mend();
		string[] Lines() => [.. Database.FindActivity(new ActivityFilter("s001", ["panel.*"])).Select(a => a.Type).Reverse()];
		await Eventually(() => Try(() => Lines().Contains("panel.stop")));
		Assert.Equal(["panel.start", "panel.crash", "panel.stop"], Lines().Where(t => t is "panel.start" or "panel.crash" or "panel.stop"));
	}

	[WithDatabaseServer]
	public async Task What_waited_is_sent_once()
	{
		await using var host = await FakeHost.StartAsync(_panel.Folder);
		host.Started = () => _panel.Addon.Silent = false;
		host.Stopped = () => _panel.Addon.Silent = true;
		_panel.Addon.Start();
		var owner = _panel.Browser();
		(await owner.PostAsJsonAsync("/api/setup", _panel.SetupBody())).EnsureSuccessStatusCode();
		var access = new { kind = "pterodactyl", address = host.Address, secret = FakeHost.Key, serverId = FakeHost.Server, folder = "server" };
		(await owner.PostAsJsonAsync("/api/servers", new { name = "Rented", host = access })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game is { Status: ServerStatus.Online, Ranks: not null, About: not null });

		await host.GoAwayAsync();
		await Eventually(() => _panel.Game.Status == ServerStatus.Unreachable);
		Assert.Equal(HttpStatusCode.Accepted, (await CommandAsync(owner, "ban", new { steamId = Player, name = "Pat", minutes = 60, reason = "Prop spam" })).StatusCode);
		_panel.Cable.Cut();

		// Without a place to keep it, nothing is promised.
		await AwayAsync(CommandAsync(owner, "unban", new { steamId = Player, name = "Pat" }));
		Assert.Single(_panel.Game.Held);

		await host.ComeBackAsync();
		await Eventually(() => _panel.Addon.Received.Count == 1 && _panel.Game.Status == ServerStatus.Online);

		// The list still has it, but that is no reason to do it again, or to keep something new waiting.
		Assert.Equal(HttpStatusCode.OK, (await CommandAsync(owner, "unban", new { steamId = Player, name = "Pat" })).StatusCode);
		_panel.Cable.Mend();
		await Eventually(() => _panel.Game.Held.Count == 0);
		await Task.Delay(300);
		Assert.Equal(["ban", "unban"], _panel.Addon.Received.Select(c => c.Type));
	}

	[WithDatabaseServer]
	public async Task A_shared_ban_that_could_not_be_lifted_is_still_there()
	{
		var owner = await _panel.SetUpAsync();
		var (two, _) = await _panel.AddServerAsync(owner, "Two");
		(await owner.PostAsJsonAsync("/api/sharing", new { all = new SharedKinds(true, true, true), groups = Array.Empty<object>(), onlyReceive = Array.Empty<string>(), isCleaning = false })).EnsureSuccessStatusCode();
		(await CommandAsync(owner, "ban", new { steamId = Player, name = "Pat", minutes = 0 })).EnsureSuccessStatusCode();
		await Eventually(() => two.Bans.ToArray().Any(b => b.SteamId == Player) && _panel.Services.GetRequiredService<SharedLists>().OpenFor("s002") == 0);

		// Changing what is shared fails as a whole.
		_panel.Cable.Cut();
		await AwayAsync(owner.PostAsJsonAsync("/api/sharing", new { all = new SharedKinds(), groups = Array.Empty<object>(), onlyReceive = Array.Empty<string>(), isCleaning = true }));
		Assert.True(_panel.Services.GetRequiredService<SharingStore>().Config.All.Bans);

		// Someone lifts it on one server. The other one hears of that when the panel has written it down, and not before.
		(await owner.PostAsJsonAsync($"{Two}/commands/unban", new { steamId = Player, name = "Pat" })).EnsureSuccessStatusCode();
		await Task.Delay(700);
		Assert.Contains(_panel.Addon.Bans.ToArray(), b => b.SteamId == Player);
		_panel.Cable.Mend();
		await Eventually(() => _panel.Addon.Bans.ToArray().All(b => b.SteamId != Player));
		await Task.Delay(500);
		Assert.Empty(two.Bans.ToArray());
		Assert.Equal(0, Said(" Error "));
	}
}
