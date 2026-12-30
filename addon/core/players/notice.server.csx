/// <summary>Messages to players. They appear in chat where the gamemode has chat, and on screen where it doesn't.</summary>
public static class BoxkeeperNotice
{
	/// <summary>Tells one player something they asked for.</summary>
	public static void Tell( Connection player, string text )
	{
		using ( Rpc.FilterInclude( player ) ) BoxkeeperNet.Notice( BoxkeeperSay.It( text ), false );
	}

	/// <summary>Tells everyone something.</summary>
	public static void Everyone( string text ) => BoxkeeperNet.Notice( BoxkeeperSay.It( text ), false );

	/// <summary>Tells one player something they shouldn't miss. It always appears on screen too.</summary>
	public static void Alert( Connection player, string text )
	{
		using ( Rpc.FilterInclude( player ) ) BoxkeeperNet.Notice( BoxkeeperSay.It( text ), true );
	}
}
