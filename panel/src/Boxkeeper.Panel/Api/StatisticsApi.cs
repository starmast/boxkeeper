using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Api;

/// <summary>How busy a server was, and what its staff did.</summary>
public static class StatisticsApi
{
	private const long Day = 86400;

	/// <summary>How far each chart goes back, and how many seconds one point of it stands for.</summary>
	private static readonly Dictionary<string, (long Length, long Step)> Periods = new()
	{
		["day"] = (Day, Samples.Step), ["week"] = (7 * Day, 3600), ["month"] = (30 * Day, 3 * 3600), ["year"] = (365 * Day, Day),
	};

	public static void Map(IEndpointRouteBuilder app)
	{
		var server = app.MapGroup("/api/servers/{server}");
		server.MapGet("/samples", Busy).Needs("panel.access");
		server.MapGet("/work", Work).Needs("panel.access");
	}

	/// <param name="offset">How many minutes the clock of the person who looks is ahead of UTC, so that a day in the chart is a day for them.</param>
	private static IResult Busy(Here here, Database database, TimeProvider clock, string? period, int offset = 0)
	{
		if (!Periods.TryGetValue(period ?? "day", out var chosen)) return Results.BadRequest(new Problem($"That isn't a period the charts have."));
		var ahead = Math.Clamp(offset, -14 * 60, 14 * 60) * 60;
		var now = clock.GetUtcNow().ToUnixTimeSeconds();
		var from = ((now - chosen.Length + ahead) / chosen.Step * chosen.Step) - ahead;
		return Results.Ok(new { from, to = now, step = chosen.Step, points = database.Samples(here.Game.Id, from, chosen.Step) });
	}

	/// <summary>Whether someone may see what staff did: the panel's owners, and everyone who can give ranks there.</summary>
	public static bool MaySeeWork(GameServer server, CurrentUser user) => user.IsPanelOwner || user.Can(server, "boxkeeper.ranks");

	/// <summary>Who counts as staff. A rank that only looks nice, such as for supporters, doesn't.</summary>
	private static readonly string[] StaffRights =
		["*", "panel.access", "boxkeeper.kick", "boxkeeper.ban", "boxkeeper.warn", "boxkeeper.gag", "boxkeeper.mute", "boxkeeper.reports"];

	private sealed class Row(string steamId, string name)
	{
		public string SteamId => steamId;
		public string Name { get; set; } = name;
		public long Bans { get; private set; }
		public long Kicks { get; private set; }
		public long Warnings { get; private set; }
		public long Silences { get; private set; }
		public long Reports { get; private set; }
		public long Seconds { get; set; }

		public void Add(string type, long count)
		{
			switch (type)
			{
				case "ban" or "shared.ban": Bans += count; break;
				case "kick": Kicks += count; break;
				case "warn": Warnings += count; break;
				case "report.close": Reports += count; break;
				default: Silences += count; break;
			}
		}
	}

	/// <param name="all">Adds up all the servers where this person may see it, instead of only this one.</param>
	private static IResult Work(Here here, ServerList servers, Database database, TimeProvider clock, int days = 30, bool all = false)
	{
		var user = here.User;
		if (!MaySeeWork(here.Game, user)) return Results.Json(new Problem($"Your rank doesn't allow that."), statusCode: StatusCodes.Status403Forbidden);
		if (days is not (7 or 30 or 90)) return Results.BadRequest(new Problem($"Choose 7, 30 or 90 days."));

		var now = clock.GetUtcNow().ToUnixTimeSeconds();
		var since = now - (days * Day);
		var rows = new Dictionary<string, Row>();
		Row RowOf(string id, string name) => rows.TryGetValue(id, out var row) ? row : rows[id] = new Row(id, name);

		var games = (all ? servers.All.Select(s => s.Game).Where(g => MaySeeWork(g, user)) : [here.Game]).ToList();
		foreach (var game in games)
		{
			// Those who did nothing are listed too. That is what the page is for, as much as for the busy ones.
			foreach (var member in (game.Ranks?.Users ?? []).Concat(game.SharedStaff()?.Users ?? []))
				if (game.PermissionsOf(member.SteamId).Overlaps(StaffRights)) RowOf(member.SteamId, member.Name);
			foreach (var (id, name, type, count) in database.StaffWork(game.Id, since)) RowOf(id, name).Add(type, count);
		}

		// What was given on the page with shared punishments belongs to no server.
		if (all)
			foreach (var (id, name, type, count) in database.StaffWork(Database.PanelItself, since))
				if (user.IsPanelOwner || rows.ContainsKey(id)) RowOf(id, name).Add(type, count);

		foreach (var game in games)
			foreach (var (id, seconds) in database.SecondsHere(game.Id, rows.Keys, since, Math.Min(now, game.LastHeard ?? 0)))
				rows[id].Seconds += seconds;
		return Results.Ok(rows.Values.OrderByDescending(r => r.Bans + r.Kicks + r.Warnings + r.Silences + r.Reports).ThenByDescending(r => r.Seconds).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase));
	}
}
