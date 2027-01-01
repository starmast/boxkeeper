using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Connections;

namespace Boxkeeper.Panel.Servers;

/// <summary>
/// The addon that comes with the panel. It goes into the gamemode's own files on the server, next to its other scripts, so it
/// needs no Workshop and always fits this panel. Changing it while the server runs breaks it until the next start.
/// </summary>
public static partial class AddonInstaller
{
	private const string Folder = "Assets/boxkeeper";
	private const string Sandbox = "addons/sandbox";

	/// <summary>
	/// Makes an ID from a player's hardware, which scripts can't do. The server compiles it with the gamemode, so if a game update breaks
	/// it, the gamemode doesn't start.
	/// </summary>
	private const string Compiled = "BoxkeeperHardware.cs";

	/// <summary>Written last, so an installation that was cut short counts as an old one.</summary>
	private const string Marker = "version.txt";

	public enum State { None, Old, Current }

	private sealed record Edition(IReadOnlyDictionary<string, byte[]> Files, byte[] Hardware, string Label);

	private static readonly Lazy<Edition> ForSandbox = new(() => Load("addon/core/", "addon/games/sandbox/"));
	private static readonly Lazy<Edition> ForOthers = new(() => Load("addon/core/"));

	public static string Version { get; } = typeof(AddonInstaller).Assembly.GetName().Version!.ToString(3);

