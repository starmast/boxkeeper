using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Boxkeeper.Panel.Servers;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>Putting the addon that comes with the panel on a server.</summary>
public sealed class AddonTests : IDisposable
{
	private readonly PanelFixture _panel = new();

	public void Dispose() => _panel.Dispose();

	private string Gamemode => Directory.CreateDirectory(Path.Combine(_panel.ServerFolder, "addons", "sandbox")).FullName;
	private string Addon => Path.Combine(Gamemode, "Assets", "boxkeeper");

	private static async Task<string?> StateAsync(HttpClient browser, string server = One) =>
		(await browser.GetFromJsonAsync<JsonElement>(server + "/addon")).GetProperty("state").GetString();

	private async Task InstallAsync(HttpClient browser)
	{
		(await browser.PostAsync(One + "/addon", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Busy is null);
	}

	[Fact]
	public async Task Installs_updates_and_cleans_up()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		File.WriteAllText(Path.Combine(Gamemode, "sandbox.sbproj"), "{}");
		Assert.Equal("none", await StateAsync(browser));

		await InstallAsync(browser);
		Assert.Null(_panel.First.Control.Problem);
		Assert.Equal("current", await StateAsync(browser));
		Assert.Contains(AddonInstaller.Version, File.ReadAllText(Path.Combine(Addon, "host.server.csx")), StringComparison.Ordinal);
		Assert.True(File.Exists(Path.Combine(Addon, "props.server.csx"))); // From the part for Sandbox.
		Assert.True(File.Exists(Path.Combine(Addon, "menu", "menu.csx")));
		Assert.Empty(Directory.GetFiles(Addon, "*.tmp", SearchOption.AllDirectories));

		// An older edition had other files. Starting the server brings it up to date.
		var left = Path.Combine(Addon, "menu", "left-over.csx");
		File.WriteAllText(left, "old");
		File.WriteAllText(Path.Combine(Addon, "host.server.csx"), "old");
		File.WriteAllText(Path.Combine(Addon, "version.txt"), "0.1.0 abc");
		Assert.Equal("old", await StateAsync(browser));
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		Assert.Equal("current", await StateAsync(browser));
		Assert.False(File.Exists(left));
		Assert.NotEqual("old", File.ReadAllText(Path.Combine(Addon, "host.server.csx")));
		(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();
	}

	[Fact]
	public async Task Takes_the_compiled_part_out_when_the_game_no_longer_fits_it()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		File.WriteAllText(Path.Combine(Gamemode, "sandbox.sbproj"), "{}");
		var code = Directory.CreateDirectory(Path.Combine(Gamemode, "Code")).FullName;
		File.WriteAllText(Path.Combine(code, "Player.cs"), "");
		var hardware = Path.Combine(code, "BoxkeeperHardware.cs");
		await InstallAsync(browser);
		Assert.Contains("class BoxkeeperHardware", File.ReadAllText(hardware), StringComparison.Ordinal);

		// Nothing happens while the addon answers, whatever players make the console say.
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		var started = _panel.Game.Power!.StartedAt;
		await browser.PostAsJsonAsync(One + "/console", new { command = "print Error | x - BoxkeeperHardware.cs:1,1" });
		await Eventually(() => _panel.Game.Console.Since(0).Any(l => l.Text.StartsWith("Error | x", StringComparison.Ordinal)));
		await Eventually(() => _panel.First.Control.Busy is null);
		await Task.Delay(500);
		await Eventually(() => _panel.First.Control.Busy is null);
		Assert.True(File.Exists(hardware));
		Assert.Equal(started, _panel.Game.Power.StartedAt);
		(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();

		await _panel.Servers.ChangeAsync(_panel.First, c => c with { Extra = "+newer" });
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		await Eventually(() => !File.Exists(hardware) && _panel.Game.Status == ServerStatus.Online, 30);
		Assert.Equal(1, (await browser.GetFromJsonAsync<JsonElement>(One + "/activity?search=recognises+hardware")).GetArrayLength());
		Assert.Equal("current", await StateAsync(browser)); // So the next start doesn't bring it back.
		Assert.True(File.Exists(Path.Combine(code, "Player.cs")));
		(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();
	}

	[Theory]
	[InlineData("16:42:58 Generic  Error | 'SystemInfo' does not contain a definition for 'Gpu' - BoxkeeperHardware.cs:21,52", true)]
	[InlineData("Error | x - BoxkeeperHardware.cs:21,52", true)]
	[InlineData("16:42:58 Generic  Error | x - Save/SaveSystem.cs:486,18", false)]
	[InlineData("16:42:58 Generic  Warning | x - BoxkeeperHardware.cs:21,52", false)]
	[InlineData("16:42:58 Generic  Sam: Error | x - BoxkeeperHardware.cs:21,52", false)]
	public void Knows_its_own_compile_errors(string line, bool isOne) => Assert.Equal(isOne, AddonInstaller.IsCompileError(line));

	[Fact]
	public async Task Never_touches_an_addon_it_didnt_install()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		Directory.CreateDirectory(Addon);
		File.WriteAllText(Path.Combine(Addon, "host.server.csx"), "my own change");
		(await browser.PostAsync(One + "/start", null)).EnsureSuccessStatusCode();
		Assert.Equal("my own change", File.ReadAllText(Path.Combine(Addon, "host.server.csx")));
		(await browser.PostAsync(One + "/stop", null)).EnsureSuccessStatusCode();
	}

	[Fact]
	public async Task A_new_server_gets_the_addon_before_its_first_start()
	{
		var browser = await _panel.SetUpAsync(addonRunning: false);
		var folder = Path.Combine(_panel.Folder, "brand-new");
		(await browser.PostAsJsonAsync("/api/servers", new { folder, install = true })).EnsureSuccessStatusCode();
		var server = _panel.Servers.Find("s002")!;
		await Eventually(() => server.Control.Busy is null && server.Game.Power!.IsRunning);
		Assert.Equal("current", await StateAsync(browser, "/api/servers/s002"));
		Assert.True(File.GetLastWriteTimeUtc(Path.Combine(folder, "addons", "sandbox", "Assets", "boxkeeper", "version.txt")) <= server.Game.Power!.StartedAt!.Value.UtcDateTime);
	}

	[Fact]
	public async Task Can_be_chosen_when_adding_a_server_and_explains_when_it_cant()
	{
		var browser = _panel.Browser();
		(await browser.PostAsJsonAsync("/api/setup", _panel.SetupBody())).EnsureSuccessStatusCode();
		(await browser.PostAsJsonAsync("/api/servers", new { folder = _panel.ServerFolder, addon = true })).EnsureSuccessStatusCode();
		await Eventually(() => _panel.First.Control.Problem is not null);
		Assert.Contains("aren't on this server", _panel.First.Control.Problem?.ToString(), StringComparison.Ordinal);

		// A gamemode that the server downloads has no files to put it in.
		(await browser.PostAsJsonAsync(One + "/config", new { game = "someone.racing" })).EnsureSuccessStatusCode();
		var refused = await browser.PostAsync(One + "/addon", null);
		Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
		Assert.Contains("Workshop", await MessageOf(refused), StringComparison.Ordinal);
	}

	[Fact]
	public void Leaves_the_game_that_people_play_alone()
	{
		var library = Path.Combine(_panel.Folder, "steamapps");
		var game = Directory.CreateDirectory(Path.Combine(library, "common", "sbox")).FullName;
		Assert.Null(AddonInstaller.Problem(new ServerConfig { Id = "s", Folder = game }));
		File.WriteAllText(Path.Combine(library, "appmanifest_590830.acf"), "");
		Assert.Contains("your own s&box game", AddonInstaller.Problem(new ServerConfig { Id = "s", Folder = game })?.ToString(), StringComparison.Ordinal);
		Assert.Contains("Workshop", AddonInstaller.Problem(new ServerConfig { Id = "s", Folder = _panel.Folder, Game = Path.Combine(Path.GetTempPath(), "other", "x.sbproj") })?.ToString(), StringComparison.Ordinal);
	}
}
