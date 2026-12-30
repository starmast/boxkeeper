using Sandbox.UI;

/// <summary>Permissions that Sandbox's own admin menu lists, so an owner can also give them out there.</summary>
public static class BoxkeeperPermissions
{
	[Permission, Title( "Boxkeeper staff" ), Description( "See Boxkeeper's page in the spawn menu." )]
	public const string Menu = "boxkeeper.staff";
}

/// <summary>Boxkeeper's page in the spawn menu, under Utilities. It holds the same menu as Boxkeeper's own window.</summary>
[Icon( "shield" ), Title( "Players and reports" ), Group( "Boxkeeper" ), Order( -100 )]
public sealed class BoxkeeperUtilityPage : UtilityPage
{
	public BoxkeeperUtilityPage()
	{
		StyleSheet.Parse( ".boxkeeper-page { flex-direction: column; height: 100%; } .boxkeeper-page .boxkeeper-menu { flex-direction: column; background-color: #1b1f27; border-radius: 8px; overflow: hidden; } .boxkeeper-page .boxkeeper-tabs { flex-direction: row; flex-wrap: wrap; width: 100%; } .boxkeeper-page .boxkeeper-tab { padding: 5px 7px; } .boxkeeper-page .boxkeeper-main { padding: 10px; } .boxkeeper-page .boxkeeper-row { flex-wrap: wrap; }" );
		AddClass( "boxkeeper-page" );
		AddChild( new BoxkeeperMenu() );
	}

	public override bool IsPageVisible() => Permissions.Has( Connection.Local, BoxkeeperPermissions.Menu );
}
