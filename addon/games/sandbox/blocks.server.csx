/// <summary>One thing that is blocked, and the lowest rank that may still use it.</summary>
public sealed class BoxkeeperBlock
{
	public string Thing { get; set; }

	/// <summary>A rank's id, or null when only owners may.</summary>
	public string Rank { get; set; }

	public string Text() => Rank == null ? Thing : Thing + " " + Rank;
}

/// <summary>
/// Tools, weapons, entities and models that only some ranks may use. They are kept in one setting, such as "dynamite moderator, cloud admin", so the panel,
/// the log and backups have them too.
/// </summary>
public sealed class BoxkeeperBlocks
{
	/// <summary>Stands for every model from sbox.game.</summary>
	const string Cloud = "cloud";

	/// <summary>The names of Sandbox's tools and entities, and each entity's prefab. They don't change while the server runs.</summary>
	static readonly List<string> Tools = new();
	static readonly Dictionary<string, string> Entities = new();

	readonly BoxkeeperModule _module;
	readonly BoxkeeperServer _server;
	readonly BoxkeeperProps _props;
	string _read;
	List<BoxkeeperBlock> _all = new();

	public BoxkeeperBlocks( BoxkeeperModule module, BoxkeeperProps props )
	{
		_module = module;
		_server = module.Server;
		_props = props;
	}

	public void Register()
	{
		_server.Settings.Add( new BoxkeeperOwnSetting
		{
			Name = "sandbox.blocked", Value = "off", Longest = 6000, Module = _module, Check = Problem, Changed = value => TakeAway(),
			Help = "Tools, weapons, entities and models that not everyone may use, each with the lowest rank that may, such as: dynamite moderator, rpg admin, cloud admin. Without a rank, only owners may. \"cloud\" is every model from sbox.game. Or off."
		} );
		_module.Command( "blocks.add", "block", "text?", "boxkeeper.settings", "Block a tool, weapon, entity or model for everyone below a rank. Leave the rank out for owners only, and the thing out for the model you're looking at.", Block )
			.Example = "!block dynamite moderator";
		_module.Command( "blocks.remove", "unblock", "text?", "boxkeeper.settings", "Let everyone use something again. Leave it out for the model you're looking at.", Unblock ).Example = "!unblock dynamite";
		_module.Page( "blocked", "Blocked", "front_hand", "boxkeeper.settings", Page );
		_module.Page( "blocked:tools", "Block a tool", "build", "boxkeeper.settings", a => Pick( "Block a tool", ToolNames() ), "blocked" );
		_module.Page( "blocked:entities", "Block a weapon or entity", "category", "boxkeeper.settings", a => Pick( "Block a weapon or entity", EntityNames().Keys.ToList() ), "blocked" );
	}

	// The list

	/// <summary>The names of files and packages in one form, without the spaces and commas that would split the list.</summary>
	public static string Plain( string name )
	{
		var plain = (name ?? "").Trim().ToLower().Replace( '\\', '/' ).Replace( ' ', '_' ).Replace( ',', '_' );
		return plain.EndsWith( "_c" ) && plain.Contains( '.' ) ? plain.Substring( 0, plain.Length - 2 ) : plain;
	}

	/// <summary>Reads "dynamite moderator, cloud". Returns null when it doesn't make sense.</summary>
	public static List<BoxkeeperBlock> Read( string text )
	{
		var blocks = new List<BoxkeeperBlock>();
		if ( text.Trim() == "off" ) return blocks;
		foreach ( var part in text.ToLower().Split( ',' ) )
		{
			var words = part.Split( ' ' ).Where( w => w != "" ).ToList();
			if ( words.Count < 1 || words.Count > 2 ) return null;
			var thing = Plain( words[0] );
			blocks.RemoveAll( b => b.Thing == thing );
			blocks.Add( new BoxkeeperBlock { Thing = thing, Rank = words.Count == 2 ? words[1] : null } );
		}
		return blocks;
	}

	string Problem( string text )
	{
		var blocks = Read( text );
		if ( blocks == null ) return "Write it like this: dynamite moderator, cloud admin. Or use off.";
		var wrong = blocks.FirstOrDefault( b => b.Rank != null && _server.Ranks.Find( b.Rank ) == null );
		return wrong == null ? null : BoxkeeperSay.It( "There is no rank called \"{0}\".", wrong.Rank );
	}

	List<BoxkeeperBlock> All()
	{
		var text = _module.Get( "blocked" ) ?? "off";
		if ( text == _read ) return _all;
		_read = text;
		return _all = Read( text ) ?? new List<BoxkeeperBlock>();
	}

