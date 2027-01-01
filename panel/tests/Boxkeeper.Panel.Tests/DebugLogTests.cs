using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Boxkeeper.Panel.Api;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>The one file with all logs that an owner can add to a bug report, and that nobody is named in it.</summary>
public sealed class DebugLogTests : IDisposable
{
	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private string Data => Path.Combine(_panel.Folder, "panel");

	/// <summary>What a real server writes, with people in it that the panel knows, and one that only the log itself names.</summary>
	private const string ServerLog =
		"2026/12/31 21:00:57.8487\t[Console] Welcome to the s&box Dedicated server (26.12.26)\t\n" +
		"2026/12/31 21:00:57.8731\t[Runtime] .NET 11.0.1, from {folder}/bin/dotnet, home /home/oyl/.steam and C:\\Users\\Oyl\\AppData\t\n" +
		"2026/12/31 21:01:03.4721\t[Generic] No Steam game server token. Create one at https://steamcommunity.com/dev/managegameservers\t\n" +
		"2026/12/31 21:01:03.5341\t[Generic] CleanupSystem: Captured baseline with 384 objects.\t\n" +
		"2026/12/31 21:02:00.0001\t[Generic] Zed: the Great [76561197960265799] is connected\t\n" +
		"2026/12/31 21:02:01.0002\t[Generic] Zed: the Great [76561197960265799] joined in 12.3s\t\n" +
		"2026/12/31 21:02:02.0003\t[Generic] Zed: the Great: my address is Elm Street 5\t\n" +
		"2026/12/31 21:02:02.5003\t[Generic] Pat [76561197960265797] is connected\t\n" +
		"2026/12/31 21:02:03.0004\t[Generic] Pat: !pm Moe my password is swordfish\t\n" +
		"2026/12/31 21:02:04.0005\t[Generic] Server: hello there\t\n" +
		"2026/12/31 21:02:05.0006\t[Generic] Some addon says that Pat has 5 props, Patricia none\t\n" +
		"2026/12/31 21:02:06.0007\t[Generic] Kicked Zed: the Great [76561197960265799] - Kicked by Zoë 🎮\t\n" +
		"2026/12/31 21:02:07.0008\t[Generic] \"sv_password\" = \"openSesame\", peer 203.0.113.9:27015\t\n" +
		"Name                      Steam Id           State\n" +
		"Yan Tan                   76561197960265798  Connected\n" +
		"Uma Ito                   76561200000012345  Connected\n" +
		"2026/12/31 21:02:08.0009\t[Generic] Uma Ito [76561200000012345] is connected\t\n" +
		"2026/12/31 21:02:08.5009\t[Generic] Uma Ito: it is my new account\t\n" +
		"2026/12/31 21:02:09.0009\t[Generic] Yan Tan was here\t\n" +
		"2026/12/31 21:02:10.0010\t[Generic] System.NullReferenceException: Object reference not set, at Some.Addon.Tick()\t\n";

	/// <summary>None of this may be in the file.</summary>
	private string[] People => ["Zed", "Pat ", "Pat:", "Zoë", "Alex", "Yan", "Olive", "Ada", "Oyl", "oyl", "Elm Street", "swordfish", "hello there", "openSesame", "203.0", "7656119", "765612", "Uma", "new account", _panel.Folder, _panel.ServerFolder];

	private void WriteLogs()
	{
		var logs = Directory.CreateDirectory(Path.Combine(_panel.ServerFolder, "logs")).FullName;
		foreach (var (name, hours) in new[] { ("sbox-server.log", 0), ("sbox-server-2026-12-31.10.log", 1), ("sbox-server-2026-12-31.9.log", 2), ("sbox-server-2026-12-31.8.log", 3), ("sbox-server-2026-12-31.7.log", 4), ("sbox-server-2026-12-31.log", 5), ("sbox-server-2026-12-30.log", 6), ("other.txt", 0) })
		{
			File.WriteAllText(Path.Combine(logs, name), ServerLog.Replace("{folder}", _panel.ServerFolder) + $"This is {name}\n");
			File.SetLastWriteTimeUtc(Path.Combine(logs, name), DateTime.UtcNow.AddHours(-hours));
		}
		File.WriteAllText(Path.Combine(_panel.AddonFolder, "debug.txt"), "Boxkeeper's debug file\n- 21:03 Cannot access a member on null. (while tidying up)\n");
		File.WriteAllText(Path.Combine(_panel.ServerFolder, "crash.mdmp"), "memory");
	}

