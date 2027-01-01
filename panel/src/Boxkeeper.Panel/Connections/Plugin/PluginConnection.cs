namespace Boxkeeper.Panel.Connections.Plugin;

/// <summary>
/// A server that only the plugin reaches, because it can't be reached in any other way. Works while the server runs, and only for its data.
/// </summary>
public sealed class PluginConnection(PluginLinks links, string server, TimeSpan pace) : IServerConnection
{
	public IServerFiles Files { get; } = new PluginFiles(links, server);
	public IServerPower? Power => null;
	public TimeSpan Pace => pace;
	public Text? Trouble => null;
	public bool IsBack => links.Find(server) is not null;

	public ValueTask DisposeAsync()
	{
		links.Close(server);
		return ValueTask.CompletedTask;
	}
}

/// <summary>
/// Shows the one folder the plugin can reach, data/(maker)/(game), at the place where it is in the server's files. Everything
/// else looks empty.
/// </summary>
/// <param name="most">How long to wait for each answer, if not as long as usual.</param>
public sealed class PluginFiles(PluginLinks links, string server, TimeSpan? most = null) : IServerFiles
{
	private const int LargestWrite = 512 * 1024;

	private PluginLink Link => links.Find(server) ?? throw new ProblemException($"The server's plugin isn't connected. Either the server is off, or the plugin can't reach this panel.");

	/// <summary>A path as the plugin knows it, or null for one that it can't reach.</summary>
	public static string? Inside(PluginLink link, string path)
	{
		var top = Top(link);
		return path == top ? "" : path.StartsWith(top + "/", StringComparison.Ordinal) ? path[(top.Length + 1)..] : null;
	}

	public static string Top(PluginLink link) => "data/" + link.Game.Replace('.', '/');

	public async Task<byte[]?> ReadAsync(string path, CancellationToken cancel)
	{
		var link = Link;
		if (Inside(link, path) is not { Length: > 0 } inside) return null;
		var reply = await link.AskAsync(new PluginRequest(0, "read", inside), cancel, most);
		if (reply.Data is null) return null;
		try { return Convert.FromBase64String(reply.Data); }
		catch (FormatException e) { throw new ProblemException($"The server's plugin sent something that can't be read.", e); }
	}

	public async Task<IReadOnlyList<ServerFile>> ListAsync(string folder, CancellationToken cancel)
	{
		var link = Link;
		if (Inside(link, folder) is { } inside)
			return [.. ((await link.AskAsync(new PluginRequest(0, "list", inside), cancel, most)).Files ?? [])
				.Where(f => f.Name is { Length: > 0 } and not ("." or "..") && !f.Name.Contains('/') && !f.Name.Contains('\\'))
				.Select(f => new ServerFile(f.Name, f.Folder, f.Size)).OrderBy(f => f.Name, StringComparer.Ordinal)];

		// The folders above it.
		var start = folder == "" ? "" : folder + "/";
		return Top(link).StartsWith(start, StringComparison.Ordinal) ? [new ServerFile(Top(link)[start.Length..].Split('/')[0], true, 0)] : [];
	}

	/// <summary>Only for the panel's messages to the addon, which are small. The plugin closes the link when it gets more than 1 MB at once.</summary>
	public Task WriteAsync(string path, byte[] contents, CancellationToken cancel) => contents.Length > LargestWrite
		? throw new ProblemException($"That is too large to send through the plugin.")
		: ChangeAsync(path, (link, inside) => link.AskAsync(new PluginRequest(0, "write", inside, Convert.ToBase64String(contents)), cancel, most));

	public Task DeleteAsync(string path, CancellationToken cancel) => ChangeAsync(path, (link, inside) => link.AskAsync(new PluginRequest(0, "delete", Names: [inside]), cancel, most));

	public Task DeleteAsync(string folder, IReadOnlyList<string> names, CancellationToken cancel) => names.Count == 0 ? Task.CompletedTask
		: ChangeAsync(folder, (link, inside) => link.AskAsync(new PluginRequest(0, "delete", inside, Names: names), cancel, most));

	private async Task ChangeAsync(string path, Func<PluginLink, string, Task> change)
	{
		var link = Link;
		await change(link, Inside(link, path) is { Length: > 0 } inside ? inside : throw new ProblemException($"The plugin can't reach that file. Change it at your host."));
	}
}
