using System.Text.Json;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;

namespace FakeServer;

/// <summary>Does what the real addon does with the files, with simpler rules. The real rules are tested in the game.</summary>
public sealed class FakeAddon : IDisposable
{
	private readonly string _root;
	private readonly string _epoch;
	private readonly string _game;
	private readonly HashSet<string> _handled = [];
	private readonly Lock _lock = new();
	private Timer? _timer;
	private long _seq;
	private List<AddonEvent> _written = [];
	private readonly List<AddonEvent> _before = [];

	/// <summary>The revision of all lists. Real ones start from the clock too, so they never repeat after a reset.</summary>
	public long Rev { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

	/// <summary>The version of the protocol that it says it uses.</summary>
	public int Version { get; set; } = Frame.Version;

	/// <summary>Why it can't start, if it can't.</summary>
	public string? Problem { get; set; }

	/// <summary>What the server calls itself.</summary>
	public string Name { get; set; } = "Fake server";

	/// <summary>Stands for this run of the server.</summary>
	public string Epoch => _epoch;

	public List<Punishment> Bans { get; } = [];
	public List<Punishment> Gags { get; } = [];
	public List<Punishment> Mutes { get; } = [];
	public List<Punishment> Jails { get; } = [];
	public List<RankedUser> Users { get; } = [];
	public List<OnlinePlayer> Players { get; } = [];
	public List<HistoryRecord> History { get; } = [];
	public List<Report> Reports { get; } = [];
	public List<AllowedPlayer> Allowed { get; } = [];
	public Dictionary<string, string> Settings { get; } = new() { ["whitelist"] = "off", ["warnings"] = "3 kick, 4 ban 1d", ["warningdays"] = "30", ["evaders"] = "tell", ["computerids"] = "on", ["menukey"] = "F8", ["reasons"] = "Prop spam 1d, Rude names", ["appeal"] = "off", ["pm"] = "everyone", ["logs"] = "chat, kills, building", ["logdays"] = "30", ["limit.props.player"] = "off",
		["sandbox.protection"] = "on", ["sandbox.lag"] = "freeze", ["sandbox.blocked"] = "off", ["sandbox.allow.pvp"] = "on", ["sandbox.limit.thrusters"] = "50", ["sandbox.limit.wheels"] = "50" };

	/// <summary>The settings that can only have a few values.</summary>
	private static readonly Dictionary<string, List<string>> Choices = new() { ["whitelist"] = ["on", "off"], ["computerids"] = ["on", "off"], ["evaders"] = ["tell", "kick", "off"], ["pm"] = ["everyone", "staff", "off"], ["sandbox.protection"] = ["on", "off"], ["sandbox.lag"] = ["freeze", "tell", "off"], ["sandbox.allow.pvp"] = ["on", "off"] };

	/// <summary>Settings of the gamemode itself, with a heading.</summary>
	private static readonly Dictionary<string, (string Title, string Group)> OfTheGame = new()
	{
		["sandbox.allow.pvp"] = ("Allow PvP", "Sandbox: Players"), ["sandbox.limit.thrusters"] = ("Max Thrusters", "Sandbox: Limits"), ["sandbox.limit.wheels"] = ("Max Wheels", "Sandbox: Limits"),
	};

	/// <summary>The modules it has loaded. Null for an addon from before there were any.</summary>
	public List<AboutModule>? Modules { get; set; } = [];
	public List<Command> Received { get; } = [];

	/// <summary>Limits for ranks, such as "ban.moderator" for their longest ban in minutes.</summary>
	public Dictionary<string, int> Limits { get; } = [];

	/// <summary>Whether it can share punishments and ranks. An older addon can't.</summary>
	public bool Shares { get; set; } = true;

	/// <summary>Whether it knows about computers on several servers. An older addon doesn't.</summary>
	public bool KnowsComputers { get; set; } = true;

	/// <summary>How to recognise them, without the list. Null while nobody asked it to.</summary>
	public ComputerNetwork? Network { get; private set; }

	/// <summary>The banned players' computers that it got.</summary>
	public List<BannedComputer> Banned { get; private set; } = [];

	/// <summary>Whether it understands programs with a key. An older addon doesn't.</summary>
	public bool KnowsKeys { get; set; } = true;

	/// <summary>Whether it knows about ranks for playing. An older addon doesn't.</summary>
	public bool KnowsEarned { get; set; } = true;

	/// <summary>Who has a rank for playing.</summary>
	public Dictionary<string, string> Earned { get; private set; } = [];
	private long _earnedRev;

	/// <summary>The shared ranks and staff that it got.</summary>
	public RankFile Shared { get; private set; } = new(0, [], []);

	/// <summary>The punishments that staff ended, by list.</summary>
	public Dictionary<string, List<Lifted>> Lifted { get; } = new() { ["bans"] = [], ["gags"] = [], ["mutes"] = [] };

	/// <summary>The highest number that any of the lists has seen.</summary>
	public long Last { get; set; }

	/// <summary>Stop answering, as when the game refuses to load the addon.</summary>
	public bool Silent { get; set; }

	/// <summary>How far the server's clock is ahead.</summary>
	public TimeSpan Ahead { get; set; }

	/// <summary>Raised with each line for the server's console.</summary>
	public event Action<string>? Said;

	/// <summary>Raised after a file is on the disk, with its name such as "state/bans.msg". The real addon hands these to the plugin.</summary>
	public event Action<string, byte[]>? Wrote;
	private long _saidSeq, _newsSeq;

	public List<Rank> Ranks { get; } =
	[
		new("owner", "Owner", 100, null, ["*"]),
		new("admin", "Admin", 75, "moderator", ["boxkeeper.unban", "boxkeeper.ranks", "boxkeeper.whitelist", "boxkeeper.announce", "boxkeeper.slay", "boxkeeper.log", "panel.server"]),
		new("moderator", "Moderator", 50, "player", ["panel.access", "boxkeeper.kick", "boxkeeper.ban", "boxkeeper.warn", "boxkeeper.gag", "boxkeeper.mute", "boxkeeper.notes", "boxkeeper.alts", "boxkeeper.reports", "boxkeeper.staff", "boxkeeper.freeze", "boxkeeper.props"]),
		new("player", "Player", 0, null, []),
	];

	private static readonly List<AboutCommand> Commands =
	[
		new("kick", "boxkeeper.kick", "player reason", "Kick", "Remove a player from the server.", true),
		new("ban", "boxkeeper.ban", "player length reason", "Ban", "Ban a player.", false),
		new("ban.edit", "boxkeeper.ban", "player length? reason", "Change ban", "Change a ban's length or reason.", false, "Leave a field empty to keep what it is now."),
		new("unban", "boxkeeper.unban", "player", "Unban", "End a ban.", false),
		new("warn", "boxkeeper.warn", "player reason", "Warn", "Warn a player.", false),
		new("gag", "boxkeeper.gag", "player length? reason", "Gag", "Stop a player from using text chat.", false),
		new("ungag", "boxkeeper.gag", "player", "Ungag", "Let a player use text chat again.", false),
		new("mute", "boxkeeper.mute", "player length? reason", "Mute", "Stop a player's voice from being heard.", false),
		new("unmute", "boxkeeper.mute", "player", "Unmute", "Let a player be heard again.", false),
		new("jail", "boxkeeper.freeze", "player length? reason", "Jail", "Keep a player in one small place.", true),
		new("unjail", "boxkeeper.freeze", "player", "Let out of jail", "Let a player out of jail.", false),
		new("note", "boxkeeper.notes", "player text", "Add note", "Add a note only staff can see.", false),
		new("record.remove", "boxkeeper.notes", "number", null, "Remove your own warning or note by its number.", false),
		new("rank.set", "boxkeeper.ranks", "player rank length?", "Set rank", "Give a player a rank.", false),
		new("rank.save", "boxkeeper.ranks.edit", "", null, "Create or change ranks.", false),
		new("rank.delete", "boxkeeper.ranks.edit", "", null, "Delete ranks.", false),
		new("whitelist.add", "boxkeeper.whitelist", "player", null, "Let someone join while the whitelist is on.", false),
		new("whitelist.remove", "boxkeeper.whitelist", "player", null, "Take someone off the whitelist.", false),
		new("settings.set", "boxkeeper.settings", "name value", null, "Change a setting.", false),
		new("modules.load", "boxkeeper.settings", "", null, "Load the modules again.", false),
		new("pm", null, "player text", "Message", "Send a player a private message.", true),
		new("report", null, "player text", "Report", "Tell staff about a player.", false),
		new("alts", "boxkeeper.alts", "player", null, "See other accounts on a player's computer.", false),
		new("report.claim", "boxkeeper.reports", "number", null, "Say that you're dealing with a report.", false),
		new("report.close", "boxkeeper.reports", "number text?", null, "Finish a report.", false),
		new("staff.say", "boxkeeper.staff", "text", null, "Talk to the other staff.", false),
		new("announce", "boxkeeper.announce", "text", null, "Show a message to everyone.", false),
		new("tell", "boxkeeper.announce", "player text", null, "Show a message to one player.", true),
		new("goto", "boxkeeper.goto", "player", "Go to", "Go to a player.", true),
		new("freeze", "boxkeeper.freeze", "players", "Freeze", "Hold a player still.", true),
		new("unfreeze", "boxkeeper.freeze", "players", "Unfreeze", "Let a frozen player move again.", true),
		new("slay", "boxkeeper.slay", "players", "Slay", "Kill a player.", true),
		new("strip", "boxkeeper.slay", "players", "Take weapons", "Take a player's weapons and tools.", true),
		new("hp", "boxkeeper.god", "players value", "Set health", "Set a player's health, from 1 to 1000.", true, "From 1 to 1000. Players usually have 100."),
		new("props.clean", "boxkeeper.props", "players", "Remove props", "Remove everything a player spawned.", false),
		new("props.freezeall", "boxkeeper.props", "", null, "Stop everything that players spawned from moving.", false),
	];

	public FakeAddon(string serverFolder, string? epoch = null, string game = "facepunch.sandbox")
	{
		_root = Path.Combine([serverFolder, "data", .. game.Split('.'), "boxkeeper"]);
		_game = game;
		_epoch = epoch ?? $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():D13}{Guid.NewGuid():N}"[..21];
		foreach (var folder in new[] { "inbox", "events", "state" }) Directory.CreateDirectory(Path.Combine(_root, folder));
	}

