using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Api;

/// <summary>One server's players, lists and history, and the commands people can give its addon.</summary>
public static class ServerApi
{
	/// <summary>Commands that need the person's own character in the game, or only make sense there.</summary>
	private static readonly HashSet<string> InGameOnly = ["help", "menu", "goto", "bring", "spectate", "spectate.stop", "vanish", "history", "alts", "report", "props.top", "props.owner"];

	public static void Map(IEndpointRouteBuilder app)
	{
		var server = app.MapGroup("/api/servers/{server}");
		server.MapGet("", Describe).Needs("panel.access");
		server.MapGet("/bans", (Here h) => Newest(h.Game.Bans)).Needs("panel.access");
		server.MapGet("/gags", (Here h) => Newest(h.Game.Gags)).Needs("panel.access");
		server.MapGet("/mutes", (Here h) => Newest(h.Game.Mutes)).Needs("panel.access");
		server.MapGet("/jails", (Here h) => Newest(h.Game.Jails)).Needs("panel.access");
		server.MapGet("/ranks", (Here h) => new { ranks = h.Game.AllRanks.OrderByDescending(r => r.Immunity), users = h.Game.Ranks?.Users ?? [], shared = h.Game.SharedStaff() }).Needs("panel.access");
		server.MapGet("/reports", (Here h) => Reports(h).OrderByDescending(r => r.Number)).Needs("boxkeeper.reports");
		server.MapGet("/settings", (Here h) => new
		{
			settings = h.Game.About?.Settings ?? [], allowed = h.Game.Settings?.Allowed ?? [], modules = (h.Game.About?.Modules ?? []).Select(m => new { m.Id, m.Name }),
		}).Needs("panel.access");
		server.MapGet("/permissions", (Here h) => PanelRights.Concat(h.Game.About?.Permissions ?? [])).Needs("boxkeeper.ranks.edit");
		server.MapGet("/activity", Activity).Needs("panel.access");
		server.MapGet("/players", (Here h, Database database, string? search) => database.FindPlayers(h.Game.Id, search, 100)).Needs("panel.access");
		server.MapGet("/players/{steamId}", Player).Needs("panel.access");
		server.MapGet("/players/{steamId}/visits", Visits).Needs("panel.access");
		server.MapGet("/players/{steamId}/elsewhere", Elsewhere).Needs("panel.access");
		server.MapPost("/commands/{type}", Send).Needs("panel.access");
		server.MapGet("/waiting", Waiting).Needs("panel.access");
		server.MapDelete("/waiting/{id}", Cancel).Needs("panel.access");
	}

	private static IEnumerable<Punishment> Newest(PunishmentFile? list) => (list?.Entries ?? []).OrderByDescending(p => p.At);

	/// <summary>The reports this person may handle. As in the game, staff don't get the ones about themselves, unless they are an owner there.</summary>
	private static IEnumerable<Report> Reports(Here here) => (here.Game.Reports?.Entries ?? []).Where(r => r.SteamId != NoReportsAbout(here.Game, here.User));

	private static string? NoReportsAbout(GameServer server, CurrentUser user) => user.SteamId is { } id && server.RankOf(id)?.Id != "owner" ? id : null;

	/// <summary>How many reports wait for this person, or null when they don't handle reports there.</summary>
	private static int? OpenReports(GameServer server, CurrentUser user) =>
		user.Can(server, "boxkeeper.reports") && server.Reports is { } reports ? reports.Entries.Count(r => r.State != "closed" && r.SteamId != NoReportsAbout(server, user)) : null;

	/// <summary>What is wrong with a server, in words, or null.</summary>
	private static Text? ProblemOf(RunningServer server) =>
		server.Game.Trouble ?? server.Control.Problem ?? (server.Game.Status == ServerStatus.Offline ? server.Game.Power?.LastFailure : null);

