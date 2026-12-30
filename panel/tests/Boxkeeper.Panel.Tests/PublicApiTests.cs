using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Boxkeeper.Panel.Protocol;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>The API for the owner's own programs, and the keys for it.</summary>
public sealed class PublicApiTests : IDisposable
{
	private const string V1 = "/api/v1/servers/s001", Sam = "76561197960265731";
	private static readonly string[] Everything = ["players", "records", "events", "log", "boxkeeper.kick", "boxkeeper.ban", "boxkeeper.unban", "boxkeeper.warn", "boxkeeper.gag", "boxkeeper.mute", "boxkeeper.announce"];

	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private static object Request(string name, string[] may, string[]? servers = null, int strength = 50, long longestBan = 0, int? days = 0) => new { name, servers = servers ?? ["all"], may, strength, longestBan, days };

	/// <summary>A program that only has this key: no cookies and none of the panel's own headers.</summary>
	private HttpClient Program(string? secret)
	{
		var client = _panel.CreateClient();
		if (secret is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
		return client;
	}

	private static async Task<string> MakeAsync(HttpClient owner, object request)
	{
		var response = await owner.PostAsJsonAsync("/api/keys", request);
		Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString()!;
	}

	private static async Task<JsonElement> ReadAsync(HttpClient program, string address) => await program.GetFromJsonAsync<JsonElement>(address);

	private static async Task<(HttpStatusCode Status, string? Error)> TryAsync(HttpClient program, string method, string address, object? body = null)
	{
		using var request = new HttpRequestMessage(new HttpMethod(method), address);
		if (method != "GET") request.Content = JsonContent.Create(body ?? new { });
		using var response = await program.SendAsync(request);
		var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
		return (response.StatusCode, answer.TryGetProperty("error", out var error) ? error.GetString() : null);
	}

	private static async Task<JsonElement> KeyAsync(HttpClient owner) => (await ReadAsync(owner, "/api/keys")).GetProperty("keys").EnumerateArray().First();

	[Fact]
	public async Task A_program_reads_with_its_key()
	{
		var owner = await _panel.SetUpAsync();
		_panel.Addon.Players.Add(new OnlinePlayer(Mod, "Moe", "moderator", 20, 1) { Flags = ["unseen"] });
		_panel.Addon.Players.Add(new OnlinePlayer(Sam, "Sam", "player", 20, 1700000000) { Flags = ["gagged", "possible ban evader"] });
		_panel.Addon.History.Add(new HistoryRecord(1, "warn", Player, "Pat", "Prop spam", new Actor("user", Mod, "Moe"), 100, 0));
		_panel.Addon.History.Add(new HistoryRecord(2, "note", Player, "Pat", "A secret about Pat", new Actor("user", Mod, "Moe"), 100, 0));
		_panel.Addon.Bans.Add(new Punishment(Player, "Pat", "Cheating", new Actor("user", Mod, "Moe"), 100, 0, 7));
		_panel.Addon.Rev++;
		await Eventually(() => _panel.Game.Bans?.Entries.Count == 1 && _panel.Game.History?.Entries.Count == 2 && _panel.Game.Snapshot!.Players.Count == 3);

		var program = Program(await MakeAsync(owner, Request("Bot", ["players", "records"])));
		var server = (await ReadAsync(program, "/api/v1/servers")).GetProperty("servers").EnumerateArray().Single();
		Assert.Equal(("s001", true, 2), (server.GetProperty("id").GetString(), server.GetProperty("isOnline").GetBoolean(), server.GetProperty("players").GetInt32()));
		Assert.Equal("s001", (await ReadAsync(program, V1)).GetProperty("id").GetString());

		// Staff who have vanished stay unseen, and so does what staff suspect.
		var players = await program.GetStringAsync(V1 + "/players");
		Assert.True(players.Contains("Sam") && !players.Contains("Moe") && !players.Contains("evader"));

		var record = await program.GetStringAsync($"{V1}/players/{Player}");
		Assert.True(record.Contains("Prop spam") && record.Contains("Cheating") && !record.Contains("secret"));
		_panel.Addon.History.Add(new HistoryRecord(3, "warn", Sam, "Sammy", "Shouting", null, 100, 0));
		_panel.Addon.Players.RemoveAll(p => p.SteamId == Sam);
		_panel.Addon.Rev++;
		await Eventually(() => _panel.Game.History?.Entries.Count == 3 && _panel.Game.Snapshot!.Players.Count == 2);
		Assert.Equal("Sammy", (await ReadAsync(program, $"{V1}/players/{Sam}")).GetProperty("name").GetString()); // Only known from what staff did.
		var ban = (await ReadAsync(program, V1 + "/bans")).GetProperty("entries").EnumerateArray().Single();
		Assert.Equal(("staff", JsonValueKind.Null, 7), (ban.GetProperty("by").GetProperty("kind").GetString(), ban.GetProperty("until").ValueKind, ban.GetProperty("number").GetInt32()));
		Assert.Equal((HttpStatusCode.BadRequest, "bad-request"), await TryAsync(program, "GET", V1 + "/players/123"));
		Assert.Equal((HttpStatusCode.NotFound, "not-found"), await TryAsync(program, "GET", V1 + "/settings"));
		Assert.Equal((HttpStatusCode.NotFound, "not-found"), await TryAsync(program, "POST", V1 + "/console", new { text = "quit" }));
	}

	[Fact]
	public async Task Nothing_works_without_a_key()
	{
		var owner = await _panel.SetUpAsync();
		var secret = await MakeAsync(owner, Request("Bot", Everything));
		Assert.Matches("^bk_[A-Za-z0-9]{40}$", secret);
		Assert.DoesNotContain(secret, _panel.Saved(), StringComparison.Ordinal);
		Assert.DoesNotContain(secret, await owner.GetStringAsync("/api/keys"), StringComparison.Ordinal);
		Assert.DoesNotContain("hash", await owner.GetStringAsync("/api/keys"), StringComparison.OrdinalIgnoreCase);

		// Not even for someone who is signed in to the panel.
		Assert.Equal((HttpStatusCode.Unauthorized, "wrong-key"), await TryAsync(owner, "GET", "/api/v1/servers"));
		Assert.Equal((HttpStatusCode.Unauthorized, "wrong-key"), await TryAsync(owner, "POST", V1 + "/ban", new { steamId = Player, minutes = 5 }));

		// And the key opens nothing of the panel itself.
		var program = Program(secret);
		program.DefaultRequestHeaders.Add("X-Boxkeeper", "1");
		foreach (var address in new[] { "/api/servers", One, One + "/bans", One + "/console", "/api/keys", "/api/panel", "/api/sharing" })
			Assert.Equal(HttpStatusCode.Unauthorized, (await program.GetAsync(address)).StatusCode);
		Assert.Equal(HttpStatusCode.Unauthorized, (await program.PostAsJsonAsync(One + "/commands/ban", new { steamId = Player, minutes = 5 })).StatusCode);

		// Every address asks for it, until someone has guessed too often. Whoever has the key doesn't notice.
		var all = _panel.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1", StringComparison.Ordinal)).ToList();
		Assert.True(all.Count > 15);
		var stranger = Program(secret[..^1] + "!");
		var answers = new List<HttpStatusCode>();
		foreach (var address in all.Select(e => e.RoutePattern.RawText!.Replace("{server}", "s001").Replace("{steamId}", Player).Replace("{**rest}", "x")))
			foreach (var method in new[] { "GET", "POST" })
				if (await StatusOf(stranger, method, address) is var status && status != HttpStatusCode.MethodNotAllowed) answers.Add(status);
		Assert.All(answers, a => Assert.True(a is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests, a.ToString()));
		Assert.True(answers.Count(a => a == HttpStatusCode.Unauthorized) is > 0 and <= 10 && answers[^1] == HttpStatusCode.TooManyRequests);
		(await program.GetAsync("/api/v1/servers")).EnsureSuccessStatusCode();
		Assert.Empty(_panel.Addon.Received);
	}

	private static async Task<HttpStatusCode> StatusOf(HttpClient program, string method, string address)
	{
		using var request = new HttpRequestMessage(new HttpMethod(method), address);
		using var response = await program.SendAsync(request);
		return response.StatusCode;
	}

	[Fact]
	public async Task It_does_only_what_its_key_says()
	{
		var owner = await _panel.SetUpAsync();
		var program = Program(await MakeAsync(owner, Request("Shop", ["boxkeeper.ban", "boxkeeper.announce"], longestBan: 60)));
		(await program.PostAsJsonAsync(V1 + "/ban", new { steamId = Sam, name = "Sam", minutes = 30, reason = "Refund" })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Bans!.Entries.Count == 1);
		var ban = _panel.Game.Bans!.Entries[0];
		Assert.Equal(("key", "Shop", null, "Refund"), (ban.By!.Kind, ban.By.Name, ban.By.SteamId, ban.Reason));
		var sent = _panel.Addon.Received.Single();
		Assert.True(sent.Key is { Strength: 50, LongestBan: 60 } && sent.Key.May.SequenceEqual(["boxkeeper.ban", "boxkeeper.announce"]) && sent.Expires - sent.Issued <= 60);

		foreach (var (address, body) in new (string, object)[] { ("/unban", new { steamId = Sam }), ("/kick", new { steamId = Player }), ("/players", new { }), ("/events", new { }), ("/bans", new { }) })
			Assert.Equal((HttpStatusCode.Forbidden, "not-allowed"), await TryAsync(program, body.ToString() == "{ }" ? "GET" : "POST", V1 + address, body));
		Assert.Equal((HttpStatusCode.Conflict, "refused"), await TryAsync(program, "POST", V1 + "/ban", new { steamId = Sam, minutes = 61 }));
		Assert.Equal((HttpStatusCode.Conflict, "refused"), await TryAsync(program, "POST", V1 + "/ban", new { steamId = Mod, minutes = 5 }));
		foreach (var body in new object[] { new { steamId = Sam }, new { minutes = 5 }, new { steamId = "1", minutes = 5 }, new { steamId = Sam, minutes = -1 }, new { steamId = Sam, minutes = "x" } })
			Assert.Equal((HttpStatusCode.BadRequest, "bad-request"), await TryAsync(program, "POST", V1 + "/ban", body));
		using var broken = new StringContent("{", Encoding.UTF8, "application/json");
		Assert.Equal(HttpStatusCode.BadRequest, (await program.PostAsync(V1 + "/ban", broken)).StatusCode);

		(await program.PostAsJsonAsync(V1 + "/announce", new { text = "Hello", quiet = true, steamId = Sam })).EnsureSuccessStatusCode();
		(await program.PostAsJsonAsync(V1 + "/message", new { steamId = Player, text = "Thanks!" })).EnsureSuccessStatusCode();
		var last = _panel.Addon.Received.ToArray()[^2..];
		Assert.Equal([("announce", null, "Hello", null), ("tell", Player, "Thanks!", null)], last.Select(c => (c.Type, c.Args.SteamId, c.Args.Text, c.Args.Quiet)));
	}

	[Fact]
	public async Task Events_come_after_the_last_one_it_saw()
	{
		var owner = await _panel.SetUpAsync();
		void Say(string type, string text) => _panel.Addon.Emit(new AddonEvent(0, 0, type, null, Sam, "Sam", null, null, null, null, null, text));
		var program = Program(await MakeAsync(owner, Request("Bridge", ["events"])));
		var chat = Program(await MakeAsync(owner, Request("Chat", ["log"])));
		await Eventually(() => _panel.Joins().Count == 1);
		var next = (await ReadAsync(program, V1 + "/events")).GetProperty("next").GetInt64();

		// Whose game someone plays with is only for staff.
		_panel.Addon.Emit(new AddonEvent(0, 0, "player.join", null, Sam, "Sam", null, null, null, null, null, "Sam joined, with the game borrowed from Pat.") { Owner = Player });
		foreach (var type in new[] { "note", "evader.found", "player.account", "staff.chat", "report.open", "record.remove", "settings.set", "log.pm" }) Say(type, "secret");
		Say("log.chat", "Sam: hello");
		Say("log.kill", "Sam killed Pat");
		Say("shared.bans", "Sam is banned here too.");
		Say("player.leave", "Sam left.");
		await Eventually(() => _panel.Services.GetRequiredService<Storage.Database>().EventsAfter("s001", ["player.leave"], null, 5).Count == 1);

		static IEnumerable<string?> Texts(JsonElement answer) => answer.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("text").GetString());
		var events = await ReadAsync(program, $"{V1}/events?after={next}");
		Assert.Equal(["Sam joined.", "Sam is banned here too.", "Sam left."], Texts(events));
		Assert.Equal(["Sam: hello", "Sam killed Pat"], Texts(await ReadAsync(chat, $"{V1}/events?after={next}")));
		Assert.False(events.GetProperty("hasMore").GetBoolean());

		var one = await ReadAsync(program, $"{V1}/events?after={next}&count=1");
		Assert.True(Texts(one).Single() == "Sam joined." && one.GetProperty("hasMore").GetBoolean());
		Assert.Equal(["Sam is banned here too.", "Sam left."], Texts(await ReadAsync(program, $"{V1}/events?after={one.GetProperty("next").GetInt64()}")));
		Assert.Equal(["Sam left."], Texts(await ReadAsync(program, $"{V1}/events?count=1")));
		var end = events.GetProperty("next").GetInt64();
		Assert.Equal(end, (await ReadAsync(program, $"{V1}/events?after={end}")).GetProperty("next").GetInt64());
		foreach (var wrong in new[] { "after=x", "after=-1", "count=0", "count=501", "count=x" }) Assert.Equal((HttpStatusCode.BadRequest, "bad-request"), await TryAsync(program, "GET", $"{V1}/events?{wrong}"));
	}

