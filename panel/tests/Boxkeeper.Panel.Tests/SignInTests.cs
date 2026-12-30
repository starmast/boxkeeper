using System.Net;
using System.Net.Http.Json;
using Boxkeeper.Panel.Api;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

public sealed class SignInTests : IDisposable
{
	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	[Fact]
	public async Task Setup_needs_the_code_and_a_good_password()
	{
		var browser = _panel.Browser();
		Assert.Equal("setup", await StateOf(browser));
		foreach (var bad in new[] { _panel.SetupBody(code: "WRONG"), _panel.SetupBody(code: ""), _panel.SetupBody(password: "short") })
			Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync("/api/setup", bad)).StatusCode);
		Assert.Equal("setup", await StateOf(browser));

		Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsJsonAsync("/api/setup", _panel.SetupBody())).StatusCode);
		Assert.Equal("signed-in", await StateOf(browser));
	}

	[Fact]
	public async Task Setup_only_works_once()
	{
		await _panel.SetUpAsync();
		var stranger = _panel.Browser();
		Assert.Equal(HttpStatusCode.Conflict, (await stranger.PostAsJsonAsync("/api/setup", _panel.SetupBody(password: "another password"))).StatusCode);
		Assert.Equal("signed-out", await StateOf(stranger));
	}

	[Theory]
	[InlineData("GET", One)]
	[InlineData("GET", One + "/bans")]
	[InlineData("GET", One + "/ranks")]
	[InlineData("GET", One + "/activity")]
	[InlineData("GET", One + "/live")]
	[InlineData("POST", $"{One}/start")]
	[InlineData("POST", $"{One}/stop")]
	[InlineData("POST", $"{One}/commands/ban")]
	public async Task Strangers_get_nothing(string method, string address)
	{
		await _panel.SetUpAsync();
		using var request = new HttpRequestMessage(new HttpMethod(method), address);
		if (method == "POST") request.Content = JsonContent.Create(new { });
		Assert.Equal(HttpStatusCode.Unauthorized, (await _panel.Browser().SendAsync(request)).StatusCode);
		Assert.Empty(_panel.Addon.Received);
	}

	[Fact]
	public async Task Recovery_password_signs_in_and_guessing_is_slowed_down()
	{
		await _panel.SetUpAsync();
		var browser = _panel.Browser();
		Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync("/api/login", new { password = "wrong password" })).StatusCode);
		Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsJsonAsync("/api/login", new { password = Password })).StatusCode);
		Assert.Equal("signed-in", await StateOf(browser));

		await browser.PostAsync("/api/logout", null);
		Assert.Equal("signed-out", await StateOf(browser));

		HttpStatusCode last = 0;
		for (var i = 0; i < 12; i++) last = (await browser.PostAsJsonAsync("/api/login", new { password = "guess number " + i })).StatusCode;
		Assert.Equal(HttpStatusCode.TooManyRequests, last);
	}

	[Fact]
	public async Task Other_sites_cannot_use_a_signed_in_browser()
	{
		var browser = await _panel.SetUpAsync();
		browser.DefaultRequestHeaders.Remove("X-Boxkeeper");
		var response = await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 });
		Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
		Assert.Empty(_panel.Addon.Received);
	}

	[Fact]
	public async Task Another_host_name_is_refused()
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, "/api/session");
		request.Headers.Host = "evil.example";
		Assert.Equal(HttpStatusCode.BadRequest, (await _panel.Browser().SendAsync(request)).StatusCode);
	}

	[Fact]
	public async Task Steam_lets_staff_in_and_keeps_players_out()
	{
		await _panel.SetUpAsync();
		Assert.Equal("signed-in", await StateOf(await _panel.SteamBrowserAsync(Mod)));

		var player = await _panel.SteamBrowserAsync(Player);
		Assert.Equal("no-access", await StateOf(player));
		Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync(One)).StatusCode);
	}

	public static TheoryData<string, Action<Dictionary<string, string?>>> Forgeries => new()
	{
		{ "cancelled", r => r["openid.mode"] = "cancel" },
		{ "another site's return address", r => r["openid.return_to"] = "http://evil.example/api/auth/steam/callback" },
		{ "another provider", r => r["openid.op_endpoint"] = "https://evil.example/openid" },
		{ "lookalike identity", r => r["openid.claimed_id"] = r["openid.identity"] = "https://steamcommunity.com.evil.example/openid/id/" + Owner },
		{ "identity with extra text", r => r["openid.claimed_id"] = r["openid.identity"] = "https://steamcommunity.com/openid/id/" + Owner + "\n" },
		{ "identities that differ", r => r["openid.claimed_id"] = "https://steamcommunity.com/openid/id/" + Owner },
		{ "names in other letters", r => { r["OpenID.claimed_id"] = r["OpenID.identity"] = "https://steamcommunity.com/openid/id/" + Owner; r.Remove("openid.claimed_id"); r.Remove("openid.identity"); } },
		{ "identity not signed", r => r["openid.signed"] = "op_endpoint,return_to,response_nonce" },
	};

	[Theory]
	[MemberData(nameof(Forgeries), DisableDiscoveryEnumeration = true)]
	public async Task Forged_steam_replies_fail(string what, Action<Dictionary<string, string?>> tamper)
	{
		await _panel.SetUpAsync();
		var browser = _panel.Browser();
		var response = await SteamRoundTripAsync(browser, Mod, tamper: tamper);
		Assert.True("/?notice=steam-failed" == response.Headers.Location!.ToString(), what);
		Assert.Equal("signed-out", await StateOf(browser));
	}

	[Fact]
	public async Task Steam_must_confirm_the_reply()
	{
		await _panel.SetUpAsync();
		_panel.Steam.SaysValid = false;
		var browser = _panel.Browser();
		await SteamRoundTripAsync(browser, Owner);
		Assert.Equal(1, _panel.Steam.Asked);
		Assert.Equal("signed-out", await StateOf(browser));
	}

	[Fact]
	public async Task A_steam_reply_only_works_in_the_browser_that_asked()
	{
		await _panel.SetUpAsync();
		string? link = null;
		await SteamRoundTripAsync(_panel.Browser(), Mod, tamper: r => link = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(new Uri(r["openid.return_to"]!).PathAndQuery, r));
		var victim = _panel.Browser();
		Assert.Equal("/?notice=steam-failed", (await victim.GetAsync(link)).Headers.Location!.ToString());
		Assert.Equal("signed-out", await StateOf(victim));
	}

	[Fact]
	public async Task Only_the_recovery_sign_in_can_claim_ownership()
	{
		var recovery = await _panel.SetUpAsync();
		var mod = await _panel.SteamBrowserAsync(Mod);
		Assert.Equal("/?notice=claim-needs-recovery", (await SteamRoundTripAsync(mod, Mod, claim: true)).Headers.Location!.ToString());

		Assert.Equal("/", (await SteamRoundTripAsync(recovery, Player, claim: true)).Headers.Location!.ToString());
		Assert.Contains(_panel.Addon.Users, u => u.SteamId == Player && u.Rank == "owner");
		Assert.Equal("signed-in", await StateOf(recovery));
		Assert.Equal(HttpStatusCode.Conflict, (await recovery.PostAsync($"{One}/start", null)).StatusCode); // allowed, but already running
	}

	[Fact]
	public async Task Everyone_can_be_signed_out()
	{
		var recovery = await _panel.SetUpAsync();
		(await recovery.PostAsJsonAsync("/api/panel/owners", new { steamId = Owner, name = "Olive" })).EnsureSuccessStatusCode();
		var owner = await _panel.SteamBrowserAsync(Owner);
		var lost = await _panel.SteamBrowserAsync(Owner);
		var mod = await _panel.SteamBrowserAsync(Mod);
		Assert.Equal(HttpStatusCode.Forbidden, (await mod.PostAsync("/api/panel/sign-out-everyone", null)).StatusCode);

		(await owner.PostAsync("/api/panel/sign-out-everyone", null)).EnsureSuccessStatusCode();
		Assert.Equal("signed-in", await StateOf(owner));
		foreach (var other in new[] { recovery, lost, mod }) Assert.Equal("signed-out", await StateOf(other));
		Assert.Equal("signed-in", await StateOf(await _panel.SteamBrowserAsync(Mod)));
	}

	[Fact]
	public async Task Answers_are_not_kept_by_browsers()
	{
		var browser = await _panel.SetUpAsync();
		Assert.True((await browser.GetAsync(One)).Headers.CacheControl!.NoStore);
	}

	[Theory]
	[InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff::9", true)] // One home has a whole block.
	[InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", false)]
	[InlineData("203.0.113.5", "::ffff:203.0.113.5", true)]
	[InlineData("203.0.113.5", "203.0.113.6", false)]
	public void Tries_are_counted_for_each_caller(string one, string other, bool isSame)
	{
		static string Caller(string address) => Security.Caller(new Microsoft.AspNetCore.Http.DefaultHttpContext { Connection = { RemoteIpAddress = IPAddress.Parse(address) } });
		Assert.Equal(isSame, Caller(one) == Caller(other));
	}

	[Fact]
	public async Task Losing_a_rank_takes_effect_at_once()
	{
		await _panel.SetUpAsync();
		var mod = await _panel.SteamBrowserAsync(Mod);
		var owner = await _panel.SteamBrowserAsync(Owner);
		(await CommandAsync(owner, "rank.set", new { steamId = Mod, rank = "player" })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Ranks!.Users.All(u => u.SteamId != Mod));
		Assert.Equal(HttpStatusCode.NotFound, (await mod.GetAsync(One)).StatusCode);
	}
}
