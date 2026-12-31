using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>What helps an owner when something went wrong: the copies of the panel's data, its log file, and the details for a report.</summary>
public sealed class MaintenanceTests : IDisposable
{
	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private string Data => Path.Combine(_panel.Folder, "panel");
	private string Copies => Path.Combine(Data, "backups", "panel");
	private string LogFile => Path.Combine(Data, "logs", "panel.log");

	private string[] AllCopies() => Directory.Exists(Copies) ? [.. Directory.GetFiles(Copies).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)] : [];

	private static async Task<JsonElement> DatabaseAsync(HttpClient browser) => (await browser.GetFromJsonAsync<JsonElement>("/api/panel")).GetProperty("database");

	[Fact]
	public async Task The_panel_copies_its_own_data_every_day_and_keeps_a_week()
	{
		var browser = await _panel.SetUpAsync();
		if (!TestDatabase.IsFile)
		{
			await Task.Delay(500);
			Assert.Empty(AllCopies());
			Assert.Equal(JsonValueKind.Null, (await DatabaseAsync(browser)).GetProperty("copies").ValueKind);
			return;
		}
		await Eventually(() => AllCopies().Length == 1);
		await Task.Delay(300);
		Assert.Single(AllCopies());
		(await browser.PostAsJsonAsync("/api/panel/owners", new { steamId = Owner, name = "Olive" })).EnsureSuccessStatusCode();

		for (var day = 1; day <= 9; day++)
		{
			var before = AllCopies()[^1];
			_panel.Clock.MoveTo(DateTimeOffset.UtcNow.AddDays(day).AddMinutes(day));
			await Eventually(() => AllCopies()[^1] is var last && last != before && last.EndsWith(".zip", StringComparison.Ordinal));
			await DatabaseAsync(browser); // So that it stays signed in.
		}
		await Eventually(() => AllCopies().Length == PanelCopies.Most);
		var copies = (await DatabaseAsync(browser)).GetProperty("copies");
		Assert.Equal(Copies, copies.GetProperty("folder").GetString());
		var now = _panel.Clock.GetUtcNow().ToUnixTimeSeconds();
		Assert.InRange(copies.GetProperty("last").GetInt64(), now - 60, now + 2); // The clock of a virtual computer such as WSL can step back a little.

		// One can take the place of the panel's file. It has everything except the keys to saved passwords.
		using var zip = ZipFile.OpenRead(Path.Combine(Copies, AllCopies()[^1]));
		var file = Path.Combine(_panel.Folder, "copy.db");
		Assert.Equal("boxkeeper.db", Assert.Single(zip.Entries).FullName);
		zip.Entries[0].ExtractToFile(file);
		var copy = new DatabaseOpening(Directory.CreateDirectory(Path.Combine(_panel.Folder, "elsewhere")).FullName, _ => { }).Open(DatabaseAddress.OfFile(file));
		Assert.Equal("Olive", new Owners(copy).NameOf(Owner));
		copy.Release();
		SqliteConnection.ClearAllPools();
		if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Copies));
	}

	[Fact]
	public async Task It_leaves_a_disk_alone_that_is_nearly_full()
	{
		if (!TestDatabase.IsFile) return;
		await _panel.SetUpAsync();
		long? free = 1_000_000;
		var folder = Path.Combine(_panel.Folder, "other");
		var copies = new PanelCopies(folder, _panel.Services.GetRequiredService<Database>(), NullLogger<PanelCopies>.Instance) { Free = _ => free };
		var now = DateTimeOffset.UtcNow;
		copies.Look(now);
		Assert.Equal("The disk is nearly full.", copies.Problem?.ToString());
		Assert.Null(copies.Last);

		// It tries again in an hour, not at once.
		free = null;
		copies.Look(now.AddMinutes(5));
		Assert.Null(copies.Last);
		copies.Look(now.AddMinutes(61));
		Assert.NotNull(copies.Last);
		Assert.Null(copies.Problem);
		Assert.Single(Directory.GetFiles(copies.Folder));
	}

	[Fact]
	public async Task The_log_is_in_a_file_too_but_not_the_setup_code()
	{
		_ = _panel.Server;
		var code = _panel.Services.GetRequiredService<SetupCode>().Value;
		await Eventually(() => _panel.Log.Contains(code));
		await _panel.SetUpAsync();
		_panel.Services.GetRequiredService<ILogger<MaintenanceTests>>().LogWarning(new InvalidOperationException("It broke."), "Something {What}.", "went wrong");
		var text = await File.ReadAllTextAsync(LogFile);
		Assert.Contains(" warn Boxkeeper.Panel.Tests.MaintenanceTests: Something went wrong.\n\tSystem.InvalidOperationException: It broke.", text);
		Assert.DoesNotContain(code, text);
	}

	[Fact]
	public void The_log_never_gets_big()
	{
		var folder = Path.Combine(_panel.Folder, "log");
		var log = new FileLog(folder) { Longest = 1000 };
		for (var i = 0; i < 200; i++) log.Write(i % 2 == 0 ? LogLevel.Information : LogLevel.Error, "Test", $"Number {i} " + new string('x', 80));
		var files = new DirectoryInfo(Path.Combine(folder, "logs")).GetFiles();
		Assert.Equal(5, files.Length);
		Assert.All(files, f => Assert.InRange(f.Length, 1, 1200));

		// The newest are in the first file, and the problems go on in the one before it.
		Assert.Contains("Number 199 ", File.ReadAllText(Path.Combine(folder, "logs", "panel.log")));
		Assert.Equal(["199", "197", "195"], log.LastProblems(3).AsEnumerable().Reverse().Select(p => p.Split("Number ")[1].Split(' ')[0]));
	}

	[Fact]
	public async Task A_report_says_what_is_wrong_and_not_who_has_the_problem()
	{
		using var panel = new PanelFixture { PublicUrl = "https://panel.olives-place.example" };
		using var browser = await panel.SetUpAsync();
		(await browser.PostAsJsonAsync("/api/panel/owners", new { steamId = Owner, name = "Olive Oyl" })).EnsureSuccessStatusCode();
		var log = panel.Services.GetRequiredService<ILogger<MaintenanceTests>>();
		var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		log.LogInformation("This isn't a problem.");
		log.LogError(new IOException($"No access to {Path.Combine(panel.ServerFolder, "data")} and {Path.Combine(home, "things")} and {Path.Combine(panel.Folder, "panel", "x")}."),
			"Olive Oyl, {Id}, STEAM_0:1:12345 and [U:1:24691] from 203.0.113.7, 2001:db8::7 and 127.0.0.1 at 15:31:02 with version 10.0.1", Player);
		log.LogWarning("Asked https://discord.com/api/webhooks/123/secret-token, postgres://me:hunter2@db.example.org/x, https://panel.olives-place.example/a and (db.example.org:5432).");
		log.LogWarning("Lost {Server} in panel.olives-place.example.", panel.Game.Config.Name);

		var report = (await browser.GetFromJsonAsync<JsonElement>("/api/panel/report")).GetProperty("text").GetString()!;
		Assert.StartsWith("Boxkeeper ", report);
		Assert.Contains("- s001: on this computer, Sandbox, online, addon ", report);
		Assert.Contains("[name], [Steam ID], [Steam ID] and [Steam ID] from [IP], [IP] and 127.0.0.1 at 15:31:02 with version 10.0.1", report);
		Assert.Contains($"No access to [s001]{Path.DirectorySeparatorChar}data and ~{Path.DirectorySeparatorChar}things and [data]{Path.DirectorySeparatorChar}x.", report);
		Assert.Contains("Asked https://discord.com/… [address] [address] and ([address]:5432).", report);
		Assert.Contains("Lost [s001] in [address].", report);
		foreach (var secret in new[] { "Olive", "olives", Player, Owner, "203.0", "2001:", "hunter2", "secret-token", "example.org", home, panel.Folder, panel.Game.Config.Name, "This isn't" }) Assert.DoesNotContain(secret, report);

		using var admin = await panel.SteamBrowserAsync(Admin);
		Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/panel/report")).StatusCode);
	}
}
