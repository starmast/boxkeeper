using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Servers;

/// <summary>
/// Everything that starts, stops or replaces a server. Only one of these runs at a time, so an update can't meet a restart
/// or a restore halfway.
/// </summary>
/// <param name="change">Changes the server's settings.</param>
public sealed class ServerControl(
	GameServer server, SteamCmd steam, Backups backups, PluginAddress plugins, Func<Func<ServerConfig, ServerConfig>, Task> change, Patience patience, TimeProvider clock, ILogger logger) : IDisposable
{
	private const int MostCrashes = 3;
	private static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(10);

	private readonly SemaphoreSlim _turn = new(1, 1);
	private readonly CancellationTokenSource _closing = new();
	private readonly List<DateTimeOffset> _crashes = [];
	private int _isRepairing;
	private readonly Dictionary<string, Planned> _planned = [];

	/// <summary>How many messages each scheduled job has sent, because they take turns.</summary>
	private readonly Dictionary<string, int> _told = [];
	private DateTimeOffset? _emptySince;
	private string? _triedVersion;

	/// <param name="Told">The shortest warning already given, in minutes.</param>
	private sealed record Planned(ScheduledJob Job, DateTimeOffset Due, int Told);

	/// <summary>What is going on, such as "Updating", or null.</summary>
	public Text? Busy { get; private set; }

	/// <summary>Why the last piece of background work failed, or null.</summary>
	public Text? Problem { get; private set; }

	/// <summary>The version of the game server that Steam has, if this server has an older one.</summary>
	public string? NewVersion { get; private set; }

	/// <summary>Whether the server runs and nobody has been playing for a while. False when the addon can't say who is there.</summary>
	public bool IsQuiet => _emptySince is { } since && clock.GetUtcNow() - since >= patience.Quiet;

	/// <summary>Compares the installed version with Steam's newest one, and says so once if that is another one.</summary>
	public void HearNewest(string? newest)
	{
		if (newest is null) return;
		var version = server.Config.IsLocal && SteamCmd.InstalledBuild(server.Config.Folder) is { } installed && installed != newest ? newest : null;
		if (version == NewVersion) return;
		NewVersion = version;
		if (version is not null && server.IsNews("new-version", version))
			server.Log("panel.new-version", null, $"There is a new version of the game server. Until it is installed, players with the newest game can't join.");
		server.Announce("server");
	}

	public void Watch()
	{
		if (server.Power is not { } power) return;
		power.Crashed += () => _ = AfterCrashAsync();
		power.Line += line =>
		{
			line = ConsoleLog.Clean(line);
			if (AddonInstaller.IsCompileError(line)) _ = AfterCompileErrorAsync();
			else if (PluginInstaller.IsCompileError(line)) NoticeUnfitPlugin();
		};
	}

	/// <summary>Does something that takes a while, without anyone waiting for it. Returns why it can't start, or null.</summary>
	public Text? Begin(Text what, Func<CancellationToken, Task> work)
	{
		if (!_turn.Wait(0)) return Occupied();
		_ = FinishAsync(what, work);
		return null;
	}

	private async Task FinishAsync(Text what, Func<CancellationToken, Task> work)
	{
		try { await HoldingTurnAsync(what, TryAsync); }
		catch (OperationCanceledException) { }

		// The problem has to be there before the panel stops being busy. Otherwise this looks like a success for a moment.
		async Task TryAsync(CancellationToken cancel)
		{
			try { await work(cancel); }
			catch (Exception e) when (e is not OperationCanceledException)
			{
				if (e is not (ProblemException or DatabaseException)) logger.LogError(e, "{What} failed.", what);
				Problem = e.Said();
				server.Log("panel.problem", null, $"This didn't work: {what}. {Problem}");
			}
		}
	}

	/// <summary>Does something quick, and waits for it.</summary>
	public async Task RunAsync(Text what, Func<CancellationToken, Task> work)
	{
		if (!_turn.Wait(0)) throw new ProblemException(Occupied());
		await HoldingTurnAsync(what, work);
	}

	private Text Occupied() => $"Wait a moment. The panel is busy: {Busy ?? $"Finishing something else"}.";

	private async Task HoldingTurnAsync(Text what, Func<CancellationToken, Task> work)
	{
		try
		{
			Busy = what;
			Problem = null;
			server.Announce("server");
			await work(_closing.Token);
		}
		finally
		{
			Busy = null;
			_turn.Release();
			server.Announce("server");
		}
	}

	private IServerPower Power => server.Power ?? throw new ProblemException($"The panel can't start or stop this server.");

	/// <summary>Why the panel can't stop a server that it doesn't see running.</summary>
	private Text NotRunning() => Power.SeesEverything ? (Text)$"The server isn't running." : $"The panel didn't start this server, so it can't stop it.";

	/// <summary>Starts the server, with this panel's edition of the addon if the panel put it there.</summary>
	private async Task PowerOnAsync(CancellationToken cancel)
	{
		if (server.Config is { IsLocal: true, PasswordLost: true })
			throw new ProblemException($"The password for joining can't be read any more, which happens after moving the panel. Enter it again in the settings, or remove it.");
		if (AddonInstaller.Problem(server.Config) is null && await AddonInstaller.LookAsync(server.Files, server.Config, cancel) == AddonInstaller.State.Old)
		{
			await BackUpBeforeUpdateAsync(cancel);
			await PutAddonAsync(cancel);
			server.Log("panel.addon", null, $"The addon was updated to {AddonInstaller.Version}.");
		}
		await UpdatePluginAsync(cancel);
		IsPluginUnfit = false;
		await Power.StartAsync(cancel);
	}

	/// <summary>
	/// A newer addon can change the saved lists so that an older one can't read them. At a host this would take too long, so there it is up to the owner.
	/// </summary>
	private async Task BackUpBeforeUpdateAsync(CancellationToken cancel)
	{
		if (!server.Config.IsLocal) return;
		try
		{
			await backups.CreateAsync(server, "before-update", cancel);
			server.Announce("backups");
		}
		catch (Exception e) when (e is ProblemException or IOException or UnauthorizedAccessException) { logger.LogInformation("No backup before the update: {Problem}", e.Message); }
	}

	/// <summary>Puts the addon in place, and the modules that come with it if the server uses them.</summary>
	private async Task PutAddonAsync(CancellationToken cancel)
	{
		await AddonInstaller.InstallAsync(server.Files, server.Config, cancel);
		await Modules.UpdateAsync(server, cancel);
		await UpdatePluginAsync(cancel);
	}

	/// <summary>Whether the server said that the plugin for the live connection doesn't fit this version of the game. It runs without it then.</summary>
	public bool IsPluginUnfit { get; private set; }

	private void NoticeUnfitPlugin()
	{
		IsPluginUnfit = true;
		if (server.IsNews("plugin-unfit", PluginInstaller.Label)) // Not at every start.
			server.Log("panel.problem", null, $"The live connection doesn't fit this version of the game, so the panel uses the server's files instead. The next version of Boxkeeper brings it back.");
		server.Announce("server");
	}

	/// <summary>Puts the plugin for the live connection on the server, with a new key. Restarts a server that the panel started.</summary>
	public Text? AddPlugin(Actor by) => PluginInstaller.Problem(server.Config) ?? Begin($"Adding the live connection", async cancel =>
	{
		// Before the server stops for it.
		var address = await plugins.ForAsync(server.Config, cancel);
		if (await PluginInstaller.ProblemAsync(server.Files, cancel) is { } problem) throw new ProblemException(problem);

		var wasRunning = server.Power?.IsRunning ?? false;
		if (wasRunning)
		{
			await TellPlayersAsync($"The server is restarting. Come back in a minute.", cancel);
			await Power.StopAsync(cancel);
		}
		try
		{
			var key = PluginLinks.NewKey();
			await PluginInstaller.InstallAsync(server.Files, cancel);
			foreach (var folder in await SettingsFoldersAsync(cancel)) await PluginInstaller.PointAsync(server.Files, folder, address, key, cancel);
			await change(c => c with { LinkKey = key });
			server.Log("panel.addon", by, $"{by.Name} added the live connection.");
		}
		finally { if (wasRunning) await PowerOnAsync(cancel); }
	});

	/// <summary>Takes the plugin for the live connection off the server. The link ends at once, and the server needs no restart.</summary>
	public Text? RemovePlugin(Actor by) => Begin($"Removing the live connection", async cancel =>
	{
		await PluginInstaller.RemoveAsync(server.Files, await SettingsFoldersAsync(cancel), cancel);
		await change(c => c with { LinkKey = "" });
		server.Log("panel.addon", by, $"{by.Name} removed the live connection.");
	});

	/// <summary>Where the plugin looks for its settings: in the gamemode that runs now, and the one that starts next if that is another one.</summary>
	private async Task<IReadOnlyList<string>> SettingsFoldersAsync(CancellationToken cancel)
	{
		var now = await server.AddonFolderAsync(cancel);
		return ServerConfig.IsIdent(server.Config.Game) && AddonFiles.FolderOf(server.Config.Game) is var next && next != now ? [now, next] : [now];
	}

	/// <summary>
	/// Keeps the plugin as new as the panel, and tells it where the panel is now. Only where someone has added it. Nothing depends on it, so if this goes
	/// wrong, the server starts all the same.
	/// </summary>
	private async Task UpdatePluginAsync(CancellationToken cancel)
	{
		if (server.Config is not { LinkKey: not "" and var key }) return;
		try
		{
			var state = await PluginInstaller.LookAsync(server.Files, cancel);
			if (state == AddonInstaller.State.None) return; // Someone took it away.
			if (state == AddonInstaller.State.Old) await PluginInstaller.InstallAsync(server.Files, cancel);
			var address = await plugins.ForAsync(server.Config, cancel);
			foreach (var folder in await SettingsFoldersAsync(cancel)) await PluginInstaller.PointAsync(server.Files, folder, address, key, cancel);
		}
		catch (Exception e) when (e is ProblemException or IOException or UnauthorizedAccessException)
		{
			server.Log("panel.problem", null, $"The live connection couldn't be prepared, so the panel uses the server's files instead. {e.Said()}");
		}
	}

	/// <summary>For a server on this computer that may be running already when the panel starts: lets its plugin call, if it has one.</summary>
	public async Task AwaitPluginAsync()
	{
		try
		{
			var address = await plugins.ForAsync(server.Config, _closing.Token);
			foreach (var folder in await SettingsFoldersAsync(_closing.Token)) await PluginInstaller.PointAsync(server.Files, folder, address, server.Config.LinkKey, _closing.Token);
		}
		catch (Exception e) when (e is ProblemException or IOException or UnauthorizedAccessException or OperationCanceledException) { logger.LogInformation("The plugin of {Server} can't call now: {Problem}", server.Id, e.Message); }
	}

	/// <summary>Puts the addon on the server, or updates it. Restarts a running server.</summary>
	public Text? InstallAddon(Actor by) => AddonInstaller.Problem(server.Config) ?? Begin($"Installing the addon", async cancel =>
	{
		var wasRunning = server.Power?.IsRunning ?? false;
		if (server.Power is null) await Task.Delay(patience.FilePoll * 3, cancel); // Only a second heartbeat shows for sure that it runs.
		if (server.Status == ServerStatus.Unreachable) throw new ProblemException(server.Trouble!);
		if (server.Status != ServerStatus.Offline && !wasRunning)
			throw new ProblemException(server.Power is null ? (Text)$"Stop the server at your host first, then install the addon." : $"Stop the server first. The panel didn't start it, so it can't stop it.");
		if (wasRunning)
		{
			await TellPlayersAsync($"The server is restarting. Come back in a minute.", cancel);
			await Power.StopAsync(cancel);
		}
		await PutAddonAsync(cancel);
		server.Log("panel.addon", by, $"{by.Name} installed the addon, version {AddonInstaller.Version}.");
		if (wasRunning) await PowerOnAsync(cancel);
	});

	/// <summary>Starts the server along with the panel, unless it has been running all along.</summary>
	/// <param name="isOff">The panel stopped it itself just before it closed, so there is no need to wait and see.</param>
	public Text? StartWithPanel(bool isOff) => Begin($"Starting", async cancel => { if (isOff || !await IsRunningAsync(cancel)) await PowerOnAsync(cancel); });

	/// <summary>
	/// Whether the server is running, also when the panel didn't start it. When the panel and its servers restart together, the
	/// last heartbeat can still look recent. A server that is really there soon sends another one.
	/// </summary>
	private async Task<bool> IsRunningAsync(CancellationToken cancel)
	{
		if (!Power.IsRunning) await IsAnsweringAsync(cancel);
		return Power.IsRunning || server.Status is ServerStatus.Online or ServerStatus.Starting or ServerStatus.Unprotected or ServerStatus.Outdated;
	}

	/// <summary>Whether the addon is alive. Its last heartbeat can be from before the server stopped, so this waits for another one.</summary>
	private async Task<bool> IsAnsweringAsync(CancellationToken cancel)
	{
		var heard = server.LastHeard;
		while (server.Status == ServerStatus.Online && server.LastHeard == heard) await Task.Delay(100, cancel);
		return server.Status == ServerStatus.Online;
	}

	public Task StartAsync(Actor? by) => RunAsync($"Starting", async cancel =>
	{
		if (await IsRunningAsync(cancel)) throw new ProblemException($"The server is already running.");
		await PowerOnAsync(cancel);
		lock (_crashes) _crashes.Clear();
		server.Log("panel.start", by, $"{Who(by)} started the server.");
	});

	public Task StopAsync(Actor? by) => RunAsync($"Stopping", async cancel =>
	{
		if (!Power.IsRunning) throw new ProblemException(NotRunning());
		server.Log("panel.stop", by, $"{Who(by)} stopped the server.");
		await Power.StopAsync(cancel);
	});

	public Text? Restart(Actor? by, bool update = false)
	{
		if (!Power.IsRunning) return NotRunning();
		return Begin($"Restarting", async cancel =>
		{
			server.Log("panel.restart", by, by is null ? (Text)$"The server is restarting on schedule." : $"{by.Name} restarted the server.");
			await TellPlayersAsync($"The server is restarting now. Come back in a minute.", cancel);
			await Power.StopAsync(cancel);
			try { if (update) await InstallNewAsync(cancel); }
			catch (ProblemException e) { server.Log("panel.problem", null, $"The update didn't work, so the old version was started: {e.Text}"); }
			await PowerOnAsync(cancel);
		});
	}

	/// <summary>Installs the server, or updates it. Starts it again if it was running.</summary>
	public Text? Update(Actor? by, bool isNew = false) => !server.Config.IsLocal ? $"The host installs and updates this server." : Begin(isNew ? (Text)$"Installing the server" : $"Updating", async cancel =>
	{
		var wasRunning = server.Power?.IsRunning ?? false;
		if (server.Status != ServerStatus.Offline && !wasRunning) throw new ProblemException($"Stop the server first. The panel didn't start it, so it can't stop it.");
		if (wasRunning)
		{
			await TellPlayersAsync($"The server is restarting for an update. Come back in a few minutes.", cancel);
			await Power.StopAsync(cancel);
		}
		try { await InstallAsync(cancel); }
		catch (ProblemException e) when (wasRunning && LocalConnection.FindProgram(server.Config.Folder) is not null)
		{
			await PowerOnAsync(cancel);
			throw new ProblemException(e.Text + $"The server was started again as it was.", e);
		}
		server.Log("panel.update", by, isNew ? (Text)$"The server was installed." : $"{Who(by)} updated the server.");
		if (isNew && AddonInstaller.Problem(server.Config) is null)
		{
			try { await PutAddonAsync(cancel); }
			catch (ProblemException e) { server.Log("panel.problem", null, $"The addon couldn't be installed: {e.Text}"); }
		}
		if (wasRunning || isNew) await PowerOnAsync(cancel);
	});

	private async Task InstallAsync(CancellationToken cancel)
	{
		var what = Busy;
		Text? shown = null;
		await steam.InstallAsync(server.Config.Folder, line =>
		{
			server.Console.Add(line);
			if (SteamCmd.ProgressIn(line) is not { } progress || progress == shown) return;
			shown = progress;
			Busy = $"{what}, {progress}";
			server.Announce("server");
		}, cancel);
		NewVersion = null;
	}

	private async Task InstallNewAsync(CancellationToken cancel)
	{
		if (!server.Config.IsLocal || SteamCmd.InstalledBuild(server.Config.Folder) is not { } installed) return;
		if (await steam.LatestBuildAsync(cancel) is not { } latest || latest == installed) return;
		await InstallAsync(cancel);
		server.Log("panel.update", null, $"A new version of the server was installed.");
	}

	public Text? BackUp(Actor? by) => Begin($"Backing up", async cancel =>
	{
		var missed = await backups.CreateAsync(server, by is null ? "scheduled" : "manual", cancel);
		Text made = by is null ? (Text)$"A scheduled backup was made." : $"{by.Name} made a backup.";
		server.Log("panel.backup", by, missed == 0 ? made : made + Text.Count(missed, "One file couldn't be read and isn't in it.", $"{missed} files couldn't be read and aren't in it."));
		server.Announce("backups");
	});

	public Text? Restore(Actor by, string name) => server.Config.Kind == "plugin" ? $"The plugin only works while the server runs, and a backup has to go back while it is off. Download the backup and put the files back at your host." : Begin($"Restoring a backup", async cancel =>
	{
		var wasRunning = server.Power?.IsRunning ?? false;
		if (server.Status == ServerStatus.Unreachable) throw new ProblemException(server.Trouble!);
		if (server.Status != ServerStatus.Offline && !wasRunning) throw new ProblemException($"Stop the server first. It would overwrite the restored files.");
		if (wasRunning)
		{
			await TellPlayersAsync($"The server is restarting. Come back in a minute.", cancel);
			await Power.StopAsync(cancel);
		}
		// In case this turns out to be the wrong one.
		await backups.CreateAsync(server, "before-restore", cancel, needed: name);
		await backups.RestoreAsync(server, name, cancel);
		server.Log("panel.restore", by, $"{by.Name} restored the backup {name}.");
		server.Announce("backups");
		if (wasRunning) await PowerOnAsync(cancel);
	});

	/// <summary>Shows a message in the game, and gives people a moment to read it.</summary>
	public async Task TellPlayersAsync(Text text, CancellationToken cancel)
	{
		if (server.Status != ServerStatus.Online || server.Snapshot is not { Players.Count: > 0 }) return;
		await server.SendAsync(Scheduler, "announce", new CommandArgs(Text: text.In(server.Language)), cancel);
		await Task.Delay(TimeSpan.FromSeconds(3), clock, cancel);
	}

	public static Text Who(Actor? by) => by?.Name is { } name ? Text.Raw(name) : $"The panel";

	private static readonly Actor Scheduler = new("console", null, "Boxkeeper");

	private async Task AfterCrashAsync()
	{
		try
		{
			var (now, stopped) = (clock.GetUtcNow(), server.Power?.StoppedAt);
			server.Log("panel.crash", null, server.Power?.LastFailure ?? $"The server stopped by itself.");
			server.Announce("server");
			if (!server.Config.RestartAfterCrash) return;

			int crashes;
			lock (_crashes)
			{
				_crashes.RemoveAll(c => now - c > CrashWindow);
				_crashes.Add(now);
				crashes = _crashes.Count;
			}
			if (crashes > MostCrashes)
			{
				server.Log("panel.problem", null, $"The server keeps stopping, so it wasn't started again. That was {crashes} times in {CrashWindow.TotalMinutes:0} minutes.");
				return;
			}
			await Task.Delay(patience.AfterCrash, _closing.Token);

			// The panel may be busy, such as with a backup. Someone may also have started the server in the meantime, and even stopped it again.
			await _turn.WaitAsync(_closing.Token);
			await FinishAsync($"Starting again after a crash", async cancel => { if (!Power.IsRunning && Power.StoppedAt == stopped) await PowerOnAsync(cancel); });
		}
		catch (OperationCanceledException) { }
		catch (Exception e) { logger.LogError(e, "Couldn't start the server again after a crash."); }
	}

	/// <summary>
	/// A game update can break the compiled part of the addon, and then the server has no gamemode. It runs without that part, so this
	/// takes it out. Players can write in the console too, but nobody can be on a server that didn't load, and the addon doesn't answer.
	/// </summary>
	private async Task AfterCompileErrorAsync()
	{
		if (Interlocked.Exchange(ref _isRepairing, 1) == 1) return; // One mistake can give several errors.
		try
		{
			await _turn.WaitAsync(_closing.Token);
			await FinishAsync($"Starting without the part that recognises hardware", async cancel =>
			{
				await Task.Delay(patience.AfterCrash, cancel); // Until everything about it is in the console.
				if (!Power.IsRunning || await IsAnsweringAsync(cancel) || !await AddonInstaller.TakeOutCompiledAsync(server.Files, server.Config, cancel)) return;
				server.Log("panel.problem", null, $"The server didn't start, because the part of Boxkeeper that recognises hardware doesn't fit this version of the game. " +
					$"It was taken out, and the server starts again. Computers are still recognised by their saved ID. The next version of Boxkeeper brings it back.");
				await Power.StopAsync(cancel);
				await PowerOnAsync(cancel);
			});
		}
		catch (OperationCanceledException) { }
		finally { _isRepairing = 0; }
	}

	/// <summary>Does whatever the schedule says is due.</summary>
	public async Task TickAsync(CancellationToken cancel)
	{
		var now = clock.GetUtcNow();
		_emptySince = server.Status == ServerStatus.Online && server.Snapshot is { Players.Count: 0 } ? _emptySince ?? now : null;
		if (server.Config.AutoUpdate && NewVersion is { } version && version != _triedVersion && IsQuiet && server.Power is { IsRunning: true } && Update(null) is null)
			_triedVersion = version; // Only once, or a server whose update fails would restart again and again.

		foreach (var gone in _planned.Keys.Except(server.Config.Schedule.Select(j => j.Id)).ToList()) _planned.Remove(gone);
		foreach (var job in server.Config.Schedule)
		{
			if (!job.Enabled) { _planned.Remove(job.Id); continue; }
			if (!_planned.TryGetValue(job.Id, out var plan) || plan.Job != job) plan = new Planned(job, job.Next(now, clock.LocalTimeZone), int.MaxValue);

			if (now >= plan.Due)
			{
				// Long overdue means the computer was asleep. Restarting in the middle of the day would be a surprise.
				if (now - plan.Due < TimeSpan.FromMinutes(5)) await DoAsync(job, cancel);
				plan = new Planned(job, job.Next(now, clock.LocalTimeZone), int.MaxValue);
			}
			else if (job.Kind == "restart")
			{
				var due = job.Warnings.Where(w => w < plan.Told && now >= plan.Due - TimeSpan.FromMinutes(w)).ToList();
				if (due.Count > 0)
				{
					var left = (int)Math.Ceiling((plan.Due - now).TotalMinutes);
					plan = plan with { Told = due.Min() };
					if (server.Status == ServerStatus.Online && server.Power is { IsRunning: true })
						Announce(Text.Count(left, "The server restarts in 1 minute.", $"The server restarts in {left} minutes.").In(server.Language));
				}
			}
			_planned[job.Id] = plan;
		}
	}

	/// <summary>Tells everyone something without waiting for the answer, because the same loop that does what is due also reads the answers.</summary>
	private void Announce(string text, bool isQuiet = false)
	{
		_ = Task.Run(async () =>
		{
			try { await server.SendAsync(Scheduler, "announce", new CommandArgs(Text: text) { Quiet = isQuiet ? true : null }, _closing.Token); }
			catch (OperationCanceledException) { }
			catch (Exception e) { logger.LogError(e, "Couldn't tell the players of {Server} something.", server.Id); }
		});
	}

	/// <summary>When a scheduled job happens next, or null when it is off.</summary>
	public DateTimeOffset? NextTime(ScheduledJob job) => job.Enabled ? job.Next(clock.GetUtcNow(), clock.LocalTimeZone) : null;

	private async Task DoAsync(ScheduledJob job, CancellationToken cancel)
	{
		Text? problem = null;
		if (job.Kind == "backup") problem = BackUp(null);
		else if (job.Kind == "message")
		{
			if (server.Status != ServerStatus.Online || server.Snapshot is not { Players.Count: > 0 }) return;
			var turn = _told.GetValueOrDefault(job.Id);
			_told[job.Id] = turn + 1;
			Announce(job.Messages[turn % job.Messages.Count], isQuiet: true);
		}
		else if (server.Power is not { IsRunning: true } power) return; // It is off on purpose, so leave it off.
		else if (job.Kind == "restart") problem = Restart(null, job.Update);
		else
		{
			await power.SendAsync(job.Command, cancel);
			server.Console.Add("> " + job.Command + "  (scheduled)");
			server.Log("panel.console", null, $"Scheduled command: {server.Console.Hide(job.Command)}");
		}
		if (problem is not null) server.Log("panel.problem", null, $"Something scheduled was skipped. {problem}");
	}

	public void Dispose()
	{
		_closing.Cancel();
	}
}
