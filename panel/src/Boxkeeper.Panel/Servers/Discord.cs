using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Protocol;

namespace Boxkeeper.Panel.Servers;

/// <summary>Sends events to Discord channels through webhooks, one at a time and in order.</summary>
public sealed partial class Discord(IHttpClientFactory http, ILogger<Discord> logger) : BackgroundService
{
	private const int LongestText = 1500;
	private const int Tries = 4;

	/// <summary>Older events aren't news. They turn up when the panel first reads a server's history.</summary>
	private static readonly TimeSpan News = TimeSpan.FromMinutes(10);

	private static readonly Dictionary<string, int> Colours = new()
	{
		["bans"] = 0xD9483F, ["punishments"] = 0xE2B04A, ["reports"] = 0x4A90E2, ["appeals"] = 0x4A90E2, ["staff"] = 0x8E7CC3, ["players"] = 0x7F8C8D, ["server"] = 0x2F9E74,
		["changes"] = 0x95A5A6, ["actions"] = 0x95A5A6, ["modules"] = 0x16A085,
	};

	private readonly Channel<(string Url, object Body)> _queue =
		Channel.CreateBounded<(string, object)>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest });

	// Only Discord's own addresses, so that this can't be used to reach other machines on the network.
	[GeneratedRegex(@"^https://(?:canary\.|ptb\.)?discord(?:app)?\.com/api/(?:v\d+/)?webhooks/\d{5,25}/[\w-]{20,120}\z")]
	private static partial Regex Address { get; }

	public static bool IsWebhook(string url) => Address.IsMatch(url);

	[GeneratedRegex(@"([\\*_~`|>\[\]()#@:-])")]
	private static partial Regex Special { get; }

	/// <summary>Stops names and reasons from being shown as formatting or links.</summary>
	private static string Plain(string text) => Special.Replace(text.Length > LongestText ? text[..LongestText] + "…" : text, @"\$1");

	public void Tell(GameServer server, AddonEvent e)
	{
		if (EventGroups.Of(e.Type) is not { } group || e.Message is null || e.Type.StartsWith(EventGroups.Shared, StringComparison.Ordinal)) return;
		if (DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(e.At) > News) return;
		foreach (var webhook in server.Config.Webhooks.Where(w => w.Groups.Contains(group))) _queue.Writer.TryWrite((webhook.Url, Body(server.DisplayName, e.Message, e.At, Colours[group])));
	}

	/// <summary>Tells every channel of these servers once about something that was done for all of them.</summary>
	/// <param name="where">What to call them together.</param>
	public void Tell(IEnumerable<GameServer> servers, Text where, string group, Text message)
	{
		var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		foreach (var (url, language) in servers.SelectMany(s => s.Config.Webhooks.Where(w => w.Groups.Contains(group)).Select(w => (w.Url, s.Language))).DistinctBy(w => w.Url).ToList())
			_queue.Writer.TryWrite((url, Body(where.In(language), message.In(language), now, Colours[group])));
	}

	private static object Body(string server, string message, long at, int colour) => new
	{
		username = "Boxkeeper",
		allowed_mentions = new { parse = Array.Empty<string>() },
		embeds = new[] { new { description = Plain(message), color = colour, footer = new { text = server }, timestamp = DateTimeOffset.FromUnixTimeSeconds(at).ToString("O") } },
	};

	/// <summary>Sends a test message straight away. Throws with a reason fit to show.</summary>
	public async Task TestAsync(GameServer server, string url, CancellationToken cancel)
	{
		var status = await SendAsync(url, Body(server.DisplayName, ((Text)$"Boxkeeper can post here.").In(server.Language), DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Colours["server"]), 1, cancel);
		if (status is null) throw new ProblemException($"Discord couldn't be reached.");
		if (status is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized) throw new ProblemException($"Discord doesn't know this webhook. It may have been deleted.");
		if ((int)status >= 400) throw new ProblemException($"Discord refused the message ({(int)status}).");
	}

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		try
		{
			await foreach (var (url, body) in _queue.Reader.ReadAllAsync(stoppingToken))
			{
				var status = await SendAsync(url, body, Tries, stoppingToken);
				// The address is a secret, so it isn't logged.
				if (status is null || (int)status >= 400) logger.LogWarning("A message couldn't be sent to Discord ({Status}).", status?.ToString() ?? "no answer");
			}
		}
		catch (OperationCanceledException) { }
	}

	/// <summary>Discord's answer, or null when it couldn't be reached. Waits when Discord asks for a pause.</summary>
	private async Task<HttpStatusCode?> SendAsync(string url, object body, int tries, CancellationToken cancel)
	{
		HttpStatusCode? last = null;
		for (var attempt = 1; attempt <= tries; attempt++)
		{
			var pause = TimeSpan.FromSeconds(attempt * 2);
			try
			{
				using var client = http.CreateClient("discord");
				using var response = await client.PostAsJsonAsync(url, body, cancel);
				last = response.StatusCode;
				if (response.StatusCode == HttpStatusCode.TooManyRequests) pause = response.Headers.RetryAfter?.Delta ?? pause;
				else if ((int)response.StatusCode < 500) return last;
			}
			catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !cancel.IsCancellationRequested)) { last = null; }
			if (attempt < tries) await Task.Delay(pause < TimeSpan.FromMinutes(1) ? pause : TimeSpan.FromMinutes(1), cancel);
		}
		return last;
	}
}
