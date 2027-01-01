using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FakeServer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using Boxkeeper.Panel.Updates;

namespace Boxkeeper.Panel.Tests;

/// <summary>A whole panel with its own data, its own pretend server folder and a pretend Steam.</summary>
public sealed class PanelFixture : WebApplicationFactory<Program>
{
	public const string Owner = "76561197960265721", Admin = "76561197960265722", Mod = "76561197960265723", Player = "76561197960265724";
	public const string Password = "correct horse battery";

	private readonly string _folder = Path.Combine(Path.GetTempPath(), "boxkeeper-tests", Guid.NewGuid().ToString("N"));

	public string ServerFolder => Path.Combine(_folder, "server");
	public string AddonFolder => Path.Combine(ServerFolder, "data", "facepunch", "sandbox", "boxkeeper");
	public FakeSteam Steam { get; } = new();
	public FakeAddon Addon { get; }
	public ServerList Servers => Services.GetRequiredService<ServerList>();
	public RunningServer First => Servers.All[0];
	public GameServer Game => First.Game;

	/// <summary>Where the first server's part of the API starts.</summary>
	public const string One = "/api/servers/s001";

	/// <summary>Everything the panel sent to Steam's Web API and Discord.</summary>
	public FakeInternet Internet { get; } = new();

	public ManualClock Clock { get; } = new();

	/// <summary>The address the owner gave the panel, if any.</summary>
	public string? PublicUrl { get; init; }

	/// <summary>Where the panel looks for new versions of itself.</summary>
	public string Updates { get; init; } = "off";

	/// <summary>How long the panel waits for things, if not the short times that suit most tests.</summary>
	public Patience? Waits { get; init; }

	/// <summary>Where the plugin of a server on this computer may call the panel. Real panels all use the same few, but many tests run at once.</summary>
	public IReadOnlyList<int> DoorPorts { get; init; } = [FreePort()];

	/// <summary>
	/// A port that only one test gets. One that the system picks can be gone again before the test uses it, because every connection takes one of those
	/// too. So these are lower, where the system doesn't pick any.
	/// </summary>
	public static int FreePort()
	{
		while (true)
		{
			var port = Interlocked.Increment(ref _lastPort);
			try
			{
				using var probe = new TcpListener(IPAddress.Loopback, port);
				probe.Start();
				return port;
			}
			catch (SocketException) { } // Another program has it.
		}
	}

	private static int _lastPort = Random.Shared.Next(20000, 29000);

	/// <summary>
	/// The tests, their panels and the pretend servers share one pool of threads. With few processors it starts small, and grows by one thread in some
	/// seconds while the computer is busy. Until then nothing that waits goes on, and servers look offline.
	/// </summary>
	[ModuleInitializer]
	internal static void HaveEnoughThreads() => ThreadPool.SetMinThreads(100, 100);

	/// <summary>Short times, which suit most tests.</summary>
	public static Patience Impatient { get; } = new()
	{
		Poll = TimeSpan.FromMilliseconds(50), Reply = TimeSpan.FromSeconds(2), Start = TimeSpan.FromSeconds(4),
		Heartbeat = TimeSpan.FromSeconds(3), Event = TimeSpan.FromMilliseconds(500), AfterCrash = TimeSpan.FromMilliseconds(100),
		FilePoll = TimeSpan.FromMilliseconds(100), HostPoll = TimeSpan.FromMilliseconds(100), QuickLook = TimeSpan.FromMilliseconds(50),
		DeafRead = TimeSpan.FromSeconds(1), HostState = TimeSpan.FromMilliseconds(200), HostStart = TimeSpan.FromSeconds(2), HostStop = TimeSpan.FromSeconds(1),
		HostConsole = TimeSpan.FromMilliseconds(50), Trouble = TimeSpan.FromMilliseconds(400), Refused = TimeSpan.FromSeconds(1),
		Sample = TimeSpan.FromMilliseconds(50), SteamProfile = TimeSpan.Zero, SteamBusy = TimeSpan.FromMilliseconds(20),
		Sharing = TimeSpan.FromMilliseconds(50), Playtime = TimeSpan.FromMilliseconds(100), SharingAgain = TimeSpan.FromMilliseconds(500),
		UpdateLook = TimeSpan.FromMilliseconds(100), Upkeep = TimeSpan.FromMilliseconds(100), GameVersions = TimeSpan.FromMilliseconds(200), Quiet = TimeSpan.FromMilliseconds(500),
		Pushes = TimeSpan.FromSeconds(1),
	};

