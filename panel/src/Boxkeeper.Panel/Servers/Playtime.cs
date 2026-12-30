using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Servers;

/// <summary>A rank that people get for playing long enough.</summary>
/// <param name="Where">Where the hours add up and the rank counts: "all", the ID of a group, or the ID of a server.</param>
public sealed record PlaytimeRule(string Id, string Rank, int Hours, string Where);

/// <summary>Someone who gets no rank for playing, because staff said so.</summary>
/// <param name="Where">"all" or the ID of a server.</param>
public sealed record PlaytimeExclusion(string SteamId, string Name, string Where, Actor? By, long At);

public sealed record PlaytimeConfig
{
	public int NextRule { get; init; } = 1;
	public List<PlaytimeRule> Rules { get; init; } = [];
	public List<PlaytimeExclusion> Excluded { get; init; } = [];

	public bool IsExcluded(string steamId, string server) => Excluded.Any(e => e.SteamId == steamId && (e.Where == server || e.Where == SharingConfig.Everywhere));
}

/// <summary>
/// Gives out ranks for playing. The panel knows how long everyone was on each server. It works out who has which rank there and sends that list to the
/// server, so the ranks also count while the panel is off.
/// </summary>
public sealed class Playtime(Database database, ServerList servers, SharingStore sharing, Patience patience)
{
	private const string Key = "playtime";

	/// <summary>As many as the addon keeps. When there are more, those who were there last have it.</summary>
	private const int Most = 5000;

	private sealed record Known(string MadeFrom, long At, HashSet<string> Online, Dictionary<string, string> List);

	private readonly Lock _lock = new();
	private readonly ConcurrentDictionary<string, Known> _lists = new();
	private readonly ListEditions<EarnedRank> _editions = new(e => e.SteamId + e.Rank);
	private volatile PlaytimeConfig _config = JsonSerializer.Deserialize<PlaytimeConfig>(database.GetSetting(Key) ?? "{}", ProtocolJson.Options)!;

	public PlaytimeConfig Config => _config;

	/// <summary>Raised when a rule changed, or who gets no rank.</summary>
	public event Action? Changed;

	/// <summary>Changes something. Nothing happens when it returns what it got.</summary>
	public void Change(Func<PlaytimeConfig, PlaytimeConfig> change)
	{
		lock (_lock)
		{
			var changed = change(_config);
			if (ReferenceEquals(changed, _config)) return;
			database.SetSetting(Key, JsonSerializer.Serialize(changed, ProtocolJson.Options));
			_config = changed;
		}
		Changed?.Invoke();
	}

	/// <summary>Forgets a server or group that isn't there any more.</summary>
	public void Forget(string where) =>
		Change(c => c.Rules.All(r => r.Where != where) && c.Excluded.All(e => e.Where != where) ? c : c with { Rules = [.. c.Rules.Where(r => r.Where != where)], Excluded = [.. c.Excluded.Where(e => e.Where != where)] });

	/// <summary>The servers in a place.</summary>
	public IEnumerable<GameServer> In(string where) => servers.All.Select(s => s.Game).Where(s => s.Id == where || sharing.Config.Covers(where, s.Id));

	/// <summary>The rules that count on a server.</summary>
	public IEnumerable<PlaytimeRule> RulesFor(string server) => _config.Rules.Where(r => r.Where == server || sharing.Config.Covers(r.Where, server));

	// Which ranks

	/// <summary>
	/// Why playing can't be all it takes to get a rank, or null. Nobody chose these people, so it can't be a rank that lets them do what staff do, or that
	/// protects them from staff. The addon has the same rule.
	/// </summary>
	public static Text? WhyNot(string id, List<Rank> ranks)
	{
		if (id == "player") return $"Everyone starts as Player.";
		if (ranks.FirstOrDefault(r => r.Id == id) is not { } rank) return $"There is no such rank.";
		var everyones = Everything(ranks.FirstOrDefault(r => r.Id == "player"), ranks);
		bool IsStaff(Rank r) => Everything(r, ranks).Any(p => IsForStaff(p) && !everyones.Contains(p));
		if (IsStaff(rank)) return $"{rank.Name} has permissions that are meant for staff, so nobody can get it just by playing.";
		return ranks.Where(IsStaff).MinBy(r => r.Immunity) is { } weakest && weakest.Immunity <= rank.Immunity
			? (Text)$"{rank.Name} has to be weaker than {weakest.Name}, or staff couldn't act on the people who get it." : null;
	}

	private static bool IsForStaff(string permission) =>
		permission == "*" || permission.StartsWith("panel.", StringComparison.Ordinal) || (permission.StartsWith("boxkeeper.", StringComparison.Ordinal) && permission != "boxkeeper.noclip");

