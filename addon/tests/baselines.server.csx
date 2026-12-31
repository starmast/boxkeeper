/// <summary>
/// The addon's saved lists as each released version left them, from protocol/baselines. Nobody else has a server's bans, so every later version has to go
/// on with them. The people in there are made up. CONTRIBUTING.md says when to add another one.
/// </summary>
public static class BoxkeeperBaselineTest
{
	const string Folder = "boxkeeper-baselines", State = BoxkeeperStore.Root + "/state";

	/// <summary>The lists of this version. They are made for each test, and tools/test-addon.sh can keep them as a new baseline.</summary>
	const string New = "new";

	/// <summary>In the year 2100. What was used too long ago is deleted, and a baseline has to be good for longer than that.</summary>
	public const long Later = 4102444800;

	public static List<string> Versions() => FileSystem.Data.FindDirectory( Folder ).OrderBy( v => v ).ToList();

	/// <summary>Puts a version's lists where the server has its own, or none at all for null. Afterwards the server has its own again.</summary>
	public static void With( string version, Action run )
	{
		var own = Read( State );
		try
		{
			Put( State, version == null ? new Dictionary<string, byte[]>() : Read( Folder + "/" + version ) );
			run();
		}
		finally
		{
			Put( State, own );
			BoxkeeperStore.Lost.Clear();
			BoxkeeperSay.Use( "en" );
		}
	}

	static Dictionary<string, byte[]> Read( string folder )
	{
		var files = new Dictionary<string, byte[]>();
		foreach ( var file in FileSystem.Data.FindFile( folder, "*" ).ToList() ) files[file] = BoxkeeperStore.ReadBytes( folder + "/" + file );
		return files;
	}

	static void Put( string folder, Dictionary<string, byte[]> files )
	{
		foreach ( var file in FileSystem.Data.FindFile( folder, "*" ).ToList() ) FileSystem.Data.DeleteFile( folder + "/" + file );
		foreach ( var file in files ) FileSystem.Data.WriteAllBytes( folder + "/" + file.Key, file.Value );
	}

	/// <summary>Copies the lists that are there now to those of this version.</summary>
	public static void Keep()
	{
		FileSystem.Data.CreateDirectory( Folder + "/" + New );
		foreach ( var file in Read( State ).Where( f => f.Key.EndsWith( ".msg" ) ) ) FileSystem.Data.WriteAllBytes( Folder + "/" + New + "/" + file.Key, file.Value );
	}

	/// <summary>What was in a version's lists and isn't in the ones that are there now, such as "bans.entries.reason".</summary>
	public static List<string> Missing( string version )
	{
		var missing = new List<string>();
		foreach ( var file in Read( Folder + "/" + version ) )
		{
			var name = file.Key.Replace( ".msg", "" );
			var now = FileSystem.Data.FileExists( State + "/" + file.Key ) ? BoxkeeperFrame.Decode( BoxkeeperStore.ReadBytes( State + "/" + file.Key ) ) : null;
			if ( now == null ) missing.Add( name );
			else Compare( name, JsonDocument.Parse( BoxkeeperFrame.Decode( file.Value ) ).RootElement, JsonDocument.Parse( now ).RootElement, missing );
		}
		return missing.Distinct().ToList();
	}

	static void Compare( string name, JsonElement old, JsonElement now, List<string> missing )
	{
		if ( old.ValueKind == JsonValueKind.Object && now.ValueKind == JsonValueKind.Object )
		{
			foreach ( var part in old.EnumerateObject() )
				if ( now.TryGetProperty( part.Name, out var same ) ) Compare( name + "." + part.Name, part.Value, same, missing );
				else missing.Add( name + "." + part.Name );
			return;
		}
		if ( old.ValueKind == JsonValueKind.Array && now.ValueKind == JsonValueKind.Array )
		{
			foreach ( var one in old.EnumerateArray() )
			{
				// Lists can get longer. What is told is what the most similar one doesn't have.
				List<string> least = null;
				foreach ( var other in now.EnumerateArray() )
				{
					var different = new List<string>();
					Compare( name, one, other, different );
					if ( least == null || different.Count < least.Count ) least = different;
				}
				missing.AddRange( least ?? new List<string> { name } );
			}
			return;
		}

		// These two count up with every change.
		var isCount = (name.EndsWith( ".rev" ) || name.EndsWith( ".last" )) && old.ValueKind == JsonValueKind.Number && now.ValueKind == JsonValueKind.Number;
		var isSame = isCount ? now.GetInt64() >= old.GetInt64() : old.ValueKind == now.ValueKind && old.ToString() == now.ToString();
		if ( !isSame ) missing.Add( name );
	}

	public static string Id( int part, int i ) => (76561197960268000 + part * 20 + i).ToString();
	static string Computer( int part, int i ) => (1000 + part * 20 + i).ToString( "x32" );