	[Fact]
	public async Task A_key_only_works_on_its_servers_and_until_it_ends()
	{
		var owner = await _panel.SetUpAsync();
		await _panel.AddServerAsync(owner, "Two");
		var program = Program(await MakeAsync(owner, Request("Bot", Everything, servers: ["s002"], days: 30)));
		Assert.Equal("s002", (await ReadAsync(program, "/api/v1/servers")).GetProperty("servers").EnumerateArray().Single().GetProperty("id").GetString());
		foreach (var server in new[] { "s001", "s009" }) Assert.Equal((HttpStatusCode.NotFound, "no-server"), await TryAsync(program, "POST", $"/api/v1/servers/{server}/ban", new { steamId = Sam, minutes = 5 }));

		var key = await KeyAsync(owner);
		Assert.NotEqual(JsonValueKind.Null, key.GetProperty("lastUse").ValueKind);
		var id = key.GetProperty("id").GetString();
		(await owner.PostAsJsonAsync("/api/keys/" + id, Request("Bot", ["players"], servers: ["s001"], days: null))).EnsureSuccessStatusCode();
		Assert.Equal(key.GetProperty("until").GetInt64(), (await KeyAsync(owner)).GetProperty("until").GetInt64());
		Assert.Equal((HttpStatusCode.NotFound, "no-server"), await TryAsync(program, "GET", "/api/v1/servers/s002"));
		Assert.Equal((HttpStatusCode.Forbidden, "not-allowed"), await TryAsync(program, "GET", V1 + "/bans"));

		_panel.Clock.MoveTo(DateTimeOffset.UtcNow.AddDays(31));
		Assert.Equal((HttpStatusCode.Unauthorized, "wrong-key"), await TryAsync(program, "GET", V1));
		_panel.Clock.MoveTo(DateTimeOffset.UtcNow); // The owner would have to sign in again otherwise.
		(await owner.PostAsJsonAsync("/api/keys/" + id, Request("Bot", ["players"]))).EnsureSuccessStatusCode();
		_panel.Clock.MoveTo(DateTimeOffset.UtcNow.AddDays(31));
		(await program.GetAsync(V1)).EnsureSuccessStatusCode();
		_panel.Clock.MoveTo(DateTimeOffset.UtcNow);
		(await owner.DeleteAsync("/api/keys/" + id)).EnsureSuccessStatusCode();
		Assert.Equal((HttpStatusCode.Unauthorized, "wrong-key"), await TryAsync(program, "GET", V1));
		Assert.Equal(4, (await ReadAsync(owner, "/api/panel/activity")).EnumerateArray().Count(a => a.GetProperty("type").GetString() == "panel.keys"));
	}

