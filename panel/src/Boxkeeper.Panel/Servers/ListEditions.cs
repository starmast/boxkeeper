using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Boxkeeper.Panel.Protocol;

namespace Boxkeeper.Panel.Servers;

/// <summary>
/// Keeps a list on the servers the same as the panel's. Each server says which edition it has. It gets what is different since then, or everything when
/// the panel doesn't know that edition any more.
/// </summary>
/// <param name="textOf">Stands for one entry. Two entries with the same text are the same.</param>
public sealed class ListEditions<T>(Func<T, string> textOf)
{
	/// <summary>How many go into one message. The game waits while the addon reads it.</summary>
	private const int AtOnce = 500;

	private sealed record Edition(long Rev, Dictionary<string, T> Entries);

	/// <summary>The edition that each server had when it was last sent something, and the one that it should have now.</summary>
	private readonly ConcurrentDictionary<string, (Edition? Before, Edition After)> _known = new();

	/// <summary>A number that stands for exactly this list.</summary>
	/// <param name="about">Anything else that the server has to have the newest of.</param>
	public long RevOf(string about, IEnumerable<T> list) => ListEditions.EditionOf(about + string.Join(' ', list.Select(textOf)));

	/// <summary>What a server that has another edition needs to get this one.</summary>
	public List<CommandArgs> MessagesFor(string server, long has, long rev, IEnumerable<T> list, Func<ListStep<T>, CommandArgs> message)
	{
		var after = new Edition(rev, list.ToDictionary(textOf));
		var before = _known.TryGetValue(server, out var known) ? known.After.Rev == has ? known.After : known.Before?.Rev == has ? known.Before : null : null;
		_known[server] = (before, after);

		var changes = (before?.Entries ?? []).Where(e => !after.Entries.ContainsKey(e.Key)).Select(e => (IsNew: false, e.Value))
			.Concat(after.Entries.Where(e => before?.Entries.ContainsKey(e.Key) != true).Select(e => (IsNew: true, e.Value))).Chunk(AtOnce).ToList();
		if (changes.Count == 0) changes.Add([]);

		var messages = new List<CommandArgs>();
		var last = before is null ? 0 : has;
		foreach (var some in changes)
		{
			var isLast = messages.Count == changes.Count - 1;
			var next = isLast ? rev : ListEditions.EditionOf($"{rev} {messages.Count}");
			messages.Add(message(new ListStep<T>(next, last, isLast, [.. some.Where(c => c.IsNew).Select(c => c.Value)], [.. some.Where(c => !c.IsNew).Select(c => c.Value)])));
			last = next;
		}
		return messages;
	}

}

public static class ListEditions
{
	/// <summary>A number that stands for a text. It is never 0, which stands for no list, and small enough for every program that reads the file.</summary>
	public static long EditionOf(string text) => (BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes(text))) & 0xF_FFFF_FFFF_FFFF) | 1;
}
