using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Boxkeeper.Panel.Connections;

namespace Boxkeeper.Panel.Servers;

public sealed class SteamCmdOptions
{
	/// <summary>An existing SteamCMD program to use. Without one, the panel downloads its own from Valve.</summary>
	public string? Program { get; set; }

	public string? Folder { get; set; }
}

/// <summary>Installs and updates the dedicated server with Valve's SteamCMD.</summary>
public sealed partial class SteamCmd(SteamCmdOptions options, IHttpClientFactory http, ILogger<SteamCmd> logger) : IDisposable
{
	public const string AppId = "1892930";
	private const string WindowsDownload = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";
	private const string LinuxDownload = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz";
	private const int Tries = 3;

	// SteamCMD can't run twice at once from one folder.
	private readonly SemaphoreSlim _turn = new(1, 1);
	private (string Build, DateTimeOffset At)? _latest;

	public void Dispose() => _turn.Dispose();

	private string Folder => options.Folder!;
	private string Program => options.Program ?? Path.Combine(Folder, OperatingSystem.IsWindows() ? "steamcmd.exe" : "steamcmd.sh");

	[GeneratedRegex("\"buildid\"\\s+\"(\\d+)\"")]
	private static partial Regex BuildId { get; }

	[GeneratedRegex("\"branches\"\\s*\\{\\s*\"public\"\\s*\\{[^}]*?\"buildid\"\\s+\"(\\d+)\"")]
	private static partial Regex PublicBuildId { get; }

	[GeneratedRegex(@"^Update state \(0x[0-9a-f]+\) (downloading|verifying)[^,]*, progress: (\d+)\.")]
	private static partial Regex Progress { get; }

	/// <summary>How far SteamCMD is, such as "36% downloaded", or null when a line doesn't say.</summary>
	public static Text? ProgressIn(string line) =>
		Progress.Match(line) is not { Success: true } match ? null
		: match.Groups[1].Value == "downloading" ? (Text)$"{match.Groups[2].Value}% downloaded" : $"{match.Groups[2].Value}% checked";

	/// <summary>The version installed by SteamCMD, or null when something else installed this server, such as Steam itself.</summary>
	public static string? InstalledBuild(string serverFolder)
	{
		// Next to the server when a folder was chosen, and two folders up in SteamCMD's own library.
		foreach (var place in new[] { Path.Combine(serverFolder, "steamapps"), Path.Combine(serverFolder, "..", "..") })
		{
			var file = Path.Combine(place, $"appmanifest_{AppId}.acf");
			if (File.Exists(file) && BuildId.Match(File.ReadAllText(file)) is { Success: true } match) return match.Groups[1].Value;
		}
		return null;
	}

	/// <summary>The newest version Steam has, or null when it couldn't be asked.</summary>
	public async Task<string?> LatestBuildAsync(CancellationToken cancel)
	{
		if (_latest is { } known && DateTimeOffset.UtcNow - known.At < TimeSpan.FromMinutes(10)) return known.Build;

		var output = new System.Text.StringBuilder();
		await RunAsync(["+login", "anonymous", "+app_info_update", "1", "+app_info_print", AppId, "+quit"], line => output.AppendLine(line), cancel);
		if (PublicBuildId.Match(output.ToString()) is not { Success: true } match) return null;
		_latest = (match.Groups[1].Value, DateTimeOffset.UtcNow);
		return _latest.Value.Build;
	}

	/// <summary>Installs the server into a folder, or updates the one that is there.</summary>
	public async Task InstallAsync(string serverFolder, Action<string> say, CancellationToken cancel)
	{
		Directory.CreateDirectory(serverFolder);

		// The server comes with an example of this file, and SteamCMD puts that back over the owner's own list of admins.
		var admins = Path.Combine(serverFolder, "config", "users.json");
		var before = File.Exists(admins) ? await File.ReadAllBytesAsync(admins, cancel) : null;
		try { await TryInstallAsync(serverFolder, say, cancel); }
		finally
		{
			if (before is not null && (!File.Exists(admins) || !File.ReadAllBytes(admins).AsSpan().SequenceEqual(before)))
			{
				Directory.CreateDirectory(Path.GetDirectoryName(admins)!);
				File.WriteAllBytes(admins, before);
			}
		}
		if (LocalConnection.FindProgram(serverFolder) is null) throw new ProblemException($"SteamCMD finished, but the server program isn't there.");
		LinkSteamClient(say);
	}

