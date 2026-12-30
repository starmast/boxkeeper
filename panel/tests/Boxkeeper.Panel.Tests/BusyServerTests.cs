using System.Diagnostics;
using FakeServer;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>
/// A server with 128 players and as many bans, notes, visits and log entries as a big one collects in a year. The limits here are far above what a page
/// should take, because the computer that runs this may be slow. How long each one really took is in the test's output.
/// </summary>
public sealed class BusyServerTests(ITestOutputHelper output) : IDisposable
{
	private const int Known = 20_000, Visits = 100_000, Log = 500_000;
	private const long FirstId = FakeAddon.FirstOfMany;

	/// <summary>The longest that a page may take, and with ten people at once.</summary>
	private static readonly TimeSpan Longest = TimeSpan.FromSeconds(3), LongestForTen = TimeSpan.FromSeconds(12);

	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private static string Id(int i) => (FirstId + i).ToString();
	private static string Name(int i) => $"Player number {i}";

	/// <summary>Writes a year of history straight into the panel's database.</summary>
	private void FillDatabase()
	{
		using var db = new SqliteConnection($"Data Source={Path.Combine(_panel.Folder, "panel", "boxkeeper.db")};Pooling=False");
		db.Open();
		void Run(string sql)
		{
			using var command = db.CreateCommand();
			command.CommandText = sql;
			command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			command.ExecuteNonQuery();
		}
		string Numbers(int count) => $"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < {count})";
		Run("BEGIN");
		Run($$"""
			INSERT INTO activity (server, at, type, json) {{Numbers(Log)}}, e AS (
				SELECT i, $now - ({{Log}} - i) * 60 AS at, CAST({{FirstId}} + i % {{Known}} AS TEXT) AS id, 'Player number ' || (i % {{Known}}) AS name,
					CASE WHEN i % 5 > 0 THEN 'log.chat' WHEN i % 50 = 0 THEN 'kick' WHEN i % 10 = 0 THEN 'player.leave' ELSE 'player.join' END AS type FROM n)
			SELECT 's001', at, type, json_object('seq', i, 'at', at, 'type', type, 'steamId', id, 'name', name, 'message', name || ': does anyone want to build a bridge with me? ' || i,
				'actor', json_object('kind', 'user', 'steamId', '{{Mod}}', 'name', 'Moe')) FROM e
			""");
		Run($"INSERT OR IGNORE INTO players {Numbers(Known)} SELECT 's001', CAST({FirstId} + i AS TEXT), 'Player number ' || i, $now - 9000000, $now - i * 100, i * 50, i % 90, NULL FROM n");
		Run($"""
			INSERT INTO visits (server, steamId, name, joinedAt, leftAt, ending, owner, computer, saved, sharedComputer, sharedSaved) {Numbers(Visits)}
			SELECT 's001', CAST({FirstId} + i % {Known} AS TEXT), 'Player number ' || (i % {Known}), $now - i * 300, $now - i * 300 + 3000, NULL, NULL, printf('%032x', i % {Known}), printf('%032x', i % 9000), NULL, NULL FROM n
			""");
		Run("COMMIT");
	}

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
			One + "/activity?search=nobody+wrote+this", One + "/activity?group=chat&search=nobody+wrote+this", One + "/work?days=90", One + "/work?days=90&all=true", One + "/samples?period=year", One + "/playtime",
			One + "/playtime/count?hours=100", "/api/panel/activity",
		];
		await recovery.GetStringAsync(One); // The first one makes the panel ready.

		var slow = new List<string>();
		foreach (var page in pages)
		{
			var (time, size) = await TimeAsync(recovery, page);
			output.WriteLine($"{time.TotalMilliseconds,7:0} ms {size / 1024.0,8:0.0} KB  {page}");
			if (time > Longest) slow.Add($"{page}: {time.TotalSeconds:0.0} s");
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

	private static async Task<(TimeSpan Time, long Size)> TimeAsync(HttpClient browser, string page)
	{
		var started = Stopwatch.GetTimestamp();
		using var response = await browser.GetAsync(page);
		var body = await response.Content.ReadAsByteArrayAsync();
		Assert.True(response.IsSuccessStatusCode, $"{page}: {response.StatusCode}");
		return (Stopwatch.GetElapsedTime(started), body.Length);
	}
}
