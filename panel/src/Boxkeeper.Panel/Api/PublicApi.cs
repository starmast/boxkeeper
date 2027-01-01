using System.Text.Json;
using System.Threading.RateLimiting;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Api;

/// <summary>
/// The part of the panel for the owner's own programs, which docs/api.md describes. Other people's code depends on it, so nothing that is here may go
/// away or change its meaning. That is why every answer is written out here, and doesn't come from the classes that the panel uses itself.
///
/// It only knows keys, never someone's sign-in, so another website can't use it through a browser.
/// </summary>
public static class PublicApi
{
	public const string Root = "/api/v1";

	private const int PerMinute = 120, WrongPerMinute = 10, EventsAtOnce = 100, MostEventsAtOnce = 500, MostBody = 16 * 1024;

	/// <summary>Kinds of events that a key can read. Nothing about notes, reports, staff chat, or who may be the same person.</summary>
	private static readonly string[] Happenings =
	[
		"player.join", "player.leave", "join.refused", "ban", "ban.edit", "unban", "ban.expired", "ban.refused", "kick", "warn", "gag", "ungag", "gag.expired", "mute", "unmute", "mute.expired",
		"jail", "unjail", "jail.expired", "game.ban", "game.unban", "game.kick", "whitelist.refused", "rank.set", "rank.expired", "rank.earned", "announce", "addon.start",
		"shared.bans", "shared.gags", "shared.mutes",
	];

	/// <summary>What a key can read of someone's history. That leaves out notes, which are only for staff.</summary>
	private static readonly string[] Recorded = ["ban", "ban.edit", "unban", "kick", "warn", "gag", "ungag", "mute", "unmute", "jail", "unjail"];

	/// <summary>What players say and do, without private messages.</summary>
	private static readonly string[] Logs = ["log.chat", "log.kill", "log.spawn", "log.tool"];

	/// <summary>What a program can ask for, with the addon's command for it, the right it takes and whether it needs a length.</summary>
	private static readonly (string Name, string Command, string Right, bool NeedsLength)[] Actions =
	[
		("kick", "kick", "boxkeeper.kick", false), ("ban", "ban", "boxkeeper.ban", true), ("unban", "unban", "boxkeeper.unban", false), ("warn", "warn", "boxkeeper.warn", false),
		("gag", "gag", "boxkeeper.gag", true), ("ungag", "ungag", "boxkeeper.gag", false), ("mute", "mute", "boxkeeper.mute", true), ("unmute", "unmute", "boxkeeper.mute", false),
		("announce", "announce", "boxkeeper.announce", false), ("message", "tell", "boxkeeper.announce", false),
	];

	private sealed record ActionRequest(string? SteamId, string? Name, string? Reason, long? Minutes, string? Text);

	/// <summary>What went wrong: a word for programs that never changes, and a sentence for people that may.</summary>
	private sealed record ApiProblem(string Error, Text Message);

	public static bool IsFor(HttpContext context) => context.Request.Path.StartsWithSegments(Root);

	/// <summary>Counts the requests of each key, and those without one that works by where they come from. Guessing doesn't slow down anyone's key.</summary>
	public static RateLimitPartition<string> Limit(HttpContext context)
	{
		var key = context.RequestServices.GetRequiredService<ApiKeys>().Of(context);
		return RateLimitPartition.GetFixedWindowLimiter(key is null ? "wrong " + Security.Caller(context) : "key " + key.Id,
			_ => new FixedWindowRateLimiterOptions { PermitLimit = key is null ? WrongPerMinute : PerMinute, Window = TimeSpan.FromMinutes(1) });
	}

	public static async Task TooManyAsync(HttpContext context, RateLimitLease lease, CancellationToken cancel)
	{
		if (lease.TryGetMetadata(MetadataName.RetryAfter, out var wait)) context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString();
		await context.Response.WriteAsJsonAsync(new ApiProblem("too-many", $"Too many requests. Wait a minute, then try again."), cancel);
	}

	public static void Map(IEndpointRouteBuilder app)
	{
		var api = app.MapGroup(Root).RequireRateLimiting(Security.KeyLimit).AddEndpointFilter(async (context, next) =>
		{
			var keys = context.HttpContext.RequestServices.GetRequiredService<ApiKeys>();
			if (keys.Of(context.HttpContext) is not { } key) return Bad(StatusCodes.Status401Unauthorized, "wrong-key", $"This needs a key that works, in the header Authorization.");
			keys.Use(key);
			context.HttpContext.Items[typeof(ApiKey)] = key;
			return await next(context);
		});
		api.MapGet("/servers", (HttpContext context, ServerList servers) => new { servers = servers.All.Where(s => KeyOf(context).Covers(s.Game.Id)).Select(s => Describe(s.Game)) });
		api.MapGet("/servers/{server}", (HttpContext context, ServerList servers) => In(context, servers, null, game => Results.Ok(Describe(game))));
		api.MapGet("/servers/{server}/players", (HttpContext context, ServerList servers) => In(context, servers, ApiKeys.Players, Online));
		api.MapGet("/servers/{server}/players/{steamId}", (string steamId, HttpContext context, ServerList servers, Database database, Playtime playtime) =>
			In(context, servers, ApiKeys.Records, game => Player(game, steamId, database, playtime)));
		foreach (var kind in SharedKinds.All)
			api.MapGet("/servers/{server}/" + kind, (HttpContext context, ServerList servers) => In(context, servers, ApiKeys.Records, game => List(game, kind)));
		api.MapGet("/servers/{server}/events", ReadEvents);
		foreach (var action in Actions)
			api.MapPost("/servers/{server}/" + action.Name, (HttpContext context, ServerList servers, CancellationToken cancel) => ActAsync(action, context, servers, cancel));
		api.Map("/{**rest}", () => Bad(StatusCodes.Status404NotFound, "not-found", $"There is nothing at this address."));
	}