	/// <summary>Uses every list of a server and saves them.</summary>
	/// <param name="part">Another number means other people, so that it can be done again with lists that already have some.</param>
	public static void Use( BoxkeeperServer s, int part )
	{
		var by = new BoxkeeperActor { Kind = "user", SteamId = Id( part, 0 ), Name = "Moe 日本 🎮" };
		BoxkeeperPunishment Punish( int i, long until ) =>
			new BoxkeeperPunishment { SteamId = Id( part, i ), Name = "Kim", Reason = "Said \"hi\" \\ and\nleft", By = by, At = BoxkeeperStore.Now(), Until = until, Number = i };
		foreach ( var list in new[] { s.Bans, s.Gags, s.Mutes, s.Jails } )
		{
			list.Add( Punish( 1, 0 ) );
			list.Add( Punish( 2, Later ) );
			list.Add( Punish( 3, 0 ) );
			list.Remove( Id( part, 3 ), by );
			var shared = Punish( 4, 0 );
			shared.Changed = BoxkeeperStore.Now();
			shared.From = "Second server";
			shared.Locked = true;
			list.Share( new List<BoxkeeperSharedChange> { new BoxkeeperSharedChange { SteamId = shared.SteamId, Entry = shared } }, 0 );
		}

		s.Ranks.Save( new BoxkeeperRank { Id = "helper" + part, Name = "Hélper", Immunity = 20, Inherits = "player", Permissions = new List<string> { "boxkeeper.kick" } } );
		s.Ranks.Set( Id( part, 0 ), "Moe", "moderator", 0 );
		s.Ranks.Set( Id( part, 5 ), "Ada", "helper" + part, 0 );
		s.Ranks.Set( Id( part, 5 ), "Ada", "admin", 60 );
		s.Ranks.Users().First( u => u.SteamId == Id( part, 5 ) ).Until = Later;
		s.Ranks.Share( new BoxkeeperRankFile
		{
			Rev = part + 1,
			Ranks = new List<BoxkeeperRank> { new BoxkeeperRank { Id = "team", Name = "Team", Immunity = 30, Inherits = "player", Permissions = new List<string> { "panel.access" } }, new BoxkeeperRank { Id = "regular", Name = "Regular", Immunity = 1, Inherits = "player" } },
			Users = new List<BoxkeeperRankedUser> { new BoxkeeperRankedUser { SteamId = Id( 0, 6 ), Name = "Hanna", Rank = "team" } }
		} );
		s.Ranks.Earn( new BoxkeeperEarnedChange { Rev = part + 1, Base = s.Ranks.EarnedRev, IsLast = true, Add = new List<BoxkeeperEarned> { new BoxkeeperEarned { SteamId = Id( part, 7 ), Rank = "regular" } } } );

		foreach ( var type in new[] { "ban", "warn", "note" } ) s.History.Add( type, Id( part, 1 ), "Kim", "Prop spam", by, type == "ban" ? Later : 0 );
		var from = new BoxkeeperActor { Kind = "user", SteamId = Id( part, 7 ), Name = "Robin" };
		s.Reports.Open( from, Id( part, 1 ), "Kim", "Blocks the door" );
		s.Reports.Claim( s.Reports.Open( from, Id( part, 2 ), "Kim", "Shouts" ), by );
		s.Reports.Close( s.Reports.Open( from, Id( part, 3 ), "Kim", "Broke my house" ), by, "Talked to them" );

		s.Settings.Allow( Id( part, 8 ), "Zoë" );
		foreach ( var one in new[]
		{
			"whitelist on", "warnings 2 gag 1h, 3 kick, 4 ban 1d", "warningdays 60", "reasons Prop spam 1d, Rude names", "appeal discord.gg/abc", "pm staff", "logs chat, kills", "logdays 14",
			"evaders kick", "computerids off", "language fr", "menukey F9", "limit.ban.moderator 1w"
		} )
		{
			var space = one.IndexOf( ' ' );
			var problem = s.Settings.Change( one.Substring( 0, space ), one.Substring( space + 1 ) );
			if ( problem != null ) throw new Exception( "The setting " + one + " wasn't taken: " + problem );
		}
		s.Settings.SetJailPlace( "facepunch.flatgrass", new BoxkeeperPlace { Map = "facepunch.flatgrass", X = 1.5f, Y = -2, Z = 300 } );
		s.Settings.Keep( "welcome.text", "Hello {name}" );

		for ( var i = 0; i < 3; i++ ) s.Visits.Remember( Id( part, i ), "Kim", Computer( part, i / 2 ) );
		foreach ( var entry in s.Visits.File().Entries ) entry.Last = Later;
		s.Visits.Share( new BoxkeeperNetwork
		{
			Salt = Computer( 0, 10 ), Secret = Computer( 0, 11 ), Rev = part + 1, Base = s.Visits.NetworkRev,
			Add = new List<BoxkeeperComputer> { new BoxkeeperComputer { Computer = Computer( part, 12 ), SteamId = Id( part, 9 ), Name = "Kim", First = Later, Last = Later } }
		} );
		s.Save();

		// What the panel asked for already, and what a module kept.
		if ( part > 0 ) return;
		var handled = new BoxkeeperHandledFile();
		handled.Ids["sample0001"] = Later;
		BoxkeeperStore.SaveState( "handled", JsonSerializer.Serialize( handled, BoxkeeperStore.Options ) );
		new BoxkeeperModule( s, "example", "example." ).Save( "Kept \"text\"" );
	}
}
