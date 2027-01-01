using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Servers;

/// <summary>Which punishments servers have in common.</summary>
public sealed record SharedKinds(bool Bans = false, bool Gags = false, bool Mutes = false)
{
	public static readonly string[] All = ["bans", "gags", "mutes"];

	public bool Has(string kind) => kind switch { "bans" => Bans, "gags" => Gags, "mutes" => Mutes, _ => false };
}

/// <summary>Servers that share more with each other than with the rest. A server is in one group at most.</summary>
public sealed record ServerGroup(string Id, string Name, SharedKinds Shares, List<string> Servers);

/// <param name="Where">"all", or the ID of a group.</param>
public sealed record SharedRank(Rank Rank, string Where);

/// <summary>Someone's rank on several servers.</summary>
/// <param name="Where">"all", or the ID of a group.</param>
public sealed record SharedStaff(string SteamId, string Name, string Rank, string Where, long Until, Actor? By, long At);

/// <summary>What the servers in this panel have in common. Nothing, until the panel's owner says so.</summary>
public sealed record SharingConfig
{
	/// <summary>Stands for all servers, where otherwise the ID of a group would be.</summary>
	public const string Everywhere = "all";

	/// <summary>This rank is the same on every server and can't be changed.</summary>
	public static readonly Rank Owner = new("owner", "Owner", 100, null, ["*"]);

	/// <summary>Goes up with every change, so that the panel can tell which servers have the newest ranks and staff.</summary>
	public long Edition { get; init; }

	public SharedKinds All { get; init; } = new();

	/// <summary>Whether servers that share their bans also tell each other which computers the banned players used.</summary>
	public bool Computers { get; init; } = true;
	public List<ServerGroup> Groups { get; init; } = [];

	/// <summary>The number for the next group.</summary>
	public int NextGroup { get; init; } = 1;

	/// <summary>Servers that get shared punishments, but whose own only count there.</summary>
	public List<string> OnlyReceive { get; init; } = [];

	/// <summary>Lists from which punishments of other servers still have to be removed, such as "s001/bans".</summary>
	public List<string> Cleaning { get; init; } = [];

	public List<SharedRank> Ranks { get; init; } = [];
	public List<SharedStaff> Staff { get; init; } = [];

	public ServerGroup? GroupOf(string server) => Groups.FirstOrDefault(g => g.Servers.Contains(server));

	public SharedKinds? KindsOf(string pool) => pool == Everywhere ? All : Groups.FirstOrDefault(g => g.Id == pool)?.Shares;

	/// <summary>Where a server's bans, gags or mutes count: "all", a group's ID, or null for only there.</summary>
	public string? PoolOf(string server, string kind) => All.Has(kind) ? Everywhere : GroupOf(server) is { } group && group.Shares.Has(kind) ? group.Id : null;

	/// <summary>Which of these servers have their bans in a place.</summary>
	public IEnumerable<string> PoolMembers(string pool, IEnumerable<string> servers) => servers.Where(s => PoolOf(s, "bans") == pool);

	/// <summary>Whether a server recognises the same computers as the others that share its bans.</summary>
	public bool KnowsComputers(string server) => Computers && PoolOf(server, "bans") is not null;

	/// <summary>Whether there is such a list. What all servers share, a group can't share again.</summary>
	public bool HasList(string pool, string kind) => pool == Everywhere ? All.Has(kind) : !All.Has(kind) && Groups.FirstOrDefault(g => g.Id == pool) is { Servers.Count: > 0 } group && group.Shares.Has(kind);

	public bool Covers(string where, string server) => where == Everywhere || GroupOf(server)?.Id == where;

	/// <summary>What a place is called.</summary>
	public Text NameOf(string where) => where == Everywhere ? $"All servers" : Text.Raw(Groups.FirstOrDefault(g => g.Id == where)?.Name ?? where);

	public Rank? FindRank(string id) => id == Owner.Id ? Owner : Ranks.FirstOrDefault(r => r.Rank.Id == id)?.Rank;

	/// <summary>Someone's strongest rank in a place. A rank that counts on all servers also counts in each group.</summary>
	public Rank? RankIn(string where, string steamId, long now) =>
		Staff.Where(s => s.SteamId == steamId && (s.Where == Everywhere || s.Where == where) && (s.Until == 0 || s.Until > now)).Select(s => FindRank(s.Rank)).OfType<Rank>().MaxBy(r => r.Immunity);

