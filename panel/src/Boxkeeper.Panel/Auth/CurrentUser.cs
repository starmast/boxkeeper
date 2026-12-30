using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Auth;

/// <summary>
/// The person using the panel. The cookie only says who they are. What they may do is looked up on every request, so
/// removing someone's rank takes effect at once.
/// </summary>
public sealed class CurrentUser(IHttpContextAccessor accessor, ServerList servers, Owners owners, Database database)
{
	private const string Recovery = "recovery";
	private const string StampClaim = "stamp";

	private ClaimsPrincipal Principal => accessor.HttpContext!.User;

	public string? SteamId => Principal.FindFirstValue(ClaimTypes.NameIdentifier) is { } id && id != Recovery && Principal.FindFirstValue(StampClaim) == Stamp(database) ? id : null;

	/// <summary>Signed in with the recovery password, which is only valid until that password changes.</summary>
	public bool IsRecovery =>
		Principal.FindFirstValue(ClaimTypes.NameIdentifier) == Recovery
		&& database.GetSetting(Settings.Password) is { } stored
		&& Principal.FindFirstValue(StampClaim) == Stamp(database, stored);

	/// <summary>Part of every session. Changing it ends them all, and a new recovery password ends the ones that used the old one.</summary>
	private static string Stamp(Database database, string password = "") => Passwords.Stamp(password + "/" + database.GetSetting(Settings.Sessions));

	/// <summary>Signs out everyone, everywhere, except in the browser that asked for it.</summary>
	public async Task SignOutEveryoneAsync(HttpContext context)
	{
		var id = SteamId;
		database.SetSetting(Settings.Sessions, Guid.NewGuid().ToString("N"));
		if (id is not null) await SignInSteamAsync(context, database, id);
		else await SignInRecoveryAsync(context, database);
	}

	public bool IsSignedIn => IsRecovery || SteamId is not null;

	/// <summary>
	/// May change the panel itself, add servers, and choose which programs run on this computer. That never comes from a
	/// server's ranks, because whoever controls a rented server could give themselves any rank there.
	/// </summary>
	public bool IsPanelOwner => IsRecovery || (SteamId is { } id && owners.Contains(id));

	/// <summary>Whether someone else owns the panel.</summary>
	public bool IsOwner(string steamId) => owners.Contains(steamId);

	/// <summary>What someone may do on one server. The addon checks its own part of this again.</summary>
	public bool Can(GameServer server, string permission)
	{
		if (IsRecovery) return true;
		if (SteamId is not { } id) return false;
		if (permission.StartsWith("panel.", StringComparison.Ordinal) && IsPanelOwner) return true;
		var allowed = server.PermissionsOf(id);
		return allowed.Contains("*") || allowed.Contains(permission);
	}

	public bool CanUsePanel => IsPanelOwner || (SteamId is { } id && IsStaff(id));

	/// <summary>Whether someone owns the panel, or may open a server in it.</summary>
	public bool IsStaff(string steamId) => owners.Contains(steamId) || servers.All.Any(s => s.Game.PermissionsOf(steamId) is var allowed && (allowed.Contains("*") || allowed.Contains("panel.access")));

	public string Name => IsRecovery
		? "Recovery sign-in"
		: owners.NameOf(SteamId!) ?? servers.All.Select(s => s.Game.KnownName(SteamId!)).FirstOrDefault(n => n is not null) ?? SteamId!;

	public Actor Actor => IsRecovery ? new Actor("console", null, Name) : new Actor("user", SteamId, Name);

	public static Task SignInRecoveryAsync(HttpContext context, Database database) =>
		SignInAsync(context, new Claim(ClaimTypes.NameIdentifier, Recovery), new Claim(StampClaim, Stamp(database, database.GetSetting(Settings.Password)!)));

	public static Task SignInSteamAsync(HttpContext context, Database database, string steamId) =>
		SignInAsync(context, new Claim(ClaimTypes.NameIdentifier, steamId), new Claim(StampClaim, Stamp(database)));

	private static Task SignInAsync(HttpContext context, params Claim[] claims) =>
		context.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
}

public static class Settings
{
	public const string Password = "password";
	public const string Sessions = "sessions";
	public const string AccountChecks = "accounts.check";
	public const string NewAccountDays = "accounts.new-days";
	public const string Language = "language";
	public const string UpdateMode = "update.mode";
	public const string UpdateNewest = "update.newest";
	public const string UpdateCheckedAt = "update.checked-at";
	public const string UpdateProblem = "update.problem";

	/// <summary>The update that the panel is restarting for.</summary>
	public const string UpdatePending = "update.pending";
}

public sealed record PanelOwner(string SteamId, string Name);

/// <summary>The Steam accounts that own this panel.</summary>
public sealed class Owners(Database database)
{
	private const string Key = "owners";
	private readonly Lock _lock = new();

	public List<PanelOwner> All => JsonSerializer.Deserialize<List<PanelOwner>>(database.GetSetting(Key) ?? "[]", ProtocolJson.Options)!;

	public bool Contains(string steamId) => All.Any(o => o.SteamId == steamId);

	public string? NameOf(string steamId) => All.FirstOrDefault(o => o.SteamId == steamId)?.Name;

	public void Add(PanelOwner owner)
	{
		lock (_lock) Save([.. All.Where(o => o.SteamId != owner.SteamId), owner]);
	}

	public void Remove(string steamId)
	{
		lock (_lock) Save([.. All.Where(o => o.SteamId != steamId)]);
	}

	private void Save(List<PanelOwner> all) => database.SetSetting(Key, JsonSerializer.Serialize(all, ProtocolJson.Options));
}
