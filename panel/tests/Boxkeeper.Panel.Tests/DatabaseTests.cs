using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>Where the panel keeps its data: the address of a database server, moving there and back, and keeping other panels away.</summary>
public sealed class DatabaseTests : IDisposable
{
	private static readonly long Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 5000;

	private readonly string _folder = Path.Combine(Path.GetTempPath(), "boxkeeper-tests", Guid.NewGuid().ToString("N"));
	private readonly Lazy<TestDatabase> _one = new(), _two = new();
	private readonly List<Database> _open = [];
	private readonly List<string> _said = [];

	public DatabaseTests() => Directory.CreateDirectory(_folder);

	public void Dispose()
	{
		foreach (var database in _open) database.Release();
		foreach (var server in new[] { _one, _two }.Where(s => s.IsValueCreated)) server.Value.Dispose();
		Directory.Delete(_folder, recursive: true);
	}

	private string FileOf(string name) => Path.Combine(_folder, name);
	private DatabaseAddress One => DatabaseAddress.Parse(_one.Value.Address);
	private DatabaseAddress Two => DatabaseAddress.Parse(_two.Value.Address);

	private Database Open(DatabaseAddress? chosen = null, DatabaseAddress? from = null, Action<string>? say = null, CancellationToken stop = default)
	{
		var opening = new DatabaseOpening(_folder, line => { _said.Add(line); say?.Invoke(line); }, stop) { Patience = TimeSpan.FromSeconds(1), PatienceWithOthers = TimeSpan.FromSeconds(1) };
		var database = opening.Open(chosen, from);
		_open.Add(database);
		return database;
	}

	private string Refused(DatabaseAddress? chosen = null, DatabaseAddress? from = null) => Assert.Throws<DatabaseRefusedException>(() => Open(chosen, from)).Message;

	/// <summary>What is in a database, without what the panel writes down about the database itself.</summary>
	private static List<string> Contents(DatabaseAddress address) =>
		[.. TestDatabase.Rows(address).Where(r => !new[] { "moved.", "data.", DatabaseGuard.Holder }.Any(own => r.StartsWith("settings: " + own, StringComparison.Ordinal)))];

	[Fact]
	public void Data_that_is_too_new_is_left_alone() => TryNewerData(null, OwnFile);

	[WithDatabaseServer]
	public void Data_on_a_server_that_is_too_new_is_left_alone() => TryNewerData(One, One);

	private void TryNewerData(DatabaseAddress? chosen, DatabaseAddress place)
	{
		void Set(string key, string value) => TestDatabase.In(place, db => db.Execute("UPDATE [settings] SET value = @value WHERE \"key\" = @key", ("key", key), ("value", value)));
		string Editions() => TestDatabase.In(place, db => string.Join(' ', db.Rows("SELECT value FROM [settings] WHERE \"key\" IN ('data.edition', 'data.oldest') ORDER BY \"key\"", r => r.Text(0))));
		Open(chosen).Release();
		Assert.Equal($"{Tables.Edition} {Tables.OldestEdition}", Editions());

		// A later version that only added things.
		Set("data.edition", "1000");
		Open(chosen).Release();
		Assert.Equal($"1000 {Tables.OldestEdition}", Editions());

		// One that changed too much, such as a table that isn't there any more. It must not come back empty.
		Set("data.oldest", "1000");
		TestDatabase.In(place, db => db.Execute("DROP TABLE [warned]"));
		Assert.Contains("newer version of Boxkeeper", Refused(chosen), StringComparison.Ordinal);
		Assert.ThrowsAny<System.Data.Common.DbException>(() => TestDatabase.In(place, db => db.Number("SELECT COUNT(*) FROM [warned]")));
		Assert.Equal("1000 1000", Editions());
	}

	private DatabaseAddress OwnFile => DatabaseAddress.OfFile(FileOf("boxkeeper.db"));

