using System.Diagnostics;
using System.Text.Json;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Protocol;

namespace Boxkeeper.Panel.Servers;

/// <summary>
/// The addon's own folder on a server. Each gamemode has a separate data folder, data/(maker)/(game), so the addon's files
/// move when the server changes gamemode. The one with the newest heartbeat is the one in use.
/// </summary>
/// <param name="known">Says where the folder is, as long as the connection knows that without looking.</param>
public sealed class AddonFiles(IServerFiles files, Func<string> game, TimeSpan lookAgain, Func<string?>? known = null)
{
	private const string Heartbeat = "snapshot.msg";

	private string? _folder;
	private long _lookedAt;

	public async Task<string> FolderAsync(CancellationToken cancel)
	{
		if (known?.Invoke() is { } place) return place;
		if (_folder is not null && Stopwatch.GetElapsedTime(_lookedAt) < lookAgain) return _folder;
		_lookedAt = Stopwatch.GetTimestamp();
		return _folder = await ChooseAsync(cancel);
	}

	private async Task<string> ChooseAsync(CancellationToken cancel)
	{
		var found = await FindAsync(files, "", cancel);
		if (found.Count == 1) return found[0].Folder;

		(string Folder, DateTimeOffset At)? newest = null;
		foreach (var (folder, written) in found)
		{
			var at = written ?? (Parse<Snapshot>(await files.ReadAsync($"{folder}/{Heartbeat}", cancel)) is { } snapshot ? DateTimeOffset.FromUnixTimeSeconds(snapshot.At) : null);
			if (at is { } known && (newest is null || known > newest.Value.At)) newest = (folder, known);
		}
		if (newest is not null) return newest.Value.Folder;

		// Nothing has run yet, so this is where the addon will look first.
		return FolderOf(ServerConfig.IsIdent(game()) ? game() : "facepunch.sandbox");
	}

	/// <summary>The addon's folder for a gamemode, such as facepunch.sandbox.</summary>
	public static string FolderOf(string game) => $"data/{game.Replace('.', '/')}/boxkeeper";

	/// <summary>The folders in which the addon has run, and when it last wrote there if the listing says so.</summary>
	/// <param name="start">The server's folder and a "/", or empty when paths already start there.</param>
	public static async Task<List<(string Folder, DateTimeOffset? Written)>> FindAsync(IServerFiles files, string start, CancellationToken cancel)
	{
		var found = new List<(string, DateTimeOffset?)>();
		foreach (var maker in (await files.ListAsync(start + "data", cancel)).Where(f => f.IsFolder))
			foreach (var made in (await files.ListAsync($"{start}data/{maker.Name}", cancel)).Where(f => f.IsFolder))
			{
				var folder = $"{start}data/{maker.Name}/{made.Name}/boxkeeper";
				if (!(await files.ListAsync($"{start}data/{maker.Name}/{made.Name}", cancel)).Any(f => f is { IsFolder: true, Name: "boxkeeper" })) continue;
				if ((await files.ListAsync(folder, cancel)).FirstOrDefault(f => f.Name == Heartbeat) is { } heartbeat) found.Add((folder, heartbeat.Modified));
			}
		return found;
	}

	/// <summary>When the addon last wrote its heartbeat, by the server's clock. Null when it never has, or the connection doesn't say.</summary>
	public async Task<DateTimeOffset?> WrittenAsync(CancellationToken cancel) =>
		(await files.ListAsync(await FolderAsync(cancel), cancel)).FirstOrDefault(f => f.Name == Heartbeat)?.Modified;

	/// <summary>The addon's heartbeat as it is in the file, with what it says. That is null when it can't be read.</summary>
	public async Task<(byte[]? File, Snapshot? Snapshot)> ReadHeartbeatAsync(CancellationToken cancel)
	{
		var file = await files.ReadAsync($"{await FolderAsync(cancel)}/{Heartbeat}", cancel);
		return (file, Parse<Snapshot>(file) is { } snapshot && (snapshot.Problem is not null || IsWhole(snapshot)) ? snapshot : null);
	}

	/// <summary>The epoch becomes part of a file's name, so it can't be just anything.</summary>
	private static bool IsWhole(Snapshot snapshot) =>
		snapshot is { Players: not null, Epoch: not null } && EventFile.Parse(EventFile.NameOf(snapshot.Epoch, 1)) is not null;

	public async Task<T?> ReadAsync<T>(string path, CancellationToken cancel) where T : class =>
		Parse<T>(await files.ReadAsync($"{await FolderAsync(cancel)}/{path}", cancel));

	private static T? Parse<T>(byte[]? file) where T : class
	{
		if (file is null || Frame.Decode(file) is not { } body) return null;
		try { return JsonSerializer.Deserialize<T>(body, ProtocolJson.Options); }
		catch (JsonException) { return null; }
	}

	/// <summary>The names of the addon's messages in a folder, in order.</summary>
	public async Task<IEnumerable<string>> ListAsync(string folder, CancellationToken cancel) =>
		(await files.ListAsync($"{await FolderAsync(cancel)}/{folder}", cancel)).Where(f => !f.IsFolder && f.Name.EndsWith(".msg", StringComparison.Ordinal)).Select(f => f.Name);

	public async Task WriteAsync<T>(string path, T message, CancellationToken cancel) =>
		await files.WriteAsync($"{await FolderAsync(cancel)}/{path}", Frame.Encode(JsonSerializer.Serialize(message, ProtocolJson.Options)), cancel);
}