	private static Edition Load(params string[] tops)
	{
		var files = Included(tops);
		using var hardware = new MemoryStream();
		using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Compiled)!) stream.CopyTo(hardware);
		return new Edition(files, hardware.ToArray(), LabelOf(files, hardware.ToArray()));
	}

	/// <summary>The files under these folders of the project that are inside the panel, by their place in there.</summary>
	internal static IReadOnlyDictionary<string, byte[]> Included(params string[] tops)
	{
		var assembly = Assembly.GetExecutingAssembly();
		var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
		foreach (var resource in assembly.GetManifestResourceNames())
		{
			var name = resource.Replace('\\', '/'); // As Windows wrote it.
			if (tops.FirstOrDefault(t => name.StartsWith(t, StringComparison.Ordinal)) is not { } top) continue;
			using var stream = assembly.GetManifestResourceStream(resource)!;
			using var memory = new MemoryStream();
			stream.CopyTo(memory);
			files[name[top.Length..]] = memory.ToArray();
		}
		return files;
	}

	/// <summary>The version of the panel, and a part that is different when anything in these files is.</summary>
	internal static string LabelOf(IReadOnlyDictionary<string, byte[]> files, byte[]? more = null)
	{
		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		foreach (var (name, contents) in files)
		{
			hash.AppendData(Encoding.UTF8.GetBytes(name));
			hash.AppendData(contents);
		}
		hash.AppendData(more ?? []);
		return $"{Version} {Convert.ToHexStringLower(hash.GetHashAndReset())[..12]}";
	}

	/// <summary>Where the gamemode's own files are on the server, or null when the server downloads the gamemode.</summary>
	private static string? Place(ServerConfig config)
	{
		if (config.Game == "facepunch.sandbox") return Sandbox;
		if (!config.IsLocal || !Path.IsPathFullyQualified(config.Game)) return null;
		var place = Path.GetRelativePath(config.Folder, Path.GetDirectoryName(config.Game)!).Replace('\\', '/');
		return Path.IsPathRooted(place) || place.StartsWith("..", StringComparison.Ordinal) || place == "." ? null : place;
	}

	/// <summary>Why the panel can't put the addon on this server, or null.</summary>
	public static Text? Problem(ServerConfig config)
	{
		if (config.Kind == "plugin") return $"The plugin can't reach the server's own files. Put the addon there at your host, or add it from the Workshop.";
		if (config.IsLocal && IsTheGameItself(config.Folder)) return $"This is your own s&box game, and the addon would change it too. Let Boxkeeper set up a new server instead.";
		return Place(config) is null ? (Text)$"The server downloads this gamemode, so there is no place for the addon in its files. Add it from the Workshop." : null;
	}

	/// <summary>Steam keeps a file about each game two folders up. This one is for the game that people play, not for a server.</summary>
	internal static bool IsTheGameItself(string folder) =>
		Path.GetFileName(folder) == "sbox" && Path.GetDirectoryName(Path.GetDirectoryName(folder)) is { } library && File.Exists(Path.Combine(library, "appmanifest_590830.acf"));

	public static async Task<State> LookAsync(IServerFiles files, ServerConfig config, CancellationToken cancel)
	{
		if (Place(config) is not { } place) return State.None;
		if (await files.ReadAsync($"{place}/{Folder}/{Marker}", cancel) is not { } marker) return State.None;
		return Encoding.UTF8.GetString(marker).Trim() == For(place).Label ? State.Current : State.Old;
	}

	private static Edition For(string place) => (place == Sandbox ? ForSandbox : ForOthers).Value;

	/// <summary>Puts the addon in place, and removes what an older one left. The server has to be off.</summary>
	public static async Task InstallAsync(IServerFiles files, ServerConfig config, CancellationToken cancel)
	{
		if (Problem(config) is { } problem) throw new ProblemException(problem);
		var place = Place(config)!;
		if (!(await files.ListAsync(place, cancel)).Any(f => !f.IsFolder && f.Name.EndsWith(".sbproj", StringComparison.OrdinalIgnoreCase)))
			throw new ProblemException($"The gamemode's own files aren't on this server. Boxkeeper looked in {place}.");

		var top = $"{place}/{Folder}";
		var edition = For(place);
		await files.DeleteAsync($"{top}/{Marker}", cancel);
		await RemoveOthersAsync(files, top, edition.Files, cancel);
		foreach (var (name, contents) in edition.Files) await files.WriteAsync($"{top}/{name}", contents, cancel);

		// Only where the panel would notice that it stopped the server from starting. Elsewhere the owner decides, by putting it there.
		var code = await files.ListAsync($"{place}/Code", cancel);
		if (code.Any(f => !f.IsFolder && f.Name == Compiled) || (code.Count > 0 && (config.IsLocal || config.Kind == "pterodactyl")))
			await files.WriteAsync($"{place}/Code/{Compiled}", edition.Hardware, cancel);
		await files.WriteAsync($"{top}/{Marker}", Encoding.UTF8.GetBytes(edition.Label + "\n"), cancel);
	}

	/// <summary>What the server's console says when the compiled part no longer fits the game.</summary>
	[GeneratedRegex(@"^(?:[\d:.]+\s+\w+\s+)?Error \| .* - BoxkeeperHardware\.cs:\d+,\d+\s*\z")]
	private static partial Regex CompileError { get; }

	public static bool IsCompileError(string line) => CompileError.IsMatch(line);

	/// <summary>Takes the compiled part out again. Returns false if it isn't there. A newer edition of the addon brings it back.</summary>
	public static async Task<bool> TakeOutCompiledAsync(IServerFiles files, ServerConfig config, CancellationToken cancel)
	{
		if (Place(config) is not { } place || !(await files.ListAsync($"{place}/Code", cancel)).Any(f => !f.IsFolder && f.Name == Compiled)) return false;
		await files.DeleteAsync($"{place}/Code/{Compiled}", cancel);
		return true;
	}

	/// <summary>Deletes everything in a folder on the server except for these files.</summary>
	/// <param name="keep">By their place in that folder.</param>
	internal static async Task RemoveOthersAsync(IServerFiles files, string top, IReadOnlyDictionary<string, byte[]> keep, CancellationToken cancel, string inside = "")
	{
		var folder = inside == "" ? top : $"{top}/{inside}";
		var all = await files.ListAsync(folder, cancel);
		var others = all.Where(f => !f.IsFolder && !keep.ContainsKey(inside == "" ? f.Name : $"{inside}/{f.Name}")).Select(f => f.Name).ToList();
		if (others.Count > 0) await files.DeleteAsync(folder, others, cancel);
		foreach (var deeper in all.Where(f => f.IsFolder)) await RemoveOthersAsync(files, top, keep, cancel, inside == "" ? deeper.Name : $"{inside}/{deeper.Name}");
	}
}
