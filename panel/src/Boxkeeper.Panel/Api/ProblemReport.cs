using System.Runtime.InteropServices;
using System.Text;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using Boxkeeper.Panel.Updates;

namespace Boxkeeper.Panel.Api;

/// <summary>
/// What someone needs to know to find out why something doesn't work, for the owner to put into a public report. The panel never sends it anywhere. It is
/// always in English, and leaves out who and where the owner, the staff, the players and the servers are. <see cref="DebugLogs"/> has it too, with all the logs.
/// </summary>
public sealed class ProblemReport(ServerList servers, Owners owners, Database database, FileLog log, PluginAddress address, PanelCopies copies)
{
	private const int MostProblems = 20, LongestProblem = 1500;

	/// <summary>How many players of each server count as known. The logs only have the latest.</summary>
	private const int MostPlayers = 2000;

	public string Write() => Write(Hidden());

	public string Write(Hiding hiding)
	{
		var text = new StringBuilder(System());
		text.Append($"Database: {database.Product}{(database.IsFile && File.Exists(database.Place) ? $", {new FileInfo(database.Place).Length / 1_000_000.0:0.0} MB" : "")}\n");
		text.Append($"Servers: {servers.All.Count}\n");
		foreach (var server in servers.All) text.Append($"- {Describe(server.Game)}\n");
		return text.Append(Problems(log, hiding)).ToString();
	}

	/// <summary>The versions, and what the panel runs on.</summary>
	public static string System() => $"""
		Boxkeeper {Versions.Own}, started by {Launcher.InstalledVersion}
		System: {RuntimeInformation.OSDescription.Trim()}, {RuntimeInformation.OSArchitecture}, {Way()}

		""".ReplaceLineEndings("\n");

	private static string Way() =>
		Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true" ? "in Docker"
		: Environment.GetEnvironmentVariable("INVOCATION_ID") is not null || !Environment.UserInteractive ? "as a service" : "started by hand";

	/// <summary>The last things that the panel complained about.</summary>
	public static string Problems(FileLog log, Hiding hiding)
	{
		var problems = log.LastProblems(MostProblems);
		return problems.Count == 0 ? "\nNothing went wrong lately.\n"
			: "\nWhat went wrong lately:\n" + string.Concat(problems.Select(p => hiding.Text(p.Length > LongestProblem ? p[..LongestProblem] + "…" : p) + "\n"));
	}

	public static string Describe(GameServer game)
	{
		var config = game.Config;
		List<string> parts = [game.Id + ": " + (config.IsLocal ? "on this computer" : config.Kind), (game.Snapshot?.Game ?? config.Game) == "facepunch.sandbox" ? "Sandbox" : "another gamemode", game.Status.ToString().ToLowerInvariant()];
		if (game.Snapshot is { } snapshot) parts.Add($"addon {snapshot.Addon}");
		if (config.IsLocal && SteamCmd.InstalledBuild(config.Folder) is { } build) parts.Add($"game server {build}");
		if (game.About?.Modules is { Count: > 0 } modules) parts.Add($"{modules.Count} modules" + (modules.Count(m => m.State != "on") is > 0 and var broken ? $", {broken} of them not working" : ""));
		return string.Join(", ", parts);
	}

	/// <summary>Everything that the panel knows about who and where people are.</summary>
	public Hiding Hidden()
	{
		List<(string, string)> known = [.. Hiding.ThisComputer(log.Data, Path.GetDirectoryName(copies.Folder)!)];
		if (address.Host is { } own) known.Add((own, "[address]"));
		known.AddRange(Hiding.DatabaseServer(database.Address));
		foreach (var owner in owners.All) known.Add((owner.Name, "[name]"));

		List<string> people = [], secrets = [];
		foreach (var game in servers.All.Select(s => s.Game))
		{
			known.AddRange([.. Hiding.Server(game.Config), (game.DisplayName, $"[{game.Id}]")]);
			secrets.AddRange(game.Config.Secrets());
			people.AddRange(game.Snapshot?.Players?.Select(p => p.Name) ?? []);
			people.AddRange((game.Ranks?.Users ?? []).Concat(game.SharedStaff()?.Users ?? []).Select(u => u.Name));
			try { people.AddRange(database.FindPlayers(game.Id, null, MostPlayers).Select(p => p.Name)); }
			catch (DatabaseException) { } // Then only those that the logs name themselves.
		}
		return new Hiding(known, people.Where(p => p is not null), secrets);
	}
}