	/// <summary>Everything a shared rank may do, also through the ranks it builds on.</summary>
	public HashSet<string> PermissionsOf(Rank? rank)
	{
		var all = new HashSet<string>();
		for (var depth = 0; rank is not null && depth < 10; depth++)
		{
			all.UnionWith(rank.Permissions);
			rank = rank.Inherits is { } parent ? FindRank(parent) : null;
		}
		return all;
	}
}

/// <summary>Keeps what the servers have in common. It is only ever changed here in the panel, and never by a server.</summary>
public sealed class SharingStore
{
	private const string Key = "sharing";
	private readonly Database _database;
	private readonly Lock _lock = new();
	private readonly ConcurrentDictionary<string, (long Edition, RankFile? Staff)> _staff = new();
	private volatile SharingConfig _config;

	public SharingStore(Database database)
	{
		_database = database;
		_config = JsonSerializer.Deserialize<SharingConfig>(database.GetSetting(Key) ?? "{}", ProtocolJson.Options)!;
	}

	public SharingConfig Config => _config;

	public event Action? Changed;

	/// <summary>Changes something. Two people saving at once can't undo each other's change. Nothing happens when it returns what it got.</summary>
	/// <param name="save">Saves it, when there is more to change in the database along with it. Gets the setting, its new value and what that means.</param>
	public SharingConfig Change(Func<SharingConfig, SharingConfig> change, Action<string, string, SharingConfig>? save = null)
	{
		lock (_lock)
		{
			var changed = change(_config);
			if (ReferenceEquals(changed, _config)) return changed;

			// From the clock, so that a panel that went back to an old backup doesn't use a number twice.
			changed = changed with { Edition = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), _config.Edition + 1) };
			(save ?? ((key, value, _) => _database.SetSetting(key, value)))(Key, JsonSerializer.Serialize(changed, ProtocolJson.Options), changed);
			_config = changed;
		}
		Changed?.Invoke();
		return _config;
	}

	/// <summary>The shared ranks and staff that count on a server, or null when there are none.</summary>
	public RankFile? StaffFor(string server)
	{
		var config = _config;
		if (_staff.TryGetValue(server, out var known) && known.Edition == config.Edition) return known.Staff;
		var ranks = config.Ranks.Where(r => config.Covers(r.Where, server)).Select(r => r.Rank).ToList();
		var users = config.Staff.Where(s => config.Covers(s.Where, server)).Select(s => new RankedUser(s.SteamId, s.Name, s.Rank, s.Until)).ToList();
		var staff = ranks.Count + users.Count == 0 ? null : new RankFile(config.Edition, ranks, users);
		_staff[server] = (config.Edition, staff);
		return staff;
	}
}

/// <summary>A punishment that counts on several servers, as the panel keeps it.</summary>
/// <param name="Origin">The server it was given or last changed on, or null when that was in the panel.</param>
/// <param name="IsLifted">Someone ended it. That is remembered, so that a server that was off can't bring it back.</param>
/// <param name="ByOwner">Given by an owner of the panel, whose rank on the servers doesn't matter.</param>
public sealed record SharedEntry(Punishment Entry, string? Origin = null, bool IsLifted = false, Actor? LiftedBy = null, bool ByOwner = false)
{
	[JsonIgnore]
	public long Changed => Entry.Changed;
}

/// <summary>A server's part in a shared list.</summary>
/// <param name="Gives">Whether its own punishments count on the others.</param>
/// <param name="Seen">Which edition of each punishment it had when the panel last looked. Changes along with the comparing.</param>
/// <param name="StrengthOf">How strong someone's rank is there.</param>
/// <param name="Ahead">How many seconds its clock is ahead.</param>
/// <param name="IsWaiting">Whether it hasn't answered yet to what the panel sent. It may have that already, and someone there may have changed it since.</param>
public sealed record Member(string Id, string Name, bool Gives, PunishmentFile List, Dictionary<string, long> Seen, Func<string, int> StrengthOf, long Ahead = 0, bool IsWaiting = false);

