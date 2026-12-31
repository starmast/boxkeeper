using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Boxkeeper.Panel.Updates;

/// <summary>
/// Starts the panel when the owner signs in to Windows. It starts the program that the owner installed, because that one starts the newest version.
/// </summary>
/// <param name="arguments">What the panel was started with.</param>
/// <param name="program">The program that the owner installed.</param>
public partial class StartWithWindows(IReadOnlyList<string> arguments, string program, string data)
{
	/// <summary>Where Windows keeps what the current user starts with, and what they turned off in the Task Manager.</summary>
	private const string Entries = @"Software\Microsoft\Windows\CurrentVersion\Run", TurnedOff = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", Name = "Boxkeeper";

	/// <summary>Windows ignores longer ones.</summary>
	private const int Longest = 260;

	/// <summary>The options that count for every start. The value says whether it is a folder or a file.</summary>
	private static readonly Dictionary<string, bool> Kept = new(StringComparer.OrdinalIgnoreCase)
	{
		["Url"] = false, ["PublicUrl"] = false, ["Proxy"] = false, ["Updates"] = false, ["Data"] = true, ["Backups"] = true, ["SteamCmd"] = true,
	};

	/// <summary>Where the data is, which often has a password in it.</summary>
	private static readonly string[] Secret = ["Database", "DatabasePassword"];

	/// <summary>The ones that are only for a single start.</summary>
	private static readonly HashSet<string> Once = new(StringComparer.OrdinalIgnoreCase) { "ResetPassword", "OpenBrowser", "Minimized", "CopyFrom", "CopyFromPassword", "DebugLogs" };

	/// <summary>Whether this makes sense here. A Windows service starts by itself, and has no user who signs in.</summary>
	public virtual bool IsPossible => OperatingSystem.IsWindows() && Environment.UserInteractive && Path.GetFileNameWithoutExtension(program) != "dotnet";

	public bool IsOn => Read() is { } entry && entry.StartsWith(Quoted(program), StringComparison.OrdinalIgnoreCase);

	/// <summary>Turns it on or off. Returns why that isn't possible, or null.</summary>
	public Text? Use(bool isOn)
	{
		if (!isOn)
		{
			if (IsOn) Write(null);
			return null;
		}
		var (command, problem) = Command();
		if (problem is null) Write(command);
		return problem;
	}

	/// <summary>What Windows should run, or why it can't.</summary>
	private (string Command, Text? Problem) Command()
	{
		var options = new ConfigurationBuilder().AddCommandLine([.. arguments]).Build().AsEnumerable().Where(o => o.Value is not null).ToDictionary(o => o.Key, o => o.Value!, StringComparer.OrdinalIgnoreCase);

		// What was only set in one window is gone the next time. What Windows keeps for the user is still there.
		foreach (var option in Kept.Keys.Concat(Secret))
		{
			var name = "BOXKEEPER_" + option;
			if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
				&& value != (Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine)))
				options.TryAdd(option, value);
		}

		// Every program of this user can read the command, so a password must never get in there.
		if (Secret.Any(options.ContainsKey))
			return ("", (Text)$"First write the address of the database into the file {Path.Combine(data, "database.txt")}, and start the panel without the option for it. Otherwise its password could end up where other programs can read it.");
		foreach (var name in Once) options.Remove(name);
		if (options.Keys.FirstOrDefault(k => !Kept.ContainsKey(k)) is { } unknown) return ("", (Text)$"The panel was started with the option \"{unknown}\", which can't be kept. Start it without that one first.");

		// The panel finds its usual folder by itself.
		if (string.Equals(data, Path.Combine(Path.GetDirectoryName(program)!, "boxkeeper-data"), StringComparison.OrdinalIgnoreCase)) options.Remove("Data");
		else options["Data"] = data;

		var command = Quoted(program) + string.Concat(options.OrderBy(o => o.Key, StringComparer.OrdinalIgnoreCase).Select(o => $" --{o.Key} {Quoted(Kept[o.Key] ? Path.GetFullPath(o.Value) : o.Value)}")) + " --Minimized true";
		return command.Length <= Longest ? (command, null) : ("", (Text)$"Windows only takes short commands, and this one has {command.Length} characters instead of at most {Longest}. Move the program to a folder with a shorter path.");
	}

	/// <summary>In quotes, the way Windows programs read them.</summary>
	private static string Quoted(string text) => '"' + Trailing.Replace(BeforeQuote.Replace(text, @"$1$1\"""), "$1$1") + '"';

	[GeneratedRegex(@"(\\*)""")]
	private static partial Regex BeforeQuote { get; }

	[GeneratedRegex(@"(\\+)\z")]
	private static partial Regex Trailing { get; }

	/// <summary>The command that Windows runs now, or null.</summary>
	protected virtual string? Read()
	{
		if (!OperatingSystem.IsWindows()) return null;
		using var entries = Registry.CurrentUser.OpenSubKey(Entries);
		using var turnedOff = Registry.CurrentUser.OpenSubKey(TurnedOff);

		// An odd first byte means that the user turned it off in the Task Manager.
		return turnedOff?.GetValue(Name) is byte[] and [var state, ..] && state % 2 == 1 ? null : entries?.GetValue(Name) as string;
	}

	protected virtual void Write(string? command)
	{
		if (!OperatingSystem.IsWindows()) return;
		using var entries = Registry.CurrentUser.CreateSubKey(Entries);
		if (command is null) entries.DeleteValue(Name, throwOnMissingValue: false);
		else entries.SetValue(Name, command);
		using var turnedOff = Registry.CurrentUser.OpenSubKey(TurnedOff, writable: true);
		turnedOff?.DeleteValue(Name, throwOnMissingValue: false);
	}

	/// <summary>Puts the panel's window into the taskbar, so that it isn't in the way after signing in.</summary>
	[SupportedOSPlatform("windows")]
	public static void Minimize() => ShowWindow(GetConsoleWindow(), 6);

	[DllImport("kernel32.dll")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static extern nint GetConsoleWindow();

	[DllImport("user32.dll")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool ShowWindow(nint window, int how);
}
