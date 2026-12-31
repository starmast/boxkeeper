using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Api;

/// <summary>
/// Everything that helps to find a bug or the reason for a crash, in one zip file that the owner can add to a report: the panel's logs, and for each server
/// its log files, its console and what the addon wrote down. The panel never sends it anywhere. <see cref="Hiding"/> goes over all of it.
/// </summary>
public sealed class DebugLogs(ProblemReport report, FileLog log, Database database, TimeProvider clock)
{
	/// <summary>How many of a server's log files to take. Each start begins a new one, so after a crash it is the one before the newest.</summary>
	private const int MostLogs = 6;

	private const int MostEvents = 300;

	/// <summary>Of longer files, only the end is taken.</summary>
	private const int LongestLog = 2_000_000;

	/// <summary>A log at a host that is longer than this isn't fetched, because all of it would have to be.</summary>
	private const long LongestAway = 30_000_000;

	/// <summary>How long one server may take. A host that doesn't answer must not keep the owner from the rest.</summary>
	private static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

	private const string ReadMe = """
		Logs from Boxkeeper, to add to a bug report. Nothing was sent anywhere.

		Names, Steam IDs, addresses, passwords and chat were taken out, as far as Boxkeeper knows them. Please look through the files before you post them,
		because other addons can write anything into a server's log.

		- report.txt: versions, and what went wrong in the panel lately
		- panel: the panel's own logs
		- s001 and so on: one folder for each server
		  - server.txt: how it is set up, and what happened there lately
		  - debug.txt: what the addon wrote down about itself
		  - console.txt: the last lines of its console, if the panel can follow that
		  - logs: the game server's own files, the last few starts

		""";

	/// <summary>The files, by the name they get.</summary>
	private sealed class Bundle(DateTimeOffset now)
	{
		private readonly List<(string Name, string Text)> _files = [];

		public void Add(string name, string text) => _files.Add((name, text));

		public byte[] ToZip()
		{
			using var memory = new MemoryStream();
			using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
			{
				foreach (var (name, text) in _files)
				{
					var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
					entry.LastWriteTime = now;
					using var stream = entry.Open();
					stream.Write(Encoding.UTF8.GetBytes(text));
				}
			}
			return memory.ToArray();
		}
	}

	/// <summary>What was found in a server's folder, as it is there.</summary>
	private sealed class Found
	{
		public string? Addon { get; set; }
		public List<(string Name, string Text)> Logs { get; } = [];
		public List<string> Files { get; } = [];
		public List<string> Missing { get; } = [];
	}

	public static string NameAt(DateTimeOffset now) => $"boxkeeper-debug-{now.ToString("yyyy-MM-dd_HH-mm", CultureInfo.InvariantCulture)}.zip";

	/// <param name="which">The servers that it is about.</param>
	public async Task<(string Name, byte[] Zip)> MakeAsync(IReadOnlyList<RunningServer> which, CancellationToken cancel)
	{
		var now = clock.GetLocalNow();
		var hiding = report.Hidden();
		var found = await Task.WhenAll(which.Select(async s => (s.Game, Found: await ReadAsync(s.Game.Files, s.Game.AddonFolderAsync, cancel))));
		var consoles = which.ToDictionary(s => s.Game.Id, s => s.Game.Console.Since(0));

		// All names first. One that only the log of one server shows can be in any of the files.
		foreach (var (game, server) in found)
		{
			Learn(hiding, server);
			hiding.Learn(string.Join('\n', consoles[game.Id].Select(l => l.Text)));
		}

		var bundle = new Bundle(now);
		bundle.Add("read-me.txt", ReadMe.ReplaceLineEndings());
		bundle.Add("report.txt", report.Write(hiding));
		AddPanel(bundle, log, hiding);
		foreach (var (game, server) in found)
		{
			bundle.Add($"{game.Id}/server.txt", Describe(game, server, hiding));
			var lines = consoles[game.Id];
			if (lines.Count > 0) bundle.Add($"{game.Id}/console.txt", string.Join('\n', hiding.Log(string.Join('\n', lines.Select(l => l.Text))).Split('\n').Zip(lines, (text, line) => $"{Time(line.At)}  {text}")) + "\n");
			AddFound(bundle, game.Id, server, hiding);
		}
		return (NameAt(now), bundle.ToZip());
	}

	private static void Learn(Hiding hiding, Found found)
	{
		foreach (var (_, text) in found.Logs) hiding.Learn(text);
	}

	private static void AddPanel(Bundle bundle, FileLog log, Hiding hiding)
	{
		foreach (var (name, text) in log.All()) bundle.Add($"panel/{name}", hiding.Text(text));
	}

	private static void AddFound(Bundle bundle, string id, Found found, Hiding hiding)
	{
		if (found.Addon is { } addon) bundle.Add($"{id}/debug.txt", hiding.Text(addon));
		foreach (var (name, text) in found.Logs) bundle.Add($"{id}/logs/{name}", hiding.Log(text));
	}

