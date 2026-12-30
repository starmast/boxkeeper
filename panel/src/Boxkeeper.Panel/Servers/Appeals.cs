using System.Collections.Concurrent;
using System.Text.Json;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Servers;

/// <param name="RetryDays">How long someone has to wait after an answer before they can ask again about the same ban.</param>
public sealed record AppealRules(bool IsOn = false, int RetryDays = 30);

/// <summary>What a banned player wrote, and what staff answered.</summary>
/// <param name="Place">The server that the ban counts on, or the group when several share it.</param>
/// <param name="Servers">Every server that it counted on when they wrote.</param>
/// <param name="State">"open", "lifted", "shortened", "refused", or "over" when the ban ended before anyone answered.</param>
/// <param name="By">Who answered.</param>
/// <param name="Until">When a shortened ban ends now.</param>
public sealed record Appeal(long Id, string SteamId, string Name, string Place, List<string> Servers, Punishment Ban, string Text, long At, string State = Appeal.Open,
	Actor? By = null, string? Answer = null, long? AnsweredAt = null, long? Until = null)
{
	public const string Open = "open", Lifted = "lifted", Shortened = "shortened", Refused = "refused", Over = "over";
}

/// <summary>A ban that someone has now, and where it counts.</summary>
/// <param name="Place">The server, or the group when several share it.</param>
public sealed record ActiveBan(string Place, bool IsShared, List<string> Servers, Punishment Ban);

/// <summary>Lets banned players ask for their ban to be looked at again.</summary>
public sealed class Appeals(Database database, ServerList servers, SharingStore sharing, SharedLists lists)
{
	public const int LongestText = 1000, LongestAnswer = 500, MostDays = 365;
	private const string Key = "appeals";

	private readonly Lock _lock = new();
	private readonly ConcurrentDictionary<long, bool> _answering = new();

	/// <summary>Raised when there is a new appeal or an answer.</summary>
	public event Action? Changed;

	private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	public AppealRules Rules => database.GetSetting(Key) is { } json ? JsonSerializer.Deserialize<AppealRules>(json, ProtocolJson.Options)! : new();

	public void Use(AppealRules rules)
	{
		database.SetSetting(Key, JsonSerializer.Serialize(rules, ProtocolJson.Options));
		Changed?.Invoke();
	}

	/// <summary>Someone's bans. One that several servers share is there once.</summary>
	public List<ActiveBan> BansOf(string steamId)
	{
		var config = sharing.Config;
		var all = servers.All.Select(s => s.Game).ToList();
		var found = new List<ActiveBan>();
		foreach (var server in all)
		{
			var pool = config.PoolOf(server.Id, "bans");
			if (pool is not null && found.All(b => b.Place != pool) && lists.Find(pool, "bans", steamId) is { } shared)
				found.Add(new ActiveBan(pool, true, [.. config.PoolMembers(pool, all.Select(s => s.Id))], shared.Entry));

			// A server that is off still has a ban that was lifted for all of them in the meantime.
			if (server.Bans?.Entries.FirstOrDefault(b => b.SteamId == steamId && (b.Until == 0 || b.Until > Now())) is not { } own) continue;
			if (pool is null || (found.All(b => b.Place != pool) && !lists.WasLifted(pool, "bans", own))) found.Add(new ActiveBan(server.Id, false, [server.Id], own));
		}
		return found;
	}

	/// <summary>Changing a ban doesn't change when it was given, and sharing it with others doesn't either.</summary>
	private static bool IsAbout(Appeal appeal, ActiveBan ban) => appeal.Ban.At == ban.Ban.At && appeal.Servers.Intersect(ban.Servers).Any();

	/// <summary>The bans that an appeal is about, as they are now. More than one when servers have stopped sharing it since, and none when it is over.</summary>
	public List<ActiveBan> BansFor(Appeal appeal) => [.. BansOf(appeal.SteamId).Where(b => IsAbout(appeal, b))];

