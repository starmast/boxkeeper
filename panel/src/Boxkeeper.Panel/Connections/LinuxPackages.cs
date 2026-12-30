using System.Runtime.InteropServices;

namespace Boxkeeper.Panel.Connections;

/// <summary>
/// Finds out which system packages are missing on Linux. The s&amp;box server and SteamCMD expect a few that small systems leave
/// out, and their own messages about it don't say what to do.
/// </summary>
public static class LinuxPackages
{
	private sealed record Package(string What, string Debian, string Fedora);

	private static readonly Package For32Bit = new("32-bit support", "lib32gcc-s1", "glibc.i686 libstdc++.i686");
	private static readonly Package ForFonts = new("fontconfig", "libfontconfig1", "fontconfig");

	/// <summary>Makes sure that the server can run, and SteamCMD too when it is about to be used.</summary>
	public static void Check(bool withSteamCmd)
	{
		if (!OperatingSystem.IsLinux()) return;
		var missing = new List<Package>();
		if (withSteamCmd && !File.Exists("/lib/ld-linux.so.2")) missing.Add(For32Bit); // SteamCMD is a 32-bit program.
		if (NativeLibrary.TryLoad("libfontconfig.so.1", out var library)) NativeLibrary.Free(library);
		else missing.Add(ForFonts);
		if (missing.Count > 0) throw new ProblemException(Explain(missing));
	}

	private static Text Explain(List<Package> missing) =>
		$"This computer still needs something for the s&box server: {string.Join(", ", missing.Select(p => p.What))}. " +
		$"On Ubuntu and Debian, run \"sudo apt install {string.Join(' ', missing.Select(p => p.Debian))}\". " +
		$"On Fedora, run \"sudo dnf install {string.Join(' ', missing.Select(p => p.Fedora))}\". Then try again.";
}
