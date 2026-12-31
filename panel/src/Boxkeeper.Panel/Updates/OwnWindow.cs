using System.Runtime.InteropServices;

namespace Boxkeeper.Panel.Updates;

/// <summary>A window that Windows opened only for this program. It closes with the program, and takes along why.</summary>
public static class OwnWindow
{
	/// <summary>Leaves the window open after a failure, until someone has read it.</summary>
	/// <returns>The same code, to end with.</returns>
	public static int Closing(int code)
	{
		if (code == 0 || !OperatingSystem.IsWindows() || !Environment.UserInteractive || Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected) return code;
		if (GetConsoleProcessList(new uint[2], 2) != 1) return code; // It belongs to someone else too, such as a command line.
		Console.WriteLine("\nPress Enter to close this window.");
		Console.ReadLine();
		return code;
	}

	/// <summary>How many programs share this one's window.</summary>
	[DllImport("kernel32.dll")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static extern uint GetConsoleProcessList([Out] uint[] programs, uint most);
}