	/// <summary>What stands in for the part of Windows that starts programs.</summary>
	public StartWithWindows? Start { get; init; }

	/// <summary>Whether the panel wanted to close and start again.</summary>
	public bool Restarted => ((NoRestart)Services.GetRequiredService<Restarting>()).Asked;

	private sealed class NoRestart(IHostApplicationLifetime life) : Restarting(life)
	{
		public bool Asked { get; private set; }

		public override void Now() => Asked = true;
	}

	public string Folder => _folder;

	private readonly Lazy<TestDatabase> _database = new();
	private readonly Lazy<Cable> _cable;

	/// <summary>What the panel uses to reach its database, so that a test can cut it.</summary>
	public Cable Cable => _cable.Value;

	/// <summary>Whether a test wants to cut the cable.</summary>
	public bool HasCable { get; init; }

	/// <summary>The address of the database that the panel gets.</summary>
	public string DatabaseAddress => HasCable || TestDatabase.Delay > TimeSpan.Zero ? Cable.Address : _database.Value.Address;

	/// <summary>Where the panel keeps its data.</summary>
	public DatabaseAddress Address => TestDatabase.IsFile ? Storage.DatabaseAddress.OfFile(Path.Combine(_folder, "panel", "boxkeeper.db")) : Storage.DatabaseAddress.Parse(_database.Value.Address);

	/// <summary>The panel of the test that is running now, so that a failure can show what that panel wrote down.</summary>
	private static readonly AsyncLocal<PanelFixture?> Current = new();

	private readonly PanelLog _log = new();

	/// <summary>What the panel wrote down, one line each.</summary>
	public string Log => _log.ToString();

