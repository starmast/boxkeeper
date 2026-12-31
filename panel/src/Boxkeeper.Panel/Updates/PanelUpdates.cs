using System.Text.Json;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Updates;

/// <summary>Looks for new versions of the panel once a day, and installs them when the owner says so. The addon comes with the panel.</summary>
public sealed class PanelUpdates(
	Database database, ServerList servers, ReleaseSource source, Versions versions, Restarting restarting, IHttpClientFactory http, Patience patience, TimeProvider clock, ILogger<PanelUpdates> logger)
	: BackgroundService
{
	private static readonly TimeSpan Between = TimeSpan.FromDays(1);

	/// <summary>"tell" shows the owner that there is a new version, "install" also installs it when nobody is playing, and "off" doesn't look.</summary>
	public static readonly string[] Modes = ["tell", "install", "off"];

	private int _isBusy;
	private DateTimeOffset _lastTry = DateTimeOffset.MinValue, _lastFailure = DateTimeOffset.MinValue;
	private readonly CancellationTokenSource _closing = new();

	private sealed record Pending(string From, string To, Actor? By);

	public string Mode => database.GetSetting(Settings.UpdateMode) ?? "tell";

	/// <summary>What is going on, such as "Downloading, 40%", or null.</summary>
	public Text? Busy { get; private set; }

	/// <summary>Why the last update didn't work, or null.</summary>
	public string? Problem => database.GetSetting(Settings.UpdateProblem);

	public Version? Newest => Version.TryParse(database.GetSetting(Settings.UpdateNewest), out var version) ? version : null;

	public bool IsNew => Newest > Versions.Own;

	public DateTimeOffset? CheckedAt => long.TryParse(database.GetSetting(Settings.UpdateCheckedAt), out var at) ? DateTimeOffset.FromUnixTimeSeconds(at) : null;

	public ReleaseSource Source => source;

	public void Use(string mode) => database.SetSetting(Settings.UpdateMode, mode);

	public override async Task StartAsync(CancellationToken cancellationToken)
	{
		TellHowItWent();
		await base.StartAsync(cancellationToken);
	}

	/// <summary>Writes down what came of the update that the panel closed for.</summary>
	private void TellHowItWent()
	{
		if (database.GetSetting(Settings.UpdatePending) is not { } json) return;
		database.SetSetting(Settings.UpdatePending, null);
		var pending = JsonSerializer.Deserialize<Pending>(json, ProtocolJson.Options)!;
		if (Versions.Own >= Version.Parse(pending.To))
		{
			database.SetSetting(Settings.UpdateProblem, null);
			database.AddPanelActivity(Database.PanelItself, "panel.updated", pending.By, $"{ServerControl.Who(pending.By)} updated Boxkeeper from {pending.From} to {Versions.Own}.");
			return;
		}
		Fail($"Version {pending.To} didn't start on this computer, so version {Versions.Own} is running again. The panel's window or log shows why.");
	}

	private void Fail(Text problem)
	{
		database.SetSetting(Settings.UpdateProblem, problem.In(database.Language));
		database.AddPanelActivity(Database.PanelItself, "panel.problem", null, $"The update of Boxkeeper didn't work. {problem}");
		logger.LogWarning("The update didn't work. {Problem}", problem);
	}

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		try
		{
			while (true)
			{
				await Task.Delay(patience.UpdateLook, clock, stoppingToken);
				versions.DeleteOldCopy(clock.GetUtcNow());
				if (source.Address is null || Mode == "off") continue;
				if (clock.GetUtcNow() - _lastTry > Between && !(clock.GetUtcNow() - CheckedAt < Between))
				{
					try { await LookAsync(stoppingToken); }
					catch (Exception e) when (IsUsual(e, stoppingToken)) { logger.LogInformation("Couldn't look for a new version: {Problem}", e.Message); }
				}
				var mayInstall = Mode == "install" && IsNew && !versions.HasFailed(Newest!) && clock.GetUtcNow() - _lastFailure > Between;
				if (mayInstall && IsNobodyDisturbed) Begin(null);
			}
		}
		catch (OperationCanceledException) { }
	}

	/// <summary>The servers that stop when the panel closes.</summary>
	public IEnumerable<RunningServer> Affected => servers.All.Where(s => s.Game.Config.IsLocal && s.Game.Power is { IsRunning: true });

	/// <summary>Whether the panel can restart without anyone noticing: nobody is playing where it would stop the server, and it isn't in the middle of something.</summary>
	private bool IsNobodyDisturbed => BusyServer() is null && Affected.All(s => s.Control.IsQuiet);

	/// <summary>Asks for the newest version there is.</summary>
	public async Task<Release> LookAsync(CancellationToken cancel)
	{
		_lastTry = clock.GetUtcNow();
		using var client = Client();
		var release = await source.NewestAsync(client, cancel);
		if (release.Version != Newest) database.SetSetting(Settings.UpdateProblem, null); // That was about another version.
		database.SetSetting(Settings.UpdateNewest, release.Version.ToString());
		database.SetSetting(Settings.UpdateCheckedAt, clock.GetUtcNow().ToUnixTimeSeconds().ToString());
		return release;
	}

	private HttpClient Client()
	{
		var client = http.CreateClient("downloads");
		client.DefaultRequestHeaders.UserAgent.ParseAdd("Boxkeeper");
		return client;
	}

	/// <summary>What can go wrong with a download, in words that make sense to the owner. Anything else is a mistake in the panel.</summary>
	public static bool IsUsual(Exception e, CancellationToken cancel) =>
		e is ProblemException or DatabaseException or HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException || (e is OperationCanceledException && !cancel.IsCancellationRequested);

	/// <summary>Downloads the newest version and restarts as that one, without anyone waiting for it. Returns why it can't start, or null.</summary>
	/// <param name="by">Who wants that, or null when the panel does it by itself. Then it may put it off.</param>
	public Text? Begin(Actor? by)
	{
		if (source.Address is null) return source.Problem;
		if (BusyServer() is { } problem) return problem;
		if (Interlocked.Exchange(ref _isBusy, 1) == 1) return $"The panel is already updating.";
		Busy = $"Looking for the newest version";
		_ = Task.Run(() => InstallAsync(by, _closing.Token));
		return null;
	}

	private Text? BusyServer() =>
		servers.All.FirstOrDefault(s => s.Control.Busy is not null) is { } server ? (Text)$"Wait a moment. The panel is busy with {server.Game.DisplayName}: {server.Control.Busy}." : null;

	private async Task InstallAsync(Actor? by, CancellationToken cancel)
	{
		try
		{
			database.SetSetting(Settings.UpdateProblem, null);
			var release = await LookAsync(cancel);
			if (release.Version <= Versions.Own) throw new ProblemException($"This is already the newest version.");
			using var client = Client();
			using var fresh = await versions.DownloadAsync(client, source.Download(release), release, percent => Busy = $"Downloading, {percent}%", cancel);

			// That took a while. In the meantime people may have come, or someone may have begun something. Cutting that short could break a server.
			if (by is null && !IsNobodyDisturbed)
			{
				logger.LogInformation("Version {Version} waits until nobody is playing and no server is busy.", release.Version);
				fresh.Dispose(); // Before the next try, which uses the same folder.
				Busy = null;
				_isBusy = 0;
				return;
			}
			if (BusyServer() is { } problem) throw new ProblemException(problem);
			Busy = $"Restarting";
			var affected = Affected.ToList();
			await Task.WhenAll(affected.Select(s => s.Control.TellPlayersAsync($"The server is restarting for an update. Come back in a minute.", cancel)));
			database.SetSetting(Settings.UpdatePending, JsonSerializer.Serialize(new Pending(Versions.Own.ToString(), release.Version.ToString(), by), ProtocolJson.Options));
			servers.StartNextTime(affected);

			// If the new version doesn't start, this one gets its data back as it was. In a database server it goes on with what is there, because new versions only add to it.
			if (database.IsFile) database.CopyTo(versions.DatabaseCopy);
			else File.Delete(versions.DatabaseCopy); // From before the data moved there.
			fresh.Use(); // Not before there is a copy, or a start in between could go back to one from an earlier update.
			logger.LogInformation("Restarting as version {Version}.", release.Version);
			restarting.Now(); // It stays busy until then.
		}
		catch (Exception e) when (e is not OperationCanceledException || !cancel.IsCancellationRequested)
		{
			if (!IsUsual(e, cancel)) logger.LogError(e, "The update went wrong.");
			if (by is null) _lastFailure = clock.GetUtcNow(); // Not again and again.
			try
			{
				database.SetSetting(Settings.UpdatePending, null);
				Fail(e is OperationCanceledException ? $"The download took too long." : e.Said());
			}
			catch (DatabaseException) { }
			Busy = null;
			_isBusy = 0;
		}
		catch (OperationCanceledException) { }
	}

	public override void Dispose()
	{
		_closing.Cancel();
		base.Dispose();
	}
}
