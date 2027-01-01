using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>The comparing alone, with servers that only exist in memory.</summary>
public sealed class SharingRulesTests
{
	private const long Start = 1_800_000_000, Day = 86400;

	[Theory]
	[InlineData("76561197960265729", true)] // The first account
	[InlineData("76561199999999999", true)]
	[InlineData("76561200000000000", true)]
	[InlineData("76561202255233023", true)] // The last one there can be
	[InlineData("76561210000000000", false)]
	[InlineData("76561189999999999", false)]
	[InlineData("7656120000000000", false)]
	[InlineData("765612000000000000", false)]
	[InlineData("7656120000000000\n", false)]
	[InlineData("7656120000000000x", false)]
	[InlineData("", false)]
	[InlineData(null, false)]
	public void A_Steam_ID_is_recognised(string? text, bool isOne) => Assert.Equal(isOne, SharingRules.IsSteamId(text));

	/// <summary>Does with its list what the addon does.</summary>
	private sealed class Server(string id)
	{
		public string Id => id;
		public List<Punishment> Bans { get; private set; } = [];
		public List<Lifted> Lifted { get; private set; } = [];
		public long Last { get; private set; }
		public Dictionary<string, long> Seen { get; } = [];
		public Dictionary<string, int> Ranks { get; } = [];
		public bool Gives { get; set; } = true;
		public long Ahead { get; init; }
		public bool IsWaiting { get; set; }

		public Punishment? Find(string player) => Bans.FirstOrDefault(b => b.SteamId == player);
		private long Next(long now) => Last = Math.Max(now + Ahead, Last + 1);

		public void Ban(string player, long now, long until, string reason = "Spam", string by = Mod)
		{
			Bans.RemoveAll(b => b.SteamId == player);
			Lifted.RemoveAll(l => l.SteamId == player);
			Bans.Add(new Punishment(player, "P", reason, new Actor("user", by, "M"), now, until) { Changed = Next(now) });
		}

		public void Unban(string player, long now)
		{
			if (Bans.RemoveAll(b => b.SteamId == player) > 0) Lifted.Add(new Lifted(player, Next(now), new Actor("user", Admin, "A")));
		}

		/// <summary>Takes over what the panel sent. Then the panel knows what is there now, as long as it did all of it.</summary>
		public void Take(List<SharedChange> changes, long highest)
		{
			var isWhole = changes.All(c => (Find(c.SteamId)?.Changed ?? 0) == c.Over);
			foreach (var change in changes.Where(c => isWhole && c.Entry is not null)) Seen[change.SteamId] = change.Entry!.Changed;
			foreach (var change in changes)
			{
				if ((Find(change.SteamId)?.Changed ?? 0) != change.Over) continue;
				Bans.RemoveAll(b => b.SteamId == change.SteamId);
				Lifted.RemoveAll(l => l.SteamId == change.SteamId);
				if (change.Entry is { } entry) Bans.Add(entry);
			}
			Last = Math.Max(Last, highest);
		}

		public (List<Punishment>, List<Lifted>, long) Backup() => ([.. Bans], [.. Lifted], Last);
		public void Restore((List<Punishment> Bans, List<Lifted> Lifted, long Last) old) => (Bans, Lifted, Last) = ([.. old.Bans], [.. old.Lifted], old.Last);

		/// <summary>What the panel read last. That can be older than what is there.</summary>
		private PunishmentFile _read = new(0, []);

		public void Read() => _read = new PunishmentFile(1, [.. Bans]) { Lifted = [.. Lifted], Last = Last };
		public Member Member() => new(id, "Server " + id, Gives, _read, Seen, p => Ranks.GetValueOrDefault(p), Ahead, IsWaiting);
	}

	private readonly Dictionary<string, SharedEntry> _shared = [];

	/// <summary>Looks at these servers and sends each what it misses. The others are off. Returns how many changes there were.</summary>
	private int Look(long now, params Server[] servers)
	{
		foreach (var server in servers) server.Read();
		return Compare(now, servers);
	}