	private async Task TryInstallAsync(string serverFolder, Action<string> say, CancellationToken cancel)
	{
		for (var attempt = 1; ; attempt++)
		{
			var finished = false;
			await RunAsync(["+force_install_dir", serverFolder, "+login", "anonymous", "+app_update", AppId, "validate", "+quit"], line =>
			{
				finished |= line.StartsWith("Success!", StringComparison.Ordinal);
				say(line);
			}, cancel);
			if (finished) return;

			// The first run often only updates SteamCMD itself.
			if (attempt == Tries) throw new ProblemException($"SteamCMD couldn't install the server. The console shows why.");
			say("SteamCMD didn't finish. Trying again…");
		}
	}

	private async Task RunAsync(IEnumerable<string> arguments, Action<string> say, CancellationToken cancel)
	{
		await _turn.WaitAsync(cancel);
		try
		{
			if (options.Program is null) LinuxPackages.Check(withSteamCmd: true);
			if (!File.Exists(Program)) await DownloadAsync(say, cancel);
			var start = LocalConnection.Starting(Program);
			start.RedirectStandardOutput = start.RedirectStandardError = start.RedirectStandardInput = true;
			foreach (var argument in arguments) start.ArgumentList.Add(argument);

			using var process = new Process { StartInfo = start };
			process.OutputDataReceived += (_, e) => Hear(e.Data);
			process.ErrorDataReceived += (_, e) => Hear(e.Data);
			process.Start();
			process.StandardInput.Close(); // It must never sit waiting for someone to type.
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
			try { await process.WaitForExitAsync(cancel); }
			catch (OperationCanceledException)
			{
				process.Kill(entireProcessTree: true);
				throw;
			}
		}
		finally { _turn.Release(); }

		void Hear(string? line)
		{
			line = ConsoleLog.Clean(line ?? "").Trim(); // It puts invisible codes in front of many lines.
			if (line != "") say(line);
		}
	}

	private async Task DownloadAsync(Action<string> say, CancellationToken cancel)
	{
		if (options.Program is not null) throw new ProblemException($"SteamCMD isn't at {options.Program}");
		say("Downloading SteamCMD from Valve…");
		logger.LogInformation("Downloading SteamCMD to {Folder}.", Folder);
		Directory.CreateDirectory(Folder);
		try
		{
			using var client = http.CreateClient("downloads");
			await using var download = await client.GetStreamAsync(OperatingSystem.IsWindows() ? WindowsDownload : LinuxDownload, cancel);
			if (OperatingSystem.IsWindows())
			{
				using var memory = new MemoryStream();
				await download.CopyToAsync(memory, cancel);
				await using var zip = new ZipArchive(memory);
				await zip.ExtractToDirectoryAsync(Folder, overwriteFiles: true, cancel);
			}
			else
			{
				await using var unpacked = new GZipStream(download, CompressionMode.Decompress);
				await TarFile.ExtractToDirectoryAsync(unpacked, Folder, overwriteFiles: true, cancel);
			}
		}
		catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException)
		{
			throw new ProblemException($"SteamCMD couldn't be downloaded: {e.Message}", e);
		}
	}

	/// <summary>
	/// On Windows the server needs Steam's own client files but doesn't come with them. This points it at SteamCMD's, as
	/// Facepunch's instructions say, and leaves a working Steam installation alone. On Linux <see cref="LocalPower"/> does this.
	/// </summary>
	private void LinkSteamClient(Action<string> say)
	{
		if (!OperatingSystem.IsWindows()) return;
		var home = Path.GetDirectoryName(Program)!;
		using var key = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Valve\Steam\ActiveProcess");
		foreach (var (name, file) in new[] { ("SteamClientDll64", "steamclient64.dll"), ("SteamClientDll", "steamclient.dll") })
		{
			if (File.Exists(key.GetValue(name) as string) || !File.Exists(Path.Combine(home, file))) continue;
			key.SetValue(name, Path.Combine(home, file), RegistryValueKind.String);
			say($"Told Steam's settings to use SteamCMD's {file}.");
		}
	}
}
