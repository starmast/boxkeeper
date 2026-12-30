using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Connections;

namespace Boxkeeper.Panel.Updates;

/// <summary>A published version, and its download for this kind of computer.</summary>
/// <param name="Hash">What SHA-256 makes of the download.</param>
public sealed record Release(Version Version, string File, string Hash);

/// <summary>Where new versions come from: a project's releases on GitHub, or a copy of them with the same addresses.</summary>
/// <param name="Address">Such as "https://github.com/someone/boxkeeper", or null when the panel can't update itself.</param>
/// <param name="Problem">Why there is no address, or null.</param>
public sealed partial record ReleaseSource(string? Address, Text? Problem)
{
	[GeneratedRegex(@"^[A-Za-z0-9-]{1,39}/[A-Za-z0-9._-]{1,100}\z")]
	private static partial Regex Project { get; }

	[GeneratedRegex(@"^([0-9a-f]{64}) [ *](boxkeeper-(\d{1,5}\.\d{1,5}\.\d{1,5})-(windows\.zip|linux\.tar\.gz))\r?$", RegexOptions.Multiline)]
	private static partial Regex Line { get; }

	/// <param name="option">What the owner chose: a project, an address, "off" or nothing.</param>
	/// <param name="builtIn">The project that this copy was released by. A copy that someone built by hand has none.</param>
	public static ReleaseSource Find(string? option, string? builtIn)
	{
		var value = string.IsNullOrWhiteSpace(option) ? builtIn?.Trim() : option.Trim();
		if (string.IsNullOrEmpty(value)) return new(null, $"This copy of Boxkeeper wasn't made by a release, so it doesn't know where to find new versions. The option --Updates tells it.");
		if (value == "off") return new(null, $"Updates are turned off by the option --Updates.");
		if (Project.IsMatch(value)) return new("https://github.com/" + value, null);
		if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))) return new(value.TrimEnd('/'), null);
		return new(null, $"The option --Updates has to be a project on GitHub, such as someone/boxkeeper, or \"off\".");
	}

	/// <summary>The end of the download's name for this computer, or null when there is no download for it.</summary>
	private static string? System => RuntimeInformation.ProcessArchitecture != Architecture.X64 ? null : OperatingSystem.IsWindows() ? "windows.zip" : OperatingSystem.IsLinux() ? "linux.tar.gz" : null;

	/// <summary>What is new in a version.</summary>
	public string Notes(Version version) => $"{Address}/releases/tag/v{version}";

	public string Download(Release release) => $"{Address}/releases/download/v{release.Version}/{release.File}";

	/// <summary>
	/// The newest version. The list of checksums that comes with every release says it all, so this needs nothing else from GitHub.
	/// </summary>
	public async Task<Release> NewestAsync(HttpClient client, CancellationToken cancel)
	{
		if (Address is null) throw new ProblemException(Problem!);
		if (System is null) throw new ProblemException($"There is no download for this kind of computer.");
		using var response = await client.GetAsync(Address + "/releases/latest/download/SHA256SUMS", HttpCompletionOption.ResponseHeadersRead, cancel);
		if (response.StatusCode == HttpStatusCode.NotFound) throw new ProblemException($"There are no releases at {Address} yet.");
		response.EnsureSuccessStatusCode();
		await response.Content.LoadIntoBufferAsync(64 * 1024, cancel);
		return Read(await response.Content.ReadAsStringAsync(cancel), System) ?? throw new ProblemException($"The newest release has no download for this kind of computer.");
	}

	public static Release? Read(string sums, string system) =>
		Line.Matches(sums).FirstOrDefault(m => m.Groups[4].Value == system) is { } match ? new Release(Version.Parse(match.Groups[3].Value), match.Groups[2].Value, match.Groups[1].Value) : null;
}
