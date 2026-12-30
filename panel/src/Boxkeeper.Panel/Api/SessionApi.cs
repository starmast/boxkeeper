using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;
using Boxkeeper.Panel.Updates;

namespace Boxkeeper.Panel.Api;

/// <summary>First-time setup and signing in.</summary>
public static class SessionApi
{
	private const string SteamCookie = "boxkeeper-steam";

	public sealed record SetupCheck(string? Code);
	public sealed record SetupRequest(string? Code, string? Password);
	public sealed record LoginRequest(string? Password);

	public static void Map(IEndpointRouteBuilder app)
	{
		app.MapGet("/api/session", Session);
		app.MapPost("/api/setup/check", Check).RequireRateLimiting(Security.SignInLimit);
		app.MapPost("/api/setup", Setup).RequireRateLimiting(Security.SignInLimit);
		app.MapPost("/api/login", Login).RequireRateLimiting(Security.SignInLimit);
		app.MapPost("/api/logout", async (HttpContext context) => { await context.SignOutAsync(); return Results.NoContent(); });
		app.MapGet("/api/auth/steam", StartSteam);
		app.MapGet("/api/auth/steam/callback", FinishSteam).RequireRateLimiting(Security.SteamLimit);
	}

	private static IResult Session(CurrentUser user, Database database, Owners owners, PanelUpdates updates, Appeals appeals)
	{
		if (database.GetSetting(Settings.Password) is null) return Results.Ok(new { state = "setup" });
		if (!user.IsSignedIn) return Results.Ok(new { state = "signed-out", appeals = appeals.Rules.IsOn });
		if (!user.CanUsePanel) return Results.Ok(new { state = "no-access", steamId = user.SteamId, appeals = appeals.Rules.IsOn });
		return Results.Ok(new { state = "signed-in", recovery = user.IsRecovery, steamId = user.SteamId, name = user.Name, panelOwner = user.IsPanelOwner, hasOwner = owners.All.Count > 0,
			update = user.IsPanelOwner && updates is { IsNew: true, Mode: not "off" } ? updates.Newest!.ToString() : null });
	}

	private static IResult Check(SetupCheck request, SetupCode code, Database database)
	{
		if (database.GetSetting(Settings.Password) is not null) return Results.Conflict(new Problem($"The panel is already set up."));
		if (!code.Matches(request.Code)) return Results.BadRequest(new Problem($"That isn't the setup code shown in the Boxkeeper window."));
		return Results.NoContent();
	}

	private static async Task<IResult> Setup(SetupRequest request, SetupCode code, Database database, HttpContext context)
	{
		if (database.GetSetting(Settings.Password) is not null) return Results.Conflict(new Problem($"The panel is already set up."));
		if (!code.Matches(request.Code)) return Results.BadRequest(new Problem($"That isn't the setup code shown in the Boxkeeper window."));
		if (Passwords.Problem(request.Password) is { } problem) return Results.BadRequest(new Problem(problem));

		var stored = Passwords.Hash(request.Password!);
		database.SetSetting(Settings.Password, stored);
		database.AddPanelActivity(Database.PanelItself, "panel.setup", null, $"The panel was set up.");
		await CurrentUser.SignInRecoveryAsync(context, database);
		return Results.NoContent();
	}

	private static async Task<IResult> Login(LoginRequest request, Database database, HttpContext context)
	{
		if (database.GetSetting(Settings.Password) is not { } stored) return Results.Conflict(new Problem($"Set up the panel first."));
		if (request.Password is null || request.Password.Length > Passwords.MaxLength || !Passwords.Matches(request.Password, stored))
		{
			database.AddPanelActivity(Database.PanelItself, "panel.sign-in-failed", null, $"Wrong recovery password, from {context.Connection.RemoteIpAddress}.");
			return Results.BadRequest(new Problem($"That password isn't right."));
		}

		database.AddPanelActivity(Database.PanelItself, "panel.sign-in", null, $"Someone signed in with the recovery password, from {context.Connection.RemoteIpAddress}.");
		await CurrentUser.SignInRecoveryAsync(context, database);
		return Results.NoContent();
	}

	private static string Site(HttpRequest request) => $"{request.Scheme}://{request.Host}";

	private static string ReturnAddress(HttpRequest request, string state) => $"{Site(request)}/api/auth/steam/callback?state={state}";

	/// <summary>Sends the browser to Steam.</summary>
	/// <param name="claim">A recovery session makes that Steam account the owner.</param>
	/// <param name="appeal">Come back to the page where players appeal their ban.</param>
	private static IResult StartSteam(HttpContext context, SteamSignIn steam, CurrentUser user, bool claim = false, bool appeal = false)
	{
		if (claim && !user.IsRecovery) return Results.Redirect("/?notice=claim-needs-recovery");

		var state = RandomNumberGenerator.GetHexString(32, lowercase: true) + (claim ? "c" : appeal ? "a" : "s");
		context.Response.Cookies.Append(SteamCookie, state, new CookieOptions
		{
			HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps, MaxAge = TimeSpan.FromMinutes(10), Path = "/api/auth/steam",
		});
		return Results.Redirect(steam.RedirectUrl(Site(context.Request), ReturnAddress(context.Request, state)));
	}

	private static async Task<IResult> FinishSteam(HttpContext context, SteamSignIn steam, CurrentUser user, ServerList servers, Owners owners, Database database, Appeals appeals)
	{
		// The cookie proves this browser started the sign-in, so nobody can be tricked into using someone else's account.
		var state = context.Request.Cookies[SteamCookie];
		context.Response.Cookies.Delete(SteamCookie, new CookieOptions { Path = "/api/auth/steam" });
		if (string.IsNullOrEmpty(state) || context.Request.Query["state"] != state) return Results.Redirect("/?notice=steam-failed");

		var steamId = await steam.ConfirmAsync(context.Request.Query, ReturnAddress(context.Request, state), context.RequestAborted);
		var page = state.EndsWith('a') ? AppealApi.Page : "/";
		if (steamId is null) return Results.Redirect(page + "?notice=steam-failed");

		var name = owners.NameOf(steamId) ?? servers.All.Select(s => s.Game.KnownName(steamId)).FirstOrDefault(n => n is not null);
		if (state.EndsWith('c'))
		{
			if (!user.IsRecovery) return Results.Redirect("/?notice=claim-needs-recovery");
			owners.Add(new PanelOwner(steamId, name ?? "Owner"));
			foreach (var server in servers.All) await MakeOwnerAsync(server.Game, steamId, name, context.RequestAborted);
		}

		// Banned players sign in too, and they would soon fill the panel's log.
		if (!appeals.Rules.IsOn || user.IsStaff(steamId)) database.AddPanelActivity(Database.PanelItself, "panel.sign-in", new Actor("user", steamId, name ?? steamId), $"{name ?? steamId} signed in with Steam.");
		await CurrentUser.SignInSteamAsync(context, database, steamId);
		return Results.Redirect(page);
	}

	/// <summary>Gives a panel owner the highest rank in the game too. Happens when the server starts, if it is off.</summary>
	public static async Task<CommandOutcome> MakeOwnerAsync(GameServer server, string steamId, string? name, CancellationToken cancel)
	{
		var outcome = await server.SendAsync(new Actor("console", null, "Boxkeeper"), "rank.set", new CommandArgs(steamId, name, Rank: "owner"), cancel);
		if (outcome.Status == "done") await server.RefreshAsync(cancel);
		return outcome;
	}
}
