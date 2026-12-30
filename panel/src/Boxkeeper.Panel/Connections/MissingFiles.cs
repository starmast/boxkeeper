using System.Collections.Concurrent;

namespace Boxkeeper.Panel.Connections;

/// <summary>
/// Tells files that don't exist from real trouble. Many hosts give the same answer for both, and write each one into their log
/// as an error. So this looks into the listing of the folder above, and remembers what wasn't there, to not ask again.
/// </summary>
/// <param name="list">Lists a folder. Has to go through <see cref="AskAsync"/> itself.</param>
/// <param name="isUnclear">Whether a failure can also mean that there is no such file.</param>
public sealed class MissingFiles(Func<string, CancellationToken, Task<IReadOnlyList<ServerFile>>> list, Func<Exception, bool> isUnclear)
{
	private const int Most = 1000;
	private readonly ConcurrentDictionary<string, bool> _missing = new();

	/// <summary>Asks the host about a file or folder. Returns null when it doesn't exist.</summary>
	/// <param name="path">From the top, starting with "/".</param>
	public async Task<T?> AskAsync<T>(string path, Func<Task<T?>> ask, CancellationToken cancel) where T : class
	{
		if (_missing.ContainsKey(path) && !await ExistsAsync(path, cancel)) return null;
		try
		{
			var answer = await ask();
			_missing.TryRemove(path, out _);
			return answer;
		}
		catch (Exception e) when (path != "/" && isUnclear(e))
		{
			if (await ExistsAsync(path, cancel)) throw;
			if (_missing.Count > Most) _missing.Clear();
			_missing[path] = true;
			return null;
		}
	}

	private async Task<bool> ExistsAsync(string path, CancellationToken cancel)
	{
		var parent = RemotePath.Parent(path);
		return (await list(parent, cancel)).Any(f => f.Name == path[(parent == "/" ? 1 : parent.Length + 1)..]);
	}
}
