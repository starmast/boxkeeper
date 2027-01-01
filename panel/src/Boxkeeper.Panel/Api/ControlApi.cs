using System.Text;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Api;

/// <summary>Running a server: power, console, start settings, Workshop, backups, schedule and Discord.</summary>
public static class ControlApi
{
	public sealed record ConsoleRequest(string? Command);
	public sealed record WorkshopRequest(string? Item);
	public sealed record WebhookRequest(string? Name, string? Url, List<string>? Groups);

	/// <param name="Password">Null leaves it as it is, and empty removes it. The token works the same way.</param>
	public sealed record ConfigRequest(
		string? Name, string? Game, string? Map, int? MaxPlayers, string? Password, int? Port, int? QueryPort, string? Token, string? Extra,
		bool? StartWithPanel, bool? RestartAfterCrash, int? KeepBackups, bool? AutoUpdate);

	/// <summary>How much of a log a page shows, in bytes. It is from the end, and more would make the page slow.</summary>
	private const int LongestShown = 5_000_000;

	/// <summary>How much of a log can be saved as a file.</summary>
	private const int LongestSaved = 30_000_000;

	public static void Map(IEndpointRouteBuilder app)
	{
		var server = app.MapGroup("/api/servers/{server}");
		server.MapPost("/start", async (Here h) => { await h.Control.StartAsync(h.User.Actor); return Results.NoContent(); }).Needs("panel.server");
		server.MapPost("/stop", async (Here h) => { await h.Control.StopAsync(h.User.Actor); return Results.NoContent(); }).Needs("panel.server");
		server.MapPost("/restart", (Here h) => Begun(h.Control.Restart(h.User.Actor))).Needs("panel.server");
		server.MapGet("/update", Versions).Needs("panel.server");
		server.MapPost("/update", (Here h) => Begun(h.Control.Update(h.User.Actor))).Needs("panel.server");

		server.MapGet("/addon", async (Here h, CancellationToken cancel) => Results.Ok(new
		{
			state = (await AddonInstaller.LookAsync(h.Game.Files, h.Game.Config, cancel)).ToString().ToLowerInvariant(),
			version = AddonInstaller.Version, running = h.Game.Status == ServerStatus.Online ? h.Game.Snapshot?.Addon : null, problem = AddonInstaller.Problem(h.Game.Config),
		})).Needs("panel.server");
		server.MapPost("/addon", (Here h) => Begun(h.Control.InstallAddon(h.User.Actor))).Needs("panel.server");

		server.MapGet("/live-connection", Live).Needs("panel.server");
		server.MapPost("/live-connection", (Here h) => Begun(h.Control.AddPlugin(h.User.Actor))).Needs("panel.server");
		server.MapDelete("/live-connection", (Here h) => Begun(h.Control.RemovePlugin(h.User.Actor))).Needs("panel.server");

		server.MapGet("/console", (Here h, long? after) => h.Game.Console.Since(after ?? 0)).Needs("panel.console");
		server.MapPost("/console", Type).Needs("panel.console");

		// What someone with the console sees anyway, only from earlier.
		server.MapGet("/logs", async (Here h, CancellationToken cancel) =>
			(await ServerLogs.ListAsync(h.Game.Files, cancel)).Select(f => new { f.Name, f.Size, at = f.Modified?.ToUnixTimeSeconds() })).Needs("panel.console");
		server.MapGet("/logs/{name}", (string name, Here h, CancellationToken cancel) => Log(name, h, LongestShown, log => Results.Ok(log), cancel)).Needs("panel.console");
		server.MapGet("/logs/{name}/file", (string name, Here h, CancellationToken cancel) => Log(name, h, LongestSaved, log =>
		{
			var start = log.IsCut ? $"(Only the last {LongestSaved / 1_000_000} MB.)\n" : ""; // not a text
			return Results.File(Encoding.UTF8.GetBytes(start + log.Text), "text/plain; charset=utf-8", name);
		}, cancel)).Needs("panel.console");

		server.MapGet("/config", Config).Needs("panel.settings");
		server.MapPost("/config", Change).Needs("panel.settings");

		server.MapGet("/workshop", async (Here h, Workshop workshop, CancellationToken cancel) =>
			await workshop.DescribeAsync(await Workshop.ListAsync(h.Game.Files, cancel), cancel)).Needs("panel.settings");
		server.MapPost("/workshop", AddItem).Needs("panel.settings");
		server.MapDelete("/workshop/{item}", RemoveItem).Needs("panel.settings");

		server.MapGet("/backups", (Here h, Backups backups) => backups.List(h.Game.Id)).Needs("panel.backups");
		server.MapPost("/backups", (Here h) => Begun(h.Control.BackUp(h.User.Actor))).Needs("panel.backups");
		server.MapGet("/backups/{name}", (string name, Here h, Backups backups) =>
			backups.Find(h.Game.Id, name) is { } file ? Results.File(file, "application/zip", name) : Results.NotFound(new Problem($"That backup doesn't exist any more."))).Needs("panel.backups");
		server.MapPost("/backups/{name}/restore", (string name, Here h, Backups backups) =>
			backups.Find(h.Game.Id, name) is null ? Results.NotFound(new Problem($"That backup doesn't exist any more.")) : Begun(h.Control.Restore(h.User.Actor, name))).Needs("panel.backups");
		server.MapDelete("/backups/{name}", (string name, Here h, Backups backups) =>
		{
			if (backups.Find(h.Game.Id, name) is null) return Results.NoContent();
			backups.Delete(h.Game.Id, name);
			h.Game.Log("panel.backup", h.User.Actor, $"{h.User.Name} deleted the backup {name}.");
			h.Game.Announce("backups");
			return Results.NoContent();
		}).Needs("panel.backups");

		server.MapGet("/schedule", (Here h, TimeProvider clock) => new
		{
			zone = clock.LocalTimeZone.DisplayName,
			jobs = h.Game.Config.Schedule.Select(j => new { job = j, next = h.Control.NextTime(j)?.ToUnixTimeSeconds() }),
		}).Needs("panel.settings");
		server.MapPost("/schedule", SaveJob).Needs("panel.settings");
		server.MapDelete("/schedule/{id}", async (string id, Here h, ServerList servers) =>
		{
			await servers.ChangeAsync(h.Server, c => c with { Schedule = [.. c.Schedule.Where(j => j.Id != id)] });
			h.Game.Log("panel.schedule", h.User.Actor, $"{h.User.Name} removed something from the schedule.");
			return Results.NoContent();
		}).Needs("panel.settings");

		server.MapGet("/webhooks", (Here h) => h.Game.Config.Webhooks.Select(w => new { w.Id, w.Name, w.Groups })).Needs("panel.settings");
		server.MapPost("/webhooks", AddWebhook).Needs("panel.settings");
		server.MapPost("/webhooks/{id}", ChangeWebhook).Needs("panel.settings");
		server.MapPost("/webhooks/{id}/test", async (string id, Here h, Discord discord, CancellationToken cancel) =>
		{
			if (h.Game.Config.Webhooks.FirstOrDefault(w => w.Id == id) is not { } webhook) return Results.NotFound(new Problem($"That webhook was removed."));
			await discord.TestAsync(h.Game, webhook.Url, cancel);
			return Results.NoContent();
		}).Needs("panel.settings");
		server.MapDelete("/webhooks/{id}", async (string id, Here h, ServerList servers) =>
		{
			await servers.ChangeAsync(h.Server, c => c with { Webhooks = [.. c.Webhooks.Where(w => w.Id != id)] });
			h.Game.Log("panel.webhooks", h.User.Actor, $"{h.User.Name} removed a Discord webhook.");
			return Results.NoContent();
		}).Needs("panel.settings");
	}