	/// <summary>Whether someone may use a thing that is blocked. If its rank was deleted, only owners may.</summary>
	bool May( string steamId, BoxkeeperBlock block )
	{
		var mine = _server.Ranks.Of( steamId );
		var lowest = block.Rank == null ? null : _server.Ranks.Find( block.Rank );
		return mine.Id == "owner" || (lowest != null && mine.Immunity >= lowest.Immunity);
	}

	/// <summary>What is blocked for this player.</summary>
	public List<string> For( string steamId ) => All().Where( b => !May( steamId, b ) ).Select( b => b.Thing ).ToList();

	// Checking

	static string Refusal( string thing ) => thing == Cloud ? BoxkeeperSay.It( "Your rank can't use models from sbox.game." )
		: thing.Contains( '/' ) ? BoxkeeperSay.It( "Your rank can't use that model." ) : BoxkeeperSay.It( "Your rank can't use {0}.", thing );

	/// <summary>Why someone may not spawn this, or null.</summary>
	public string WhyNotSpawn( string steamId, ISpawner spawner )
	{
		var blocked = For( steamId );
		if ( blocked.Count == 0 || spawner == null ) return null;
		if ( spawner is DuplicatorSpawner build )
		{
			if ( blocked.Contains( "duplicator" ) ) return Refusal( "duplicator" );
			var inside = InBuild( build, blocked );
			return inside == null ? null : BoxkeeperSay.It( "That build has something in it that you can't use. {0}", Refusal( inside ) );
		}
		var names = Names( spawner );
		var found = blocked.FirstOrDefault( b => names.Contains( b ) );
		return found == null ? null : Refusal( found );
	}

	static List<string> Names( ISpawner spawner )
	{
		var names = new List<string>();
		if ( spawner is PropSpawner prop )
		{
			names.Add( Plain( prop.Path ) );
			names.Add( Plain( prop.Model?.ResourcePath ) );
			if ( !string.IsNullOrEmpty( prop.FullIdent ) )
			{
				names.Add( Cloud );
				names.Add( Plain( prop.FullIdent ) );
			}
		}
		else if ( spawner is EntitySpawner entity )
		{
			names.AddRange( PrefabNames( entity.Path ) );
			names.AddRange( PrefabNames( entity.Entity?.Prefab?.ResourcePath ) );
		}
		else if ( spawner is MountPrefabSpawner mounted ) names.AddRange( PrefabNames( mounted.Path ) );
		else if ( spawner is MountSpawner mount )
		{
			names.Add( Plain( mount.Path ) );
			names.Add( Plain( mount.Model?.ResourcePath ) );
		}
		else if ( spawner is BuilderSpawner ) names.Add( "builder" );
		return names;
	}

	/// <summary>
	/// What an entity, or the prefab it is made from, can be blocked as. A spawn list only has the prefab, and that can have another name than the entity.
	/// </summary>
	public static List<string> PrefabNames( string path )
	{
		var plain = Plain( path );
		if ( plain == "" ) return new List<string>();
		return EntityNames().Where( e => e.Value == plain ).Select( e => e.Key ).Append( plain ).Append( FileName( plain ) ).Distinct().ToList();
	}

	static string InBuild( DuplicatorSpawner build, List<string> blocked )
	{
		if ( blocked.Contains( Cloud ) && build.Dupe?.Packages != null && build.Dupe.Packages.Count > 0 ) return Cloud;
		return InText( build.Json ?? "", blocked, EntityNames() );
	}

	/// <summary>
	/// The first blocked thing that is in the text of a saved build, or null. Models and prefabs are in there with their paths, and what a tool placed with
	/// the name of its component, such as "ThrusterEntity".
	/// </summary>
	public static string InText( string json, List<string> blocked, Dictionary<string, string> entities )
	{
		var text = json.ToLower().Replace( "\\/", "/" ).Replace( ' ', '_' );
		foreach ( var thing in blocked )
		{
			if ( thing.Contains( '/' ) || thing.Contains( '.' ) ? text.Contains( thing ) : text.Contains( thing + "entity\"" ) ) return thing;
			if ( entities.TryGetValue( thing, out var prefab ) && text.Contains( prefab ) ) return thing;
		}
		return null;
	}

	/// <summary>Why someone may not use this tool, or null.</summary>
	public string WhyNotUse( string steamId, ToolMode tool )
	{
		var blocked = For( steamId );
		if ( blocked.Count == 0 || tool == null ) return null;
		var name = ToolName( tool );
		return blocked.Contains( name ) ? Refusal( name ) : null;
	}

