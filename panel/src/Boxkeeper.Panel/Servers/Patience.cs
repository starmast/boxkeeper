namespace Boxkeeper.Panel.Servers;

/// <summary>How long the panel waits for things. Tests use shorter times.</summary>
public sealed record Patience
{
	/// <summary>Between looks at the files of a server on this computer.</summary>
	public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(400);

	/// <summary>For the addon to answer a command.</summary>
	public TimeSpan Reply { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>For a server to load before the addon should be answering.</summary>
	public TimeSpan Start { get; init; } = TimeSpan.FromSeconds(90);

	/// <summary>Without a heartbeat before the addon counts as silent.</summary>
	public TimeSpan Heartbeat { get; init; } = TimeSpan.FromSeconds(15);

	/// <summary>For one unreadable event before moving on to the ones after it.</summary>
	public TimeSpan Event { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>After a crash before starting again.</summary>
	public TimeSpan AfterCrash { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>Between looks at Steam profiles. Steam turns away those who ask too much.</summary>
	public TimeSpan SteamProfile { get; init; } = TimeSpan.FromSeconds(3);

	/// <summary>Before asking Steam again after it was too busy.</summary>
	public TimeSpan SteamBusy { get; init; } = TimeSpan.FromMinutes(5);

	/// <summary>Between looks at whether there is something to update.</summary>
	public TimeSpan UpdateLook { get; init; } = TimeSpan.FromSeconds(30);

	/// <summary>Between questions to Steam about a new version of the game server.</summary>
	public TimeSpan GameVersions { get; init; } = TimeSpan.FromMinutes(15);

	/// <summary>Without players before a server counts as quiet. Someone who lost the connection may be on the way back.</summary>
	public TimeSpan Quiet { get; init; } = TimeSpan.FromMinutes(5);

	/// <summary>Between looks at whether it is time for what the panel does once a day.</summary>
	public TimeSpan Upkeep { get; init; } = TimeSpan.FromMinutes(5);

	/// <summary>Between looks at how busy the servers are.</summary>
	public TimeSpan Sample { get; init; } = TimeSpan.FromMinutes(1);

	/// <summary>Between looks at whether servers that share something still have the same.</summary>
	public TimeSpan Sharing { get; init; } = TimeSpan.FromSeconds(1);

	/// <summary>Before sending a server the same changes again, when its list doesn't show that they arrived.</summary>
	public TimeSpan SharingAgain { get; init; } = TimeSpan.FromSeconds(15);

	/// <summary>Before working out again who has played long enough for a rank, while nobody joins.</summary>
	public TimeSpan Playtime { get; init; } = TimeSpan.FromMinutes(1);

	// Servers with the plugin

	/// <summary>After the addon last sent its snapshot by itself before the panel goes back to looking at the files.</summary>
	public TimeSpan Pushes { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>For the plugin to answer, where the same can be done over the normal connection.</summary>
	public TimeSpan Plugin { get; init; } = TimeSpan.FromSeconds(3);

	// Servers at a game host

	/// <summary>Between looks over SFTP or FTP.</summary>
	public TimeSpan FilePoll { get; init; } = TimeSpan.FromSeconds(3);

	/// <summary>Between looks through a host's panel, which only allows so many requests a minute.</summary>
	public TimeSpan HostPoll { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>Between looks for an answer that someone is waiting for.</summary>
	public TimeSpan QuickLook { get; init; } = TimeSpan.FromSeconds(1);

	/// <summary>Between reads that nothing asked for, where the host logs every read and the addon can say when there is news.</summary>
	public TimeSpan QuietRead { get; init; } = TimeSpan.FromMinutes(5);

	/// <summary>The same, but while the console that would bring the news can't be heard.</summary>
	public TimeSpan DeafRead { get; init; } = TimeSpan.FromSeconds(30);

	/// <summary>Between questions about whether a server is running. The host's own answer can be 20 seconds old.</summary>
	public TimeSpan HostState { get; init; } = TimeSpan.FromSeconds(20);

	public TimeSpan HostStart { get; init; } = TimeSpan.FromSeconds(60);
	public TimeSpan HostStop { get; init; } = TimeSpan.FromSeconds(60);

	/// <summary>Before connecting to the console again. It doubles each time.</summary>
	public TimeSpan HostConsole { get; init; } = TimeSpan.FromSeconds(3);

	/// <summary>The longest wait after a connection keeps failing.</summary>
	public TimeSpan Trouble { get; init; } = TimeSpan.FromMinutes(1);

	/// <summary>The same, after a wrong password or key. Trying often could make the host block this computer.</summary>
	public TimeSpan Refused { get; init; } = TimeSpan.FromMinutes(10);
}
