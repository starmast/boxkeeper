using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Auth;

/// <summary>A key that lets one of the owner's own programs use the panel, such as a Discord bot.</summary>
/// <param name="Hash">Stands for the secret, which is never stored.</param>
/// <param name="Start">The first characters of the secret, to tell keys apart.</param>
/// <param name="Servers">The servers that it works on, or only "all".</param>
/// <param name="May">What it may do, as in <see cref="ApiKeys.Rights"/>.</param>
/// <param name="Strength">It can act on people whose rank is weaker than this.</param>
/// <param name="LongestBan">In minutes, or 0 for any length.</param>
/// <param name="Until">When it stops working, or 0 for never.</param>
public sealed record ApiKey(string Id, string Name, string Hash, string Start, List<string> Servers, List<string> May, int Strength, long LongestBan, long Until, long At, Actor? By)
{
	public bool Covers(string server) => Servers.Contains(SharingConfig.Everywhere) || Servers.Contains(server);

	/// <summary>Its name is what the log and the players see.</summary>
	public Actor Actor => new("key", null, Name);

	/// <summary>What the addon has to know. It checks each request again.</summary>
	public KeyRights Rights => new(Strength, [.. May.Where(m => m.StartsWith("boxkeeper.", StringComparison.Ordinal))], LongestBan);
}

public sealed class ApiKeys(Database database, TimeProvider time)
{
	public const string Players = "players", Records = "records", Events = "events", Log = "log";

	/// <summary>Everything that a key can be allowed to do. The last ones are permissions that ranks have too.</summary>
	public static readonly string[] Rights = [Players, Records, Events, Log, "boxkeeper.kick", "boxkeeper.ban", "boxkeeper.unban", "boxkeeper.warn", "boxkeeper.gag", "boxkeeper.mute", "boxkeeper.announce"];

	private const string Stored = "api.keys", StoredUses = "api.used", Prefix = "bk_";
	private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

	/// <summary>How often it is written down that a key was used, in seconds.</summary>
	private const long UseStep = 60;

	private readonly Lock _lock = new();
	private volatile List<ApiKey> _all = JsonSerializer.Deserialize<List<ApiKey>>(database.GetSetting(Stored) ?? "[]", ProtocolJson.Options)!;
	private readonly ConcurrentDictionary<string, long> _uses = JsonSerializer.Deserialize<ConcurrentDictionary<string, long>>(database.GetSetting(StoredUses) ?? "{}", ProtocolJson.Options)!;

	public List<ApiKey> All => _all;

	private long Now() => time.GetUtcNow().ToUnixTimeSeconds();

	/// <summary>When a key was last used, give or take a minute. Null for never.</summary>
	public long? LastUse(string id) => _uses.TryGetValue(id, out var at) ? at : null;

	/// <summary>The key that a request came with, or null when it has none that works.</summary>
	public ApiKey? Of(HttpContext context)
	{
		const string Bearer = "Bearer ";
		var header = context.Request.Headers.Authorization.ToString();
		if (!header.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase)) return null;
		var hash = HashOf(header[Bearer.Length..].Trim());

		// Only the hashes are compared, so the time that takes says nothing about a key.
		return _all.FirstOrDefault(k => k.Hash == hash) is { } key && (key.Until == 0 || key.Until > Now()) ? key : null;
	}

	public void Use(ApiKey key)
	{
		var now = Now();
		if (_uses.TryGetValue(key.Id, out var last) && now - last < UseStep) return;
		_uses[key.Id] = now;
		lock (_lock) database.SetSetting(StoredUses, JsonSerializer.Serialize(_uses, ProtocolJson.Options));
	}

	/// <summary>Makes a key, and returns its secret. Nobody can read that again.</summary>
	public string Add(ApiKey key)
	{
		var secret = Prefix + RandomNumberGenerator.GetString(Letters, 40);
		Change(all => [.. all, key with { Id = Guid.NewGuid().ToString("N")[..12], Hash = HashOf(secret), Start = secret[..(Prefix.Length + 4)], At = Now() }]);
		return secret;
	}

	/// <summary>Changes a key, or removes it when it becomes null. Returns what it was, or null when there is no such key.</summary>
	public ApiKey? Change(string id, Func<ApiKey, ApiKey?> change)
	{
		ApiKey? old = null;
		Change(all =>
		{
			old = all.FirstOrDefault(k => k.Id == id);
			return [.. all.Select(k => k.Id == id ? change(k) : k).OfType<ApiKey>()];
		});
		if (old is not null && _all.All(k => k.Id != id)) _uses.TryRemove(id, out _);
		return old;
	}

	private void Change(Func<List<ApiKey>, List<ApiKey>> change)
	{
		lock (_lock)
		{
			var changed = change(_all);
			database.SetSetting(Stored, JsonSerializer.Serialize(changed, ProtocolJson.Options));
			_all = changed;
		}
	}

	/// <summary>The secret is long and random, so unlike a password it can't be guessed from its hash.</summary>
	private static string HashOf(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
}
