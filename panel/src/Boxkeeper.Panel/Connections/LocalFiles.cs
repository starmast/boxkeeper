namespace Boxkeeper.Panel.Connections;

/// <summary>A server's folder on this computer.</summary>
public sealed class LocalFiles(string root) : IServerFiles
{
	public Task<byte[]?> ReadAsync(string path, CancellationToken cancel) => ReadAsync(path, null, cancel);

	public Task<byte[]?> ReadEndAsync(string path, int most, CancellationToken cancel) => ReadAsync(path, most, cancel);

	private async Task<byte[]?> ReadAsync(string path, int? most, CancellationToken cancel)
	{
		try
		{
			// Share everything. Opening a file normally would make the addon's own writes fail.
			await using var file = new FileStream(Full(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			if (most is { } end && file.Length > end) file.Seek(-end, SeekOrigin.End);
			using var memory = new MemoryStream();
			await file.CopyToAsync(memory, cancel);
			return memory.ToArray();
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public Task<IReadOnlyList<ServerFile>> ListAsync(string folder, CancellationToken cancel)
	{
		var found = new List<ServerFile>();
		try
		{
			var full = new DirectoryInfo(folder == "" ? root : Full(folder));
			if (full.Exists)
				foreach (var entry in full.EnumerateFileSystemInfos())
				{
					// Links could lead out of the server's folder.
					if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
					found.Add(new ServerFile(entry.Name, entry is DirectoryInfo, entry is FileInfo file ? file.Length : 0, entry.LastWriteTimeUtc));
				}
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // It changed while we looked. Next time.
		found.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
		return Task.FromResult<IReadOnlyList<ServerFile>>(found);
	}

	public async Task WriteAsync(string path, byte[] contents, CancellationToken cancel)
	{
		var full = Full(path);
		Directory.CreateDirectory(Path.GetDirectoryName(full)!);
		var temporary = full + ".tmp";
		await File.WriteAllBytesAsync(temporary, contents, cancel);
		File.Move(temporary, full, overwrite: true);
	}

	public Task DeleteAsync(string path, CancellationToken cancel)
	{
		var full = Full(path);
		if (File.Exists(full)) File.Delete(full);
		return Task.CompletedTask;
	}

	/// <summary>The path on disk. Refuses anything that would leave the server's folder.</summary>
	private string Full(string path)
	{
		var top = Path.GetFullPath(root);
		var full = Path.GetFullPath(Path.Combine(top, path));
		if (!full.StartsWith(top.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
			throw new ArgumentException("That path is outside the server's folder.", nameof(path));
		return full;
	}
}
