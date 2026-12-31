using System.Text.Json;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Tests;

public class ProtocolTests
{
	private static string Samples
	{
		get
		{
			var folder = new DirectoryInfo(AppContext.BaseDirectory);
			while (!Directory.Exists(Path.Combine(folder!.FullName, "protocol", "samples"))) folder = folder.Parent;
			return Path.Combine(folder.FullName, "protocol", "samples");
		}
	}

	[Fact]
	public void Reads_the_shared_samples_the_same_way_as_the_addon()
	{
		using var index = JsonDocument.Parse(File.ReadAllText(Path.Combine(Samples, "index.json")));
		var samples = index.RootElement.GetProperty("samples").EnumerateArray().ToList();
		Assert.NotEmpty(samples);
		foreach (var sample in samples)
		{
			var file = sample.GetProperty("file").GetString()!;
			var contents = File.ReadAllBytes(Path.Combine(Samples, file));
			var version = Frame.VersionOf(contents) ?? Frame.Version;
			var got = version > Frame.Version ? "newer" : version < Frame.Version ? "older" : Frame.Decode(contents) is null ? "retry" : "readable";
			var expected = sample.GetProperty("expect").GetString()!;
			Assert.True(got == (expected is "accept" or "reject" or "expired" ? "readable" : expected), $"{file} gave {got}");
			if (got != "readable") Assert.Null(Frame.Decode(contents));
		}
	}

	/// <summary>The lists that older addons saved. A new panel can meet every one of them.</summary>
	[Fact]
	public void Reads_the_lists_of_every_version()
	{
		var versions = Directory.GetDirectories(Path.Combine(Samples, "..", "baselines"));
		Assert.NotEmpty(versions);
		foreach (var version in versions)
		{
			T List<T>(string name) => JsonSerializer.Deserialize<T>(Frame.Decode(File.ReadAllBytes(Path.Combine(version, name + ".msg")))!, ProtocolJson.Options)!;
			foreach (var name in new[] { "bans", "gags", "mutes", "jails" })
			{
				var list = List<PunishmentFile>(name);
				Assert.Equal(3, list.Entries.Count);
				Assert.All(list.Entries, e => Assert.Equal("Moe 日本 🎮", e.By!.Name));
				Assert.Contains(list.Entries, e => e is { From: "Second server", Locked: true });
				Assert.Single(list.Lifted!);
			}
			Assert.Contains(List<RankFile>("ranks").Users, u => u is { Rank: "admin", Until: > 0 });
			Assert.Equal(["ban", "warn", "note"], List<HistoryFile>("history").Entries.Select(e => e.Type));
			Assert.Equal(["open", "claimed", "closed"], List<ReportFile>("reports").Entries.Select(r => r.State));
			var settings = List<SettingsFile>("settings");
			Assert.True(settings is { Whitelist: true, WarningDays: 60, MenuKey: "F9" } && settings.Allowed.Count == 1 && settings.WarningRules.Count == 3);
		}
	}

	[Fact]
	public void Writes_exactly_what_the_samples_contain()
	{
		var file = File.ReadAllBytes(Path.Combine(Samples, "ban.msg"));
		var body = Frame.Decode(file)!;
		Assert.Equal(file, Frame.Encode(body));

		var command = JsonSerializer.Deserialize<Command>(body, ProtocolJson.Options)!;
		Assert.Equal("Zoë 日本 🎮", command.Args.Name);
		Assert.Equal(2880, command.Args.Minutes);
	}

	[Fact]
	public void Long_files_are_compressed()
	{
		var body = File.ReadAllText(Path.Combine(Samples, "long-but-plain.msg")).Split('\n', 2)[1];
		Assert.Equal(body, Frame.Decode(File.ReadAllBytes(Path.Combine(Samples, "packed.msg"))));

		var file = Frame.Encode(body);
		Assert.True(file.Length < body.Length / 3);
		Assert.StartsWith("BOXKEEPER1 gzip ", System.Text.Encoding.ASCII.GetString(file[..16]));
		Assert.Equal(body, Frame.Decode(file));
		for (var length = 0; length < file.Length; length++) Assert.Null(Frame.Decode(file.AsSpan(0, length)));
	}

	[Theory]
	[InlineData(1, "run-000000.msg")]
	[InlineData(100, "run-000000.msg")]
	[InlineData(101, "run-000001.msg")]
	public void Events_are_in_the_file_the_addon_puts_them_in(long seq, string file)
	{
		Assert.Equal(file, EventFile.NameOf("run", seq));
		Assert.Equal("run", EventFile.Parse(file)!.Value.Epoch);
		Assert.InRange(seq, EventFile.Parse(file)!.Value.Last - 99, EventFile.Parse(file)!.Value.Last);
	}

	[Theory]
	[InlineData("0000000012.msg")]
	[InlineData("../../x-000000.msg")]
	[InlineData("run-000000.msg.tmp")]
	public void Other_files_are_not_events(string file) => Assert.Null(EventFile.Parse(file));

	[Fact]
	public void Passwords_only_match_themselves()
	{
		var stored = Passwords.Hash("correct horse");
		Assert.True(Passwords.Matches("correct horse", stored));
		Assert.False(Passwords.Matches("Correct horse", stored));
		Assert.NotEqual(stored, Passwords.Hash("correct horse"));
	}

	[Theory]
	[InlineData("+game a b", new[] { "+game", "a", "b" })]
	[InlineData("  +hostname \"My server\"  +x ", new[] { "+hostname", "My server", "+x" })]
	[InlineData("+sv_password \"\"", new[] { "+sv_password", "" })]
	[InlineData("", new string[0])]
	public void Splits_start_options(string text, string[] expected) => Assert.Equal(expected, ServerConfig.SplitArguments(text));

	[Theory]
	[InlineData("\u001b[32mGreen\u001b[0m and \u001b[1;4mbold", "Green and bold")]
	[InlineData("\u001b=\u001b>\u001b(BPlain", "Plain")]
	[InlineData("\u001b]0;A window title\u0007Text", "Text")]
	[InlineData("\u001b]0;Another\u001b\\Text", "Text")]
	[InlineData("Tabs\tand Zoë 🎮 stay\r", "Tabs\tand Zoë 🎮 stay")]
	public void Terminal_codes_are_removed(string line, string text) => Assert.Equal(text, ConsoleLog.Clean(line));

	[Fact]
	public void Terminal_codes_dont_split_a_secret()
	{
		var log = new ConsoleLog(() => ["hunter2hunter2"]);
		log.Add("password is hunter2\u001b[0mhunter2");
		Assert.DoesNotContain("hunter2", log.Since(0).Single().Text, StringComparison.Ordinal);
	}
}
