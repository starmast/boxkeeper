using System.Text.RegularExpressions;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Api;

/// <summary>What servers have in common: groups, shared ranks and staff, and shared bans, gags and mutes.</summary>
public static partial class SharingApi
{
	private const int MostGroups = 50, MostRanks = 20, MostStaff = 500, LongestText = 200;

	/// <summary>As long as the addon allows.</summary>
	private const long MostMinutes = 10 * 365 * 1440;

	public sealed record GroupRequest(string? Id, string? Name, SharedKinds? Shares, List<string>? Servers);

	/// <param name="Computers">Whether servers that share bans recognise the same computers. Null leaves it as it is.</param>
	/// <param name="IsCleaning">Take away what servers got from others that they no longer share with.</param>
	public sealed record GroupsRequest(SharedKinds? All, List<GroupRequest>? Groups, List<string>? OnlyReceive, bool IsCleaning, bool? Computers = null);

	public sealed record RankRequest(Rank? Rank, string? Where);
	public sealed record CopyRequest(string? Server, string? Where);
	public sealed record StaffRequest(string? SteamId, string? Name, string? Rank, string? Where, long? Minutes);

	/// <param name="Minutes">0 is for good. Null leaves it as it is, when there is one.</param>
	public sealed record PunishRequest(string? SteamId, string? Name, string? Reason, long? Minutes);

	[GeneratedRegex(@"^[a-z0-9_-]{1,24}\z")]
	private static partial Regex RankId { get; }

	public static void Map(IEndpointRouteBuilder app)
	{
		app.MapGet("/api/sharing", Describe).NeedsPanelOwner();
		app.MapPost("/api/sharing/preview", (GroupsRequest request, SharingStore store, SharedLists lists, ServerList servers) =>
			Read(request, store.Config, servers, out var change) is { } problem ? Bad(problem) : Results.Ok(lists.Preview(change(store.Config), request.IsCleaning))).NeedsPanelOwner();
		app.MapPost("/api/sharing", SaveGroups).NeedsPanelOwner();
		app.MapPost("/api/sharing/ranks", SaveRank).NeedsPanelOwner();
		app.MapPost("/api/sharing/ranks/copy", CopyRanks).NeedsPanelOwner();
		app.MapDelete("/api/sharing/ranks/{id}", DeleteRank).NeedsPanelOwner();

		// These look at the person's shared rank themselves.
		app.MapGet("/api/sharing/staff", Staff).NeedsAccess();
		app.MapPost("/api/sharing/staff", GiveRank).NeedsAccess();
		app.MapDelete("/api/sharing/staff/{where}/{steamId}", TakeRank).NeedsAccess();
		app.MapGet("/api/shared", Pools).NeedsAccess();
		app.MapGet("/api/shared/{pool}/{kind}", Entries).NeedsAccess();
		app.MapPost("/api/shared/{pool}/{kind}", Give).NeedsAccess();
		app.MapPost("/api/shared/{pool}/{kind}/{steamId}", Edit).NeedsAccess();
		app.MapDelete("/api/shared/{pool}/{kind}/{steamId}", Lift).NeedsAccess();
	}

	private static IResult Bad(Text problem) => Results.BadRequest(new Problem(problem));
	private static IResult Forbidden(Text problem) => Results.Json(new Problem(problem), statusCode: StatusCodes.Status403Forbidden);
	private static IResult NotThere() => Results.NotFound(new Problem($"You can't open this list."));

	private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	/// <summary>What someone may do in a place because of their shared rank. A rank on one server doesn't count here, because that server could have given it to anyone.</summary>
	internal sealed record Rights(bool IsOwner, Rank? Rank, HashSet<string> Permissions)
	{
		public int Strength => IsOwner ? int.MaxValue : Rank?.Immunity ?? 0;
		public bool Can(string permission) => IsOwner || Permissions.Contains("*") || Permissions.Contains(permission);
	}

	internal static Rights In(string where, CurrentUser user, SharingConfig config)
	{
		if (user.IsPanelOwner) return new Rights(true, null, []);
		var rank = user.SteamId is { } id ? config.RankIn(where, id, Now()) : null;
		return new Rights(false, rank, config.PermissionsOf(rank));
	}