	/// <summary>Something in every table, also what is hard to keep.</summary>
	private static void Fill(Database database)
	{
		database.SetSetting("password", "secret 'quoted' \\ 日本語 🎮");
		database.SetSetting("empty", "");
		database.SaveServer("s001", """{"id":"s001"}""");
		database.SaveServer("s002", """{"id":"s002","name":"Zwölf \\ \"Boxkämpfer\" 🥊"}""");
		AddonEvent Event(long seq, string type, string name = "Pat", string? message = null) => new(seq, Now + seq, type, null, Player, name, "50% _off_!", null, null, null, null, message ?? name);
		database.AddEvents("s001", "a", [Event(1, "addon.start"), Event(2, "player.join") with { Owner = Admin }, Event(3, "player.computer") with { Computer = "c1", Saved = "c2" }, Event(4, "log.chat", message: "🎮 it's \"fine\" \\o/")]);
		database.AddEvents("s001", "a", [.. Enumerable.Range(5, 300).Select(i => Event(i, i % 3 == 0 ? "ban" : "log.chat", "Guest " + i))]);
		database.AddEvents("s001", "b", [Event(1, "addon.start"), Event(2, "player.join", "Pat 日本"), Event(3, "player.leave")]);
		database.AddEvents("s001", "b", [Event(4, "player.join")]);
		database.AddPanelActivity(Database.PanelItself, "panel.settings", new Actor("console", null, "Me"), $"Something");
		database.SaveAccount(new SteamAccount(Player, Now, null, true, "None", false, false));
		database.Warned("s001", Player, ["new"]);
		database.Hold("s001", new HeldCommand($"{Now * 1000:D13}-x.msg", new Command("x", Now, Now + 9999, new Actor("user", Mod, "Moe"), "ban", new CommandArgs(Player))));
		database.Remember("s001", "bans", new PunishmentFile(5, [new Punishment(Player, "Pat", "Reasons", null, Now, 0, 1)]));
		database.SaveShared([("all", "bans", Player, new SharedEntry(new Punishment(Player, "Pat", "", null, Now, 0) { Changed = 7 }))], [("s001", "bans", Player, 7)]);
		database.AddAppeal(new Appeal(0, Player, "Pat", "s001", ["s001"], new Punishment(Player, "Pat", "", null, Now, 0), "Please", Now));
		database.AddSample("s001", new Sample(Now, 5, 12.3456789, 1L << 33));
		database.AddSample("s001", new Sample(Now + 300, null, null, null));
	}

	// Odd texts

	/// <summary>A game server can send anything. None of it may keep the panel from reading on, and all of it can be found again.</summary>
	[Fact]
	public void Odd_texts_do_no_harm()
	{
		var database = Open(TestDatabase.IsFile ? null : One);
		string[] names = ["Null\0byte", "Half \uD83D emoji", "Whole 🎮 emoji", "100%", "under_score", "bang!", "back\\slash", "it's", "\"quoted\"", "ümläut", "@server", "[activity]", "tab\there", new string('x', 5000), "x" + string.Concat(Enumerable.Repeat("🎮", 300))];
		var events = names.Select((name, i) => Joined(name) with { Seq = i + 1, At = Now + i, SteamId = "7656119796026" + (5000 + i), Reason = name }).ToList();
		events.Add(Joined("Long ID") with { Seq = 100, At = long.MaxValue, SteamId = new string('7', 3000), Owner = new string('8', 3000) });
		events.Add(new AddonEvent(101, long.MinValue, new string('t', 3000) + "\0", null, "\0", "\0", null, null, null, null, null, null));
		var epoch = "\0epoch" + new string('e', 500);
		Assert.Equal(events.Count, database.AddEvents("s001", epoch, events).Count);
		Assert.Empty(database.AddEvents("s001", epoch, events)); // The second time, they are known.
		Assert.Equal(101, database.LastSeq("s001", epoch));

		static string Plain(string name) => name.Replace("\0", "").Replace("Half \uD83D", "Half \uFFFD");
		foreach (var name in names.Where(n => n.Length < 100))
		{
			Assert.Equal(Plain(name), Assert.Single(database.FindActivity(new ActivityFilter("s001", ["player.join"], Plain(name)))).Name);
			Assert.Equal(Plain(name), Assert.Single(database.FindPlayers("s001", Plain(name), 50)).Name);
		}
		Assert.Single(database.FindActivity(new ActivityFilter("s001", Search: "WHOLE")));
		Assert.Empty(database.FindActivity(new ActivityFilter("s001", Search: "under-score")));
		Assert.Equal(names.Length + 1, database.FindPlayers("s001", null, 50).Count);

		// Also after a start.
		database.Release();
		Assert.Equal(101, Open(TestDatabase.IsFile ? null : One).LastSeq("s001", epoch));
	}

	// Moving