/// <summary>
/// Compares the lists of several servers. It looks at what is there instead of passing on what happens, so nothing is lost when a server or the
/// panel was off, and nothing goes round in circles.
/// </summary>
public static class SharingRules
{
	/// <summary>How long to remember that something was lifted.</summary>
	private const long KeepLifted = 366 * 86400L;

	/// <summary>Numbers further ahead than this are nonsense. Going on from one could leave no room for the next.</summary>
	private const long FurthestAhead = 3650 * 86400L;

	private const int LongestText = 200;

	private static bool IsActive(Punishment entry, long now) => entry.Until == 0 || entry.Until > now;

	/// <summary>Whether an entry can be used. A server at a game host can write anything into its files.</summary>
	private static bool IsSound(string? steamId, long changed, long now) => changed > 0 && changed < now + FurthestAhead && IsSteamId(steamId);

	/// <summary>Whether this can be the Steam ID of a player.</summary>
	/// <remarks>Steam counts up from 76561197960265728 and has room until 76561202255233023, so the ones that start with 7656119 run out.</remarks>
	public static bool IsSteamId(string? text) =>
		text is { Length: 17 } && (text.StartsWith("7656119", StringComparison.Ordinal) || text.StartsWith("7656120", StringComparison.Ordinal)) && text.All(char.IsAsciiDigit);

	private static bool IsSame(Punishment a, Punishment b) => (a.Changed, a.Until, a.Reason) == (b.Changed, b.Until, b.Reason);

	private static bool EndsLater(Punishment a, Punishment b) => b.Until != 0 && (a.Until == 0 || a.Until > b.Until);

	/// <summary>Takes over what is new on the servers. Returns whose punishments changed.</summary>
	public static HashSet<string> Collect(Dictionary<string, SharedEntry> shared, IReadOnlyList<Member> members, long now)
	{
		var changed = new HashSet<string>();
		foreach (var (id, _) in shared.Where(s => s.Value.IsLifted ? s.Value.Changed < now - KeepLifted : !IsActive(s.Value.Entry, now)).ToList())
		{
			shared.Remove(id);
			changed.Add(id);
		}

		foreach (var member in members)
		{
			foreach (var entry in member.List.Entries.Where(e => IsSound(e.SteamId, e.Changed, now) && IsActive(e, now)))
			{
				var there = shared.GetValueOrDefault(entry.SteamId);
				if (there is { IsLifted: false } && IsSame(entry, there.Entry)) member.Seen[entry.SteamId] = entry.Changed;
				else if (!member.Gives || entry.Locked || IsUnclear(there, member)) continue;
				else if (IsNewer(entry, there, member)) Put(entry, there, member);
				else if (there is { IsLifted: false } && entry.Changed != member.Seen.GetValueOrDefault(entry.SteamId)) Outnumber(there, entry.Changed);
			}

			foreach (var lifted in (member.List.Lifted ?? []).Where(l => member.Gives && IsSound(l.SteamId, l.Changed, now)))
			{
				if (shared.GetValueOrDefault(lifted.SteamId) is not { IsLifted: false } there || lifted.Changed <= there.Changed || IsUnclear(there, member)) continue;
				if (member.Seen.GetValueOrDefault(lifted.SteamId) != there.Changed)
				{
					// The server didn't know the newest edition, so they ended another one, and this one is still to come there.
					Outnumber(there, lifted.Changed);
					continue;
				}
				shared[lifted.SteamId] = there with { Entry = there.Entry with { Changed = lifted.Changed, From = member.Name }, Origin = member.Id, IsLifted = true, LiftedBy = lifted.By };
				member.Seen[lifted.SteamId] = lifted.Changed;
				changed.Add(lifted.SteamId);
			}
		}
		return changed;

		// The shared one wins over something with a higher number. It gets a higher one itself, or else that would look like a change that was made
		// after it, for as long as the panel only has the server's old list.
		void Outnumber(SharedEntry there, long number)
		{
			if (number < there.Changed) return;
			shared[there.Entry.SteamId] = there with { Entry = there.Entry with { Changed = number + 1 } };
			changed.Add(there.Entry.SteamId);
		}

		void Put(Punishment entry, SharedEntry? there, Member member)
		{
			var number = there is null ? entry.Changed : Math.Max(entry.Changed, there.Changed + 1);
			var clean = entry with { Name = Clean(entry.Name, 64), Reason = Clean(entry.Reason, LongestText), Changed = number, From = member.Name, Locked = false };
			shared[entry.SteamId] = new SharedEntry(clean, member.Id, ByOwner: there is { ByOwner: true } && there.Entry.By == entry.By);
			member.Seen[entry.SteamId] = entry.Changed;
			changed.Add(entry.SteamId);
		}
	}