	/// <summary>Why someone may not have this weapon, or null.</summary>
	public string WhyNotHold( string steamId, GameObject weapon )
	{
		var blocked = For( steamId );
		if ( blocked.Count == 0 || !weapon.IsValid() ) return null;
		var name = WeaponName( weapon );
		return blocked.Contains( name ) ? Refusal( name ) : null;
	}

	/// <summary>Takes weapons that are blocked now from everyone who has one.</summary>
	void TakeAway()
	{
		foreach ( var connection in Connection.All.ToList() )
		{
			var id = connection.SteamId.ToString();
			if ( For( id ).Count == 0 ) continue;
			var player = Player.FindForConnection( connection );
			var inventory = player.IsValid() ? player.GetComponent<PlayerInventory>() : null;
			if ( !inventory.IsValid() ) continue;
			foreach ( var weapon in inventory.Weapons.ToList() )
				if ( WhyNotHold( id, weapon.GameObject ) != null ) inventory.Remove( weapon );
		}
	}

	// Names

	/// <summary>"remover" for Sandbox's RemoverTool. Its own name is what players read, in their language.</summary>
	public static string ToolName( ToolMode tool )
	{
		var type = tool.Serialize()["__type"].ToString().Split( '.' ).Last().ToLower();
		return type.EndsWith( "tool" ) ? type.Substring( 0, type.Length - 4 ) : type;
	}

	/// <summary>"rpg" for weapons/rpg/rpg.prefab.</summary>
	static string FileName( string path ) => Plain( path ).Split( '/' ).Last().Split( '.' )[0];

	static string WeaponName( GameObject weapon ) => FileName( string.IsNullOrEmpty( weapon.PrefabInstanceSource ) ? weapon.Name : weapon.PrefabInstanceSource );

	static List<string> ToolNames()
	{
		if ( Tools.Count > 0 ) return Tools;
		var bench = new GameObject( false, "Boxkeeper tools" );
		bench.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		foreach ( var type in Game.TypeLibrary.GetTypes<ToolMode>().ToList() )
		{
			try
			{
				if ( bench.Components.Create( type, false ) is ToolMode tool ) Tools.Add( ToolName( tool ) );
			}
			catch ( Exception ) { } // What tools have in common is in the list too, and can't be made.
		}
		bench.Destroy();
		Tools.Sort();
		return Tools;
	}

	/// <summary>Everything that has its own place in the spawn menu, such as "dynamite" and "rpg", with its prefab.</summary>
	static Dictionary<string, string> EntityNames()
	{
		if ( Entities.Count > 0 ) return Entities;
		foreach ( var file in FileSystem.Mounted.FindFile( "/", "*.sent_c", true ).OrderBy( f => FileName( f ) ).ToList() )
		{
			var path = file.Substring( 0, file.Length - 2 );
			Entities[FileName( path )] = Plain( new EntitySpawner( path ).Entity?.Prefab?.ResourcePath ?? path );
		}
		return Entities;
	}

	// Commands and pages

	BoxkeeperResult Block( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var words = (args.Text ?? "").ToLower().Split( ' ' ).Where( w => w != "" ).ToList();
		var rank = string.IsNullOrWhiteSpace( args.Rank ) ? null : args.Rank.Trim().ToLower();
		if ( rank == null && words.Count > 0 && _server.Ranks.Find( words[words.Count - 1] ) != null )
		{
			rank = words[words.Count - 1];
			words.RemoveAt( words.Count - 1 );
		}
		if ( rank != null && _server.Ranks.Find( rank ) == null ) return BoxkeeperResult.No( "There is no such rank." );
		if ( words.Count > 1 ) return BoxkeeperResult.No( "Use one thing and then a rank, such as: !block dynamite moderator" );

		var thing = words.Count == 0 ? SeenModel( by ) : Plain( words[0] );
		if ( thing == null ) return BoxkeeperResult.No( "Look at a prop, or say what to block: a tool, a weapon, an entity, the path of a model, or cloud." );
		if ( thing != Cloud && !thing.Contains( '/' ) && !thing.Contains( '.' ) && !ToolNames().Contains( thing ) && !EntityNames().ContainsKey( thing ) )
			return BoxkeeperResult.No( "There is no tool, weapon or entity called \"{0}\". The menu's Blocked page lists them.", BoxkeeperText.Clean( thing, 40 ) );

		var block = new BoxkeeperBlock { Thing = thing, Rank = rank };
		var next = All().Where( b => b.Thing != thing ).Append( block ).ToList();
		var problem = Store( next );
		if ( problem != null ) return BoxkeeperResult.No( problem );
		_module.Log( "blocks.add", by, null, BoxkeeperSay.It( "{0} blocked {1} for everyone below {2}.", by.Name, thing, rank ?? "owner" ) );
		return BoxkeeperResult.Done( BoxkeeperSay.Both( BoxkeeperSay.It( "Blocked {0}.", thing ), Who( block ) ) );
	}