	[WithDatabaseServer]
	public void The_data_moves_to_a_server_and_on_and_back()
	{
		var database = Open();
		Fill(database);
		database.AddPanelActivity(Database.PanelItself, "test", null, $"Last");
		database.DeleteLogs("s001", Now + 100);
		var newest = database.FindActivity(new ActivityFilter(Database.PanelItself))[0].Id;
		database.Release();
		File.WriteAllText(FileOf("before-update.db"), "an old copy");
		var before = Contents(OwnFile);
		Assert.All(Tables.All, t => Assert.Contains(before, r => r.StartsWith(t.Name + ": ", StringComparison.Ordinal)));

		// To a server.
		database = Open(One);
		Assert.Equal(before, Contents(One));
		Assert.Equal((false, true, false, true), (File.Exists(FileOf("boxkeeper.db")), File.Exists(FileOf("boxkeeper-moved.db")), File.Exists(FileOf("before-update.db")), File.Exists(FileOf("external-database.txt"))));
		Assert.Equal(before, Contents(DatabaseAddress.OfFile(FileOf("boxkeeper-moved.db"))));
		Assert.Equal((304, 4, "secret 'quoted' \\ 日本語 🎮"), (database.LastSeq("s001", "a"), database.LastSeq("s001", "b"), database.GetSetting("password")));

		// Numbers go on where they were, also after the highest one was deleted.
		database.AddPanelActivity(Database.PanelItself, "test", null, $"Next");
		Assert.Equal(newest + 1, database.FindActivity(new ActivityFilter(Database.PanelItself))[0].Id);
		database.Release();

		// Without the address, the panel doesn't start with old data or none. With it, it goes on.
		Assert.Contains("the address of that is missing", Refused(), StringComparison.Ordinal);
		Assert.False(File.Exists(FileOf("boxkeeper.db")));
		database = Open(One);
		before = Contents(One);
		database.Release();

		// To another server.
		_said.Clear();
		Open(Two, One).Release();
		Assert.Contains(_said, l => l.StartsWith("Copied all ", StringComparison.Ordinal));
		Assert.Equal(before, Contents(Two));
		Assert.Contains("is old, because it was moved", Refused(One), StringComparison.Ordinal);
		Assert.Contains("empty it first", Refused(One, Two), StringComparison.Ordinal);

		// An option that was left there doesn't do it again.
		_said.Clear();
		database = Open(Two, One);
		database.SetSetting("new", "1");
		database.Release();
		Assert.Contains("isn't needed any more", Assert.Single(_said), StringComparison.Ordinal);

		// And back to the file.
		before = Contents(Two);
		database = Open(null, Two);
		Assert.Equal(before, Contents(OwnFile));
		Assert.False(File.Exists(FileOf("external-database.txt")));
		Assert.Equal("1", database.GetSetting("new"));
		database.Release();
		Open(null, Two).Release();
		Open().Release();
		Assert.Contains("is old, because it was moved to the panel's data folder", Refused(Two), StringComparison.Ordinal);
	}

	[WithDatabaseServer]
	public void A_move_that_was_interrupted_starts_again()
	{
		var database = Open();
		Fill(database);
		database.Release();
		var before = Contents(OwnFile);

		// The owner stops the panel.
		using var stop = new CancellationTokenSource();
		Assert.ThrowsAny<OperationCanceledException>(() => Open(One, say: line => { if (line.StartsWith("Copying", StringComparison.Ordinal)) stop.Cancel(); }, stop: stop.Token));
		Assert.Empty(Contents(One));
		Assert.Equal(before, Contents(OwnFile));

		// The database goes away.
		using var cable = new Cable(_one.Value.Address);
		var problem = Assert.Throws<DatabaseRefusedException>(() => Open(DatabaseAddress.Parse(cable.Address), say: line => { if (line.StartsWith("Copying", StringComparison.Ordinal)) cable.Cut(); }));
		Assert.True(problem.IsAway);
		Assert.Contains("Nothing was changed", problem.Message, StringComparison.Ordinal);
		Assert.Empty(Contents(One));

		// The panel's computer loses power after the copy, but before the file got its other name.
		Open(One).Release();
		Assert.Equal(before, Contents(One));
		File.Move(FileOf("boxkeeper-moved.db"), FileOf("boxkeeper.db"));
		database = Open(One);
		database.SetSetting("new", "1");
		database.Release();
		Assert.False(File.Exists(FileOf("boxkeeper.db")));

		// The same between servers.
		Open(Two, One).Release();
		TestDatabase.In(One, db => db.Execute("DELETE FROM [settings] WHERE \"key\" = 'moved.to'"));
		TestDatabase.In(Two, db => db.Execute("INSERT INTO [settings] (\"key\", value) VALUES ('moved.open', 'yes')"));
		Open(Two, One).Release();
		Assert.Contains("is old, because it was moved", Refused(One), StringComparison.Ordinal);
		Assert.DoesNotContain(TestDatabase.Rows(Two), r => r.Contains("moved.open", StringComparison.Ordinal));
	}

