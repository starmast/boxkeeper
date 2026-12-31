using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Storage;

/// <summary>What the panel does once a day to keep its own data in order. The first time is right after the start.</summary>
public sealed class Upkeep(Database database, PanelCopies copies, Patience patience, TimeProvider clock, ILogger<Upkeep> logger) : BackgroundService
{
	private static readonly TimeSpan Often = TimeSpan.FromDays(1);

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		var next = DateTimeOffset.MinValue;
		try
		{
			while (true)
			{
				if (clock.GetUtcNow() is var now && now >= next)
				{
					try
					{
						database.DeleteOld(now);
						next = now + Often;
					}
					catch (DatabaseException) { } // It is away. The next look tries again.
					catch (Exception e)
					{
						logger.LogError(e, "Couldn't delete old data.");
						next = now + Often;
					}
				}
				copies.Look(clock.GetUtcNow()); // Afterwards, so that they don't have the old data either.
				await Task.Delay(patience.Upkeep, clock, stoppingToken);
			}
		}
		catch (OperationCanceledException) { }
	}
}
