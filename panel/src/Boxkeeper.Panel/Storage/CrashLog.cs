using Boxkeeper.Panel.Updates;

namespace Boxkeeper.Panel.Storage;

/// <summary>Writes down why the panel crashed. .NET only says that in the window, which closes with it.</summary>
public sealed class CrashLog : IDisposable
{
	/// <summary>What to do about a panel that doesn't start.</summary>
	public const string Hint = "To report this, start the panel once with --DebugLogs true. That writes a file with its logs, and says where.";

	private readonly FileLog _log;

	/// <summary>Whether the panel got as far as showing its pages.</summary>
	public bool HasStarted { get; set; }

	public CrashLog(FileLog log)
	{
		_log = log;
		AppDomain.CurrentDomain.UnhandledException += OnCrash;
		TaskScheduler.UnobservedTaskException += OnForgotten;
	}

	private void OnCrash(object sender, UnhandledExceptionEventArgs e)
	{
		_log.Write(LogLevel.Critical, "Boxkeeper", "The panel crashed.", e.ExceptionObject as Exception);
		Console.Error.WriteLine($"Boxkeeper crashed. {(e.ExceptionObject as Exception)?.Message}\n{Hint}");

		// .NET ends the program after this. Everything else in it goes on until then, so a panel that was running already must not wait here.
		if (!HasStarted) OwnWindow.Closing(1);
	}

	/// <summary>Nothing ends because of these, but nobody would hear of them.</summary>
	private void OnForgotten(object? sender, UnobservedTaskExceptionEventArgs e) => _log.Write(LogLevel.Warning, "Boxkeeper", "Something in the background went wrong.", e.Exception);

	public void Dispose()
	{
		AppDomain.CurrentDomain.UnhandledException -= OnCrash;
		TaskScheduler.UnobservedTaskException -= OnForgotten;
	}
}