	private static IResult Bad(int status, string error, Text message) => Results.Json(new ApiProblem(error, message), statusCode: status);

	private static ApiKey KeyOf(HttpContext context) => (ApiKey)context.Items[typeof(ApiKey)]!;

	/// <summary>Answers for one server, if the key works there and has this right.</summary>
	private static IResult In(HttpContext context, ServerList servers, string? right, Func<GameServer, IResult> answer) => WhyNot(context, servers, right, out var game) ?? answer(game!);

	private static IResult? WhyNot(HttpContext context, ServerList servers, string? right, out GameServer? game)
	{
		var key = KeyOf(context);
		game = servers.Find(context.GetRouteValue("server") as string)?.Game;

		// The same answer for a server that doesn't exist and one that the key isn't for.
		if (game is null || !key.Covers(game.Id)) return Bad(StatusCodes.Status404NotFound, "no-server", $"This key doesn't work on a server with that ID.");
		return right is null || key.May.Contains(right) ? null : NotAllowed();
	}

	private static IResult NotAllowed() => Bad(StatusCodes.Status403Forbidden, "not-allowed", $"This key doesn't allow that.");

	// Reading

	/// <summary>Whether staff who have vanished should stay unseen. A program may show this to everyone.</summary>
	private static IEnumerable<OnlinePlayer> Seen(GameServer game) => game.Status == ServerStatus.Online ? (game.Snapshot?.Players ?? []).Where(p => !p.Flags.Contains("unseen")) : [];

	private static object Describe(GameServer game)
	{
		var snapshot = game.Status == ServerStatus.Online ? game.Snapshot : null;
		return new { id = game.Id, name = game.DisplayName, isOnline = snapshot is not null, game = snapshot?.Game ?? game.Config.Game, map = snapshot?.Map, players = Seen(game).Count(), maxPlayers = snapshot?.MaxPlayers };
	}

	private static object? RankOf(GameServer game, string? id) => game.FindRank(id) is { } rank ? new { id = rank.Id, name = rank.Name, strength = rank.Immunity } : null;

	private static IResult Online(GameServer game) => Results.Ok(new
	{
		players = Seen(game).Select(p => new { steamId = p.SteamId, name = p.Name, rank = RankOf(game, p.Rank), joinedAt = p.JoinedAt, isGagged = p.Flags.Contains("gagged"), isMuted = p.Flags.Contains("muted") }),
	});

	private static object? By(Actor? by) => by is null ? null : new { kind = by.Kind switch { "user" => "staff", "key" => "key", _ => "panel" }, steamId = by.SteamId, name = by.Name };

	private static object? Entry(Punishment? p) => p is null ? null : new { steamId = p.SteamId, name = p.Name, reason = p.Reason, by = By(p.By), at = p.At, until = p.Until == 0 ? (long?)null : p.Until, number = p.Number == 0 ? (long?)null : p.Number };

	private static PunishmentFile? ListOf(GameServer game, string kind) => kind switch { "bans" => game.Bans, "gags" => game.Gags, _ => game.Mutes };

	private static object? EntryOf(GameServer game, string kind, string steamId) => Entry(ListOf(game, kind)?.Entries.FirstOrDefault(p => p.SteamId == steamId));

	private static IResult List(GameServer game, string kind) => Results.Ok(new { entries = (ListOf(game, kind)?.Entries ?? []).OrderByDescending(p => p.At).Select(Entry) });

	private static IResult Player(GameServer game, string steamId, Database database, Playtime playtime)
	{
		if (!SharingRules.IsSteamId(steamId)) return Bad(StatusCodes.Status400BadRequest, "bad-request", $"That isn't a valid Steam ID.");
		var known = database.FindPlayers(game.Id, steamId, 1).FirstOrDefault();
		var online = Seen(game).FirstOrDefault(p => p.SteamId == steamId);
		return Results.Ok(new
		{
			steamId, name = online?.Name ?? known?.Name ?? game.KnownName(steamId) ?? game.History?.Entries.LastOrDefault(r => r.SteamId == steamId)?.Name, isOnline = online is not null, rank = RankOf(game, online?.Rank ?? playtime.RankOf(game, steamId)?.Id ?? "player"),
			firstSeen = known?.FirstSeen, lastSeen = known?.LastSeen, seconds = known?.Seconds ?? 0, visits = known?.Visits ?? 0,
			ban = EntryOf(game, "bans", steamId), gag = EntryOf(game, "gags", steamId), mute = EntryOf(game, "mutes", steamId),
			records = (game.History?.Entries ?? []).Where(r => r.SteamId == steamId && Recorded.Contains(r.Type)).OrderByDescending(r => r.Number)
				.Select(r => new { number = r.Number, type = r.Type, reason = r.Reason, by = By(r.By), at = r.At, until = r.Until == 0 ? (long?)null : r.Until }),
		});
	}