	/// <summary>A server on the page with all of them.</summary>
	public static object InShort(RunningServer server, CurrentUser user)
	{
		var game = server.Game;
		var snapshot = game.Status == ServerStatus.Online ? game.Snapshot : null;
		return new
		{
			id = game.Id, name = game.DisplayName, status = game.Status.ToString().ToLowerInvariant(), players = snapshot?.Players.Count ?? 0, maxPlayers = snapshot?.MaxPlayers, map = snapshot?.Map,
			openReports = OpenReports(game, user), problem = game.AddonProblem ?? ProblemOf(server), busy = server.Control.Busy, newVersion = server.Control.NewVersion, lastHeard = game.LastHeard, canPower = game.Power is not null,
		};
	}

	private static bool IsSteamId(string? text) =>
		text is { Length: 17 } && text.StartsWith("7656119", StringComparison.Ordinal) && text.All(char.IsAsciiDigit);

	/// <summary>The commands this person can use from here, whichever gamemode they come from.</summary>
	private static IEnumerable<AboutCommand> Usable(Here here) =>
		(here.Game.About?.Commands ?? []).Where(c => c.Permission is { } needed && !InGameOnly.Contains(c.Type) && here.User.Can(here.Game, needed));

	private static async Task<IResult> Send(string type, CommandArgs? args, Here here, CancellationToken cancel)
	{
		args = (args ?? new CommandArgs()) with { Quiet = null }; // Only for the panel itself.

		// Before the addon has run once, nobody knows what it can do. Only the recovery sign-in may go ahead then.
		var command = here.Game.About?.Commands.FirstOrDefault(c => c.Type == type);
		if (command is null && (here.Game.About is not null || !here.User.IsRecovery)) return Results.NotFound(new Problem($"This server doesn't have that command."));
		if (command is not null && (command.Permission is null || InGameOnly.Contains(type))) return Results.Conflict(new Problem($"That only works in the game."));
		if (command is not null && !here.User.Can(here.Game, command.Permission!)) return Results.Json(new Problem($"Your rank doesn't allow that."), statusCode: StatusCodes.Status403Forbidden);

		var takes = command?.Takes ?? "";
		if ((args.SteamId is not null || takes.StartsWith("player", StringComparison.Ordinal)) && !IsSteamId(args.SteamId))
			return Results.BadRequest(new Problem($"That isn't a valid Steam ID. It has 17 digits and starts with 7656119."));
		if (type is "ban" or "gag" or "mute" or "jail" or "ban.edit" && args.Minutes is null) return Results.BadRequest(new Problem($"Choose how long it lasts."));

		var outcome = await here.Game.SendAsync(here.User.Actor, type, args, cancel);
		return Results.Json(outcome, statusCode: outcome.Status switch
		{
			"done" => StatusCodes.Status200OK,
			"queued" => StatusCodes.Status202Accepted,
			_ => StatusCodes.Status409Conflict,
		});
	}

	private static bool IsOwn(Here here, Command command) => (command.Actor.Kind, command.Actor.SteamId) == (here.User.Actor.Kind, here.User.Actor.SteamId);

	/// <summary>What waits until the server can be reached. People see their own, and the kinds of things they may do themselves.</summary>
	private static object Waiting(Here here)
	{
		var types = Usable(here).Select(c => c.Type).ToHashSet();
		return here.Game.Held.Where(h => here.User.IsPanelOwner || IsOwn(here, h.Command) || types.Contains(h.Command.Type)).Select(h => new
		{
			id = h.Command.Id, at = h.At, what = here.Game.Describe(h.Command), by = h.Command.Actor, reason = h.Command.Args.Reason ?? h.Command.Args.Text,
			canCancel = here.User.IsPanelOwner || IsOwn(here, h.Command),
		});
	}

	private static async Task<IResult> Cancel(string id, Here here, CancellationToken cancel)
	{
		if (here.Game.Held.FirstOrDefault(h => h.Command.Id == id)?.Command is { } command)
		{
			if (!here.User.IsPanelOwner && !IsOwn(here, command))
				return Results.Json(new Problem($"Only the person who asked for this or the panel's owner can cancel it."), statusCode: StatusCodes.Status403Forbidden);
			if (await here.Game.LetGoAsync(id, cancel))
			{
				here.Game.Log("panel.cancel", here.User.Actor, $"{here.User.Actor.Name} cancelled something that was waiting: {here.Game.Describe(command)}.");
				return Results.NoContent();
			}
		}
		return Results.Conflict(new Problem($"It isn't waiting any more. It was sent or cancelled."));
	}

