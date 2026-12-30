using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Protocol;

namespace Boxkeeper.Panel.Servers;

/// <summary>What a module's module.json says.</summary>
/// <param name="Rules">The version of the module rules that it was written for.</param>
/// <param name="About">What it is for, in a sentence.</param>
public sealed record ModuleFile(string? Id, string? Name, string? Version, string? Author, int Rules, string? About);

/// <summary>One line of the list of modules.</summary>
/// <param name="IsIncluded">Whether it comes with Boxkeeper.</param>
/// <param name="IsOn">Whether it is on the server.</param>
/// <param name="NewVersion">The version that comes with this panel, if the server has another one.</param>
/// <param name="State">How it is doing in the game, or null when the server hasn't started it yet.</param>
public sealed record ModuleLine(
	string Id, string Name, string? Version, string? Author, string? About, bool IsIncluded, bool IsOn, string? NewVersion, string? State, string? Problem);

/// <summary>
/// The optional parts of the addon. Each is a folder in boxkeeper/modules, in the server's data, with a module.json and a module.csx. If it is there, the
/// module is on. See docs/modules.md.
/// </summary>
public static partial class Modules
{
	/// <summary>The newest module rules that the addon knows. The same number is in modules.server.csx.</summary>
	public const int Rules = 1;

	/// <summary>The most that an uploaded file can have.</summary>
	public const int LargestUpload = 1024 * 1024;

	private const int LargestFile = 256 * 1024;
	private const int MostFiles = 20;
	private const string About = "module.json", Script = "module.csx";

	private sealed record Included(ModuleFile File, Dictionary<string, byte[]> Contents);

	private static readonly Lazy<SortedDictionary<string, Included>> All = new(Load);

	// The same as in modules.server.csx, where "limit" would meet the names of Boxkeeper's own settings.
	[GeneratedRegex(@"^(?!limit\z)[a-z][a-z0-9-]{0,29}\z")]
	private static partial Regex Id { get; }

	/// <summary>Things that people put into a zip file and that have no use on a server.</summary>
	[GeneratedRegex(@"^(readme|license|licence|changelog)(\.(md|txt))?\z", RegexOptions.IgnoreCase)]
	private static partial Regex Paper { get; }

	/// <summary>Where the modules for a gamemode are, such as facepunch.sandbox.</summary>
	public static string FolderOf(string game) => AddonFiles.FolderOf(game) + "/modules";

	public static bool IsIncluded(string id) => All.Value.ContainsKey(id);

	private static SortedDictionary<string, Included> Load()
	{
		const string Top = "addon/modules/";
		var assembly = Assembly.GetExecutingAssembly();
		var all = new SortedDictionary<string, Included>(StringComparer.Ordinal);
		foreach (var module in assembly.GetManifestResourceNames().Select(r => (Resource: r, Path: r.Replace('\\', '/').Split('/'))).Where(r => r.Path is ["addon", "modules", _, _]).GroupBy(r => r.Path[2]))
		{
			var contents = new Dictionary<string, byte[]>();
			foreach (var (resource, path) in module)
			{
				using var stream = assembly.GetManifestResourceStream(resource)!;
				using var memory = new MemoryStream();
				stream.CopyTo(memory);
				contents[path[3]] = memory.ToArray();
			}
			all[module.Key] = new Included(Read(contents[About]) ?? throw new InvalidOperationException($"{Top}{module.Key} is damaged."), contents);
		}
		return all;
	}

	private static ModuleFile? Read(byte[]? json)
	{
		if (json is null) return null;
		try { return JsonSerializer.Deserialize<ModuleFile>(json.AsSpan().StartsWith("\uFEFF"u8) ? json.AsSpan(3) : json, ProtocolJson.Options); }
		catch (JsonException) { return null; }
	}

	private static string? Short(string? text, int most) => text?.Trim() is { Length: > 0 } some ? some[..Math.Min(some.Length, most)] : null;

	/// <summary>The modules that come with Boxkeeper, and then the others that are on this server.</summary>
	public static async Task<List<ModuleLine>> ListAsync(GameServer server, CancellationToken cancel)
	{
		var top = await server.ModulesFolderAsync(cancel);
		var there = new Dictionary<string, ModuleFile?>();
		foreach (var folder in (await server.Files.ListAsync(top, cancel)).Where(f => f.IsFolder && Id.IsMatch(f.Name)))
			if ((await server.Files.ListAsync($"{top}/{folder.Name}", cancel)).Any(f => f.Name is About or Script))
				there[folder.Name] = Read(await server.Files.ReadAsync($"{top}/{folder.Name}/{About}", cancel));

		var states = server.Status == ServerStatus.Online ? server.About?.Modules ?? [] : [];
		ModuleLine Line(string id, Included? included)
		{
			var isOn = there.TryGetValue(id, out var file);
			var state = isOn ? states.FirstOrDefault(m => m.Id == id) : null;
			var about = isOn && file is not null ? file : included?.File;
			return new ModuleLine(id, Short(about?.Name, 40) ?? id, Short(about?.Version, 20), Short(about?.Author, 40), Short(about?.About, 300), included is not null, isOn,
				isOn && included is not null && included.File.Version != file?.Version ? included.File.Version : null, state?.State, state?.Problem);
		}
		return [.. All.Value.Select(m => Line(m.Key, m.Value)), .. there.Keys.Where(id => !IsIncluded(id)).Order(StringComparer.Ordinal).Select(id => Line(id, null))];
	}

