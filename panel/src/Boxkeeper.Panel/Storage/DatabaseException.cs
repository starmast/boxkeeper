namespace Boxkeeper.Panel.Storage;

/// <summary>
/// The panel can't use its database at the moment, such as while that restarts. It says nothing about the game server or the request that it got in
/// the way of, so most things just try again later. The database itself writes in the panel's log that it is away, once.
/// </summary>
public sealed class DatabaseException(Exception? inner = null) : Exception("The panel can't use its database.", inner)
{
	/// <summary>What people read.</summary>
	public static Text Text => $"The panel can't use its database at the moment. Your servers keep running.";
}

/// <summary>What the owner has to change before the panel can start. They read it where they started the panel, in English like the rest of its log.</summary>
public sealed class DatabaseRefusedException(string message) : Exception(message)
{
	/// <summary>Whether it may work later without anyone changing anything.</summary>
	public bool IsAway { get; init; }
}
