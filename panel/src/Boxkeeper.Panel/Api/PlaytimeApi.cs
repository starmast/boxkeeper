using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Api;

/// <summary>Ranks that people get for playing long enough.</summary>
public static class PlaytimeApi
{
	private const int MostRules = 50, MostHours = 10_000, MostExcluded = 1000;

	/// <param name="Id">The rule to change, or null for a new one.</param>
	public sealed record RuleRequest(string? Id, string? Rank, int Hours, string? Where);

	/// <param name="Everywhere">On all servers instead of only this one, for the panel's owners.</param>
	public sealed record ExcludeRequest(bool IsExcluded, bool Everywhere = false);

	public static void Map(IEndpointRouteBuilder app)
	{
		var server = app.MapGroup("/api/servers/{server}");
		server.MapGet("/playtime", Describe).Needs("panel.access");
		server.MapGet("/playtime/count", Count).Needs("boxkeeper.ranks.edit");
		server.MapPost("/playtime", Save).Needs("boxkeeper.ranks.edit");
		server.MapDelete("/playtime/{id}", Delete).Needs("boxkeeper.ranks.edit");
		server.MapPost("/players/{steamId}/playtime", Exclude).Needs("boxkeeper.ranks");
	}

	private static IResult Bad(Text problem) => Results.BadRequest(new Problem(problem));
	private static IResult Forbidden(Text problem) => Results.Json(new Problem(problem), statusCode: StatusCodes.Status403Forbidden);

	/// <summary>Whether someone may change what counts in a place. A rule for several servers is up to the panel's owners, like everything that these share.</summary>
	private static bool MayChange(string where, Here here) => here.User.IsPanelOwner || (where == here.Game.Id && here.User.Can(here.Game, "boxkeeper.ranks.edit"));

	private static Text NameOf(string where, ServerList servers, SharingConfig config) => servers.Find(where) is { } server ? Text.Raw(server.Game.DisplayName) : config.NameOf(where);

	/// <summary>Where a rule on this server can count, with the ranks that people can earn there.</summary>
	private static IEnumerable<(string Where, List<Protocol.Rank> Ranks)> Places(Here here, SharingConfig config)
	{
		List<Protocol.Rank> Free(IEnumerable<Protocol.Rank> ranks) => [.. ranks.Where(r => Playtime.WhyNot(r.Id, here.Game.AllRanks) is null).OrderByDescending(r => r.Immunity)];
		if (MayChange(here.Game.Id, here)) yield return (here.Game.Id, Free(here.Game.AllRanks));
		if (!here.User.IsPanelOwner) yield break;
		if (config.GroupOf(here.Game.Id) is { } group) yield return (group.Id, Free(config.Ranks.Where(r => r.Where == group.Id || r.Where == SharingConfig.Everywhere).Select(r => r.Rank)));
		yield return (SharingConfig.Everywhere, Free(config.Ranks.Where(r => r.Where == SharingConfig.Everywhere).Select(r => r.Rank)));
	}

	private static object Describe(Here here, Playtime playtime, SharingStore sharing, ServerList servers)
	{
		var game = here.Game;
		var config = sharing.Config;
		var holders = playtime.Holders(game.Id);
		return new
		{
			// Null while the panel hasn't heard from it yet.
			isKnown = game.Snapshot is { } snapshot ? snapshot.EarnedRev is not null : (bool?)null,
			rules = playtime.RulesFor(game.Id).OrderBy(r => r.Hours).Select(r => new
			{
				r.Id, r.Rank, rankName = game.FindRank(r.Rank)?.Name ?? r.Rank, r.Hours, r.Where, whereName = r.Where == game.Id ? (Text)$"This server" : NameOf(r.Where, servers, config),
				problem = game.Ranks is null ? null : Playtime.WhyNot(r.Rank, game.AllRanks), people = holders is null ? (int?)null : holders.GetValueOrDefault(r.Rank), canChange = MayChange(r.Where, here),
			}),
			places = Places(here, config).Where(p => p.Where == game.Id || servers.All.Count > 1)
				.Select(p => new { id = p.Where, name = p.Where == game.Id ? (Text)$"This server" : NameOf(p.Where, servers, config), ranks = p.Ranks.Select(r => new { r.Id, r.Name }) }),
			excluded = playtime.Config.Excluded.Where(e => e.Where == game.Id || e.Where == SharingConfig.Everywhere).OrderByDescending(e => e.At).Select(e => new
			{
				e.SteamId, e.Name, e.By, e.At, isEverywhere = e.Where != game.Id, canChange = WhyNotExclude(e.SteamId, e.Where != game.Id, here) is null,
			}),
		};
	}

	/// <summary>How many of the people who played here would get a rank right away.</summary>
	private static IResult Count(int? hours, string? where, Here here, Playtime playtime)
	{
		var place = where ?? here.Game.Id;
		if (hours is not (>= 1 and <= MostHours) || !MayChange(place, here)) return Bad($"There is no such place.");
		return Results.Ok(new { people = playtime.CountFor(here.Game.Id, place, hours.Value) });
	}