	/// <summary>Puts a module that comes with Boxkeeper on a server, or its newest version. Returns its name.</summary>
	public static async Task<string> TurnOnAsync(GameServer server, string id, CancellationToken cancel)
	{
		var module = All.Value[id];
		await PutAsync(server, id, module.Contents, cancel);
		return module.File.Name!;
	}

	/// <summary>Brings the included modules that a server uses to the version that fits this panel.</summary>
	public static async Task UpdateAsync(GameServer server, CancellationToken cancel)
	{
		foreach (var module in (await ListAsync(server, cancel)).Where(m => m.NewVersion is not null)) await TurnOnAsync(server, module.Id, cancel);
	}

	private static async Task PutAsync(GameServer server, string id, Dictionary<string, byte[]> contents, CancellationToken cancel)
	{
		var folder = $"{await server.ModulesFolderAsync(cancel)}/{id}";
		foreach (var name in new[] { Script, About }) await server.Files.WriteAsync($"{folder}/{name}", contents[name], cancel);
	}

	/// <summary>Takes a module off a server. Its settings and data stay. Returns its name, or null when it isn't there.</summary>
	public static async Task<string?> RemoveAsync(GameServer server, string id, CancellationToken cancel)
	{
		if (!Id.IsMatch(id)) return null; // It becomes part of a path.
		var folder = $"{await server.ModulesFolderAsync(cancel)}/{id}";
		var files = (await server.Files.ListAsync(folder, cancel)).Where(f => !f.IsFolder).Select(f => f.Name).ToList();
		if (files.Count == 0) return null;
		var name = Short(Read(await server.Files.ReadAsync($"{folder}/{About}", cancel))?.Name, 40) ?? id;
		await server.Files.DeleteAsync(folder, files, cancel);
		return name;
	}

	/// <summary>Puts a module from a zip file on a server, and replaces an older one with the same ID. Returns its name.</summary>
	public static async Task<string> AddAsync(GameServer server, byte[] zip, CancellationToken cancel)
	{
		var contents = Unpack(zip);
		var file = Read(contents[About]) ?? throw new ProblemException($"The module.json in it can't be read.");
		if (file.Id is null || !Id.IsMatch(file.Id)) throw new ProblemException($"The \"id\" in its module.json can only have small letters, numbers and -, and has to start with a letter.");
		if (IsIncluded(file.Id)) throw new ProblemException($"\"{file.Id}\" is a module that comes with Boxkeeper. Give yours another \"id\" in its module.json.");
		if (file.Rules < 1) throw new ProblemException($"Its module.json has to say which \"rules\" it was written for, such as 1.");
		if (file.Rules > Rules) throw new ProblemException($"This module needs a newer version of Boxkeeper.");
		await PutAsync(server, file.Id, contents, cancel);
		return Short(file.Name, 40) ?? file.Id;
	}

	/// <summary>Reads the two files of a module, which can be in a folder. Refuses anything else, so that nobody thinks that it was installed.</summary>
	private static Dictionary<string, byte[]> Unpack(byte[] zip)
	{
		try
		{
			using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
			var files = archive.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.StartsWith("__MACOSX/", StringComparison.Ordinal) && e.Name != ".DS_Store").ToList();
			if (files.Count > MostFiles) throw new ProblemException($"There are too many files in it.");

			var script = files.FirstOrDefault(e => e.Name == Script) ?? throw new ProblemException($"There is no module.csx in it.");
			var folder = script.FullName[..^Script.Length];
			var contents = new Dictionary<string, byte[]>();
			foreach (var entry in files)
			{
				if (Paper.IsMatch(entry.Name)) continue;
				var name = entry.FullName.StartsWith(folder, StringComparison.Ordinal) ? entry.FullName[folder.Length..] : "";
				if (name is not (About or Script) || !contents.TryAdd(name, Read(entry)))
					throw new ProblemException($"A module has one module.json and one module.csx, next to each other. This file also has \"{Short(entry.FullName, 80)}\", which wouldn't be used.");
			}
			return contents.ContainsKey(About) ? contents : throw new ProblemException($"There is no module.json in it.");
		}
		catch (InvalidDataException e) { throw new ProblemException($"That isn't a zip file, or it is damaged.", e); }
	}

	/// <summary>Reads no more than is allowed, whatever the zip file says about the size.</summary>
	private static byte[] Read(ZipArchiveEntry entry)
	{
		using var stream = entry.Open();
		var buffer = new byte[LargestFile + 1];
		var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
		return length <= LargestFile ? buffer[..length] : throw new ProblemException($"{entry.Name} is too large.");
	}
}
