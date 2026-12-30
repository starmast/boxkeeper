using System.Text.Json;
using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Connections.Plugin;
using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Api;

/// <summary>For game servers with the optional plugin, which call the panel instead of the other way round.</summary>
public static class PluginApi
{
	private const string FileName = "BoxkeeperPlugin.Server.cs";
	private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

	public static void Map(IEndpointRouteBuilder app)
	{
		app.MapGet("/api/link", Serve).RequireRateLimiting(Security.PluginLimit);
		app.MapGet("/api/plugin", () => Results.File(typeof(PluginApi).Assembly.GetManifestResourceStream(FileName)!, "text/plain; charset=utf-8", FileName)).NeedsPanelOwner();
		app.MapPost("/api/servers/{server}/link", NewKey).NeedsPanelOwner();
	}

	private static async Task Serve(HttpContext context, ServerList servers, PluginLinks links, IHostApplicationLifetime life)
	{
		var given = context.Request.Headers.Authorization.ToString();
		given = given.StartsWith("Bearer ", StringComparison.Ordinal) ? given["Bearer ".Length..].Trim() : "";
		var server = servers.All.FirstOrDefault(s => s.Game.Config.Host is { Kind: "plugin" } host && PluginLinks.IsKey(given, host.Secret));
		var game = context.Request.Headers["X-Boxkeeper-Game"].ToString();
		if (server is null || !context.WebSockets.IsWebSocketRequest || !ServerConfig.IsIdent(game))
		{
			var (status, problem) = server is null ? (StatusCodes.Status401Unauthorized, (Text)$"This key doesn't belong to a server in this panel.") : (StatusCodes.Status400BadRequest, (Text)$"Only the Boxkeeper plugin uses this address.");
			context.Response.StatusCode = status;
			await context.Response.WriteAsJsonAsync(new Problem(problem));
			return;
		}

		using var socket = await context.WebSockets.AcceptWebSocketAsync();
		using var ending = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, life.ApplicationStopping);
		await links.ServeAsync(server.Game.Id, game, socket, ending.Token);
	}

	/// <summary>Makes the file with a new key that the owner puts on the server. The old key stops working.</summary>
	private static async Task<IResult> NewKey(string server, ServerList servers, PluginAddress address, CurrentUser user)
	{
		if (servers.Find(server) is not { } found) return Results.NotFound(new Problem($"You can't open this server."));
		if (found.Game.Config.Host is not { Kind: "plugin" } host) return Results.Conflict(new Problem($"This server doesn't use the plugin."));
		if (address.Problem is { } problem) return Results.Conflict(new Problem(problem));
		if (found.Control.Busy is not null) return Results.Conflict(new Problem($"Wait until the panel is done with this server."));

		var key = PluginLinks.NewKey();
		await servers.MoveAsync(server, host with { Secret = key });
		servers.Find(server)?.Game.Log("panel.settings", user.Actor, $"{user.Name} made a new key for the server's plugin.");
		return Results.Ok(new { file = JsonSerializer.Serialize(new { address = address.Link, key }, Readable), path = $"data/{found.Game.Config.Game.Replace('.', '/')}/boxkeeper/link.json" });
	}
}
