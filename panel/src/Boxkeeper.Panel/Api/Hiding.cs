using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Api;

/// <summary>
/// Takes out of texts for a public report who and where the owner, the staff, the players and the servers are, and what players said. It goes by the names
/// that the panel knows, and by those that a server's log shows next to a Steam ID.
/// </summary>
/// <param name="known">Names, folders and addresses, and what to write in their place.</param>
/// <param name="players">The names of players and staff.</param>
/// <param name="secrets">Passwords and the like.</param>
public sealed partial class Hiding(IEnumerable<(string Is, string Becomes)> known, IEnumerable<string> players, IEnumerable<string> secrets)
{
	/// <summary>Addresses that are the same for everyone.</summary>
	private static readonly HashSet<string> Public = new(StringComparer.OrdinalIgnoreCase)
	{
		"github.com", "api.github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com", "steamcommunity.com", "api.steampowered.com", "steamcdn-a.akamaihd.net", "discord.com", "localhost", "127.0.0.1",
	};

	/// <summary>Some player, server or account has each of these as a name. In a log they are only words, and leaving them there gives nobody away.</summary>
	private static readonly HashSet<string> Words = new(StringComparer.OrdinalIgnoreCase)
	{
		"admin", "and", "boxkeeper", "chat", "client", "console", "connected", "disconnected", "error", "exception", "failed", "false", "file", "for", "from", "game", "gameserver", "generic", "guest", "host", "info", "map", "message", "name",
		"mariadb", "mysql", "network", "none", "not", "null", "owner", "panel", "player", "players", "postgres", "root", "sandbox", "scene", "server", "steam", "system", "test", "the", "time", "true", "unknown", "user", "warning", "with", "you",
	};

	private readonly NameList _known = new(known.Where(k => k.Is.Length > 2 && !IsThisComputer(k.Is) && !Words.Contains(k.Is)).SelectMany(Spellings), StringComparison.OrdinalIgnoreCase);
	private readonly string[] _secrets = [.. secrets.Where(s => s.Length >= 4).Distinct().OrderByDescending(s => s.Length)];

	/// <summary>"Server" is whoever writes in the server's own console.</summary>
	private readonly HashSet<string> _players = [.. players.Where(p => p != ""), "Server"];
	private NameList? _names;

	/// <summary>What says where the panel is.</summary>
	public static IEnumerable<(string, string)> ThisComputer(string data, string backups)
	{
		yield return (backups, "[backups]");
		yield return (data, "[data]");
		yield return (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "~");
		yield return (Environment.MachineName, "[computer]");
		if (Environment.UserName is not ("root" or "boxkeeper" or "app")) yield return (Environment.UserName, "[name]");
	}

	/// <summary>What says which server this is, and where.</summary>
	public static IEnumerable<(string, string)> Server(ServerConfig config)
	{
		yield return (config.Folder, $"[{config.Id}]");
		yield return (config.Name, $"[{config.Id}]");
		if (config.Host is not { } host) yield break;
		yield return (Uri.TryCreate(host.Address, UriKind.Absolute, out var uri) && uri.Host != "" ? uri.Host : host.Address, "[address]");
		yield return (host.User, "[name]");
		yield return (host.ServerId, $"[{config.Id}]");
	}

	/// <summary>What says where the panel's database server is.</summary>
	public static IEnumerable<(string, string)> DatabaseServer(DatabaseAddress address) =>
		address.Kind == DatabaseKind.File ? [] : [(address.Place, "[address]"), (address.User, "[name]")];

