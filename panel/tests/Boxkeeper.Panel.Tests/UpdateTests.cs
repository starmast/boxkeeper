using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using Boxkeeper.Panel.Updates;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>New versions of the panel itself.</summary>
public sealed class UpdateTests : IDisposable
{
	private const string Releases = "https://github.com/someone/boxkeeper/releases/";
	private static readonly string System = OperatingSystem.IsWindows() ? "windows.zip" : "linux.tar.gz";

	private readonly PanelFixture _panel = new() { Updates = "someone/boxkeeper" };

	public void Dispose() => _panel.Dispose();

	private string Data => Path.Combine(_panel.Folder, "panel");
	private string Programs => Path.Combine(Data, "program");

	private static async Task<JsonElement> StateAsync(HttpClient browser) => await browser.GetFromJsonAsync<JsonElement>("/api/panel/update");

	private Database Database => _panel.Services.GetRequiredService<Database>();

	/// <summary>Puts a version on the pretend GitHub.</summary>
	private void Publish(string version, string program = "the program", bool isDamaged = false)
	{
		var name = OperatingSystem.IsWindows() ? "Boxkeeper.exe" : "boxkeeper";
		using var packed = new MemoryStream();
		if (OperatingSystem.IsWindows())
		{
			using var zip = new ZipArchive(packed, ZipArchiveMode.Create, leaveOpen: true);
			using var entry = zip.CreateEntry("boxkeeper/" + name).Open();
			entry.Write(Encoding.UTF8.GetBytes(program));
		}
		else
		{
			using var plain = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true);
			using var tar = new TarWriter(plain);
			tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "boxkeeper/" + name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(program)), Mode = (UnixFileMode)0b111_101_101 });
		}
		var file = packed.ToArray();
		var hash = Convert.ToHexStringLower(SHA256.HashData(file));
		if (isDamaged) file[^1] ^= 1;
		_panel.Internet.Files[$"{Releases}latest/download/SHA256SUMS"] = Encoding.UTF8.GetBytes($"{new string('0', 64)}  boxkeeper-{version}-addon-sandbox.zip\n{hash}  boxkeeper-{version}-{System}\n");
		_panel.Internet.Files[$"{Releases}download/v{version}/boxkeeper-{version}-{System}"] = file;
	}

	[Fact]
	public async Task The_owner_hears_of_a_new_version_and_installs_it()
	{
		Publish("99.1.0");
		var browser = await _panel.SetUpAsync();
		await Eventually(() => StateAsync(browser).Result.GetProperty("isNew").GetBoolean());
		Assert.Equal(Releases + "tag/v99.1.0", (await StateAsync(browser)).GetProperty("notes").GetString());
		Assert.Equal("99.1.0", (await browser.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("update").GetString());

		// Only the owner of the panel, because the panel runs with their account.
		var admin = await _panel.SteamBrowserAsync(Admin);
		Assert.Equal(JsonValueKind.Null, (await admin.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("update").ValueKind);
		Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync("/api/panel/update", null)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/panel/update")).StatusCode);

		// The panel runs this one, so it has to come back afterwards.
		_panel.Addon.Dispose();
		await Eventually(() => _panel.Game.Status == ServerStatus.Offline);
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		Assert.Equal(1, (await StateAsync(browser)).GetProperty("servers").GetArrayLength());

		Assert.Equal(HttpStatusCode.Accepted, (await browser.PostAsync("/api/panel/update", null)).StatusCode);
		Assert.Equal(HttpStatusCode.Conflict, (await browser.PostAsync("/api/panel/update", null)).StatusCode);
		await Eventually(() => _panel.Restarted, 20);
		var program = Path.Combine(Programs, "99.1.0", "boxkeeper", OperatingSystem.IsWindows() ? "Boxkeeper.exe" : "boxkeeper");
		Assert.Equal("the program", File.ReadAllText(program));
		if (!OperatingSystem.IsWindows()) Assert.True(File.GetUnixFileMode(program).HasFlag(UnixFileMode.UserExecute));
		Assert.Equal(["99.1.0"], Directory.GetFileSystemEntries(Programs).Select(Path.GetFileName));
		Assert.Equal("99.1.0", new Versions(Data).Newest()?.Version.ToString());
		Assert.Equal("s001", Database.GetSetting("servers.next-start"));

		// The copy knows about the restart too, so that going back to it brings the servers back. In a database server, the older version goes on with what is there.
		var copy = Path.Combine(Data, "before-update.db");
		if (TestDatabase.IsFile) Assert.Equal("s001", TestDatabase.Open(copy).GetSetting("servers.next-start"));
		else Assert.False(File.Exists(copy));

		var log = await browser.GetFromJsonAsync<JsonElement>(One + "/activity?search=told+everyone");
		Assert.Contains("restarting for an update", log[0].GetProperty("message").GetString(), StringComparison.Ordinal);

		// The launcher does this when the new version doesn't start. Then the old one tells the owner.
		Versions.MarkFailed(new Versions(Data).Newest()!);
		await using var again = await _panel.RestartAsync();
		var same = _panel.Browser(again);
		(await same.PostAsJsonAsync("/api/login", new { password = Password })).EnsureSuccessStatusCode();
		Assert.Contains("99.1.0 didn't start", (await StateAsync(same)).GetProperty("problem").GetString(), StringComparison.Ordinal);
		var server = again.Services.GetRequiredService<ServerList>().All[0];
		await Eventually(() => server.Game.Power!.IsRunning && server.Game.Status == ServerStatus.Online);
		await Eventually(() => again.Services.GetRequiredService<Database>().GetSetting("servers.next-start") is null);
		await server.Control.StopAsync(null);
	}

	[Fact]
	public void The_copy_from_before_an_update_does_not_stay_for_good()
	{
		Directory.CreateDirectory(Data);
		var versions = new Versions(Data);
		versions.DeleteOldCopy(DateTimeOffset.UtcNow); // There is none yet.
		File.WriteAllText(versions.DatabaseCopy, "a copy");
		versions.DeleteOldCopy(DateTimeOffset.UtcNow.AddDays(29));
		Assert.True(File.Exists(versions.DatabaseCopy));
		versions.DeleteOldCopy(DateTimeOffset.UtcNow.AddDays(31));
		Assert.False(File.Exists(versions.DatabaseCopy));
	}

	[Fact]
	public async Task A_damaged_download_changes_nothing()
	{
		Publish("99.1.0", isDamaged: true);
		var browser = await _panel.SetUpAsync();
		(await browser.PostAsync("/api/panel/update", null)).EnsureSuccessStatusCode();
		await Eventually(() => StateAsync(browser).Result.GetProperty("problem").GetString()?.Contains("damaged", StringComparison.Ordinal) == true);
		Assert.Empty(Directory.GetFileSystemEntries(Programs));
		Assert.False(_panel.Restarted);
		Assert.Null(Database.GetSetting("update.pending"));

		// Trying again works, once the right one is there. The panel says what went wrong a moment before it is ready for that.
		await Eventually(() => StateAsync(browser).Result.GetProperty("busy").ValueKind == JsonValueKind.Null);
		Publish("99.1.0");
		(await browser.PostAsync("/api/panel/update", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Restarted);
	}

	[Fact]
	public async Task Nothing_happens_without_a_newer_version()
	{
		var browser = await _panel.SetUpAsync();
		var none = await browser.PostAsync("/api/panel/update/look", null);
		Assert.Equal(HttpStatusCode.Conflict, none.StatusCode);
		Assert.Contains("no releases", await MessageOf(none), StringComparison.Ordinal);

		Publish(Versions.Own.ToString());
		(await browser.PostAsync("/api/panel/update/look", null)).EnsureSuccessStatusCode();
		Assert.False((await StateAsync(browser)).GetProperty("isNew").GetBoolean());
		(await browser.PostAsync("/api/panel/update", null)).EnsureSuccessStatusCode();
		await Eventually(() => StateAsync(browser).Result.GetProperty("problem").GetString()?.Contains("already the newest", StringComparison.Ordinal) == true);
		Assert.False(_panel.Restarted);
	}

	[Fact]
	public async Task Can_install_by_itself_but_not_while_people_are_playing()
	{
		Publish("99.1.0");
		var browser = await _panel.SetUpAsync(addonRunning: false);
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync("/api/panel/update/mode", new { mode = "sometimes" })).StatusCode);
		(await browser.PostAsJsonAsync("/api/panel/update/mode", new { mode = "install" })).EnsureSuccessStatusCode();
		await Task.Delay(1500);
		Assert.False(_panel.Restarted);

		(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { Extra = "+empty" });
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Restarted, 20);
	}

	/// <summary>Lets the next download of a version begin, but only finish when the test says so.</summary>
	private (Task Began, Action Finish) Hold(string version)
	{
		var (began, finish) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
		_panel.Internet.Before[$"{Releases}download/v{version}/boxkeeper-{version}-{System}"] = () =>
		{
			began.SetResult();
			return finish.Task;
		};
		return (began.Task, finish.SetResult);
	}

	/// <summary>The panel put off an update that it had begun by itself. The owner doesn't have to know, and the next start doesn't use the new version yet.</summary>
	private async Task IsPutOffAsync(HttpClient browser)
	{
		await Eventually(() => StateAsync(browser).Result.GetProperty("busy").ValueKind == JsonValueKind.Null);
		Assert.False(_panel.Restarted);
		Assert.Equal(JsonValueKind.Null, (await StateAsync(browser)).GetProperty("problem").ValueKind);
		Assert.DoesNotContain(Database.FindActivity(new ActivityFilter(Database.PanelItself)), a => a.Type == "panel.problem");
		Assert.Null(new Versions(Data).Newest());
		Assert.Null(Database.GetSetting("update.pending"));
	}

	[Fact]
	public async Task Waits_by_itself_for_a_server_that_got_busy_during_the_download()
	{
		Publish("99.1.0");
		var browser = await _panel.SetUpAsync(addonRunning: false);
		var (began, finish) = Hold("99.1.0");
		(await browser.PostAsJsonAsync("/api/panel/update/mode", new { mode = "install" })).EnsureSuccessStatusCode();
		await began.WaitAsync(TimeSpan.FromSeconds(10));

		var done = new TaskCompletionSource();
		Assert.Null(_panel.First.Control.Begin($"Backing up", _ => done.Task));
		finish();
		await IsPutOffAsync(browser);

		done.SetResult();
		await Eventually(() => _panel.Restarted); // On the same day.
	}

	[Fact]
	public async Task Waits_by_itself_for_people_who_came_during_the_download()
	{
		Publish("99.1.0");
		var browser = await _panel.SetUpAsync(addonRunning: false);
		var (began, finish) = Hold("99.1.0");
		(await browser.PostAsJsonAsync("/api/panel/update/mode", new { mode = "install" })).EnsureSuccessStatusCode();
		await began.WaitAsync(TimeSpan.FromSeconds(10));

		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online && _panel.Game.Snapshot!.Players.Count > 0 && _panel.First.Control.Busy is null);
		finish();
		await IsPutOffAsync(browser);
		await Task.Delay(1000);
		Assert.False(_panel.Restarted);

		(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Restarted);
	}

	/// <summary>Someone who asked for the update has to hear why it didn't happen. The new version isn't used at the next start, because there is no copy of the data for it.</summary>
	[Fact]
	public async Task An_update_that_was_stopped_leaves_nothing_behind()
	{
		Publish("99.1.0");
		var browser = await _panel.SetUpAsync(addonRunning: false);
		var (began, finish) = Hold("99.1.0");
		(await browser.PostAsync("/api/panel/update", null)).EnsureSuccessStatusCode();
		await began.WaitAsync(TimeSpan.FromSeconds(10));
		var done = new TaskCompletionSource();
		Assert.Null(_panel.First.Control.Begin($"Backing up", _ => done.Task));
		finish();
		await Eventually(() => StateAsync(browser).Result.GetProperty("problem").GetString()?.Contains("Backing up", StringComparison.Ordinal) == true);
		Assert.Null(new Versions(Data).Newest());
		Assert.Empty(Directory.GetFileSystemEntries(Programs));
		done.SetResult();
	}

	[Fact]
	public async Task Waits_until_a_server_is_done()
	{
		Publish("99.1.0");
		var browser = await _panel.SetUpAsync();
		var done = new TaskCompletionSource();
		Assert.Null(_panel.First.Control.Begin($"Backing up", _ => done.Task));
		var refused = await browser.PostAsync("/api/panel/update", null);
		Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
		Assert.Contains("Backing up", await MessageOf(refused), StringComparison.Ordinal);
		done.SetResult();
	}

	[Fact]
	public async Task Writes_down_who_updated_it()
	{
		await _panel.SetUpAsync();
		Database.SetSetting("update.pending", JsonSerializer.Serialize(new { from = "0.0.1", to = Versions.Own.ToString(), by = new Actor("user", Owner, "Olive") }, ProtocolJson.Options));
		await using var again = await _panel.RestartAsync();
		again.CreateClient().Dispose();
		Assert.Contains(again.Services.GetRequiredService<Database>().FindActivity(new ActivityFilter(Database.PanelItself)), a => a.Message == $"Olive updated Boxkeeper from 0.0.1 to {Versions.Own}.");
	}

	[Theory]
	[InlineData(null, null, null)]
	[InlineData(null, "someone/boxkeeper", "https://github.com/someone/boxkeeper")]
	[InlineData("other/fork", "someone/boxkeeper", "https://github.com/other/fork")]
	[InlineData("off", "someone/boxkeeper", null)]
	[InlineData("https://mirror.example.com/boxkeeper/", null, "https://mirror.example.com/boxkeeper")]
	[InlineData("http://127.0.0.1:8000/x", null, "http://127.0.0.1:8000/x")]
	[InlineData("http://mirror.example.com/boxkeeper", null, null)] // Anyone on the way could change it.
	[InlineData("../../x", null, null)]
	public void Knows_where_to_look(string? option, string? builtIn, string? expected)
	{
		var source = ReleaseSource.Find(option, builtIn);
		Assert.Equal(expected, source.Address);
		Assert.Equal(expected is null, source.Problem is not null);
	}

	// The launcher, with pretend versions of the panel. Those are scripts, which Windows can't start as a program. There, tools/try-update.sh
	// checks it with the real thing.

	/// <summary>A folder of downloaded versions, and what each of them does.</summary>
	private string Downloaded(params (string Version, string Does)[] versions)
	{
		var data = Path.Combine(_panel.Folder, "launched");
		foreach (var (version, does) in versions)
		{
			var folder = Directory.CreateDirectory(Path.Combine(data, "program", version, "boxkeeper")).FullName;
			foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "sbox-server*").Append(Path.Combine(AppContext.BaseDirectory, "Boxkeeper.Panel.dll")))
				File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
			File.WriteAllText(Path.Combine(folder, "does"), does);
			if (OperatingSystem.IsWindows()) continue;
			var program = Path.Combine(folder, "boxkeeper");
			File.WriteAllText(program, "#!/bin/sh\nexec dotnet \"$(dirname \"$0\")/sbox-server.dll\" \"$@\"\n");
			File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
		return data;
	}

	private static string[] Log(string data) => File.Exists(Path.Combine(data, "program", "log.txt")) ? File.ReadAllLines(Path.Combine(data, "program", "log.txt")) : [];

	[Theory]
	[InlineData("crash")]
	[InlineData("hang")]
	public async Task The_version_before_comes_back_when_a_new_one_doesnt_start(string trouble)
	{
		if (OperatingSystem.IsWindows()) return;
		var data = Downloaded(("98.0.0", "work"), ("99.0.0", trouble));
		File.WriteAllText(Path.Combine(data, "boxkeeper.db"), "changed by the new version");
		File.WriteAllText(Path.Combine(data, "boxkeeper.db-wal"), "changed");
		File.WriteAllText(Path.Combine(data, "before-update.db"), "before");
		var launcher = new Launcher(new Versions(data), data, ["--Url", "http://127.0.0.1:1"], TimeSpan.FromSeconds(3));
		_ = launcher.RunAsync(isRestart: true);
		await Eventually(() => File.Exists(Path.Combine(data, "program", "98.0.0", "works")), 20);

		var rest = $" --Url http://127.0.0.1:1 --Data {data} --OpenBrowser false --ResetPassword false";
		Assert.Equal(["99.0.0" + rest, "98.0.0" + rest], Log(data));
		Assert.Equal("before", File.ReadAllText(Path.Combine(data, "boxkeeper.db")));
		Assert.False(File.Exists(Path.Combine(data, "boxkeeper.db-wal")));
		Assert.Equal("98.0.0", new Versions(data).Newest()?.Version.ToString());
		Assert.True(new Versions(data).HasFailed(new Version(99, 0, 0)));
		launcher.Stop();
	}

	[Fact]
	public async Task Starts_again_when_asked_and_stops_properly()
	{
		if (OperatingSystem.IsWindows()) return;
		var data = Downloaded(("98.0.0", "work"), ("99.0.0", "again"));
		var launcher = new Launcher(new Versions(data), data, ["--ResetPassword", "true"]);
		var running = launcher.RunAsync(isRestart: false);
		await Eventually(() => Log(data).Length == 2, 20);

		// The password is only forgotten once.
		Assert.Equal([$"99.0.0 --ResetPassword true --Data {data}", $"99.0.0 --ResetPassword true --Data {data} --OpenBrowser false --ResetPassword false"], Log(data));
		Assert.False(running.IsCompleted);

		// So that a later version knows which program the owner starts.
		Assert.Equal($"{Environment.ProcessPath} {Versions.Own}", File.ReadAllText(Path.Combine(data, "program", "99.0.0", "launcher")));
		launcher.Stop();
		Assert.Equal(5, await running.WaitAsync(TimeSpan.FromSeconds(10))); // It had time to close by itself.
	}

	[Fact]
	public void Only_uses_newer_versions_that_are_complete()
	{
		var data = Downloaded(("0.0.1", "work"));
		Directory.CreateDirectory(Path.Combine(data, "program", "99.0.0")); // Without a program in it.
		Directory.CreateDirectory(Path.Combine(data, "program", "99.0.0.new", "boxkeeper"));
		var versions = new Versions(data);
		Assert.Null(versions.Newest());
		versions.Confirm();
		Assert.False(Directory.Exists(Path.Combine(data, "program", "0.0.1")));
	}
}
