using System.Diagnostics;
using System.Reflection;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.FileProviders;
using Boxkeeper.Panel;
using Boxkeeper.Panel.Api;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Connections.Pterodactyl;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using Boxkeeper.Panel.Updates;

var home = AppContext.BaseDirectory;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
	Args = args,
	ContentRootPath = home,
});
if (typeof(Program).Assembly.GetManifestResourceInfo("Microsoft.Extensions.FileProviders.Embedded.Manifest.xml") is not null)
{
	var pages = new ManifestEmbeddedFileProvider(typeof(Program).Assembly);
	if (pages.GetDirectoryContents("wwwroot").Exists) builder.Environment.WebRootFileProvider = new ManifestEmbeddedFileProvider(typeof(Program).Assembly, "wwwroot");
}
builder.Configuration.AddEnvironmentVariables("BOXKEEPER_").AddCommandLine(args);

// Only this computer can reach the panel unless the owner chooses another address.
var url = builder.Configuration["Url"] ?? "http://127.0.0.1:40125";
var data = Path.GetFullPath(builder.Configuration["Data"] ?? Path.Combine(home, "boxkeeper-data"));
var isLocal = new Uri(url.Replace("*", "0.0.0.0").Replace("+", "0.0.0.0")).IsLoopback;

// The address people type when the panel is behind a proxy that adds HTTPS, such as https://panel.example.com.
var publicUrl = builder.Configuration["PublicUrl"] is { Length: > 0 } named ? new Uri(named) : null;

// Refusing other names stops a website from pointing its own domain at this computer.
if (publicUrl is not null || isLocal) builder.Configuration["AllowedHosts"] = "localhost;127.0.0.1;[::1]" + (publicUrl is null ? "" : ";" + publicUrl.Host);
builder.WebHost.UseUrls(url).ConfigureKestrel(k =>
{
	k.AddServerHeader = false;
	k.Limits.MaxRequestBodySize = 64 * 1024; // Everything the page sends is small.
});
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning).AddFilter("Microsoft.AspNetCore.DataProtection", LogLevel.Error).AddFilter("Microsoft.Hosting", LogLevel.Warning).AddFilter("System.Net.Http", LogLevel.Warning);

try
{
	Directory.CreateDirectory(data);
	File.Create(Path.Combine(data, ".writable"), 1, FileOptions.DeleteOnClose).Dispose();
}
catch (Exception e) when (e is UnauthorizedAccessException or IOException)
{
	Console.Error.WriteLine($"Boxkeeper can't write to {data}: {e.Message} Move the program to a folder of your own, or start it with --Data <folder>.");
	return 1;
}
// The keys to the saved passwords are in here. Windows ties them to the account, but elsewhere only this keeps other accounts out.
if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(data, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

// After an update, the program that the owner installed only starts the newest version.
var versions = new Versions(data);
var launcher = new Launcher(versions, data, args);
if (!Launcher.IsChild && versions.Newest() is not null) return await launcher.RunAsync(isRestart: false);

var keys = builder.Services.AddDataProtection().SetApplicationName("Boxkeeper").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(data, "keys")));
if (OperatingSystem.IsWindows()) keys.ProtectKeysWithDpapi();