	/// <summary>The latest appeal against a ban.</summary>
	public static Appeal? LatestFor(ActiveBan ban, IEnumerable<Appeal> theirs) => theirs.Where(a => IsAbout(a, ban)).MaxBy(a => a.Id);

	/// <summary>When someone can write again after this appeal, or null while nobody has answered it.</summary>
	public long? NextAfter(Appeal appeal) => appeal.AnsweredAt + (Rules.RetryDays * 86400L);

	/// <summary>Everything that someone wrote, the newest first.</summary>
	public List<Appeal> Of(string steamId)
	{
		Settle(database.Appeals(steamId: steamId, state: Appeal.Open));
		return database.Appeals(steamId: steamId);
	}

	/// <summary>The appeals that wait for an answer, the oldest first.</summary>
	public List<Appeal> Waiting()
	{
		var waiting = database.Appeals(state: Appeal.Open);
		return Settle(waiting) ? database.Appeals(state: Appeal.Open) : waiting;
	}

	public List<Appeal> Answered(long before, int count) => database.Appeals(before: before, count: count, isAnswered: true);

	public Appeal? Find(long id) => database.Appeals(id: id).FirstOrDefault();

	/// <summary>Closes the ones whose ban ended some other way. Returns whether there were any.</summary>
	private bool Settle(List<Appeal> open)
	{
		// Without its list of bans, nobody knows what counts on a server.
		var known = servers.All.Where(s => s.Game.Bans is not null).Select(s => s.Game.Id).ToHashSet();
		var there = servers.All.Select(s => s.Game.Id).ToHashSet();
		var over = open.Where(a => !_answering.ContainsKey(a.Id) && a.Servers.Where(there.Contains).All(known.Contains) && BansFor(a).Count == 0).ToList();
		foreach (var appeal in over) database.SaveAppeal(appeal with { State = Appeal.Over });
		return over.Count > 0;
	}

	/// <summary>Stores what someone wrote about one of their bans. Returns what is wrong with it, or null.</summary>
	/// <param name="place">Where the ban counts, and <paramref name="bannedAt"/> when it was given.</param>
	public Text? Write(string steamId, string? place, long? bannedAt, string? text, out Appeal? written)
	{
		written = null;
		var clean = Clean(text);
		if (clean.Length == 0) return $"Write why the ban should end.";
		if (clean.Length > LongestText) return $"That is too long. Use up to {LongestText} characters.";
		lock (_lock)
		{
			if (BansOf(steamId).FirstOrDefault(b => b.Place == place && b.Ban.At == bannedAt) is not { } ban) return $"That ban is over, or it has changed. Load the page again.";
			if (LatestFor(ban, Of(steamId)) is { } last)
			{
				if (NextAfter(last) is not { } next) return $"You have asked about this ban already. Wait for the answer.";
				if (next > Now()) return $"You had an answer about this ban. You can ask again later.";
			}
			written = database.AddAppeal(new Appeal(0, steamId, SharingRules.Clean(NameOf(steamId) ?? ban.Ban.Name, 64), ban.Place, ban.Servers, ban.Ban, clean, Now()));
		}
		Changed?.Invoke();
		return null;
	}

	private string? NameOf(string steamId) => servers.All.Select(s => s.Game.KnownName(steamId)).FirstOrDefault(n => n is not null);

	/// <summary>Keeps line breaks, but nothing else that could upset a page or a message.</summary>
	public static string Clean(string? text) =>
		string.Concat((text ?? "").ReplaceLineEndings("\n").Select(c => char.IsControl(c) && c != '\n' ? ' ' : c)).Trim();

	/// <summary>Makes sure that only one person answers an appeal. Returns false when someone else is doing so.</summary>
	public bool Begin(long id) => _answering.TryAdd(id, true);

	public void End(long id) => _answering.TryRemove(id, out _);

	public void Save(Appeal answered)
	{
		database.SaveAppeal(answered);
		Changed?.Invoke();
	}
}
