using Boxkeeper.Panel.Api;
using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Connections.Plugin;

/// <summary>
/// Where the plugin of a server on this computer finds the panel. The game only opens links to names, and on its own computer only to a few ports,
/// which the panel's page rarely has. So this listens on one of those too. Nothing outside this computer can reach it, and it answers nobody but the
/// plugin. It opens when the first server needs it.
/// </summary>
/// <param name="ports">The ports to try, in order.</param>
public sealed class LocalDoor(IServiceProvider services, IReadOnlyList<int> ports, ILogger<LocalDoor> logger) : IAsyncDisposable, IDisposable
{
	/// <summary>What the game allows, without 80 and 443, which belong to real websites. 8080 comes last, because many programs want that one.</summary>
	public static readonly IReadOnlyList<int> UsualPorts = [8443, 8080];

	private readonly SemaphoreSlim _opening = new(1, 1);
	private WebApplication? _app;
	private string? _link;

	/// <summary>Why it couldn't open the last time, or null.</summary>
	public Text? Problem { get; private set; }

	/// <summary>Opens it if it isn't open yet. Returns the address for the plugin.</summary>
	public async Task<string> OpenAsync(CancellationToken cancel)
	{
		await _opening.WaitAsync(cancel);
		try
		{
			if (_link is not null) return _link;
			foreach (var port in ports)
			{
				var app = Make(port);
				try { await app.StartAsync(cancel); }
				catch (IOException e)
				{
					logger.LogDebug("Servers on this computer can't use port {Port} to reach the panel: {Message}", port, e.Message);
					await app.DisposeAsync();
					continue;
				}
				(_app, Problem) = (app, null);
				return _link = $"ws://localhost:{port}/api/link";
			}
			Problem = $"Other programs on this computer use the ports {string.Join(", ", ports)}. The game only lets a server call the panel on one of these, so close one of those programs first.";
			throw new ProblemException(Problem);
		}
		finally { _opening.Release(); }
	}

	private WebApplication Make(int port)
	{
		var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
		builder.WebHost.UseKestrelCore().ConfigureKestrel(k =>
		{
			k.AddServerHeader = false;
			k.ListenLocalhost(port);
		});
		var app = builder.Build();
		app.UseWebSockets(PluginApi.Sockets);
		app.Run(context =>
		{
			if (context.Request.Path == "/api/link")
				return PluginApi.Serve(context, services.GetRequiredService<ServerList>(), services.GetRequiredService<PluginLinks>(), services.GetRequiredService<IHostApplicationLifetime>());
			context.Response.StatusCode = StatusCodes.Status404NotFound;
			return Task.CompletedTask;
		});
		return app;
	}

	public async ValueTask DisposeAsync()
	{
		if (_app is { } app) await app.DisposeAsync();
		_app = null;
		_opening.Dispose();
	}

	public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