	private static object Describe(Here here, SteamAccounts accounts, SharingStore sharing)
	{
		var (server, user) = (here.Game, here.User);
		var status = server.Status;
		var snapshot = server.Snapshot;
		var online = status == ServerStatus.Online;
		var power = server.Power;
		return new
		{
			id = server.Id,
			name = server.DisplayName,
			status = status.ToString().ToLowerInvariant(),
			map = online ? snapshot?.Map : null,
			maxPlayers = online ? snapshot?.MaxPlayers : null,
			game = online ? snapshot?.Game : server.Config.Game,
			addon = snapshot?.Addon,
			players = online ? (MaySeeAlts(here) ? accounts.Mark(snapshot!.Players) : snapshot!.Players).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase) : Enumerable.Empty<OnlinePlayer>(),
			lastHeard = server.LastHeard,
			kind = server.Config.Kind,
			canPower = power is not null,
			hearsConsole = power?.HearsConsole ?? false,
			isLinked = server.IsLinked,
			startedHere = power?.IsRunning ?? false,
			startedAt = power is { IsRunning: true } ? power.StartedAt?.ToUnixTimeSeconds() : null,
			needsRestart = power?.NeedsRestart ?? false,
			busy = here.Control.Busy,
			addonProblem = server.AddonProblem,
			newVersion = here.Control.NewVersion,
			autoUpdate = server.Config.AutoUpdate,
			addonIsOld = online && Version.TryParse(snapshot!.Addon, out var addon) && addon < Updates.Versions.Own,
			problem = ProblemOf(here.Server!),
			openReports = OpenReports(server, user),

			// What this person can do here
			recovery = user.IsRecovery,
			immunity = user.IsRecovery ? 101 : server.RankOf(user.SteamId!)?.Immunity ?? 0,
			rank = user.IsRecovery ? null : server.RankOf(user.SteamId!)?.Name,
			panel = PanelPermissions.Where(p => user.Can(server, p)),
			commands = Usable(here),
			reasons = server.Settings?.Reasons ?? [],
			canReadLog = MayReadLog(here),
			canSeeWork = StatisticsApi.MaySeeWork(server, user),
			inGame = user.SteamId is { } id && server.RankOf(id) is { Id: not "player" },