	/// <summary>A folder on Windows is written in more than one way.</summary>
	private static IEnumerable<(string, string)> Spellings((string Is, string Becomes) known) =>
		known.Is.Contains('\\') ? [known, (known.Is.Replace('\\', '/'), known.Becomes), (known.Is.Replace(@"\", @"\\"), known.Becomes)] : [known];

	/// <summary>Remembers the names in a server's log, for <see cref="Log"/> and <see cref="Text"/>.</summary>
	public void Learn(string log)
	{
		foreach (var line in log.AsSpan().EnumerateLines())
		{
			if (!line.Contains("7656119", StringComparison.Ordinal)) continue;
			if (NextToId.Match(line[Start(line)..].ToString()) is { Success: true } match && _players.Add(match.Groups[2].Value)) _names = null;
		}
	}

	/// <summary>For a server's log or console: also takes out what players said.</summary>
	public string Log(string log)
	{
		var lines = log.Split('\n');
		for (var i = 0; i < lines.Length; i++) lines[i] = Line(lines[i]);
		return Text(string.Join('\n', lines));
	}

	private string Line(string line)
	{
		var start = Start(line);

		// Chat looks like any other line, except that it begins with someone's name.
		for (var colon = line.IndexOf(": ", start, StringComparison.Ordinal); colon >= 0 && colon - start <= 100; colon = line.IndexOf(": ", colon + 1, StringComparison.Ordinal))
			if (_players.Contains(line[start..colon])) return line[..start] + "[player]: (chat)";
		return line.Contains("7656119", StringComparison.Ordinal) ? line[..start] + NextToId.Replace(line[start..], "$1[player] [Steam ID]") : line;
	}

	/// <summary>Where the message begins, after the time and the part of the game that it is from.</summary>
	private static int Start(ReadOnlySpan<char> line)
	{
		foreach (var match in LineStart.EnumerateMatches(line)) return match.Length;
		return 0;
	}

	/// <summary>For everything else. A line of a console can be in there too, such as the last one before a crash.</summary>
	public string Text(string text) => Names(Say.Replace(ConsoleLine.Replace(text, m => m.Groups[1].Value + Line(m.Groups[2].Value)), "$1 (chat)"));

	private string Names(string text)
	{
		foreach (var secret in _secrets) text = text.Replace(secret, "[secret]", StringComparison.Ordinal);
		text = Secret.Replace(ConsoleLog.HideSettings(text), "$1[secret]");
		text = WebAddress.Replace(text, a =>
		{
			if (!Uri.TryCreate(a.Value, UriKind.Absolute, out var uri)) return "[address]";
			var start = Public.Contains(uri.Host) ? $"{uri.Scheme}://{uri.Host}" : "[address]";

			// Where in the panel's own pages a mistake happened.
			if (uri.AbsolutePath.StartsWith("/assets/", StringComparison.Ordinal)) return start + a.Value[a.Value.IndexOf("/assets/", StringComparison.Ordinal)..];
			return start == "[address]" ? start : start + "/…";
		});
		text = Place.Replace(text, p => Public.Contains(p.Groups[1].Value) || IsThisComputer(p.Groups[1].Value) ? p.Value : $"([address]:{p.Groups[2].Value})");
		text = _known.Replace(text);
		text = UserFolder.Replace(text, "$1[name]");
		text = SteamId.Replace(text, "[Steam ID]");
		text = MaybeIp.Replace(text, m => IPAddress.TryParse(m.Value, out var ip) && !IPAddress.IsLoopback(ip) && (ip.AddressFamily == AddressFamily.InterNetworkV6 || m.Value.Count(c => c == '.') == 3) ? "[IP]" : m.Value);
		return (_names ??= new NameList(_players.Where(p => p.Length > 2 && !Words.Contains(p)).Select(p => (p, "[player]")), StringComparison.Ordinal)).Replace(text);
	}

	/// <summary>Such as a database on the same computer. That gives nobody away, and it helps to know.</summary>
	private static bool IsThisComputer(string host) => host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));

	/// <summary>Replaces whole names. There can be thousands of them, in many megabytes of logs, which is too much for a regular expression.</summary>
	private sealed class NameList
	{
		private readonly StringComparison _comparison;
		private readonly SearchValues<string> _any;
		private readonly Dictionary<char, (string Is, string Becomes)[]> _byStart;

		public NameList(IEnumerable<(string Is, string Becomes)> names, StringComparison comparison)
		{
			var all = names.ToList();
			_comparison = comparison;
			_any = SearchValues.Create([.. all.Select(n => n.Is)], comparison);

			// The longest first, because one can be a part of another.
			_byStart = all.GroupBy(n => char.ToUpperInvariant(n.Is[0])).ToDictionary(g => g.Key, g => g.OrderByDescending(n => n.Is.Length).ToArray());
		}

		public string Replace(string text)
		{
			StringBuilder? changed = null;
			var (done, at) = (0, 0);
			while (text.AsSpan(at).IndexOfAny(_any) is >= 0 and var next)
			{
				at += next;
				var found = at > 0 && IsWord(text[at - 1]) ? default : _byStart.GetValueOrDefault(char.ToUpperInvariant(text[at]), []).FirstOrDefault(n =>
					string.Compare(text, at, n.Is, 0, n.Is.Length, _comparison) == 0 && (at + n.Is.Length == text.Length || !IsWord(text[at + n.Is.Length])));
				if (found.Is is null)
				{
					at++;
					continue;
				}
				(changed ??= new StringBuilder(text.Length)).Append(text, done, at - done).Append(found.Becomes);
				done = at += found.Is.Length;
			}
			return changed is null ? text : changed.Append(text, done, text.Length - done).ToString();
		}

		private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';
	}

	/// <summary>"2026/12/31 21:23:24.9091 [Generic] " in the server's file, and "21:23:24 Generic  " in its console.</summary>
	[GeneratedRegex(@"^(?:\d{4}/\d\d/\d\d \d\d:\d\d:\d\d\.\d+\t\[[^\]]*\] |\d\d:\d\d:\d\d \S+ +)")]
	private static partial Regex LineStart { get; }

	/// <summary>One from a console in the middle of something else.</summary>
	[GeneratedRegex(@"(\b\d\d:\d\d:\d\d [A-Za-z]\S* +)((?:(?!\b\d\d:\d\d:\d\d )[^\n])*)")]
	private static partial Regex ConsoleLine { get; }

	/// <summary>Typed in the console, or what the activity says about that.</summary>
	[GeneratedRegex(@"((?:^>|:) say) [^\n]+", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
	private static partial Regex Say { get; }

	/// <summary>How the game writes who joined, left or was kicked, and its list of players.</summary>
	[GeneratedRegex(@"^(Kicking |Kicked )?(\S.{0,63}?)(?: \[7656119\d{10}\]|\s{2,}7656119\d{10}\b)")]
	private static partial Regex NextToId { get; }

	[GeneratedRegex(@"\b[a-z][a-z0-9+.-]*://[^\s""'<>]+", RegexOptions.IgnoreCase)]
	private static partial Regex WebAddress { get; }

	/// <summary>Whatever another program calls a password, as in "rcon_password = x", "ApiKey: x" or "+some_token x".</summary>
	[GeneratedRegex(@"(\b\w*(?:password|passwd|token|secret|api_?key)\w*[""']?\s*[:=]\s*[""']?|(?<!\S)[+-]{1,2}\w*(?:password|passwd|token|secret|api_?key)\w*[ \t]+[""']?)[^\s""',;]+", RegexOptions.IgnoreCase)]
	private static partial Regex Secret { get; }

	/// <summary>How .NET names the computer that didn't answer.</summary>
	[GeneratedRegex(@"\(([\w.-]+):(\d+)\)")]
	private static partial Regex Place { get; }

	/// <summary>Someone else's folder on this computer, or the one of whoever built a program.</summary>
	[GeneratedRegex(@"((?:\b[A-Z]:)?[\\/]+(?:Users|home)[\\/]+)(?!runner\b|boxkeeper\b|Public\b)[^\\/\s""'<>|:]+", RegexOptions.IgnoreCase)]
	private static partial Regex UserFolder { get; }

	[GeneratedRegex(@"\b7656119\d{10}\b|\bSTEAM_\d:\d:\d+|\[?\bU:\d:\d+\]?", RegexOptions.IgnoreCase)]
	private static partial Regex SteamId { get; }

	[GeneratedRegex(@"(?<![\w:.])[0-9a-f:]*:[0-9a-f:]*:[0-9a-f:.]*[0-9a-f:](?![\w:])|(?<![\d.])\d{1,3}(\.\d{1,3}){3}(?![\d.]*\d)", RegexOptions.IgnoreCase)]
	private static partial Regex MaybeIp { get; }
}
