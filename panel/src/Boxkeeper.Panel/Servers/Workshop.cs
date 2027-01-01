using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Connections;

namespace Boxkeeper.Panel.Servers;

/// <param name="Game">The gamemode it is made for, or null when it doesn't say.</param>
/// <param name="Missing">Steam says that it doesn't have this item. It says the same about unlisted ones, which servers can install.</param>
public sealed record WorkshopItem(string Id, string? Title, string? Game, long Updated, long Size, bool Missing);

/// <summary>The Workshop items a server installs when it starts, from config/workshop.json.</summary>
public sealed partial class Workshop(IHttpClientFactory http, ILogger<Workshop> logger)
{
	private const string ListFile = "config/workshop.json";
	private const string Details = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";
	private const string GameTag = "target_ident:";
	private static readonly TimeSpan Remember = TimeSpan.FromMinutes(10);
	private static readonly JsonSerializerOptions Tidy = new() { WriteIndented = true };
	private static readonly JsonDocumentOptions Relaxed = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

	private readonly ConcurrentDictionary<string, (WorkshopItem Item, DateTimeOffset At)> _known = new();

	[GeneratedRegex(@"^\s*(?:https?://(?:www\.)?steamcommunity\.com/(?:sharedfiles|workshop)/filedetails/?\?(?:[^#\s]*&)?id=)?(\d{6,20})(?:[&#]\S*)?\s*\z")]
	private static partial Regex Address { get; }

	/// <summary>The number in a Workshop address, or in text that is only a number.</summary>
	public static string? ReadId(string? text) => text is not null && Address.Match(text) is { Success: true } match && ulong.TryParse(match.Groups[1].Value, out _) ? match.Groups[1].Value : null;

	public static async Task<List<string>> ListAsync(IServerFiles files, CancellationToken cancel)
	{
		if (await files.ReadAsync(ListFile, cancel) is not { Length: > 0 } text) return [];
		try
		{
			using var json = JsonDocument.Parse(text.AsMemory(HasMark(text) ? 3 : 0), Relaxed);
			return json.RootElement.ValueKind != JsonValueKind.Array ? [] : [.. json.RootElement.EnumerateArray().Select(e => ReadId(e.ToString())).OfType<string>().Distinct()];
		}
		catch (JsonException) { throw new ProblemException($"config/workshop.json isn't valid. Fix or delete that file, then try again."); }
	}

	private static bool HasMark(byte[] text) => text is [0xEF, 0xBB, 0xBF, ..];

	public static Task SaveAsync(IServerFiles files, IEnumerable<string> ids, CancellationToken cancel) =>
		files.WriteAsync(ListFile, JsonSerializer.SerializeToUtf8Bytes(ids.Select(ulong.Parse), Tidy), cancel);

	/// <summary>Names and details from Steam. When Steam can't be asked, the items come back with only their number.</summary>
	public async Task<List<WorkshopItem>> DescribeAsync(IReadOnlyList<string> ids, CancellationToken cancel)
	{
		var now = DateTimeOffset.UtcNow;
		var unknown = ids.Where(id => !_known.TryGetValue(id, out var known) || now - known.At > Remember).ToList();
		foreach (var some in unknown.Chunk(50))
		{
			try { foreach (var item in await AskAsync(some, cancel)) _known[item.Id] = (item, now); }
			catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException || (e is TaskCanceledException && !cancel.IsCancellationRequested))
			{
				logger.LogWarning("Steam didn't answer about Workshop items: {Message}", e.Message);
			}
		}
		return [.. ids.Select(id => _known.TryGetValue(id, out var known) ? known.Item : new WorkshopItem(id, null, null, 0, 0, false))];
	}

	private async Task<List<WorkshopItem>> AskAsync(string[] ids, CancellationToken cancel)
	{
		var form = ids.Select((id, i) => KeyValuePair.Create($"publishedfileids[{i}]", id)).Append(KeyValuePair.Create("itemcount", ids.Length.ToString()));
		using var client = http.CreateClient("steam");
		using var response = await client.PostAsync(Details, new FormUrlEncodedContent(form), cancel);
		response.EnsureSuccessStatusCode();
		using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancel));

		var items = new List<WorkshopItem>();
		foreach (var found in json.RootElement.GetProperty("response").GetProperty("publishedfiledetails").EnumerateArray())
		{
			var id = found.GetProperty("publishedfileid").GetString()!;
			if (found.GetProperty("result").GetInt32() != 1) { items.Add(new WorkshopItem(id, null, null, 0, 0, true)); continue; }
			var tags = found.TryGetProperty("tags", out var all) ? all.EnumerateArray().Select(t => t.GetProperty("tag").GetString() ?? "").ToList() : [];
			items.Add(new WorkshopItem(id, Text(found, "title"), tags.FirstOrDefault(t => t.StartsWith(GameTag, StringComparison.Ordinal))?[GameTag.Length..],
				Number(found, "time_updated"), Number(found, "file_size"), false));
		}
		return items;
	}

	private static string? Text(JsonElement from, string name) => from.TryGetProperty(name, out var value) ? value.GetString() : null;

	/// <summary>Steam writes some numbers as text.</summary>
	private static long Number(JsonElement from, string name) => from.TryGetProperty(name, out var value) && long.TryParse(value.ToString(), out var number) ? number : 0;
}
