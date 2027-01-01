using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Connections;

namespace Boxkeeper.Panel.Servers;

/// <summary>One server the panel looks after, and how it should run. Secrets are encrypted before this is stored.</summary>
public sealed partial record ServerConfig
{
	public required string Id { get; init; }

	/// <summary>Where the server is on this computer. Empty for one at a game host.</summary>
	public string Folder { get; init; } = "";

	/// <summary>How to reach a server at a game host. Null for one on this computer.</summary>
	public HostAddress? Host { get; init; }

	[JsonIgnore]
	public bool IsLocal => Host is null;

	/// <summary>"local", "pterodactyl", "sftp", "ftp" or "plugin".</summary>
	[JsonIgnore]
	public string Kind => Host?.Kind ?? "local";

	// How it starts

	public string Game { get; init; } = "facepunch.sandbox";
	public string Map { get; init; } = "facepunch.flatgrass";
	public string Name { get; init; } = "My Boxkeeper server";

	/// <summary>0 uses the gamemode's own number.</summary>
	public int MaxPlayers { get; init; }

	/// <summary>What players need to join. Empty for an open server.</summary>
	public string Password { get; init; } = "";

	/// <summary>There was a password, but it can't be read any more. The server mustn't start without one by accident.</summary>
	public bool PasswordLost { get; init; }

	/// <summary>0 uses s&amp;box's own port. Two servers on one computer need different ones.</summary>
	public int Port { get; init; }

	public int QueryPort { get; init; }

	/// <summary>Steam's token that keeps the server's ID the same after a restart.</summary>
	public string Token { get; init; } = "";

	/// <summary>Anything else to put on the command line.</summary>
	public string Extra { get; init; } = "";

	public bool StartWithPanel { get; init; }
	public bool RestartAfterCrash { get; init; } = true;

	/// <summary>Install new versions of the server by itself, when nobody is playing.</summary>
	public bool AutoUpdate { get; init; }

	/// <summary>What the plugin for the live connection shows when it calls this panel. Empty when the server doesn't have it from the panel.</summary>
	public string LinkKey { get; init; } = "";

	/// <summary>The key that a plugin needs to be taken for this server's, or empty. A server that only the plugin reaches keeps it with its address.</summary>
	[JsonIgnore]
	public string PluginKey => Host is { Kind: "plugin" } host ? host.Secret : LinkKey;

	// What the panel does for it

	public int KeepBackups { get; init; } = 10;
	public List<ScheduledJob> Schedule { get; init; } = [];
	public List<Webhook> Webhooks { get; init; } = [];

	/// <summary>Everything that must never be shown, such as in the console.</summary>
	public IEnumerable<string> Secrets() => new[] { Password, Token, LinkKey, Host?.Secret ?? "" }.Concat(Webhooks.Select(w => w.Url)).Where(s => s != "");

	[GeneratedRegex(@"^[a-z0-9_]{1,60}\.[a-z0-9_]{1,60}\z")]
	private static partial Regex Ident { get; }

	public static bool IsIdent(string text) => Ident.IsMatch(text);

	/// <summary>What is wrong with these settings, or null.</summary>
	public Text? Problem()
	{
		// A name starting with + or - would be read as another option.
		if (Name.Trim() == "" || Name.Length > 100 || !IsPlain(Name)) return $"The server name can have up to 100 characters. It can't start with + or -, or contain quotes.";
		if (KeepBackups is < 1 or > 200) return $"Keep from 1 to 200 backups.";
		if (Host is not null) return IsIdent(Game) ? Host.Problem() : $"The gamemode looks like facepunch.sandbox: its maker, a dot and its name.";
		if (!IsIdent(Game) && !(Path.IsPathFullyQualified(Game) && Game.EndsWith(".sbproj", StringComparison.OrdinalIgnoreCase) && IsPlain(Game)))
			return $"The gamemode looks like facepunch.sandbox: its maker, a dot and its name.";
		if (Map != "" && !IsIdent(Map) && !(Map.Length <= 20 && Map.All(char.IsAsciiDigit))) return $"The map is a name such as facepunch.flatgrass, or a Workshop number.";
		if (MaxPlayers is < 0 or > 1000) return $"Choose from 1 to 1000 players, or 0 for the gamemode's own number.";
		if (Password.Length > 64 || Password.Any(char.IsWhiteSpace) || !IsPlain(Password)) return $"The password can't have spaces or quotes, or start with + or -.";
		if (!IsPort(Port) || !IsPort(QueryPort) || (Port != 0 && Port == QueryPort)) return $"Ports go from 1024 to 65535, and the two have to be different.";
		if (Token.Length > 64 || !Token.All(char.IsAsciiLetterOrDigit)) return $"That doesn't look like a Steam game server token. It only has letters and numbers.";
		if (Extra.Length > 1000 || Extra.Any(char.IsControl)) return $"The extra options are too long.";
		return null;
	}

	private static bool IsPort(int port) => port is 0 or (>= 1024 and <= 65535);

	private static bool IsPlain(string text) => !text.StartsWith('+') && !text.StartsWith('-') && !text.Any(c => c == '"' || char.IsControl(c));