	BoxkeeperResult Unblock( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var thing = string.IsNullOrWhiteSpace( args.Text ) ? SeenModel( by ) : Plain( args.Text.Trim().Split( ' ' )[0] );
		if ( thing == null ) return BoxkeeperResult.No( "Look at a prop, or say what to unblock." );
		if ( All().All( b => b.Thing != thing ) ) return BoxkeeperResult.No( "{0} isn't blocked.", BoxkeeperText.Clean( thing, 100 ) );
		var problem = Store( All().Where( b => b.Thing != thing ).ToList() );
		if ( problem != null ) return BoxkeeperResult.No( problem );
		_module.Log( "blocks.remove", by, null, BoxkeeperSay.It( "{0} unblocked {1}.", by.Name, thing ) );
		return BoxkeeperResult.Done( "Everyone can use {0} again.", thing );
	}

	string Store( List<BoxkeeperBlock> blocks )
	{
		// A rank that was deleted since would make the whole list wrong. Only owners could use those things, and that stays.
		foreach ( var block in blocks.Where( b => b.Rank != null && _server.Ranks.Find( b.Rank ) == null ) ) block.Rank = null;
		var text = blocks.Count == 0 ? "off" : string.Join( ", ", blocks.Select( b => b.Text() ) );
		if ( text.Length > 6000 ) return "The list of blocked things is full.";
		return _server.Settings.Change( "sandbox.blocked", text );
	}

	/// <summary>The path of the model that someone is looking at, or null.</summary>
	static string SeenModel( BoxkeeperActor by )
	{
		var seen = BoxkeeperProtection.LookedAt( by );
		var prop = seen.IsValid() ? seen.Components.Get<Prop>( FindMode.EverythingInSelfAndAncestors ) : null;
		var path = prop.IsValid() ? Plain( prop.Model?.ResourcePath ) : "";
		return path == "" ? null : path;
	}

	string Who( BoxkeeperBlock block )
	{
		var rank = block.Rank == null ? null : _server.Ranks.Find( block.Rank );
		return rank == null || rank.Id == "owner" ? BoxkeeperSay.It( "Only owners can use it." ) : BoxkeeperSay.It( "{0} and higher ranks can use it.", rank.Name );
	}

	BoxkeeperTable Page( BoxkeeperActor actor )
	{
		var table = new BoxkeeperTable { Title = "Blocked", Note = "Things that not everyone may use. To block a model, look at one and press \"What I look at\"." };
		table.Buttons.Add( new BoxkeeperButton { Text = "A tool", Icon = "build", Open = "blocked:tools" } );
		table.Buttons.Add( new BoxkeeperButton { Text = "A weapon or entity", Icon = "category", Open = "blocked:entities" } );
		table.Buttons.Add( BlockButton( "Models from sbox.game", "cloud", Cloud ) );
		table.Buttons.Add( BlockButton( "What I look at", "visibility", null ) );
		foreach ( var block in All() )
		{
			var row = new BoxkeeperRow { Title = block.Thing == Cloud ? "Every model from sbox.game" : block.Thing, Detail = Who( block ) };
			row.Buttons.Add( new BoxkeeperButton { Text = "Unblock", Icon = "delete", Request = new BoxkeeperRequest { Type = "blocks.remove", Name = block.Thing, Text = block.Thing } } );
			table.Rows.Add( row );
		}
		if ( table.Rows.Count == 0 ) table.Rows.Add( new BoxkeeperRow { Title = "Nothing is blocked" } );
		return table;
	}

	BoxkeeperTable Pick( string title, List<string> names )
	{
		var table = new BoxkeeperTable { Title = title, Back = "blocked" };
		foreach ( var name in names )
		{
			var block = All().FirstOrDefault( b => b.Thing == name );
			var row = new BoxkeeperRow { Title = name, Detail = block == null ? BoxkeeperSay.It( "Everyone can use it." ) : Who( block ) };
			row.Buttons.Add( BlockButton( block == null ? "Block" : "Change", "front_hand", name ) );
			table.Rows.Add( row );
		}
		return table;
	}

	BoxkeeperButton BlockButton( string text, string icon, string thing ) => new BoxkeeperButton
	{
		Text = text, Icon = icon, Asks = new List<string> { "rank" }, Choices = _server.Ranks.All().Where( r => r.Id != "player" ).Select( r => r.Id ).ToList(),
		Hint = "The lowest rank that may still use it. Leave it empty for owners only.", Request = new BoxkeeperRequest { Type = "blocks.add", Name = thing, Text = thing }
	};
}
