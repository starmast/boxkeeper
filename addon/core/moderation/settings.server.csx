/// <summary>The server's Boxkeeper settings, including who may join while the whitelist is on.</summary>
public sealed class BoxkeeperSettings
{
	/// <summary>The most a value can hold. Modules can have whole messages as settings.</summary>
	public const int Longest = 500;

	/// <summary>Everything that can be written down for the setting "logs".</summary>
	static readonly List<string> Kinds = new List<string> { "chat", "kills", "building" };

	static readonly List<string> OnOff = new List<string> { "on", "off" };

	readonly List<BoxkeeperOwnSetting> _own = new();
	readonly List<BoxkeeperRankLimit> _rankLimits = new();
	BoxkeeperSettingsFile _file;
	bool _unsaved;

	/// <summary>The Steam IDs on the whitelist, or null when that has to be made again.</summary>
	HashSet<string> _allowed;

	public long Rev => _file.Rev;

	public BoxkeeperSettings()
	{
		if ( BoxkeeperStore.LoadState( "settings", Read ) ) return;

		_file = new BoxkeeperSettingsFile { Rev = BoxkeeperStore.Now(), WarningRules = ReadRules( "3 kick, 4 ban 1d, 5 ban 1w" ) };
		_file.Limits["ban.moderator"] = 14 * 24 * 60;
		_unsaved = true;
	}

	bool Read( string json )
	{
		_file = JsonSerializer.Deserialize<BoxkeeperSettingsFile>( json, BoxkeeperStore.Options );
		if ( _file?.Language != null ) BoxkeeperSay.Use( _file.Language );
		return _file != null && _file.Allowed != null && _file.WarningRules != null && _file.Limits != null && _file.Logs != null && _file.Reasons != null && _file.Modules != null;
	}

	/// <summary>Saves if anything changed. A failed save is tried again on the next call.</summary>
	public void SaveIfNeeded()
	{
		if ( !_unsaved ) return;
		BoxkeeperStore.SaveState( "settings", JsonSerializer.Serialize( _file, BoxkeeperStore.Options ) );
		_unsaved = false;
	}

	public bool Whitelist => _file.Whitelist;
	public int WarningDays => _file.WarningDays;
	public string MenuKey => _file.MenuKey;
	public bool ComputerIds => _file.ComputerIds;
	public string Evaders => _file.Evaders;
	public int LogDays => _file.LogDays;
	public string Appeal => _file.Appeal;
	public string PrivateMessages => _file.PrivateMessages;
	public List<BoxkeeperReason> Reasons => _file.Reasons;

	/// <summary>Whether "chat", "kills" or "building" is written down.</summary>
	public bool Logs( string kind ) => _file.Logs.Contains( kind );

	public bool IsAllowed( string steamId )
	{
		if ( _allowed == null ) _allowed = _file.Allowed.Select( a => a.SteamId ).ToHashSet();
		return _allowed.Contains( steamId );
	}

	public List<BoxkeeperAllowed> Allowed() => _file.Allowed;