	private static IResult Save(RuleRequest request, Here here, Playtime playtime, SharingStore sharing, ServerList servers, Database database)
	{
		var where = request.Where ?? here.Game.Id;
		var config = sharing.Config;
		if (!MayChange(where, here)) return Forbidden($"Only the panel's owner can decide this for several servers.");
		if (Places(here, config).All(p => p.Where != where)) return Bad($"There is no such place.");
		if (request.Hours is < 1 or > MostHours) return Bad($"Use a number of hours from 1 to {MostHours}.");
		var rank = where == here.Game.Id ? here.Game.FindRank(request.Rank) : config.Ranks.FirstOrDefault(r => r.Rank.Id == request.Rank && (r.Where == SharingConfig.Everywhere || r.Where == where))?.Rank;
		if (rank is null) return Bad(where == here.Game.Id ? (Text)$"There is no such rank." : $"For several servers, it has to be a shared rank that counts on all of them.");
		foreach (var server in playtime.In(where).Where(s => s.Ranks is not null))
			if (Playtime.WhyNot(rank.Id, server.AllRanks) is { } why) return Bad(server == here.Game ? why : $"{server.DisplayName}: {why}");

		Text? problem = null;
		playtime.Change(c =>
		{
			var old = c.Rules.FirstOrDefault(r => r.Id == request.Id);
			if (request.Id is not null && (old is null || !MayChange(old.Where, here))) problem = $"Someone else has removed that already.";
			else if (c.Rules.Any(r => r != old && (r.Rank, r.Where) == (rank.Id, where))) problem = $"There already is a number of hours for this rank.";
			else if (old is null && c.Rules.Count >= MostRules) problem = $"There can be {MostRules} ranks for playing.";
			return problem is not null ? c : c with { NextRule = c.NextRule + 1, Rules = [.. c.Rules.Where(r => r != old), new PlaytimeRule("p" + c.NextRule, rank.Id, request.Hours, where)] };
		});
		if (problem is not null) return Results.Conflict(new Problem(problem));
		Log(where, here, database, servers, config, $"{here.User.Name} changed which ranks people get for playing. {rank.Name}, hours needed: {request.Hours}.");
		return Results.NoContent();
	}

	private static IResult Delete(string id, Here here, Playtime playtime, SharingStore sharing, ServerList servers, Database database)
	{
		if (playtime.RulesFor(here.Game.Id).FirstOrDefault(r => r.Id == id) is not { } rule) return Results.NoContent();
		if (!MayChange(rule.Where, here)) return Forbidden($"Only the panel's owner can decide this for several servers.");
		playtime.Change(c => c with { Rules = [.. c.Rules.Where(r => r.Id != id)] });
		Log(rule.Where, here, database, servers, sharing.Config, $"{here.User.Name} changed which ranks people get for playing. {here.Game.FindRank(rule.Rank)?.Name ?? rule.Rank} isn't one of them any more.");
		return Results.NoContent();
	}

	/// <summary>Writes it in the log of the server, or of the panel when it is about several.</summary>
	private static void Log(string where, Here here, Database database, ServerList servers, SharingConfig config, Text sentence, string? steamId = null, string? name = null)
	{
		if (where == here.Game.Id) here.Game.Log("panel.playtime", here.User.Actor, sentence, steamId, name);
		else database.AddPanelActivity(Database.PanelItself, "panel.playtime", here.User.Actor, $"{sentence} ({NameOf(where, servers, config)})", steamId, name);
	}

	/// <summary>Why this person can't decide whether someone gets ranks for playing, or null.</summary>
	private static Text? WhyNotExclude(string steamId, bool everywhere, Here here)
	{
		if (here.User.IsPanelOwner) return null;
		if (everywhere) return $"Only the panel's owner can decide this for several servers.";
		if (!here.User.Can(here.Game, "boxkeeper.ranks")) return $"Your rank doesn't allow that.";
		return (here.Game.RankOf(steamId)?.Immunity ?? 0) >= (here.Game.RankOf(here.User.SteamId!)?.Immunity ?? 0) ? (Text)$"Their rank is the same as yours or higher." : null;
	}

	private static IResult Exclude(string steamId, ExcludeRequest request, Here here, Playtime playtime, SharingStore sharing, ServerList servers, Database database)
	{
		if (!SharingRules.IsSteamId(steamId)) return Bad($"That isn't a valid Steam ID.");
		if (WhyNotExclude(steamId, request.Everywhere, here) is { } why) return Forbidden(why);
		var where = request.Everywhere ? SharingConfig.Everywhere : here.Game.Id;
		var name = NameOf(steamId, here.Game, database);
		Text? problem = null;
		playtime.Change(c =>
		{
			var others = c.Excluded.Where(e => (e.SteamId, e.Where) != (steamId, where)).ToList();
			if (request.IsExcluded == others.Count < c.Excluded.Count) return c;
			if (request.IsExcluded && others.Count >= MostExcluded) problem = $"There can be {MostExcluded} people without a rank for playing.";
			if (problem is not null) return c;
			return c with { Excluded = request.IsExcluded ? [.. others, new PlaytimeExclusion(steamId, name, where, here.User.Actor, DateTimeOffset.UtcNow.ToUnixTimeSeconds())] : others };
		});
		if (problem is not null) return Results.Conflict(new Problem(problem));
		Log(where, here, database, servers, sharing.Config, request.IsExcluded ? (Text)$"{here.User.Name} decided that {name} gets no rank for playing." : $"{here.User.Name} decided that {name} can get ranks for playing again.", steamId, name);
		return Results.NoContent();
	}

	private static string NameOf(string steamId, GameServer server, Database database) =>
		server.KnownName(steamId) ?? database.FindPlayers(server.Id, steamId, 1).FirstOrDefault()?.Name ?? steamId;
}