	private static HashSet<string> Everything(Rank? rank, List<Rank> ranks)
	{
		var all = new HashSet<string>();
		for (var depth = 0; rank is not null && depth < 10; depth++)
		{
			all.UnionWith(rank.Permissions);
			rank = rank.Inherits is { } parent ? ranks.FirstOrDefault(r => r.Id == parent) : null;
		}
		return all;
	}

	// Who has them

	/// <summary>The rank that someone has for playing on a server, as far as the panel has worked that out.</summary>
	public Rank? EarnedBy(GameServer server, string steamId) => _lists.GetValueOrDefault(server.Id)?.List.GetValueOrDefault(steamId) is { } rank ? server.FindRank(rank) : null;

	/// <summary>Someone's rank, also when they only have it for playing.</summary>
	public Rank? RankOf(GameServer server, string steamId) =>
		server.RankOf(steamId) is var rank && EarnedBy(server, steamId) is { } earned && earned.Immunity > (rank?.Immunity ?? 0) ? earned : rank;

	/// <summary>How many people have each rank for playing on a server, or null when that isn't known yet.</summary>
	public Dictionary<string, int>? Holders(string server) => _lists.GetValueOrDefault(server)?.List.Values.CountBy(r => r).ToDictionary();

	/// <summary>How many of the people who were on a server have played that long.</summary>
	public int CountFor(string server, string where, int hours) => database.Played(server, In(where).Select(s => s.Id), hours * 3600L, int.MaxValue).Count;

	/// <summary>What a server needs to have the newest list, one message after the other. Null when it has it, or can't have one.</summary>
	public List<CommandArgs>? MessagesFor(GameServer server)
	{
		if (server.Snapshot?.EarnedRev is not { } has || ListFor(server) is not { } list) return null;
		var ranks = list.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => new EarnedRank(e.Key, e.Value)).ToList();
		var rev = ranks.Count == 0 ? 0 : _editions.RevOf("", ranks);
		return has == rev ? null : _editions.MessagesFor(server.Id, has, rev, ranks, step => new CommandArgs { Earned = step });
	}

	/// <summary>
	/// Who has which rank on a server. That is worked out again now and then, and right away when someone joins or a rule changes. Null while the panel
	/// doesn't know the server's ranks.
	/// </summary>
	private Dictionary<string, string>? ListFor(GameServer server)
	{
		if (server.Ranks is not { } own) return null;
		var players = server.Status == ServerStatus.Online ? server.Snapshot?.Players ?? [] : [];
		var rules = RulesFor(server.Id).ToList();
		var places = rules.Select(r => r.Where).Distinct().ToDictionary(w => w, w => In(w).ToList());
		var madeFrom = $"{own.Rev}|{sharing.Config.Edition}|{string.Join(' ', _config.Excluded.Select(e => e.Where + e.SteamId))}|{string.Join(' ', rules.Select(r => $"{r.Id} {r.Rank} {r.Hours} {string.Join(',', places[r.Where].Select(s => s.Id))}"))}";
		if (_lists.TryGetValue(server.Id, out var known) && known.MadeFrom == madeFrom && Stopwatch.GetElapsedTime(known.At) < patience.Playtime && players.All(p => known.Online.Contains(p.SteamId))) return known.List;

		var at = Stopwatch.GetTimestamp();
		var ranks = server.AllRanks;
		var list = new Dictionary<string, string>();
		foreach (var rule in rules.Where(r => WhyNot(r.Rank, ranks) is null).OrderByDescending(r => server.FindRank(r.Rank)!.Immunity))
		{
			var needed = rule.Hours * 3600L;
			var there = places[rule.Where];
			foreach (var id in database.Played(server.Id, there.Select(s => s.Id), needed, Most)) list.TryAdd(id, rule.Rank);

			// Time that is still going on is only added up once they leave.
			var before = database.SecondsPlayed(there.Select(s => s.Id), players.Select(p => p.SteamId));
			foreach (var player in players.Where(p => before.GetValueOrDefault(p.SteamId) + there.Sum(s => PlayingFor(s, p.SteamId)) >= needed)) list.TryAdd(player.SteamId, rule.Rank);
		}
		foreach (var id in list.Keys.Where(id => _config.IsExcluded(id, server.Id)).ToList()) list.Remove(id);
		foreach (var id in list.Keys.Skip(Most).ToList()) list.Remove(id);
		_lists[server.Id] = new Known(madeFrom, at, [.. players.Select(p => p.SteamId)], list);
		return list;
	}

	/// <summary>How long someone has been on a server without leaving. Both times are from the server's clock.</summary>
	private static long PlayingFor(GameServer server, string steamId) =>
		server.Status == ServerStatus.Online && server.Snapshot is { } now && now.Players.FirstOrDefault(p => p.SteamId == steamId) is { } player ? Math.Max(0, now.At - player.JoinedAt) : 0;
}
