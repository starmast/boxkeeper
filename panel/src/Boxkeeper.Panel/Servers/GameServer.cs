using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Servers;

public enum ServerStatus
{
	/// <summary>The addon is answering.</summary>
	Online,

	/// <summary>It was started a moment ago.</summary>
	Starting,

	/// <summary>The server is running but the addon isn't answering, so nobody is enforcing bans.</summary>
	Unprotected,

	/// <summary>The addon is working, but it and the panel are too far apart to understand each other.</summary>
	Outdated,

	/// <summary>The panel can't reach the game host, so it doesn't know.</summary>
	Unreachable,

	Offline,
}

public sealed record CommandOutcome(string Status, Text Message)
{
	/// <summary>How much was done, where the addon counts that.</summary>
	public long? Count { get; init; }

	public static CommandOutcome Done(Text message) => new("done", message);
	public static CommandOutcome Refused(Text message) => new("refused", message);
	public static CommandOutcome Queued(Text message) => new("queued", message);
}

/// <summary>One server: follows the addon's files, sends it commands and knows who may do what there.</summary>
public sealed partial class GameServer : IAsyncDisposable
{
	private const long ShortLifetime = 60;

	/// <summary>The addon refuses more than 7 days, and its clock may be behind.</summary>
	private const long QueueLifetime = 7 * 86400 - 3600;

	/// <summary>Seconds that two clocks may differ before the panel allows for it.</summary>
	private const long ClockSlack = 30;

	/// <summary>Files with events to read before looking at the rest again, where every read is a request to the host.</summary>
	private const int FilesAtOnce = 15;

	/// <summary>How many of them to go back the first time, in the same case.</summary>
	private const int FirstFiles = 10;

	/// <summary>A few files are cheaper to ask for by name than to list the whole folder.</summary>
	private const int FewFiles = 3;

	/// <summary>Commands that still make sense when the server starts hours later. The others are only for right now.</summary>
	private static readonly HashSet<string> CanWait =
	[
		"ban", "ban.edit", "unban", "warn", "gag", "ungag", "mute", "unmute", "unjail", "note", "record.remove", "rank.set", "rank.save", "rank.delete",
		"whitelist.add", "whitelist.remove", "settings.set", "report.claim", "report.close", "shared.punishments", "shared.staff",
	];

	/// <summary>
	/// What the panel keeps for later while it can't reach the server, and how to say it. These are only about people and reports. The game may go
	/// on in the meantime, and an old change to a setting or a rank could undo a newer one made there.
	/// </summary>
	private static readonly Dictionary<string, Func<string, Text>> CanBeHeld = new()
	{
		["ban"] = who => $"Ban {who}", ["ban.edit"] = who => $"Change the ban of {who}", ["unban"] = who => $"Unban {who}", ["warn"] = who => $"Warn {who}",
		["gag"] = who => $"Gag {who}", ["ungag"] = who => $"Ungag {who}", ["mute"] = who => $"Mute {who}", ["unmute"] = who => $"Unmute {who}", ["unjail"] = who => $"Unjail {who}",
		["note"] = who => $"Add a note about {who}", ["record.remove"] = what => $"Remove record {what}", ["rank.set"] = who => $"Set the rank of {who}",
		["whitelist.add"] = who => $"Allow {who}", ["whitelist.remove"] = who => $"Stop allowing {who}",
		["report.claim"] = what => $"Take report {what}", ["report.close"] = what => $"Finish report {what}",
	};

	private readonly Database _database;
	private readonly Patience _patience;
	private readonly ILogger _logger;
	private readonly IServerConnection _connection;
	private readonly AddonFiles _addon;
	private readonly ConcurrentDictionary<string, TaskCompletionSource<CommandOutcome>> _waiting = new();
	private readonly SemaphoreSlim _refresh = new(1, 1);
	private readonly SemaphoreSlim _sendingHeld = new(1, 1);

	/// <summary>Whether commands may be waiting for the server. After the panel starts, that isn't known yet.</summary>
	private volatile bool _hasHeld = true;

	/// <summary>Files with events that couldn't be read, and when that was first noticed. Null once they have been given up on.</summary>
	private readonly Dictionary<string, DateTimeOffset?> _unreadable = [];
	private readonly SemaphoreSlim _wake = new(0, 1);
	private readonly Lock _noticing = new();
	private ServerStatus? _lastStatus;
	private DateTimeOffset? _silentSince;
	private long _lastSentMs;

	/// <summary>
	/// Which edition of each list the panel has: the run of the server it is from, and its revision then. Lists that the panel only remembers
	/// from before it started aren't in here.
	/// </summary>
	private readonly ConcurrentDictionary<string, (string? Epoch, long Rev)> _have = [];

	/// <summary>The addon's last sign of life, by this computer's clock.</summary>
	private long? _heardAt;

	/// <summary>The same by the server's clock, and how many seconds that one is ahead.</summary>
	private long? _theirLast;
	private long _ahead;

	private DateTimeOffset? _written;
	private long _readAt;
	private long _lookedAt;

	/// <summary>When the panel last looked for a sign of life, whether or not there was one.</summary>
	private long _listenedAt;
	private bool _hasNews = true;
	private bool _isBehind;