	/// <summary>Every setting, for the menu.</summary>
	public List<BoxkeeperSetting> Describe()
	{
		var rules = string.Join( ", ", _file.WarningRules.Select( r => r.Warnings + " " + r.Action + (r.Action == "kick" ? "" : " " + BoxkeeperText.Short( r.Minutes )) ) );
		var reasons = string.Join( ", ", _file.Reasons.Select( r => r.Length == null ? r.Text : r.Text + " " + r.Length ) );
		var all = new List<BoxkeeperSetting>
		{
			new BoxkeeperSetting { Name = "whitelist", Value = _file.Whitelist ? "on" : "off", Choices = OnOff, Help = "Only let staff and people on the whitelist join." },
			new BoxkeeperSetting { Name = "warnings", Value = rules == "" ? "off" : rules, Help = "What happens after a number of warnings, such as: 2 gag 1h, 3 kick, 4 ban 1d. Use off for nothing." },
			new BoxkeeperSetting { Name = "warningdays", Value = _file.WarningDays.ToString(), Help = "How many days a warning counts for." },
			new BoxkeeperSetting { Name = "reasons", Value = reasons == "" ? "off" : reasons, Help = "Buttons that fill in a reason, and how long if you like. Such as: Prop spam 1d, Harassment 1w, Cheating perm" },
			new BoxkeeperSetting { Name = "appeal", Value = _file.Appeal == "" ? "off" : _file.Appeal, Help = "Where banned players can ask about their ban, such as discord.gg/abc. They see it when they try to join. At most 40 characters, or off." },
			new BoxkeeperSetting { Name = "pm", Value = _file.PrivateMessages, Choices = new List<string> { "everyone", "staff", "off" }, Help = "Who can start private messages with !pm. With staff, players can only answer." },
			new BoxkeeperSetting { Name = "logs", Value = _file.Logs.Count == 0 ? "off" : string.Join( ", ", _file.Logs ), Help = "What to write down about players: chat, kills, building, or off. Chat includes private messages. Staff who can read the log can read it." },
			new BoxkeeperSetting { Name = "logdays", Value = _file.LogDays.ToString(), Help = "After how many days chat, kills and building are deleted." },
			new BoxkeeperSetting { Name = "evaders", Value = _file.Evaders, Choices = new List<string> { "tell", "kick", "off" }, Help = "What happens when someone uses the same computer as a banned player: tell the staff, kick them, or off. People on the whitelist are left alone." },
			new BoxkeeperSetting { Name = "computerids", Value = _file.ComputerIds ? "on" : "off", Choices = OnOff, Help = "Recognise computers by their hardware and by an ID that players' games keep, to notice other accounts of a banned player." },
			new BoxkeeperSetting { Name = "language", Value = _file.Language, Choices = BoxkeeperLanguages.All.ToList(), Help = "The language of what players see, of the log and of messages to Discord. In the panel, everyone picks their own." },
			new BoxkeeperSetting { Name = "menukey", Value = _file.MenuKey, Help = "The key that opens this menu." }
		};
		foreach ( var rank in BanRanks().OrderBy( r => r ) )
		{
			var longest = LongestBan( rank );
			all.Add( new BoxkeeperSetting
			{
				Name = "limit.ban." + rank, Value = longest < 0 ? "off" : BoxkeeperText.Short( longest ),
				Help = "The longest ban this rank can give, such as 1d or 2w. Use off for no limit. Bans that follow from warnings have no limit."
			} );
		}
		foreach ( var limit in _rankLimits )
			foreach ( var rank in AllRanks().OrderBy( r => r ) )
			{
				var most = Limit( limit.Name + "." + rank );
				if ( most < 0 && limit.OnlySet ) continue;
				all.Add( new BoxkeeperSetting { Name = "limit." + limit.Name + "." + rank, Value = most < 0 ? "off" : most.ToString(), Help = limit.Help } );
			}
		foreach ( var own in _own )
			all.Add( new BoxkeeperSetting { Name = own.Name, Title = own.Title, Group = own.Group, Value = own.Read?.Invoke() ?? Of( own.Name ), Help = own.Help, Choices = own.Choices, Longest = own.Longest == Longest ? null : own.Longest } );
		return all;
	}

	/// <summary>The ranks that can ban, and so can have a longest ban.</summary>
	public Func<List<string>> BanRanks { get; set; } = () => new List<string>();

	public Func<List<string>> AllRanks { get; set; } = () => new List<string>();

	// What modules add

	public void Add( BoxkeeperOwnSetting setting )
	{
		setting.Name = setting.Name.ToLower();
		_own.RemoveAll( s => s.Name == setting.Name );
		_own.Add( setting );
	}

	public void Add( BoxkeeperRankLimit limit ) => _rankLimits.Add( limit );

	/// <summary>Takes out a module's settings. Their values stay, for when it comes back.</summary>
	public void TakeOut( BoxkeeperModule module )
	{
		_own.RemoveAll( s => s.Module == module );
		_rankLimits.RemoveAll( l => l.Module == module );
	}

	/// <summary>The value of a module's setting.</summary>
	public string Of( string name )
	{
		name = name.ToLower();
		return _file.Modules.TryGetValue( name, out var value ) ? value : _own.FirstOrDefault( s => s.Name == name )?.Value;
	}

	/// <summary>Whether someone has changed a module's setting.</summary>
	public bool IsChanged( string name ) => _file.Modules.ContainsKey( name.ToLower() );

	/// <summary>Remembers a value that is in use already, because it was changed in another way. Nothing is checked or told.</summary>
	public void Keep( string name, string value )
	{
		name = name.ToLower();
		if ( _file.Modules.TryGetValue( name, out var old ) && old == value ) return;
		_file.Modules[name] = value;
		Changed();
	}

	/// <summary>Where players are jailed on a map, or null when that is wherever they stand.</summary>
	public BoxkeeperPlace JailPlace( string map ) => _file.JailPlaces.FirstOrDefault( p => p.Map == map );

	/// <param name="place">Null takes it away.</param>
	public void SetJailPlace( string map, BoxkeeperPlace place )
	{
		_file.JailPlaces.RemoveAll( p => p.Map == map );
		if ( place != null ) _file.JailPlaces.Add( place );
		Changed();
	}

