using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>The plugin's link next to the normal connection: quick while it is there, and nothing is lost when it isn't.</summary>
public sealed class LiveTests : IDisposable
{
	/// <summary>So seldom that whatever arrives soon didn't come from a look at the files.</summary>
	private static readonly TimeSpan Seldom = TimeSpan.FromMinutes(5);

	private PanelFixture _panel = new();

	public void Dispose() => _panel.Dispose();

	private PluginLinks Links => _panel.Services.GetRequiredService<PluginLinks>();

	/// <summary>A server on this computer whose plugin may connect with the key that this returns.</summary>
	private async Task<(HttpClient Browser, string Key)> SetUpAsync()
	{
		var browser = await _panel.SetUpAsync();
		var key = PluginLinks.NewKey();
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { LinkKey = key });
		return (browser, key);
	}

	private void LookSeldom()
	{
		_panel.Dispose();
		_panel = new PanelFixture { Waits = Impatient with { Poll = Seldom } };
	}

	private Task<FakePlugin> ConnectAsync(string key) => _panel.ConnectPluginAsync(key, version: 2, addon: _panel.Addon);

	private bool IsLive => Links.Find("s001") is { IsLive: true };

	[Fact]
	public async Task A_command_is_answered_without_looking_at_the_files()
	{
		LookSeldom();
		_panel.Addon.Start();
		var browser = _panel.Browser();
		(await browser.PostAsJsonAsync("/api/setup", _panel.SetupBody())).EnsureSuccessStatusCode();
		(await browser.PostAsJsonAsync("/api/servers", new { folder = _panel.ServerFolder })).EnsureSuccessStatusCode();
		var key = PluginLinks.NewKey();
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { LinkKey = key });

		using var plugin = await ConnectAsync(key);
		await Eventually(() => IsLive && _panel.Game.Status == ServerStatus.Online);
		var begun = Stopwatch.GetTimestamp();
		var response = await CommandAsync(browser, "ban", new { steamId = Player, minutes = 60, reason = "Zoë 🎮" });
		Assert.Equal((HttpStatusCode.OK, "Banned Pat."), (response.StatusCode, await MessageOf(response)));
		await Eventually(() => _panel.Game.Bans!.Entries.Any(b => b.Reason == "Zoë 🎮"));
		Assert.True(Stopwatch.GetElapsedTime(begun) < TimeSpan.FromSeconds(5));

		// Something that happens in the game also arrives by itself.
		_panel.Addon.Emit(Joined("Sam"));
		await Eventually(() => _panel.Joins().Contains("Sam"));
		Assert.Equal(1, plugin.Hellos);
	}

	[Fact]
	public async Task Goes_on_with_the_files_when_the_link_breaks()
	{
		var (browser, key) = await SetUpAsync();
		using (var plugin = await ConnectAsync(key))
		{
			await Eventually(() => IsLive);

			// The command arrives, but the link breaks before the panel hears that. So it is sent again, the normal way.
			plugin.Instead = r =>
			{
				if (r.Do != "write") return null;
				Task.Delay(300).Wait();
				plugin.Dispose();
				return null;
			};
			var response = await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 });
			Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		}
		await Eventually(() => !File.Exists(Path.Combine(_panel.AddonFolder, "inbox")) && Directory.GetFiles(Path.Combine(_panel.AddonFolder, "inbox")).Length == 0);
		Assert.Single(_panel.Addon.Received);
		Assert.Empty(_panel.Game.Held);

		// Nothing that happens in the meantime is missing, and nothing is there twice.
		for (var i = 1; i <= 250; i++) _panel.Addon.Emit(Joined("Guest " + i));
		using var again = await ConnectAsync(key);
		for (var i = 251; i <= 450; i++) _panel.Addon.Emit(Joined("Guest " + i));
		await Eventually(() => _panel.Joins().Count >= 451);
		Assert.Equal(Enumerable.Range(1, 450).Select(i => "Guest " + i), _panel.Joins().Skip(1));
		Assert.Equal(ServerStatus.Online, _panel.Game.Status);
		Assert.DoesNotContain("panel.gap", _panel.PanelLines());
	}

	[Fact]
	public async Task Does_not_trust_old_copies_when_the_addon_stops_sending()
	{
		var (_, key) = await SetUpAsync();
		using var plugin = await ConnectAsync(key);
		await Eventually(() => IsLive);
		plugin.StopPushing();
		_panel.Addon.Bans.Add(new Punishment(Player, "Pat", "Only in the file", null, 1, 0));
		_panel.Addon.Rev++;
		await Eventually(() => _panel.Game.Bans!.Entries.Count == 1);
		Assert.False(IsLive);
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
	}

	[Fact]
	public async Task A_plugin_works_with_an_addon_that_does_not_know_it()
	{
		var (browser, key) = await SetUpAsync();
		using var plugin = await _panel.ConnectPluginAsync(key, version: 2);
		await Eventually(() => plugin.Reads > 3);
		Assert.Equal(HttpStatusCode.OK, (await CommandAsync(browser, "ban", new { steamId = Player, minutes = 0 })).StatusCode);
		Assert.False(IsLive);
	}

	[Fact]
	public async Task The_newer_plugin_goes_first_when_a_server_has_both()
	{
		var (_, key) = await SetUpAsync();
		using var old = await _panel.ConnectPluginAsync(key, version: 1);
		using var plugin = await ConnectAsync(key);
		await Eventually(() => old.IsClosed && IsLive);
		await Assert.ThrowsAnyAsync<Exception>(() => _panel.ConnectPluginAsync(key, version: 1));
		Assert.False(plugin.IsClosed);

		// Also when both got past the door at the same moment.
		var first = Links.Find("s001");
		using (var late = System.Net.WebSockets.WebSocket.CreateFromStream(new MemoryStream(), new() { IsServer = true })) await Links.ServeAsync("s001", "facepunch.sandbox", 1, late, CancellationToken.None);
		Assert.Same(first, Links.Find("s001"));

		// The same one after a restart does take its place.
		using var again = await ConnectAsync(key);
		await Eventually(() => plugin.IsClosed);
		plugin.Dispose();
		again.Dispose();
		await Eventually(() => Links.Find("s001") is null);
		using var alone = await _panel.ConnectPluginAsync(key, version: 1);
		Assert.False(alone.IsClosed);
	}

	[Fact]
	public async Task Takes_only_the_files_it_knows()
	{
		var (_, key) = await SetUpAsync();
		using var plugin = await ConnectAsync(key);
		await Eventually(() => IsLive);
		var link = Links.Find("s001")!;
		foreach (var path in new[] { "boxkeeper/state/handled.msg", "boxkeeper/link.json", "../boxkeeper/snapshot.msg", "boxkeeper/events/../../x.msg", "" }) await plugin.PushAsync(path, "AAAA");
		await plugin.PushAsync("boxkeeper/about.msg", "not base64!");
		await plugin.PushAsync("boxkeeper/state/reports.msg", new string('A', 8_000_000));
		await plugin.PushAsync("boxkeeper/state/history.msg", null);
		for (var i = 0; i < 20; i++) await plugin.PushAsync($"boxkeeper/events/zz-{i:D6}.msg", "AAAA");
		await Eventually(() => link.Pushed("boxkeeper/events/zz-000019.msg") is not null);
		Assert.Null(link.Pushed("boxkeeper/state/handled.msg"));
		Assert.Null(link.Pushed("boxkeeper/events/zz-000014.msg"));
		Assert.NotNull(link.Pushed("boxkeeper/events/zz-000015.msg"));
		await Eventually(() => _panel.Game.Status == ServerStatus.Online && IsLive);
	}

	[Theory]
	[InlineData("boxkeeper/snapshot.msg", true)]
	[InlineData("boxkeeper/about.msg", true)]
	[InlineData("boxkeeper/state/bans.msg", true)]
	[InlineData("boxkeeper/events/17984000001235f2c9a7b-000000.msg", true)]
	[InlineData("boxkeeper/events/last.bak", false)]
	[InlineData("boxkeeper/state/bans.bak", false)]
	[InlineData("boxkeeper/state/computers.msg", false)]
	[InlineData("saves/castle.json", false)]
	public void Knows_what_the_addon_sends(string path, bool isSent) => Assert.Equal(isSent, PluginLink.IsSent(path));

	[Fact]
	public async Task The_key_stays_a_secret()
	{
		var (browser, key) = await SetUpAsync();
		Assert.DoesNotContain(key, _panel.Saved(), StringComparison.Ordinal);
		foreach (var page in new[] { One, One + "/config", "/api/servers" }) Assert.DoesNotContain(key, await browser.GetStringAsync(page), StringComparison.Ordinal);
		Assert.Contains(key, _panel.Game.Config.Secrets());

		await using var later = await _panel.RestartAsync();
		Assert.Equal(key, later.Services.GetRequiredService<ServerList>().All[0].Game.Config.LinkKey);
	}

	/// <summary>A normal connection that is broken, and counts how often it is tried.</summary>
	private sealed class Broken(bool needsNewSettings) : IServerConnection, IServerFiles
	{
		public int Tries { get; private set; }
		public IServerFiles Files => this;
		public IServerPower? Power => null;
		public TimeSpan Pace => TimeSpan.FromSeconds(1);
		public Text? Trouble => $"Broken";

		private ProblemException Fail()
		{
			Tries++;
			return new ProblemException($"Broken") { NeedsNewSettings = needsNewSettings };
		}

		public Task LookAsync(CancellationToken cancel) => throw Fail();
		public Task<byte[]?> ReadAsync(string path, CancellationToken cancel) => throw Fail();
		public Task<IReadOnlyList<ServerFile>> ListAsync(string folder, CancellationToken cancel) => throw Fail();
		public Task WriteAsync(string path, byte[] contents, CancellationToken cancel) => throw Fail();
		public Task DeleteAsync(string path, CancellationToken cancel) => throw Fail();
		public ValueTask DisposeAsync() => ValueTask.CompletedTask;
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task A_broken_normal_connection_does_not_matter_while_there_is_a_link(bool needsNewSettings)
	{
		var (_, key) = await SetUpAsync();
		var normal = new Broken(needsNewSettings);
		await using var connection = new LinkedConnection(normal, Links, "s001", Impatient with { Trouble = Seldom, Refused = Seldom });
		await Assert.ThrowsAsync<ProblemException>(() => connection.LookAsync(CancellationToken.None));
		Assert.NotNull(connection.Trouble);

		using var plugin = await ConnectAsync(key);
		await Eventually(() => IsLive);
		for (var i = 0; i < 5; i++) await connection.LookAsync(CancellationToken.None);
		Assert.Equal(2, normal.Tries);
		Assert.Null(connection.Trouble);
		Assert.True(connection.IsBack);
		Assert.Equal("data/facepunch/sandbox/boxkeeper", connection.AddonFolder);
		Assert.NotNull(await connection.Files.ReadAsync(connection.AddonFolder + "/snapshot.msg", CancellationToken.None));
		await connection.Files.ListAsync(connection.AddonFolder + "/events", CancellationToken.None);
		await connection.Files.WriteAsync(connection.AddonFolder + "/inbox/1-aaaaaaaa.msg", Encoding.UTF8.GetBytes("x"), CancellationToken.None);
		Assert.Equal(2, normal.Tries);
		await Assert.ThrowsAsync<ProblemException>(() => connection.Files.ReadAsync("config/users.json", CancellationToken.None));
	}
}