	public PanelFixture()
	{
		Current.Value = this;
		_cable = new(() => new Cable(_database.Value.Address) { Delay = TestDatabase.Delay });
		Directory.CreateDirectory(ServerFolder);
		foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "sbox-server*")) File.Copy(file, Path.Combine(ServerFolder, Path.GetFileName(file)));
		foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "Boxkeeper.Panel.dll")) File.Copy(file, Path.Combine(ServerFolder, Path.GetFileName(file)));
		Addon = new FakeAddon(ServerFolder);
		Addon.Users.Add(new RankedUser(Owner, "Olive", "owner"));
		Addon.Users.Add(new RankedUser(Admin, "Ada", "admin"));
		Addon.Users.Add(new RankedUser(Mod, "Moe", "moderator"));
		Addon.Players.Add(new OnlinePlayer(Player, "Pat", "player", 40, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
	}

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		builder.UseSetting("Data", Path.Combine(_folder, "panel"));
		if (!TestDatabase.IsFile) builder.UseSetting("Database", DatabaseAddress);
		builder.UseSetting("OpenBrowser", "false");
		builder.UseSetting("Updates", Updates);
		if (PublicUrl is not null) builder.UseSetting("PublicUrl", PublicUrl);
		builder.UseSetting("SteamCmd", Path.Combine(ServerFolder, "sbox-server.dll"));
		builder.ConfigureLogging(logging => logging.AddProvider(_log).AddFilter<PanelLog>("Boxkeeper", LogLevel.Debug).AddFilter<PanelLog>("Microsoft", LogLevel.Warning));
		builder.ConfigureTestServices(services =>
		{
			services.AddSingleton(Waits ?? Impatient);
			services.AddSingleton<Restarting, NoRestart>();
			services.AddSingleton(s => new LocalDoor(s, DoorPorts, s.GetRequiredService<ILogger<LocalDoor>>()));
			if (Start is not null) services.AddSingleton(Start);
			services.AddSingleton<TimeProvider>(Clock);
			services.AddHttpClient<SteamSignIn>().ConfigurePrimaryHttpMessageHandler(() => Steam);
			foreach (var name in new[] { "steam", "discord", "downloads" }) services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => Internet);
		});
	}

	/// <summary>
	/// While a panel is being built, the test host changes every web server that it builds, also the one that plugins call. That one wouldn't listen
	/// anywhere then. So nothing in the panel starts before the test host is done.
	/// </summary>
	protected override IHost CreateHost(IHostBuilder builder)
	{
		var built = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		builder.ConfigureServices(services => services.Insert(0, ServiceDescriptor.Singleton<IHostedService>(new Gate(built.Task))));
		var host = builder.Build();
		built.SetResult();
		host.Start();
		return host;
	}

	private sealed class Gate(Task isOpen) : IHostedService
	{
		public Task StartAsync(CancellationToken cancellationToken) => isOpen;
		public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
	}

	/// <summary>The same panel after a restart, with the data that is on the disk. This one no longer follows its servers.</summary>
	public async Task<WebApplicationFactory<Program>> RestartAsync()
	{
		await Servers.StopAsync(CancellationToken.None);
		Services.GetRequiredService<Database>().Release();
		return WithWebHostBuilder(_ => { });
	}

	/// <summary>A browser that keeps cookies and sends the panel's header.</summary>
	/// <param name="panel">Another panel than this one, such as after a restart.</param>
	public HttpClient Browser(WebApplicationFactory<Program>? panel = null)
	{
		var client = (panel ?? this).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
		client.DefaultRequestHeaders.Add("X-Boxkeeper", "1");
		return client;
	}

	public object SetupBody(string? code = null, string? password = Password) => new { code = code ?? Services.GetRequiredService<SetupCode>().Value, password };

	/// <summary>Sets the panel up with the addon running, and returns a browser signed in with the recovery password.</summary>
	public async Task<HttpClient> SetUpAsync(bool addonRunning = true)
	{
		if (addonRunning) Addon.Start();
		var browser = Browser();
		(await browser.PostAsJsonAsync("/api/setup", SetupBody())).EnsureSuccessStatusCode();
		(await browser.PostAsJsonAsync("/api/servers", new { folder = ServerFolder })).EnsureSuccessStatusCode();
		if (addonRunning) await Eventually(() => Game.Status == ServerStatus.Online && Game.Ranks is not null && Game.About is not null);
		return browser;
	}

	private readonly List<FakeAddon> _others = [];

	/// <summary>Adds another pretend server to the panel, with the same ranks but without staff or players.</summary>
	/// <param name="prepare">Changes it before it starts.</param>
	public async Task<(FakeAddon Addon, GameServer Game)> AddServerAsync(HttpClient owner, string name, Action<FakeAddon>? prepare = null)
	{
		var folder = Path.Combine(_folder, name);
		Directory.CreateDirectory(folder);
		foreach (var file in Directory.GetFiles(ServerFolder, "sbox-server*").Concat(Directory.GetFiles(ServerFolder, "Boxkeeper.Panel.dll"))) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
		var addon = new FakeAddon(folder) { Name = name };
		_others.Add(addon);
		prepare?.Invoke(addon);
		addon.Start();
		(await owner.PostAsJsonAsync("/api/servers", new { folder, name })).EnsureSuccessStatusCode();
		var game = Servers.All[^1].Game;
		await Eventually(() => game.Status == ServerStatus.Online && game.Ranks is not null && game.ReadList("mutes") is not null);
		return (addon, game);
	}

	/// <summary>Calls the panel as the plugin does.</summary>
	/// <param name="addon">The addon whose files it sends by itself, for a plugin of version 2.</param>
	public async Task<FakePlugin> ConnectPluginAsync(string key, string game = "facepunch.sandbox", int version = 1, FakeAddon? addon = null)
	{
		var client = Server.CreateWebSocketClient();
		client.ConfigureRequest = request => (request.Headers.Authorization, request.Headers["X-Boxkeeper-Game"], request.Headers["X-Boxkeeper-Plugin"]) = ("Bearer " + key, game, version.ToString());
		return new FakePlugin(await client.ConnectAsync(new Uri("wss://localhost/api/link"), CancellationToken.None), Path.Combine(ServerFolder, "data", "facepunch", "sandbox"), addon);
	}

	public static async Task<HttpResponseMessage> CommandAsync(HttpClient browser, string type, object? args = null) => await browser.PostAsJsonAsync($"{One}/commands/{type}", args ?? new { });

	public async Task<HttpClient> SteamBrowserAsync(string steamId, WebApplicationFactory<Program>? panel = null)
	{
		var browser = Browser(panel);
		var response = await SteamRoundTripAsync(browser, steamId);
		Assert.Equal("/", response.Headers.Location!.ToString());
		return browser;
	}

	/// <summary>Goes to Steam and back. "tamper" changes the reply the browser brings back.</summary>
	public static async Task<HttpResponseMessage> SteamRoundTripAsync(HttpClient browser, string steamId, bool claim = false, Action<Dictionary<string, string?>>? tamper = null, string start = "")
	{
		var away = await browser.GetAsync("/api/auth/steam" + (claim ? "?claim=true" : start));
		Assert.Equal(HttpStatusCode.Redirect, away.StatusCode);
		if (!away.Headers.Location!.IsAbsoluteUri) return away;

		var question = QueryHelpers.ParseQuery(away.Headers.Location.Query);
		var returnTo = question["openid.return_to"].ToString();
		var identity = "https://steamcommunity.com/openid/id/" + steamId;
		var reply = new Dictionary<string, string?>
		{
			["openid.ns"] = "http://specs.openid.net/auth/2.0",
			["openid.mode"] = "id_res",
			["openid.op_endpoint"] = "https://steamcommunity.com/openid/login",
			["openid.claimed_id"] = identity,
			["openid.identity"] = identity,
			["openid.return_to"] = returnTo,
			["openid.response_nonce"] = "2026-12-27T00:00:00Zabc",
			["openid.assoc_handle"] = "1234567890",
			["openid.signed"] = "signed,op_endpoint,claimed_id,identity,return_to,response_nonce,assoc_handle",
			["openid.sig"] = "sig",
		};
		tamper?.Invoke(reply);
		return await browser.GetAsync(QueryHelpers.AddQueryString(new Uri(returnTo).PathAndQuery, reply));
	}

	public static async Task<string> StateOf(HttpClient browser) =>
		(await browser.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("state").GetString()!;

	public static async Task<string> MessageOf(HttpResponseMessage response) =>
		(await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString()!;

	/// <summary>The names of everyone who joined, in the order in which the panel wrote it down.</summary>
	public List<string> Joins() => [.. Services.GetRequiredService<Database>().FindActivity(new ActivityFilter("s001", ["player.join"], Count: 100000)).Select(a => a.Name!).Reverse()];

	/// <summary>What the panel itself wrote into the server's history, such as "panel.down", the oldest first.</summary>
	public List<string> PanelLines() => [.. Services.GetRequiredService<Database>().FindActivity(new ActivityFilter("s001", ["panel.*"])).Select(a => a.Type).Reverse()];

	/// <summary>
	/// Lets people join, while the panel needs so many milliseconds for each of them, as if it had a lot to catch up on and a slow database. Returns how the
	/// server looked in the meantime, for a second or longer. The tests allow the server only three seconds of silence, and a busy computer can be that slow for
	/// a moment. A panel that doesn't listen in the meantime gets it wrong for longer than that.
	/// </summary>
	/// <param name="begun">What to do once the panel has begun.</param>
	public async Task<HashSet<ServerStatus>> CatchUpAsync(int people, int each, Action? begun = null)
	{
		var (taken, seen) = (0, new HashSet<ServerStatus>());
		var (last, since) = (Game.Status, Stopwatch.GetTimestamp());
		bool Look()
		{
			if (Game.Status is var now && now != last) (last, since) = (now, Stopwatch.GetTimestamp());
			return Stopwatch.GetElapsedTime(since) > TimeSpan.FromSeconds(1) && seen.Add(last);
		}
		Game.Happened += e =>
		{
			if (e.Type != "player.join") return;
			Thread.Sleep(each);
			Interlocked.Increment(ref taken);
		};
		Addon.Emit([.. Enumerable.Range(1, people).Select(i => Joined("Guest " + i))]);
		await Eventually(() => Volatile.Read(ref taken) > 0);
		begun?.Invoke();
		await Eventually(() => Look() is var _ && Volatile.Read(ref taken) == people, 30);
		await Task.Delay(300);
		return seen;
	}

	/// <summary>Everything in the panel's database, as it is on the disk.</summary>
	public string Saved()
	{
		if (!TestDatabase.IsFile) return string.Join('\n', TestDatabase.Rows(Address));

		// SQLite moves what is in the first file into the second and deletes the first, whenever it likes. So this order misses nothing.
		var all = "";
		foreach (var file in new[] { "boxkeeper.db-wal", "boxkeeper.db" })
		{
			try
			{
				using var stream = new FileStream(Path.Combine(_folder, "panel", file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				using var reader = new StreamReader(stream);
				all += reader.ReadToEnd();
			}
			catch (FileNotFoundException) when (file != "boxkeeper.db") { }
		}
		Assert.Contains("CREATE TABLE", all, StringComparison.Ordinal);
		return all;
	}

	public static AddonEvent Joined(string name) => new(0, 0, "player.join", null, Player, name, null, null, null, null, null, name + " joined.");

	/// <summary>
	/// What a server does while the panel can't reach it: it goes on, stops, runs again for a moment and starts once more. Returns the run that is
	/// left, and everyone who joined.
	/// </summary>
	public (FakeAddon Addon, List<string> Joined) LiveOnWithoutPanel()
	{
		var joined = new List<string>();
		void Join(FakeAddon addon, int count)
		{
			for (var i = 0; i < count; i++)
			{
				joined.Add("Guest " + (joined.Count + 1));
				addon.Emit(Joined(joined[^1]));
			}
		}
		Join(Addon, 2350);
		Addon.Dispose();
		using (var second = new FakeAddon(ServerFolder)) Join(second, 30);
		var third = new FakeAddon(ServerFolder);
		third.Users.AddRange(Addon.Users);
		third.Bans.Add(new Punishment(Player, "Pat", "While you were away", null, 1, 0));
		Join(third, 420);
		third.Start();
		return (third, joined);
	}

	public static async Task Eventually(Func<bool> condition, int seconds = 10)
	{
		for (var i = 0; i < seconds * 20; i++)
		{
			if (condition()) return;
			await Task.Delay(50);
		}
		Assert.Fail("It didn't happen in time." + Current.Value?.Story());
	}

	/// <summary>What the panel wrote down and what it knows, for finding out why a test failed.</summary>
	private string Story()
	{
		var story = "\nThe panel's log:\n" + _log;
		try
		{
			foreach (var server in Servers.All)
				story += $"\n{server.Game.Id}: {server.Game.Status}, trouble: {server.Game.Trouble?.ToString() ?? "none"}, epoch {server.Game.Snapshot?.Epoch}, heard up to {server.Game.Snapshot?.Seq}, {Joins().Count} joined";
			foreach (var file in new DirectoryInfo(Path.Combine(AddonFolder, "events")).EnumerateFiles().OrderBy(f => f.Name)) story += $"\n{file.Name} {file.Length}";
		}
		catch (Exception e) { story += "\n" + e; }
		return story;
	}

	protected override void Dispose(bool disposing)
	{
		Addon.Dispose();
		foreach (var other in _others) other.Dispose();
		base.Dispose(disposing);
		if (!disposing) return;
		if (TestDatabase.IsFile) Dialect.For(Address).CloseUnused(); // Not everyone's, because other tests are running.
		else if (_database.IsValueCreated) _database.Value.Dispose();
		if (_cable.IsValueCreated) _cable.Value.Dispose();
		try { Directory.Delete(_folder, recursive: true); }
		catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Temporary folder. Windows can hold files a little longer.
	}
}

/// <summary>Keeps what a panel logs, with the time since the test began.</summary>
public sealed class PanelLog : ILoggerProvider
{
	private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();
	private readonly long _started = System.Diagnostics.Stopwatch.GetTimestamp();

	public ILogger CreateLogger(string categoryName) => new Writer(this, categoryName);
	public void Dispose() { }
	public override string ToString() => string.Join('\n', _lines);

	private sealed class Writer(PanelLog log, string category) : ILogger
	{
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
		public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;
		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
			log._lines.Enqueue($"{System.Diagnostics.Stopwatch.GetElapsedTime(log._started).TotalSeconds:F2} {logLevel} {category}: {formatter(state, exception)} {exception}");
	}
}

/// <summary>Answers the panel's question to Steam.</summary>
public sealed class FakeSteam : HttpMessageHandler
{
	public bool SaysValid { get; set; } = true;
	public int Asked { get; private set; }

	protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
	{
		Asked++;
		var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
		var valid = SaysValid && form["openid.mode"] == "check_authentication";
		return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"ns:http://specs.openid.net/auth/2.0\nis_valid:{(valid ? "true" : "false")}\n") };
	}
}

/// <summary>Steam's Web API and Discord, without the internet.</summary>
public sealed class FakeInternet : HttpMessageHandler
{
	public System.Collections.Concurrent.ConcurrentQueue<(string Url, string Body)> Requests { get; } = new();

	/// <summary>The Steam accounts that were looked up, in order.</summary>
	public System.Collections.Concurrent.ConcurrentQueue<string> LookedUp { get; } = new();

	/// <summary>What Steam says about accounts. The others are old and have no bans.</summary>
	public System.Collections.Concurrent.ConcurrentDictionary<string, string> Profiles { get; } = new();

	/// <summary>How often Steam is still too busy to show a profile.</summary>
	public int BusyFor { get; set; }

	public static string Profile(string steamId, string about) => $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><profile><steamID64>{steamId}</steamID64>{about}</profile>""";

	/// <summary>Files to download, by address.</summary>
	public System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Files { get; } = new();

	/// <summary>What the next download from an address waits for.</summary>
	public System.Collections.Concurrent.ConcurrentDictionary<string, Func<Task>> Before { get; } = new();

	/// <summary>What the next requests get instead of a normal answer.</summary>
	public System.Collections.Concurrent.ConcurrentQueue<HttpStatusCode> Failures { get; } = new();

	protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
	{
		if (request.RequestUri!.Host == "steamcommunity.com")
		{
			var steamId = request.RequestUri.Segments.Last();
			LookedUp.Enqueue(steamId);
			if (BusyFor-- > 0) return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(Profiles.GetValueOrDefault(steamId) ?? Profile(steamId, "<visibilityState>3</visibilityState><vacBanned>0</vacBanned><tradeBanState>None</tradeBanState><memberSince>September 12, 2003</memberSince>")),
			};
		}
		if (request.RequestUri.Host == "github.com" && Before.TryRemove(request.RequestUri.ToString(), out var before)) await before();
		if (request.RequestUri.Host == "github.com")
			return Files.TryGetValue(request.RequestUri.ToString(), out var file) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) } : new HttpResponseMessage(HttpStatusCode.NotFound);
		var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
		Requests.Enqueue((request.RequestUri.ToString(), body));
		if (Failures.TryDequeue(out var failure)) return new HttpResponseMessage(failure);
		if (request.RequestUri.Host == "discord.com") return new HttpResponseMessage(HttpStatusCode.NoContent);

		var ids = QueryHelpers.ParseQuery(body).Where(p => p.Key.StartsWith("publishedfileids", StringComparison.Ordinal)).Select(p => p.Value.ToString());
		var details = ids.Select(id => (object)(id.EndsWith("404", StringComparison.Ordinal)
			? new { publishedfileid = id, result = 9 }
			: new { publishedfileid = id, result = 1, title = "Item " + id, time_updated = 1798000000, file_size = "2048", tags = new[] { new { tag = "addon" }, new { tag = "target_ident:facepunch.sandbox" } } }));
		return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { response = new { publishedfiledetails = details } }) };
	}
}

/// <summary>A clock that tests can move forward. It runs normally until then.</summary>
public sealed class ManualClock : TimeProvider
{
	private TimeSpan _ahead;

	public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + _ahead;
	public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
	public void MoveTo(DateTimeOffset moment) => _ahead = moment - DateTimeOffset.UtcNow;
}