	/// <summary>Something to look at for people who try the panel without the game.</summary>
	public void Fill()
	{
		var now = Now();
		var moe = new Actor("user", "76561197960265802", "Zoë 🎮");
		Players.Add(new OnlinePlayer("76561197960265801", "Alex", "player", 34, now - 4000) { Warnings = 2, Flags = ["gagged"] });
		Players.Add(new OnlinePlayer("76561197960265802", "Zoë 🎮", "moderator", 88, now - 620));
		Players.Add(new OnlinePlayer("76561197960265803", "<b>Sam</b>", "player", 151, now - 45));
		Users.Add(new RankedUser("76561197960265802", "Zoë 🎮", "moderator"));
		Gags.Add(new Punishment("76561197960265801", "Alex", "Shouting", moe, now - 600, now + 3000));
		Bans.Add(new Punishment("76561197960265804", "Casey", "Breaking everyone's builds", moe, now - 90000, 0, 4));
		History.Add(new HistoryRecord(4, "ban", "76561197960265804", "Casey", "Breaking everyone's builds", moe, now - 90000, 0));
		History.Add(new HistoryRecord(1, "warn", "76561197960265801", "Alex", "Prop spam", moe, now - 200000, 0));
		History.Add(new HistoryRecord(2, "warn", "76561197960265801", "Alex", "Prop spam again", moe, now - 100000, 0));
		History.Add(new HistoryRecord(3, "note", "76561197960265801", "Alex", "Promised to stop", moe, now - 99000, 0));
		Settings["evaders"] = "tell";
		Players[2].Flags.Add("possible ban evader");
		AddonEvent Before(string type, string steamId, string name, long ago, string message, string? reason = null) =>
			new(0, now - ago, type, null, steamId, name, reason, null, null, null, null, message);
		_before.AddRange([
			Before("player.join", "76561197960265804", "Casey", 95000, "Casey joined."),
			Before("player.computer", "76561197960265804", "Casey", 94998, "Casey plays on computer 3F2A91BC.") with { Computer = "3f2a91bc0123456789abcdef01234567" },
			Before("player.leave", "76561197960265804", "Casey", 90000, "Casey left after 2 hours (banned).", "banned"),
			Before("ban.refused", "76561197960265804", "Casey", 80000, "Casey tried to join but is banned."),
			Before("player.join", "76561197960265803", "Sam", 70000, "Sam joined."),
			Before("player.computer", "76561197960265803", "Sam", 69998, "Sam plays on computer 3F2A91BC.") with { Computer = "3f2a91bc0123456789abcdef01234567" },
			Before("evader.found", "76561197960265803", "Sam", 69998, "Sam may be getting around a ban. They use the same computer as Casey, who is banned.", "Breaking everyone's builds"),
			Before("player.leave", "76561197960265803", "Sam", 66000, "Sam left after 2 hours (kicked).", "kicked"),
			Before("log.chat", "76561197960265801", "Alex", 3000, "Alex: anyone want to build a bridge?"),
			Before("log.chat", "76561197960265803", "Sam", 40, "Sam: hello × 3"),
			Before("log.kill", "76561197960265801", "Alex", 35, "Sam killed Alex with MP5") with { Actor = new Actor("user", "76561197960265803", "Sam") },
			Before("log.pm", "76561197960265803", "Sam", 30, "Alex to Sam: please stop") with { Actor = new Actor("user", "76561197960265801", "Alex") },
			Before("log.spawn", "76561197960265801", "Alex", 20, "Alex spawned Wooden Crate × 8"),
		]);
		Reports.Add(new Report(1, "open", new Actor("user", "76561197960265803", "<b>Sam</b>"), "76561197960265801", "Alex", "Keeps blocking the door", now - 300, null, null, 0));
	}

