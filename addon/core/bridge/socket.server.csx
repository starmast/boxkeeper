/// <summary>
/// Passes things on to the compiled class in addon/plugin/mount, which not every server has. Nothing else belongs in this file: a script class
/// that names something missing can't be used at all. Everything else goes through <see cref="BoxkeeperLive"/>.
/// </summary>
public static class BoxkeeperSocketLink
{
	public static bool IsOpen() => BoxkeeperSocket.IsOpen;

	public static bool TakeWake() => BoxkeeperSocket.TakeWake();

	public static void Push( string path, byte[] file ) => BoxkeeperSocket.Push( path, file );
}
