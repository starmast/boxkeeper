using System.Net;

namespace Boxkeeper.Panel.Connections.Pterodactyl;

/// <summary>A server's files, through the host's panel. The panel logs every file that is read or written, but not listings.</summary>
public sealed class PterodactylFiles : IServerFiles
{
	private readonly HostPanel _host;
	private readonly string _server;
	private readonly string _folder;
	private readonly MissingFiles _missing;

	public PterodactylFiles(HostPanel host, string server, string folder)
	{
		(_host, _server, _folder) = (host, server, folder);
		_missing = new MissingFiles(ListFullAsync, e => e is HostRefusedException refused && (refused.Status == HttpStatusCode.NotFound || (int)refused.Status >= 500));
	}

	private string Address(string what) => $"/servers/{Uri.EscapeDataString(_server)}/files/{what}";
	private string Full(string path) => RemotePath.Join(_folder, path);

	public Task<byte[]?> ReadAsync(string path, CancellationToken cancel) => _missing.AskAsync<byte[]>(Full(path), async () =>
	{
		try { return await _host.ReadAsync(Address("contents?file=") + Uri.EscapeDataString(Full(path)), cancel); }
		catch (HostRefusedException e) when (e.Status == HttpStatusCode.BadRequest)
		{
			// Too large for the host's editor, which is what this address is meant for. Downloads have no limit.
			await using var file = await DownloadAsync(path, cancel);
			using var memory = new MemoryStream();
			await file.CopyToAsync(memory, cancel);
			return memory.ToArray();
		}
	}, cancel);

	private async Task<Stream> DownloadAsync(string path, CancellationToken cancel) =>
		await _host.DownloadAsync(await _host.GetAsync(Address("download?file=") + Uri.EscapeDataString(Full(path)), a => a.GetProperty("attributes").GetProperty("url").GetString()!, cancel), cancel);

	public Task<IReadOnlyList<ServerFile>> ListAsync(string folder, CancellationToken cancel) => ListFullAsync(Full(folder), cancel);

	private async Task<IReadOnlyList<ServerFile>> ListFullAsync(string path, CancellationToken cancel) => await _missing.AskAsync<IReadOnlyList<ServerFile>>(path, async () =>
		await _host.GetAsync(Address("list?directory=") + Uri.EscapeDataString(path), answer => answer.GetProperty("data").EnumerateArray().Select(d => d.GetProperty("attributes"))
			.Where(f => !(f.TryGetProperty("is_symlink", out var link) && link.GetBoolean()))
			.Select(f => new ServerFile(f.GetProperty("name").GetString()!, !f.GetProperty("is_file").GetBoolean(), f.GetProperty("size").GetInt64(), f.GetProperty("modified_at").GetDateTimeOffset()))
			.OrderBy(f => f.Name, StringComparer.Ordinal).ToList(), cancel), cancel) ?? [];

	/// <summary>
	/// Written straight to its name. The host can't replace a file in one step, and does refuse to rename onto one that exists.
	/// </summary>
	public Task WriteAsync(string path, byte[] contents, CancellationToken cancel) => _host.PostAsync(Address("write?file=") + Uri.EscapeDataString(Full(path)), contents, cancel);

	public Task DeleteAsync(string path, CancellationToken cancel) => _missing.AskAsync<string>(Full(path), async () =>
	{
		await _host.PostAsync(Address("delete"), new { root = "/", files = new[] { Full(path).TrimStart('/') } }, cancel);
		return "";
	}, cancel);

	public async Task DeleteAsync(string folder, IReadOnlyList<string> names, CancellationToken cancel)
	{
		foreach (var some in names.Chunk(500)) await _host.PostAsync(Address("delete"), new { root = Full(folder), files = some }, cancel);
	}

	/// <summary>Has the host make an archive, which is three requests instead of one or more for every file.</summary>
	public async Task<Stream?> PackAsync(IReadOnlyList<string> paths, CancellationToken cancel)
	{
		string archive;
		try { archive = await _host.PostAsync(Address("compress"), new { root = Full(""), files = paths }, a => a.GetProperty("attributes").GetProperty("name").GetString()!, cancel); }
		catch (HostRefusedException) { return null; } // Not allowed with this key, or the server's disk is full.

		try { return await DownloadAsync(archive, cancel); }
		finally { await DeleteAsync(archive, CancellationToken.None); }
	}
}
