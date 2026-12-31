using System.Globalization;
using System.Net;
using System.Threading.Channels;
using System.Xml;
using System.Xml.Linq;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Servers;

/// <summary>What Steam shows everyone about an account.</summary>
/// <param name="MadeAt">When it was made, or null when the profile doesn't show that.</param>
/// <param name="TradeBan">Such as "Banned" or "Probation", or null.</param>
/// <param name="IsLimited">It has spent less than 5 dollars at Steam, like most accounts that were made to get around a ban.</param>
/// <param name="IsPrivate">The profile hides how old the account is.</param>
public sealed record SteamAccount(string SteamId, long CheckedAt, long? MadeAt, bool IsVacBanned, string? TradeBan, bool IsLimited, bool IsPrivate);

/// <summary>
/// Looks up the Steam accounts of people who join, and warns about new ones and ones with bans. It reads the public profile, so it needs no key.
/// </summary>
public sealed class SteamAccounts(Database database, IHttpClientFactory http, Patience patience, TimeProvider clock, ILogger<SteamAccounts> logger) : BackgroundService
{
	public const int UsualNewDays = 30;
	private const int Tries = 3;
	private const int LongestProfile = 1_000_000;

	/// <summary>Older events aren't news. They turn up when the panel catches up with a server.</summary>
	private static readonly TimeSpan News = TimeSpan.FromMinutes(10);

	private static readonly TimeSpan Remember = TimeSpan.FromDays(7);