	[WithDatabaseServer]
	public void Data_in_both_places_is_left_alone()
	{
		var database = Open(One);
		database.SetSetting("password", "in the database");
		database.Release();
		File.Delete(FileOf("external-database.txt"));
		database = Open();
		database.SetSetting("password", "in the file");
		database.Release();
		var (file, server) = (Contents(OwnFile), Contents(One));
		Assert.Contains("and also in the file", Refused(One), StringComparison.Ordinal);
		Assert.Contains("There is already data of a panel in the panel's data folder", Refused(null, One), StringComparison.Ordinal);
		Assert.Equal(file, Contents(OwnFile));
		Assert.Equal(server, Contents(One));

		// Nothing to copy, because nobody ever set a panel up there.
		TestDatabase.In(One, db => db.Execute("DELETE FROM [settings]"));
		Assert.Contains("There is no data of a panel", Refused(Two, One), StringComparison.Ordinal);
	}

	[WithDatabaseServer]
	public void Says_why_the_database_refuses_the_panel()
	{
		var reason = Refused(DatabaseAddress.Parse(_one.Value.Address, "hunter2"));
		Assert.Matches(@"^The database on [\w.]+ doesn't let the panel in, or not do everything it has to: [^\n]*(denied|failed)[^\n]*\. The panel needs a user", reason);
		Assert.DoesNotContain("hunter2", reason, StringComparison.Ordinal);
		Assert.False(File.Exists(FileOf("external-database.txt")));
	}

	[Fact]
	public void A_reason_is_one_line_of_sentences_that_are_not_repeated()
	{
		var problem = new InvalidOperationException("It didn't work", new IOException("Name not known\n  at all", new IOException("Name not known at all.")));
		Assert.Equal("It didn't work. Name not known at all.", Dialect.Reason(problem));
	}

	/// <summary>Older panels kept anything in their file, also what a server made up.</summary>
	[WithDatabaseServer]
	public void What_no_database_server_takes_is_left_out()
	{
		var database = Open();
		database.SetSetting("password", "x");
		database.Release();
		TestDatabase.In(OwnFile, db =>
		{
			db.Execute("INSERT INTO [players] (server, steamId, name, firstSeen, lastSeen, seconds, visits) VALUES ('s001', @long, 'Long', 1, 1, 0, 1)", ("long", new string('7', 3000)));
			db.Execute("INSERT INTO [players] (server, steamId, name, firstSeen, lastSeen, seconds, visits) VALUES ('s001', '1', @long, 1, 1, 0, 1)", ("long", new string('n', 3000)));
			return db.Execute("""INSERT INTO [activity] (server, at, type, json) VALUES ('s001', @now, 'test', '{"seq":0,"at":5,"type":"test","name":"a\u0000b\\u0000","message":"Hello"}')""", ("now", Now));
		});
		database = Open(One);
		Assert.Contains(_said, l => l.Contains("1 of them were left out", StringComparison.Ordinal));
		Assert.Equal(new string('n', Tables.LongestName), Assert.Single(database.FindPlayers("s001", null, 10)).Name);
		Assert.Equal("ab\\u0000", Assert.Single(database.FindActivity(new ActivityFilter("s001", Search: "hello"))).Name);
	}

	// Two panels

	[WithDatabaseServer]
	public void Two_panels_cannot_share_a_database()
	{
		var first = Open(One);
		Assert.Contains("Every panel needs a database of its own", Refused(One), StringComparison.Ordinal);
		Assert.StartsWith("Another panel is using the database", Assert.Single(_said), StringComparison.Ordinal);
		Assert.Contains("Every panel needs", Refused(Two, One), StringComparison.Ordinal);
		first.SetSetting("still", "here");
		first.Release();
		Assert.Equal("here", Open(One).GetSetting("still"));
	}