	/// <summary>The same with the lists that the panel read earlier.</summary>
	private int Compare(long now, params Server[] servers)
	{
		var members = servers.Select(s => s.Member()).ToList();
		SharingRules.Collect(_shared, members, now);
		var count = 0;
		foreach (var (server, member) in servers.Zip(members))
		{
			var changes = SharingRules.Missing(_shared, member, now);
			server.Take(changes, _shared.Values.Select(s => s.Changed).DefaultIfEmpty(0).Max());
			count += changes.Count;
		}
		return count;
	}

	/// <summary>Looks until nothing changes any more. That may not take long.</summary>
	private void Settle(long now, params Server[] servers)
	{
		for (var i = 0; i < 5; i++) if (Look(now, servers) == 0) return;
		Assert.Fail("The servers never agree.");
	}

	[Fact]
	public void A_ban_reaches_the_other_servers_and_an_unban_too()
	{
		var (a, b, c) = (new Server("a"), new Server("b"), new Server("c"));
		a.Ban(Player, Start, 0);
		Settle(Start, a, b, c);
		Assert.Equal("Server a", b.Find(Player)!.From);
		Assert.Null(a.Find(Player)!.From);
		Assert.Equal(Mod, c.Find(Player)!.By!.SteamId);
		Assert.Equal(0, Look(Start, a, b, c));

		b.Unban(Player, Start + 5);
		Settle(Start + 6, a, b, c);
		Assert.All([a, b, c], s => Assert.Null(s.Find(Player)));
		Assert.Equal(Admin, _shared[Player].LiftedBy!.SteamId);
	}

	/// <summary>The panel reads the server's list before it reads the answer that says what had arrived.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void What_someone_does_right_after_a_ban_arrives_counts(bool isUnban)
	{
		var (a, b) = (new Server("a"), new Server("b"));
		a.Ban(Player, Start, 0);
		Settle(Start + 1, a, b);
		var arrived = b.Seen[Player];
		b.Seen.Remove(Player);
		if (isUnban) b.Unban(Player, Start + 2); else b.Ban(Player, Start + 2, Start + Day, "Shorter");

		b.IsWaiting = true;
		b.Read();
		SharingRules.Collect(_shared, [a.Member(), b.Member()], Start + 3);
		Assert.Equal(arrived, _shared[Player].Changed);

		b.IsWaiting = false;
		b.Seen[Player] = arrived;
		Settle(Start + 4, a, b);
		Assert.All([a, b], s => Assert.Equal(isUnban ? null : "Shorter", s.Find(Player)?.Reason));
	}

	[Theory]
	[InlineData(0, 5)]
	[InlineData(5, 0)]
	[InlineData(3, 9)]
	[InlineData(9, 3)]
	public void When_two_servers_meet_the_ban_that_ends_later_counts(int first, int second)
	{
		var (a, b, c) = (new Server("a"), new Server("b"), new Server("c"));
		long Until(int days) => days == 0 ? 0 : Start + (days * Day);
		a.Ban(Player, Start, Until(first), "One");
		b.Ban(Player, Start - 500, Until(second), "Two");
		Settle(Start + 10, a, b, c);
		var expected = first == 0 || (second != 0 && first > second) ? (Until(first), "One") : (Until(second), "Two");
		Assert.All([a, b, c], s => Assert.Equal(expected, (s.Find(Player)!.Until, s.Find(Player)!.Reason)));
	}

	[Fact]
	public void Two_different_bans_from_the_same_second_are_noticed()
	{
		var (a, b) = (new Server("a"), new Server("b"));
		a.Ban(Player, Start, Start + Day);
		b.Ban(Player, Start, 0);
		Settle(Start, a, b);
		Assert.All([a, b], s => Assert.Equal(0, s.Find(Player)!.Until));
	}

