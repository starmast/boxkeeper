/// <summary>
/// Notices when the server can't keep up, and freezes the things of whoever has the most moving parts, since those cost the most. One person at a time,
/// until it's better.
/// </summary>
public sealed class BoxkeeperLag
{
	/// <summary>It lags when the server does less than half of its usual work for this many seconds.</summary>
	const double Patience = 5;

	/// <summary>A single long pause isn't lag, so it also has to be slow this many times in a row.</summary>
	const int Times = 3;

	/// <summary>Starting up and loading a map are slow for other reasons.</summary>
	const double WarmUp = 60;

	/// <summary>People with fewer moving parts than this aren't the cause.</summary>
	public const int Many = 30;

	readonly BoxkeeperModule _module;
	readonly BoxkeeperServer _server;
	readonly BoxkeeperProps _props;
	readonly double _start = RealTime.NowDouble;

	int _ticks;
	double _since = RealTime.NowDouble;
	double _nextNotice;

	/// <summary>How often the server ticks in a second when it is fine.</summary>
	double _usual;

	public BoxkeeperLag( BoxkeeperModule module, BoxkeeperProps props )
	{
		_module = module;
		_server = module.Server;
		_props = props;
	}

	/// <summary>For how many seconds it has been slow now, and how often we saw that. In bad lag, one tick can take seconds.</summary>
	public double Slow { get; private set; }
	int _slowTimes;

	public void Register() => _module.ChoiceSetting( "lag", "freeze", new List<string> { "freeze", "tell", "off" },
		"What happens when the server can't keep up: freeze the things of whoever has the most moving parts, only tell the staff who that is, or off." );

	/// <summary>Runs in every tick.</summary>
	public void Tick()
	{
		_ticks++;
		var now = RealTime.NowDouble;
		if ( now - _since < 1 ) return;
		var seconds = now - _since;
		var rate = _ticks / seconds;
		_since = now;
		_ticks = 0;
		if ( now - _start < WarmUp ) return;
		if ( Count( rate, seconds ) ) Act( now );
	}

	/// <summary>Takes in how many ticks a second it did for some time. Returns whether it has been slow for long enough to do something.</summary>
	public bool Count( double rate, double seconds )
	{
		_usual = Math.Max( _usual, Math.Min( rate, 60 ) );
		var isSlow = rate < _usual / 2;
		Slow = isSlow ? Slow + seconds : 0;
		_slowTimes = isSlow ? _slowTimes + 1 : 0;
		if ( Slow < Patience || _slowTimes < Times ) return false;
		Slow = _slowTimes = 0; // The next person gets a turn only if this didn't help.
		return true;
	}

	void Act( double now )
	{
		var does = _module.Get( "lag" );
		if ( does == "off" ) return;
		var worst = _props.Owners().FirstOrDefault();
		if ( worst == null || worst.Moving < Many ) Tell( now, "The server can't keep up, but nobody has many moving props. Something else is slowing it down." );
		else if ( does == "tell" ) Tell( now, BoxkeeperSay.It( "The server can't keep up. {0} has the most moving parts: {1}. Use !freezeprops to stop them.", worst.Name, worst.Moving ) );
		else Freeze( worst );
	}

	void Freeze( BoxkeeperPropOwner worst )
	{
		BoxkeeperProps.Stop( _props.Of( worst.SteamId ) );
		var player = BoxkeeperPlayers.Online( worst.SteamId );
		if ( player != null ) BoxkeeperNotice.Alert( player, "Your things were frozen, because the server couldn't keep up." );
		var sentence = BoxkeeperSay.It( "The server couldn't keep up, so the things of {0} were frozen ({1} moving parts).", worst.Name, worst.Moving );
		_server.TellStaff( BoxkeeperSay.It( "[Boxkeeper] {0}", sentence ) );
		_module.Log( "lag", worst.SteamId, sentence );
	}

	/// <summary>Not more than once in five minutes, because this can go on for long.</summary>
	void Tell( double now, string sentence )
	{
		if ( now < _nextNotice ) return;
		_nextNotice = now + 300;
		_server.TellStaff( BoxkeeperSay.It( "[Boxkeeper] {0}", sentence ) );
		_module.Log( "lag", null, sentence );
	}
}