	/// <summary>How the live connection is doing. One that the panel didn't add doesn't count as added.</summary>
	private static async Task<IResult> Live(Here h, PluginLinks links, PluginAddress plugins, CancellationToken cancel)
	{
		var (config, link) = (h.Game.Config, links.Find(h.Game.Id));
		var isAdded = config.LinkKey != "" && await PluginInstaller.LookAsync(h.Game.Files, cancel) != AddonInstaller.State.None;

		// For a server on this computer, trying is the only way to find out whether the panel can be reached. So that isn't a reason not to try.
		var problem = PluginInstaller.Problem(config) ?? (config.IsLocal && !isAdded ? null : plugins.ProblemFor(config)) ?? (isAdded ? null : await PluginInstaller.ProblemAsync(h.Game.Files, cancel));
		return Results.Ok(new { isAdded, isConnected = link is not null, isOld = link is { Version: < PluginLinks.Live }, isUnfit = link is null && h.Control.IsPluginUnfit, problem });
	}

	private static IResult Begun(Text? problem) => problem is null ? Results.Accepted() : Results.Conflict(new Problem(problem));

	private static IResult Bad(Text problem) => Results.BadRequest(new Problem(problem));

	private static async Task<object> Versions(Here here, SteamCmd steam, CancellationToken cancel)
	{
		var installed = here.Game.Config.IsLocal ? SteamCmd.InstalledBuild(here.Game.Config.Folder) : null;
		if (installed is null) return new { managed = false, installed = (string?)null, latest = (string?)null };
		var latest = await steam.LatestBuildAsync(cancel);
		here.Control.HearNewest(latest);
		return new { managed = true, installed, latest };
	}

