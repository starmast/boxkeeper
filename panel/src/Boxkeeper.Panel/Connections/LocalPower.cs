using System.Diagnostics;
using System.Text;

namespace Boxkeeper.Panel.Connections;

/// <summary>Runs the server as a program on this computer and types into its console.</summary>
public sealed class LocalPower(Func<string?> program, Func<IReadOnlyList<string>> arguments, ILogger logger) : IServerPower, IAsyncDisposable
{
	private static readonly TimeSpan StopPatience = TimeSpan.FromSeconds(20), KillPatience = TimeSpan.FromSeconds(5);

	/// <summary>How long a server can take to close after someone typed "quit". If it ends later than that, it is for another reason.</summary>
	private static readonly TimeSpan QuitPatience = TimeSpan.FromMinutes(2);

	/// <summary>
	/// The server's program from its start to its end. A Process has a lock of its own, which it holds while it says that the program ended. So nothing
	/// here may ask it whether it did while holding _lock, or the two can wait for each other forever.
	/// </summary>
	private sealed class Run(Process process)
	{
		private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public Process Process => process;

		/// <summary>Done once everything about the end is written down.</summary>
		public Task Ended => _ended.Task;

		public bool IsOver => _ended.Task.IsCompleted;

		/// <summary>When its use of the processor was last looked at, and how much that was in total.</summary>
		public (long At, TimeSpan Cpu) Measured { get; set; } = (Stopwatch.GetTimestamp(), TimeSpan.Zero);

		public void End() => _ended.TrySetResult();
	}

	private readonly Lock _lock = new();
	private readonly SemaphoreSlim _stopTurn = new(1, 1);
	private Run? _run;
	private IReadOnlyList<string> _startedWith = [];
	private string? _lastLine;
	private bool _stopping;

	/// <summary>When someone last typed "quit" in the console.</summary>
	private long? _quitAt;

	public event Action<string>? Line;

	/// <summary>Never raised. This console is there as long as the server is.</summary>
	public event Action? ConsoleBack { add { } remove { } }

	public event Action? Crashed;

	public Text? LastFailure { get; private set; }

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? StoppedAt { get; private set; }

	public bool IsRunning
	{
		get { lock (_lock) return _run is { IsOver: false }; }
	}

	public bool HearsConsole => IsRunning;

	public bool NeedsRestart => IsRunning && !_startedWith.SequenceEqual(arguments());

	public Task StartAsync(CancellationToken cancel)
	{
		if (program() is not { } path) throw new ProblemException($"There is no s&box server in this server's folder yet.");
		if (Path.GetFileName(path) == "sbox-server") LinuxPackages.Check(withSteamCmd: false);
		lock (_lock)
		{
			if (_run is { IsOver: false }) return Task.CompletedTask;
			cancel.ThrowIfCancellationRequested(); // The panel may be closing.

			var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
			var start = LocalConnection.Starting(path);
			start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
			UseOwnSteam(start);
			start.StandardInputEncoding = start.StandardOutputEncoding = start.StandardErrorEncoding = utf8;
			_startedWith = arguments();
			foreach (var argument in _startedWith) start.ArgumentList.Add(argument);

			var process = new Process { StartInfo = start, EnableRaisingEvents = true };
			process.OutputDataReceived += (_, e) => Remember(e.Data);
			process.ErrorDataReceived += (_, e) => Remember(e.Data);
			var run = new Run(process);
			process.Exited += (_, _) => Task.Run(() => OnExited(run)); // Later, without the lock that the Process holds now.

			_lastLine = null;
			_stopping = false;
			_quitAt = null;
			LastFailure = null;
			try { process.Start(); }
			catch (System.ComponentModel.Win32Exception e)
			{
				process.Dispose();
				throw new ProblemException($"The server couldn't be started: {e.Message}", e);
			}
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
			_run?.Process.Dispose();
			_run = run;
			StartedAt = DateTimeOffset.UtcNow;
		}
		logger.LogInformation("Server started.");
		return Task.CompletedTask;
	}

