/// <summary>Copies the bans made with Sandbox's own menu into Boxkeeper's list.</summary>
public sealed class BoxkeeperBanImport
{
	const string Path = "bans.json";

	readonly BoxkeeperModule _module;
	readonly BoxkeeperServer _server;

	public BoxkeeperBanImport( BoxkeeperModule module )
	{
		_module = module;
		_server = module.Server;
	}

	public void Register()
	{
		_module.Command( "bans.import", "importbans", "", "boxkeeper.settings", "Copy the bans made with Sandbox's own menu into Boxkeeper.", Import );
		var waiting = Waiting().Count;
		if ( waiting > 0 ) Log.Info( "[Boxkeeper] Sandbox has " + waiting + " bans that Boxkeeper doesn't. Use !importbans to copy them." );
	}

	/// <summary>Sandbox's bans that Boxkeeper doesn't have. Sandbox keeps enforcing its own list either way.</summary>
	List<BoxkeeperPunishment> Waiting()
	{
		var found = new List<BoxkeeperPunishment>();
		if ( !FileSystem.Data.FileExists( Path ) ) return found;
		try
		{
			foreach ( var entry in JsonDocument.Parse( FileSystem.Data.ReadAllText( Path ) ).RootElement.EnumerateObject() )
			{
				if ( !BoxkeeperText.IsSteamId( entry.Name ) || _server.Bans.Find( entry.Name ) != null ) continue;
				found.Add( new BoxkeeperPunishment { SteamId = entry.Name, Name = Text( entry.Value, "DisplayName", entry.Name ), Reason = Text( entry.Value, "Reason", "No reason given" ) } );
			}
		}
		catch ( Exception e ) { Log.Warning( "[Boxkeeper] Couldn't read Sandbox's ban list: " + e.Message ); }
		return found;
	}

	static string Text( JsonElement ban, string name, string otherwise )
	{
		var text = ban.TryGetProperty( name, out var value ) && value.ValueKind == JsonValueKind.String ? BoxkeeperText.Clean( value.GetString(), 200 ) : "";
		return text == "" ? otherwise : text;
	}

	BoxkeeperResult Import( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var bans = Waiting();
		foreach ( var ban in bans )
		{
			ban.By = by;
			ban.At = BoxkeeperStore.Now();
			ban.Number = _server.History.Add( "ban", ban.SteamId, ban.Name, ban.Reason, by, 0 ).Number;
			_server.Bans.Add( ban );
		}
		if ( bans.Count == 0 ) return BoxkeeperResult.Done( "There is nothing new to copy." );

		var sentence = BoxkeeperSay.Count( bans.Count, "{1} copied 1 ban from Sandbox.", "{1} copied {0} bans from Sandbox.", by.Name );
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "bans.import", Actor = by, Message = sentence } );
		return BoxkeeperResult.Done( BoxkeeperSay.Count( bans.Count, "Copied 1 ban. To lift it, unban them here and in Sandbox's own menu.", "Copied {0} bans. To lift one, unban them here and in Sandbox's own menu." ) );
	}
}
