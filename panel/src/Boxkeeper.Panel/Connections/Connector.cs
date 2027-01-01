using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Connections.Pterodactyl;
using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Connections;

/// <summary>What a first look at a game host found.</summary>
/// <param name="Servers">The servers to choose from. Only filled in when there are several and none was chosen yet.</param>
/// <param name="Folder">Where the s&amp;box server is, or null when it wasn't found.</param>
/// <param name="Fingerprint">What identifies the file server. See <see cref="HostAddress"/>.</param>
/// <param name="HasAddon">Whether the Boxkeeper addon has run there.</param>
public sealed record HostFindings(IReadOnlyList<HostedServer> Servers, string ServerId, string? Name, string? Folder, string Fingerprint, bool HasAddon);

/// <summary>Makes the right kind of connection for a server.</summary>
public sealed class Connector(Patience patience, IHttpClientFactory http, PluginLinks plugins, ILoggerFactory loggers)
{
	private const int MostFolders = 40;

	/// <param name="config">Asked for again at every start, so that changed settings are used without connecting again.</param>
	public IServerConnection Connect(Func<ServerConfig> config)
	{
		var now = config();
		IServerConnection normal = now.Kind == "plugin" ? new PluginConnection(plugins, now.Id, patience.Poll)
			: now.Host is { } host ? Connect(host)
			: new LocalConnection(now.Folder, () => config().Arguments(), patience.Poll, loggers.CreateLogger<LocalPower>());

		// Always, because the plugin can come later. Connecting again would stop a server on this computer.
		return new LinkedConnection(normal, plugins, now.Id, patience);
	}

	private IServerConnection Connect(HostAddress host) => host.Kind == "pterodactyl"
		? new PterodactylConnection(PanelOf(host), host, patience, loggers.CreateLogger<PterodactylPower>())
		: new FileServerConnection(FilesOf(host, isNew: false), patience.FilePoll);

	private HostPanel PanelOf(HostAddress host) => new(http, HostAddress.WebAddress(host.Address)!, host.Secret);

	private static IFileServer FilesOf(HostAddress host, bool isNew) => host.Kind == "sftp" ? new SftpFiles(host, isNew) : new FtpFiles(host, isNew);

	/// <summary>Connects for the first time, and looks for the server's folder.</summary>
	public async Task<HostFindings> ExamineAsync(HostAddress host, CancellationToken cancel)
	{
		if (host.Kind == "plugin") throw new ProblemException($"This server connects to the panel by itself.");
		if (host.Kind != "pterodactyl")
		{
			await using var files = FilesOf(host with { Folder = "" }, isNew: true);
			await files.ListAsync("", cancel); // Signs in.
			var place = await FindServerAsync(files, host.Folder == "" ? files.Start : host.Folder, cancel);
			return new HostFindings([], "", null, place, files.Fingerprint, await HasAddonAsync(files, place, cancel));
		}

		var panel = PanelOf(host);
		var servers = await panel.ServersAsync(cancel);
		if (servers.Count == 0) throw new ProblemException($"This API key works, but it can't reach any servers.");
		var chosen = host.ServerId == "" && servers.Count == 1 ? servers[0] : servers.FirstOrDefault(s => s.Id == host.ServerId);
		if (chosen is null && host.ServerId != "") throw new ProblemException($"This API key can't reach that server any more.");
		if (chosen is null) return new HostFindings(servers, "", null, null, "", false);

		var hosted = new PterodactylFiles(panel, chosen.Id, "");
		var folder = await FindServerAsync(hosted, host.Folder, cancel);
		return new HostFindings([], chosen.Id, chosen.Name, folder, "", await HasAddonAsync(hosted, folder, cancel));
	}

	/// <summary>Hosts put the server at the top or one folder down.</summary>
	private static async Task<string?> FindServerAsync(IServerFiles files, string wanted, CancellationToken cancel)
	{
		wanted = wanted.Replace('\\', '/').Trim('/');
		var top = await files.ListAsync(wanted, cancel);
		if (IsServer(top)) return wanted;
		foreach (var inside in top.Where(f => f.IsFolder && !f.Name.StartsWith('.')).Take(MostFolders))
		{
			var folder = $"{wanted}/{inside.Name}".Trim('/');
			if (IsServer(await files.ListAsync(folder, cancel))) return folder;
		}
		return null;
	}

	private static bool IsServer(IReadOnlyList<ServerFile> files) =>
		files.Any(f => !f.IsFolder && f.Name.StartsWith("sbox-server", StringComparison.OrdinalIgnoreCase) && !f.Name.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
		|| (files.Any(f => f is { IsFolder: true, Name: "addons" }) && files.Any(f => f is { IsFolder: true, Name: "core" }));

	private static async Task<bool> HasAddonAsync(IServerFiles files, string? folder, CancellationToken cancel) =>
		folder is not null && (await AddonFiles.FindAsync(files, folder == "" ? "" : folder + "/", cancel)).Count > 0;
}