	[WithDatabaseServer]
	public async Task A_panel_that_was_cut_off_goes_on_unless_another_one_was_there()
	{
		using var cable = new Cable(_one.Value.Address);
		var far = Open(DatabaseAddress.Parse(cable.Address));
		far.SetSetting("one", "1");
		cable.Cut();
		Assert.Throws<DatabaseException>(() => far.SetSetting("two", "2"));
		Assert.Null(far.GetSetting("two")); // What wasn't saved doesn't count.
		cable.Mend();
		async Task<bool> WorksAgainAsync()
		{
			for (var i = 0; i < 70; i++)
			{
				try
				{
					far.SetSetting("two", Guid.NewGuid().ToString());
					return true;
				}
				catch (DatabaseException) { await Task.Delay(100); }
			}
			return false;
		}
		Assert.True(await WorksAgainAsync());

		// Now another one comes in between. The first one can't know what that changed.
		cable.Cut();
		Assert.Throws<DatabaseException>(() => far.SetSetting("two", "x"));
		var near = Open(One);
		near.SetSetting("three", "3");
		cable.Mend();
		Assert.False(await WorksAgainAsync());
		near.Release();
		Assert.False(await WorksAgainAsync());
		Assert.DoesNotContain(TestDatabase.Rows(One), r => r.Contains("two | x", StringComparison.Ordinal));
	}

	// The address

	private DatabaseAddress? Chosen(params (string Key, string Value)[] options) =>
		DatabaseAddress.Chosen(new ConfigurationBuilder().AddInMemoryCollection(options.ToDictionary(o => o.Key, o => (string?)o.Value)).Build(), _folder);

	[Fact]
	public void The_address_comes_from_an_option_or_a_file()
	{
		Assert.Null(Chosen());
		File.WriteAllText(FileOf("database.txt"), "\n  mysql://a:b@file.example.com/panel  \nmore\n");
		Assert.Equal((DatabaseKind.MySql, "file.example.com"), (Chosen()!.Kind, Chosen()!.Place));
		var chosen = Chosen(("Database", "postgres://a:b@option.example.com/panel"), ("DatabasePassword", "p@ss:/?#%"))!;
		Assert.Equal("option.example.com", chosen.Place);
		Assert.Contains("Password=\"p@ss:/?#%\"", chosen.Connection.Replace("Password=p@ss:/?#%", "Password=\"p@ss:/?#%\""), StringComparison.Ordinal);
		Assert.DoesNotContain("p@ss", chosen.ToString(), StringComparison.Ordinal);
		File.WriteAllText(FileOf("database.txt"), "\n\n");
		Assert.Null(Chosen());
	}

	[Theory]
	[InlineData("db.example.com")]
	[InlineData("http://user:hunter2@db.example.com/panel")]
	[InlineData("postgres://user:hunter2@db.example.com")]
	[InlineData("postgres://user:hunter2@db.example.com/one/two")]
	[InlineData("postgres://user:hunter2@#db.example.com/panel")]
	[InlineData("postgres://user:hunter2@db.example.com/panel?sslmode=perhaps")]
	[InlineData("mysql://user:hunter2@db.example.com/panel?nonsense=1")]
	[InlineData("mysql://user:hunter2@db.example.com:port/panel")]
	public void An_address_that_cannot_be_read_is_never_repeated(string address) =>
		Assert.DoesNotContain("hunter2", Assert.Throws<DatabaseRefusedException>(() => DatabaseAddress.Parse(address)).Message, StringComparison.Ordinal);

	[Theory]
	[InlineData("postgres://u:p@localhost/x", false)]
	[InlineData("postgres://u:p@[::1]:5433/x", false)]
	[InlineData("postgres://u:p@db/x", false)]
	[InlineData("mysql://u:p@192.168.1.5/x", false)]
	[InlineData("mysql://u:p@172.20.0.5/x", false)]
	[InlineData("mysql://u:p@172.40.0.5/x", true)]
	[InlineData("postgres://u:p@db.example.com/x", true)]
	[InlineData("postgresql://u:p@db.example.com/x?sslmode=require", true)]
	[InlineData("postgres://u:p@db.example.com/x?sslmode=verify-full", false)]
	[InlineData("mariadb://u:p@db.example.com/x?ssl-mode=VERIFY_IDENTITY", false)]
	public void An_unchecked_way_through_other_networks_is_noticed(string address, bool isExposed) => Assert.Equal(isExposed, DatabaseAddress.Parse(address).IsExposed);

	[Fact]
	public void The_same_database_is_the_same_whoever_uses_it()
	{
		Assert.Equal(DatabaseAddress.Parse("postgres://a:b@DB.example.com/panel").Name, DatabaseAddress.Parse("postgresql://c:d@db.example.com:5432/panel?sslmode=require").Name);
		Assert.NotEqual(DatabaseAddress.Parse("mysql://a:b@db.example.com/panel").Name, DatabaseAddress.Parse("mysql://a:b@db.example.com/other").Name);
	}
}
