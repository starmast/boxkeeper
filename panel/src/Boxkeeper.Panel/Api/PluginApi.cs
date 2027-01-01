using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Api;

/// <summary>For game servers with the optional plugin, which call the panel instead of the other way round.</summary>
public static class PluginApi
{
	/// <summary>Finds out soon when the other end is gone.</summary>
	public static WebSocketOptions Sockets { get; } = new() { KeepAliveInterval = TimeSpan.FromSeconds(15), KeepAliveTimeout = TimeSpan.FromSeconds(20) };

	public static void Map(IEndpointRouteBuilder app)
	{
		app.MapGet("/api/link", Serve).RequireRateLimiting(Security.PluginLimit);
		app.MapPost("/api/servers/{server}/plugin", Download).NeedsPanelOwner();
	}

	public static async Task Serve(HttpContext context, ServerList servers, PluginLinks links, IHostApplicationLifetime life)
	{
		var given = context.Request.Headers.Authorization.ToString();
		given = given.StartsWith("Bearer ", StringComparison.Ordinal) ? given["Bearer ".Length..].Trim() : "";
		var server = servers.All.FirstOrDefault(s => PluginLinks.IsKey(given, s.Game.Config.PluginKey));
		var game = context.Request.Headers["X-Boxkeeper-Game"].ToString();
		var version = int.TryParse(context.Request.Headers["X-Boxkeeper-Plugin"], out var known) ? known : 1;
		if (server is null || !context.WebSockets.IsWebSocketRequest || !ServerConfig.IsIdent(game))
		{
			var (status, problem) = server is null ? (StatusCodes.Status401Unauthorized, (Text)$"This key doesn't belong to a server in this panel.") : (StatusCodes.Status400BadRequest, (Text)$"Only the Boxkeeper plugin uses this address.");
			context.Response.StatusCode = status;
			await context.Response.WriteAsJsonAsync(new Problem(problem));
			return;
		}

		if (links.IsPassedOver(server.Game.Id, version))
		{
			context.Response.StatusCode = StatusCodes.Status409Conflict;
			await context.Response.WriteAsJsonAsync(new Problem($"This server has a newer plugin too, and that one is connected. Remove the older one from the gamemode's code."));
			return;
		}

		using var socket = await context.WebSockets.AcceptWebSocketAsync();
		using var ending = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, life.ApplicationStopping);
		await links.ServeAsync(server.Game.Id, game, version, socket, ending.Token);
	}

	/// <summary>Packs the plugin with a new key, for a server that only the plugin reaches. Its owner unpacks it there. The old key stops working.</summary>
	private static async Task<IResult> Download(string server, ServerList servers, PluginAddress address, CurrentUser user)
	{
		if (servers.Find(server) is not { } found) return Results.NotFound(new Problem($"You can't open this server."));
		if (found.Game.Config.Host is not { Kind: "plugin" } host) return Results.Conflict(new Problem($"This server doesn't use the plugin."));
		if (address.Problem is { } problem) return Results.Conflict(new Problem(problem));
		if (found.Control.Busy is not null) return Results.Conflict(new Problem($"Wait until the panel is done with this server."));

		var key = PluginLinks.NewKey();
		await servers.MoveAsync(server, host with { Secret = key });
		servers.Find(server)?.Game.Log("panel.settings", user.Actor, $"{user.Name} made a new key for the server's plugin.");
		return Results.File(PluginInstaller.Pack(found.Game.Config.Game, address.Link!, key), "application/zip", "boxkeeper-plugin.zip");
	}
}