	/// <summary>The Steam ID of the first of the players that <see cref="FillALot"/> makes up.</summary>
	public const long FirstOfMany = 76561197960300000;

	/// <summary>As many players, bans and records as a big server collects.</summary>
	public void FillALot()
	{
		var now = Now();
		var by = new Actor("user", "76561197960265802", "Zoë 🎮");
		static string Id(int i) => (FirstOfMany + i).ToString();
		static string Called(int i) => $"Player number {i}";
		Punishment Punish(int i) => new(Id(i), Called(i), "Broke everyone's builds and said that it was a joke", by, now - (i * 600), i % 3 == 0 ? 0 : now + (i * 86400L), i + 1);
		Players.Clear();
		Players.AddRange(Enumerable.Range(0, 128).Select(i => new OnlinePlayer(Id(i), Called(i), "player", 40 + i, now - (i * 60)) { Warnings = i % 4, Flags = i % 9 == 0 ? ["gagged"] : [] }));
		Users.AddRange(Enumerable.Range(0, 300).Select(i => new RankedUser(Id(i * 7), Called(i * 7), "moderator")));
		Bans.AddRange(Enumerable.Range(1000, 5000).Select(Punish));
		Gags.AddRange(Enumerable.Range(0, 200).Select(Punish));
		Mutes.AddRange(Enumerable.Range(0, 200).Select(Punish));
		History.AddRange(Enumerable.Range(10, 3000).Select(i => new HistoryRecord(i, i % 2 == 0 ? "warn" : "note", Id(i % 500), Called(i % 500), "Kept spawning props at the entrance", by, now - (i * 900), 0)));
		Reports.AddRange(Enumerable.Range(2, 500).Select(i => new Report(i, i % 5 == 0 ? "open" : "closed", new Actor("user", Id(i), Called(i)), Id(i + 1), Called(i + 1), "Blocks the door all the time", now - (i * 300), null, null, 0)));
		Allowed.AddRange(Enumerable.Range(0, 1000).Select(i => new AllowedPlayer(Id(i), Called(i))));
	}

