using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Servers;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>Reading the log files of a server in the panel, also those from before the last start.</summary>
public sealed class ServerLogTests : IDisposable
{
	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private string Logs => Directory.CreateDirectory(Path.Combine(_panel.ServerFolder, "logs")).FullName;

	private void Write(string name, string text, int hoursAgo = 0)
	{
		File.WriteAllText(Path.Combine(Logs, name), text);
		File.SetLastWriteTimeUtc(Path.Combine(Logs, name), DateTime.UtcNow.AddHours(-hoursAgo));
	}

	private static async Task<JsonElement> GetAsync(HttpClient browser, string address) => await browser.GetFromJsonAsync<JsonElement>(One + address);

	[Fact]
	public async Task The_newest_comes_first_and_secrets_are_hidden()
	{
		var browser = await _panel.SetUpAsync();
		Assert.Equal(0, (await GetAsync(browser, "/logs")).GetArrayLength());

		(await browser.PostAsJsonAsync(One + "/config", new { password = "openSesame" })).EnsureSuccessStatusCode();
		Write("sbox-server.log", "2026/12/31 21:02:02.5003\t[Generic] Pat 日本 🎮: hello\t\r\n2026/12/31 21:02:03.0004\t[Generic] Pat says openSesame\t\r\n\"sv_password\" = \"another\"\x1b[0m\r\n", 5);
		Write("sbox-server-2026-12-31.9.log", "nine", 2);
		Write("sbox-server-2026-12-31.10.log", "ten", 1);
		Write("notes.txt", "not a log");
		Directory.CreateDirectory(Path.Combine(Logs, "sbox-folder.log"));

		var list = await GetAsync(browser, "/logs");
		Assert.Equal(["sbox-server.log", "sbox-server-2026-12-31.10.log", "sbox-server-2026-12-31.9.log"], list.EnumerateArray().Select(l => l.GetProperty("name").GetString()));
		Assert.Equal(3, list[1].GetProperty("size").GetInt64());
		Assert.InRange(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - list[1].GetProperty("at").GetInt64(), 3590, 3700);

		const string Expected = "2026/12/31 21:02:02.5003\t[Generic] Pat 日本 🎮: hello\n2026/12/31 21:02:03.0004\t[Generic] Pat says •••\n\"sv_password\" = \"•••\"\n";
		var log = await GetAsync(browser, "/logs/sbox-server.log");
		Assert.Equal((Expected, false), (log.GetProperty("text").GetString(), log.GetProperty("isCut").GetBoolean()));
		var file = await browser.GetAsync(One + "/logs/sbox-server.log/file");
		Assert.Equal("sbox-server.log", file.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
		Assert.Equal(Expected, await file.Content.ReadAsStringAsync());
	}

	[Fact]
	public async Task Nothing_else_can_be_read_this_way()
	{
		var browser = await _panel.SetUpAsync();
		Write("sbox-server.log", "x");
		Write("notes.txt", "secret");
		File.WriteAllText(Path.Combine(_panel.ServerFolder, "sbox-other.log"), "secret");
		var isLinked = !OperatingSystem.IsWindows(); // Needs special rights there.
		if (isLinked) File.CreateSymbolicLink(Path.Combine(Logs, "sbox-link.log"), Path.Combine(_panel.ServerFolder, "sbox-other.log"));
		foreach (var name in new[] { "notes.txt", "sbox-gone.log", "sbox-link.log", "..%2Fsbox-other.log", "sbox%2F..%2F..%2Fsbox-other.log", "..%5Csbox-other.log", "SBOX-SERVER.LOG" })
			foreach (var end in new[] { "", "/file" })
			{
				var answer = await browser.GetAsync($"{One}/logs/{name}{end}");
				Assert.True(answer.StatusCode == HttpStatusCode.NotFound, $"{name}{end}: {answer.StatusCode}");
				Assert.DoesNotContain("secret", await answer.Content.ReadAsStringAsync());
			}
		Assert.Equal(1, (await GetAsync(browser, "/logs")).GetArrayLength());
	}

	/// <summary>The logs have in them what the console showed, such as chat. So they need the same right.</summary>
	[Fact]
	public async Task It_takes_the_right_to_use_the_console()
	{
		await _panel.SetUpAsync();
		Write("sbox-server.log", "x");
		using var admin = await _panel.SteamBrowserAsync(Admin);
		using var stranger = _panel.Browser();
		foreach (var address in new[] { "/logs", "/logs/sbox-server.log", "/logs/sbox-server.log/file" })
		{
			Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(One + address)).StatusCode);
			Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync(One + address)).StatusCode);
		}
	}

	[Fact]
	public async Task A_page_gets_the_end_of_a_long_log_and_the_file_has_more()
	{
		var browser = await _panel.SetUpAsync();
		var line = "2026/12/31 21:02:04.0005\t[Generic] " + new string('x', 200);
		Write("sbox-server.log", "The very first line\n" + string.Concat(Enumerable.Repeat(line + "\n", 30_000)) + "The very last line\n");
		var log = await GetAsync(browser, "/logs/sbox-server.log");
		var text = log.GetProperty("text").GetString()!;
		Assert.True(log.GetProperty("isCut").GetBoolean());
		Assert.StartsWith(line + "\n", text, StringComparison.Ordinal);
		Assert.EndsWith("The very last line\n", text, StringComparison.Ordinal);
		Assert.InRange(text.Length, 4_900_000, 5_000_000);
		var file = await browser.GetStringAsync(One + "/logs/sbox-server.log/file");
		Assert.StartsWith("The very first line\n", file, StringComparison.Ordinal);
		Assert.EndsWith("The very last line\n", file, StringComparison.Ordinal);
	}

	private sealed class Names(params string[] names) : IServerFiles
	{
		public Task<IReadOnlyList<ServerFile>> ListAsync(string folder, CancellationToken cancel) => Task.FromResult<IReadOnlyList<ServerFile>>([.. names.Select(n => new ServerFile(n, false, 1))]);
		public Task<byte[]?> ReadAsync(string path, CancellationToken cancel) => throw new NotSupportedException();
		public Task WriteAsync(string path, byte[] contents, CancellationToken cancel) => throw new NotSupportedException();
		public Task DeleteAsync(string path, CancellationToken cancel) => throw new NotSupportedException();
	}

	/// <summary>FTP doesn't say when a file changed.</summary>
	[Fact]
	public async Task Without_times_the_names_say_what_is_newest()
	{
		string[] expected = ["sbox-server.log", "sbox-server-2027-01-01.log", "sbox-server-2026-12-31.10.log", "sbox-server-2026-12-31.9.log", "sbox-server-2026-12-31.log", "sbox-server-2026-12-30.11.log"];
		Assert.Equal(expected, (await ServerLogs.ListAsync(new Names([.. expected.Order(StringComparer.Ordinal)]), default)).Select(f => f.Name));
	}
}
