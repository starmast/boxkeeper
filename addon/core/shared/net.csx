/// <summary>
/// The messages between the server and players' games. Anyone can send the first group, so the server checks each one's
/// sender. Only the server can send the second group.
/// </summary>
public static class BoxkeeperNet
{
	public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
	};

	[Rpc.Host] public static void Ready() => BoxkeeperMenuServer.Ready( Rpc.Caller );
	[Rpc.Host] public static void Computer( string salt, string saved, string hardware ) => BoxkeeperMenuServer.Computer( Rpc.Caller, salt, saved, hardware );
	[Rpc.Host] public static void AskPage( string page ) => BoxkeeperMenuServer.Page( Rpc.Caller, page );
	[Rpc.Host] public static void Request( string json ) => BoxkeeperMenuServer.Request( Rpc.Caller, json );
	[Rpc.Host] public static void Type( string line ) => BoxkeeperMenuServer.Type( Rpc.Caller, line );

	[Rpc.Broadcast( NetFlags.HostOnly )] public static void Welcome( string menuKey ) => BoxkeeperClient.Welcome( menuKey );
	[Rpc.Broadcast( NetFlags.HostOnly )] public static void AskComputer( string salt ) => BoxkeeperClient.AskComputer( salt );
	[Rpc.Broadcast( NetFlags.HostOnly )] public static void KeepComputer( string salt, string id ) => BoxkeeperClient.KeepComputer( salt, id );
	[Rpc.Broadcast( NetFlags.HostOnly )] public static void ShowPage( string json ) => BoxkeeperClient.ShowPage( json );
	[Rpc.Broadcast( NetFlags.HostOnly )] public static void Reply( bool ok, string text ) => BoxkeeperClient.Reply( ok, text );
	[Rpc.Broadcast( NetFlags.HostOnly )] public static void OpenMenu() => BoxkeeperClient.OpenMenu();
	[Rpc.Broadcast( NetFlags.HostOnly )] public static void Notice( string text, bool important ) => BoxkeeperClient.Notice( text, important );
	[Rpc.Broadcast( NetFlags.HostOnly )] public static void Move( Vector3 place ) => BoxkeeperClient.Move( place );
	[Rpc.Broadcast( NetFlags.HostOnly )] public static void Freeze( bool on, Vector3 place ) => BoxkeeperClient.Freeze( on, place );
	[Rpc.Broadcast( NetFlags.HostOnly )] public static void Watch( Guid player ) => BoxkeeperClient.Watch( player );
	[Rpc.Broadcast( NetFlags.HostOnly )] public static void Hide( string steamIds ) => BoxkeeperClient.Hide( steamIds );
	[Rpc.Broadcast( NetFlags.HostOnly )] public static void Mutes( string steamIds ) => BoxkeeperClient.Mutes( steamIds );

	/// <summary>Presses one of the player's own input actions for them, once.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )] public static void Press( string action ) => BoxkeeperClient.Press( action );
}
