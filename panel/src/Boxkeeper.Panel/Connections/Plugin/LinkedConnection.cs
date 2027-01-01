using System.Diagnostics;
using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Connections.Plugin;

/// <summary>
/// Puts the plugin's link in front of a server's normal connection, for what has to be quick: what the addon writes, and the panel's messages to
/// it. Everything else goes the normal way, and so does this while there is no link. Without a plugin this changes nothing.
/// </summary>
public sealed class LinkedConnection : IServerConnection
{
	private readonly IServerConnection _normal;
	private readonly PluginLinks _links;
	private readonly string _server;
	private readonly Patience _patience;
	private long _failedAt;
	private TimeSpan _rest;

	public LinkedConnection(IServerConnection normal, PluginLinks links, string server, Patience patience)
	{
		(_normal, _links, _server, _patience) = (normal, links, server, patience);
		Files = new LinkedFiles(normal.Files, links, server, patience.Plugin);
		links.News += Hear;
	}

	/// <summary>The link, while the addon sends its files through it by itself.</summary>
	private PluginLink? Live => _links.Find(_server) is { IsLive: true } link ? link : null;

	public IServerFiles Files { get; }
	public IServerPower? Power => _normal.Power;
	public TimeSpan Pace => _normal.Pace;
	public bool ReadsAreLogged => _normal.ReadsAreLogged && Live is null;
	public bool SharesClock => _normal.SharesClock;
	public bool RunsElsewhere => _normal.RunsElsewhere;
	public Text? Trouble => Live is null ? _normal.Trouble : null;
	public bool IsBack => Live is not null || _normal.IsBack;
	public string? AddonFolder => Live is { } link ? $"{PluginFiles.Top(link)}/boxkeeper" : _normal.AddonFolder;

	public bool IsLinked => _links.Find(_server) is not null;

	public event Action? News;

	private void Hear(string server)
	{
		if (server == _server) News?.Invoke();
	}

	/// <summary>
	/// While there is a link, trouble with the normal connection doesn't matter here. The panel comes by often then, so after a failure it waits before
	/// it tries that connection again. Otherwise a host could block this computer for a wrong key.
	/// </summary>
	public async Task LookAsync(CancellationToken cancel)
	{
		if (Live is null)
		{
			_rest = TimeSpan.Zero;
			await _normal.LookAsync(cancel);
			return;
		}
		if (_rest > TimeSpan.Zero && Stopwatch.GetElapsedTime(_failedAt) < _rest) return;
		try
		{
			await _normal.LookAsync(cancel);
			_rest = TimeSpan.Zero;
		}
		catch (ProblemException e) { (_failedAt, _rest) = (Stopwatch.GetTimestamp(), e.NeedsNewSettings ? _patience.Refused : _patience.Trouble); }
	}

	public ValueTask DisposeAsync()
	{
		_links.News -= Hear;
		_links.Close(_server);
		return _normal.DisposeAsync();
	}
}

/// <summary>The server's files, with what the addon and the panel tell each other taken over the link where that is possible.</summary>
public sealed class LinkedFiles(IServerFiles normal, PluginLinks links, string server, TimeSpan patience) : IServerFiles
{
	private const string Inbox = "boxkeeper/inbox/", Events = "boxkeeper/events";

	private readonly PluginFiles _quick = new(links, server, patience);

	public async Task<byte[]?> ReadAsync(string path, CancellationToken cancel)
	{
		if (Inside(path, out var link) is not { } inside || !PluginLink.IsSent(inside)) return await normal.ReadAsync(path, cancel);
		if (link!.Pushed(inside) is { } pushed) return pushed;
		try { return await _quick.ReadAsync(path, cancel); }
		catch (ProblemException) { return await normal.ReadAsync(path, cancel); }
	}

	public async Task<IReadOnlyList<ServerFile>> ListAsync(string folder, CancellationToken cancel)
	{
		if (Inside(folder, out _) != Events) return await normal.ListAsync(folder, cancel);
		try { return await _quick.ListAsync(folder, cancel); }
		catch (ProblemException) { return await normal.ListAsync(folder, cancel); }
	}

	/// <summary>A command that arrives twice keeps its ID, so the addon runs it once.</summary>
	public async Task WriteAsync(string path, byte[] contents, CancellationToken cancel)
	{
		if (Inside(path, out _)?.StartsWith(Inbox, StringComparison.Ordinal) is true)
		{
			try
			{
				await _quick.WriteAsync(path, contents, cancel);
				return;
			}
			catch (ProblemException) { } // The normal way may still work.
		}
		await normal.WriteAsync(path, contents, cancel);
	}

	public Task<byte[]?> ReadEndAsync(string path, int most, CancellationToken cancel) => normal.ReadEndAsync(path, most, cancel);
	public Task DeleteAsync(string path, CancellationToken cancel) => normal.DeleteAsync(path, cancel);
	public Task DeleteAsync(string folder, IReadOnlyList<string> names, CancellationToken cancel) => normal.DeleteAsync(folder, names, cancel);
	public Task<Stream?> PackAsync(IReadOnlyList<string> paths, CancellationToken cancel) => normal.PackAsync(paths, cancel);

	/// <summary>The path as the plugin knows it. Null when there is no link, or the plugin can't reach it.</summary>
	private string? Inside(string path, out PluginLink? link)
	{
		link = links.Find(server);
		return link is null ? null : PluginFiles.Inside(link, path);
	}
}
