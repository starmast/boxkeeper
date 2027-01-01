using System.Text;

namespace FakeServer;

/// <summary>
/// A pretend server with a few players. Typing "quit" stops it, "crash" ends it badly and "silent" stops the addon answering.
/// The start options +crash and +silent do the same from the beginning. With +newer it is a version of the game that the compiled part of the addon
/// doesn't fit, and +unfit is the same for the plugin. With +badquit it crashes while it closes. With +empty nobody is playing, and +busy is a full
/// server. It also pretends to be SteamCMD, which "installs" this same program, and a downloaded version of the panel.
/// </summary>
internal static class FakeServerProgram
{
	private static int Main(string[] args)
	{
		Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
		if (Environment.GetEnvironmentVariable("BOXKEEPER_Launcher") is not null) return FakePanel.Run(args);
		if (args.Contains("+quit")) return FakeSteamCmd.Run(args);

		Console.WriteLine("Fake s&box server");
		Console.WriteLine("Options: " + string.Join(' ', args));
		if (args.Contains("+crash"))
		{
			Console.WriteLine("Something went wrong");
			return 3;
		}

		var code = Path.Combine(AppContext.BaseDirectory, "addons", "sandbox", "Code");
		if (args.Contains("+newer") && File.Exists(Path.Combine(code, "BoxkeeperHardware.cs")))
		{
			Console.WriteLine("16:42:58 Generic  Compile of 'facepunch.sandbox' Failed:");
			Console.WriteLine("16:42:58 Generic  Error | 'SystemInfo' does not contain a definition for 'Gpu' - BoxkeeperHardware.cs:21,52");
			Console.WriteLine("16:42:58 Generic  Error | 'SystemInfo' does not contain a definition for 'Gpu' - BoxkeeperHardware.cs:24,80");
			while (Console.ReadLine() is { } typed && typed != "quit") { }
			return 0;
		}

		if (args.Contains("+unfit") && File.Exists(Path.Combine(AppContext.BaseDirectory, "mounts", "boxkeeper", "boxkeeper.sbproj")))
		{
			Console.WriteLine("00:48:25 Generic  Compile of 'local.boxkeeper' Failed:");
			Console.WriteLine("00:48:25 Generic  Error | 'WebSocket' does not contain a definition for 'Send' - BoxkeeperSocket.cs:21,52");
			Console.WriteLine("00:48:25 Generic  Failed to compile mount: Boxkeeper");
		}

		using var addon = new FakeAddon(AppContext.BaseDirectory);
		addon.Fill();
		if (args.SkipWhile(a => a != "+hostname").Skip(1).FirstOrDefault() is { } name) addon.Name = name;
		if (args.Contains("+empty")) addon.Players.Clear();
		if (args.Contains("+busy")) addon.FillALot();
		addon.Said += Console.WriteLine;
		addon.Silent = args.Contains("+silent");
		addon.Start();

		while (Console.ReadLine() is { } line)
		{
			if (line.Split(';').Any(c => c.Trim().Equals("quit", StringComparison.OrdinalIgnoreCase))) return args.Contains("+badquit") ? 139 : 0;
			if (line == "crash") return 3;
			if (line == "silent") addon.Silent = true;
			else if (line.StartsWith("print ", StringComparison.Ordinal)) Console.WriteLine(line[6..]);
			else if (line == "sv_password") Console.WriteLine($"sv_password = \"{args.SkipWhile(a => a != "+sv_password").Skip(1).FirstOrDefault()}\"");
			else if (line == "status") Console.WriteLine($"{addon.Players.Count} players");
			else Console.WriteLine($"Unknown command: {line}");
		}
		return 0;
	}
}

