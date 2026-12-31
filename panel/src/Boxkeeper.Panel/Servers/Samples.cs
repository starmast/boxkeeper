using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Servers;

/// <summary>How busy a server was for a few minutes, or longer when several are put together.</summary>
/// <param name="At">When that began.</param>
/// <param name="Players">The most at the same time. Null if the addon didn't say.</param>
/// <param name="Cpu">The average, in percent of one core. Null where the panel can't tell.</param>
/// <param name="Memory">The most, in bytes. Null where the panel can't tell.</param>
public sealed record Sample(long At, int? Players, double? Cpu, long? Memory);

/// <summary>Writes down how busy each server is, for the charts. There is nothing about who was playing in it.</summary>
public sealed class Samples(ServerList servers, Database database, Patience patience, TimeProvider clock, ILogger<Samples> logger) : BackgroundService
{
	/// <summary>How many seconds are put together.</summary>
	public const int Step = 300;

	private sealed class Slot(long at)
	{
		private int? _players;
		private long? _memory;
		private double _cpu;
		private int _measured;

		public long At => at;

		public void Add(int? players, Usage? usage)
		{
			if (players > (_players ?? -1)) _players = players;
			if (usage is null) return;
			_cpu += usage.Cpu;
			_measured++;
			_memory = Math.Max(_memory ?? 0, usage.Memory);
		}

		/// <summary>Null when the server was off, so that the chart has a gap there.</summary>
		public Sample? Result => _players is null && _measured == 0 ? null : new Sample(at, _players, _measured == 0 ? null : _cpu / _measured, _memory);
	}

	private readonly Dictionary<string, Slot> _slots = [];

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		try
		{
			while (true)
			{
				await Task.Delay(patience.Sample, stoppingToken);
				try { Look(); }
				catch (DatabaseException) { }
				catch (Exception e) { logger.LogError(e, "Couldn't write down how busy the servers are."); }
			}
		}
		catch (OperationCanceledException) { }
		try
		{
			foreach (var (id, slot) in _slots) Save(id, slot);
		}
		catch (DatabaseException) { }
	}

	private void Look()
	{
		var at = clock.GetUtcNow().ToUnixTimeSeconds() / Step * Step;
		var all = servers.All;
		foreach (var server in all.Select(s => s.Game))
		{
			if (!_slots.TryGetValue(server.Id, out var slot) || slot.At != at)
			{
				if (slot is not null) Save(server.Id, slot);
				_slots[server.Id] = slot = new Slot(at);
			}
			slot.Add(server.Status == ServerStatus.Online ? server.Snapshot?.Players.Count : null, server.Power?.Measure());
		}
		foreach (var gone in _slots.Keys.Except(all.Select(s => s.Game.Id)).ToList()) _slots.Remove(gone);
	}

	private void Save(string id, Slot slot)
	{
		if (slot.Result is not { } sample || servers.Find(id) is not { } server) return;
		database.AddSample(id, sample);
		server.Game.Announce("samples");
	}
}