	/// <summary>The run of the server whose events are followed. Everything from before that has been read.</summary>
	private string? _epoch;

	/// <summary>Whether the panel found out that it missed something, and hasn't said so in the history yet.</summary>
	private bool _hasGap;

	/// <summary>The last heartbeat, whether or not the panel understood it.</summary>
	private byte[]? _heartbeat;
	private Text? _addonProblem;
	private bool _isOutdated;

	private ProblemException? _failure;
	private int _failures;
	private long _failedAt;

	public GameServer(ServerConfig config, Func<GameServer, IServerConnection> connect, Database database, Patience patience, ILogger logger)
	{
		Config = config;
		_database = database;
		_patience = patience;
		_logger = logger;
		Console = new ConsoleLog(() => Config.Secrets());
		_connection = connect(this);
		_addon = new AddonFiles(_connection.Files, () => Config.Game, TimeSpan.FromSeconds(Math.Max(1, _connection.Pace.TotalSeconds * 8)), () => _connection.AddonFolder);

		// From the last time the panel could reach the server, so that staff can sign in and work before it can do so again.
		T? Remembered<T>(string name) where T : class
		{
			try { return database.Remembered<T>(Id, name); }
			catch (DatabaseException) { return null; }
		}
		Ranks = Remembered<RankFile>("ranks");
		Bans = Remembered<PunishmentFile>("bans");
		Gags = Remembered<PunishmentFile>("gags");
		Mutes = Remembered<PunishmentFile>("mutes");
		Jails = Remembered<PunishmentFile>("jails");
		History = Remembered<HistoryFile>("history");
		Reports = Remembered<ReportFile>("reports");
		Settings = Remembered<SettingsFile>("settings");
		About = Remembered<About>("about");

		_connection.News += LookSoon;
		if (_connection.Power is not { } power) return;
		power.Line += Hear;
		power.ConsoleBack += LookSoon;
	}

	/// <summary>The addon prints this after it has written something. Saying it without having written anything does no harm.</summary>
	[GeneratedRegex(@"^(?:[\d:.]+\s+\w+\s+)?\[Boxkeeper\] news \d+\s*\z")]
	private static partial Regex News { get; }

	private void Hear(string line)
	{
		if (News.IsMatch(ConsoleLog.Clean(line))) LookSoon();
		else Console.Add(line);
	}

	private void LookSoon()
	{
		_hasNews = true;
		try { _wake.Release(); }
		catch (SemaphoreFullException) { } // Already awake.
	}

	/// <summary>Waits until something is due. Returns whether that is a look at the files.</summary>
	public async Task<bool> WaitAsync(CancellationToken cancel)
	{
		var pace = Pace;
		if (_failures > 0)
		{
			// The schedule goes on in the meantime, so this never waits long at once.
			await Task.Delay(pace, cancel);
			NoticeStatus();
			if (_connection.IsBack) return true;
			var rest = _failure is { NeedsNewSettings: true } ? _patience.Refused : TimeSpan.FromTicks(Math.Min(_patience.Trouble.Ticks, pace.Ticks << Math.Min(_failures, 10)));
			return Stopwatch.GetElapsedTime(_failedAt) >= rest;
		}
		if (await _wake.WaitAsync(pace, cancel) && _connection.ReadsAreLogged)
		{
			// News comes in bursts, and a busy server always has some. Looking at it together keeps the number of requests down.
			var isBusy = _waiting.IsEmpty && Stopwatch.GetElapsedTime(_lookedAt) < pace;
			await Task.Delay(pace * (isBusy ? 0.4 : 0.05), cancel);
		}
		return true;
	}

	public string Id => Config.Id;
	public ServerConfig Config { get; private set; }
	public ConsoleLog Console { get; }
	public IServerFiles Files => _connection.Files;
	public IServerPower? Power => _connection.Power;
	public TimeSpan Pace => _connection.Pace;
	public Text? Trouble => _failure?.Text ?? _connection.Trouble;

	/// <summary>Why the addon doesn't work although it shows signs of life, in words. Null when all is well.</summary>
	public Text? AddonProblem => IsHeard ? _addonProblem : null;

	/// <summary>When the addon last showed a sign of life.</summary>
	public long? LastHeard => _heardAt;

	public Snapshot? Snapshot { get; private set; }
	public PunishmentFile? Bans { get; private set; }
	public PunishmentFile? Gags { get; private set; }
	public PunishmentFile? Mutes { get; private set; }
	public PunishmentFile? Jails { get; private set; }
	public RankFile? Ranks { get; private set; }
	public HistoryFile? History { get; private set; }
	public ReportFile? Reports { get; private set; }
	public SettingsFile? Settings { get; private set; }
	public About? About { get; private set; }

	/// <summary>The ranks and staff that this server shares with others, from the panel's own list. The addon has a copy of it.</summary>
	public Func<RankFile?> SharedStaff { get; init; } = () => null;

	/// <summary>Whether the addon can share punishments and ranks. Null when that isn't known yet.</summary>
	public bool? CanShare => Snapshot is { } snapshot ? snapshot.SharedRev is not null : null;