/// <summary>
/// A version of the panel that the launcher starts. The file "does" next to it says what it does: "work", "crash", "hang" before it is ready, or
/// "again", which works once and then asks for another start.
/// </summary>
internal static class FakePanel
{
	public static int Run(string[] args)
	{
		var version = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!;
		File.WriteAllText(Path.Combine(version, "launcher"), Environment.GetEnvironmentVariable("BOXKEEPER_Launcher") + " " + Environment.GetEnvironmentVariable("BOXKEEPER_LauncherVersion")); // Before the log, which the tests wait for.
		File.AppendAllText(Path.Combine(Path.GetDirectoryName(version)!, "log.txt"), Path.GetFileName(version) + " " + string.Join(' ', args) + "\n");
		var does = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "does"));
		if (does == "crash") return 3;
		if (does == "hang") Thread.Sleep(Timeout.Infinite);
		File.WriteAllText(Path.Combine(version, "works"), "");
		if (does == "again")
		{
			File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "does"), "work");
			return 75;
		}
		while (Console.Read() >= 0) { }
		return 5;
	}
}

/// <summary>Answers the few things the panel asks of SteamCMD.</summary>
internal static class FakeSteamCmd
{
	private const string Manifest = "\"AppState\"\n{\n\t\"appid\"\t\t\"1892930\"\n\t\"buildid\"\t\t\"200\"\n}\n";

	public static int Run(string[] args)
	{
		Console.WriteLine("Steam Console Client (c) Valve Corporation");
		if (args.Contains("+app_info_print"))
		{
			Console.WriteLine("\"1892930\"\n{\n\t\"depots\"\n\t{\n\t\t\"branches\"\n\t\t{\n\t\t\t\"public\"\n\t\t\t{\n\t\t\t\t\"buildid\"\t\t\"200\"\n\t\t\t}\n\t\t\t\"staging\"\n\t\t\t{\n\t\t\t\t\"buildid\"\t\t\"999\"\n\t\t\t}\n\t\t}\n\t}\n}");
			return 0;
		}

		var folder = args[Array.IndexOf(args, "+force_install_dir") + 1];
		var marker = Path.Combine(folder, "first-try");
		if (folder.Contains("needs-two-tries", StringComparison.Ordinal) && !File.Exists(marker))
		{
			File.WriteAllText(marker, "");
			Console.WriteLine("ERROR! Failed to install app '1892930' (Missing configuration)");
			return 8;
		}
		if (folder.Contains("never-works", StringComparison.Ordinal) || File.Exists(Path.Combine(folder, "disk-full")))
		{
			Console.WriteLine("ERROR! Not enough disk space");
			return 8;
		}

		foreach (var step in new[] { 10, 60, 100 }) Console.WriteLine($" Update state (0x61) downloading, progress: {step}.00 ({step} / 100)");
		foreach (var file in Directory.GetFiles(AppContext.BaseDirectory).Where(f => Path.GetFileName(f) is var n && (n.StartsWith("sbox-server", StringComparison.Ordinal) || n == "Boxkeeper.Panel.dll")))
			File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);
		Directory.CreateDirectory(Path.Combine(folder, "steamapps"));
		File.WriteAllText(Path.Combine(folder, "steamapps", "appmanifest_1892930.acf"), Manifest);

		Directory.CreateDirectory(Path.Combine(folder, "mounts", "quake"));
		Directory.CreateDirectory(Path.Combine(folder, "addons", "sandbox", "Code"));
		File.WriteAllText(Path.Combine(folder, "addons", "sandbox", "Code", "Player.cs"), "// The real one is longer.");
		File.WriteAllText(Path.Combine(folder, "addons", "sandbox", "sandbox.sbproj"), "{}");

		// The real one also brings its own example of this file back, and starts many lines with codes for a terminal.
		Directory.CreateDirectory(Path.Combine(folder, "config"));
		File.WriteAllText(Path.Combine(folder, "config", "users.json"), "[ /* example */ ]");
		Console.WriteLine("\u001b[0m Update state (0x5) verifying install, progress: 50.12 (1 / 2)");
		Console.WriteLine("\u001b[0mSuccess! App '1892930' fully installed.");
		return 0;
	}
}