	public void Start()
	{
		Emit(new AddonEvent(0, 0, "addon.start", null, null, null, null, null, null, null, null, "The server started with Boxkeeper (fake)."));
		foreach (var e in _before) Emit(e);
		foreach (var player in Players.ToList()) Join(player.SteamId, player.Name);
		LoadModules();
		_timer = new Timer(_ => Tick(), null, 0, 50);
	}

	/// <summary>Says that someone came in, and from which computer if their game gave its ID.</summary>
	public void Join(string steamId, string name, string? computer = null, string? owner = null, string? saved = null)
	{
		Emit(new AddonEvent(0, 0, "player.join", null, steamId, name, null, null, null, null, null, name + " joined.") { Owner = owner });
		if (computer is not null) Emit(new AddonEvent(0, 0, "player.computer", null, steamId, name, null, null, null, null, null, name + " plays on computer " + computer) { Computer = computer, Saved = saved ?? computer });
	}

	/// <summary>Says which computer they play on, by the ID that several servers have in common.</summary>
	public void PlaysOn(string steamId, string name, string computer, string? saved = null) =>
		Emit(new AddonEvent(0, 0, "player.computer.shared", null, steamId, name, null, null, null, null, null, name + " plays on computer " + computer) { Computer = computer, Saved = saved });

	public void Leave(string steamId, string name, string? how = null, long seconds = 0) =>
		Emit(new AddonEvent(0, 0, "player.leave", null, steamId, name, how, null, null, null, null, name + " left.") { Seconds = seconds });

	private long Now() => (DateTimeOffset.UtcNow + Ahead).ToUnixTimeSeconds();

