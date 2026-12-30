namespace Boxkeeper.Panel.Servers;

/// <summary>
/// Notices when Steam has a newer version of the game server. That matters soon: Steam updates the game of every player, and an
/// older server then lets nobody in.
/// </summary>
public sealed class GameVersions(ServerList servers, SteamCmd steam, Patience patience, ILogger<GameVersions> logger) : BackgroundService
{
	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		try
		{
			await Task.Delay(patience.UpdateLook, stoppingToken);
			while (true)
			{
				try { await LookAsync(stoppingToken); }
				catch (Exception e) when (e is not OperationCanceledException) { logger.LogInformation("Couldn't look for a new version of the game server: {Problem}", e.Message); }
				await Task.Delay(patience.GameVersions, stoppingToken);
			}
		}
		catch (OperationCanceledException) { }
	}

	private async Task LookAsync(CancellationToken cancel)
	{
		foreach (var server in servers.All.Where(s => s.Game.Config.IsLocal && SteamCmd.InstalledBuild(s.Game.Config.Folder) is not null))
			server.Control.HearNewest(await steam.LatestBuildAsync(cancel)); // Steam is only asked once for all of them.
	}
}