	/// <summary>How many seconds the server's clock is ahead.</summary>
	public long ClockAhead => _ahead;

	/// <summary>The bans, gags or mutes as they were read from the server since the panel started, or null.</summary>
	public PunishmentFile? ReadList(string kind) => !_have.ContainsKey(kind) ? null : kind switch { "bans" => Bans, "gags" => Gags, "mutes" => Mutes, _ => null };

	/// <summary>What this server speaks: in the game, in its history and in its messages on Discord.</summary>
	public string Language => About?.Settings.FirstOrDefault(s => s.Name == "language")?.Value is { } chosen && Texts.IsKnown(chosen) ? chosen : Texts.English;

	/// <summary>Raised with the name of the part of the page that may have changed, such as "bans".</summary>
	public event Action<string>? Changed;

	/// <summary>Raised for everything that is added to the server's history.</summary>
	public event Action<AddonEvent>? Happened;

	public void Announce(string part) => Changed?.Invoke(part);

	/// <summary>Where the addon looks for modules.</summary>
	public async Task<string> ModulesFolderAsync(CancellationToken cancel) => await AddonFolderAsync(cancel) + "/modules";

	/// <summary>The addon's own folder, for the gamemode that runs now.</summary>
	public Task<string> AddonFolderAsync(CancellationToken cancel) => _addon.FolderAsync(cancel);

	private long _cleanedAt;
	private int _cleanedFor;

	/// <summary>Deletes chat, kills and building that are too old. Looks once an hour, and when the number of days changes.</summary>
	public void DeleteOldLogs()
	{
		var days = Settings?.LogDays ?? 30;
		if (days < 1 || (days == _cleanedFor && Stopwatch.GetElapsedTime(_cleanedAt) < TimeSpan.FromHours(1))) return;
		(_cleanedAt, _cleanedFor) = (Stopwatch.GetTimestamp(), days);
		_database.DeleteLogs(Id, Now() - days * 86400L);
	}

	public void UseConfig(ServerConfig config)
	{
		Config = config;
		Announce("server");
	}

	/// <summary>Writes something the panel did into this server's history.</summary>
	public void Log(string type, Actor? actor, Text message, string? steamId = null, string? name = null)
	{
		var e = _database.AddPanelActivity(Id, type, actor, message, steamId, name, Language);
		Announce("activity");
		Happened?.Invoke(e);
	}

	/// <summary>Whether this is another value than the last time, also if the panel restarted in between.</summary>
	public bool IsNews(string about, string value)
	{
		if (_database.GetSetting($"{about}.{Id}") == value) return false;
		try { _database.SetSetting($"{about}.{Id}", value); }
		catch (DatabaseException) { } // Then it is news once more after the panel was started again.
		return true;
	}

	public string DisplayName => Snapshot?.Server is { Length: > 0 } name && Status == ServerStatus.Online ? name : Config.Name;

	public ServerStatus Status
	{
		get
		{
			if (IsHeard) return _isOutdated ? ServerStatus.Outdated : _addonProblem is not null ? ServerStatus.Unprotected : ServerStatus.Online;
			if (!Config.IsLocal && Trouble is not null) return ServerStatus.Unreachable;
			if (Power is { IsRunning: true } power)
				return DateTimeOffset.UtcNow - (power.StartedAt ?? DateTimeOffset.MinValue) < _patience.Start ? ServerStatus.Starting : ServerStatus.Unprotected;

			// Started some other way. When that was isn't known, so count from when it was first seen.
			if (!_connection.RunsElsewhere) { _silentSince = null; return ServerStatus.Offline; }
			_silentSince ??= DateTimeOffset.UtcNow;
			return DateTimeOffset.UtcNow - _silentSince < _patience.Start ? ServerStatus.Starting : ServerStatus.Unprotected;
		}
	}

	/// <summary>
	/// Whether the addon is alive. A heartbeat can look recent and still be from a server that has just ended. If the panel can
	/// tell when that was, it doesn't count.
	/// </summary>
	private bool IsHeard
	{
		get
		{
			if (_heardAt is not { } heard || Now() - heard > _patience.Heartbeat.TotalSeconds + _connection.Pace.TotalSeconds * 2) return false;
			if (Power is not { } power) return true;
			if (power.IsRunning) return !(heard < power.StartedAt?.ToUnixTimeSeconds());
			return !power.SeesEverything && !(heard <= power.StoppedAt?.ToUnixTimeSeconds());
		}
	}

	private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	/// <summary>Takes note of a sign of life with a time from the server's clock, which can be wrong.</summary>
	private void HearFrom(long at)
	{
		var now = Now();
		if (_connection.SharesClock) { _heardAt = at; return; }
		if (at == _theirLast) return;

		// The first one may be old. A later one was written since the last look, so it shows what their clock says now.
		if (_theirLast is not null) _ahead = Math.Abs(at - now) > ClockSlack ? at - now : 0;
		_theirLast = at;
		_heardAt = Math.Min(at - _ahead, now);
	}