			// Where the bans, gags and mutes of this server count, for those that count elsewhere too.
			shares = SharedKinds.All.Select(k => (Kind: k, Pool: sharing.Config.PoolOf(server.Id, k))).Where(s => s.Pool is not null).ToDictionary(s => s.Kind, s => new { pool = s.Pool, name = sharing.Config.NameOf(s.Pool!) }),
			gives = !sharing.Config.OnlyReceive.Contains(server.Id),
		};
	}

	/// <summary>What the panel itself asks about. The addon only knows the other permissions.</summary>
	private static readonly AboutRight[] PanelRights =
	[
		new("panel.access", "Open this server in the web panel, with its players, bans and ranks."),
		new("panel.server", "Start, stop, restart and update the server."),
		new("panel.console", "Read and use the server's console. Someone with this can do nearly anything on the server."),
		new("panel.settings", "Change the start settings, included modules, Workshop list, schedule and Discord messages."),
		new("panel.backups", "Make, download, restore and delete backups."),
	];

	/// <summary>Every permission that some server knows.</summary>
	public static IEnumerable<AboutRight> AllPermissions(ServerList servers) => PanelRights.Concat(servers.All.SelectMany(s => s.Game.About?.Permissions ?? [])).DistinctBy(p => p.Name);

	public static readonly string[] PanelPermissions = [.. PanelRights.Select(p => p.Name)];

	private static IResult Activity(Here here, Database database, string? group, string? search, long? before)
	{
		if (group is not null && EventGroups.Logs.TryGetValue(group, out var logs))
			return MayReadLog(here) ? Results.Ok(database.FindActivity(new ActivityFilter(here.Game.Id, logs, search, before ?? long.MaxValue, Logs: true)))
				: Results.Json(new Problem($"Your rank doesn't allow that."), statusCode: StatusCodes.Status403Forbidden);
		if (group is not null && !EventGroups.All.ContainsKey(group)) return Results.BadRequest(new Problem($"There is no such kind of event."));
		var hidden = Hidden(here).ToList();
		var all = MayReadLog(here);
		IEnumerable<string>? types = group is not null ? EventGroups.All[group] : hidden.Count == 0 && all ? null : EventGroups.All.Values.SelectMany(t => t).Append("command.rejected");
		if (!all) types = types!.Where(t => t == "staff.chat"); // That has a page of its own, with its own permission.
		types = types?.Except(hidden);
		return Results.Ok(database.FindActivity(new ActivityFilter(here.Game.Id, types?.ToList(), search, before ?? long.MaxValue, NoReportsAbout: NoReportsAbout(here.Game, here.User))));
	}

	/// <summary>The same permission as for the log in the game. A panel owner may not have a rank there.</summary>
	private static bool MayReadLog(Here here) => here.User.IsPanelOwner || here.User.Can(here.Game, "boxkeeper.log");

	/// <summary>Kinds of events that this person may not read.</summary>
	private static IEnumerable<string> Hidden(Here here)
	{
		if (!here.User.Can(here.Game, "boxkeeper.notes")) yield return "note";
		if (!here.User.Can(here.Game, "boxkeeper.staff")) yield return "staff.chat";
		if (!here.User.Can(here.Game, "panel.console")) yield return "panel.console";
		if (!MaySeeAlts(here)) foreach (var type in new[] { "evader.found", "evader.refused", "evader.changed", "player.account" }) yield return type;
		if (!here.User.Can(here.Game, "boxkeeper.reports")) foreach (var type in EventGroups.All["reports"]) yield return type;
		if (!here.User.Can(here.Game, "boxkeeper.unban")) foreach (var type in EventGroups.All["appeals"]) yield return type;
	}

	/// <summary>Whether this person may see which accounts belong together, and what Steam says about them.</summary>
	private static bool MaySeeAlts(Here here) => here.User.Can(here.Game, "boxkeeper.alts");

	/// <summary>When a player was here, and how each visit ended.</summary>
	private static IResult Visits(string steamId, Here here, Database database, long? before)
	{
		if (!IsSteamId(steamId)) return Results.BadRequest(new Problem($"That isn't a valid Steam ID."));
		var all = MaySeeAlts(here);
		return Results.Ok(database.Visits(here.Game.Id, steamId, before ?? long.MaxValue, VisitsAtOnce).Select(v => v with { Owner = all ? v.Owner : null, Computer = all ? Short(v.Computer) : null }));
	}

	private const int VisitsAtOnce = 25;

	/// <summary>Enough of a computer's ID to tell computers apart. Nobody needs the rest, which someone could use to pass for it.</summary>
	private static string? Short(string? computer) => computer?[..Math.Min(8, computer.Length)].ToUpperInvariant();

	/// <summary>Everything the server knows about one player.</summary>
	private static IResult Player(string steamId, Here here, Database database, SteamAccounts accounts, ServerList servers, SharingStore sharing, Playtime playtime)
	{
		if (!IsSteamId(steamId)) return Results.BadRequest(new Problem($"That isn't a valid Steam ID."));
		var server = here.Game;
		var known = database.FindPlayers(server.Id, steamId, 1).FirstOrDefault();
		var records = (server.History?.Entries ?? []).Where(r => r.SteamId == steamId && (r.Type != "note" || here.User.Can(server, "boxkeeper.notes"))).OrderByDescending(r => r.Number);
		return Results.Ok(new
		{
			steamId,
			name = server.Snapshot?.Players.FirstOrDefault(p => p.SteamId == steamId)?.Name ?? known?.Name ?? server.KnownName(steamId) ?? steamId,
			known,
			rank = playtime.RankOf(server, steamId)?.Id ?? "player",
			earned = playtime.EarnedBy(server, steamId)?.Id,
			isExcluded = playtime.Config.IsExcluded(steamId, server.Id),
			ban = server.Bans?.Entries.FirstOrDefault(p => p.SteamId == steamId),
			gag = server.Gags?.Entries.FirstOrDefault(p => p.SteamId == steamId),
			mute = server.Mutes?.Entries.FirstOrDefault(p => p.SteamId == steamId),
			jail = server.Jails?.Entries.FirstOrDefault(p => p.SteamId == steamId),
			allowed = server.Settings?.Allowed.Any(a => a.SteamId == steamId) ?? false,
			records,

			// Null for someone who may not see it.
			others = MaySeeAlts(here) ? database.OnSameComputer(server.Id, steamId).Select(o => new { o.SteamId, o.Name, o.LastSeen, isBanned = server.Bans?.Entries.Any(b => b.SteamId == o.SteamId) ?? false }) : null,
			othersElsewhere = MaySeeAlts(here) ? OthersElsewhere(steamId, here, database, servers, sharing.Config) : null,
			account = MaySeeAlts(here) ? accounts.Of(steamId) : null,
		});
	}

	/// <summary>Accounts that used the same computer on this person's other servers, as far as these recognise the same computers.</summary>
	private static IEnumerable<object> OthersElsewhere(string steamId, Here here, Database database, ServerList servers, SharingConfig config)
	{
		var open = servers.All.Select(s => s.Game).Where(s => here.User.Can(s, "panel.access") && here.User.Can(s, "boxkeeper.alts")).ToDictionary(s => s.Id);
		var places = SharedComputers.Reporting(config, open.Keys).ToList();
		return places.Count == 0 ? [] : database.OnSameComputerElsewhere(places, here.Game.Id, steamId).Select(o => new
		{
			o.Account.SteamId, o.Account.Name, o.Account.LastSeen, server = o.Server, serverName = open[o.Server].DisplayName,
			isBanned = open[o.Server].Bans?.Entries.Any(b => b.SteamId == o.Account.SteamId) ?? false,
		});
	}

	/// <summary>How many of the latest records to show for each of the other servers.</summary>
	private const int RecordsElsewhere = 5;

	/// <summary>What this person's other servers know about a player. Only those they can open, and only what they may see there.</summary>
	private static IResult Elsewhere(string steamId, Here here, ServerList servers, Database database, Playtime playtime)
	{
		if (!IsSteamId(steamId)) return Results.BadRequest(new Problem($"That isn't a valid Steam ID."));
		var found = new List<object>();
		foreach (var server in servers.All.Select(s => s.Game).Where(s => s.Id != here.Game.Id && here.User.Can(s, "panel.access")))
		{
			// A shared one is on this page already.
			Punishment? Own(string kind) => ListOf(server, kind)?.Entries.FirstOrDefault(p => p.SteamId == steamId) is { } there
				&& !(there.Changed > 0 && ListOf(here.Game, kind)?.Entries.Any(p => p.SteamId == steamId && p.Changed == there.Changed) == true) ? there : null;

			var records = (server.History?.Entries ?? []).Where(r => r.SteamId == steamId && (r.Type != "note" || here.User.Can(server, "boxkeeper.notes"))).OrderByDescending(r => r.Number).ToList();
			var known = database.FindPlayers(server.Id, steamId, 1).FirstOrDefault();
			var (ban, gag, mute) = (Own("bans"), Own("gags"), Own("mutes"));
			if (known is null && records.Count == 0 && ban is null && gag is null && mute is null) continue;
			found.Add(new
			{
				id = server.Id, name = server.DisplayName, lastSeen = known?.LastSeen, seconds = known?.Seconds, ban, gag, mute,
				rank = playtime.RankOf(server, steamId) is { Id: not "player" } rank ? rank.Name : null,
				warnings = records.Count(r => r.Type == "warn"), count = records.Count, records = records.Take(RecordsElsewhere),
			});
		}
		return Results.Ok(found);
	}

	private static PunishmentFile? ListOf(GameServer server, string kind) => kind switch { "bans" => server.Bans, "gags" => server.Gags, _ => server.Mutes };
}
