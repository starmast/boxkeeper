using System.Collections.Concurrent;
using System.Diagnostics;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Servers;

/// <summary>What sharing would change on one server.</summary>
/// <param name="Gets">How many it would get from others.</param>
/// <param name="Gives">How many of its own the others would get.</param>
/// <param name="Changes">How many would last longer, or have another reason.</param>
/// <param name="Loses">How many would end there.</param>
public sealed record SharingEffect(string Server, string Kind, int Gets, int Gives, int Changes, int Loses);

/// <summary>Keeps the bans, gags, mutes, ranks and staff that servers share the same on all of them.</summary>
public sealed class SharedLists(ServerList servers, SharingStore store, SharedComputers computers, Playtime playtime, Database database, Patience patience, ILogger<SharedLists> logger) : BackgroundService
{
	/// <summary>How many changes go into one message. The addon does each message in one go, and the game waits for that.</summary>
	private const int AtOnce = 100;

	/// <summary>How often to send the same list again at the normal pace. After that something is wrong, and it gets slower.</summary>
	private const int QuickTries = 5;

	/// <summary>Where a punishment is from when it was given on the page for all servers. The addon and the pages know this word, and say it in their language.</summary>
	private const string ThePanel = "the panel";

	private static readonly Actor Self = new("console", null, "Boxkeeper");

	private readonly Lock _lock = new();
	private readonly SemaphoreSlim _wake = new(0, 1);
	private Dictionary<(string Pool, string Kind), Dictionary<string, SharedEntry>> _shared = database.Shared();
	private Dictionary<(string Server, string Kind), Dictionary<string, long>> _seen = database.SharedSeen();

	/// <summary>Whether something couldn't be saved, so that these two may not be what is in the database.</summary>
	private bool _isUnsaved;

	/// <summary>What was last sent, by server and list: the edition of the list it was for, when, and how often in a row.</summary>
	private readonly ConcurrentDictionary<(string Server, string Kind), (long Rev, long At, int Tries)> _sent = new();

	/// <summary>Servers that something is being sent to.</summary>
	private readonly ConcurrentDictionary<string, Task> _sending = new();

	/// <summary>Servers that are about to be removed from the panel.</summary>
	private readonly ConcurrentDictionary<string, bool> _leaving = new();

	/// <summary>How many changes each server still has to get.</summary>
	private readonly ConcurrentDictionary<(string Server, string Kind), int> _open = new();

	/// <summary>Raised when a shared list or what servers have of it changed.</summary>
	public event Action? Changed;