	private static IEnumerable<string> Places(SharingConfig config) => config.Groups.Select(g => g.Id).Prepend(SharingConfig.Everywhere);

	// Groups and what they share

	private static object Describe(SharingStore store, SharedLists lists, ServerList servers)
	{
		var config = store.Config;
		return new
		{
			config.All, config.Computers, config.Groups, ranks = config.Ranks.OrderByDescending(r => r.Rank.Immunity), permissions = ServerApi.AllPermissions(servers),
			servers = servers.All.Select(s => s.Game).Select(s => new
			{
				id = s.Id, name = s.DisplayName, status = s.Status.ToString().ToLowerInvariant(), gives = !config.OnlyReceive.Contains(s.Id),

				// Null while the panel hasn't heard from it yet.
				canShare = s.CanShare, waiting = lists.OpenFor(s.Id), hasStaff = lists.HasStaff(s), ranks = (s.Ranks?.Ranks ?? []).Count(r => r.Id is not ("owner" or "player")),
			}),
		};
	}

	/// <summary>Reads the groups that someone sent. Returns what is wrong with them, or null.</summary>
	private static Text? Read(GroupsRequest request, SharingConfig old, ServerList servers, out Func<SharingConfig, SharingConfig> change)
	{
		change = c => c;
		var known = servers.All.Select(s => s.Game.Id).ToHashSet();
		var groups = new List<ServerGroup>();
		var next = old.NextGroup;
		if (request.Groups is { Count: > MostGroups }) return $"There can be {MostGroups} groups.";
		foreach (var group in request.Groups ?? [])
		{
			var name = SharingRules.Clean(group.Name, 41);
			if (name.Length is 0 or > 40) return $"Give each group a name of up to 40 characters.";
			if (groups.Any(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)) || string.Equals(name, old.NameOf(SharingConfig.Everywhere).ToString(), StringComparison.OrdinalIgnoreCase)) return $"There is more than one group called {name}.";

			// An ID is never used again, because staff and lists belong to it.
			var id = old.Groups.FirstOrDefault(g => g.Id == group.Id)?.Id ?? "g" + next++;
			if (groups.Any(g => g.Id == id)) return $"Each group can only be there once.";
			groups.Add(new ServerGroup(id, name, group.Shares ?? new(), [.. (group.Servers ?? []).Where(known.Contains).Distinct()]));
		}
		if (groups.SelectMany(g => g.Servers).GroupBy(s => s).Any(g => g.Count() > 1)) return $"A server can only be in one group.";
		if (old.Groups.FirstOrDefault(g => groups.All(n => n.Id != g.Id) && (old.Staff.Any(s => s.Where == g.Id) || old.Ranks.Any(r => r.Where == g.Id))) is { } used)
			return $"{used.Name} still has ranks or staff of its own. Remove them first.";
		change = c => c with { All = request.All ?? new(), Computers = request.Computers ?? c.Computers, Groups = groups, NextGroup = next, OnlyReceive = [.. (request.OnlyReceive ?? []).Where(known.Contains).Distinct()] };
		return null;
	}

	private static IResult SaveGroups(GroupsRequest request, SharingStore store, SharedLists lists, Playtime playtime, ServerList servers, CurrentUser user, Database database)
	{
		if (Read(request, store.Config, servers, out var change) is { } problem) return Bad(problem);
		var before = store.Config.Groups;
		lists.Use(change, request.IsCleaning);
		foreach (var gone in before.Where(g => store.Config.Groups.All(n => n.Id != g.Id))) playtime.Forget(gone.Id);
		database.AddPanelActivity(Database.PanelItself, "panel.sharing", user.Actor, $"{user.Name} changed what servers share. {Summary(store.Config)}");
		return Results.NoContent();
	}

	private static Text Summary(SharingConfig config)
	{
		static Text Kinds(SharedKinds shares) => SharedKinds.All.Any(shares.Has) ? Text.Join(", ", SharedKinds.All.Where(shares.Has).Select(k => SharingApi.Kinds[k].Title)) : $"Nothing";
		Text everywhere = $"{config.NameOf(SharingConfig.Everywhere)}: {Kinds(config.All)}";
		var places = Text.Join("; ", config.Groups.Select(g => (Text)$"{g.Name} ({Text.Count(g.Servers.Count, "1 server", $"{g.Servers.Count} servers")}): {Kinds(g.Shares)}").Prepend(everywhere));
		if (!config.All.Bans && !config.Groups.Any(g => g.Shares.Bans)) return places;
		return $"{places}. {(config.Computers ? (Text)$"They recognise the same computers." : $"They don't recognise the same computers.")}";
	}

	// Shared ranks

	private static Text? Problem(Rank rank, string where, SharingConfig config)
	{
		if (!RankId.IsMatch(rank.Id ?? "")) return $"A rank's ID can have up to 24 small letters, digits, - and _.";
		if (rank.Id == "owner") return $"The Owner rank is the same everywhere and can't be changed.";
		if (rank.Id == "player") return $"Everyone starts as Player, and each server has its own.";
		if (SharingRules.Clean(rank.Name, 33).Length is 0 or > 32) return $"Give the rank a name of up to 32 characters.";
		if (rank.Immunity is < 1 or > 99) return $"The strength must be from 1 to 99.";
		if (rank.Permissions is not { Count: <= 200 } || rank.Permissions.Any(p => p is null || p.Length > 64)) return $"Those permissions aren't right.";
		var others = config.Ranks.Where(r => r.Rank.Id != rank.Id).ToList();
		if (others.Count >= MostRanks) return $"There can be {MostRanks} shared ranks.";
		if (rank.Inherits is not (null or "player"))
		{
			if (others.FirstOrDefault(r => r.Rank.Id == rank.Inherits) is not { } parent) return $"A shared rank can only build on Player or another shared rank.";
			if (parent.Where != SharingConfig.Everywhere && parent.Where != where) return $"{parent.Rank.Name} doesn't count everywhere that this rank does.";
			if (parent.Rank.Immunity >= rank.Immunity) return $"It has to be stronger than {parent.Rank.Name}, which it builds on.";
		}
		if (others.FirstOrDefault(r => r.Rank.Inherits == rank.Id && (r.Rank.Immunity <= rank.Immunity || (where != SharingConfig.Everywhere && r.Where != where))) is { } child)
			return $"{child.Rank.Name} builds on this rank, so it has to be stronger, and may not count anywhere that this one doesn't.";
		if (where != SharingConfig.Everywhere && config.Staff.Any(s => s.Rank == rank.Id && s.Where != where)) return $"Someone has this rank in another place. Take it from them first.";
		return null;
	}

	private static IResult SaveRank(RankRequest request, SharingStore store, CurrentUser user, Database database)
	{
		if (request.Rank is not { } rank) return Bad($"There is no rank.");
		Text? problem = null;
		var isNew = false;
		store.Change(c =>
		{
			var where = request.Where ?? SharingConfig.Everywhere;
			problem = Places(c).Contains(where) ? Problem(rank, where, c) : $"There is no such group.";
			if (problem is not null) return c;
			isNew = c.FindRank(rank.Id) is null;
			var clean = rank with { Name = SharingRules.Clean(rank.Name, 32), Permissions = [.. rank.Permissions.Distinct()] };
			return c with { Ranks = [.. c.Ranks.Where(r => r.Rank.Id != rank.Id), new SharedRank(clean, where)] };
		});
		if (problem is not null) return Bad(problem);
		var place = store.Config.NameOf(request.Where ?? SharingConfig.Everywhere);
		database.AddPanelActivity(Database.PanelItself, "panel.sharing", user.Actor, isNew ? (Text)$"{user.Name} made the shared rank {rank.Name} ({place})." : $"{user.Name} changed the shared rank {rank.Name} ({place}).");
		return Results.NoContent();
	}

	/// <summary>Starts with the ranks of one server.</summary>
	private static IResult CopyRanks(CopyRequest request, SharingStore store, ServerList servers, CurrentUser user, Database database)
	{
		if (servers.Find(request.Server)?.Game is not { Ranks: { } theirs } game) return Bad($"The panel doesn't know the ranks of that server yet.");
		Text? problem = null;
		var copied = new List<string>();
		store.Change(c =>
		{
			var where = request.Where ?? SharingConfig.Everywhere;
			if (!Places(c).Contains(where)) { problem = $"There is no such group."; return c; }
			var next = c;

			// The weakest first, because the stronger ones build on them.
			foreach (var rank in theirs.Ranks.Where(r => r.Id is not ("owner" or "player") && c.FindRank(r.Id) is null).OrderBy(r => r.Immunity))
			{
				if (Problem(rank, where, next) is { } wrong) { problem = $"{rank.Name}: {wrong}"; return c; }
				next = next with { Ranks = [.. next.Ranks, new SharedRank(rank, where)] };
				copied.Add(rank.Name);
			}
			return next;
		});
		if (problem is not null) return Bad(problem);
		if (copied.Count == 0) return Results.Conflict(new Problem($"Every rank of that server is already here."));
		database.AddPanelActivity(Database.PanelItself, "panel.sharing", user.Actor, $"{user.Name} made shared ranks from the ones of {game.DisplayName}: {string.Join(", ", copied)}.");
		return Results.NoContent();
	}

	private static IResult DeleteRank(string id, SharingStore store, CurrentUser user, Database database)
	{
		Text? problem = null;
		string? name = null;
		store.Change(c =>
		{
			name = c.Ranks.FirstOrDefault(r => r.Rank.Id == id)?.Rank.Name;
			problem = name is null ? (Text)$"There is no such rank." : c.Staff.Any(s => s.Rank == id) ? $"Someone still has this rank. Give them another one first."
				: c.Ranks.FirstOrDefault(r => r.Rank.Inherits == id) is { } child ? (Text)$"{child.Rank.Name} builds on this rank." : null;
			return problem is not null ? c : c with { Ranks = [.. c.Ranks.Where(r => r.Rank.Id != id)] };
		});
		if (problem is not null) return Results.Conflict(new Problem(problem));
		database.AddPanelActivity(Database.PanelItself, "panel.sharing", user.Actor, $"{user.Name} deleted the shared rank {name}. Servers with a rank of their own by that ID use that again.");
		return Results.NoContent();
	}

	// Shared staff

	/// <summary>The shared ranks that someone may give in a place.</summary>
	private static IEnumerable<Rank> MayGive(string where, CurrentUser user, SharingConfig config)
	{
		var rights = In(where, user, config);
		if (!rights.Can("boxkeeper.ranks")) return [];
		return config.Ranks.Where(r => r.Where == SharingConfig.Everywhere || r.Where == where).Select(r => r.Rank).Append(SharingConfig.Owner)
			.Where(r => rights.IsOwner || (r.Immunity < rights.Strength && config.PermissionsOf(r).All(rights.Can))).OrderByDescending(r => r.Immunity);
	}

	private static IResult Staff(CurrentUser user, SharingStore store)
	{
		var config = store.Config;
		var places = Places(config).Select(p => new { id = p, name = config.NameOf(p), ranks = MayGive(p, user, config).Select(r => new { r.Id, r.Name }).ToList() }).Where(p => p.ranks.Count > 0).ToList();
		if (places.Count == 0 && !user.IsPanelOwner) return Forbidden($"Your rank doesn't allow that.");
		var visible = places.Select(p => p.id).ToHashSet();
		return Results.Ok(new
		{
			places,
			staff = config.Staff.Where(s => user.IsPanelOwner || visible.Contains(s.Where)).Select(s => new
			{
				s.SteamId, s.Name, s.Rank, rankName = config.FindRank(s.Rank)?.Name ?? s.Rank, strength = config.FindRank(s.Rank)?.Immunity ?? 0, s.Where, whereName = config.NameOf(s.Where), s.Until, s.By, s.At,
				canChange = WhyNotChange(s.SteamId, s.Where, user, config) is null,
			}).OrderByDescending(s => s.strength).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
		});
	}

	/// <summary>Why this person can't change what rank someone has in a place, or null.</summary>
	private static Text? WhyNotChange(string steamId, string where, CurrentUser user, SharingConfig config)
	{
		var rights = In(where, user, config);
		if (!rights.Can("boxkeeper.ranks")) return $"Your shared rank doesn't allow that.";
		return !rights.IsOwner && (config.RankIn(where, steamId, Now())?.Immunity ?? 0) >= rights.Strength ? (Text)$"Their rank is the same as yours or higher." : null;
	}

	private static IResult GiveRank(StaffRequest request, CurrentUser user, SharingStore store, Database database)
	{
		var id = request.SteamId?.Trim();
		if (!SharingRules.IsSteamId(id)) return Bad($"That isn't a valid Steam ID. It has 17 digits and starts with 7656119 or 7656120.");
		if (request.Minutes is < 0 or > MostMinutes) return Bad($"That isn't a valid length.");
		var where = request.Where ?? SharingConfig.Everywhere;
		Text? problem = null;
		var name = SharingRules.Clean(request.Name, 64) is { Length: > 0 } given ? given : store.Config.Staff.FirstOrDefault(s => s.SteamId == id)?.Name ?? id!;
		var until = request.Minutes is null or 0 ? 0 : Now() + (request.Minutes.Value * 60);
		var config = store.Change(c =>
		{
			problem = !Places(c).Contains(where) ? $"There is no such group." : WhyNotChange(id!, where, user, c)
				?? (MayGive(where, user, c).All(r => r.Id != request.Rank) ? (Text)$"You can only give shared ranks that are weaker than yours, and that count there." : null);
			var others = c.Staff.Where(s => (s.SteamId, s.Where) != (id, where)).ToList();
			if (problem is null && others.Count >= MostStaff) problem = $"There can be {MostStaff} people on the shared staff list.";
			return problem is not null ? c : c with { Staff = [.. others, new SharedStaff(id!, name, request.Rank!, where, until, user.Actor, Now())] };
		});
		if (problem is not null) return Forbidden(problem);
		database.AddPanelActivity(Database.PanelItself, "shared.staff", user.Actor, $"{user.Name} made {name} {config.FindRank(request.Rank!)!.Name} ({config.NameOf(where)}).", id, name);
		return Results.NoContent();
	}

	private static IResult TakeRank(string where, string steamId, CurrentUser user, SharingStore store, Database database)
	{
		Text? problem = null;
		string? name = null;
		var config = store.Change(c =>
		{
			problem = WhyNotChange(steamId, where, user, c);
			name = c.Staff.FirstOrDefault(s => (s.SteamId, s.Where) == (steamId, where))?.Name;
			return problem is not null || name is null ? c : c with { Staff = [.. c.Staff.Where(s => (s.SteamId, s.Where) != (steamId, where))] };
		});
		if (problem is not null) return Forbidden(problem);
		if (name is not null) database.AddPanelActivity(Database.PanelItself, "shared.staff", user.Actor, $"{user.Name} took {name}'s shared rank away ({config.NameOf(where)}).", steamId, name);
		return Results.NoContent();
	}

	// Shared bans, gags and mutes

	/// <param name="Give">The permission to give one, and <paramref name="Lift"/> the one to end it.</param>
	/// <param name="One">What the history calls one.</param>
	/// <param name="Group">The Discord messages that it belongs to.</param>
	private sealed record Kind(string Give, string Lift, string One, string Group, Text Title, Func<string, string, Text> Given, Func<string, string, Text> Changed, Func<string, string, Text> Lifted);

	private static readonly Dictionary<string, Kind> Kinds = new()
	{
		["bans"] = new("boxkeeper.ban", "boxkeeper.unban", "ban", "bans", $"Bans", (by, who) => $"{by} banned {who}.", (by, who) => $"{by} changed {who}'s ban.", (by, who) => $"{by} unbanned {who}."),
		["gags"] = new("boxkeeper.gag", "boxkeeper.gag", "gag", "punishments", $"Gags", (by, who) => $"{by} gagged {who}.", (by, who) => $"{by} changed {who}'s gag.", (by, who) => $"{by} ungagged {who}."),
		["mutes"] = new("boxkeeper.mute", "boxkeeper.mute", "mute", "punishments", $"Voice mutes", (by, who) => $"{by} muted {who}.", (by, who) => $"{by} changed {who}'s mute.", (by, who) => $"{by} unmuted {who}."),
	};

	private static bool MaySee(string pool, CurrentUser user, SharingConfig config) => In(pool, user, config).Can("panel.access");

	/// <summary>The lists that this person can open, and what they may do there.</summary>
	private static IResult Pools(CurrentUser user, SharingStore store, ServerList servers)
	{
		var config = store.Config;
		return Results.Ok(new
		{
			canGiveRanks = user.IsPanelOwner || Places(config).Any(p => MayGive(p, user, config).Any()),
			lists = Places(config).Where(p => MaySee(p, user, config)).SelectMany(p => SharedKinds.All.Where(k => config.HasList(p, k)).Select(k => new
			{
				pool = p, kind = k, name = config.NameOf(p),
				servers = Servers(p, k, servers, config).Select(s => s.DisplayName),
				canGive = In(p, user, config).Can(Kinds[k].Give), canLift = In(p, user, config).Can(Kinds[k].Lift), longest = k == "bans" ? LongestBan(p, In(p, user, config), servers, config) : null,
			})),
		});
	}

	private static IEnumerable<GameServer> Servers(string pool, string kind, ServerList servers, SharingConfig config) => servers.All.Select(s => s.Game).Where(s => config.PoolOf(s.Id, kind) == pool);

	/// <summary>The longest ban that someone may give in a place, in minutes: the shortest limit for their rank among those servers. Null for no limit.</summary>
	private static long? LongestBan(string pool, Rights rights, ServerList servers, SharingConfig config)
	{
		if (rights.IsOwner || rights.Rank is not { } rank) return null;
		var limits = Servers(pool, "bans", servers, config).Select(s => s.Settings?.Limits.TryGetValue("ban." + rank.Id, out var limit) == true ? limit : (long?)null).Where(l => l is >= 0).ToList();
		return limits.Count == 0 ? null : limits.Min();
	}

	private static IResult Entries(string pool, string kind, CurrentUser user, SharingStore store, SharedLists lists)
	{
		if (!Kinds.ContainsKey(kind) || !store.Config.HasList(pool, kind) || !MaySee(pool, user, store.Config)) return NotThere();
		return Results.Ok(lists.Entries(pool, kind).Select(e => new { e.Entry.SteamId, e.Entry.Name, e.Entry.Reason, e.Entry.By, e.Entry.At, e.Entry.Until, e.Entry.Number, e.Entry.From, e.MissingOn }));
	}

	private static IResult Give(string pool, string kind, PunishRequest request, CurrentUser user, SharingStore store, SharedLists lists, ServerList servers, Discord discord, Database database)
	{
		var id = request.SteamId?.Trim();
		if (!SharingRules.IsSteamId(id)) return Bad($"That isn't a valid Steam ID. It has 17 digits and starts with 7656119 or 7656120.");
		if (request.Minutes is null) return Bad($"Choose how long it lasts.");
		return Act(pool, kind, id!, request, Deed.Give, user, store, lists, servers, discord, database);
	}

	private static IResult Edit(string pool, string kind, string steamId, PunishRequest request, CurrentUser user, SharingStore store, SharedLists lists, ServerList servers, Discord discord, Database database) =>
		Act(pool, kind, steamId, request, Deed.Edit, user, store, lists, servers, discord, database);

	private static IResult Lift(string pool, string kind, string steamId, CurrentUser user, SharingStore store, SharedLists lists, ServerList servers, Discord discord, Database database) =>
		Act(pool, kind, steamId, new PunishRequest(steamId, null, null, null), Deed.Lift, user, store, lists, servers, discord, database);

	internal enum Deed { Give, Edit, Lift }

	/// <summary>Gives, changes or lifts one for all servers of a list, if this person may do that. Anything but a 200 means that nothing happened.</summary>
	internal static IResult Act(string pool, string kind, string steamId, PunishRequest request, Deed deed, CurrentUser user, SharingStore store, SharedLists lists, ServerList servers, Discord discord, Database database)
	{
		var config = store.Config;
		if (!Kinds.TryGetValue(kind, out var words) || !config.HasList(pool, kind) || !MaySee(pool, user, config)) return NotThere();
		var rights = In(pool, user, config);
		if (!rights.Can(deed == Deed.Lift ? words.Lift : words.Give)) return Forbidden($"Your shared rank doesn't allow that.");
		if (request.Minutes is < 0 or > MostMinutes) return Bad($"That isn't a valid length.");
		if (deed != Deed.Lift && !rights.IsOwner && WhyProtected(steamId, pool, rights, user, config) is { } why) return Forbidden(why);

		var longest = kind == "bans" ? LongestBan(pool, rights, servers, config) : null;
		Text sentence = $"";
		Text? problem = null;
		var isGone = false;
		var isNew = false;
		lists.Act(pool, kind, steamId, user.Actor, rights.IsOwner, there =>
		{
			var old = there?.Entry;
			isGone = old is null && deed != Deed.Give;
			if (isGone) return null;
			if (deed == Deed.Lift)
			{
				sentence = words.Lifted(user.Name, old!.Name);
				return null;
			}

			var isEdit = old is not null;
			isNew = !isEdit;
			var at = old?.At ?? Now();

			// As on the servers, a changed length counts from when it was given.
			var until = request.Minutes switch { null => old!.Until, 0 => 0, { } minutes => (deed == Deed.Edit ? at : Now()) + (minutes * 60) };
			var reason = SharingRules.Clean(request.Reason, LongestText) is { Length: > 0 } given ? given : old?.Reason ?? ((Text)$"No reason given").In(database.Language);
			var isShorter = isEdit && until != 0 && (old!.Until == 0 || until < old.Until);
			if (longest is { } most && request.Minutes is { } wanted && (wanted == 0 || wanted > most) && !(isShorter && rights.Can(words.Lift))) problem = $"Your rank can ban for up to {Length(most)}.";
			else if (kind == "bans" && isShorter && !rights.Can(words.Lift)) problem = $"Your rank can't make a ban shorter.";
			if (problem is not null) return old;

			var name = SharingRules.Clean(request.Name, 64) is { Length: > 0 } called ? called : old?.Name ?? NameOf(steamId, servers) ?? steamId;
			var ends = until == 0 ? (Text)$"It is permanent." : $"It ends on {DateTimeOffset.FromUnixTimeSeconds(until):yyyy-MM-dd HH:mm} UTC.";
			sentence = (isEdit ? words.Changed : words.Given)(user.Name, name) + ends + $"Reason: {reason}";
			return isEdit ? old! with { Reason = reason, Until = until } : new Punishment(steamId, name, reason, user.Actor, at, until);
		}, () => problem is null);
		if (problem is not null) return Forbidden(problem);
		if (isGone) return Results.Conflict(new Problem($"That player isn't on this list any more."));

		var where = config.NameOf(pool);
		database.AddPanelActivity(Database.PanelItself, "shared." + (isNew ? words.One : kind), user.Actor, $"{sentence} ({where})", steamId, NameOf(steamId, servers));
		discord.Tell(Servers(pool, kind, servers, config), where, words.Group, sentence);
		return Results.Ok(new Problem(sentence));
	}

	private static string? NameOf(string steamId, ServerList servers) => servers.All.Select(s => s.Game.KnownName(steamId)).FirstOrDefault(n => n is not null);

	/// <summary>Why this person can't punish someone in a place, or null. Each server looks at its own staff as well.</summary>
	private static Text? WhyProtected(string steamId, string pool, Rights rights, CurrentUser user, SharingConfig config) =>
		user.IsOwner(steamId) ? (Text)$"They own the panel." : (config.RankIn(pool, steamId, Now())?.Immunity ?? 0) is > 0 and var theirs && theirs >= rights.Strength ? (Text)$"Their rank is the same as yours or higher." : null;

	private static Text Length(long minutes) =>
		minutes % 1440 == 0 ? Text.Count(minutes / 1440, "1 day", $"{minutes / 1440} days")
		: minutes % 60 == 0 ? Text.Count(minutes / 60, "1 hour", $"{minutes / 60} hours")
		: Text.Count(minutes, "1 minute", $"{minutes} minutes");
}