// Only from the panel's own options, because "Database" is a name that other programs use too.
var stopping = new CancellationTokenSource(); // Never disposed, because the launcher can ask at any time.
if (Launcher.IsChild) Launcher.WhenAskedToStop(stopping.Cancel);
var options = new ConfigurationBuilder().AddEnvironmentVariables("BOXKEEPER_").AddCommandLine(args).Build();
Database database;
var isExposed = false;
try
{
	var chosen = DatabaseAddress.Chosen(options, data);
	isExposed = chosen is { IsExposed: true };
	database = new DatabaseOpening(data, Console.WriteLine, stopping.Token).Open(chosen, DatabaseAddress.Source(options));
}
catch (DatabaseRefusedException e)
{
	Console.Error.WriteLine($"Boxkeeper didn't start. {e.Message}");

	// A new version of the panel that never had a chance to work isn't a broken one, so the launcher should try it again.
	return e.IsAway && Launcher.IsChild && !versions.IsConfirmed ? Launcher.Again : 1;
}
catch (OperationCanceledException) { return 0; }
builder.Services.AddSingleton(database);
builder.Services.AddSingleton<SetupCode>();
builder.Services.AddSingleton<Patience>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<Owners>();
builder.Services.AddSingleton<ApiKeys>();
builder.Services.AddSingleton(new Backups(Path.GetFullPath(builder.Configuration["Backups"] ?? Path.Combine(data, "backups"))));
builder.Services.AddSingleton(new SteamCmdOptions { Program = builder.Configuration["SteamCmd"], Folder = Path.Combine(data, "steamcmd") });
builder.Services.AddSingleton<SteamCmd>();
builder.Services.AddSingleton<Workshop>();
builder.Services.AddSingleton<Discord>();
builder.Services.AddHostedService(s => s.GetRequiredService<Discord>());
builder.Services.AddSingleton<SteamAccounts>();
builder.Services.AddHostedService(s => s.GetRequiredService<SteamAccounts>());
builder.Services.AddSingleton(versions);
builder.Services.AddSingleton(ReleaseSource.Find(builder.Configuration["Updates"], typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Repository")?.Value));
builder.Services.AddSingleton<Restarting>();
builder.Services.AddSingleton<PluginLinks>();
builder.Services.AddSingleton(new PluginAddress(publicUrl));
builder.Services.AddSingleton(new AppealAddress(publicUrl));
builder.Services.AddSingleton<Connector>();
builder.Services.AddSingleton<SharingStore>();
builder.Services.AddSingleton<ServerList>();
builder.Services.AddHostedService(s => s.GetRequiredService<ServerList>());
builder.Services.AddSingleton<SharedComputers>();
builder.Services.AddSingleton<Playtime>();
builder.Services.AddSingleton<SharedLists>();
builder.Services.AddHostedService(s => s.GetRequiredService<SharedLists>());
builder.Services.AddSingleton<Appeals>();
builder.Services.AddHostedService<Samples>();
builder.Services.AddSingleton<PanelApi.Following>();
builder.Services.AddHostedService<GameVersions>();
builder.Services.AddSingleton<PanelUpdates>();
builder.Services.AddHostedService(s => s.GetRequiredService<PanelUpdates>());
builder.Services.AddHttpClient("downloads", c => c.Timeout = TimeSpan.FromMinutes(10));
builder.Services.AddHttpClient("steam", c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHttpClient("discord", c => c.Timeout = TimeSpan.FromSeconds(15)).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

// Redirects aren't followed, so that a key only ever goes to the address that was entered.
builder.Services.AddHttpClient(HostPanel.Client, c =>
{
	c.Timeout = Timeout.InfiniteTimeSpan; // Each request has its own limit.
	c.DefaultRequestHeaders.UserAgent.ParseAdd("Boxkeeper");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

// Stopping a server properly can take longer than the usual five seconds.
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(40));
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<AppealApi.Rights>();
builder.Services.AddSingleton<AppealApi.Log>();
builder.Services.Configure<SteamOptions>(builder.Configuration.GetSection("Steam"));
builder.Services.AddHttpClient<SteamSignIn>(c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddSignInLimit();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
	options.Cookie.Name = "boxkeeper-session";
	options.Cookie.HttpOnly = true;
	options.Cookie.SameSite = SameSiteMode.Lax; // Strict would drop the session on the way back from Steam.
	options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
	options.ExpireTimeSpan = TimeSpan.FromDays(7);
	options.SlidingExpiration = true;
});

var app = builder.Build();
database.Logger = app.Services.GetRequiredService<ILogger<Database>>();
if (isExposed) app.Logger.LogWarning("The database is on another network, and the panel doesn't check that it is the right one at the other end. Add ?sslmode=verify-full to its address.");
if (builder.Configuration.GetValue("ResetPassword", false))
{
	database.SetSetting(Settings.Password, null);
	app.Logger.LogWarning("The recovery password was removed. Your servers and settings are still here.");
}

if (publicUrl is not null)
{
	// Only believed from this computer, unless the owner names the proxy's address.
	var proxy = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
	foreach (var from in (builder.Configuration["Proxy"] ?? "").Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
	{
		if (System.Net.IPAddress.TryParse(from, out var one)) proxy.KnownProxies.Add(one);
		else if (System.Net.IPNetwork.TryParse(from, out var network)) proxy.KnownIPNetworks.Add(network);
		else app.Logger.LogWarning("The proxy \"{Proxy}\" isn't an address such as 10.0.0.2 or a network such as 10.0.0.0/24, so it is ignored.", from);
	}
	app.UseForwardedHeaders(proxy);
}
app.UseSafeHeaders();
app.UseLanguages();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseProblems();
app.UseForgeryCheck();
app.UseAuthentication();
app.UseRateLimiter();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15), KeepAliveTimeout = TimeSpan.FromSeconds(20) }); // For the plugin.
SessionApi.Map(app);
PanelApi.Map(app);
PluginApi.Map(app);
ServerApi.Map(app);
StatisticsApi.Map(app);
ControlApi.Map(app);
ModuleApi.Map(app);
SharingApi.Map(app);
PlaytimeApi.Map(app);
AppealApi.Map(app);
KeyApi.Map(app);
PublicApi.Map(app);
app.Map("/api/{**rest}", () => Results.NotFound(new Problem($"There is nothing at this address.")));
app.MapFallbackToFile("index.html");

app.Lifetime.ApplicationStarted.Register(() =>
{
	versions.Confirm();
	var address = publicUrl?.ToString().TrimEnd('/') ?? app.Urls.FirstOrDefault() ?? url;
	if (!isLocal && publicUrl is null) app.Logger.LogWarning("Other computers can reach the panel at {Address}. Put it behind HTTPS before using it over the internet.", address);
	if (database.GetSetting(Settings.Password) is null)
	{
		var code = app.Services.GetRequiredService<SetupCode>().Value;
		app.Logger.LogInformation("Open {Address} to set up Boxkeeper. Setup code: {Code}", address, code);
		// After the # so that the code never reaches a server log.
		address += "/#setup=" + code;
	}
	else app.Logger.LogInformation("Boxkeeper is running at {Address}", address);

	if (builder.Configuration.GetValue("OpenBrowser", isLocal && Environment.UserInteractive)) OpenBrowser(address);
});

using var whenStopping = stopping.Token.Register(app.Lifetime.StopApplication);
var restarting = app.Services.GetRequiredService<Restarting>();
try { await app.RunAsync(); }
finally { database.Release(); }
if (!restarting.IsWanted) return 0;
if (Launcher.IsChild) return Launcher.Again;
return await launcher.RunAsync(isRestart: true);

static void OpenBrowser(string address)
{
	try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose(); }
	catch (Exception e) when (e is System.ComponentModel.Win32Exception or PlatformNotSupportedException or FileNotFoundException) { }
}

public partial class Program;