	private static Dictionary<string, string> Unpack(byte[] file)
	{
		using var zip = new ZipArchive(new MemoryStream(file));
		return zip.Entries.ToDictionary(e => e.FullName, e =>
		{
			using var reader = new StreamReader(e.Open());
			return reader.ReadToEnd();
		});
	}

	private void AssertNobodyIn(Dictionary<string, string> files)
	{
		foreach (var (name, text) in files)
			foreach (var secret in People) Assert.False(text.Contains(secret, StringComparison.Ordinal), $"\"{secret}\" is in {name}:\n{text}");
	}

	private static void AssertUseful(string log)
	{
		Assert.Contains("[Console] Welcome to the s&box Dedicated server (26.12.26)", log);
		Assert.Contains("https://steamcommunity.com/…", log);
		Assert.Contains("CleanupSystem: Captured baseline with 384 objects.", log);
		Assert.Contains("[Generic] [player] [Steam ID] joined in 12.3s", log);
		Assert.Contains("21:02:02.0003\t[Generic] [player]: (chat)", log);
		Assert.Contains("21:02:04.0005\t[Generic] [player]: (chat)", log);
		Assert.Contains("Some addon says that [player] has 5 props, Patricia none", log);
		Assert.Contains("Kicked [player] [Steam ID] - Kicked by [player]", log);
		Assert.Contains("[player] was here", log);
		Assert.Contains("System.NullReferenceException: Object reference not set, at Some.Addon.Tick()", log);
	}

	[Fact]
	public async Task One_file_has_everything_except_who_it_is_about()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		(await browser.PostAsJsonAsync("/api/panel/owners", new { steamId = Owner, name = "Olive" })).EnsureSuccessStatusCode();
		await browser.PostAsync(One + "/start", null);
		await Eventually(() => _panel.Game is { Status: ServerStatus.Online, Power.HearsConsole: true, Ranks: not null });
		WriteLogs();
		await browser.PostAsJsonAsync(One + "/console", new { command = "print 21:23:24 Generic  Alex: and this is my secret" });
		await browser.PostAsJsonAsync(One + "/console", new { command = "say another secret" });
		await browser.PostAsJsonAsync(One + "/console", new { command = "crash" });
		await Eventually(() => _panel.Game.Power!.StartedAt > _panel.Game.Power.StoppedAt);
		_panel.Services.GetRequiredService<ILogger<DebugLogTests>>().LogError(new IOException("No access"), "Olive couldn't open {Folder} for Alex", _panel.ServerFolder);