	/// <summary>Whatever can't be read is noted, because that may be the problem.</summary>
	/// <param name="addonFolder">Finds the addon's folder.</param>
	private static async Task<Found> ReadAsync(IServerFiles files, Func<CancellationToken, Task<string>> addonFolder, CancellationToken cancel)
	{
		var found = new Found();
		using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
		limit.CancelAfter(Longest);

		async Task TryAsync(string what, Func<Task> read)
		{
			try { await read(); }
			catch (Exception e) when (!cancel.IsCancellationRequested) { found.Missing.Add($"{what}: {(e is OperationCanceledException ? "it took too long" : e.Message)}"); }
		}

		await TryAsync("the addon's folder", async () =>
		{
			var folder = await addonFolder(limit.Token);
			foreach (var place in new[] { "", "/state", "/modules" })
				found.Files.AddRange((await files.ListAsync(folder + place, limit.Token)).Select(f => $"boxkeeper{place}/{f.Name}{(f.IsFolder ? "/" : $", {f.Size} bytes")}{(f.Modified is { } at ? $", {Time(at.ToUnixTimeSeconds())}" : "")}"));
			if (await files.ReadAsync(folder + "/debug.txt", limit.Token) is { } own) found.Addon = Encoding.UTF8.GetString(own);
		});
		await TryAsync("the server's logs", async () =>
		{
			var logs = (await files.ListAsync("logs", limit.Token)).Where(f => !f.IsFolder && f.Name.StartsWith("sbox", StringComparison.Ordinal) && f.Name.EndsWith(".log", StringComparison.Ordinal))
				.OrderByDescending(f => f.Name == "sbox-server.log").ThenByDescending(f => f.Modified).ThenByDescending(f => f.Name.Length).ThenByDescending(f => f.Name, StringComparer.Ordinal).Take(MostLogs).ToList();
			if (logs.Count == 0) found.Missing.Add("the server's logs: there are none in the folder \"logs\", or this connection can't reach them");
			foreach (var file in logs)
			{
				if (files is not LocalFiles && file.Size > LongestAway) found.Missing.Add($"logs/{file.Name}: it is too long, {file.Size} bytes");
				else if (await files.ReadEndAsync("logs/" + file.Name, LongestLog, limit.Token) is { } end) found.Logs.Add((file.Name, Whole(end)));
			}
		});
		await TryAsync("the server's folder", async () => found.Files.AddRange((await files.ListAsync("", limit.Token)).Where(f => !f.IsFolder && f.Name.EndsWith("dmp", StringComparison.OrdinalIgnoreCase))
			.Select(f => $"{f.Name}, {f.Size} bytes. It isn't in here, because passwords can be in it")));
		return found;
	}

	/// <summary>If the beginning was cut off, starts with the first whole line.</summary>
	private static string Whole(byte[] end)
	{
		if (end.Length < LongestLog) return Encoding.UTF8.GetString(end);
		var first = Array.IndexOf(end, (byte)'\n') + 1;
		return $"(Only the last {LongestLog / 1_000_000} MB.)\n" + Encoding.UTF8.GetString(end, first, end.Length - first);
	}

	private string Describe(GameServer game, Found found, Hiding hiding)
	{
		var (config, power) = (game.Config, game.Power);
		var text = new StringBuilder($"{ProblemReport.Describe(game)}\n\n");
		void Line(string name, object? value)
		{
			if (value is not null) text.Append($"{name}: {value}\n");
		}

		Line("Gamemode", game.Snapshot?.Game ?? config.Game);
		Line("Map", game.Snapshot?.Map ?? config.Map);
		Line("Players", game.Snapshot is { Players: { } online } snapshot ? $"{online.Count} of {snapshot.MaxPlayers}" : null);
		Line("More options", config.Extra == "" ? null : config.Extra);
		Line("Starts with the panel", config.IsLocal ? config.StartWithPanel : null);
		Line("Starts again after a crash", config.IsLocal ? config.RestartAfterCrash : null);
		Line("The addon was last heard", game.LastHeard is { } heard ? Time(heard) : "never");
		Line("The panel controls it", power?.IsRunning ?? false);
		Line("The panel follows its console", power?.HearsConsole ?? false);
		Line("Last started", power?.StartedAt is { } started ? Time(started.ToUnixTimeSeconds()) : null);
		Line("Last ended", power?.StoppedAt is { } stopped ? Time(stopped.ToUnixTimeSeconds()) : null);
		Line("Last crash", power?.LastFailure);
		Line("Connection", game.Trouble);
		Line("Addon", game.AddonProblem);

		void Part(string title, IEnumerable<string> lines)
		{
			var all = lines.ToList();
			if (all.Count > 0) text.Append($"\n{title}:\n{string.Concat(all.Select(l => $"- {l}\n"))}");
		}
		Part("Couldn't be read", found.Missing);
		Part("Modules", (game.About?.Modules ?? []).Select(m => $"{m.Id} {m.Version}, {m.State}{(m.Problem is null ? "" : $": {m.Problem}")}"));
		Part("Files", found.Files);
		try
		{
			// What staff did to whom isn't anyone's business. What the panel and the addon say about themselves is what this is for.
			List<(long At, string What, int Times)> events = [];
			foreach (var e in database.FindActivity(new ActivityFilter(game.Id, Count: MostEvents)))
			{
				var what = e.Type.StartsWith("panel.", StringComparison.Ordinal) || e.Type.StartsWith("addon.", StringComparison.Ordinal) ? $"{e.Type}  {e.Message}" : e.Type;
				if (events.Count > 0 && events[^1].What == what) events[^1] = (e.At, what, events[^1].Times + 1);
				else events.Add((e.At, what, 1));
			}
			Part("What happened lately, the newest first", events.Select(e => $"{Time(e.At)}  {e.What}{(e.Times > 1 ? $" (from then on {e.Times} times)" : "")}"));
		}
		catch (DatabaseException) { text.Append("\nWhat happened lately isn't here, because the panel can't reach its database.\n"); }
		return hiding.Text(text.ToString());
	}

