using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using FakeServer;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>
/// A server with 128 players and as many bans, notes, visits and log entries as a big one collects in a year. The limits here are far above what a page
/// should take, because the computer that runs this may be slow. How long each one really took is in the test's output. No other test runs meanwhile, or
/// this would measure those as well.
/// </summary>
[Collection(nameof(BusyServerTests)), CollectionDefinition(nameof(BusyServerTests), DisableParallelization = true)]
public sealed class BusyServerTests(ITestOutputHelper output) : IDisposable
{
	private const int Known = 20_000, Visits = 100_000, Log = 500_000;
	private const long FirstId = FakeAddon.FirstOfMany;

	/// <summary>The longest that a page may take, also with ten people at once, and a search that has to read the whole history.</summary>
	private static readonly TimeSpan Longest = TimeSpan.FromSeconds(3), LongestForTen = TimeSpan.FromSeconds(12), LongestForAll = TimeSpan.FromSeconds(10);

	/// <summary>How long to measure a panel with nothing to do, and how much of one processor core it may use then, in percent.</summary>
	private static readonly TimeSpan QuietFor = TimeSpan.FromSeconds(5);
	private const double MostWhenQuiet = 25;

	/// <summary>Nothing in the history has these words, so a search for them reads all of it.</summary>
	private const string Nowhere = "search=nobody+wrote+this";

	private PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private static string Id(int i) => (FirstId + i).ToString();
	private static string Name(int i) => $"Player number {i}";

	/// <summary>Writes a year of history straight into the panel's database.</summary>
	private void FillDatabase() => TestDatabase.In(_panel.Address, db =>
	{
		var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		var moe = new Actor("user", Mod, "Moe");
		db.Insert("[activity] (server, at, type, json)", Enumerable.Range(1, Log).Select(i =>
		{
			var type = i % 5 > 0 ? "log.chat" : i % 50 == 0 ? "kick" : i % 10 == 0 ? "player.leave" : "player.join";
			var e = new AddonEvent(i, now - (Log - i) * 60, type, moe, Id(i % Known), Name(i % Known), null, null, null, null, null, $"{Name(i % Known)}: does anyone want to build a bridge with me? {i}");
			return new object?[] { "s001", e.At, type, JsonSerializer.Serialize(e, ProtocolJson.Options) };
		}));
		var there = db.Rows("SELECT steamId FROM [players] WHERE server = 's001'", r => r.Text(0)).ToHashSet();
		db.Insert("[players] (server, steamId, name, firstSeen, lastSeen, seconds, visits, joinedAt)",
			Enumerable.Range(1, Known).Where(i => !there.Contains(Id(i))).Select(i => new object?[] { "s001", Id(i), Name(i), now - 9_000_000, now - i * 100, i * 50, i % 90, null }));
		db.Insert("[visits] (server, steamId, name, joinedAt, leftAt, computer, saved)", Enumerable.Range(1, Visits)
			.Select(i => new object?[] { "s001", Id(i % Known), Name(i % Known), now - i * 300, now - i * 300 + 3000, (i % Known).ToString("x32"), (i % 9000).ToString("x32") }));
		db.Dialect.Count(db); // As it is once the panel has run for a while.
		return true;
	});

