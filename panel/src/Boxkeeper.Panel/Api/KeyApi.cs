using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Api;

/// <summary>Where the panel's owners make keys for their own programs.</summary>
public static class KeyApi
{
	private const int MostKeys = 50, LongestName = 40, MostDays = 3650;

	/// <summary>As long as the addon allows.</summary>
	private const long MostMinutes = 10 * 365 * 1440;

	/// <param name="Days">How long it works from now, 0 for good, or null to leave that as it is.</param>
	public sealed record KeyRequest(string? Name, List<string>? Servers, List<string>? May, int Strength, long LongestBan, int? Days);

	public static void Map(IEndpointRouteBuilder app)
	{
		app.MapGet("/api/keys", Describe).NeedsPanelOwner();
		app.MapPost("/api/keys", Add).NeedsPanelOwner();
		app.MapPost("/api/keys/{id}", Change).NeedsPanelOwner();
		app.MapDelete("/api/keys/{id}", Remove).NeedsPanelOwner();
	}

	private static long Now(TimeProvider time) => time.GetUtcNow().ToUnixTimeSeconds();

	private static object Describe(ApiKeys keys, TimeProvider time) => new
	{
		rights = ApiKeys.Rights,
		keys = keys.All.OrderByDescending(k => k.At).Select(k => new
		{
			k.Id, k.Name, k.Start, k.Servers, k.May, k.Strength, k.LongestBan, k.Until, k.At, k.By, hasEnded = k.Until != 0 && k.Until <= Now(time), lastUse = keys.LastUse(k.Id),
		}),
	};

	/// <summary>What was asked for as a key, or what is wrong with it.</summary>
	private static Text? Read(KeyRequest request, ServerList servers, TimeProvider time, ApiKey old, out ApiKey key)
	{
		key = old with
		{
			Name = SharingRules.Clean(request.Name ?? "", LongestName), Strength = request.Strength, LongestBan = request.LongestBan,
			Servers = request.Servers?.Contains(SharingConfig.Everywhere) == true ? [SharingConfig.Everywhere] : [.. (request.Servers ?? []).Distinct()],
			May = [.. ApiKeys.Rights.Where(r => request.May?.Contains(r) == true)],
			Until = request.Days switch { null => old.Until, 0 => 0, { } days => Now(time) + days * 86400L },
		};
		if (key.Name == "") return $"Give the key a name.";
		if (key.Servers.Count == 0 || key.Servers.Any(s => s != SharingConfig.Everywhere && servers.Find(s) is null && !old.Servers.Contains(s))) return $"Choose the servers that it works on.";
		if (request.May?.Except(ApiKeys.Rights).Any() == true) return $"A key can't be allowed to do that.";
		if (key.Strength is < 0 or > 100) return $"Use a strength from 0 to 100.";
		if (key.LongestBan is < 0 or > MostMinutes) return $"That isn't a valid length for a ban.";
		return request.Days is < 0 or > MostDays ? (Text)$"Use a number of days from 0 to {MostDays}." : null;
	}

	private static IResult Add(KeyRequest request, ApiKeys keys, ServerList servers, TimeProvider time, CurrentUser user, Database database)
	{
		if (Read(request, servers, time, new ApiKey("", "", "", "", [], [], 0, 0, 0, 0, user.Actor), out var key) is { } problem) return Results.BadRequest(new Problem(problem));
		if (keys.All.Count >= MostKeys) return Results.Conflict(new Problem($"There can be {MostKeys} keys. Remove one that you don't need any more."));
		if (keys.All.Any(k => k.Name == key.Name)) return Results.Conflict(new Problem($"There already is a key with that name."));
		var secret = keys.Add(key);
		database.AddPanelActivity(Database.PanelItself, "panel.keys", user.Actor, $"{user.Name} made the API key {key.Name}.");
		return Results.Ok(new { secret });
	}

	private static IResult Change(string id, KeyRequest request, ApiKeys keys, ServerList servers, TimeProvider time, CurrentUser user, Database database)
	{
		if (keys.All.FirstOrDefault(k => k.Id == id) is not { } old) return Results.Conflict(new Problem($"Someone else has removed that already."));
		if (Read(request, servers, time, old, out var key) is { } problem) return Results.BadRequest(new Problem(problem));
		if (keys.All.Any(k => k.Id != id && k.Name == key.Name)) return Results.Conflict(new Problem($"There already is a key with that name."));
		keys.Change(id, _ => key);
		database.AddPanelActivity(Database.PanelItself, "panel.keys", user.Actor, $"{user.Name} changed the API key {old.Name}.");
		return Results.NoContent();
	}

	private static IResult Remove(string id, ApiKeys keys, CurrentUser user, Database database)
	{
		if (keys.Change(id, _ => null) is { } old) database.AddPanelActivity(Database.PanelItself, "panel.keys", user.Actor, $"{user.Name} removed the API key {old.Name}.");
		return Results.NoContent();
	}
}