	[Fact]
	public async Task Only_owners_of_the_panel_make_keys()
	{
		var owner = await _panel.SetUpAsync();
		var gameOwner = await _panel.SteamBrowserAsync(Owner);
		Assert.Equal(HttpStatusCode.Forbidden, (await gameOwner.GetAsync("/api/keys")).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await gameOwner.PostAsJsonAsync("/api/keys", Request("Bot", ["players"]))).StatusCode);
		foreach (var wrong in new[] { Request(" ", ["players"]), Request("Bot", ["*"]), Request("Bot", ["panel.console"]), Request("Bot", ["boxkeeper.ranks"]), Request("Bot", [], servers: []), Request("Bot", [], servers: ["s009"]), Request("Bot", [], strength: 101), Request("Bot", [], longestBan: -1), Request("Bot", [], days: -1) })
			Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/keys", wrong)).StatusCode);
		await MakeAsync(owner, Request("Bot", ["players"]));
		Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/keys", Request("Bot", ["players"]))).StatusCode);
	}

	[Fact]
	public async Task Nothing_waits_for_a_server_that_is_off_or_too_old()
	{
		_panel.Addon.KnowsKeys = false;
		var owner = await _panel.SetUpAsync();
		var program = Program(await MakeAsync(owner, Request("Bot", Everything)));
		Assert.Equal((HttpStatusCode.Conflict, "old-addon"), await TryAsync(program, "POST", V1 + "/ban", new { steamId = Sam, minutes = 5 }));
		_panel.Addon.Silent = true;
		await Eventually(() => _panel.Game.Status != Servers.ServerStatus.Online);
		Assert.Equal((HttpStatusCode.ServiceUnavailable, "offline"), await TryAsync(program, "POST", V1 + "/ban", new { steamId = Sam, minutes = 5 }));
		Assert.False((await ReadAsync(program, V1)).GetProperty("isOnline").GetBoolean());
		Assert.Empty(Directory.GetFiles(Path.Combine(_panel.AddonFolder, "inbox")));
		Assert.Empty(_panel.Game.Held);
	}

	[Fact]
	public async Task A_key_has_120_requests_a_minute()
	{
		var owner = await _panel.SetUpAsync();
		var (first, second) = (Program(await MakeAsync(owner, Request("One", []))), Program(await MakeAsync(owner, Request("Two", []))));
		for (var i = 0; i < 120; i++) (await first.GetAsync("/api/v1/servers")).EnsureSuccessStatusCode();
		var refused = await first.GetAsync("/api/v1/servers");
		Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
		Assert.NotNull(refused.Headers.RetryAfter);
		Assert.Equal("too-many", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
		(await second.GetAsync("/api/v1/servers")).EnsureSuccessStatusCode();
	}
}