	public void Allow( string steamId, string name )
	{
		_file.Allowed.RemoveAll( a => a.SteamId == steamId );
		_file.Allowed.Add( new BoxkeeperAllowed { SteamId = steamId, Name = name } );
		_allowed = null;
		Changed();
	}

	public bool Disallow( string steamId )
	{
		if ( _file.Allowed.RemoveAll( a => a.SteamId == steamId ) == 0 ) return false;
		_allowed = null;
		Changed();
		return true;
	}

	/// <summary>The rule for exactly this many warnings, or the highest one below it once people are past the last rule.</summary>
	public BoxkeeperWarningRule RuleFor( int warnings )
	{
		var last = _file.WarningRules.OrderByDescending( r => r.Warnings ).FirstOrDefault();
		if ( last != null && warnings > last.Warnings ) return last;
		return _file.WarningRules.FirstOrDefault( r => r.Warnings == warnings );
	}

	/// <summary>A limit used by a gamemode module, or -1 when none is set.</summary>
	public int Limit( string name ) => _file.Limits.TryGetValue( name, out var limit ) ? limit : -1;

	/// <summary>The longest ban in minutes that people with this rank can give, or -1 when any length is fine.</summary>
	public int LongestBan( string rank ) => Limit( "ban." + rank );

	/// <summary>Changes one setting from text. Returns null when it worked, or what was wrong.</summary>
	public string Change( string name, string value )
	{
		name = BoxkeeperText.Clean( name, 60 ).ToLower();
		var own = _own.FirstOrDefault( s => s.Name == name );
		value = BoxkeeperText.Clean( value, own?.Longest ?? Longest );
		if ( name == "whitelist" )
		{
			if ( value != "on" && value != "off" ) return "Use on or off.";
			_file.Whitelist = value == "on";
		}
		else if ( name == "warningdays" )
		{
			if ( !int.TryParse( value, out var days ) || days < 1 || days > 3650 ) return "Use a number of days from 1 to 3650.";
			_file.WarningDays = days;
		}
		else if ( name == "warnings" )
		{
			var rules = value == "off" ? new List<BoxkeeperWarningRule>() : ReadRules( value );
			if ( rules == null ) return "Write it like this: 2 gag 1h, 3 kick, 4 ban 1d. Or use off.";
			_file.WarningRules = rules;
		}
		else if ( name == "reasons" )
		{
			var reasons = value == "off" ? new List<BoxkeeperReason>() : BoxkeeperReason.Read( value );
			if ( reasons.Count > 12 || reasons.Any( r => r.Text.Length > 60 ) ) return "Use up to 12 reasons of up to 60 characters, with commas between them.";
			_file.Reasons = reasons;
		}
		else if ( name == "appeal" )
		{
			if ( Encoding.UTF8.GetByteCount( value ) > 40 ) return "That is too long. Use at most 40 characters.";
			_file.Appeal = value == "off" ? "" : value;
		}
		else if ( name == "pm" )
		{
			if ( value != "everyone" && value != "staff" && value != "off" ) return "Use everyone, staff or off.";
			_file.PrivateMessages = value;
		}
		else if ( name == "logs" )
		{
			var kinds = value.ToLower().Split( ',' ).Select( k => k.Trim() ).Where( k => k != "" && k != "off" ).ToList();
			if ( value == "" || kinds.Any( k => !Kinds.Contains( k ) ) ) return "Use any of chat, kills and building, with commas between them, or off.";
			_file.Logs = Kinds.Where( k => kinds.Contains( k ) ).ToList();
		}
		else if ( name == "logdays" )
		{
			if ( !int.TryParse( value, out var days ) || days < 1 || days > 365 ) return "Use a number of days from 1 to 365.";
			_file.LogDays = days;
		}
		else if ( name == "evaders" )
		{
			if ( value != "tell" && value != "kick" && value != "off" ) return "Use tell, kick or off.";
			_file.Evaders = value;
		}
		else if ( name == "computerids" )
		{
			if ( value != "on" && value != "off" ) return "Use on or off.";
			_file.ComputerIds = value == "on";
		}
		else if ( name == "language" )
		{
			if ( !BoxkeeperLanguages.All.Contains( value.ToLower() ) ) return BoxkeeperSay.It( "Use one of these: {0}.", string.Join( ", ", BoxkeeperLanguages.All ) );
			_file.Language = value.ToLower();
			BoxkeeperSay.Use( _file.Language );
		}
		else if ( name == "menukey" )
		{
			if ( value.Length == 0 || value.Length > 12 || !value.All( c => char.IsLetterOrDigit( c ) ) ) return "Use the name of a key, such as F8.";
			_file.MenuKey = value.ToUpper();
		}
		else if ( name.StartsWith( "limit.ban." ) )
		{
			var rank = name.Substring( 10 );
			var longest = BoxkeeperText.ParseMinutes( value );
			if ( value == "off" ) _file.Limits.Remove( "ban." + rank );
			else if ( !BanRanks().Contains( rank ) ) return BoxkeeperSay.It( "\"{0}\" isn't a rank that can have a longest ban.", rank );
			else if ( longest <= 0 ) return "Use a length such as 1d or 2w, or off for no limit.";
			else _file.Limits["ban." + rank] = (int)longest;
		}
		else if ( name.StartsWith( "limit." ) && name.Length > 6 )
		{
			if ( value == "off" ) _file.Limits.Remove( name.Substring( 6 ) );
			else if ( int.TryParse( value, out var limit ) && limit >= 0 && limit <= 100000 ) _file.Limits[name.Substring( 6 )] = limit;
			else return "Use a number, or off for no limit.";
		}
		else if ( own != null )
		{
			var problem = own.Check?.Invoke( value );
			if ( problem != null ) return problem;
			_file.Modules[name] = value;
			own.Changed?.Invoke( value );
		}
		else return BoxkeeperSay.It( "There is no setting called \"{0}\". The menu's Settings page lists them all.", name );

		Changed();
		return null;
	}