	private readonly Channel<(GameServer Server, string SteamId, string Name)> _queue =
		Channel.CreateBounded<(GameServer, string, string)>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest });

	public bool IsOn => database.GetSetting(Settings.AccountChecks) != "off";

	/// <summary>Accounts younger than this many days count as new. 0 when none do.</summary>
	public int NewDays => int.TryParse(database.GetSetting(Settings.NewAccountDays), out var days) ? days : UsualNewDays;

	public void Use(bool isOn, int newDays)
	{
		database.SetSetting(Settings.AccountChecks, isOn ? "on" : "off");
		database.SetSetting(Settings.NewAccountDays, newDays.ToString());
	}

	/// <summary>Looks up someone who just joined.</summary>
	public void Hear(GameServer server, AddonEvent e)
	{
		// The ID becomes part of an address, and a game server can write anything there.
		if (e.Type != "player.join" || !SharingRules.IsSteamId(e.SteamId) || clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(e.At) > News || !IsOn) return;
		_queue.Writer.TryWrite((server, e.SteamId!, e.Name ?? e.SteamId!));
	}

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		try
		{
			await foreach (var (server, steamId, name) in _queue.Reader.ReadAllAsync(stoppingToken))
			{
				try { await CheckAsync(server, steamId, name, stoppingToken); }
				catch (DatabaseException) { }
				catch (Exception e) when (e is not OperationCanceledException) { logger.LogError(e, "Couldn't check a Steam account."); }
			}
		}
		catch (OperationCanceledException) { }
	}

	private async Task CheckAsync(GameServer server, string steamId, string name, CancellationToken cancel)
	{
		var account = database.Accounts([steamId]).GetValueOrDefault(steamId);
		if (account is null || clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(account.CheckedAt) > Remember)
		{
			if (await AskAsync(steamId, cancel) is { } fresh)
			{
				account = fresh;
				database.SaveAccount(fresh);
				server.Announce("server");
				server.Announce("activity");
			}
			await Task.Delay(patience.SteamProfile, cancel);
		}
		if (account is null) return;

		var concerns = Concerns(account);
		if (concerns.Count > 0 && database.Warned(server.Id, steamId, concerns.Select(c => c.Kind)))
			server.Log("player.account", null, $"{name}'s Steam account: {Text.Join(", ", concerns.Select(c => c.Text))}.", steamId, name);
	}

	/// <summary>What Steam says, or null when it doesn't answer or doesn't know.</summary>
	private async Task<SteamAccount?> AskAsync(string steamId, CancellationToken cancel)
	{
		for (var attempt = 1; ; attempt++)
		{
			string problem;
			try
			{
				using var client = http.CreateClient("steam");
				client.MaxResponseContentBufferSize = LongestProfile;
				using var response = await client.GetAsync($"https://steamcommunity.com/profiles/{steamId}?xml=1", cancel);
				if (response.IsSuccessStatusCode) return Read(steamId, await response.Content.ReadAsStringAsync(cancel), clock.GetUtcNow());
				problem = ((int)response.StatusCode).ToString();
				if (response.StatusCode != HttpStatusCode.TooManyRequests && (int)response.StatusCode < 500) attempt = Tries;
			}
			catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !cancel.IsCancellationRequested)) { problem = e.Message; }
			if (attempt >= Tries)
			{
				logger.LogWarning("Steam didn't answer about an account: {Problem}", problem);
				return null;
			}
			await Task.Delay(patience.SteamBusy, cancel);
		}
	}

	/// <summary>Reads a public profile. Returns null when there is none. Steam answers with an ordinary web page then.</summary>
	public static SteamAccount? Read(string steamId, string text, DateTimeOffset now)
	{
		XElement? profile;
		try
		{
			// Names and descriptions can hold characters that XML doesn't allow.
			var clean = string.Concat(text.Where(c => !char.IsControl(c) || c is '\n' or '\r' or '\t'));
			using var reader = XmlReader.Create(new StringReader(clean), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
			profile = XDocument.Load(reader).Root;
		}
		catch (XmlException) { return null; }
		string? Field(string name) => profile?.Element(name)?.Value.Trim() is { Length: > 0 } value ? value : null;
		if (profile?.Name != "profile" || Field("steamID64") != steamId) return null;
		return new SteamAccount(steamId, now.ToUnixTimeSeconds(), ReadDate(Field("memberSince"), now), Field("vacBanned") == "1",
			Field("tradeBanState") is { } trade and not "None" ? trade : null, Field("isLimitedAccount") == "1", Field("visibilityState") is not null and not "3");
	}

	/// <summary>Reads "September 12, 2003". A date from this year may come without the year.</summary>
	private static long? ReadDate(string? text, DateTimeOffset now)
	{
		const DateTimeStyles Utc = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
		if (DateTimeOffset.TryParseExact(text, "MMMM d, yyyy", CultureInfo.InvariantCulture, Utc, out var date)) return date.ToUnixTimeSeconds();
		foreach (var year in new[] { now.Year, now.Year - 1 })
			if (DateTimeOffset.TryParseExact($"{text}, {year}", "MMMM d, yyyy", CultureInfo.InvariantCulture, Utc, out date) && date <= now.AddDays(1)) return date.ToUnixTimeSeconds();
		return null;
	}

	/// <summary>What staff should know about an account: a word for it, how it looks in the list of players, and in the history.</summary>
	private List<(string Kind, string Chip, Text Text)> Concerns(SteamAccount account)
	{
		var all = new List<(string, string, Text)>();
		if (account.MadeAt is { } made)
		{
			var days = (int)Math.Max(0, (clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(made)).TotalDays);
			if (days < NewDays) all.Add(("new", "new account", days == 0 ? (Text)$"Made today" : Text.Count(days, "Made 1 day ago", $"Made {days} days ago")));
		}
		if (account.IsVacBanned) all.Add(("vac", "VAC ban", $"VAC ban"));
		if (account.TradeBan is not null) all.Add(("trade", "trade ban", account.TradeBan == "Banned" ? (Text)$"Trade ban" : $"Earlier trade ban"));
		return all;
	}

	/// <summary>The players, with what staff should know about their accounts among their flags.</summary>
	public IEnumerable<OnlinePlayer> Mark(IReadOnlyCollection<OnlinePlayer> players)
	{
		if (!IsOn) return players;
		var accounts = database.Accounts(players.Select(p => p.SteamId));
		return players.Select(p => accounts.TryGetValue(p.SteamId, out var account) ? p with { Flags = [.. p.Flags, .. Concerns(account).Select(c => c.Chip)] } : p);
	}

	/// <summary>What is known about one account, or null when it wasn't looked up.</summary>
	public SteamAccount? Of(string steamId) => IsOn ? database.Accounts([steamId]).GetValueOrDefault(steamId) : null;
}
