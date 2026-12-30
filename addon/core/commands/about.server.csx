/// <summary>Tells the panel what this server can do, so it can show commands and settings that a gamemode module added.</summary>
public static class BoxkeeperAbout
{
	public static BoxkeeperAboutFile Describe( BoxkeeperServer server )
	{
		var about = new BoxkeeperAboutFile { Settings = server.Settings.Describe() };
		foreach ( var command in server.Commands.All().Where( c => !c.OnlyPanel ) )
		{
			about.Commands.Add( new BoxkeeperAboutCommand
			{
				Type = command.Type, Permission = command.Permission, Takes = command.Takes, Title = command.Title, Help = command.Help, Online = command.Online, Hint = command.Hint
			} );
			Allow( about, command.Permission, command.Help );
		}
		foreach ( var module in server.Modules.All().Where( m => m.State == "on" ) )
			foreach ( var permission in module.Permissions ) Allow( about, permission.Name, permission.Help );
		foreach ( var module in server.Modules.All() )
			about.Modules.Add( new BoxkeeperAboutModule { Id = module.Id, Name = module.Name, Version = module.Version, Author = module.Author, State = module.State, Problem = module.Problem } );
		foreach ( var page in server.Pages ) Allow( about, page.Permission, null )?.Pages.Add( page.Title );
		return about;
	}

	/// <summary>One permission can cover several commands and pages. Each of their descriptions gets its own line, so that the panel can translate them.</summary>
	static BoxkeeperAboutPermission Allow( BoxkeeperAboutFile about, string permission, string help )
	{
		if ( permission == null ) return null;
		var known = about.Permissions.FirstOrDefault( p => p.Name == permission );
		if ( known == null ) about.Permissions.Add( known = new BoxkeeperAboutPermission { Name = permission } );
		if ( help != null && !known.Help.Split( '\n' ).Contains( help ) ) known.Help += (known.Help == "" ? "" : "\n") + help;
		return known;
	}
}

public sealed class BoxkeeperAboutFile
{
	public List<BoxkeeperAboutCommand> Commands { get; set; } = new();
	public List<BoxkeeperSetting> Settings { get; set; } = new();
	public List<BoxkeeperAboutPermission> Permissions { get; set; } = new();
	public List<BoxkeeperAboutModule> Modules { get; set; } = new();

	/// <summary>Says that this addon understands requests from an actor of the kind "key". Older ones don't have this.</summary>
	public bool Keys { get; set; } = true;
}

public sealed class BoxkeeperAboutModule
{
	public string Id { get; set; }
	public string Name { get; set; }
	public string Version { get; set; }
	public string Author { get; set; }

	/// <summary>"on", "failed" or "stopped".</summary>
	public string State { get; set; }

	/// <summary>What went wrong last, or null. A module that is on can have one too.</summary>
	public string Problem { get; set; }
}

public sealed class BoxkeeperAboutCommand
{
	public string Type { get; set; }
	public string Permission { get; set; }
	public string Takes { get; set; }
	public string Title { get; set; }
	public string Help { get; set; }
	public string Hint { get; set; }
	public bool Online { get; set; }
}

public sealed class BoxkeeperAboutPermission
{
	public string Name { get; set; }

	/// <summary>What it allows, one sentence on each line.</summary>
	public string Help { get; set; } = "";

	/// <summary>The titles of the menu's pages that it opens.</summary>
	public List<string> Pages { get; set; } = new();
}