		var answer = await browser.GetAsync("/api/panel/debug");
		Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
		Assert.Matches(@"^boxkeeper-debug-\d{4}-\d\d-\d\d_\d\d-\d\d\.zip$", answer.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
		var files = Unpack(await answer.Content.ReadAsByteArrayAsync());
		AssertNobodyIn(files);

		Assert.Contains("look through the files before you post them", files["read-me.txt"]);
		Assert.StartsWith("Boxkeeper ", files["report.txt"]);
		Assert.Contains("[name] couldn't open [s001] for [player]", files["panel/panel.log"]);
		Assert.Contains("System.IO.IOException: No access", files["panel/panel.log"]);
		Assert.Contains("(while tidying up)", files["s001/debug.txt"]);
		Assert.Contains("[player]: (chat)", files["s001/console.txt"]);
		foreach (var text in files.Values) Assert.DoesNotMatch("this is my secret|another secret", text);

		// The newest ones, and the one that has the crash is among them.
		Assert.Equal(["s001/logs/sbox-server-2026-12-31.10.log", "s001/logs/sbox-server-2026-12-31.7.log", "s001/logs/sbox-server-2026-12-31.8.log", "s001/logs/sbox-server-2026-12-31.9.log", "s001/logs/sbox-server-2026-12-31.log", "s001/logs/sbox-server.log"],
			files.Keys.Where(k => k.StartsWith("s001/logs/", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
		AssertUseful(files["s001/logs/sbox-server.log"]);

		var about = files["s001/server.txt"];
		Assert.Contains("  panel.crash  The server stopped by itself (code 3).", about);
		Assert.Contains("crash.mdmp, 6 bytes. It isn't in here", about);
		Assert.Contains("- boxkeeper/debug.txt, ", about);
		Assert.Contains("Starts again after a crash: True", about);
		Assert.Matches(@"  player\.join \(from then on \d+ times\)\n", about);
	}

	[Fact]
	public async Task Only_the_owner_gets_it_and_it_can_be_about_one_server()
	{
		var browser = await _panel.SetUpAsync();
		using var admin = await _panel.SteamBrowserAsync(Admin);
		Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/panel/debug")).StatusCode);
		using var stranger = _panel.Browser();
		Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("/api/panel/debug")).StatusCode);
		Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/api/panel/debug?server=s999")).StatusCode);

		await _panel.Servers.AddAsync(new ServerConfig { Id = "", Folder = Path.Combine(_panel.Folder, "nothing"), Name = "Another place" });
		var one = Unpack(await browser.GetByteArrayAsync("/api/panel/debug?server=s001"));
		Assert.Contains("s001/server.txt", one.Keys);
		Assert.DoesNotContain(one.Keys, k => k.StartsWith("s002", StringComparison.Ordinal));

		// A server that has nothing yet doesn't stop the rest.
		var all = Unpack(await browser.GetByteArrayAsync("/api/panel/debug"));
		Assert.Contains("the server's logs: there are none", all["s002/server.txt"]);
		Assert.DoesNotContain(all.Values, t => t.Contains("Another place", StringComparison.Ordinal));
	}

	[Fact]
	public async Task Of_a_very_long_log_only_the_end_is_taken()
	{
		var browser = await _panel.SetUpAsync();
		WriteLogs();
		var line = "2026/12/31 21:02:04.0005\t[Generic] " + new string('x', 200) + "\t\n";
		File.WriteAllText(Path.Combine(_panel.ServerFolder, "logs", "sbox-server.log"), "The very first line\n" + string.Concat(Enumerable.Repeat(line, 20_000)) + "The very last line\n");
		var log = Unpack(await browser.GetByteArrayAsync("/api/panel/debug"))["s001/logs/sbox-server.log"];
		Assert.StartsWith("(Only the last 2 MB.)\n2026/12/31 21:02:04.0005\t[Generic] xxx", log);
		Assert.EndsWith("The very last line\n", log);
		Assert.InRange(log.Length, 1_900_000, 2_000_100);
	}

	/// <summary>With --DebugLogs, when the panel doesn't start any more.</summary>
	[Fact]
	public async Task It_can_be_made_without_the_panel()
	{
		using (var browser = await _panel.SetUpAsync())
		{
			(await browser.PostAsJsonAsync("/api/panel/owners", new { steamId = Owner, name = "Olive Oyl" })).EnsureSuccessStatusCode();
			await Eventually(() => _panel.Joins().Count == 1);
			WriteLogs();
			_panel.Services.GetRequiredService<ILogger<DebugLogTests>>().LogError("Olive Oyl couldn't open {Folder}", _panel.ServerFolder);
		}
		await _panel.Servers.StopAsync(default);
		_panel.Addon.Dispose();

		var path = await DebugLogs.WriteWithoutPanelAsync(Data, Path.Combine(Data, "backups"), null, new FileLog(Data));
		Assert.Equal(Data, Path.GetDirectoryName(path));
		var files = Unpack(await File.ReadAllBytesAsync(path));
		Assert.Contains("Made without the panel", files["report.txt"]);
		if (!TestDatabase.IsFile)
		{
			// The names are in the database server, so the owner has to know that they may still be in the file.
			Assert.Contains("names may still be in here", files["report.txt"]);
			return;
		}
		Assert.DoesNotContain("names may still be", files["report.txt"]);
		Assert.Contains("[name] couldn't open [s001]", files["panel/panel.log"]);
		Assert.Contains("(while tidying up)", files["s001/debug.txt"]);
		var log = files["s001/logs/sbox-server.log"];
		foreach (var secret in new[] { "Zed", "Pat ", "Pat:", "Yan", "Olive", "Elm Street", "swordfish", "openSesame", "203.0", "7656119", "765612", "Uma", "new account", _panel.ServerFolder }) Assert.DoesNotContain(secret, log);
	}

	[Fact]
	public async Task Without_any_data_it_still_has_the_panels_log()
	{
		var data = Directory.CreateDirectory(Path.Combine(_panel.Folder, "broken")).FullName;
		File.WriteAllText(Path.Combine(data, "boxkeeper.db"), "This isn't a database, it only looks like one by its name. It is long enough to have a header, but not the right one.");
		var log = new FileLog(data);
		log.Write(LogLevel.Critical, "Boxkeeper", "The panel crashed.", new InvalidOperationException("Something is broken"));
		log.Write(LogLevel.Error, "Boxkeeper", "The panel didn't start. Another panel is using the database on db.example.net. Access denied for user 'olive_db'.");
		var files = Unpack(await File.ReadAllBytesAsync(await DebugLogs.WriteWithoutPanelAsync(data, Path.Combine(data, "backups"), DatabaseAddress.Parse("mysql://olive_db:hunter22@db.example.net/boxkeeper"), log)));
		Assert.Contains("The panel's data couldn't be read, so names may still be in here", files["report.txt"]);
		Assert.Contains("Something is broken", files["report.txt"]);
		Assert.Contains("System.InvalidOperationException: Something is broken", files["panel/panel.log"]);
		Assert.Contains("Another panel is using the database on [address]. Access denied for user '[name]'.", files["panel/panel.log"]);
	}

	/// <summary>A page that breaks only shows that in the browser, which the person who can do something about it never sees.</summary>
	[Fact]
	public async Task Mistakes_in_the_pages_are_written_down()
	{
		var browser = await _panel.SetUpAsync();
		var mistake = new { message = "x is undefined", stack = "TypeError: x is undefined\n    at Vt (/assets/index-1.js:9:1234)", page = "#/s001/players" };
		for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsJsonAsync("/api/page-error", mistake)).StatusCode);
		for (var i = 0; i < 40; i++) await browser.PostAsJsonAsync("/api/page-error", new { message = "Mistake " + i });
		using var stranger = _panel.Browser();
		Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.PostAsJsonAsync("/api/page-error", mistake)).StatusCode);

		var log = File.ReadAllText(Path.Combine(Data, "logs", "panel.log"));
		Assert.Single(log.Split("The page #/s001/players made a mistake: x is undefined\n\tTypeError: x is undefined\n\t    at Vt (/assets/index-1.js:9:1234)")[1..]);
		Assert.Equal(20, log.Split(" made a mistake: ").Length - 1);
	}

	[Fact]
	public void Names_are_only_taken_out_where_they_are_names()
	{
		var hiding = new Hiding([(@"C:\Games\My server", "[s001]"), ("Bo's place", "[s001]"), ("db.example.org", "[address]")], ["Sam", "Sammy", "[TAG] Kim", "Error", "x", "José Ñ", "Kicker"], ["hunter22", "abc"]);
		Assert.Equal("[player] and [player], but not Samuel or a_Sam", hiding.Text("Sam and Sammy, but not Samuel or a_Sam"));
		Assert.Equal("[player], [player] and x: Error in System.Error, sam", hiding.Text("[TAG] Kim, José Ñ and x: Error in System.Error, sam"));
		Assert.Equal(@"[s001]\logs, [s001]/logs, [s001]\\logs of [s001]", hiding.Text(@"C:\Games\My server\logs, c:/games/my server/logs, C:\\Games\\My server\\logs of BO'S PLACE"));
		Assert.Equal("rcon_password = \"[secret]\", ApiKey: [secret], +some_token [secret] +map x, a token was missing", hiding.Text("rcon_password = \"swordfish\", ApiKey: 12-ab, +some_token 99x +map x, a token was missing"));
		Assert.Equal("facepunch.sandbox on Sandbox", new Hiding([("Sandbox", "[s001]"), ("root", "[name]")], [], []).Text("facepunch.sandbox on Sandbox"));
		Assert.Equal("[secret] and abc at [address]", hiding.Text("hunter22 and abc at db.example.org"));
		Assert.Equal(@"/home/[name]/x, C:\Users\[name]\y and D:/Users/[name]/z, but /home/runner/w", hiding.Text(@"/home/anna/x, C:\Users\Bob\y and D:/Users/Eve/z, but /home/runner/w"));
		Assert.Equal("Foo::Bar at 21:23:24.9091 on [IP] and [IP], version 1.2.3", hiding.Text("Foo::Bar at 21:23:24.9091 on 2001:db8::7 and 198.51.100.4, version 1.2.3"));

		Assert.Equal("at Vt ([address]/assets/index-1.js:9:12), https://github.com/… and [address]", hiding.Text("at Vt (https://panel.example.org/assets/index-1.js:9:12), https://github.com/someone/else and wss://panel.example.org/live?a=b"));

		// Even a very short name counts at the beginning of a chat message.
		Assert.Equal("21:23:24 Generic  [player]: (chat)\nNavMesh: Loaded\n> say (chat)\n> kick [player]", hiding.Log("21:23:24 Generic  x: where do you live\nNavMesh: Loaded\n> say welcome Sam\n> kick Sam"));
	}

	/// <summary>A server that thousands have played on, with logs as long as they get. How long that takes depends on the computer, so a few names show what is usual.</summary>
	[Fact]
	public void Many_names_in_long_logs_dont_take_long()
	{
		var log = string.Concat(Enumerable.Range(0, 100_000).Select(i => $"2026/12/31 21:02:04.0005\t[Generic] Something happened near Player{i:x} of clan {i % 50}, at {i}\t\n"));
		var (few, many) = (Hide(20), Hide(20_000));
		Assert.True(many < few * 5 + TimeSpan.FromSeconds(5), $"{log.Length / 1_000_000} MB took {many}, and {few} with a few names.");

		TimeSpan Hide(int names)
		{
			var hiding = new Hiding([("A server", "[s001]")], Enumerable.Range(0, names).Select(i => $"Player{i * 7919 % 100_003:x} of clan {i % 50}"), []);
			var clock = Stopwatch.StartNew();
			hiding.Learn(log);
			Assert.Contains("[player]", hiding.Log(log));
			return clock.Elapsed;
		}
	}

	[Fact]
	public void The_log_says_why_the_panel_crashed()
	{
		var data = Directory.CreateDirectory(Path.Combine(_panel.Folder, "crash")).FullName;
		var log = new FileLog(data);
		using (new CrashLog(log)) Forget();
		Assert.Contains("warn Boxkeeper: Something in the background went wrong.\n\tSystem.AggregateException: ", File.ReadAllText(Path.Combine(data, "logs", "panel.log")));

		static void Forget()
		{
			Lose();
			for (var i = 0; i < 10; i++)
			{
				GC.Collect();
				GC.WaitForPendingFinalizers();
			}
		}

		[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
		static void Lose() => ((IAsyncResult)Task.Run(() => throw new InvalidOperationException("Nobody looks at this"))).AsyncWaitHandle.WaitOne();
	}
}