	/// <summary>What happened since an event that the program has seen. Without one, it starts with the newest ones.</summary>
	private static IResult ReadEvents(HttpContext context, ServerList servers, Database database)
	{
		if (WhyNot(context, servers, null, out var game) is { } why) return why;
		var may = KeyOf(context).May;
		if (!may.Contains(ApiKeys.Events) && !may.Contains(ApiKeys.Log)) return NotAllowed();
		long after = -1;
		var count = EventsAtOnce;
		if ((context.Request.Query["after"].ToString() is { Length: > 0 } from && (!long.TryParse(from, out after) || after < 0)) || (context.Request.Query["count"].ToString() is { Length: > 0 } most && !int.TryParse(most, out count)) || count is < 1 or > MostEventsAtOnce)
			return Bad(StatusCodes.Status400BadRequest, "bad-request", $"\"after\" has to be the number of an event, and \"count\" a number from 1 to {MostEventsAtOnce}.");

		var types = (may.Contains(ApiKeys.Events) ? Happenings : []).Concat(may.Contains(ApiKeys.Log) ? Logs : []);
		var events = database.EventsAfter(game!.Id, types, after < 0 ? null : after, count);
		return Results.Ok(new
		{
			events = events.Select(e => new
			{
				number = e.Id, at = e.At, type = e.Type, player = e.SteamId is null ? null : new { steamId = e.SteamId, name = e.Name }, by = By(e.Actor), reason = e.Reason, until = e.Until is null or 0 ? null : e.Until,

				// Two accounts that share a game may belong to one person, and a key doesn't get to know that.
				text = e.NamesLender ? ((Text)$"{e.Name} joined.").In(game.Language) : e.Message,
			}),
			next = events.Count > 0 ? events[^1].Id : Math.Max(after, 0),
			hasMore = after >= 0 && events.Count == count,
		});
	}

	// Doing

	private static async Task<IResult> ActAsync((string Name, string Command, string Right, bool NeedsLength) action, HttpContext context, ServerList servers, CancellationToken cancel)
	{
		if (WhyNot(context, servers, action.Right, out var game) is { } why) return why;
		if (context.Request.ContentLength > MostBody) return Bad(StatusCodes.Status413PayloadTooLarge, "bad-request", $"That is too long.");
		ActionRequest? request;
		try { request = await context.Request.ReadFromJsonAsync<ActionRequest>(cancel); }
		catch (Exception e) when (e is JsonException or InvalidOperationException or BadHttpRequestException) { request = null; }
		if (request is null) return Bad(StatusCodes.Status400BadRequest, "bad-request", $"Send JSON, with the header Content-Type: application/json.");

		var isForEveryone = action.Name == "announce";
		if (!isForEveryone && !SharingRules.IsSteamId(request.SteamId)) return Bad(StatusCodes.Status400BadRequest, "bad-request", $"That isn't a valid Steam ID. It has 17 digits and starts with 7656119 or 7656120.");
		if (action.NeedsLength && request.Minutes is null or < 0) return Bad(StatusCodes.Status400BadRequest, "bad-request", $"\"minutes\" says how long it lasts. 0 is for good.");
		if (action.Command is "announce" or "tell" && string.IsNullOrWhiteSpace(request.Text)) return Bad(StatusCodes.Status400BadRequest, "bad-request", $"Write something in \"text\".");

		// Nothing that a program asks for waits until later. It can try again, and a key that was removed can't do anything any more.
		if (game!.Status != ServerStatus.Online) return Bad(StatusCodes.Status503ServiceUnavailable, "offline", $"The server isn't answering, so that can't be done now.");
		if (game.About is { Keys: not true }) return Bad(StatusCodes.Status409Conflict, "old-addon", $"The addon on this server is too old for this. Update it first.");

		var key = KeyOf(context);
		var args = action.Command is "announce" or "tell" ? new CommandArgs(isForEveryone ? null : request.SteamId, Text: request.Text) : new CommandArgs(request.SteamId, request.Name, request.Reason, action.NeedsLength ? request.Minutes : null);
		var outcome = await game.SendAsync(key.Actor, action.Command, args, cancel, key.Rights);
		return outcome.Status switch
		{
			"done" => Results.Ok(new { status = "done", message = outcome.Message }),
			"queued" => Results.Json(new { status = "waiting", message = outcome.Message }, statusCode: StatusCodes.Status202Accepted),
			_ => Bad(StatusCodes.Status409Conflict, "refused", outcome.Message),
		};
	}
}