	[Fact]
	public async Task Every_page_stays_quick_on_a_busy_server()
	{
		_panel.Addon.FillALot();
		var recovery = await _panel.SetUpAsync();
		await Eventually(() => _panel.Game.Bans is { Entries.Count: 5000 } && _panel.Game.History is { Entries.Count: 3000 });
		FillDatabase();
		await _panel.AddServerAsync(recovery, "second", a => a.FillALot()); // For the pages about several servers.

		string[] pages =
		[
			"/api/servers", One, One + "/bans", One + "/gags", One + "/ranks", One + "/reports", One + "/settings", One + "/players", One + "/players?search=number+19", One + "/players/" + Id(5),
			One + $"/players/{Id(5)}/visits", One + $"/players/{Id(5)}/elsewhere", One + "/activity", One + "/activity?group=players", One + "/activity?group=chat", One + "/activity?search=bridge",
			One + "/activity?" + Nowhere, One + "/activity?group=chat&" + Nowhere, One + "/work?days=90", One + "/work?days=90&all=true", One + "/samples?period=year", One + "/playtime",
			One + "/playtime/count?hours=100", "/api/panel/activity",
		];
		await recovery.GetStringAsync(One); // The first one makes the panel ready.

		var slow = new List<string>();
		foreach (var page in pages)
		{
			var (time, size) = await TimeAsync(recovery, page);
			output.WriteLine($"{time.TotalMilliseconds,7:0} ms {size / 1024.0,8:0.0} KB  {page}");
			if (time > (page.EndsWith(Nowhere, StringComparison.Ordinal) ? LongestForAll : Longest)) slow.Add($"{page}: {time.TotalSeconds:0.0} s");
		}
		Assert.True(slow.Count == 0, "Too slow: " + string.Join(", ", slow));

		// Ten people who all open the page of the server at once, and stay on it.
		var staff = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => _panel.SteamBrowserAsync(Admin)));
		var streams = await Task.WhenAll(staff.Select(s => s.GetStreamAsync(One + "/live")));
		var started = Stopwatch.GetTimestamp();
		var all = await Task.WhenAll(staff.SelectMany(s => new[] { One, One + "/bans", One + "/activity", One + "/players", One + "/activity?group=chat" }.Select(p => TimeAsync(s, p))));
		var together = Stopwatch.GetElapsedTime(started);
		output.WriteLine($"{together.TotalMilliseconds,7:0} ms {all.Sum(a => a.Size) / 1024.0,8:0.0} KB  ten people at once, the slowest page {all.Max(a => a.Time).TotalMilliseconds:0} ms");

		// Something that everyone waits for: a kick, from the button to the answer.
		started = Stopwatch.GetTimestamp();
		var kick = await CommandAsync(staff[0], "kick", new { steamId = Id(3), name = Name(3), reason = "x" });
		output.WriteLine($"{Stopwatch.GetElapsedTime(started).TotalMilliseconds,7:0} ms              a kick ({kick.StatusCode})");
		kick.EnsureSuccessStatusCode();
		foreach (var stream in streams) await stream.DisposeAsync();
		Assert.True(together < LongestForTen, $"Ten people had to wait {together.TotalSeconds:0.0} seconds.");
	}

	/// <summary>
	/// What the panel does while nothing happens anywhere, with the times it really waits. The pretend servers are quiet too, because they run in the same
	/// program and would count as well.
	/// </summary>
	[Fact]
	public async Task A_quiet_panel_leaves_the_computer_alone()
	{
		_panel.Dispose();
		_panel = new PanelFixture { Waits = new Patience { Heartbeat = TimeSpan.FromHours(1) } };
		_panel.Addon.FillALot();
		var owner = await _panel.SetUpAsync();
		var addons = new List<FakeAddon> { _panel.Addon };
		for (var i = 2; i <= 5; i++) addons.Add((await _panel.AddServerAsync(owner, "Server " + i, a => a.FillALot())).Addon);

		async Task<double> QuietAsync(string what)
		{
			foreach (var addon in addons) addon.Silent = true;
			await Task.Delay(1500); // Until it has read what they wrote last.
			using var self = Process.GetCurrentProcess();
			var (before, started) = (self.TotalProcessorTime, Stopwatch.GetTimestamp());
			await Task.Delay(QuietFor);
			self.Refresh();
			var share = (self.TotalProcessorTime - before) / Stopwatch.GetElapsedTime(started) * 100;
			output.WriteLine($"{share,7:0.0} % of a processor core  {what}");
			foreach (var addon in addons) addon.Silent = false;
			return share;
		}

		await QuietAsync("5 quiet servers");
		(await owner.PostAsJsonAsync("/api/sharing", new { all = new SharedKinds(true, true, true), groups = Array.Empty<object>(), onlyReceive = Array.Empty<string>(), isCleaning = false })).EnsureSuccessStatusCode();
		var lists = _panel.Services.GetRequiredService<SharedLists>();
		await Task.Delay(3000);
		await Eventually(() => _panel.Servers.All.All(s => lists.OpenFor(s.Game.Id) == 0), 90);
		var share = await QuietAsync("5 quiet servers that share 5,000 bans");
		Assert.True(share < MostWhenQuiet, $"The panel used {share:0} % of a processor core for nothing.");
	}

	private static async Task<(TimeSpan Time, long Size)> TimeAsync(HttpClient browser, string page)
	{
		var started = Stopwatch.GetTimestamp();
		using var response = await browser.GetAsync(page);
		var body = await response.Content.ReadAsByteArrayAsync();
		Assert.True(response.IsSuccessStatusCode, $"{page}: {response.StatusCode}");
		return (Stopwatch.GetElapsedTime(started), body.Length);
	}
}