	[Fact]
	public void The_newest_change_counts_also_when_it_makes_a_ban_shorter()
	{
		var (a, b, c) = (new Server("a"), new Server("b"), new Server("c"));
		a.Ban(Player, Start, 0);
		Settle(Start, a, b, c);
		b.Ban(Player, Start + 10, Start + Day);
		Settle(Start + 11, a, b, c);
		Assert.All([a, b, c], s => Assert.Equal(Start + Day, s.Find(Player)!.Until));

		// Twice in a row before the panel looks, and back on the first server.
		a.Ban(Player, Start + 20, Start + (3 * Day));
		a.Ban(Player, Start + 21, Start + (2 * Day));
		Settle(Start + 22, a, b, c);
		Assert.All([a, b, c], s => Assert.Equal(Start + (2 * Day), s.Find(Player)!.Until));
	}

	[Fact]
	public void Someone_who_does_not_know_about_a_longer_ban_does_not_make_it_shorter()
	{
		var (a, b) = (new Server("a"), new Server("b"));
		Settle(Start, a, b);
		a.Ban(Player, Start + 1, 0);
		Look(Start + 2, a); // The other server is off, or can't be reached.
		b.Ban(Player, Start + 50, Start + Day);
		Settle(Start + 60, a, b);
		Assert.All([a, b], s => Assert.Equal(0, s.Find(Player)!.Until));

		// The same with an unban: they ended their own, not the one they never saw.
		a.Unban(Player, Start + 100);
		Settle(Start + 101, a, b);
		a.Ban(Player, Start + 110, 0);
		Look(Start + 111, a);
		b.Ban(Player, Start + 120, Start + Day);
		b.Unban(Player, Start + 121);
		Settle(Start + 130, a, b);
		Assert.All([a, b], s => Assert.Equal(0, s.Find(Player)!.Until));
	}

	[Fact]
	public void A_server_that_was_off_gets_everything_when_it_is_back()
	{
		var (a, b) = (new Server("a"), new Server("b"));
		a.Ban(Player, Start, 0);
		a.Ban(Stranger, Start, 0);
		Settle(Start, a, b);
		a.Unban(Player, Start + 10);
		a.Ban("76561197960265790", Start + 11, 0);
		Look(Start + 12, a);
		Assert.NotNull(b.Find(Player));
		Settle(Start + 500, a, b);
		Assert.Null(b.Find(Player));
		Assert.NotNull(b.Find("76561197960265790"));
	}

	[Fact]
	public void A_server_that_goes_back_to_a_backup_gets_what_it_misses()
	{
		var (a, b) = (new Server("a"), new Server("b"));
		a.Ban(Player, Start, 0);
		Settle(Start, a, b);
		var backup = b.Backup();
		a.Unban(Player, Start + 10);
		b.Ban(Stranger, Start + 11, 0);
		Settle(Start + 20, a, b);
		b.Restore(backup);
		Settle(Start + 30, a, b);
		Assert.All([a, b], s => Assert.Null(s.Find(Player)));
		Assert.All([a, b], s => Assert.NotNull(s.Find(Stranger)));

		// Also when it is the one that gave them.
		b.Restore(([], [], 0));
		Settle(Start + 40, a, b);
		Assert.NotNull(b.Find(Stranger));
	}

	[Theory]
	[InlineData(90000)]
	[InlineData(-90000)]
	public void A_wrong_clock_does_not_decide_who_is_right(long ahead)
	{
		var (a, b) = (new Server("a"), new Server("b") { Ahead = ahead });
		b.Ban(Player, Start, 0);
		Settle(Start, a, b);
		a.Unban(Player, Start + 10);
		Settle(Start + 11, a, b);
		Assert.All([a, b], s => Assert.Null(s.Find(Player)));
		b.Ban(Player, Start + 20, 0);
		Settle(Start + 21, a, b);
		a.Ban(Player, Start + 30, Start + (5 * Day));
		Settle(Start + 31, a, b);
		Assert.All([a, b], s => Assert.Equal(Start + (5 * Day), s.Find(Player)!.Until));
	}