	private static async Task<IResult> Type(ConsoleRequest request, Here here, CancellationToken cancel)
	{
		var command = request.Command?.Trim() ?? "";
		if (command == "" || command.Length > 500 || command.Any(char.IsControl)) return Bad($"Write one command on one line.");
		if (here.Game.Power is not { } power) return Results.Conflict(new Problem($"This server has no console here."));

		await power.SendAsync(command, cancel);
		here.Game.Console.Add("> " + command);
		here.Game.Log("panel.console", here.User.Actor, $"{here.User.Name} used the console: {here.Game.Console.Hide(command)}");
		return Results.NoContent();
	}

	/// <param name="name">Has to be one from the list, so that nothing else on the server can be read this way.</param>
	private static async Task<IResult> Log(string name, Here here, int most, Func<LogText, IResult> answer, CancellationToken cancel)
	{
		var files = here.Game.Files;
		if ((await ServerLogs.ListAsync(files, cancel)).Find(f => f.Name == name) is { } file)
		{
			if (ServerLogs.IsTooLong(files, file)) return Results.Conflict(new Problem($"This log is too long to get it from your host here. Download it there instead."));
			if (await ServerLogs.ReadAsync(files, name, most, cancel) is { } log) return answer(log with { Text = here.Game.Console.HideIn(log.Text) });
		}
		return Results.NotFound(new Problem($"That log doesn't exist any more. The game only keeps the newest ones."));
	}

	private static object Config(Here here)
	{
		var c = here.Game.Config;
		var owner = here.User.IsPanelOwner;
		return new
		{
			c.Kind, c.Name, c.Game, c.Map, c.MaxPlayers, c.Port, c.QueryPort, c.StartWithPanel, c.RestartAfterCrash, c.KeepBackups, c.AutoUpdate,
			hasPassword = c.Password != "" || c.PasswordLost, hasToken = c.Token != "",
			host = owner && c.Host is { } h ? new { h.Address, h.Port, h.User, h.Folder, h.Fingerprint, h.AllowPlain } : null,
			folder = owner && c.IsLocal ? c.Folder : null, extra = owner ? c.Extra : null, canChangeAll = owner,
		};
	}

	private static async Task<IResult> Change(ConfigRequest request, Here here, ServerList servers)
	{
		// These decide which program runs on this computer and how, so a rank on a game server isn't enough.
		var owner = here.User.IsPanelOwner;
		var before = here.Game.Config;
		if (!owner && ((request.Extra ?? before.Extra) != before.Extra || request.StartWithPanel is { } start && start != before.StartWithPanel))
			return Results.Json(new Problem($"Only the panel's owner can change that."), statusCode: StatusCodes.Status403Forbidden);
		if (!owner && request.Game is { } game && game.Trim() != before.Game && !ServerConfig.IsIdent(game.Trim())) return Bad($"The gamemode looks like facepunch.sandbox: its maker, a dot and its name.");

		ServerConfig Apply(ServerConfig c) => c with
		{
			Name = request.Name?.Trim() ?? c.Name, Game = request.Game?.Trim() ?? c.Game, Map = request.Map?.Trim() ?? c.Map, MaxPlayers = request.MaxPlayers ?? c.MaxPlayers,
			Password = request.Password ?? c.Password, PasswordLost = request.Password is null && c.PasswordLost, Port = request.Port ?? c.Port, QueryPort = request.QueryPort ?? c.QueryPort, Token = request.Token?.Trim() ?? c.Token,
			Extra = request.Extra?.Trim() ?? c.Extra, StartWithPanel = request.StartWithPanel ?? c.StartWithPanel,
			RestartAfterCrash = request.RestartAfterCrash ?? c.RestartAfterCrash, KeepBackups = request.KeepBackups ?? c.KeepBackups,
			AutoUpdate = request.AutoUpdate ?? c.AutoUpdate,
		};
		if (Apply(before).Problem() is { } problem) return Bad(problem);

		await servers.ChangeAsync(here.Server, Apply);
		here.Game.Log("panel.settings", here.User.Actor, $"{here.User.Name} changed the server's start settings.");
		return Results.NoContent();
	}

