using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Connections;

namespace Boxkeeper.Panel.Updates;

/// <summary>
/// The versions of the panel that it downloaded. They are in the folder "program" with the panel's data, because the panel often can't write
/// where its own program is, such as in Docker or as a service. The program that the owner installed starts the newest of them.
/// Later versions of the installed program and of these have to understand each other, so the names in here must stay the same.
/// </summary>
public sealed partial class Versions(string data)
{
	private const long LargestDownload = 500_000_000;

	/// <summary>In a version's folder once it has worked.</summary>
	private const string Works = "works";

	/// <summary>In a version's folder when it didn't start. Its program is never tried again.</summary>
	private const string Failed = "failed";

	private readonly string _folder = Path.Combine(data, "program");

	public sealed record Downloaded(Version Version, string Folder)
	{
		public string Program => Path.Combine(Folder, "boxkeeper", OperatingSystem.IsWindows() ? "Boxkeeper.exe" : "boxkeeper");
		public bool HasWorked => File.Exists(Path.Combine(Folder, Works));
		public bool HasFailed => File.Exists(Path.Combine(Folder, Failed));
	}

	[GeneratedRegex(@"^\d{1,5}\.\d{1,5}\.\d{1,5}\z")]
	private static partial Regex Name { get; }

	/// <summary>The version that is running.</summary>
	public static Version Own { get; } = Version.Parse(typeof(Versions).Assembly.GetName().Version!.ToString(3));

	/// <summary>A copy of the panel's database from just before the last update.</summary>
	public string DatabaseCopy => Path.Combine(data, "before-update.db");

	/// <summary>Deletes that copy after a month. It would otherwise keep chat and visits for longer than the panel says it does.</summary>
	public void DeleteOldCopy(DateTimeOffset now)
	{
		try { if (File.Exists(DatabaseCopy) && File.GetLastWriteTimeUtc(DatabaseCopy) < now.UtcDateTime.AddDays(-30)) File.Delete(DatabaseCopy); }
		catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Something has it open. Next time.
	}

	private List<Downloaded> All() => !Directory.Exists(_folder) ? [] :
		[.. Directory.GetDirectories(_folder).Where(d => Name.IsMatch(Path.GetFileName(d))).Select(d => new Downloaded(Version.Parse(Path.GetFileName(d)), d)).OrderByDescending(d => d.Version)];

	/// <summary>The newest downloaded version that can be used and is newer than this program, or null.</summary>
	public Downloaded? Newest() => All().FirstOrDefault(d => d.Version > Own && !d.HasFailed && File.Exists(d.Program));

	public bool HasFailed(Version version) => All().Any(d => d.Version == version && d.HasFailed);

	public static void MarkFailed(Downloaded version) => File.WriteAllText(Path.Combine(version.Folder, Failed), "");

	/// <summary>Whether the version that is running has worked before. One that the owner installed always counts.</summary>
	public bool IsConfirmed => All().FirstOrDefault(d => IsInside(AppContext.BaseDirectory, d.Folder)) is null or { HasWorked: true };

	/// <summary>This version started, so it is safe to go on with it. Older ones aren't needed any more.</summary>
	public void Confirm()
	{
		try
		{
			if (All().FirstOrDefault(d => IsInside(AppContext.BaseDirectory, d.Folder)) is { } running) File.WriteAllText(Path.Combine(running.Folder, Works), "");
			foreach (var other in All().Where(d => !IsInside(AppContext.BaseDirectory, d.Folder)))
			{
				if (other.Version <= Own) Directory.Delete(other.Folder, recursive: true);
				else if (other.HasFailed && Directory.Exists(Path.Combine(other.Folder, "boxkeeper"))) Directory.Delete(Path.Combine(other.Folder, "boxkeeper"), recursive: true);
			}
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // It only takes up room. The next start tries again.
	}

	private static bool IsInside(string place, string folder) => Path.GetFullPath(place).StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

	/// <summary>A version that was downloaded and checked. The next start only uses it after <see cref="Use"/>. Without that, it is deleted again.</summary>
	public sealed class Fresh(string folder, string place) : IDisposable
	{
		/// <summary>In one step, so that half a version never gets a name that counts.</summary>
		public void Use()
		{
			if (Directory.Exists(place)) Directory.Delete(place, recursive: true);
			Directory.Move(folder, place);
		}

		public void Dispose()
		{
			if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
		}
	}

	/// <summary>Downloads a version and checks that it is the one that was published.</summary>
	/// <param name="progress">Hears how much of it is there, in percent.</param>
	public async Task<Fresh> DownloadAsync(HttpClient client, string address, Release release, Action<int> progress, CancellationToken cancel)
	{
		Directory.CreateDirectory(_folder);
		var place = Path.Combine(_folder, release.Version.ToString());
		var (file, folder) = (place + ".download", place + ".new");
		var fresh = new Fresh(folder, place);
		try
		{
			if (!CryptographicOperations.FixedTimeEquals(await SaveAsync(client, address, file, progress, cancel), Convert.FromHexString(release.Hash)))
				throw new ProblemException($"The download is damaged, or isn't the one that was published. Nothing was changed.");
			fresh.Dispose(); // Left over from when the panel was ended in the middle of this.
			Directory.CreateDirectory(folder);
			await UnpackAsync(file, folder, cancel);
			if (!File.Exists(new Downloaded(release.Version, folder).Program)) throw new ProblemException($"The program isn't in the download. Nothing was changed.");
			return fresh;
		}
		catch
		{
			fresh.Dispose();
			throw;
		}
		finally { File.Delete(file); }
	}

	private static async Task<byte[]> SaveAsync(HttpClient client, string address, string file, Action<int> progress, CancellationToken cancel)
	{
		using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancel);
		response.EnsureSuccessStatusCode();
		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		await using var from = await response.Content.ReadAsStreamAsync(cancel);
		await using var to = File.Create(file);
		var buffer = new byte[128 * 1024];
		var (size, done, told) = (response.Content.Headers.ContentLength, 0L, 0);
		while (await from.ReadAsync(buffer, cancel) is > 0 and var count)
		{
			if ((done += count) > LargestDownload) throw new ProblemException($"The download is far too large to be Boxkeeper. Nothing was changed.");
			hash.AppendData(buffer, 0, count);
			await to.WriteAsync(buffer.AsMemory(0, count), cancel);
			if (size > 0 && (int)(done * 100 / size.Value) is var percent && percent != told) progress(told = percent);
		}
		return hash.GetHashAndReset();
	}

	private static async Task UnpackAsync(string file, string folder, CancellationToken cancel)
	{
		if (OperatingSystem.IsWindows())
		{
			await ZipFile.ExtractToDirectoryAsync(file, folder, cancel);
			return;
		}
		await using var packed = File.OpenRead(file);
		await using var plain = new GZipStream(packed, CompressionMode.Decompress);
		await TarFile.ExtractToDirectoryAsync(plain, folder, overwriteFiles: false, cancel);
	}

	/// <summary>Puts back the database from before the update, because the new version may have changed it before it failed.</summary>
	public void RestoreDatabase()
	{
		if (!File.Exists(DatabaseCopy)) return;
		var database = Path.Combine(data, "boxkeeper.db");
		foreach (var part in new[] { "-wal", "-shm" }) File.Delete(database + part);
		File.Move(DatabaseCopy, database, overwrite: true);
	}
}
