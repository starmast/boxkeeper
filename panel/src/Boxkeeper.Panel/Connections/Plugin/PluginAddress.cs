using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Connections.Plugin;

/// <summary>Where game servers with the plugin find this panel.</summary>
/// <param name="publicUrl">The address people use, if the owner has set one.</param>
/// <param name="door">For servers on this computer, which don't need that.</param>
public sealed class PluginAddress(Uri? publicUrl, LocalDoor door)
{
	// s&box only opens web links to names, not to numbers. On the same computer it only allows these ports.
	private static readonly int[] LocalPorts = [80, 443, 8080, 8443];

	/// <summary>The panel's name on the internet, or null.</summary>
	public string? Host => publicUrl?.Host;

	/// <summary>Such as "wss://panel.example.com/api/link", or null when servers on other computers can't reach the panel.</summary>
	public string? Link => publicUrl switch
	{
		{ Scheme: "https", HostNameType: UriHostNameType.Dns } => $"wss://{publicUrl.Authority}/api/link",
		{ Scheme: "http", Host: "localhost" } when LocalPorts.Contains(publicUrl.Port) => $"ws://{publicUrl.Authority}/api/link", // For trying it out.
		_ => null,
	};

	/// <summary>Why servers on other computers can't use the plugin with this panel, or null.</summary>
	public Text? Problem => Link is not null ? null :
		(Text)$"The game server has to be able to reach this panel over the internet. Give the panel a name of its own with HTTPS, and start it with --PublicUrl https://that.name.";

	/// <summary>The address for the plugin of this server.</summary>
	public Task<string> ForAsync(ServerConfig config, CancellationToken cancel) =>
		config.IsLocal ? door.OpenAsync(cancel) : Link is { } link ? Task.FromResult(link) : throw new ProblemException(Problem!);

	/// <summary>Why this server's plugin can't reach the panel, or null. For one on this computer that only turns out when it is tried.</summary>
	public Text? ProblemFor(ServerConfig config) => config.IsLocal ? door.Problem : Problem;
}
