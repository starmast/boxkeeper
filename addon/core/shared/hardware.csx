/// <summary>
/// Passes a question on to the compiled class in addon/plugin/BoxkeeperHardware.cs, which not every server has. Nothing else belongs
/// in this file: a script class that names something missing can't be used at all.
/// </summary>
public static class BoxkeeperHardwareLink
{
	public static string Id( string salt ) => BoxkeeperHardware.Id( salt );
}
