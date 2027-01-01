using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Servers;

/// <summary>A server together with what looks after it.</summary>
public sealed class RunningServer(GameServer game, ServerControl control)
{
	public GameServer Game => game;
	public ServerControl Control => control;
	public CancellationTokenSource Stopping { get; } = new();
	public Task Loop { get; set; } = Task.CompletedTask;
}

/// <summary>All the servers in this panel. Keeps following each one until it is removed.</summary>
public sealed class ServerList(
	Database database, Connector connector, SteamCmd steam, Backups backups, Discord discord, SteamAccounts accounts, SharingStore sharing, PluginLinks links, PluginAddress plugins, Patience patience, TimeProvider clock, IDataProtectionProvider protection,
	IHostApplicationLifetime life, ILoggerFactory loggers)
	: IHostedService, IDisposable
{
	private readonly IDataProtector _secrets = protection.CreateProtector("Boxkeeper.Secrets");
	private readonly ILogger _logger = loggers.CreateLogger<ServerList>();
	private readonly ConcurrentDictionary<string, RunningServer> _servers = new();
	private readonly SemaphoreSlim _changing = new(1, 1);

	/// <summary>In the order they were added.</summary>
	public IReadOnlyList<RunningServer> All => [.. _servers.Values.OrderBy(s => s.Game.Id, StringComparer.Ordinal)];

	public RunningServer? Find(string? id) => id is not null && _servers.TryGetValue(id, out var server) ? server : null;

	/// <summary>Raised when a server is added, changed or removed.</summary>
	public event Action? Changed;

	/// <summary>Raised when something changed on one of the servers, with the name of the part, such as "bans".</summary>
	public event Action<GameServer, string>? Touched;

	public async Task StartAsync(CancellationToken cancellationToken)
	{
		var wereRunning = (database.GetSetting(NextStart) ?? "").Split(' ');
		var toStart = new List<RunningServer>();
		foreach (var json in database.Servers())
		{
			var config = Unlock(JsonSerializer.Deserialize<ServerConfig>(json, ProtocolJson.Options)!);
			var server = Run(config);

			// So that staff can sign in straight away. A host that doesn't answer must not hold up everything else.
			if (config.IsLocal) await RefreshAsync(server, cancellationToken);
			if (config.IsLocal && (config.StartWithPanel || wereRunning.Contains(config.Id))) toStart.Add(server);
			if (config is { IsLocal: true, LinkKey: not "" }) _ = server.Control.AwaitPluginAsync();
		}

		// Only once the panel itself works. If its address is taken, or a new version of it is broken, it closes again.
		life.ApplicationStarted.Register(() =>
		{
			foreach (var server in toStart) server.Control.StartWithPanel(isOff: wereRunning.Contains(server.Game.Id));
			try { database.SetSetting(NextStart, null); }
			catch (DatabaseException) { } // Then they are started once more the next time.
		});
	}

	private const string NextStart = "servers.next-start";

	/// <summary>Starts these along with the panel, but only the next time. They run now, and the panel is about to restart.</summary>
	public void StartNextTime(IEnumerable<RunningServer> servers) => database.SetSetting(NextStart, string.Join(' ', servers.Select(s => s.Game.Id)));

	public async Task StopAsync(CancellationToken cancellationToken) => await Task.WhenAll(_servers.Keys.ToList().Select(EndAsync));

	private RunningServer Run(ServerConfig config)
	{
		var game = new GameServer(config, server => connector.Connect(() => server.Config), database, patience, loggers.CreateLogger<GameServer>()) { SharedStaff = () => sharing.StaffFor(config.Id) };
		var control = new ServerControl(game, steam, backups, plugins, change => Find(config.Id) is { } there ? ChangeAsync(there, change) : Task.CompletedTask, patience, clock, loggers.CreateLogger<ServerControl>());
		var server = new RunningServer(game, control);
		game.Happened += e => discord.Tell(game, e);
		game.Happened += e => accounts.Hear(game, e);
		game.Changed += part => Touched?.Invoke(game, part);
		control.Watch();
		_servers[config.Id] = server;
		server.Loop = Task.Run(() => FollowAsync(server));
		return server;
	}

	private async Task FollowAsync(RunningServer server)
	{
		try
		{
			while (true)
			{
				if (await server.Game.WaitAsync(server.Stopping.Token)) await RefreshAsync(server, server.Stopping.Token);
				try
				{
					server.Game.DeleteOldLogs();
					await server.Control.TickAsync(server.Stopping.Token);
				}
				catch (DatabaseException) { }
				catch (ProblemException e) { server.Game.Log("panel.problem", null, $"Something scheduled didn't work: {e.Text}"); }
				catch (Exception e) when (!server.Stopping.IsCancellationRequested) { _logger.LogError(e, "The schedule of {Server} went wrong.", server.Game.Id); }
			}
		}
		catch (OperationCanceledException) { }
	}

	private async Task RefreshAsync(RunningServer server, CancellationToken cancel)
	{
		try { await server.Game.RefreshAsync(cancel); }
		catch (Exception e) when (!cancel.IsCancellationRequested) { _logger.LogError(e, "Couldn't read the files of {Server}.", server.Game.Id); }
	}

	/// <summary>Adds a server and starts following it.</summary>
	public async Task<RunningServer> AddAsync(ServerConfig config)
	{
		await _changing.WaitAsync();
		try
		{
			// Numbers keep the order. A number is never used again, because history belongs to it.
			var next = int.Parse(database.GetSetting(NextId) ?? "1");
			database.SetSetting(NextId, (next + 1).ToString());
			config = config with { Id = $"s{next:D3}" };
			Save(config);
			var server = Run(config);
			await RefreshAsync(server, CancellationToken.None);
			Changed?.Invoke();
			return server;
		}
		finally { _changing.Release(); }
	}

	private const string NextId = "servers.next";

	/// <summary>Changes a server's settings. Two people saving at once can't undo each other's change.</summary>
	public async Task ChangeAsync(RunningServer server, Func<ServerConfig, ServerConfig> change)
	{
		await _changing.WaitAsync();
		try
		{
			var before = server.Game.Config;
			var config = change(before) with { Id = server.Game.Id };
			Save(config);
			server.Game.UseConfig(config);
			if (config.PluginKey != before.PluginKey) links.Close(config.Id); // The plugin has to show the new one.
		}
		finally { _changing.Release(); }
		Changed?.Invoke();
	}

	/// <summary>Reaches a server in another way, such as with a new password. The panel lets go of the old connection first.</summary>
	public async Task MoveAsync(string id, HostAddress host)
	{
		await _changing.WaitAsync();
		try
		{
			if (Find(id) is not { } old) return;
			var config = old.Game.Config with { Host = host };
			Save(config);
			await EndAsync(id);
			await RefreshAsync(Run(config), CancellationToken.None);
		}
		finally { _changing.Release(); }
		Changed?.Invoke();
	}

	/// <summary>Stops following a server and forgets it. Its files stay where they are.</summary>
	public async Task RemoveAsync(string id)
	{
		await _changing.WaitAsync();
		try
		{
			var config = Find(id)?.Game.Config;
			await EndAsync(id);
			try { database.RemoveServer(id); }
			catch (DatabaseException) when (config is not null)
			{
				Run(config); // Otherwise it would only be back after the next start.
				throw;
			}
		}
		finally { _changing.Release(); }
		Changed?.Invoke();
	}

	private async Task EndAsync(string id)
	{
		if (!_servers.TryRemove(id, out var server)) return;
		server.Control.Dispose();
		await server.Stopping.CancelAsync();
		await server.Loop;
		await server.Game.DisposeAsync();
	}

	public void Dispose() => _changing.Dispose();

	private void Save(ServerConfig config) => database.SaveServer(config.Id, JsonSerializer.Serialize(Locked(config), ProtocolJson.Options));

	// Passwords and tokens are encrypted, so that a copy of the database alone doesn't give them away.

	private ServerConfig Locked(ServerConfig config) => Change(config, text => text == "" ? "" : _secrets.Protect(text));

	private ServerConfig Unlock(ServerConfig config)
	{
		var open = Open(config);
		return open with { PasswordLost = config.PasswordLost || (config.Password != "" && open.Password == "") };
	}

	private ServerConfig Open(ServerConfig config) => Change(config, text =>
	{
		if (text == "") return "";
		try { return _secrets.Unprotect(text); }
		catch (CryptographicException)
		{
			_logger.LogWarning("A saved password or token of {Server} can't be read any more. Enter it again in the settings.", config.Id);
			return "";
		}
	});

	private static ServerConfig Change(ServerConfig config, Func<string, string> change) => config with
	{
		Password = change(config.Password),
		Token = change(config.Token),
		LinkKey = change(config.LinkKey),
		Host = config.Host is { } host ? host with { Secret = change(host.Secret) } : null,
		Webhooks = [.. config.Webhooks.Select(w => w with { Url = change(w.Url) })],
	};
}