	[Fact]
	public void What_ended_is_not_sent_again()
	{
		var (a, b) = (new Server("a"), new Server("b") { Ahead = 7200 });
		a.Ban(Player, Start, Start + 3600);
		Assert.Equal(0, Look(Start + 1, a, b)); // By the clock of the other server it is over already.
		Look(Start + 3601, a, b);
		Assert.Empty(_shared);
		a.Ban(Stranger, Start, 0);
		a.Unban(Stranger, Start + 1);
		a.Ban(Player, Start + 4000, 0);
		Settle(Start + 4001, a, b);
		a.Unban(Player, Start + 4002);
		Settle(Start + 4003, a, b);
		Assert.True(_shared[Player].IsLifted);
		Look(Start + (400 * Day), a, b);
		Assert.Empty(_shared);
	}

	[Fact]
	public void A_server_that_only_receives_changes_nothing_elsewhere()
	{
		var (a, b) = (new Server("a"), new Server("b") { Gives = false });
		a.Ban(Player, Start, Start + Day);
		b.Ban(Stranger, Start, 0);
		Settle(Start, a, b);
		Assert.True(b.Find(Player)!.Locked);
		Assert.False(b.Find(Stranger)!.Locked);
		Assert.Null(a.Find(Stranger));

		// Even if its files say something else.
		b.Unban(Player, Start + 5);
		b.Ban(Player, Start + 6, Start + 7);
		Settle(Start + 10, a, b);
		Assert.All([a, b], s => Assert.Equal(Start + Day, s.Find(Player)!.Until));

		// A longer one of its own stays, and goes on when the other is lifted.
		b.Take([new SharedChange(Player, b.Find(Player)!.Changed, null)], 0);
		b.Ban(Player, Start + 20, 0, "Own");
		Settle(Start + 21, a, b);
		Assert.Equal("Own", b.Find(Player)!.Reason);
		a.Unban(Player, Start + 30);
		Settle(Start + 31, a, b);
		Assert.Equal("Own", b.Find(Player)!.Reason);
		Assert.Null(a.Find(Player));

		b.Gives = true;
		Settle(Start + 40, a, b);
		Assert.NotNull(a.Find(Stranger));
	}

	[Fact]
	public void Turning_the_switch_changes_who_may_lift_it()
	{
		var (a, b) = (new Server("a"), new Server("b"));
		a.Ban(Player, Start, 0);
		b.Ban(Stranger, Start, 0);
		Settle(Start, a, b);
		b.Gives = false;
		Settle(Start + 1, a, b);
		Assert.All(b.Bans, e => Assert.True(e.Locked)); // The one it gave itself counts on the others by now.
		Assert.All(a.Bans, e => Assert.False(e.Locked));
		b.Gives = true;
		Settle(Start + 2, a, b);
		Assert.All(b.Bans, e => Assert.False(e.Locked));
	}

	[Fact]
	public void Staff_are_only_banned_where_the_giver_is_stronger()
	{
		var (a, b, c) = (new Server("a"), new Server("b"), new Server("c"));
		b.Ranks[Player] = 75;
		c.Ranks[Player] = 20;
		foreach (var server in new[] { a, b, c }) server.Ranks[Mod] = 50;
		a.Ban(Player, Start, 0);
		Settle(Start, a, b, c);
		Assert.NotNull(c.Find(Player));
		Assert.Null(b.Find(Player));
		Assert.NotNull(a.Find(Player)); // That it is missing there isn't an unban.

		// What Boxkeeper does by itself after a number of warnings only counts for people without a rank.
		_shared[Player] = _shared[Player] with { Entry = _shared[Player].Entry with { By = new Actor("console", null, "Boxkeeper") } };
		Assert.True(SharingRules.IsProtected(_shared[Player], c.Member()));
		Assert.False(SharingRules.IsProtected(_shared[Player] with { ByOwner = true }, b.Member()));

		// When they aren't staff any more, it counts there too.
		b.Ranks.Clear();
		Settle(Start + 10, a, b, c);
		Assert.NotNull(b.Find(Player));
	}

