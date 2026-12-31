using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>
/// The panel's data as each released version left it, in the folder Baselines. Everyone who updates brings such data along, so every later version has to
/// be able to use it. The people in there are made up. CONTRIBUTING.md says when to add another one.
/// </summary>
public sealed class BaselineTests : IDisposable
{
	/// <summary>Where <see cref="A_new_baseline"/> should write one.</summary>
	private const string Wanted = "BOXKEEPER_NEW_BASELINE";

	private const string Group = "Sandbox servers";

	private readonly PanelFixture _panel = new();
	private readonly string _folder = Path.Combine(Path.GetTempPath(), "boxkeeper-tests", Guid.NewGuid().ToString("N"));

	public void Dispose()
	{
		_panel.Dispose();
		SqliteConnection.ClearPool(new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_folder, "boxkeeper.db") }.ToString()));
		try { Directory.Delete(_folder, recursive: true); }
		catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
	}

	public static TheoryData<string> Versions => [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Baselines"), "*.sql").Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.Ordinal)];

	/// <summary>A table as it was, with the columns that weren't optional and all rows.</summary>
	private sealed record Old(string Name, List<(string Name, bool IsOptional)> Columns, List<string> Rows);

	/// <summary>Makes the file that this version of the panel left behind, and returns what is in it.</summary>
	private static List<Old> Load(string version, string folder)
	{
		Directory.CreateDirectory(folder);
		using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "boxkeeper.db"), Pooling = false }.ToString());
		db.Open();
		using (var fill = db.CreateCommand())
		{
			fill.CommandText = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Baselines", version + ".sql"));
			fill.ExecuteNonQuery();
		}
		return [.. Read(db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name").Select(name =>
		{
			var columns = Read(db, $"SELECT name || ' ' || (\"notnull\" = 0 AND pk = 0) FROM pragma_table_info('{name}')").Select(c => (Name: c.Split(' ')[0], IsOptional: c.EndsWith('1'))).ToList();
			return new Old(name, columns, RowsOf(db, name, columns.Select(c => c.Name)));
		})];
	}

	private static List<string> Read(SqliteConnection db, string sql)
	{
		using var command = db.CreateCommand();
		command.CommandText = sql;
		using var reader = command.ExecuteReader();
		var rows = new List<string>();
		while (reader.Read()) rows.Add(string.Join(" | ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "nothing" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
		return rows;
	}

	private static List<string> RowsOf(SqliteConnection db, string table, IEnumerable<string> columns) => [.. Read(db, $"SELECT {string.Join(", ", columns.Select(c => $"\"{c}\""))} FROM \"{table}\"").Order(StringComparer.Ordinal)];

	private static string Plain(Column column) => column.Name.Trim('"');

	/// <summary>If a new version doesn't start, the one before it goes on with the same tables. So nothing that it uses may be gone.</summary>
	[Theory]
	[MemberData(nameof(Versions))]
	public void Tables_only_ever_grow(string version)
	{
		var old = Load(version, _folder);
		foreach (var was in old)
		{
			var now = Tables.All.SingleOrDefault(t => t.Name == was.Name);
			Assert.True(now is not null, $"The table {was.Name} is gone, but version {version} needs it.");
			foreach (var column in was.Columns)
				Assert.True(now.Columns.Any(c => Plain(c) == column.Name), $"The column {column.Name} of {was.Name} is gone, but version {version} needs it.");
			foreach (var added in now.Columns.Where(c => was.Columns.All(o => o.Name != Plain(c))))
				Assert.True(added.IsOptional, $"The column {added.Name} of {was.Name} has to be optional, because version {version} doesn't fill it in.");
		}
		var edition = int.Parse(old.Single(t => t.Name == "settings").Rows.Single(r => r.StartsWith("data.edition | ", StringComparison.Ordinal)).Split(" | ")[1], CultureInfo.InvariantCulture);
		var isSame = Tables.All.Length == old.Count && Tables.All.All(t => t.Columns.Length == old.Single(o => o.Name == t.Name).Columns.Count);
		Assert.True(isSame ? Tables.Edition >= edition : Tables.Edition > edition, "Something was added to the tables, so Tables.Edition has to go up.");
	}

	/// <summary>Also when it moves to a database server on the way.</summary>
	[Theory]
	[MemberData(nameof(Versions))]
	public void Everything_is_still_there(string version)
	{
		var old = Load(version, _folder);
		using var server = TestDatabase.IsFile ? null : new TestDatabase();
		var address = server is null ? DatabaseAddress.OfFile(Path.Combine(_folder, "boxkeeper.db")) : DatabaseAddress.Parse(server.Address);
		new DatabaseOpening(_folder, _ => { }).Open(server is null ? null : address).Release();
		foreach (var was in old)
		{
			var columns = Tables.All.Single(t => t.Name == was.Name).Columns.Where(c => was.Columns.Any(o => o.Name == Plain(c))).OrderBy(c => was.Columns.FindIndex(o => o.Name == Plain(c))).ToList();
			var now = TestDatabase.In(address, db => db.Rows($"SELECT {string.Join(", ", columns.Select(c => c.Name))} FROM [{was.Name}]", r => string.Join(" | ", columns.Select((_, i) => r.Value(i) is { } value ? Convert.ToString(value, CultureInfo.InvariantCulture) : "nothing"))));
			Assert.Empty(was.Rows.Where(r => !r.StartsWith("data.", StringComparison.Ordinal)).Except(now));
		}
	}

	[Theory]
	[MemberData(nameof(Versions))]
	public async Task A_panel_goes_on_with_it(string version)
	{
		var old = Load(version, Path.Combine(_panel.Folder, "panel"));

		// It is from another time, and the panel deletes what is too old.
		var last = old.Single(t => t.Name == "activity").Rows.Max(r => long.Parse(r.Split(" | ")[4], CultureInfo.InvariantCulture));
		_panel.Clock.MoveTo(DateTimeOffset.FromUnixTimeSeconds(last + 60));
		var browser = _panel.Browser();
		(await browser.PostAsJsonAsync("/api/login", new { password = Password })).EnsureSuccessStatusCode();
		async Task HasAsync(string page, params string[] texts)
		{
			var text = await browser.GetStringAsync(page);
			foreach (var one in texts) Assert.True(text.Contains(one, StringComparison.Ordinal), $"{page} has no {one}: {text}");
		}
		await HasAsync("/api/panel", "Olive", "\"newDays\":14", "\"retryDays\":9", "\"language\":\"de\"");
		await HasAsync("/api/panel/activity", "Olive");
		await HasAsync("/api/servers", "My Boxkeeper server", "Second server");
		await HasAsync("/api/keys", "Web shop", "boxkeeper.kick");
		await HasAsync("/api/sharing", Group, "helper");
		await HasAsync("/api/sharing/staff", "Hanna");
		await HasAsync("/api/shared/all/bans", "Sold stolen builds");
		await HasAsync("/api/appeals", "It was my brother");
		await HasAsync(One + "/bans", "Sold stolen builds");
		await HasAsync(One + "/ranks", "moderator");
		await HasAsync(One + "/activity", "Robin");
		await HasAsync(One + "/activity?group=chat", "Hello 日本 \\uD83C\\uDFAE");
		await HasAsync(One + "/players?search=Robin", "Robin");
		await HasAsync(One + "/players/" + Player, "Pat");
		await HasAsync(One + "/players/" + Player + "/visits", "SAME-COM");
		await HasAsync(One + "/playtime", "regular");
		await HasAsync(One + "/schedule", "The server restarts at night");
		await HasAsync(One + "/samples?period=day", "\"players\":");

		// And it can still write: people, their visits and what staff do.
		_panel.Services.GetRequiredService<Database>().AddEvents("s001", "later", [Joined("Later") with { Seq = 1, At = last + 60 }]);
		await HasAsync(One + "/players?search=Later", "Later");
		(await browser.PostAsJsonAsync("/api/panel/owners", new { steamId = Mod, name = "Moe" })).EnsureSuccessStatusCode();
		await HasAsync("/api/panel", "Olive", "Moe");
	}

	/// <summary>
	/// Not a check. It writes the data of a panel in use into the file that BOXKEEPER_NEW_BASELINE names. Run it on Linux, because folders look different on Windows.
	/// </summary>
	[Fact]
	public async Task A_new_baseline()
	{
		if (Environment.GetEnvironmentVariable(Wanted) is not { Length: > 0 } file || !TestDatabase.IsFile) return;
		static async Task OkAsync(Task<HttpResponseMessage> request)
		{
			var response = await request;
			Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage!.RequestUri}: {await response.Content.ReadAsStringAsync()}");
		}
		var owner = await _panel.SetUpAsync();
		var (second, _) = await _panel.AddServerAsync(owner, "Second server");
		await OkAsync(owner.PostAsJsonAsync("/api/panel/owners", new { steamId = Owner, name = "Olive" }));
		await OkAsync(owner.PostAsJsonAsync("/api/panel/accounts", new { isOn = true, newDays = 14 }));
		await OkAsync(owner.PostAsJsonAsync("/api/panel/appeals", new { isOn = true, retryDays = 9 }));
		await OkAsync(owner.PostAsJsonAsync("/api/panel/language", new { language = "de" }));
		await OkAsync(owner.PostAsJsonAsync("/api/panel/update/mode", new { mode = "install" }));
		await OkAsync(owner.PostAsJsonAsync("/api/keys", new { name = "Web shop", servers = new[] { "s001" }, may = new[] { "players", "boxkeeper.kick" }, strength = 50, longestBan = 0, days = 0 }));
		await OkAsync(owner.PostAsJsonAsync("/api/sharing", new { all = new { bans = true }, groups = new[] { new { id = "", name = Group, servers = new[] { "s001", "s002" }, shares = new { mutes = true } } }, onlyReceive = Array.Empty<string>(), isCleaning = false }));
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/ranks", new { rank = new Rank("helper", "Helper", 20, "player", ["panel.access", "boxkeeper.kick"]), where = "all" }));
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/staff", new { steamId = "76561197960265731", name = "Hanna", rank = "helper", where = "all", minutes = 0 }));
		await OkAsync(owner.PostAsJsonAsync("/api/sharing/ranks", new { rank = new Rank("regular", "Regular", 1, "player", []), where = "all" }));
		await OkAsync(owner.PostAsJsonAsync(One + "/playtime", new { rank = "regular", hours = 20, where = "all" }));
		await OkAsync(owner.PostAsJsonAsync(One + "/schedule", new { kind = "message", every = 60, messages = new[] { "The server restarts at night" } }));

		_panel.Addon.Emit(Joined("Pat") with { Owner = "76561197960265732" });
		_panel.Addon.Emit(Joined("Pat") with { Type = "player.computer", Computer = "same-computer", Saved = "saved-id", Message = "" });
		_panel.Addon.Emit(Joined("Robin") with { SteamId = "76561197960265733" });
		_panel.Addon.Emit(Joined("Robin") with { SteamId = "76561197960265733", Type = "log.chat", Message = "Robin: Hello 日本 🎮" });
		_panel.Addon.Emit(Joined("Robin") with { SteamId = "76561197960265733", Type = "player.leave", Message = "Robin left." });
		await OkAsync(owner.PostAsJsonAsync("/api/shared/all/bans", new { steamId = "76561197960265734", name = "Kim", minutes = 0, reason = "Sold stolen builds" }));
		var database = _panel.Services.GetRequiredService<Database>();
		await Eventually(() => database.FindActivity(new ActivityFilter("s001", ["player.leave"])).Count > 0 && _panel.Addon.Bans.Count > 0 && second.Bans.Count > 0);
		await Eventually(() => _panel.Game.ReadList("bans") is not null);
		var player = await _panel.SteamBrowserAsync("76561197960265734");
		var ban = (await player.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/appeal")).GetProperty("bans")[0];
		await OkAsync(player.PostAsJsonAsync("/api/appeal", new { place = ban.GetProperty("place").GetString(), at = ban.GetProperty("at").GetInt64(), text = "It was my brother." }));

		var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		database.Warned("s001", Player, ["new"]);
		for (var i = 0; i < 5; i++) database.AddSample("s001", new Sample(now - (i * 300), i, i * 1.5, 1L << 31));
		database.Hold("s002", new HeldCommand($"{now * 1000:D13}-x.msg", new Command("x", now, now + 9999, new Actor("user", Mod, "Moe"), "ban", new CommandArgs(Player))));
		string Empty() => string.Join(' ', Tables.All.Select(t => t.Name).Where(t => TestDatabase.In(_panel.Address, db => db.Number($"SELECT COUNT(*) FROM [{t}]")) == 0));
		for (var tries = 0; Empty() != "" && tries < 50; tries++) await Task.Delay(100);
		Assert.Equal("", Empty());
		await _panel.Servers.StopAsync(CancellationToken.None);

		using var from = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _panel.Address.Place, Pooling = false }.ToString());
		from.Open();
		var text = new StringBuilder("-- What Boxkeeper " + typeof(Database).Assembly.GetName().Version!.ToString(3) + " leaves behind. Written by BaselineTests. The people in here are made up.\n");
		foreach (var sql in Read(from, "SELECT sql FROM sqlite_master WHERE sql IS NOT NULL AND name NOT LIKE 'sqlite_%' ORDER BY rowid")) text.Append(sql.ReplaceLineEndings("\n")).Append(";\n");
		foreach (var table in Tables.All)
		{
			var values = string.Join(" || ', ' || ", table.Columns.Select(c => $"quote({c.Name})"));
			foreach (var row in Read(from, $"SELECT {values} FROM {table.Name}{(table.Name == "samples" ? " LIMIT 10" : "")}")) text.Append($"INSERT INTO {table.Name} ({string.Join(", ", table.Columns.Select(c => c.Name))}) VALUES ({row});\n");
		}
		File.WriteAllText(file, text.ToString().Replace(_panel.ServerFolder, "/srv/sbox/one").Replace(Path.Combine(_panel.Folder, "Second server"), "/srv/sbox/two"));
	}
}