	/// <summary>
	/// Looks for a sign of life again if the last time was a while ago. Taking over a lot of events can take longer than a server may be silent, most of all
	/// with a slow database. Without this, a server that runs would then count as offline.
	/// </summary>
	private async Task ListenAsync(CancellationToken cancel)
	{
		if (Stopwatch.GetElapsedTime(_listenedAt) < _patience.Heartbeat / 3) return;
		_listenedAt = Stopwatch.GetTimestamp();
		if (_connection.ReadsAreLogged)
		{
			if (await _addon.WrittenAsync(cancel) is { } written) HearFrom(written.ToUnixTimeSeconds());
		}
		else if ((await _addon.ReadHeartbeatAsync(cancel)).Snapshot is { } snapshot) HearFrom(snapshot.At);
	}

	/// <summary>Whether the server's plugin is connected to the panel.</summary>
	public bool IsLinked => _connection.IsLinked;
	private bool _isLinked;

	/// <summary>Reads whatever changed since last time. A host that can't be reached is remembered, not thrown.</summary>
	public async Task RefreshAsync(CancellationToken cancel)
	{
		await _refresh.WaitAsync(cancel);
		try
		{
			var (before, wasLinked) = (Trouble, _isLinked);
			_isLinked = _connection.IsLinked;
			try
			{
				await LookAsync(cancel);
				(_failure, _failures) = (null, 0);
				await SendHeldAsync(cancel); // Again, because the look can end before that when there is no news.
				await ListenAsync(cancel);
			}
			catch (ProblemException e) { (_failure, _failures, _failedAt) = (e, _failures + 1, Stopwatch.GetTimestamp()); }
			if (Trouble != before || _isLinked != wasLinked) Announce("server");
			NoticeStatus();
		}
		finally { _refresh.Release(); }
	}

	private async Task LookAsync(CancellationToken cancel)
	{
		await _connection.LookAsync(cancel);
		_lookedAt = _listenedAt = Stopwatch.GetTimestamp();
		if (_connection.ReadsAreLogged && !await IsWorthReadingAsync(cancel)) return;

		_hasNews = false; // Before reading, so that anything from now on counts again.
		_readAt = Now();
		var (heartbeat, snapshot) = await _addon.ReadHeartbeatAsync(cancel);
		_failure = null; // The server can be reached, so people can go on while the panel catches up. That can take a while.
		if (!Understands(heartbeat, snapshot)) return;
		await SendHeldAsync(cancel);
		if (snapshot is not null && (snapshot.At != Snapshot?.At || snapshot.Seq != Snapshot.Seq))
		{
			if (!_connection.ReadsAreLogged) HearFrom(snapshot.At);
			Snapshot = snapshot;
			Announce("server");
		}

		// These are read even when the server is off, so the panel still knows who may sign in.
		Ranks = await NewerAsync(Ranks, "ranks", snapshot, snapshot?.RanksRev, cancel);
		Bans = await NewerAsync(Bans, "bans", snapshot, snapshot?.BansRev, cancel);
		Gags = await NewerAsync(Gags, "gags", snapshot, snapshot?.GagsRev, cancel);
		Mutes = await NewerAsync(Mutes, "mutes", snapshot, snapshot?.MutesRev, cancel);
		Jails = await NewerAsync(Jails, "jails", snapshot, snapshot?.JailsRev, cancel);
		History = await NewerAsync(History, "history", snapshot, snapshot?.HistoryRev, cancel);
		Reports = await NewerAsync(Reports, "reports", snapshot, snapshot?.ReportsRev, cancel);
		Settings = await NewerAsync(Settings, "settings", snapshot, snapshot?.SettingsRev, cancel);
		if (snapshot is not null && _have.GetValueOrDefault("about") != (snapshot.Epoch, snapshot.AboutRev) && await _addon.ReadAsync<About>("about.msg", cancel) is { } about)
		{
			About = about;
			_have["about"] = (snapshot.Epoch, snapshot.AboutRev);
			_uncopied["about"] = about;
			Announce("settings");
		}

		// The panel goes on with what it read, also when it can't write it down now. The events stay on the server until then.
		_isUnsaved = true;
		try
		{
			if (_database.IsWorthTrying)
			{
				foreach (var (name, list) in _uncopied.ToList())
				{
					_database.Remember(Id, name, list);
					_uncopied.Remove(name);
				}
				if (Snapshot is not null) await ReadEventsAsync(Snapshot, cancel);
				_isUnsaved = false;
			}
		}
		catch (DatabaseException) { }
		if (_isUnsaved && Snapshot is not null) await FindAnswersAsync(Snapshot, cancel);
	}

	/// <summary>Whether the panel read something that it couldn't write down, because its database is away.</summary>
	private bool _isUnsaved;

	/// <summary>Lists that were read, but of which there is no copy in the database yet.</summary>
	private readonly Dictionary<string, object?> _uncopied = [];

