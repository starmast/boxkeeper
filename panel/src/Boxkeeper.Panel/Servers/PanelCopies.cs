using System.Globalization;
using System.IO.Compression;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Servers;

/// <summary>
/// Copies of the panel's own data, one a day for a week. Only for data that is in the panel's file, because a database server has its own ways.
/// The keys to saved passwords aren't in them, so that a copy alone gives none of those away.
/// </summary>
/// <param name="folder">Where the backups are.</param>
public sealed class PanelCopies(string folder, Database database, ILogger<PanelCopies> logger)
{
	/// <summary>How many to keep.</summary>
	public const int Most = 7;

	/// <summary>Space that has to be left on the disk afterwards, because the game servers need it more.</summary>
	private const long Spare = 1_000_000_000;

	private static readonly TimeSpan Often = TimeSpan.FromDays(1), Again = TimeSpan.FromHours(1);
	private const string Name = "yyyy-MM-dd_HH-mm-ss";
	private DateTimeOffset _next = DateTimeOffset.MinValue;

	public string Folder { get; } = Path.Combine(folder, "panel");

	/// <summary>Why the last one couldn't be made, or null.</summary>
	public Text? Problem { get; private set; }

	/// <summary>The free space of a disk, or null when nobody knows.</summary>
	public Func<string, long?> Free { get; init; } = FreeSpace;

	public DateTimeOffset? Last => All().LastOrDefault().At is var at && at != default ? at : null;

	/// <summary>The oldest first.</summary>
	private List<(string File, DateTimeOffset At)> All() => !Directory.Exists(Folder) ? [] :
	[
		.. Directory.EnumerateFiles(Folder, "*.zip")
			.Select(f => (File: f, IsOne: DateTimeOffset.TryParseExact(Path.GetFileNameWithoutExtension(f), Name, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at), At: at))
			.Where(f => f.IsOne).Select(f => (f.File, f.At)).OrderBy(f => f.At),
	];

	/// <summary>Makes one if the last is a day old.</summary>
	public void Look(DateTimeOffset now)
	{
		if (!database.IsFile || now < _next) return;
		_next = now + Again;
		try
		{
			// One from the future is from a time when the clock was wrong.
			if (Last is { } last && last <= now && now - last < Often)
			{
				_next = last + Often;
				return;
			}
			var had = Problem;
			Problem = Make(now);
			if (Problem is null) _next = now + Often;
			else if (!Problem.Equals(had)) logger.LogWarning("The panel's data wasn't copied. {Problem}", Problem);
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException or DatabaseException)
		{
			Problem = $"The copy couldn't be written: {e.Message}";
			logger.LogWarning(e, "The panel's data wasn't copied.");
		}
	}

	private Text? Make(DateTimeOffset now)
	{
		Directory.CreateDirectory(Folder);
		if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); // As for the data folder.
		var size = new FileInfo(database.Place).Length;
		if (Free(Folder) is { } free && free < (size * 2) + Spare) return $"The disk is nearly full.";

		var (copy, packed) = (Path.Combine(Folder, "copy.tmp"), Path.Combine(Folder, "zip.tmp"));
		try
		{
			database.CopyTo(copy);
			File.Delete(packed);
			using (var zip = ZipFile.Open(packed, ZipArchiveMode.Create)) zip.CreateEntryFromFile(copy, Path.GetFileName(database.Place), CompressionLevel.Fastest);
			File.Move(packed, Path.Combine(Folder, now.UtcDateTime.ToString(Name, CultureInfo.InvariantCulture) + ".zip"), overwrite: true);
		}
		finally
		{
			File.Delete(copy);
			File.Delete(packed);
		}
		var all = All();
		foreach (var (file, _) in all.Take(all.Count - Most)) File.Delete(file);
		return null;
	}

	private static long? FreeSpace(string folder)
	{
		try { return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(folder)! : folder).AvailableFreeSpace; }
		catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return null; } // Such as a folder on another computer.
	}
}
