using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Connections;

namespace Boxkeeper.Panel.Servers;

/// <summary>
/// The plugin for the live connection, which comes with the panel. A server compiles what is in its folder "mounts" when it starts, next to any
/// gamemode, also one that it downloads. If a game update breaks the plugin, the server says so and starts without it.
/// </summary>
public static partial class PluginInstaller
{
	private const string Mounts = "mounts";
	private const string Folder = Mounts + "/boxkeeper";
	private const string Settings = "link.json";

	/// <summary>Written last, so an installation that was cut short counts as an old one.</summary>
	private const string Marker = "version.txt";

	private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
	private static readonly Lazy<IReadOnlyDictionary<string, byte[]>> Files = new(() => AddonInstaller.Included("addon/plugin/mount/"));
	private static readonly Lazy<string> ThisLabel = new(() => AddonInstaller.LabelOf(Files.Value));

	/// <summary>This edition, with the version of the panel and what is in it.</summary>
	public static string Label => ThisLabel.Value;

	/// <summary>Why the panel can't put the plugin on this server, as far as its settings say, or null.</summary>
	public static Text? Problem(ServerConfig config)
	{
		if (config.Kind == "plugin") return $"This server already uses the plugin.";
		if (config.IsLocal && AddonInstaller.IsTheGameItself(config.Folder)) return $"This is your own s&box game, and the plugin would change it too. Let Boxkeeper set up a new server instead.";
		return null;
	}

	/// <summary>Why there is no place for the plugin on this server, or null.</summary>
	public static async Task<Text?> ProblemAsync(IServerFiles files, CancellationToken cancel) =>
		(await files.ListAsync("", cancel)).Any(f => f is { IsFolder: true, Name: Mounts }) ? null
			: (Text)$"This server has no folder named {Mounts}, where the plugin belongs. Update the server to its newest version first.";

	public static async Task<AddonInstaller.State> LookAsync(IServerFiles files, CancellationToken cancel)
	{
		if (await files.ReadAsync($"{Folder}/{Marker}", cancel) is { } marker) return Encoding.UTF8.GetString(marker).Trim() == Label ? AddonInstaller.State.Current : AddonInstaller.State.Old;
		return (await files.ListAsync(Folder, cancel)).Any(f => !f.IsFolder) ? AddonInstaller.State.Old : AddonInstaller.State.None;
	}

	/// <summary>Puts the plugin in place, and removes what an older one left. The server uses it from its next start.</summary>
	public static async Task InstallAsync(IServerFiles files, CancellationToken cancel)
	{
		if (await ProblemAsync(files, cancel) is { } problem) throw new ProblemException(problem);
		await files.DeleteAsync($"{Folder}/{Marker}", cancel);
		await AddonInstaller.RemoveOthersAsync(files, Folder, Files.Value, cancel);
		foreach (var (name, contents) in Files.Value) await files.WriteAsync($"{Folder}/{name}", contents, cancel);
		await files.WriteAsync($"{Folder}/{Marker}", Encoding.UTF8.GetBytes(Label + "\n"), cancel);
	}

	/// <summary>Tells the plugin where the panel is, and what to show there.</summary>
	/// <param name="folder">The addon's folder for the gamemode that the server runs.</param>
	public static async Task PointAsync(IServerFiles files, string folder, string address, string key, CancellationToken cancel)
	{
		var settings = SettingsFor(address, key);
		if (await files.ReadAsync($"{folder}/{Settings}", cancel) is not { } now || !now.AsSpan().SequenceEqual(settings)) await files.WriteAsync($"{folder}/{Settings}", settings, cancel);
	}

	private static byte[] SettingsFor(string address, string key) => JsonSerializer.SerializeToUtf8Bytes(new { address, key }, Readable);

	/// <summary>Takes the plugin and its key off the server. The empty folders stay, because not every connection can delete those.</summary>
	/// <param name="folders">The addon's folders that may have a key in them.</param>
	public static async Task RemoveAsync(IServerFiles files, IEnumerable<string> folders, CancellationToken cancel)
	{
		foreach (var folder in folders) await files.DeleteAsync($"{folder}/{Settings}", cancel);
		await AddonInstaller.RemoveOthersAsync(files, Folder, new Dictionary<string, byte[]>(), cancel);
	}

	/// <summary>Everything for a server that the panel can't reach, in the folders where it belongs on that server.</summary>
	public static byte[] Pack(string game, string address, string key)
	{
		using var memory = new MemoryStream();
		using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
		{
			void Add(string name, byte[] contents)
			{
				using var entry = zip.CreateEntry(name).Open();
				entry.Write(contents);
			}
			foreach (var (name, contents) in Files.Value) Add($"{Folder}/{name}", contents);
			Add($"{Folder}/{Marker}", Encoding.UTF8.GetBytes(Label + "\n"));
			Add($"{AddonFiles.FolderOf(game)}/{Settings}", SettingsFor(address, key));
		}
		return memory.ToArray();
	}

	/// <summary>What the server's console says when the plugin no longer fits the game.</summary>
	[GeneratedRegex(@"^(?:[\d:.]+\s+\w+\s+)?Failed to compile mount: Boxkeeper\s*\z")]
	private static partial Regex CompileError { get; }

	public static bool IsCompileError(string line) => CompileError.IsMatch(line);
}
