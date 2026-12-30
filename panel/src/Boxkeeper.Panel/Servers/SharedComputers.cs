using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Servers;

/// <summary>
/// Tells servers that share their bans which computers the banned players used, so that each of them notices someone who comes back with another account.
/// Players' games give these servers an ID that is the same on all of them. It is made with a random value of this panel, so nobody else can compare it.
/// </summary>
public sealed class SharedComputers(Database database)
{
	private const string Key = "computers";

	/// <summary>As many as the addon keeps.</summary>
	private const int Most = 5000, MostPerPlayer = 40;

	private sealed record Values(string Salt, string Secret);

	private readonly Lazy<Values> _values = new(() =>
	{
		if (database.GetSetting(Key) is { } saved) return JsonSerializer.Deserialize<Values>(saved, ProtocolJson.Options)!;
		var values = new Values(RandomNumberGenerator.GetHexString(32, lowercase: true), RandomNumberGenerator.GetHexString(32, lowercase: true));
		database.SetSetting(Key, JsonSerializer.Serialize(values, ProtocolJson.Options));
		return values;
	});

	/// <summary>The list for each group of servers, the same for those that only receive, and what it was made from.</summary>
	private readonly Dictionary<string, (string MadeFrom, List<BannedComputer> List, List<BannedComputer> Prints)> _lists = [];

	private readonly ListEditions<BannedComputer> _editions = new(c => c.Computer + c.SteamId);

	/// <summary>
	/// The servers whose word counts about who used which computer. One that only receives could claim anything about anyone, so it isn't asked.
	/// </summary>
	public static IEnumerable<string> Reporting(SharingConfig config, IEnumerable<string> servers) => servers.Where(s => config.KnowsComputers(s) && !config.OnlyReceive.Contains(s));

	/// <summary>
	/// What a server that only receives gets in place of an ID. It can compare that with its own players, but it can't put the ID of a banned player into
	/// someone else's game to make them look guilty on the other servers. The addon makes it in the same way.
	/// </summary>
	public static string PrintOf(string computer) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("print " + computer)))[..32];

	/// <summary>What a server needs to have the newest list, one message after the other. Null when it has it.</summary>
	/// <param name="all">The IDs of all servers.</param>
	/// <param name="banned">The bans that count now, by where they count.</param>
	public List<CommandArgs>? MessagesFor(GameServer server, IEnumerable<string> all, SharingConfig config, Dictionary<string, List<Punishment>> banned)
	{
		if (server.Snapshot?.ComputersRev is not { } has) return null;
		var isOff = server.About?.Settings.FirstOrDefault(s => s.Name == "computerids")?.Value == "off";
		if (!config.KnowsComputers(server.Id) || isOff) return has == 0 ? null : [new CommandArgs { Network = new ComputerNetwork() }];
		if (!banned.TryGetValue(config.PoolOf(server.Id, "bans")!, out var bans)) return null;

		var (salt, secret) = (_values.Value.Salt, config.OnlyReceive.Contains(server.Id) ? null : _values.Value.Secret);
		var (_, known, prints) = ListFor(config, config.PoolOf(server.Id, "bans")!, all, bans);
		var list = secret is null ? prints : known;
		var rev = _editions.RevOf(salt + (secret is null ? " " : "+"), list);
		return has == rev ? null : _editions.MessagesFor(server.Id, has, rev, list, step => new CommandArgs
		{
			Network = new ComputerNetwork(salt, secret, step.Rev, step.Base, step.Add, [.. step.Remove.Select(c => new BannedComputer(c.Computer, c.SteamId))]),
		});
	}

	/// <summary>The computers of everyone who is banned there, the newest bans first when there are too many.</summary>
	private (string, List<BannedComputer> List, List<BannedComputer> Prints) ListFor(SharingConfig config, string pool, IEnumerable<string> all, List<Punishment> bans)
	{
		var members = config.PoolMembers(pool, Reporting(config, all)).ToList();
		var madeFrom = $"{database.ComputersEdition}|{string.Join(' ', members)}|{ListEditions.EditionOf(string.Join(' ', bans.Select(b => b.SteamId).Order(StringComparer.Ordinal)))}";
		if (_lists.TryGetValue(pool, out var known) && known.MadeFrom == madeFrom) return known;

		var used = database.ComputersOf(members, bans.Select(b => b.SteamId)).ToLookup(c => c.SteamId);
		var list = bans.OrderByDescending(b => b.At).ThenBy(b => b.SteamId, StringComparer.Ordinal)
			.SelectMany(b => used[b.SteamId].OrderByDescending(c => c.Last).Take(MostPerPlayer).Select(c => new BannedComputer(c.Computer, b.SteamId, b.Name, c.Last)))
			.Take(Most).OrderBy(c => c.Computer, StringComparer.Ordinal).ThenBy(c => c.SteamId, StringComparer.Ordinal).ToList();
		return _lists[pool] = (madeFrom, list, [.. list.Select(c => c with { Computer = PrintOf(c.Computer) })]);
	}
}
