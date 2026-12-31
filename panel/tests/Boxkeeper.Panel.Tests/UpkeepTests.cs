using System.Net.Http.Headers;
using Boxkeeper.Panel.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>What keeps a panel in order that runs for years without anyone looking after it.</summary>
public sealed class UpkeepTests : IDisposable
{
	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	/// <summary>The guides promise that nothing about a player is kept for longer than 400 days, also when the panel is never started again.</summary>
	[Fact]
	public async Task Old_data_goes_while_the_panel_keeps_running()
	{
		await _panel.SetUpAsync();
		var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		long Days(int days) => now - (days * 86400L);
		TestDatabase.In(_panel.Address, db =>
		{
			// Not in order, because servers can be away for a while, or have a wrong clock.
			db.Insert("[activity] (server, at, type, json)", new[] { 401, 380, 398, 200 }.Select(d => new object?[] { "old", Days(d), "kick", $"{{\"days\":{d}}}" }));
			db.Insert("[visits] (server, steamId, name, joinedAt, leftAt)", new[] { 500, 398, 200 }.Select(d => new object?[] { "old", Player, $"{d}", Days(d), Days(d) + 60 }));
			db.Insert("[samples] (server, at, players)", new[] { 401, 398 }.Select(d => new object?[] { "old", Days(d), 1L }));
			db.Insert("[accounts] (steamId, checkedAt, json)", new[] { 401, 398 }.Select(d => new object?[] { $"{d}", Days(d), "{}" }));
			db.Insert("[appeals] (steamId, at, state, json)", new[] { 401, 398 }.Select(d => new object?[] { $"{d}", Days(d), "closed", "{}" }));
			return true;
		});
		string Left() => TestDatabase.In(_panel.Address, db =>
		{
			string Of(string sql) => string.Join(' ', db.Rows(sql, r => (now - r.Number(0)) / 86400));
			return $"{Of("SELECT at FROM [activity] WHERE server = 'old' ORDER BY id")}, {Of("SELECT joinedAt FROM [visits] WHERE server = 'old' ORDER BY id")}, {Of("SELECT at FROM [samples] WHERE server = 'old' ORDER BY at")}, "
				+ $"{Of("SELECT checkedAt FROM [accounts] WHERE steamId IN ('401', '398') ORDER BY checkedAt")}, {Of("SELECT at FROM [appeals] ORDER BY id")}";
		});

		// It did this at its start, so the next time is in a day.
		await Task.Delay(300);
		Assert.Equal("401 380 398 200, 500 398 200, 401 398, 401 398, 401 398", Left());
		_panel.Clock.MoveTo(DateTimeOffset.UtcNow.AddDays(1).AddMinutes(1));
		await Eventually(() => Left() == "380 398 200, 398 200, 398, 398, 398");
		_panel.Clock.MoveTo(DateTimeOffset.UtcNow.AddDays(3));
		await Eventually(() => Left() == "380 200, 200, , , ");
		_panel.Clock.MoveTo(DateTimeOffset.UtcNow.AddDays(1000));
		await Eventually(() => Left() == ", , , , ");
	}

	[Fact]
	public async Task A_start_deletes_old_data_too()
	{
		await _panel.SetUpAsync();
		TestDatabase.In(_panel.Address, db => db.Execute("INSERT INTO [activity] (server, at, type, json) VALUES ('old', 1000, 'kick', '{}')"));
		long? Count() => TestDatabase.In(_panel.Address, db => db.Number("SELECT COUNT(*) FROM [activity] WHERE server = 'old'"));
		Assert.Equal(1, Count());
		await using var again = await _panel.RestartAsync();
		_ = again.Services;
		await Eventually(() => Count() == 0);
	}

	[Theory]
	[InlineData("br")]
	[InlineData("gzip")]
	public async Task Answers_are_made_smaller_on_the_way(string kind)
	{
		var browser = await _panel.SetUpAsync();
		async Task<HttpResponseMessage> GetAsync(string path)
		{
			var request = new HttpRequestMessage(HttpMethod.Get, path) { Headers = { AcceptEncoding = { new StringWithQualityHeaderValue(kind) } } };
			return await browser.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
		}
		var answer = await GetAsync(One);
		Assert.Equal(kind, Assert.Single(answer.Content.Headers.ContentEncoding));
		Assert.True(answer.Headers.CacheControl!.NoStore);

		// Waiting until there is enough to make smaller would hold up what happens on the server.
		using var live = await GetAsync(One + "/live");
		Assert.All(live.Content.Headers.ContentEncoding, e => Assert.Equal("identity", e));
	}

	/// <summary>A file from before servers could share computers, and from before the panel wrote down how far it had read.</summary>
	[Fact]
	public void A_file_from_the_first_versions_still_works()
	{
		var file = Path.Combine(_panel.Folder, "first", "boxkeeper.db");
		TestDatabase.Open(file).Release();
		using (var db = new SqliteConnection($"Data Source={file};Pooling=False"))
		{
			db.Open();
			using var command = db.CreateCommand();
			command.CommandText = """
				DROP INDEX visits_sharedComputer; DROP INDEX visits_sharedSaved;
				ALTER TABLE visits DROP COLUMN sharedComputer; ALTER TABLE visits DROP COLUMN sharedSaved;
				DROP TABLE runs; DROP TABLE appeals;
				CREATE INDEX activity_server ON activity (server, id);
				INSERT INTO visits (server, steamId, name, joinedAt) VALUES ('s001', '1', 'Pat', 9);
				INSERT INTO activity (server, epoch, seq, at, type, json) VALUES ('s001', 'a', 1, 9, 'kick', '{}'), ('s001', 'a', 7, 9, 'kick', '{}'), ('s001', 'b', 2, 9, 'kick', '{}');
				""";
			command.ExecuteNonQuery();
		}
		for (var start = 0; start < 2; start++)
		{
			TestDatabase.Open(file).Release();
			var rows = TestDatabase.Rows(DatabaseAddress.OfFile(file));
			Assert.Equal(["runs: s001 | a | 7 | 2", "runs: s001 | b | 2 | 3"], rows.Where(r => r.StartsWith("runs", StringComparison.Ordinal)));
			Assert.Contains("visits: 1 | s001 | 1 | Pat | 9 | nothing | nothing | nothing | nothing | nothing | nothing | nothing", rows);
		}
		var indexes = TestDatabase.In(DatabaseAddress.OfFile(file), db => db.Rows("SELECT name FROM sqlite_master WHERE type = 'index'", r => r.Text(0)));
		Assert.Contains("visits_sharedComputer", indexes);
		Assert.Contains("visits_sharedSaved", indexes);
		Assert.DoesNotContain("activity_server", indexes);
	}
}