	private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	private void Wake()
	{
		try { _wake.Release(); }
		catch (SemaphoreFullException) { } // Already awake.
	}

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		store.Changed += Wake;
		playtime.Changed += Wake;
		try
		{
			while (true)
			{
				try { Step(stoppingToken); }
				catch (DatabaseException) { } // It all waits until the database is back.
				catch (Exception e) when (!stoppingToken.IsCancellationRequested) { logger.LogError(e, "Couldn't compare what the servers share."); }
				await _wake.WaitAsync(patience.Sharing, stoppingToken);
			}
		}
		catch (OperationCanceledException) { }
		finally
		{
			store.Changed -= Wake;
			playtime.Changed -= Wake;
			await Task.WhenAll(_sending.Values);
		}
	}

	/// <summary>How many changes a server still waits for.</summary>
	public int OpenFor(string server) => _open.Where(o => o.Key.Server == server).Sum(o => o.Value);

	/// <summary>Whether a server has the newest shared ranks and staff.</summary>
	public bool HasStaff(GameServer server) => (server.Snapshot?.SharedRev ?? 0) == (store.StaffFor(server.Id)?.Rev ?? 0);

	private Member? MemberOf(GameServer server, SharingConfig config, string kind, Dictionary<string, long> seen) =>
		server.CanShare == true && server.ReadList(kind) is { } list
			? new Member(server.Id, NameOf(server), !config.OnlyReceive.Contains(server.Id), list, seen, id => server.RankOf(id)?.Immunity ?? 0, server.ClockAhead, _sending.ContainsKey(server.Id)) : null;

	private static string NameOf(GameServer server) => SharingRules.Clean(server.DisplayName, 64);

	/// <summary>Compares everything once, and starts to send what is missing somewhere.</summary>
	private void Step(CancellationToken cancel)
	{
		EndStaff();
		var all = servers.All.Select(s => s.Game).Where(s => !_leaving.ContainsKey(s.Id)).ToList();
		var parcels = all.ToDictionary(s => s.Id, _ => new List<Parcel>());
		var hasNews = false;
		var banned = new Dictionary<string, List<Punishment>>();
		SharingConfig config;
		lock (_lock)
		{
			ReadAgain();
			config = store.Config; // It doesn't change while this holds the lock, apart from the staff.
			foreach (var kind in SharedKinds.All)
			{
				foreach (var pool in config.Groups.Select(g => g.Id).Prepend(SharingConfig.Everywhere).Where(p => config.HasList(p, kind)))
				{
					var members = all.Where(s => config.PoolOf(s.Id, kind) == pool && !config.Cleaning.Contains($"{s.Id}/{kind}")).Select(s => MemberOf(s, config, kind, SeenBy(s.Id, kind))).OfType<Member>().ToList();
					if (members.Count == 0) continue;
					var shared = ListOf(pool, kind);
					var before = members.ToDictionary(m => m.Id, m => new Dictionary<string, long>(m.Seen));
					var changed = SharingRules.Collect(shared, members, Now());
					Save(pool, kind, shared, changed, members, before);
					hasNews |= changed.Count > 0;
					if (kind == "bans") banned[pool] = [.. shared.Values.Where(s => !s.IsLifted).Select(s => s.Entry)];
					foreach (var member in members) hasNews |= Pack(parcels[member.Id], member.Id, kind, member.List.Rev, SharingRules.Missing(shared, member, Now()), shared, members);
				}

				foreach (var server in all.Where(s => s.CanShare == true))
				{
					var isCleaning = config.Cleaning.Contains($"{server.Id}/{kind}");
					if ((!isCleaning && config.PoolOf(server.Id, kind) is not null) || server.ReadList(kind) is not { } list) continue;
					var changes = SharingRules.Release(list, isCleaning);
					hasNews |= Pack(parcels[server.Id], server.Id, kind, list.Rev, changes, [], []);
					if (isCleaning && changes.Count == 0) store.Change(c => c with { Cleaning = [.. c.Cleaning.Where(x => x != $"{server.Id}/{kind}")] });
				}
			}
		}

		foreach (var server in all)
		{
			if (server.Status != ServerStatus.Online || server.CanShare != true) continue;
			if (!HasStaff(server))
			{
				var staff = store.StaffFor(server.Id) ?? new RankFile(0, [], []);
				parcels[server.Id].Add(new Parcel("staff", staff.Rev, [new CommandArgs { Staff = staff }]));
			}
			else _sent.TryRemove((server.Id, "staff"), out _);
			if (computers.MessagesFor(server, all.Select(s => s.Id), config, banned) is { } messages) parcels[server.Id].Add(new Parcel("computers", messages[^1].Network!.Rev, messages));
			else _sent.TryRemove((server.Id, "computers"), out _);
			if (playtime.MessagesFor(server) is { } earned) parcels[server.Id].Add(new Parcel("earned", earned[^1].Earned!.Rev, earned));
			else _sent.TryRemove((server.Id, "earned"), out _);
			Send(server, parcels[server.Id], cancel);
		}
		if (hasNews) Changed?.Invoke();
	}

	/// <summary>
	/// Goes back to what is in the database if the last change didn't get there. Otherwise the servers could hear of something that the panel
	/// knows nothing about after its next start, such as a ban that was lifted.
	/// </summary>
	private void ReadAgain()
	{
		if (!_isUnsaved) return;
		(_shared, _seen) = (database.Shared(), database.SharedSeen());
		_isUnsaved = false;
	}

	private void SaveShared(IEnumerable<(string Pool, string Kind, string SteamId, SharedEntry? Entry)> entries, IEnumerable<(string Server, string Kind, string SteamId, long? Changed)> seen)
	{
		_isUnsaved = true;
		database.SaveShared(entries, seen);
		_isUnsaved = false;
	}

	/// <summary>Takes people off the staff list whose time is over. Their rank has stopped to count by itself.</summary>
	private void EndStaff()
	{
		bool HasEnded(SharedStaff s) => s.Until != 0 && s.Until <= Now();
		var ended = store.Config.Staff.Where(HasEnded).ToList();
		if (ended.Count == 0) return;
		var config = store.Change(c => c with { Staff = [.. c.Staff.Where(s => !HasEnded(s))] });
		foreach (var staff in ended)
			database.AddPanelActivity(Database.PanelItself, "shared.staff", null, $"{staff.Name}'s temporary rank {config.FindRank(staff.Rank)?.Name ?? staff.Rank} ({config.NameOf(staff.Where)}) ended.", staff.SteamId, staff.Name);
	}

	/// <summary>Something to send to a server.</summary>
	/// <param name="Rev">The edition of its list that this is for.</param>
	private sealed record Parcel(string Kind, long Rev, List<CommandArgs> Messages);

	/// <summary>Puts changes into messages. Returns whether the number of them is another one than before.</summary>
	private bool Pack(List<Parcel> parcels, string server, string kind, long rev, List<SharedChange> changes, Dictionary<string, SharedEntry> shared, List<Member> members)
	{
		var before = _open.GetValueOrDefault((server, kind));
		if (changes.Count == 0)
		{
			_open.TryRemove((server, kind), out _);
			_sent.TryRemove((server, kind), out _);
			return before != 0;
		}
		_open[(server, kind)] = changes.Count;
		var highest = Highest(shared, members);
		parcels.Add(new Parcel(kind, rev, [.. changes.Chunk(AtOnce).Select(c => new CommandArgs(Number: highest) { List = kind, Changes = [.. c] })]));
		return before != changes.Count;
	}

	/// <summary>The highest number that any of these servers has seen. A change that comes after it gets a higher one.</summary>
	private static long Highest(Dictionary<string, SharedEntry> shared, IEnumerable<Member> members) =>
		shared.Values.Select(s => s.Changed).Concat(members.Select(m => m.List.Last)).Where(n => n < Now() + (3650 * 86400L)).DefaultIfEmpty(0).Max();

	/// <summary>Sends everything to one server, one message after the other. A slow server doesn't hold up the others.</summary>
	private void Send(GameServer server, List<Parcel> parcels, CancellationToken cancel)
	{
		if (_sending.ContainsKey(server.Id)) return;
		var due = parcels.Where(p => IsDue(server.Id, p)).ToList();
		if (due.Count == 0) return;
		_sending[server.Id] = Task.Run(async () =>
		{
			try
			{
				foreach (var parcel in due)
				{
					var tries = _sent.GetValueOrDefault((server.Id, parcel.Kind)).Tries;
					_sent[(server.Id, parcel.Kind)] = (parcel.Rev, Stopwatch.GetTimestamp(), tries + 1);
					foreach (var message in parcel.Messages)
					{
						var type = parcel.Kind switch { "computers" => "shared.computers", "staff" => "shared.staff", "earned" => "rank.earned", _ => "shared.punishments" };
						var outcome = await server.SendAsync(Self, type, message, cancel);
						if (outcome.Status != "done") { logger.LogDebug("{Server} didn't take over the shared {Kind}: {Answer}", server.Id, parcel.Kind, outcome.Message); break; }
						if (message.Changes is { } changes && outcome.Count == changes.Count) Confirm(server.Id, parcel.Kind, changes);
					}
				}
			}
			catch (Exception e) when (e is OperationCanceledException or DatabaseException) { }
			catch (Exception e) { logger.LogError(e, "Couldn't send {Server} what it shares.", server.Id); }
			finally
			{
				_sending.TryRemove(server.Id, out _);
				Wake();
			}
		}, CancellationToken.None);
	}

	/// <summary>Whether to send something now. The same thing isn't sent again until the server's list shows whether it arrived.</summary>
	private bool IsDue(string server, Parcel parcel)
	{
		if (!_sent.TryGetValue((server, parcel.Kind), out var last)) return true;
		var wait = patience.SharingAgain * Math.Pow(2, Math.Clamp(last.Tries - QuickTries, 0, 6));
		return (last.Rev != parcel.Rev && last.Tries < QuickTries) || Stopwatch.GetElapsedTime(last.At) >= wait;
	}

	/// <summary>Remembers what a server has now, before anyone there can change it again.</summary>
	private void Confirm(string server, string kind, List<SharedChange> changes)
	{
		lock (_lock)
		{
			// Unless it has left in the meantime.
			if (store.Config.PoolOf(server, kind) is null) return;
			ReadAgain();
			var seen = SeenBy(server, kind);
			foreach (var change in changes.Where(c => c.Entry is not null)) seen[change.SteamId] = change.Entry!.Changed;
			SaveShared([], changes.Where(c => c.Entry is not null).Select(c => (server, kind, c.SteamId, (long?)c.Entry!.Changed)));
		}
	}

	private Dictionary<string, SharedEntry> ListOf(string pool, string kind) => _shared.TryGetValue((pool, kind), out var list) ? list : _shared[(pool, kind)] = [];

	private Dictionary<string, long> SeenBy(string server, string kind) => _seen.TryGetValue((server, kind), out var seen) ? seen : _seen[(server, kind)] = [];

	private void Save(string pool, string kind, Dictionary<string, SharedEntry> shared, HashSet<string> changed, List<Member> members, Dictionary<string, Dictionary<string, long>> before)
	{
		var seen = new List<(string, string, string, long?)>();
		foreach (var member in members)
		{
			foreach (var id in member.Seen.Keys.Where(id => !shared.ContainsKey(id)).ToList()) member.Seen.Remove(id);
			var old = before[member.Id];
			seen.AddRange(member.Seen.Where(s => old.GetValueOrDefault(s.Key) != s.Value).Select(s => (member.Id, kind, s.Key, (long?)s.Value)));
			seen.AddRange(old.Keys.Where(id => !member.Seen.ContainsKey(id)).Select(id => (member.Id, kind, id, (long?)null)));
		}
		if (changed.Count + seen.Count > 0) SaveShared(changed.Select(id => (pool, kind, id, shared.GetValueOrDefault(id))), seen);
	}

	// Changing who shares what

	/// <summary>Shares something else from now on.</summary>
	/// <param name="change">Changes the groups and what they share.</param>
	/// <param name="isCleaning">Take away what servers got from others that they no longer share with.</param>
	public void Use(Func<SharingConfig, SharingConfig> change, bool isCleaning)
	{
		lock (_lock)
		{
			ReadAgain();
			var before = store.Config;

			// A server that comes to a list starts from the beginning, also when it was there before.
			List<(string Server, string Kind)> Moved(SharingConfig after) =>
				[.. servers.All.SelectMany(s => SharedKinds.All.Where(k => before.PoolOf(s.Game.Id, k) != after.PoolOf(s.Game.Id, k)).Select(k => (s.Game.Id, k)))];

			// Nobody follows a list that isn't shared any more. If it is one day, what was lifted since then must not come back.
			List<(string Pool, string Kind)> Unused(SharingConfig after) => [.. _shared.Keys.Where(k => !after.HasList(k.Pool, k.Kind))];

			var after = store.Change(old =>
			{
				var config = change(old);
				var left = servers.All.SelectMany(s => SharedKinds.All.Where(k => old.PoolOf(s.Game.Id, k) is { } pool && pool != config.PoolOf(s.Game.Id, k)).Select(k => $"{s.Game.Id}/{k}"));
				return isCleaning ? config with { Cleaning = [.. config.Cleaning.Union(left)] } : config;
			}, (key, value, changed) => database.SetSetting(key, value, Unused(changed), Moved(changed)));

			foreach (var place in Moved(after))
			{
				_seen.Remove(place);
				_open.TryRemove(place, out _);
				_sent.TryRemove(place, out _);
			}
			foreach (var place in Unused(after)) _shared.Remove(place);
		}
		Changed?.Invoke();
	}

	/// <summary>What would happen on each server if this were shared, as far as the panel knows their lists.</summary>
	public List<SharingEffect> Preview(SharingConfig config, bool isCleaning)
	{
		var effects = new List<SharingEffect>();
		var now = Now();
		var old = store.Config;
		lock (_lock)
		{
			foreach (var kind in SharedKinds.All)
			{
				var games = servers.All.Select(s => s.Game).ToList();
				foreach (var pool in games.GroupBy(s => config.PoolOf(s.Id, kind)))
				{
					var shared = pool.Key is { } key && old.HasList(key, kind) ? new Dictionary<string, SharedEntry>(ListOf(key, kind)) : [];
					var members = pool.Select(s => MemberOf(s, config, kind, old.PoolOf(s.Id, kind) == pool.Key ? new(SeenBy(s.Id, kind)) : [])).OfType<Member>().ToList();
					if (pool.Key is not null) SharingRules.Collect(shared, members, now);
					var all = members.ToDictionary(m => m.Id, m => pool.Key is null ? [] : SharingRules.Missing(shared, m, now));
					foreach (var member in members)
					{
						var isLeaving = old.PoolOf(member.Id, kind) is { } was && was != pool.Key;
						var here = member.List.Entries.Where(e => SharingRules.IsSteamId(e.SteamId)).GroupBy(e => e.SteamId).ToDictionary(g => g.Key, g => g.Last());
						var loses = isLeaving && isCleaning ? here.Values.Count(e => e.From is not null) : 0;
						if (pool.Key is null) { effects.Add(new SharingEffect(member.Id, kind, 0, 0, 0, loses)); continue; }
						var changes = all[member.Id];
						effects.Add(new SharingEffect(member.Id, kind,
							Gets: changes.Count(c => c.Entry is not null && c.Over == 0),
							Gives: all.Where(a => a.Key != member.Id).SelectMany(a => a.Value).Where(c => c.Entry is not null && shared.GetValueOrDefault(c.SteamId)?.Origin == member.Id).Select(c => c.SteamId).Distinct().Count(),
							Changes: changes.Count(c => c.Entry is { } entry && here.GetValueOrDefault(c.SteamId) is { } mine && (mine.Until, mine.Reason) != (entry.Until, entry.Reason)),
							Loses: loses + changes.Count(c => c.Entry is null)));
					}
				}
			}
		}
		return effects;
	}

	/// <summary>Lets go of a server that is about to be removed from the panel, so that it can change everything itself again.</summary>
	public async Task ReleaseAsync(GameServer server, CancellationToken cancel)
	{
		var id = server.Id;
		_leaving[id] = true;
		try { await LeaveAsync(server, cancel); }
		catch
		{
			_leaving.TryRemove(id, out _); // It stays after all.
			throw;
		}
	}

	private async Task LeaveAsync(GameServer server, CancellationToken cancel)
	{
		var id = server.Id;
		if (_sending.TryGetValue(id, out var sending)) await sending;
		await server.RefreshAsync(cancel); // Its lists have to be the newest, or the addon would leave them as they are.
		Use(c => c with { Groups = [.. c.Groups.Select(g => g with { Servers = [.. g.Servers.Where(s => s != id)] })], OnlyReceive = [.. c.OnlyReceive.Where(s => s != id)], Cleaning = [.. c.Cleaning.Where(x => !x.StartsWith(id + "/", StringComparison.Ordinal))] }, false);
		if (server.CanShare != true) return;
		foreach (var kind in SharedKinds.All)
			if (server.ReadList(kind) is { } list && SharingRules.Release(list, false) is { Count: > 0 } changes)
				foreach (var some in changes.Chunk(AtOnce)) await server.SendAsync(Self, "shared.punishments", new CommandArgs(Number: list.Last) { List = kind, Changes = [.. some] }, cancel);
		if (server.Snapshot?.SharedRev is > 0) await server.SendAsync(Self, "shared.staff", new CommandArgs { Staff = new RankFile(0, [], []) }, cancel);
		if (server.Snapshot?.EarnedRev is > 0) await server.SendAsync(Self, "rank.earned", new CommandArgs { Earned = new ListStep<EarnedRank>(0, 0, true, [], []) }, cancel);
		if (server.Snapshot?.ComputersRev is > 0) await server.SendAsync(Self, "shared.computers", new CommandArgs { Network = new ComputerNetwork() }, cancel);
	}

	// The page for all servers

	/// <summary>A shared list, the newest first, with the servers that don't have an entry.</summary>
	public List<(Punishment Entry, List<string> MissingOn)> Entries(string pool, string kind)
	{
		var config = store.Config;
		if (!config.HasList(pool, kind)) return [];
		lock (_lock)
		{
			var shared = ListOf(pool, kind);
			var missing = new Dictionary<string, List<string>>();
			foreach (var server in servers.All.Select(s => s.Game).Where(s => config.PoolOf(s.Id, kind) == pool))
			{
				var has = new Dictionary<string, long>();
				foreach (var entry in (server.ReadList(kind)?.Entries ?? []).Where(e => SharingRules.IsSteamId(e.SteamId))) has[entry.SteamId] = entry.Changed;
				foreach (var (id, _) in shared.Where(s => has.GetValueOrDefault(s.Key) != s.Value.Changed))
				{
					if (!missing.TryGetValue(id, out var names)) missing[id] = names = [];
					names.Add(NameOf(server));
				}
			}
			return [.. shared.Values.Where(s => !s.IsLifted && (s.Entry.Until == 0 || s.Entry.Until > Now())).OrderByDescending(s => s.Entry.At).Select(s => (s.Entry, missing.GetValueOrDefault(s.Entry.SteamId) ?? []))];
		}
	}

	public SharedEntry? Find(string pool, string kind, string steamId)
	{
		lock (_lock) return _shared.GetValueOrDefault((pool, kind))?.GetValueOrDefault(steamId) is { IsLifted: false } entry && (entry.Entry.Until == 0 || entry.Entry.Until > Now()) ? entry : null;
	}

	/// <summary>Whether what a server still has was lifted for all of them.</summary>
	public bool WasLifted(string pool, string kind, Punishment there)
	{
		lock (_lock) return _shared.GetValueOrDefault((pool, kind))?.GetValueOrDefault(there.SteamId) is { IsLifted: true } entry && entry.Changed >= there.Changed;
	}

	/// <summary>
	/// Gives, changes or lifts a punishment for all servers that share this list. Servers that are off get it when they are back.
	/// </summary>
	/// <param name="change">Gets what is there now, and returns what should be there, or null to lift it.</param>
	/// <param name="byOwner">Whether an owner of the panel gives it.</param>
	/// <param name="isAllowed">Asked after that. When it says no, nothing happens.</param>
	public void Act(string pool, string kind, string steamId, Actor by, bool byOwner, Func<SharedEntry?, Punishment?> change, Func<bool> isAllowed)
	{
		lock (_lock)
		{
			ReadAgain();
			var config = store.Config;
			if (!config.HasList(pool, kind)) throw new ProblemException($"That isn't shared there any more.");
			var shared = ListOf(pool, kind);
			var there = Find(pool, kind, steamId);
			var wanted = change(there);
			if (!isAllowed() || (wanted is null && there is null)) return;

			var members = servers.All.Where(s => config.PoolOf(s.Game.Id, kind) == pool).Select(s => MemberOf(s.Game, config, kind, [])).OfType<Member>();
			var number = Math.Max(Now(), Math.Max(Highest(shared, members), shared.GetValueOrDefault(steamId)?.Changed ?? 0) + 1);
			var entry = wanted is null
				? new SharedEntry(there!.Entry with { Changed = number, From = ThePanel }, null, IsLifted: true, LiftedBy: by)
				: new SharedEntry(wanted with { Changed = number, From = ThePanel, Locked = false }, null, ByOwner: byOwner || (there is { ByOwner: true } && there.Entry.By == wanted.By));
			SaveShared([(pool, kind, steamId, entry)], []);
			shared[steamId] = entry;
		}
		Changed?.Invoke();
		Wake();
	}
}
