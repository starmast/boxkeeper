using System.Threading.RateLimiting;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Api;

public static class Security
{
	public const string SignInLimit = "sign-in";
	public const string PluginLimit = "plugin";
	public const string AppealLimit = "appeal";
	public const string SteamLimit = "steam";
	public const string KeyLimit = "key";
	private const string Header = "X-Boxkeeper";

	/// <summary>Ten tries a minute from one address, for anything that takes a password or code.</summary>
	public static void AddSignInLimit(this IServiceCollection services) => services.AddRateLimiter(options =>
	{
		options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
		options.OnRejected = async (context, cancel) =>
		{
			if (PublicApi.IsFor(context.HttpContext)) await PublicApi.TooManyAsync(context.HttpContext, context.Lease, cancel);
			else if (context.HttpContext.Request.Path.StartsWithSegments("/api/auth")) context.HttpContext.Response.Redirect("/?notice=too-many"); // A person looks at this one.
			else await context.HttpContext.Response.WriteAsJsonAsync(new Problem($"Too many tries. Wait a minute, then try again."), cancel);
		};
		options.AddPolicy(SignInLimit, context => RateLimitPartition.GetFixedWindowLimiter(
			Caller(context),
			_ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));

		// Strangers can use these two. The panel asks Steam about each sign-in.
		foreach (var name in new[] { AppealLimit, SteamLimit })
			options.AddPolicy(name, context => RateLimitPartition.GetFixedWindowLimiter(
				Caller(context),
				_ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));

		options.AddPolicy(KeyLimit, PublicApi.Limit);

		// Its keys can't be guessed. This only keeps a broken server from calling all the time.
		options.AddPolicy(PluginLimit, context => RateLimitPartition.GetFixedWindowLimiter(
			Caller(context),
			_ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) }));
	});

	/// <summary>Who counts as one caller. Anyone with IPv6 has a whole block of addresses, so those count together.</summary>
	public static string Caller(HttpContext context)
	{
		if (context.Connection.RemoteIpAddress is not { } address) return "unknown";
		if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
		return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8)) : address.ToString();
	}

	/// <summary>Browser rules that limit what an injected script or another site could do.</summary>
	public static void UseSafeHeaders(this IApplicationBuilder app) => app.Use((context, next) =>
	{
		var headers = context.Response.Headers;
		headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
		headers.XContentTypeOptions = "nosniff";
		headers.XFrameOptions = "DENY";
		headers["Referrer-Policy"] = "same-origin";
		if (context.Request.Path.StartsWithSegments("/api")) headers.CacheControl = "no-store"; // Names, notes and settings don't belong in a browser's cache.
		return next(context);
	});

	/// <summary>
	/// Refuses changes that don't carry our header. Another site can make a browser send a form here with the person's
	/// cookie, but it can't add a header. The part for the owner's programs doesn't look at the cookie.
	/// </summary>
	public static void UseForgeryCheck(this IApplicationBuilder app) => app.Use(async (context, next) =>
	{
		var method = context.Request.Method;
		var changes = !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method);
		if (changes && !PublicApi.IsFor(context) && context.Request.Headers[Header] != "1")
		{
			context.Response.StatusCode = StatusCodes.Status403Forbidden;
			await context.Response.WriteAsJsonAsync(new Problem($"This request didn't come from the panel."));
			return;
		}
		await next(context);
	});

	/// <summary>Only lets in people whose rank on the server in the address has this permission.</summary>
	public static TBuilder Needs<TBuilder>(this TBuilder builder, string permission) where TBuilder : IEndpointConventionBuilder =>
		builder.AddEndpointFilter(async (context, next) =>
		{
			var here = Here.In(context.HttpContext);
			if (!here.User.IsSignedIn) return Results.Json(new Problem($"Sign in first."), statusCode: StatusCodes.Status401Unauthorized);

			// The same answer for a server that doesn't exist and one they can't open, so that nobody can probe for them.
			if (here.Server is null || !here.User.Can(here.Server.Game, "panel.access")) return Results.Json(new Problem($"You can't open this server."), statusCode: StatusCodes.Status404NotFound);
			if (!here.User.Can(here.Server.Game, permission)) return Results.Json(new Problem($"Your rank doesn't allow that."), statusCode: StatusCodes.Status403Forbidden);
			return await next(context);
		});

	/// <summary>
	/// Lets in everyone who may open some server. What they may do there is up to the address itself. Anyone with a Steam account can sign in, so
	/// that alone isn't enough.
	/// </summary>
	public static TBuilder NeedsAccess<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
		builder.AddEndpointFilter(async (context, next) =>
		{
			var user = context.HttpContext.RequestServices.GetRequiredService<CurrentUser>();
			if (!user.IsSignedIn) return Results.Json(new Problem($"Sign in first."), statusCode: StatusCodes.Status401Unauthorized);
			if (!user.CanUsePanel) return Results.Json(new Problem($"You can't open the panel."), statusCode: StatusCodes.Status403Forbidden);
			return await next(context);
		});

	/// <summary>Only lets in the people who own the panel.</summary>
	public static TBuilder NeedsPanelOwner<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
		builder.AddEndpointFilter(async (context, next) =>
		{
			var user = context.HttpContext.RequestServices.GetRequiredService<CurrentUser>();
			if (!user.IsSignedIn) return Results.Json(new Problem($"Sign in first."), statusCode: StatusCodes.Status401Unauthorized);
			if (!user.IsPanelOwner) return Results.Json(new Problem($"Only the panel's owner can do that."), statusCode: StatusCodes.Status403Forbidden);
			return await next(context);
		});

	/// <summary>Turns problems that are fit to show into a normal answer.</summary>
	public static void UseProblems(this IApplicationBuilder app) => app.Use(async (context, next) =>
	{
		try { await next(context); }
		catch (ProblemException e) when (!context.Response.HasStarted)
		{
			context.Response.StatusCode = StatusCodes.Status409Conflict;
			await context.Response.WriteAsJsonAsync(new Problem(e.Text));
		}
		catch (DatabaseException) when (!context.Response.HasStarted)
		{
			context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
			await context.Response.WriteAsJsonAsync(new Problem(DatabaseException.Text));
		}
	});
}

public sealed record Problem(Text Message);

/// <summary>The person asking and the server in the address. <see cref="Security.Needs"/> has checked both before an endpoint runs.</summary>
public sealed class Here
{
	public required CurrentUser User { get; init; }
	public required RunningServer Server { get; init; }

	public GameServer Game => Server.Game;
	public ServerControl Control => Server.Control;

	public static Here In(HttpContext context) => new()
	{
		User = context.RequestServices.GetRequiredService<CurrentUser>(),
		Server = context.RequestServices.GetRequiredService<ServerList>().Find(context.GetRouteValue("server") as string)!,
	};

	public static ValueTask<Here?> BindAsync(HttpContext context) => ValueTask.FromResult<Here?>(In(context));
}