	private void Write<T>(string name, T value)
	{
		// In one step, like the real one's readers have to expect at least most of the time.
		var file = Path.Combine(_root, name);
		var contents = Frame.Encode(JsonSerializer.Serialize(value, ProtocolJson.Options));
		contents["BOXKEEPER".Length] = (byte)('0' + Version);
		File.WriteAllBytes(file + ".tmp", contents);
		File.Move(file + ".tmp", file, overwrite: true);
		Wrote?.Invoke(name, contents);
	}

	public void Emit(AddonEvent e) => Emit([e]);

	/// <summary>Lets all of this happen at once. No sign of life comes in between, which would only count a part of it.</summary>
	public void Emit(AddonEvent[] all)
	{
		lock (_lock)
		{
			for (var i = 0; i < all.Length; i++)
			{
				var e = all[i];
				if (_seq % EventFile.Size == 0) _written = [];
				_written.Add(e with { Seq = ++_seq, At = e.At == 0 ? Now() : e.At });
				if (!e.Type.StartsWith("log.", StringComparison.Ordinal)) _newsSeq = _seq; // There is so much of the rest that it can wait.
				if (_seq % EventFile.Size != 0 && i < all.Length - 1) continue;
				Write("events/" + EventFile.NameOf(_epoch, _seq), new EventFile(_epoch, _written));
			}
		}
	}