	/// <summary>
	/// On Linux the server comes with Steam's client library but doesn't look there. It starts without it, but then nobody can join.
	/// </summary>
	private static void UseOwnSteam(ProcessStartInfo start)
	{
		var folder = Path.Combine(start.WorkingDirectory, "bin", "linuxsteamrt64");
		if (!OperatingSystem.IsLinux() || !File.Exists(Path.Combine(folder, "steamclient.so"))) return;
		start.Environment["LD_LIBRARY_PATH"] = start.Environment.TryGetValue("LD_LIBRARY_PATH", out var others) && others is { Length: > 0 } ? $"{folder}:{others}" : folder;
	}

	private void Remember(string? line)
	{
		if (string.IsNullOrWhiteSpace(line)) return;
		if (!line.Contains("[Boxkeeper] news ", StringComparison.Ordinal)) _lastLine = line; // Never why a server stopped.
		Line?.Invoke(line);
	}

	private void OnExited(Run run)
	{
		lock (_lock)
		{
			if (run != _run) return;
			StoppedAt = DateTimeOffset.UtcNow;

			// Someone wanted it to end, with the Stop button or by typing "quit". Even if it crashes while it closes, it has to stay off.
			var isWanted = _stopping || (_quitAt is { } at && Stopwatch.GetElapsedTime(at) < QuitPatience);
			var code = isWanted ? 0 : run.Process.ExitCode;
			if (code != 0) LastFailure = $"The server stopped by itself (code {code}). Its last line was: {_lastLine ?? "-"}";
			run.End();
			if (code == 0) return;
		}
		logger.LogWarning("{Failure}", LastFailure);
		Crashed?.Invoke();
	}

	public Usage? Measure()
	{
		Run run;
		lock (_lock)
		{
			if (_run is not { IsOver: false } running) return null;
			run = running;
		}
		try
		{
			// With a Process of its own. The other one would have to forget what it knows, while something else may be using it.
			using var process = Process.GetProcessById(run.Process.Id);
			var (before, now) = (run.Measured, (At: Stopwatch.GetTimestamp(), Cpu: process.TotalProcessorTime));
			run.Measured = now;
			return new Usage(100 * Math.Max(0, (now.Cpu - before.Cpu) / Stopwatch.GetElapsedTime(before.At, now.At)), process.WorkingSet64);
		}
		catch (Exception e) when (e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception) { return null; } // It just ended.
	}

	public async Task SendAsync(string line, CancellationToken cancel)
	{
		Process process;
		lock (_lock)
		{
			process = _run is { IsOver: false } run ? run.Process : throw new ProblemException($"The server isn't running.");
			if (line.Split(';').Any(c => c.Trim().Equals("quit", StringComparison.OrdinalIgnoreCase))) _quitAt = Stopwatch.GetTimestamp();
		}
		try
		{
			await process.StandardInput.WriteLineAsync(line.AsMemory(), cancel);
			await process.StandardInput.FlushAsync(cancel);
		}
		catch (IOException e) { throw new ProblemException($"The server is closing.", e); }
	}

	/// <summary>Asks the server to quit, and ends it if it doesn't.</summary>
	public async Task StopAsync(CancellationToken cancel)
	{
		// Someone can press Stop while the panel itself is closing.
		await _stopTurn.WaitAsync(cancel);
		try { await StopNowAsync(cancel); }
		finally { _stopTurn.Release(); }
	}

	private async Task StopNowAsync(CancellationToken cancel)
	{
		Run run;
		lock (_lock)
		{
			if (_run is not { IsOver: false } running) return;
			run = running;
			_stopping = true;
		}

		var process = run.Process;
		try
		{
			await process.StandardInput.WriteLineAsync("quit".AsMemory(), cancel);
			await process.StandardInput.FlushAsync(cancel);
		}
		catch (IOException) { } // It is already closing.

		using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
		patience.CancelAfter(StopPatience);
		try { await process.WaitForExitAsync(patience.Token); }
		catch (OperationCanceledException)
		{
			logger.LogWarning("The server didn't quit in time, so it was ended.");
			process.Kill(entireProcessTree: true);
		}

		// Until then it counts as running, and wouldn't start again.
		await Task.WhenAny(run.Ended, Task.Delay(KillPatience, CancellationToken.None));
		logger.LogInformation("Server stopped.");
	}

	public async ValueTask DisposeAsync()
	{
		await StopAsync(CancellationToken.None);
		lock (_lock)
		{
			// Cleared as well, because shutting down can come through here twice.
			_run?.Process.Dispose();
			_run = null;
		}
	}
}