	/// <summary>
	/// Whether the panel can go on with the addon's other files. It can't when either side is too old for the other, or when the
	/// addon says that it couldn't start.
	/// </summary>
	private bool Understands(byte[]? file, Snapshot? snapshot)
	{
		var isOutdated = Frame.VersionOf(file) is { } version && version != Frame.Version;
		if (snapshot is null && !isOutdated) return true; // There is none, or it is only half there. The lists may still be readable.

		Text? problem = !isOutdated ? snapshot!.Problem is { } theirs ? Text.Raw(theirs) : null : Frame.VersionOf(file) > Frame.Version
			? (Text)$"The addon on this server is newer than the panel, so the panel can't work with it. Update the panel. In the game, everything still works."
			: $"The addon on this server is older than the panel, so the panel can't work with it. Update the addon, then restart the server. In the game, everything still works.";
		var isNew = _heartbeat is not null && !file.AsSpan().SequenceEqual(_heartbeat);
		_heartbeat = file;
		if (problem != _addonProblem) Announce("server");
		(_addonProblem, _isOutdated) = (problem, isOutdated);
		if (problem is null) return true;

		// The time in a file from another version can't be read. That the file changes shows that the addon is alive.
		if (_connection.ReadsAreLogged) return false;
		if (!isOutdated) HearFrom(snapshot!.At);
		else if (isNew) _heardAt = Now();
		return false;
	}

	/// <summary>
	/// Where the host logs every read, the folder's listing shows that the addon is alive. The files are only read when the
	/// addon said there is news, and now and then in case that was missed.
	/// </summary>
	private async Task<bool> IsWorthReadingAsync(CancellationToken cancel)
	{
		if (await _addon.WrittenAsync(cancel) is not { } written) return false;
		var isNew = written != _written;
		_written = written;
		HearFrom(written.ToUnixTimeSeconds());

		if (_heartbeat is null || _hasNews || _isBehind || (_isUnsaved && _database.IsWorthTrying)) return true;
		return isNew && Now() - _readAt >= (Power is { HearsConsole: true } ? _patience.QuietRead : _patience.DeafRead).TotalSeconds;
	}

	/// <summary>
	/// Reads a list again if it changed. The same revision in another run of the server can be another list, because a host may have put back
	/// older files in between.
	/// </summary>
	private async Task<T?> NewerAsync<T>(T? have, string name, Snapshot? snapshot, long? rev, CancellationToken cancel) where T : class, IStateFile
	{
		var wasRead = _have.TryGetValue(name, out var edition);
		if (have is not null && wasRead && (snapshot is null || edition == (snapshot.Epoch, rev))) return have;
		var read = await _addon.ReadAsync<T>($"state/{name}.msg", cancel);
		if (read is not null) _have[name] = (snapshot?.Epoch, read.Rev);
		else if (have is null || wasRead || _connection.Trouble is not null) return have;

		// If the server can be reached and has no such list, what the panel remembers isn't true any more. A folder that is missing says nothing: it may
		// be on a drive that isn't there yet.
		_uncopied[name] = read;
		Announce(name);
		return read;
	}

