using System.Diagnostics;
using System.Runtime.InteropServices;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Updates;

/// <summary>
/// Runs the newest version of the panel as another program, and stays as the one that Windows, systemd or Docker knows. If a new version
/// doesn't start, the one before it comes back. An installed program can be years older than the version it starts, so what
/// the two say to each other must stay the same: the variables, the exit code, and the end of the input that means "stop".
/// </summary>
/// <param name="patience">How long a new version may take to start for the first time.</param>
public sealed class Launcher(Versions versions, string data, IReadOnlyList<string> arguments, TimeSpan? patience = null)
{
	/// <summary>The path of the program that the owner installed, and its version.</summary>
	private const string Variable = "BOXKEEPER_Launcher", VersionVariable = "BOXKEEPER_LauncherVersion";

	/// <summary>The exit code of a panel that wants to be started again, as the newest version.</summary>
	public const int Again = 75;

	/// <summary>Where to write down what went wrong, besides the window.</summary>
	public FileLog? Log { get; init; }

	private readonly TimeSpan _patience = patience ?? TimeSpan.FromMinutes(3);
	private readonly Lock _lock = new();
	private Process? _running;
	private bool _isStopping;

	private static readonly string? GivenPath = Take(Variable), GivenVersion = Take(VersionVariable);

	/// <summary>Whether another Boxkeeper started this one.</summary>
	public static bool IsChild => GivenPath is not null;

	/// <summary>The program that the owner installed, which is the one to start. It can be older than this one.</summary>
	public static string InstalledProgram => GivenPath ?? Environment.ProcessPath!;

	/// <summary>The version of that program.</summary>
	public static string InstalledVersion => IsChild ? GivenVersion ?? "?" : Versions.Own.ToString();

	private static string? Take(string variable)
	{
		var value = Environment.GetEnvironmentVariable(variable);
		Environment.SetEnvironmentVariable(variable, null); // It isn't meant for the servers that the panel starts.
		return value;
	}

	/// <summary>Calls back when the program that started this one wants it to stop, or is gone.</summary>
	public static void WhenAskedToStop(Action stop) => new Thread(() =>
	{
		try
		{
			using var input = Console.OpenStandardInput();
			while (input.ReadByte() >= 0) { }
		}
		catch (IOException) { }
		stop();
	}) { IsBackground = true, Name = "Launcher" }.Start();

	/// <summary>Runs the panel until it ends for good, and returns its exit code.</summary>
	/// <param name="isRestart">The panel was running just now, in this program.</param>
	public async Task<int> RunAsync(bool isRestart)
	{
		void OnSignal(PosixSignalContext context)
		{
			context.Cancel = true;
			Stop();
		}
		using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);
		using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);
		using var quit = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, OnSignal);

		while (true)
		{
			var version = versions.Newest();
			var (code, hasWorked) = await RunAsync(version, isRestart);
			if (_isStopping || (code != Again && hasWorked))
			{
				// If it couldn't write down why by itself, this at least says that it happened.
				if (!_isStopping && code != 0) Log?.Write(LogLevel.Error, "Boxkeeper", $"The panel ended by itself (code {code})."); // not a text
				return code;
			}
			isRestart = true;
			if (code == Again) continue;

			var problem = $"Boxkeeper {version!.Version} didn't start (code {code}). The version before it starts again."; // not a text
			Console.WriteLine(problem);
			Log?.Write(LogLevel.Error, "Boxkeeper", problem);
			Versions.MarkFailed(version);
			versions.RestoreDatabase();
		}
	}

	/// <param name="version">The version to run, or null for this program itself.</param>
	private async Task<(int Code, bool HasWorked)> RunAsync(Versions.Downloaded? version, bool isRestart)
	{
		using var process = new Process { StartInfo = Starting(version, isRestart) };
		try
		{
			lock (_lock)
			{
				if (_isStopping) return (0, true);
				process.Start();
				_running = process;
			}
		}
		catch (System.ComponentModel.Win32Exception e)
		{
			Console.WriteLine(e.Message);
			return (1, version is null);
		}

		if (version is { HasWorked: false })
		{
			using var limit = new CancellationTokenSource(_patience);
			try
			{
				while (!version.HasWorked && !process.HasExited) await Task.Delay(100, limit.Token);
			}
			catch (OperationCanceledException) { process.Kill(entireProcessTree: true); }
		}
		await process.WaitForExitAsync();
		lock (_lock) _running = null;
		return (process.ExitCode, version is null or { HasWorked: true });
	}

	private ProcessStartInfo Starting(Versions.Downloaded? version, bool isRestart)
	{
		// The window and what is written in it are shared. The input isn't, because its end tells the other program to stop.
		var start = new ProcessStartInfo(version?.Program ?? Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardInput = true };
		if (version is null && Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet") start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
		foreach (var argument in arguments) start.ArgumentList.Add(argument);

		// The last one counts. Without this, the other program would look for its data next to itself.
		List<string> more = ["--Data", data];
		if (isRestart) more.AddRange(["--OpenBrowser", "false", "--ResetPassword", "false"]);
		foreach (var argument in more) start.ArgumentList.Add(argument);
		start.Environment[Variable] = Environment.ProcessPath;
		start.Environment[VersionVariable] = Versions.Own.ToString();
		return start;
	}

	public void Stop()
	{
		lock (_lock)
		{
			_isStopping = true;
			try { _running?.StandardInput.Close(); }
			catch (IOException) { } // It is already gone.
		}
	}
}

/// <summary>Closes the panel, and starts it again as the newest version there is.</summary>
public class Restarting(IHostApplicationLifetime life)
{
	public bool IsWanted { get; protected set; }

	public virtual void Now()
	{
		IsWanted = true;
		life.StopApplication();
	}
}
