using System.Text;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Connections;

namespace Boxkeeper.Panel.Servers;

/// <summary>The log files that a game server writes by itself. Each start begins a new one, and the game keeps the last few.</summary>
public static partial class ServerLogs
{
	private const string Folder = "logs";

	/// <summary>The one of the server that runs now, or that ran last.</summary>
	private const string Newest = "sbox-server.log";

	/// <summary>A log at a host that is longer than this isn't fetched, because all of it would have to be.</summary>
	private const long LongestAway = 30_000_000;

	[GeneratedRegex(@"^sbox[\w.-]*\.log\z")]
	private static partial Regex LogName { get; }

	[GeneratedRegex(@"\d+")]
	private static partial Regex Numbers { get; }

	/// <summary>The newest one first. Only files that are really in that folder, and no links. Empty when this connection can't reach them.</summary>
	public static async Task<List<ServerFile>> ListAsync(IServerFiles files, CancellationToken cancel) =>
		[.. (await files.ListAsync(Folder, cancel)).Where(f => !f.IsFolder && LogName.IsMatch(f.Name))
			.OrderByDescending(f => f.Name == Newest).ThenByDescending(f => f.Modified).ThenByDescending(f => ByNumber(f.Name), StringComparer.Ordinal)];

	/// <summary>FTP doesn't say when a file changed. The names have a date and mostly a number, and 10 comes after 9.</summary>
	private static string ByNumber(string name) => Numbers.Replace(name[..^".log".Length], n => n.Value.PadLeft(8, '0'));

	public static bool IsTooLong(IServerFiles files, ServerFile log) => files is not LocalFiles && log.Size > LongestAway;

	/// <summary>The end of a log, from the first whole line on. Null when it isn't there any more.</summary>
	/// <param name="most">In bytes.</param>
	public static async Task<LogText?> ReadAsync(IServerFiles files, string name, int most, CancellationToken cancel)
	{
		if (await files.ReadEndAsync($"{Folder}/{name}", most, cancel) is not { } end) return null;
		if (end.Length < most) return new LogText(Encoding.UTF8.GetString(end), false);
		var first = Array.IndexOf(end, (byte)'\n') + 1;
		return new LogText(Encoding.UTF8.GetString(end, first, end.Length - first), true);
	}
}

/// <param name="IsCut">The beginning is missing, because there is too much of it.</param>
public sealed record LogText(string Text, bool IsCut);
