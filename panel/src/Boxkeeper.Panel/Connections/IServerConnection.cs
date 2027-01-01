namespace Boxkeeper.Panel.Connections;

/// <summary>How the panel reaches one server. What it can do depends on the kind of connection.</summary>
public interface IServerConnection : IAsyncDisposable
{
	IServerFiles Files { get; }

	/// <summary>Start, stop and console, or null when this connection can't do those.</summary>
	IServerPower? Power { get; }

	/// <summary>How often it is reasonable to look for changed files.</summary>
	TimeSpan Pace { get; }

	/// <summary>
	/// True when the host writes every file that is read into its log. Then files are only read when there is something new.
	/// </summary>
	bool ReadsAreLogged => false;

	/// <summary>True when the server's clock is also this computer's.</summary>
	bool SharesClock => false;

	/// <summary>Finds out how the server is doing, for the properties below. Called before each look at the files.</summary>
	Task LookAsync(CancellationToken cancel) => Task.CompletedTask;

	/// <summary>True when the server is running but the panel didn't start it. Always false if this connection can't tell.</summary>
	bool RunsElsewhere => false;

	/// <summary>Why the server can't be reached right now, in words fit to show, or null.</summary>
	Text? Trouble { get; }

	/// <summary>True when this knows that the server can be reached again, so there is no need to wait before the next try.</summary>
	bool IsBack => false;

	/// <summary>Where the addon keeps its files, such as "data/facepunch/sandbox/boxkeeper", if this connection knows that without looking.</summary>
	string? AddonFolder => null;

	/// <summary>Whether the server's plugin is connected to the panel.</summary>
	bool IsLinked => false;

	/// <summary>Raised when something changed, by a connection that hears about that by itself.</summary>
	event Action? News
	{
		add { }
		remove { }
	}
}

/// <param name="Modified">When it last changed, by the server's clock, or null if this connection doesn't say.</param>
public sealed record ServerFile(string Name, bool IsFolder, long Size, DateTimeOffset? Modified = null);

/// <summary>The server's files. Paths are relative to the server's folder and always use "/".</summary>
public interface IServerFiles
{
	/// <summary>A file's contents, or null when it doesn't exist or can't be read right now.</summary>
	Task<byte[]?> ReadAsync(string path, CancellationToken cancel);

	/// <summary>The last bytes of a file that may be very long, such as a log. This way reads all of it.</summary>
	async Task<byte[]?> ReadEndAsync(string path, int most, CancellationToken cancel) => await ReadAsync(path, cancel) is { } all ? all.Length <= most ? all : all[^most..] : null;

	/// <summary>What is in a folder, sorted by name. Empty when the folder doesn't exist.</summary>
	Task<IReadOnlyList<ServerFile>> ListAsync(string folder, CancellationToken cancel);

	/// <summary>
	/// Puts a file in place, in one step where that is possible. Where it isn't, the addon's checksum keeps it from using half
	/// a message.
	/// </summary>
	Task WriteAsync(string path, byte[] contents, CancellationToken cancel);

	/// <summary>Deletes one file. Does nothing when it doesn't exist.</summary>
	Task DeleteAsync(string path, CancellationToken cancel);

	/// <summary>Deletes several files in one folder.</summary>
	async Task DeleteAsync(string folder, IReadOnlyList<string> names, CancellationToken cancel)
	{
		foreach (var name in names) await DeleteAsync($"{folder}/{name}", cancel);
	}

	/// <summary>
	/// These files, and everything in these folders, as one tar.gz. Null when this connection has nothing faster than reading
	/// them one by one.
	/// </summary>
	Task<Stream?> PackAsync(IReadOnlyList<string> paths, CancellationToken cancel) => Task.FromResult<Stream?>(null);
}

/// <summary>How much of its computer a server uses.</summary>
/// <param name="Cpu">In percent of one core, so 200 means two of them.</param>
/// <param name="Memory">In bytes.</param>
public sealed record Usage(double Cpu, long Memory);

public interface IServerPower
{
	/// <summary>True while a server that the panel controls is running.</summary>
	bool IsRunning { get; }

	/// <summary>True when the server can't be running without this knowing about it.</summary>
	bool SeesEverything => false;

	/// <summary>True while its console can be followed.</summary>
	bool HearsConsole { get; }

	/// <summary>When it was last started, or null if that isn't known.</summary>
	DateTimeOffset? StartedAt { get; }

	/// <summary>When the last server ended.</summary>
	DateTimeOffset? StoppedAt { get; }

	/// <summary>Why the last server stopped by itself, or null.</summary>
	Text? LastFailure { get; }

	/// <summary>True when the server is running with other settings than the ones it would start with now.</summary>
	bool NeedsRestart { get; }

	/// <summary>What the server has used on average since this was last asked. Null when it is off, or that isn't known.</summary>
	Usage? Measure();

	/// <summary>A line of the server's console.</summary>
	event Action<string>? Line;

	/// <summary>The console can be followed again. Lines from before this may have been missed.</summary>
	event Action? ConsoleBack;

	/// <summary>The server ended without being asked to.</summary>
	event Action? Crashed;

	Task StartAsync(CancellationToken cancel);
	Task StopAsync(CancellationToken cancel);

	/// <summary>Types one line into the server's console.</summary>
	Task SendAsync(string line, CancellationToken cancel);
}

/// <summary>The connection couldn't do what was asked. The message is fit to show.</summary>
public class ProblemException(Text text, Exception? inner = null) : Exception(null, inner)
{
	public Text Text => text;
	public override string Message => text.ToString();

	/// <summary>True when trying again won't help until someone changes the settings, such as after a wrong password.</summary>
	public bool NeedsNewSettings { get; init; }
}
