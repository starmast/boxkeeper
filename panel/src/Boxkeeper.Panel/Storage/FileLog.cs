using System.Text;

namespace Boxkeeper.Panel.Storage;

/// <summary>
/// Writes down in the data folder what the panel says in its window, because that is gone once the window closes. It keeps a few files, and starts a new
/// one when the first gets too big. The launcher and the panel that it runs can both write here.
/// </summary>
public sealed class FileLog(string data) : ILoggerProvider
{
	/// <summary>What only belongs in the panel's window, which is the code for setting it up.</summary>
	public const string OnlyInWindow = "Boxkeeper.SetupCode";

	private const int Files = 5;

	/// <summary>How many bytes a file has before the next one begins.</summary>
	public int Longest { get; init; } = 2_000_000;

	/// <summary>The panel's data folder.</summary>
	public string Data => data;

	private readonly Lock _writing = new();

	private string FileOf(int age) => Path.Combine(data, "logs", age == 0 ? "panel.log" : $"panel.{age}.log");

	public void Write(LogLevel level, string source, string message, Exception? problem = null)
	{
		var name = level switch { LogLevel.Warning => "warn", LogLevel.Error or LogLevel.Critical => "fail", LogLevel.Information => "info", _ => "more" };

		// Only a new entry begins at the start of a line.
		var text = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {name} {source}: {(problem is null ? message : $"{message}\n{problem}").ReplaceLineEndings("\n\t")}\n";
		lock (_writing)
		{
			try
			{
				Directory.CreateDirectory(Path.Combine(data, "logs"));
				if (new FileInfo(FileOf(0)) is { Exists: true } now && now.Length >= Longest)
				{
					for (var age = Files - 1; age > 0; age--)
						if (File.Exists(FileOf(age - 1))) File.Move(FileOf(age - 1), FileOf(age), overwrite: true);
				}
				using var file = new FileStream(FileOf(0), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
				file.Write(Encoding.UTF8.GetBytes(text));
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // The window still has it, and the panel goes on.
		}
	}

	/// <summary>The last things that went wrong, the oldest first. They can be from before the last start.</summary>
	public List<string> LastProblems(int most)
	{
		List<string> found = [];
		foreach (var age in new[] { 1, 0 })
		{
			if (Read(FileOf(age)) is not { } text) continue;
			foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
			{
				if (!line.StartsWith('\t')) found.Add(line);
				else if (found.Count > 0) found[^1] += "\n" + line;
			}
		}
		return [.. found.Where(f => f.Split(' ', 5) is [_, _, _, "warn" or "fail", _]).TakeLast(most)];
	}

	/// <summary>All that is still there, the newest file first.</summary>
	public IEnumerable<(string Name, string Text)> All() => Enumerable.Range(0, Files).Select(age => (Path.GetFileName(FileOf(age)), Text: Read(FileOf(age)))).Where(f => f.Text is not null)!;

	/// <summary>Null when there is no such file.</summary>
	private static string? Read(string path)
	{
		try
		{
			using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			using var reader = new StreamReader(file, Encoding.UTF8);
			return reader.ReadToEnd();
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
	}

	public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

	public void Dispose() { }

	private sealed class Logger(FileLog file, string source) : ILogger
	{
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && source != OnlyInWindow;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
		{
			if (IsEnabled(logLevel)) file.Write(logLevel, source, formatter(state, exception), exception);
		}
	}
}