	/// <summary>As in the panel's log, so that the two can be compared.</summary>
	private static string Time(long at) => DateTimeOffset.FromUnixTimeSeconds(at).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

	/// <summary>
	/// For when the panel doesn't start: writes the file into the data folder and returns where it is. It only looks at the panel's data, and changes nothing. If
	/// that is in a database server, only the panel's own logs are in the file.
	/// </summary>
	/// <param name="database">The database server that the panel would use, if there is one.</param>
	public static async Task<string> WriteWithoutPanelAsync(string data, string backups, DatabaseAddress? database, FileLog log)
	{
		var (configs, owners, players, problem) = Look(Path.Combine(data, "boxkeeper.db"));
		var hiding = new Hiding([.. Hiding.ThisComputer(data, backups), .. database is null ? [] : Hiding.DatabaseServer(database), .. owners.Select(o => (o.Name, "[name]")), .. configs.SelectMany(Hiding.Server)], players, []);
		List<(string Id, Found Found)> found = [];
		foreach (var config in configs.Where(c => c.IsLocal))
		{
			var files = new LocalFiles(config.Folder);
			found.Add((config.Id, await ReadAsync(files, new AddonFiles(files, () => config.Game, TimeSpan.Zero).FolderAsync, CancellationToken.None)));
		}
		foreach (var (_, server) in found) Learn(hiding, server);

		var now = DateTimeOffset.Now;
		var bundle = new Bundle(now);
		bundle.Add("read-me.txt", ReadMe.ReplaceLineEndings());
		bundle.Add("report.txt", ProblemReport.System() + "Made without the panel, with --DebugLogs.\n"
			+ string.Concat(configs.Select(c => $"- {c.Id}: {(c.IsLocal ? "on this computer" : c.Kind)}\n"))
			+ (problem is null ? "" : $"The panel's data couldn't be read, so names may still be in here: {hiding.Text(problem)}\n") + ProblemReport.Problems(log, hiding));
		AddPanel(bundle, log, hiding);
		foreach (var (id, server) in found)
		{
			if (server.Missing.Count + server.Files.Count > 0) bundle.Add($"{id}/server.txt", hiding.Text(string.Join('\n', server.Missing.Select(m => "Couldn't be read: " + m).Concat(server.Files)) + "\n"));
			AddFound(bundle, id, server, hiding);
		}
		var path = Path.Combine(data, NameAt(now));
		await File.WriteAllBytesAsync(path, bundle.ToZip());
		return path;
	}

	/// <summary>Reads what it needs without the rest of the panel, because that may be what is broken.</summary>
	private static (List<ServerConfig> Servers, List<PanelOwner> Owners, List<string> Players, string? Problem) Look(string file)
	{
		if (!File.Exists(file)) return ([], [], [], "there is no boxkeeper.db in the data folder");
		try
		{
			using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
			db.Open();
			List<string> Rows(string sql)
			{
				using var command = db.CreateCommand();
				command.CommandText = sql;
				using var reader = command.ExecuteReader();
				List<string> rows = [];
				while (reader.Read()) rows.Add(reader.GetString(0));
				return rows;
			}
			return ([.. Rows("SELECT json FROM servers ORDER BY position").Select(j => JsonSerializer.Deserialize<ServerConfig>(j, ProtocolJson.Options)!)],
				[.. Rows("SELECT value FROM settings WHERE key = 'owners'").SelectMany(j => JsonSerializer.Deserialize<List<PanelOwner>>(j, ProtocolJson.Options)!)],
				Rows("SELECT name FROM players ORDER BY lastSeen DESC LIMIT 10000"), null);
		}
		catch (Exception e) when (e is SqliteException or JsonException or InvalidOperationException) { return ([], [], [], e.Message); }
	}
}