	/// <summary>The server's command line.</summary>
	public List<string> Arguments()
	{
		List<string> all = ["+game", Game];
		if (Map != "") all.Add(Map);
		void Add(string option, string value) => all.AddRange([option, value]);
		Add("+hostname", Name);
		if (MaxPlayers > 0) Add("+maxplayers", MaxPlayers.ToString());
		if (Password != "") Add("+sv_password", Password);
		if (Port > 0) Add("+port", Port.ToString());
		if (QueryPort > 0) Add("+net_query_port", QueryPort.ToString());
		if (Token != "") Add("+net_game_server_token", Token);
		all.AddRange(SplitArguments(Extra));
		return all;
	}

	/// <summary>Splits options on spaces, keeping "quoted text" together.</summary>
	public static List<string> SplitArguments(string text)
	{
		var parts = new List<string>();
		var current = new System.Text.StringBuilder();
		bool quoted = false, started = false;
		foreach (var c in text)
		{
			if (c == '"') { quoted = !quoted; started = true; }
			else if (char.IsWhiteSpace(c) && !quoted)
			{
				if (started) parts.Add(current.ToString());
				current.Clear();
				started = false;
			}
			else { current.Append(c); started = true; }
		}
		if (started) parts.Add(current.ToString());
		return parts;
	}
}

/// <summary>Something the panel does at set times or every few minutes, in this computer's time zone.</summary>
public sealed record ScheduledJob
{
	public string Id { get; init; } = "";

	/// <summary>"restart", "backup", "command" or "message".</summary>
	public string Kind { get; init; } = "restart";

	/// <summary>Such as "04:30".</summary>
	public string Time { get; init; } = "04:00";

	/// <summary>Do it again and again, this many minutes apart, starting at midnight. 0 means once a day at the time above.</summary>
	public int Every { get; init; }

	/// <summary>0 is Sunday. Empty means every day.</summary>
	public List<int> Days { get; init; } = [];

	public bool Enabled { get; init; } = true;

	/// <summary>How many minutes before a restart players are told.</summary>
	public List<int> Warnings { get; init; } = [];

	/// <summary>Install a new version of the server while it is down for a restart.</summary>
	public bool Update { get; init; }

	/// <summary>What to type into the console, for "command".</summary>
	public string Command { get; init; } = "";

	/// <summary>What to tell everyone, for "message". They take turns.</summary>
	public List<string> Messages { get; init; } = [];

	private const int MostMessages = 20, LongestMessage = 200, ADay = 1440;

	public TimeOnly? At() => TimeOnly.TryParseExact(Time, "HH:mm", out var time) ? time : null;

	public Text? Problem()
	{
		if (Kind is not ("restart" or "backup" or "command" or "message")) return $"Choose what should happen.";
		if (Every == 0 && At() is null) return $"Choose a time.";
		var least = Kind is "restart" or "backup" ? 60 : 1;
		if (Every != 0 && (Every < least || Every > ADay)) return $"Choose from {least} to {ADay} minutes.";
		if (Days.Any(d => d is < 0 or > 6)) return $"Choose days of the week.";
		if (Warnings.Count > 10 || Warnings.Any(w => w is < 1 or > 1440)) return $"Warnings can be from 1 minute to a day before.";
		if (Kind == "command" && (Command.Trim() == "" || Command.Length > 500 || Command.Any(char.IsControl))) return $"Write the console command to run.";
		if (Kind == "message" && (Messages is not { Count: > 0 and <= MostMessages } || Messages.Any(m => string.IsNullOrWhiteSpace(m) || m.Length > LongestMessage || m.Any(char.IsControl))))
			return $"Write from 1 to {MostMessages} messages of up to {LongestMessage} characters.";
		return null;
	}

	/// <summary>The first time this should happen after a moment.</summary>
	public DateTimeOffset Next(DateTimeOffset after, TimeZoneInfo zone)
	{
		var local = TimeZoneInfo.ConvertTime(after, zone).DateTime;
		for (var day = 0; ; day++)
		{
			var date = DateOnly.FromDateTime(local).AddDays(day);
			if (Days.Count > 0 && !Days.Contains((int)date.DayOfWeek)) continue;
			if (Every == 0)
			{
				if (Moment(date, At() ?? TimeOnly.MinValue, zone) is var once && once > after) return once;
				continue;
			}

			// Counted from midnight in real minutes, so that a day with 23 or 25 hours has no gap and no repeats.
			var start = Moment(date, TimeOnly.MinValue, zone);
			var step = TimeSpan.FromMinutes(Every);
			var moment = after < start ? start : start + (step * ((after - start).Ticks / step.Ticks + 1));
			if (moment < Moment(date.AddDays(1), TimeOnly.MinValue, zone)) return moment;
		}
	}

	private static DateTimeOffset Moment(DateOnly date, TimeOnly time, TimeZoneInfo zone)
	{
		var when = date.ToDateTime(time);
		// When the clocks go forward, an hour doesn't exist. Use the one after it.
		if (zone.IsInvalidTime(when)) when = when.AddHours(1);
		return new DateTimeOffset(when, zone.GetUtcOffset(when));
	}
}

/// <summary>A Discord channel that hears about some kinds of events.</summary>
public sealed record Webhook
{
	public string Id { get; init; } = "";
	public string Name { get; init; } = "";
	public string Url { get; init; } = "";

	/// <summary>Names from <see cref="EventGroups"/>.</summary>
	public List<string> Groups { get; init; } = [];
}