	/// <summary>Whether only the server's answer can tell if it had the shared one when someone there changed or ended it.</summary>
	private static bool IsUnclear(SharedEntry? there, Member member) => member.IsWaiting && there is { IsLifted: false } && member.Seen.GetValueOrDefault(there.Entry.SteamId) != there.Changed;

	/// <summary>Whether an entry on a server should count instead of the shared one.</summary>
	private static bool IsNewer(Punishment entry, SharedEntry? there, Member member)
	{
		if (there is null) return true;
		if (there.IsLifted || entry.From is not null) return entry.Changed > there.Changed;

		var seen = member.Seen.GetValueOrDefault(entry.SteamId);
		if (seen == entry.Changed) return false; // It only hasn't got the newest one yet.
		if (seen == there.Changed) return entry.Changed > there.Changed; // Someone changed it there. If the number is lower, the server went back to a backup.

		// Whoever gave it didn't know about the other one, so nobody decided to make that shorter.
		return EndsLater(entry, there.Entry);
	}

	/// <summary>What a server has to change to have the same as the others.</summary>
	public static List<SharedChange> Missing(Dictionary<string, SharedEntry> shared, Member member, long now)
	{
		var here = new Dictionary<string, Punishment>();
		foreach (var entry in member.List.Entries.Where(e => IsSteamId(e.SteamId))) here[entry.SteamId] = entry;
		var changes = new List<SharedChange>();
		foreach (var (id, there) in shared)
		{
			var saved = here.GetValueOrDefault(id);
			var over = saved?.Changed ?? 0;
			var entry = saved is not null && IsActive(saved, now) ? saved : null;
			if (there.IsLifted)
			{
				// What a server that only receives gave itself is its own business.
				if (entry is not null && (member.Gives || entry.Locked || entry.From is not null)) changes.Add(new SharedChange(id, over, null, there.LiftedBy, there.Origin == member.Id ? null : there.Entry.From));
				continue;
			}

			// By the server's clock it may be over already. It would be sent again and again.
			if (there.Entry.Until != 0 && there.Entry.Until <= now + Math.Max(0, member.Ahead) + 60) continue;
			var wanted = there.Entry with { From = there.Origin == member.Id ? null : there.Entry.From, Locked = !member.Gives };
			var isSame = entry is not null && IsSame(entry, wanted);
			if (isSame && entry!.Locked == wanted.Locked) continue;
			if (!isSame && !member.Gives && entry is { From: null, Locked: false } && !EndsLater(wanted, entry)) continue;
			if (!isSame && IsProtected(there, member)) continue;
			changes.Add(new SharedChange(id, over, wanted));
		}
		return changes;
	}

	/// <summary>Whether the player is staff there, and too strong for whoever punished them on another server.</summary>
	public static bool IsProtected(SharedEntry shared, Member member)
	{
		if (shared.ByOwner || shared.Origin == member.Id) return false;
		var strength = member.StrengthOf(shared.Entry.SteamId);
		return strength > 0 && !(shared.Entry.By is { Kind: "user", SteamId: { } by } && member.StrengthOf(by) > strength);
	}

	/// <summary>What has to change on a server that no longer shares this list, so that it can go on alone.</summary>
	/// <param name="isCleaning">Also take away what came from other servers.</param>
	public static List<SharedChange> Release(PunishmentFile list, bool isCleaning) =>
	[
		.. list.Entries.Where(e => IsSteamId(e.SteamId) && (e.Locked || (isCleaning && e.From is not null)))
			.Select(e => new SharedChange(e.SteamId, e.Changed, isCleaning && e.From is not null ? null : e with { Locked = false })),
	];

	/// <summary>Text from another server, without anything that could upset a list.</summary>
	public static string Clean(string? text, int longest)
	{
		var clean = string.Concat((text ?? "").Select(c => char.IsControl(c) ? ' ' : c)).Trim();
		return clean.Length <= longest ? clean : clean[..longest];
	}
}