	[Fact]
	public void A_server_that_stops_sharing_can_go_on_alone()
	{
		var (a, b) = (new Server("a"), new Server("b") { Gives = false });
		a.Ban(Player, Start, 0);
		b.Ban(Stranger, Start, 0);
		Settle(Start, a, b);
		b.Take(SharingRules.Release(b.Member().List, false), 0);
		Assert.Equal(2, b.Bans.Count);
		Assert.All(b.Bans, e => Assert.False(e.Locked));
		b.Read();
		b.Take(SharingRules.Release(b.Member().List, true), 0);
		b.Read();
		Assert.Equal(Stranger, Assert.Single(b.Bans).SteamId);
		Assert.Empty(SharingRules.Release(b.Member().List, true));
	}

	[Fact]
	public void Nonsense_from_a_server_is_left_out()
	{
		var a = new Server("a");
		var strange = new Member("b", "B", true, new PunishmentFile(1,
		[
			new Punishment(null!, null!, null!, null, 0, 0) { Changed = 5 }, new Punishment("123", "x", "x", null, 0, 0) { Changed = 5 },
			new Punishment(Player, null!, "a\nb" + new string('x', 500), null, 0, 0) { Changed = 5 }, new Punishment(Stranger, "S", "x", null, 0, 0) { Changed = long.MaxValue },
			new Punishment(Admin, "S", "x", null, 0, 0),
		]) { Lifted = [new Lifted(null!, 5, null)] }, [], _ => 0);
		SharingRules.Collect(_shared, [strange, a.Member()], Start);
		var entry = Assert.Single(_shared).Value.Entry;
		Assert.Equal(Player, entry.SteamId);
		Assert.Equal(200, entry.Reason.Length);
		Assert.StartsWith("a b", entry.Reason, StringComparison.Ordinal);
	}

	private const string Stranger = "76561197960265725";

	[Fact]
	public void An_old_list_does_not_undo_what_was_just_sent()
	{
		var (a, b) = (new Server("a"), new Server("b"));
		a.Ban(Player, Start, 0);
		b.Ban(Player, Start + 50, Start + Day); // Shorter, but with a higher number.
		Look(Start + 60, a, b);
		Compare(Start + 61, a, b);
		Settle(Start + 62, a, b);
		Assert.All([a, b], s => Assert.Equal(0, s.Find(Player)!.Until));

		a.Unban(Player, Start + 100);
		Settle(Start + 101, a, b);
		a.Ban(Player, Start + 110, 0);
		Look(Start + 111, a);
		b.Ban(Player, Start + 120, Start + Day);
		b.Unban(Player, Start + 121);
		Look(Start + 130, a, b);
		Compare(Start + 131, a, b);
		Settle(Start + 132, a, b);
		Assert.All([a, b], s => Assert.Equal(0, s.Find(Player)!.Until));
	}

	/// <summary>Whatever happens in whatever order, the servers agree in the end, and nobody is let off by accident.</summary>
	[Fact]
	public void Servers_always_agree_in_the_end()
	{
		for (var seed = 0; seed < 400; seed++)
		{
			_shared.Clear();
			var random = new Random(seed);
			Server[] servers = [new("a"), new("b") { Ahead = random.Next(-9000, 9000) }, new("c")];
			var backups = servers.Select(s => s.Backup()).ToArray();
			string[] players = [Player, Stranger];
			var now = Start;
			for (var step = 0; step < 60; step++)
			{
				now += random.Next(0, 3);
				var which = random.Next(servers.Length);
				var player = players[random.Next(players.Length)];
				switch (random.Next(10))
				{
					case 0 or 1: servers[which].Ban(player, now, random.Next(2) == 0 ? 0 : now + (random.Next(1, 9) * Day)); break;
					case 2: servers[which].Unban(player, now); break;
					case 3: backups[which] = servers[which].Backup(); break;
					case 4 when random.Next(4) == 0: servers[which].Restore(backups[which]); break;
					case 8: servers[which].Read(); break;
					case 9: Compare(now, servers); break;
					default: Look(now, [.. servers.Where(_ => random.Next(3) > 0)]); break;
				}
			}
			Settle(now + 1, servers);
			foreach (var player in players)
				Assert.True(servers.Select(s => (s.Find(player)?.Until, s.Find(player)?.Reason, s.Find(player)?.Changed)).Distinct().Count() == 1, $"They differ with seed {seed}.");
		}
	}
}
