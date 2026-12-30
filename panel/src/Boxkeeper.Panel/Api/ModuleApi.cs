using Microsoft.AspNetCore.Mvc;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Api;

/// <summary>Optional parts of the addon. A module can do anything Boxkeeper can, so only the panel's owner can add one that didn't come with it.</summary>
public static class ModuleApi
{
	public static void Map(IEndpointRouteBuilder app)
	{
		var modules = app.MapGroup("/api/servers/{server}/modules");
		modules.MapGet("", async (Here h, CancellationToken cancel) => new { modules = await Modules.ListAsync(h.Game, cancel), canAdd = h.User.IsPanelOwner }).Needs("panel.settings");
		modules.MapPost("", Add).Needs("panel.settings").NeedsPanelOwner().WithMetadata(new RequestSizeLimitAttribute(Modules.LargestUpload));
		modules.MapPost("/{id}", TurnOn).Needs("panel.settings");
		modules.MapDelete("/{id}", Remove).Needs("panel.settings");
	}

	private static async Task<IResult> Add(HttpRequest request, Here here, CancellationToken cancel)
	{
		if (await WhyNotAsync(here, cancel) is { } problem) return problem;
		using var memory = new MemoryStream();
		var buffer = new byte[81920];
		for (int read; (read = await request.Body.ReadAsync(buffer, cancel)) > 0; memory.Write(buffer, 0, read))
			if (memory.Length + read > Modules.LargestUpload) return Results.BadRequest(new Problem($"That file is too large for a module."));
		var name = await Modules.AddAsync(here.Game, memory.ToArray(), cancel);
		return await DoneAsync(here, $"{here.User.Name} added the module {name}.", $"Added {name}.", cancel);
	}

	private static async Task<IResult> TurnOn(string id, Here here, CancellationToken cancel)
	{
		if (!Modules.IsIncluded(id)) return Results.NotFound(new Problem($"Boxkeeper has no such module."));
		if (await WhyNotAsync(here, cancel) is { } problem) return problem;
		var name = await Modules.TurnOnAsync(here.Game, id, cancel);
		return await DoneAsync(here, $"{here.User.Name} turned on the module {name}.", $"Turned on {name}.", cancel);
	}

	private static async Task<IResult> Remove(string id, Here here, CancellationToken cancel)
	{
		if (!Modules.IsIncluded(id) && !here.User.IsPanelOwner) return Results.Json(new Problem($"Only the panel's owner can remove this module, because only they can add it again."), statusCode: StatusCodes.Status403Forbidden);
		if (await Modules.RemoveAsync(here.Game, id, cancel) is not { } name) return Results.NotFound(new Problem($"That module isn't on this server."));
		return Modules.IsIncluded(id) ? await DoneAsync(here, $"{here.User.Name} turned off the module {name}.", $"Turned off {name}.", cancel)
			: await DoneAsync(here, $"{here.User.Name} removed the module {name}.", $"Removed {name}.", cancel);
	}

	/// <summary>
	/// Why nobody can add modules now, or null. Each gamemode has its own, in a folder that is only there once the addon has run in it.
	/// </summary>
	private static async Task<IResult?> WhyNotAsync(Here here, CancellationToken cancel)
	{
		if (here.Game.About is not { } about) return Results.Conflict(new Problem($"Start the server with the Boxkeeper addon once. Then you can choose its modules."));
		if (about.Modules is null) return Results.Conflict(new Problem($"The addon on this server is too old for modules. Update it first."));
		var config = here.Game.Config;
		if (config.IsLocal && ServerConfig.IsIdent(config.Game) && await here.Game.ModulesFolderAsync(cancel) != Modules.FolderOf(config.Game))
			return Results.Conflict(new Problem($"Each gamemode has its own modules, and this one hasn't run here yet. Start the server once, and then choose them."));
		return null;
	}

	/// <summary>Writes it down, and has a running server load its modules again. Otherwise it does that when it starts.</summary>
	private static async Task<IResult> DoneAsync(Here here, Text what, Text done, CancellationToken cancel)
	{
		here.Game.Log("panel.modules", here.User.Actor, what);
		if (here.Game.Status != ServerStatus.Online) return Results.Json(CommandOutcome.Done(done + $"It counts from the next start."));

		// As the panel, because whoever may choose the modules here doesn't need a rank in the game for it.
		var outcome = await here.Game.SendAsync(new Actor("console", null, "The panel"), "modules.load", new CommandArgs(), cancel);
		return Results.Json(CommandOutcome.Done(outcome.Status == "done" ? done : done + $"It counts from the next start, because the server didn't load it now: {outcome.Message}"));
	}
}