	public void Tick()
	{
		if (Silent || !_lock.TryEnter()) return;
		try
		{
			if (Problem is not null)
			{
				Write("snapshot.msg", new { addon = "fake", at = Now(), problem = Problem, players = Array.Empty<string>() });
				return;
			}
			foreach (var file in Directory.GetFiles(Path.Combine(_root, "inbox"), "*.msg").Order(StringComparer.Ordinal))
			{
				if (Frame.Decode(File.ReadAllBytes(file)) is not { } body) continue;
				File.Delete(file);
				var command = JsonSerializer.Deserialize<Command>(body, ProtocolJson.Options)!;
				if (!_handled.Add(command.Id)) continue;
				Received.Add(command);
				var (ok, message, count) = command.Expires < Now() ? (false, "It arrived too late, so nothing was done.", null) : command.Type == "shared.punishments" && Shares ? TakeOver(command.Args) : Without(Run(command));
				if (ok) Rev++;
				Emit(new AddonEvent(0, 0, "command.result", command.Actor, null, null, null, null, null, command.Id, ok, message) { Count = count });
			}
			SaveState();
			if (_newsSeq != _saidSeq) Said?.Invoke($"{DateTime.Now:HH:mm:ss} Generic  [Boxkeeper] news {_saidSeq = _newsSeq}");
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Someone else has a file open. Try again next time.
		finally { _lock.Exit(); }
	}

	/// <summary>Looks at the folder with modules again. One whose script says "broken" doesn't start.</summary>
	private void LoadModules()
	{
		var folder = new DirectoryInfo(Path.Combine(_root, "modules"));
		if (Modules is null || !folder.Exists) return;
		Modules.Clear();
		foreach (var module in folder.EnumerateDirectories().Where(d => File.Exists(Path.Combine(d.FullName, "module.json"))))
		{
			var file = JsonSerializer.Deserialize<ModuleFile>(File.ReadAllText(Path.Combine(module.FullName, "module.json")), ProtocolJson.Options)!;
			var isBroken = File.ReadAllText(Path.Combine(module.FullName, "module.csx")).Contains("broken", StringComparison.Ordinal);
			Modules.Add(new AboutModule(module.Name, file.Name, file.Version, file.Author, isBroken ? "failed" : "on", isBroken ? "Expected '}'." : null));
		}
	}

	private void SaveState()
	{
		var rev = Rev; // Before everything else. A test may change something in the meantime, and then its new number has to come with the next round.
		foreach (var (name, list) in new[] { ("bans", Bans), ("gags", Gags), ("mutes", Mutes) })
		{
			// Tests add entries without a number.
			for (var i = 0; i < list.Count && Shares; i++) if (list[i].Changed == 0) list[i] = list[i] with { Changed = list[i].At };
			if (Shares) Last = Math.Max(Last, list.Select(p => p.Changed).DefaultIfEmpty(0).Max());
			Write($"state/{name}.msg", new PunishmentFile(rev, list) { Lifted = Shares ? Lifted[name] : null, Last = Last });
		}
		Write("state/jails.msg", new PunishmentFile(rev, Jails));
		Write("state/ranks.msg", new RankFile(rev, Ranks, Users));
		Write("state/history.msg", new HistoryFile(rev, History));
		Write("state/reports.msg", new ReportFile(rev, Reports));
		Write("state/settings.msg", new SettingsFile(rev, Settings["whitelist"] == "on", Allowed, 30, [], "F8", new(Limits))
		{
			LogDays = int.Parse(Settings["logdays"]), Reasons = [new PresetReason("Prop spam", 1440), new PresetReason("Rude names", null)],
		});
		Write("about.msg", new About(Commands, [.. Settings.Select(s => new AboutSetting(s.Key, s.Value, "Help for " + s.Key, Choices.GetValueOrDefault(s.Key))
			{
				Title = OfTheGame.GetValueOrDefault(s.Key).Title, Group = OfTheGame.GetValueOrDefault(s.Key).Group, Longest = s.Key == "sandbox.blocked" ? 6000 : null,
			})],
			[.. Commands.Where(c => c.Permission is not null).GroupBy(c => c.Permission!).Select(g => new AboutRight(g.Key, string.Join(' ', g.Select(c => c.Help))))]) { Modules = Modules, Keys = KnowsKeys ? true : null });
		Write("snapshot.msg", new Snapshot("fake", _epoch, Now(), _seq, Name, "Flatgrass", 32, Players)
		{
			Game = _game, SharedRev = Shares ? Shared.Rev : null, ComputersRev = KnowsComputers ? Network?.Rev ?? 0 : null, EarnedRev = KnowsEarned ? _earnedRev : null,
			BansRev = rev, GagsRev = rev, MutesRev = rev, JailsRev = rev, RanksRev = rev, HistoryRev = rev, ReportsRev = rev, SettingsRev = rev, AboutRev = rev,
		});
	}

	private Rank RankOf(string? steamId) =>
		Users.Concat(Shared.Users).Where(u => u.SteamId == steamId && (u.Until == 0 || u.Until > Now())).Select(u => Shared.Ranks.Concat(Ranks).First(r => r.Id == u.Rank)).Append(Ranks.First(r => r.Id == "player")).MaxBy(r => r.Immunity)!;

	private string NameOf(List<Punishment> list) => list == Bans ? "bans" : list == Gags ? "gags" : "mutes";

	private long Next() => Last = Math.Max(Now(), Last + 1);

	/// <summary>Takes over what changed on other servers, like the real one.</summary>
	private (bool, string, long?) TakeOver(CommandArgs args)
	{
		var list = args.List switch { "bans" => Bans, "gags" => Gags, _ => Mutes };
		var done = 0;
		foreach (var change in args.Changes!)
		{
			var here = list.FirstOrDefault(p => p.SteamId == change.SteamId);
			if ((here?.Changed ?? 0) != change.Over) continue;
			list.RemoveAll(p => p.SteamId == change.SteamId);
			Lifted[args.List!].RemoveAll(l => l.SteamId == change.SteamId);
			if (change.Entry is { } entry) list.Add(entry);
			done++;
		}
		Last = Math.Max(Last, args.Number ?? 0);
		Emit(new AddonEvent(0, 0, "shared." + args.List, null, null, null, null, null, null, null, null, $"{done} {args.List} were taken over from other servers."));
		return (true, $"Took over {done} of {args.Changes.Count}.", done);
	}

	private (bool, string) Take(ComputerNetwork change)
	{
		if (!KnowsComputers) return (false, "Unknown command.");
		if (change.Salt is null) (Network, Banned) = (null, []);
		else if (change.Base != 0 && change.Base != Network?.Rev) return (false, "That doesn't belong to the list that this server has.");
		else
		{
			Banned = [.. (change.Base == 0 ? [] : Banned).Where(b => !change.Remove!.Any(r => (r.Computer, r.SteamId) == (b.Computer, b.SteamId))), .. change.Add!];
			Network = change with { Add = null, Remove = null };
		}
		return (true, "Took over the computers.");
	}

	private (bool, string) Take(ListStep<EarnedRank> change)
	{
		if (change.Base != 0 && change.Base != _earnedRev) return (false, "That doesn't belong to the list that this server has.");
		var earned = change.Base == 0 ? [] : new Dictionary<string, string>(Earned);
		foreach (var one in change.Remove) earned.Remove(one.SteamId);
		foreach (var one in change.Add) earned[one.SteamId] = one.Rank;
		(Earned, _earnedRev) = (earned, change.Rev);
		return (true, "Took over the ranks for playing.");
	}

	private const string Locked = "That counts on several servers, and this one may not change it.";

	private static (bool, string, long?) Without((bool Ok, string Message) result) => (result.Ok, result.Message, null);

	private (bool, string) Run(Command c)
	{
		if (c.Type.StartsWith("shared.", StringComparison.Ordinal) && Shares && c.Actor.Kind == "console")
		{
			if (c.Type == "shared.computers") return Take(c.Args.Network!);
			Shared = c.Args.Staff!;
			return (true, "Took over the shared ranks.");
		}
		if (c.Type == "rank.earned" && KnowsEarned && c.Actor.Kind == "console") return Take(c.Args.Earned!);
		if (Commands.FirstOrDefault(x => x.Type == c.Type) is not { } known) return (false, "Unknown command.");
		var id = c.Args.SteamId ?? "";
		if (c.Actor.Kind == "key")
		{
			if (!KnowsKeys) return (false, "It isn't clear who asked for this.");
			if (known.Permission is null || !c.Key!.May.Contains(known.Permission)) return (false, "This key doesn't allow that.");
			if (id != "" && c.Type != "tell" && RankOf(id).Immunity >= c.Key.Strength) return (false, "Their rank is as strong as this key, or stronger.");
			if (c.Type == "ban" && c.Key.LongestBan > 0 && (c.Args.Minutes == 0 || c.Args.Minutes > c.Key.LongestBan)) return (false, "This key can't ban for that long.");
		}
		else if (known.Takes.StartsWith("player", StringComparison.Ordinal) && c.Actor.Kind != "console" && RankOf(id).Immunity >= RankOf(c.Actor.SteamId).Immunity)
			return (false, "Their rank is the same as yours or higher.");

		var player = Players.FirstOrDefault(p => p.SteamId == id);
		var name = player?.Name ?? c.Args.Name ?? id;
		var reason = string.IsNullOrWhiteSpace(c.Args.Reason) ? "No reason given" : c.Args.Reason;
		var until = c.Args.Minutes is null or 0 ? 0 : Now() + c.Args.Minutes.Value * 60;

		(bool, string) Tell(string what, string result)
		{
			Emit(new AddonEvent(0, 0, c.Type, c.Actor, c.Args.SteamId, id == "" ? null : name, c.Args.Reason, until == 0 ? null : until, c.Args.Rank, null, null, $"{c.Actor.Name} {what}"));
			return (true, result);
		}

		(bool, string) Punish(List<Punishment> list, string did)
		{
			if (list.Any(p => p.SteamId == id && p.Locked)) return (false, Locked);
			list.RemoveAll(p => p.SteamId == id);
			if (list != Jails) Lifted[NameOf(list)].RemoveAll(l => l.SteamId == id);
			list.Add(new Punishment(id, name, reason, c.Actor, Now(), until, c.Type == "ban" ? History.Count + 1 : 0) { Changed = Next() });
			History.Add(new HistoryRecord(History.Count + 1, c.Type, id, name, reason, c.Actor, Now(), until));
			return Tell($"{did.ToLowerInvariant()} {name}. Reason: {reason}", $"{did} {name}.");
		}

		(bool, string) Lift(List<Punishment> list, string did)
		{
			if (list.Any(p => p.SteamId == id && p.Locked)) return (false, Locked);
			if (list.RemoveAll(p => p.SteamId == id) == 0) return (false, $"That player isn't on that list.");
			if (list != Jails) Lifted[NameOf(list)].Add(new Lifted(id, Next(), c.Actor));
			return Tell($"{did.ToLowerInvariant()} {name}.", $"{did} {name}.");
		}

		switch (c.Type)
		{
			case "kick" when player is null: return (false, "That player isn't on the server.");
			case "kick":
				Players.Remove(player);
				return Tell($"kicked {name}. Reason: {reason}", $"Kicked {name}.");
			case "ban":
				if (player is not null) Players.Remove(player);
				return Punish(Bans, "Banned");
			case "ban.edit":
				var index = Bans.FindIndex(b => b.SteamId == id);
				if (index < 0) return (false, "That player isn't banned.");
				var ban = Bans[index];
				if (ban.Locked) return (false, Locked);
				Bans[index] = ban with { Changed = Next(), From = null, Reason = string.IsNullOrWhiteSpace(c.Args.Reason) ? ban.Reason : c.Args.Reason, Until = c.Args.Minutes is -1 or null ? ban.Until : c.Args.Minutes == 0 ? 0 : ban.At + c.Args.Minutes.Value * 60 };
				return Tell($"changed {ban.Name}'s ban (#{ban.Number}).", $"Changed {ban.Name}'s ban (#{ban.Number}).");
			case "unban": return Lift(Bans, "Unbanned");
			case "gag": return Punish(Gags, "Gagged");
			case "ungag": return Lift(Gags, "Ungagged");
			case "mute": return Punish(Mutes, "Muted");
			case "unmute": return Lift(Mutes, "Unmuted");
			case "jail":
				if (player is null) return (false, "That player isn't on the server.");
				player.Flags.Add("jailed");
				return Punish(Jails, "Jailed");
			case "unjail":
				player?.Flags.Remove("jailed");
				return Lift(Jails, "Let out");
			case "warn" or "note":
				History.Add(new HistoryRecord(History.Count + 1, c.Type, id, name, c.Args.Reason ?? c.Args.Text, c.Actor, Now(), 0));
				return Tell(c.Type == "warn" ? $"warned {name}. Reason: {reason}" : $"added a note about {name}: {c.Args.Text}", "Saved.");
			case "record.remove": return History.RemoveAll(r => r.Number == c.Args.Number) == 0 ? (false, "There is no such record.") : Tell($"removed record #{c.Args.Number}.", "Removed.");
			case "rank.set":
				Users.RemoveAll(u => u.SteamId == id);
				if (c.Args.Rank != "player") Users.Add(new RankedUser(id, name, c.Args.Rank!, until));
				return Tell($"made {name} {c.Args.Rank}.", $"{name} is now {c.Args.Rank}.");
			case "rank.save":
				Ranks.RemoveAll(r => r.Id == c.Args.NewRank!.Id);
				Ranks.Add(c.Args.NewRank!);
				return Tell($"changed the rank {c.Args.NewRank!.Name}.", $"Changed {c.Args.NewRank.Name}.");
			case "rank.delete":
				Ranks.RemoveAll(r => r.Id == c.Args.Rank);
				return Tell($"deleted the rank {c.Args.Rank}.", $"Deleted {c.Args.Rank}.");
			case "whitelist.add":
				Allowed.Add(new AllowedPlayer(id, name));
				return Tell($"added {name} to the whitelist.", $"Added {name}.");
			case "whitelist.remove":
				Allowed.RemoveAll(a => a.SteamId == id);
				return Tell($"took {name} off the whitelist.", $"Removed {name}.");
			case "modules.load":
				LoadModules();
				return Tell("loaded the modules again.", $"Loading {Modules!.Count} modules.");
			case "settings.set":
				if (c.Args.Text == "bad") return (false, "That value isn't right.");
				Settings[c.Args.Name!] = c.Args.Text!;
				return Tell($"set {c.Args.Name} to {c.Args.Text}.", $"Set {c.Args.Name} to {c.Args.Text}.");
			case "report.claim" or "report.close":
				var at = Reports.FindIndex(r => r.Number == c.Args.Number);
				if (at < 0) return (false, "There is no such report.");
				Reports[at] = c.Type == "report.claim" ? Reports[at] with { State = "claimed", Staff = c.Actor } : Reports[at] with { State = "closed", Staff = c.Actor, Answer = c.Args.Text, ClosedAt = Now() };
				return Tell($"{(c.Type == "report.claim" ? "is looking into" : "closed")} report #{c.Args.Number}.", "Done.");
			case "freeze" or "unfreeze" when player is not null:
				if (player.Flags.Contains("frozen") == (c.Type == "freeze")) return (false, $"{name} is{(c.Type == "freeze" ? " already" : "n't")} frozen.");
				if (c.Type == "freeze") player.Flags.Add("frozen"); else player.Flags.Remove("frozen");
				return Tell(c.Type == "freeze" ? $"froze {name}." : $"unfroze {name}.", c.Type == "freeze" ? $"Froze {name}." : $"Unfroze {name}.");
			case "staff.say":
				Emit(new AddonEvent(0, 0, "staff.chat", c.Actor, null, null, null, null, null, null, null, $"{c.Actor.Name}: {c.Args.Text}"));
				return (true, "Sent.");
			case "announce" when c.Args.Quiet == true: return (true, "Sent to everyone.");
			case "announce": return Tell($"told everyone: {c.Args.Text}", "Sent to everyone.");
			default: return Tell($"used {c.Type}{(id == "" ? "" : " on " + name)}.", "Done.");
		}
	}

	/// <summary>Also waits for a round that still runs. It would write its lists over those of whatever comes next.</summary>
	public void Dispose()
	{
		if (_timer is null) return;
		using var done = new ManualResetEvent(false);
		if (_timer.Dispose(done)) done.WaitOne();
		_timer = null;
	}
}