	private void NoticeStatus()
	{
		ServerStatus status;
		ServerStatus? before;
		lock (_noticing)
		{
			(status, before) = (Status, _lastStatus);
			if (status == before) return;
			_lastStatus = status;
		}
		if (status == ServerStatus.Unprotected)
			Log("panel.unprotected", null, $"Bans are not being enforced. {AddonProblem ?? $"The server is running but the Boxkeeper addon isn't answering."}");
		else if (status == ServerStatus.Outdated) Log("panel.outdated", null, AddonProblem ?? $"The panel and the addon are too far apart.");
		else if (before is null) { } // The panel only just started, so this isn't news.
		else if (status == ServerStatus.Online) Log("panel.up", null, $"The server is online.");
		else if (status == ServerStatus.Offline) Log("panel.down", null, Power is null ? (Text)$"The addon stopped answering, so the server is probably offline." : $"The server went offline.");
		else if (status == ServerStatus.Unreachable) Log("panel.unreachable", null, $"The panel lost touch with the server. {Trouble}");
		Announce("server");
	}

	private async Task ReadEventsAsync(Snapshot snapshot, CancellationToken cancel)
	{
		_isBehind = false;
		var last = _database.LastSeq(Id, snapshot.Epoch);
		if (snapshot.Epoch == _epoch && last >= snapshot.Seq) return;
		var known = _database.LastEpoch(Id);

		// Listed at most once, and only when it is needed.
		List<string>? there = null;
		var isSlow = _connection.ReadsAreLogged;
		var newest = EventFile.NameOf(snapshot.Epoch, snapshot.Seq);
		IEnumerable<string> files;
		if (snapshot.Epoch == _epoch && (snapshot.Seq - 1) / EventFile.Size - last / EventFile.Size < FewFiles)
			files = Enumerable.Range(0, (int)((snapshot.Seq - 1) / EventFile.Size - last / EventFile.Size) + 1).Select(i => EventFile.NameOf(snapshot.Epoch, last + 1 + i * EventFile.Size));
		else
		{
			there = [.. await _addon.ListAsync("events", cancel)];
			files = Missed(there, known, snapshot.Epoch, isSlow ? FirstFiles : int.MaxValue);

			// The addon deletes the oldest files first. If the last one that was read is gone, others after it may be too.
			if (known is not null && !there.Contains(EventFile.NameOf(known, _database.LastSeq(Id, known)))) _hasGap = true;
		}

		var read = 0;
		foreach (var file in files)
		{
			// The newest file is written again with every event, so giving up on one copy doesn't mean giving up on the next.
			var copy = file == newest ? $"{file} {snapshot.Seq}" : file;
			if (_unreadable.TryGetValue(copy, out var noticed) && noticed is null) continue;
			if (isSlow && ++read > FilesAtOnce) { _isBehind = true; return; }

			var found = await _addon.ReadAsync<EventFile>("events/" + file, cancel);
			if (found?.Events is null || found.Epoch != EventFile.Parse(file)?.Epoch)
			{
				there ??= [.. await _addon.ListAsync("events", cancel)];
				if (!there.Contains(file)) { _unreadable[copy] = null; continue; }

				// It may still be arriving, so wait a little before skipping it.
				if (_unreadable.TryAdd(copy, DateTimeOffset.UtcNow) || DateTimeOffset.UtcNow - _unreadable[copy] < _patience.Event) { _isBehind = true; return; }
				_unreadable[copy] = null;
				if (file != newest) _hasGap = true;
				_logger.LogWarning("Skipped the damaged events in {File}.", file);
				continue;
			}
			_unreadable.Remove(copy);
			if (known is not null && found.Events.FirstOrDefault()?.Seq > _database.LastSeq(Id, found.Epoch) + 1) _hasGap = true;
			Take(found);
			await ListenAsync(cancel);
		}
		if (_epoch == snapshot.Epoch) return;
		_epoch = snapshot.Epoch;
		_unreadable.Clear();
	}

	/// <summary>
	/// The files with events the panel may not have yet, in order: from the last run of the server that it knows, the ones after that and the
	/// current one.
	/// </summary>
	/// <param name="known">The last run that the panel has events from, if any.</param>
	/// <param name="first">How many files to go back when the panel knows none.</param>
	private IEnumerable<string> Missed(List<string> there, string? known, string current, int first)
	{
		// A run after the current one has only just begun, so its turn comes with its own heartbeat. If the server's clock was set back, that can't be told.
		var isInOrder = known is null || string.CompareOrdinal(known, current) <= 0;
		bool IsMissed(string run) => run == current
			|| ((known is null || string.CompareOrdinal(run, known) >= 0) && (!isInOrder || string.CompareOrdinal(run, current) < 0));

		var missed = there.Select(name => (Name: name, File: EventFile.Parse(name))).Where(f => f.File is not null)
			.GroupBy(f => f.File!.Value.Epoch).Where(run => IsMissed(run.Key))
			.OrderBy(run => run.Key == current).ThenBy(run => run.Key, StringComparer.Ordinal)
			.SelectMany(run =>
			{
				var last = _database.LastSeq(Id, run.Key);
				return run.Where(f => f.File!.Value.Last > last).Select(f => f.Name).Order(StringComparer.Ordinal);
			}).ToList();
		return known is null ? missed.TakeLast(first) : missed;
	}

	/// <summary>Adds events to the history, and hands out the answers among them.</summary>
	private void Take(EventFile file)
	{
		var last = _database.LastSeq(Id, file.Epoch);
		var events = file.Events.Where(e => e is { Type: not null } && e.Seq > last).ToList();

		// Before the events, so that it stands where the missing ones would have been.
		var gap = !_hasGap || events.Count == 0 ? null : Database.LineOf("panel.gap", null,
			$"Something may be missing here. The server no longer had everything from the time when the panel couldn't reach it, or a file was damaged.", Language);
		var added = _database.AddEvents(Id, file.Epoch, events, gap);
		if (added.Count > 0) Announce("activity");
		if (gap is not null)
		{
			_hasGap = false;
			Happened?.Invoke(gap);
		}
		foreach (var e in added)
		{
			Happened?.Invoke(e);
			Answer(e);
		}
	}

	/// <summary>Looks for answers in the newest events, without taking those over. Whoever waits for one doesn't need the database.</summary>
	private async Task FindAnswersAsync(Snapshot snapshot, CancellationToken cancel)
	{
		foreach (var seq in new[] { snapshot.Seq, snapshot.Seq - EventFile.Size }.Where(s => s > 0))
		{
			if (_waiting.IsEmpty) return;
			if (await _addon.ReadAsync<EventFile>("events/" + EventFile.NameOf(snapshot.Epoch, seq), cancel) is not { Events: { } events }) continue;
			foreach (var e in events.Where(e => e is not null)) Answer(e);
		}
	}

	/// <summary>Hands out the addon's answer to a command, if this is one.</summary>
	private void Answer(AddonEvent e)
	{
		if (e.Type == "command.result" && e.Command is not null && _waiting.TryRemove(e.Command, out var waiting))
			waiting.TrySetResult(e.Ok == true ? CommandOutcome.Done(Text.Raw(e.Message ?? "Done.")) with { Count = e.Count } : CommandOutcome.Refused(Text.Raw(e.Message ?? "Refused.")));
	}

	/// <summary>Sends a command and waits a moment for the addon's answer.</summary>
	/// <param name="key">What the asker may do, when that is a program. Nothing that it asks for is kept until later.</param>
	public async Task<CommandOutcome> SendAsync(Actor actor, string type, CommandArgs args, CancellationToken cancel, KeyRights? key = null)
	{
		var online = Status == ServerStatus.Online;
		var canWait = key is null && CanWait.Contains(type);
		if (AddonProblem is { } problem && (_isOutdated || !canWait)) return CommandOutcome.Refused(problem);
		if (!canWait && !online) return CommandOutcome.Refused($"The server isn't answering, so that can't be done now.");
		var canBeHeld = key is null && CanBeHeld.ContainsKey(type);
		if (_failure is { } failure && !online && !canBeHeld) return CommandOutcome.Refused(failure.Text);

		var id = Guid.NewGuid().ToString("N");
		var theirNow = Now() + _ahead;
		var command = new Command(id, theirNow, theirNow + (canWait ? QueueLifetime : ShortLifetime), actor, type, args) { Language = Texts.Current, Key = key };
		var held = new HeldCommand($"{NextFileTime():D13}-{id}.msg", command);
		if (_failure is not null && canBeHeld) return Hold(held);

		// What was asked for earlier goes first. Otherwise an old ban could arrive after the unban that was meant to end it.
		await SendHeldAsync(cancel);
		if (_hasHeld && canBeHeld) return Hold(held);

		var waiting = new TaskCompletionSource<CommandOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
		_waiting[id] = waiting;
		try
		{
			await _addon.WriteAsync("inbox/" + held.File, command, cancel);
			if (!online) return CommandOutcome.Queued(AddonProblem is null ? (Text)$"The server is off. This will be done when it starts." : $"The addon isn't working now. This will be done when it does.");
			return await AnswerAsync(waiting.Task, cancel);
		}
		catch (TimeoutException)
		{
			return CommandOutcome.Queued(NoAnswerYet);
		}
		catch (ProblemException e) when (canBeHeld)
		{
			// The connection may have broken just now. Keep the command first, so that it can't get lost, and then see whether that is so.
			var outcome = Hold(held);
			await RefreshAsync(CancellationToken.None);
			if (_failure is not null) return outcome;
			return await LetGoAsync(id, CancellationToken.None) ? CantWrite(e) : CommandOutcome.Queued(NoAnswerYet);
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException or ProblemException) { return CantWrite(e); }
		finally { _waiting.TryRemove(id, out _); }
	}

	private static Text NoAnswerYet => $"The server hasn't answered yet. This will be done when it does.";

	private static CommandOutcome CantWrite(Exception e) => CommandOutcome.Refused($"The panel couldn't reach the server's files: {e.Said()}");

	/// <summary>The commands that wait until the server can be reached, in the order they were given.</summary>
	public IReadOnlyList<HeldCommand> Held => _database.Held(Id);

	private CommandOutcome Hold(HeldCommand held)
	{
		_database.Hold(Id, held);
		_hasHeld = true;
		Announce("waiting");
		return CommandOutcome.Queued($"The panel can't reach the server now. This is saved, and will be sent when it can.");
	}

	/// <summary>Takes back a waiting command. Returns false when it is too late for that.</summary>
	public async Task<bool> LetGoAsync(string id, CancellationToken cancel)
	{
		await _sendingHeld.WaitAsync(cancel);
		try
		{
			if (_sent.Contains(id) || !_database.LetGo(Id, id)) return false;
			Announce("waiting");
			return true;
		}
		finally { _sendingHeld.Release(); }
	}

	/// <summary>Commands that waited and were sent, but are still on the list because the database is away.</summary>
	private readonly HashSet<string> _sent = [];

	/// <summary>
	/// Sends the commands that were waiting. If the panel ends in between, one of them may be sent again. It keeps its ID, so the addon still runs it once.
	/// </summary>
	private async Task SendHeldAsync(CancellationToken cancel)
	{
		if ((!_hasHeld && _sent.Count == 0) || _isOutdated) return;
		await _sendingHeld.WaitAsync(cancel);
		try
		{
			_hasHeld = false; // Before looking, so that anything from now on counts again.
			foreach (var (file, command) in _database.Held(Id))
			{
				if (!_sent.Contains(command.Id))
				{
					if (command.Expires > Now() + _ahead) await _addon.WriteAsync("inbox/" + file, command, cancel);
					else Log("panel.problem", command.Actor, $"The panel couldn't reach the server for a week, so this wasn't done: {Describe(command)}.");
					_sent.Add(command.Id);
				}
				try { _database.LetGo(Id, command.Id); }
				catch (DatabaseException) { continue; } // It is off the list later.
				_sent.Remove(command.Id);
				Announce("waiting");
			}
		}
		catch (Exception e)
		{
			_hasHeld = true;
			if (e is not (ProblemException or IOException or UnauthorizedAccessException)) throw;
			_logger.LogDebug(e, "Couldn't send everything that waits for {Server}.", Id);
		}
		finally { _sendingHeld.Release(); }
	}

	/// <summary>Says what a waiting command does, such as "Ban Sam".</summary>
	public Text Describe(Command command)
	{
		var (id, name) = (command.Args.SteamId, command.Args.Name);
		var whom = id is null ? "#" + command.Args.Number : string.IsNullOrWhiteSpace(name) ? KnownName(id) ?? id : name;
		if (command is { Type: "rank.set", Args.Rank: { } rank }) return $"Set the rank of {whom} to {rank}";
		return CanBeHeld.TryGetValue(command.Type, out var say) ? say(whom) : Text.Raw($"{command.Type} {whom}");
	}

	/// <summary>Waits for the addon's answer. When nothing would say that it has arrived, looks for it more often than usual.</summary>
	private async Task<CommandOutcome> AnswerAsync(Task<CommandOutcome> answer, CancellationToken cancel)
	{
		var most = _patience.Reply + _connection.Pace * 2;
		if (_connection.Pace <= _patience.QuickLook) return await answer.WaitAsync(most, cancel);

		var step = _patience.QuickLook * (Power is { HearsConsole: true } ? 4 : 1);
		var started = Stopwatch.GetTimestamp();
		while (true)
		{
			try { return await answer.WaitAsync(step, cancel); }
			catch (TimeoutException) when (Stopwatch.GetElapsedTime(started) < most)
			{
				_hasNews = true;
				await RefreshAsync(cancel);
			}
		}
	}

	/// <summary>Milliseconds, but never the same twice, so commands sent together keep their order.</summary>
	private long NextFileTime()
	{
		while (true)
		{
			var last = Interlocked.Read(ref _lastSentMs);
			var next = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), last + 1);
			if (Interlocked.CompareExchange(ref _lastSentMs, next, last) == last) return next;
		}
	}

	// Rank rules. The addon has the final say. These decide who may open the panel and which buttons they see.

	/// <summary>
	/// Someone's rank. If they are being demoted while the panel can't reach the server, that counts at once. Being promoted doesn't, because only
	/// the addon can decide that.
	/// </summary>
	public Rank? RankOf(string steamId) => Stronger(OwnRankOf(steamId), steamId);

	/// <summary>
	/// The strongest of the rank that someone has on this server and the ones they have on several. Those come from the panel's own list, so they
	/// count while the server is off, and the server can't change them.
	/// </summary>
	private Rank? Stronger(Rank? own, string steamId)
	{
		foreach (var user in (SharedStaff()?.Users ?? []).Where(u => u.SteamId == steamId && (u.Until == 0 || u.Until > Now())))
			if (FindRank(user.Rank) is { } rank && rank.Immunity > (own?.Immunity ?? -1)) own = rank;
		return own;
	}

	/// <summary>A rank by its ID. One that several servers share comes before the server's own.</summary>
	public Rank? FindRank(string? id) =>
		SharedStaff()?.Ranks.FirstOrDefault(r => r.Id == id) ?? Ranks?.Ranks.FirstOrDefault(r => r.Id == id) ?? (id == SharingConfig.Owner.Id ? SharingConfig.Owner : null);

	/// <summary>The ranks that count here: the shared ones, and the server's own that they don't replace.</summary>
	public List<Rank> AllRanks
	{
		get
		{
			var shared = SharedStaff()?.Ranks ?? [];
			return [.. shared, .. (Ranks?.Ranks ?? []).Where(r => shared.All(s => s.Id != r.Id))];
		}
	}

	private Rank? OwnRankOf(string steamId)
	{
		var rank = ConfirmedRankOf(steamId);
		if (rank is null || !_hasHeld) return rank;

		// The addon refuses changes to people of the same rank or higher. Counting them here would let someone lock out their superiors.
		bool IsAllowed(Actor by) => by.Kind == "console" || Stronger(ConfirmedRankOf(by.SteamId!), by.SteamId!)?.Immunity > rank.Immunity;
		var change = Held.Select(h => h.Command).LastOrDefault(c => c.Type == "rank.set" && c.Args.SteamId == steamId && IsAllowed(c.Actor));
		return change is not null && FindRank(change.Args.Rank?.ToLowerInvariant()) is { } next && next.Immunity < rank.Immunity ? next : rank;
	}

	private Rank? ConfirmedRankOf(string steamId)
	{
		var user = Ranks?.Users.FirstOrDefault(u => u.SteamId == steamId);
		var id = user is not null && user.Until != 0 && user.Until <= Now() ? user.After : user?.Rank;

		// The game's own admins count as admins to the addon, but only while it can see them.
		if (id is null && Status == ServerStatus.Online && Snapshot?.Players.FirstOrDefault(p => p.SteamId == steamId)?.Rank is "admin" or "owner") id = Snapshot.Players.First(p => p.SteamId == steamId).Rank;
		return FindRank(id ?? "player");
	}

	public IReadOnlySet<string> PermissionsOf(string steamId)
	{
		var all = new HashSet<string>();
		var rank = RankOf(steamId);
		for (var depth = 0; rank is not null && depth < 10; depth++)
		{
			all.UnionWith(rank.Permissions);
			rank = rank.Inherits is { } parent ? FindRank(parent) : null;
		}
		return all;
	}

	public string? KnownName(string steamId) =>
		Ranks?.Users.FirstOrDefault(u => u.SteamId == steamId)?.Name ?? SharedStaff()?.Users.FirstOrDefault(u => u.SteamId == steamId)?.Name ?? Snapshot?.Players.FirstOrDefault(p => p.SteamId == steamId)?.Name;

	public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