	private static async Task<IResult> AddItem(WorkshopRequest request, Here here, Workshop workshop, CancellationToken cancel)
	{
		if (Workshop.ReadId(request.Item) is not { } id) return Bad($"Paste the item's address from the Steam Workshop, or its number.");
		var ids = await Workshop.ListAsync(here.Game.Files, cancel);
		if (ids.Contains(id)) return Results.Conflict(new Problem($"That is already on the list."));

		var item = (await workshop.DescribeAsync([id], cancel))[0];
		if (item.Missing) return Bad($"Steam doesn't have a public Workshop item with that number.");
		await Workshop.SaveAsync(here.Game.Files, [.. ids, id], cancel);
		here.Game.Log("panel.workshop", here.User.Actor, $"{here.User.Name} added {item.Title ?? id} from the Workshop.");
		return Results.Ok(item);
	}

	private static async Task<IResult> RemoveItem(string item, Here here, Workshop workshop, CancellationToken cancel)
	{
		var ids = await Workshop.ListAsync(here.Game.Files, cancel);
		if (!ids.Remove(item)) return Results.NoContent();
		await Workshop.SaveAsync(here.Game.Files, ids, cancel);
		here.Game.Log("panel.workshop", here.User.Actor, $"{here.User.Name} removed {(await workshop.DescribeAsync([item], cancel))[0].Title ?? item} from the Workshop list.");
		return Results.NoContent();
	}

	private static async Task<IResult> SaveJob(ScheduledJob job, Here here, ServerList servers)
	{
		if (job.Problem() is { } problem) return Bad(problem);
		if (job.Kind is not ("backup" or "message") && here.Game.Power is null) return Bad($"The panel can't do that on this server. Your host's own panel may have a schedule for it.");
		if (job.Kind == "command" && !here.User.Can(here.Game, "panel.console")) return Results.Json(new Problem($"Your rank can't use the console."), statusCode: StatusCodes.Status403Forbidden);

		var isNew = here.Game.Config.Schedule.All(j => j.Id != job.Id);
		if (isNew && here.Game.Config.Schedule.Count >= 50) return Bad($"There can be at most 50 things on the schedule.");
		if (isNew) job = job with { Id = Guid.NewGuid().ToString("N")[..8] };
		await servers.ChangeAsync(here.Server, c => c with { Schedule = isNew ? [.. c.Schedule, job] : [.. c.Schedule.Select(j => j.Id == job.Id ? job : j)] });
		here.Game.Log("panel.schedule", here.User.Actor, $"{here.User.Name} changed the schedule.");
		return Results.NoContent();
	}

	private static Text? GroupProblem(List<string>? groups) =>
		groups is not { Count: > 0 } || groups.Any(g => !EventGroups.All.ContainsKey(g)) ? (Text)$"Choose what to send." : null;

	private static async Task<IResult> AddWebhook(WebhookRequest request, Here here, ServerList servers)
	{
		var url = request.Url?.Trim() ?? "";
		if (!Discord.IsWebhook(url)) return Bad($"That isn't a Discord webhook address. It starts with https://discord.com/api/webhooks/.");
		if (GroupProblem(request.Groups) is { } problem) return Bad(problem);
		if (here.Game.Config.Webhooks.Count >= 20) return Bad($"There can be at most 20 webhooks.");

		var webhook = new Webhook { Id = Guid.NewGuid().ToString("N")[..8], Name = NameOf(request), Url = url, Groups = [.. request.Groups!.Distinct()] };
		await servers.ChangeAsync(here.Server, c => c with { Webhooks = [.. c.Webhooks, webhook] });
		here.Game.Log("panel.webhooks", here.User.Actor, $"{here.User.Name} added a Discord webhook.");
		return Results.Ok(new { webhook.Id });
	}

	private static string NameOf(WebhookRequest request) => request.Name?.Trim() is { Length: > 0 } name ? name[..Math.Min(name.Length, 60)] : "Discord";

	private static async Task<IResult> ChangeWebhook(string id, WebhookRequest request, Here here, ServerList servers)
	{
		if (GroupProblem(request.Groups) is { } problem) return Bad(problem);
		await servers.ChangeAsync(here.Server, c => c with
		{
			Webhooks = [.. c.Webhooks.Select(w => w.Id == id ? w with { Name = NameOf(request), Groups = [.. request.Groups!.Distinct()] } : w)],
		});
		here.Game.Log("panel.webhooks", here.User.Actor, $"{here.User.Name} changed a Discord webhook.");
		return Results.NoContent();
	}
}
