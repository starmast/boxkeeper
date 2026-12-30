using System.Formats.Tar;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Connections;

namespace Boxkeeper.Panel.Servers;

public sealed record Backup(string Name, long At, long Size, string Kind);

/// <summary>Zip files with a server's saved data: everything in "data", and the settings files in "config".</summary>
public sealed partial class Backups(string folder)
{
	/// <summary>The files in "config" that belong to a server. The rest is the game client's own.</summary>
	private static readonly string[] ConfigFiles = ["users.json", "workshop.json", "mounts.json"];

	[GeneratedRegex(@"^(\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d)_(manual|scheduled|before-restore|before-update)\.zip\z")]
	private static partial Regex FileName { get; }

	/// <summary>The conversation between the addon and the panel, which must not be repeated, and the plugin's key.</summary>
	[GeneratedRegex(@"^data/[^/]+/[^/]+/boxkeeper/(inbox/|events/|link\.json|snapshot\.msg|about\.msg|state/handled\.)")]
	private static partial Regex Conversation { get; }

	private string For(string server) => Path.Combine(folder, server);

	public List<Backup> List(string server)
	{
		var place = new DirectoryInfo(For(server));
		if (!place.Exists) return [];
		return [.. place.EnumerateFiles("*.zip")
			.Select(f => (File: f, Match: FileName.Match(f.Name))).Where(f => f.Match.Success)
			.Select(f => new Backup(f.File.Name, When(f.Match.Groups[1].Value), f.File.Length, f.Match.Groups[2].Value))
			.OrderByDescending(b => b.Name, StringComparer.Ordinal)];
	}

	private static long When(string text) =>
		DateTimeOffset.TryParseExact(text, "yyyy-MM-dd_HH-mm-ss", null, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at.ToUnixTimeSeconds() : 0;

	/// <summary>The file of a backup that exists, or null. Names from outside are only ever compared with real ones.</summary>
	public string? Find(string server, string name) => List(server).Any(b => b.Name == name) ? Path.Combine(For(server), name) : null;

	public void Delete(string server, string name)
	{
		if (Find(server, name) is { } file) File.Delete(file);
	}

	/// <summary>Makes a backup, then deletes the oldest ones beyond the number to keep.</summary>
	/// <param name="needed">One that must not be deleted, because it is about to be restored.</param>
	/// <returns>How many files couldn't be read, and so aren't in it.</returns>
	public async Task<int> CreateAsync(GameServer server, string kind, CancellationToken cancel, string? needed = null)
	{
		var place = For(server.Id);
		Directory.CreateDirectory(place);
		var name = $"{DateTimeOffset.UtcNow:yyyy-MM-dd_HH-mm-ss}_{kind}.zip";
		var file = Path.Combine(place, name);
		var temporary = file + ".tmp";
		try
		{
			var (added, missed) = (0, 0);
			await using (var stream = File.Create(temporary))
			await using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
			{
				var configs = (await server.Files.ListAsync("config", cancel)).Where(f => !f.IsFolder && ConfigFiles.Contains(f.Name)).Select(f => "config/" + f.Name).ToList();
				await using var pack = await server.Files.PackAsync([.. configs, "data"], cancel);
				if (pack is not null) added = await AddPackAsync(zip, pack, cancel);
				else
				{
					foreach (var config in configs) added += await AddAsync(zip, server.Files, config, cancel) ? 1 : 0;
					await AddFolderAsync("data");
				}

				async Task AddFolderAsync(string path)
				{
					foreach (var entry in await server.Files.ListAsync(path, cancel))
					{
						var full = path + "/" + entry.Name;
						if (entry.IsFolder) { if (!Conversation.IsMatch(full + "/")) await AddFolderAsync(full); }
						else if (!IsWanted(full)) continue;
						else if (await AddAsync(zip, server.Files, full, cancel)) added++;
						else missed++;
					}
				}
			}
			if (added == 0) throw new ProblemException($"There is nothing to back up yet. Start the server once first.");
			File.Move(temporary, file);

			foreach (var old in List(server.Id).Skip(server.Config.KeepBackups).Where(b => b.Name != needed)) Delete(server.Id, old.Name);
			return missed;
		}
		finally { File.Delete(temporary); }
	}

	private static bool IsWanted(string path) => IsOurs(path) && !Conversation.IsMatch(path) && !path.EndsWith(".tmp", StringComparison.Ordinal);

	private static async Task<bool> AddAsync(ZipArchive zip, IServerFiles files, string path, CancellationToken cancel)
	{
		if (await files.ReadAsync(path, cancel) is not { } contents) return false;
		await using var entry = await zip.CreateEntry(path).OpenAsync(cancel);
		await entry.WriteAsync(contents, cancel);
		return true;
	}

	private static async Task<int> AddPackAsync(ZipArchive zip, Stream pack, CancellationToken cancel)
	{
		var added = 0;
		try
		{
			await using var plain = new GZipStream(pack, CompressionMode.Decompress);
			await using var tar = new TarReader(plain);
			while (await tar.GetNextEntryAsync(cancellationToken: cancel) is { } packed)
			{
				if (packed.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || !IsWanted(packed.Name)) continue;
				await using var entry = await zip.CreateEntry(packed.Name).OpenAsync(cancel);
				if (packed.DataStream is { } contents) await contents.CopyToAsync(entry, cancel);
				added++;
			}
		}
		catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { throw new ProblemException($"The host sent a damaged archive. Try again.", e); }
		return added;
	}

	/// <summary>Puts a backup's files back. Files made since then that aren't in it stay. The server has to be off.</summary>
	public async Task RestoreAsync(GameServer server, string name, CancellationToken cancel)
	{
		if (Find(server.Id, name) is not { } file) throw new ProblemException($"That backup doesn't exist any more.");

		await using var zip = await ZipFile.OpenReadAsync(file, cancel);
		var entries = zip.Entries.Where(e => IsOurs(e.FullName) && !Conversation.IsMatch(e.FullName)).ToList();
		foreach (var entry in entries)
		{
			using var memory = new MemoryStream();
			await using (var stream = await entry.OpenAsync(cancel)) await stream.CopyToAsync(memory, cancel);
			await server.Files.WriteAsync(entry.FullName, memory.ToArray(), cancel);
		}

		// What was asked for before the restore isn't meant for the data from the backup.
		foreach (var inbox in entries.Select(e => BoxkeeperFolder.Match(e.FullName)).Where(m => m.Success).Select(m => m.Value + "inbox").Distinct())
			await server.Files.DeleteAsync(inbox, [.. (await server.Files.ListAsync(inbox, cancel)).Where(f => !f.IsFolder).Select(f => f.Name)], cancel);
	}

	[GeneratedRegex(@"^data/[^/]+/[^/]+/boxkeeper/")]
	private static partial Regex BoxkeeperFolder { get; }

	private static bool IsOurs(string path) =>
		!path.EndsWith('/') && !path.Contains('\\') && !path.Split('/').Any(p => p is "" or "." or "..")
		&& (path.StartsWith("data/", StringComparison.Ordinal) || ConfigFiles.Any(c => path == "config/" + c));
}