	/// <summary>Reads "2 gag 1h, 3 kick, 4 ban 1d". Returns null when it doesn't make sense.</summary>
	public static List<BoxkeeperWarningRule> ReadRules( string text )
	{
		var rules = new List<BoxkeeperWarningRule>();
		foreach ( var part in text.ToLower().Split( ',' ) )
		{
			var words = part.Split( ' ' ).Where( w => w != "" ).ToList();
			if ( words.Count < 2 || !int.TryParse( words[0], out var count ) || count < 1 || count > 100 ) return null;
			var rule = new BoxkeeperWarningRule { Warnings = count, Action = words[1] };
			if ( rule.Action == "ban" || rule.Action == "gag" ) rule.Minutes = words.Count == 3 ? BoxkeeperText.ParseMinutes( words[2] ) : -1;
			else if ( rule.Action != "kick" || words.Count != 2 ) return null;
			if ( rule.Minutes < 0 ) return null;
			rules.Add( rule );
		}
		return rules;
	}

	void Changed()
	{
		_file.Rev++;
		_unsaved = true;
	}
}

public sealed class BoxkeeperSetting
{
	public string Name { get; set; }

	/// <summary>What people read instead of the name, or null.</summary>
	public string Title { get; set; }

	/// <summary>The heading it goes under, or null.</summary>
	public string Group { get; set; }

	public string Value { get; set; }
	public string Help { get; set; }

	/// <summary>Every value it can have, or null when that is a matter of <see cref="Help"/>.</summary>
	public List<string> Choices { get; set; }

	/// <summary>The most it can hold, or null for <see cref="BoxkeeperSettings.Longest"/>.</summary>
	public int? Longest { get; set; }
}

/// <summary>A setting that a module adds.</summary>
public sealed class BoxkeeperOwnSetting
{
	/// <summary>The module's name, a dot and its own.</summary>
	public string Name { get; set; }

	/// <summary>What it is until someone changes it.</summary>
	public string Value { get; set; }

	public string Title { get; set; }

	/// <summary>A heading of its own, for a long list of settings that belong together. The menu's Settings page leaves those out.</summary>
	public string Group { get; set; }

	public string Help { get; set; }
	public List<string> Choices { get; set; }

	/// <summary>The most it can hold.</summary>
	public int Longest { get; set; } = BoxkeeperSettings.Longest;

	/// <summary>Finds the value that is in use, for a setting that something else can change too. Null, or returning null, means the one that was set.</summary>
	public Func<string> Read { get; set; }

	/// <summary>Runs after someone changed it.</summary>
	public Action<string> Changed { get; set; }

	/// <summary>Returns what is wrong with a new value, or null. Without it, anything will do.</summary>
	public Func<string, string> Check { get; set; }

	public BoxkeeperModule Module { get; set; }
}

/// <summary>A number that each rank can have, such as how many things they may spawn.</summary>
public sealed class BoxkeeperRankLimit
{
	public string Name { get; set; }
	public string Help { get; set; }

	/// <summary>Only list it for ranks that have one, because there are many of them.</summary>
	public bool OnlySet { get; set; }

	public BoxkeeperModule Module { get; set; }
}
