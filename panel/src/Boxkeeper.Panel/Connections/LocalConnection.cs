using System.ComponentModel;
using System.Diagnostics;

namespace Boxkeeper.Panel.Connections;

/// <summary>A server on this computer.</summary>
public sealed class LocalConnection : IServerConnection
{
	private static readonly TimeSpan LookAgain = TimeSpan.FromSeconds(5);

	private readonly string _folder;
	private readonly LocalPower? _power;
	private bool _runsElsewhere;
	private long _lookedAt;

	/// <param name="arguments">Asked for at every start, so that changed settings are used without connecting again.</param>
	public LocalConnection(string folder, Func<IReadOnlyList<string>> arguments, TimeSpan pace, ILogger logger)
	{
		_folder = folder;
		Files = new LocalFiles(folder);
		Pace = pace;
		_power = new LocalPower(() => FindProgram(folder), arguments, logger);
	}

	public IServerFiles Files { get; }
	public IServerPower Power => _power!;
	public TimeSpan Pace { get; }
	public bool SharesClock => true;
	public Text? Trouble => Directory.Exists(_folder) ? null : (Text)$"The server's folder is missing: {_folder}";

	public bool RunsElsewhere
	{
		get
		{
			if (_power!.IsRunning) return false;
			if (_lookedAt != 0 && Stopwatch.GetElapsedTime(_lookedAt) < LookAgain) return _runsElsewhere;
			_lookedAt = Stopwatch.GetTimestamp();
			return _runsElsewhere = FindProgram(_folder) is { } program && IsRunning(program);
		}
	}

	private static bool IsRunning(string program)
	{
		var found = false;
		foreach (var process in Process.GetProcessesByName("sbox-server"))
		{
			using (process)
			{
				try { found |= string.Equals(process.MainModule?.FileName, Path.GetFullPath(program), StringComparison.OrdinalIgnoreCase); }
				catch (Exception e) when (e is Win32Exception or InvalidOperationException) { } // Someone else's, or it just ended.
			}
		}
		return found;
	}

	/// <summary>The server program in a folder, or null if there isn't one.</summary>
	public static string? FindProgram(string folder)
	{
		string[] names = OperatingSystem.IsWindows() ? ["sbox-server.exe", "sbox-server.dll"] : ["sbox-server", "sbox-server.dll"];
		return names.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
	}

	private static readonly string[] Private = ["BOXKEEPER_Database", "BOXKEEPER_CopyFrom"];

	/// <summary>How to start a program. A .NET program without its own .exe is started with "dotnet".</summary>
	public static ProcessStartInfo Starting(string program)
	{
		var start = new ProcessStartInfo(program) { WorkingDirectory = Path.GetDirectoryName(program)!, UseShellExecute = false, CreateNoWindow = true };

		// The address of the panel's database, with its password, is only for the panel.
		foreach (var name in start.Environment.Keys.Where(k => Private.Any(p => k.StartsWith(p, StringComparison.OrdinalIgnoreCase))).ToList()) start.Environment.Remove(name);
		if (!program.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return start;
		start.FileName = "dotnet";
		start.ArgumentList.Add(program);
		return start;
	}

	public ValueTask DisposeAsync() => _power!.DisposeAsync();
}
