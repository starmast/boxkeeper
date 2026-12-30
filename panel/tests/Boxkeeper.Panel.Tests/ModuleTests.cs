using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FakeServer;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

public sealed class ModuleTests : IDisposable
{
	private const string List = One + "/modules";
	private const string About = """{ "id": "hello", "name": "Hello", "version": "1.2", "author": "Pat", "rules": 1 }""";

	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	private string FolderOf(string id) => Path.Combine(_panel.AddonFolder, "modules", id);

	private static byte[] Zip(params (string Name, string Text)[] files)
	{
		using var memory = new MemoryStream();
		using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
			foreach (var (name, text) in files)
			{
				using var stream = zip.CreateEntry(name).Open();
				stream.Write(Encoding.UTF8.GetBytes(text));
			}
		return memory.ToArray();
	}

	private static Task<HttpResponseMessage> UploadAsync(HttpClient browser, byte[] zip) => browser.PostAsync(List, new ByteArrayContent(zip));

	private static async Task<JsonElement> LineAsync(HttpClient browser, string id) =>
		(await browser.GetFromJsonAsync<JsonElement>(List)).GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("id").GetString() == id);

	/// <summary>Someone who may use panel.settings, but doesn't own the panel.</summary>
	private async Task<HttpClient> ManagerAsync()
	{
		_panel.Addon.Ranks.Single(r => r.Id == "admin").Permissions.Add("panel.settings");
		_panel.Addon.Rev++;
		await Eventually(() => _panel.Game.PermissionsOf(Admin).Contains("panel.settings"));
		return await _panel.SteamBrowserAsync(Admin);
	}

	[Fact]
	public async Task Included_modules_are_off_until_someone_turns_them_on()
	{
		await _panel.SetUpAsync();
		var manager = await ManagerAsync();
		var list = await manager.GetFromJsonAsync<JsonElement>(List);
		Assert.False(list.GetProperty("canAdd").GetBoolean());
		Assert.Equal(["afk", "filter", "slots", "votes", "welcome"], list.GetProperty("modules").EnumerateArray().Select(m => m.GetProperty("id").GetString()));
		Assert.All(list.GetProperty("modules").EnumerateArray(), m => Assert.True(!m.GetProperty("isOn").GetBoolean() && m.GetProperty("about").GetString()!.Length > 20));

		var done = await manager.PostAsync(List + "/votes", null);
		Assert.Equal((HttpStatusCode.OK, "Turned on Votes."), (done.StatusCode, await MessageOf(done)));
		Assert.Contains("votekick", File.ReadAllText(Path.Combine(FolderOf("votes"), "module.csx")), StringComparison.Ordinal);
		await Eventually(() => LineAsync(manager, "votes").Result.GetProperty("state").GetString() == "on");
		Assert.Equal("console", _panel.Addon.Received.Single(c => c.Type == "modules.load").Actor.Kind);

		Assert.Equal("Turned off Votes.", await MessageOf(await manager.DeleteAsync(List + "/votes")));
		Assert.Empty(Directory.GetFiles(FolderOf("votes")));
		Assert.False((await LineAsync(manager, "votes")).GetProperty("isOn").GetBoolean());
		Assert.Equal(HttpStatusCode.NotFound, (await manager.DeleteAsync(List + "/votes")).StatusCode);
		Assert.Equal(HttpStatusCode.NotFound, (await manager.PostAsync(List + "/nothing", null)).StatusCode);

		var admin = await _panel.SteamBrowserAsync(Admin);
		var log = (await admin.GetFromJsonAsync<List<JsonElement>>(One + "/activity?group=changes"))!.Select(a => a.GetProperty("message").GetString());
		Assert.Contains("Ada turned on the module Votes.", log);
		Assert.Equal(HttpStatusCode.Forbidden, (await (await _panel.SteamBrowserAsync(Mod)).GetAsync(List)).StatusCode);
	}

	[Theory]
	[InlineData("")]
	[InlineData("hello-1.2/")]
	public async Task The_owner_can_add_a_module(string folder)
	{
		var owner = await _panel.SetUpAsync();
		Assert.True((await owner.GetFromJsonAsync<JsonElement>(List)).GetProperty("canAdd").GetBoolean());
		var added = await UploadAsync(owner, Zip((folder + "module.json", About), (folder + "module.csx", "broken"), (folder + "README.md", "Hi"), ("__MACOSX/._module.json", "x")));
		Assert.Equal((HttpStatusCode.OK, "Added Hello."), (added.StatusCode, await MessageOf(added)));
		Assert.Equal(["module.csx", "module.json"], Directory.GetFiles(FolderOf("hello")).Select(Path.GetFileName).Order());
		await Eventually(() => LineAsync(owner, "hello").Result.GetProperty("state").GetString() == "failed");
		var line = await LineAsync(owner, "hello");
		Assert.Equal(("Hello", "1.2", "Pat", "Expected '}'.", false), (line.GetProperty("name").GetString(), line.GetProperty("version").GetString(), line.GetProperty("author").GetString(),
			line.GetProperty("problem").GetString(), line.GetProperty("isIncluded").GetBoolean()));

		// Others can't add, replace or remove it.
		var manager = await ManagerAsync();
		Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(manager, Zip(("module.json", About), ("module.csx", "fine")))).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await manager.DeleteAsync(List + "/hello")).StatusCode);
		Assert.Equal("broken", File.ReadAllText(Path.Combine(FolderOf("hello"), "module.csx")));

		(await UploadAsync(owner, Zip(("module.json", About), ("module.csx", "fine")))).EnsureSuccessStatusCode();
		await Eventually(() => LineAsync(owner, "hello").Result.GetProperty("state").GetString() == "on");
		Assert.Equal("Removed Hello.", await MessageOf(await owner.DeleteAsync(List + "/hello")));
	}

	public static TheoryData<string, string> Wrong => new()
	{
		{ "../module.csx", "module.json" }, { "module.csx", "../../module.json" }, { "module.csx", "a/module.json" }, { "a/b/module.csx", "a/module.json" }, { "module.csx", "module.json/" },
		{ "module.csx", "nothing.json" }, { "script.csx", "module.json" }, { "..\\module.csx", "module.json" },
	};

	[Theory]
	[MemberData(nameof(Wrong))]
	public async Task Files_in_the_wrong_place_are_refused(string script, string about)
	{
		var owner = await _panel.SetUpAsync();
		Assert.Equal(HttpStatusCode.Conflict, (await UploadAsync(owner, Zip((script, "fine"), (about, about.EndsWith('/') ? "" : About)))).StatusCode);
		Assert.False(Directory.Exists(Path.Combine(_panel.AddonFolder, "modules")));
		Assert.Empty(_panel.Addon.Received);
	}

	[Theory]
	[InlineData("""{ "id": "../../evil", "rules": 1 }""", "letters")]
	[InlineData("""{ "id": "Hello", "rules": 1 }""", "letters")]
	[InlineData("""{ "id": "limit", "rules": 1 }""", "letters")]
	[InlineData("""{ "id": "votes", "rules": 1 }""", "comes with")]
	[InlineData("""{ "rules": 1 }""", "letters")]
	[InlineData("""{ "id": "hello" }""", "rules")]
	[InlineData("""{ "id": "hello", "rules": 99 }""", "newer")]
	[InlineData("not json", "can't be read")]
	public async Task A_bad_description_is_refused(string about, string problem)
	{
		var owner = await _panel.SetUpAsync();
		var response = await UploadAsync(owner, Zip(("module.json", about), ("module.csx", "fine")));
		Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
		Assert.Contains(problem, await MessageOf(response), StringComparison.Ordinal);
		Assert.False(Directory.Exists(Path.Combine(_panel.AddonFolder, "modules")));
	}

	[Fact]
	public async Task Other_files_are_refused()
	{
		var owner = await _panel.SetUpAsync();
		foreach (var zip in new[]
		{
			Encoding.UTF8.GetBytes("not a zip"), [], Zip(), Zip(("module.json", About), ("module.csx", "fine"), ("extra.csx", "x")), Zip(("module.json", About), ("module.csx", "fine"), ("code.dll", "x")),
			Zip(("module.json", About), ("module.csx", new string('x', 300_000))), Zip([("module.json", About), .. Enumerable.Range(0, 30).Select(i => ($"{i}/module.csx", "x"))]),
			Zip(("module.json", About), ("module.csx", "one"), ("module.csx", "two")),
		})
			Assert.Equal(HttpStatusCode.Conflict, (await UploadAsync(owner, zip)).StatusCode);
		Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(owner, new byte[Modules.LargestUpload + 1])).StatusCode);
		Assert.False(Directory.Exists(Path.Combine(_panel.AddonFolder, "modules")));
	}

	[Fact]
	public async Task Works_while_the_server_is_off_and_not_with_an_old_addon()
	{
		// Before its first start nobody knows which folder the addon will use.
		var owner = await _panel.SetUpAsync(addonRunning: false);
		Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync(List + "/afk", null)).StatusCode);
		_panel.Addon.Start();
		await Eventually(() => _panel.Game.About is not null);
		_panel.Addon.Silent = true;
		await Eventually(() => _panel.Game.Status == ServerStatus.Offline);
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { Game = "someone.other_game" });
		Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync(List + "/afk", null)).StatusCode);
		await _panel.Servers.ChangeAsync(_panel.First, c => c with { Game = "facepunch.sandbox" });

		Assert.Contains("next start", await MessageOf(await owner.PostAsync(List + "/afk", null)), StringComparison.Ordinal);
		Assert.True((await LineAsync(owner, "afk")).GetProperty("isOn").GetBoolean());
		_panel.Addon.Silent = false;
		await Eventually(() => _panel.Game.Status == ServerStatus.Online);
		await owner.PostAsync(List + "/afk", null); // A real server looks for its modules when it starts.
		await Eventually(() => LineAsync(owner, "afk").Result.GetProperty("state").GetString() == "on");

		_panel.Addon.Modules = null;
		_panel.Addon.Rev++;
		await Eventually(() => _panel.Game.About?.Modules is null);
		Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync(List + "/votes", null)).StatusCode);
	}

	[Fact]
	public async Task Older_included_modules_are_updated_with_the_addon()
	{
		var owner = await _panel.SetUpAsync();
		await owner.PostAsync(List + "/afk", null);
		var file = Path.Combine(FolderOf("afk"), "module.json");
		File.WriteAllText(file, File.ReadAllText(file).Replace("\"1.0\"", "\"0.9\"", StringComparison.Ordinal));
		File.WriteAllText(Path.Combine(FolderOf("afk"), "module.csx"), "old");
		Assert.Equal("1.0", (await LineAsync(owner, "afk")).GetProperty("newVersion").GetString());
		await Modules.UpdateAsync(_panel.Game, CancellationToken.None);
		Assert.Equal(JsonValueKind.Null, (await LineAsync(owner, "afk")).GetProperty("newVersion").ValueKind);
		Assert.NotEqual("old", File.ReadAllText(Path.Combine(FolderOf("afk"), "module.csx")));
		Assert.False(Directory.Exists(FolderOf("votes")));
	}

	[Fact]
	public void The_panel_and_the_addon_know_the_same_rules()
	{
		using var stream = typeof(Modules).Assembly.GetManifestResourceNames().Where(n => n.Replace('\\', '/') == "addon/core/modules/modules.server.csx").Select(n => typeof(Modules).Assembly.GetManifestResourceStream(n)!).Single();
		using var reader = new StreamReader(stream);
		Assert.Contains($"public const int Rules = {Modules.Rules};", reader.ReadToEnd(), StringComparison.Ordinal);
	}
}
