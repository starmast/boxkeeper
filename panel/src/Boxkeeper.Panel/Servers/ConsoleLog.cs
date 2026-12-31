using System.Text.RegularExpressions;

namespace Boxkeeper.Panel.Servers;

public sealed record ConsoleLine(long Id, long At, string Text);

/// <summary>The last lines of a server's console, with passwords and tokens hidden.</summary>
public sealed partial class ConsoleLog(Func<IEnumerable<string>> secrets)
{
	private const int Keep = 2000;
	private const int LongestLine = 4000;
	private const string Hidden = "•••";

	private readonly Lock _lock = new();
	private readonly Queue<ConsoleLine> _lines = new();
	private long _last;

	public event Action<ConsoleLine>? Added;

	// The server prints these in plain text when someone asks for the setting or searches for it.
	[GeneratedRegex(@"\b(sv_password|net_game_server_token|^[ \t]*password)\b([""\s:=]+)[^\s""]+", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
	private static partial Regex SecretSetting { get; }

	// Colours, window titles and other things meant for a terminal.
	[GeneratedRegex(@"\x1b(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1b]*(?:\x07|\x1b\\)?|[ -/]*[0-~])|[\x00-\x08\x0b-\x1f\x7f]")]
	private static partial Regex ForTerminals { get; }

	/// <summary>Only the text of a line.</summary>
	public static string Clean(string line) => ForTerminals.Replace(line, "").TrimEnd();

	public string Hide(string text)
	{
		// Very short passwords would blank out half the console. The pattern still catches those.
		foreach (var secret in secrets().Where(s => s.Length >= 4)) text = text.Replace(secret, Hidden, StringComparison.Ordinal);
		return HideSettings(text);
	}

	/// <summary>The same for a whole log file.</summary>
	public string HideIn(string log) => Hide(string.Join('\n', log.Split('\n').Select(Clean)));

	/// <summary>Takes out what follows the name of a secret setting, also when nobody knows what the secret is.</summary>
	public static string HideSettings(string text) => SecretSetting.Replace(text, "$1$2" + Hidden);

	public void Add(string text)
	{
		text = Clean(text);
		if (text == "") return;
		if (text.Length > LongestLine) text = text[..LongestLine] + "…";

		ConsoleLine line;
		lock (_lock)
		{
			line = new ConsoleLine(++_last, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Hide(text));
			_lines.Enqueue(line);
			if (_lines.Count > Keep) _lines.Dequeue();
		}
		Added?.Invoke(line);
	}

	public List<ConsoleLine> Since(long id)
	{
		lock (_lock) return [.. _lines.Where(l => l.Id > id)];
	}
}
