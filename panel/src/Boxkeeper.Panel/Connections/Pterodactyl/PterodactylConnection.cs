using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Connections.Pterodactyl;

/// <summary>A rented server whose host uses the Pterodactyl or Pelican panel.</summary>
public sealed class PterodactylConnection : IServerConnection
{
	private readonly PterodactylPower _power;

	public PterodactylConnection(HostPanel host, HostAddress address, Patience patience, ILogger logger)
	{
		Files = new PterodactylFiles(host, address.ServerId, address.Folder);
		Pace = patience.HostPoll;
		_power = new PterodactylPower(host, address.ServerId, patience, logger);
	}

	public IServerFiles Files { get; }
	public IServerPower Power => _power;
	public TimeSpan Pace { get; }
	public bool ReadsAreLogged => true;
	public Text? Trouble => null;

	public Task LookAsync(CancellationToken cancel) => _power.LookAsync(cancel);

	public ValueTask DisposeAsync() => _power.DisposeAsync();
}
