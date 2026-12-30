using System;
using System.Security.Cryptography;
using System.Text;
using Sandbox.Engine;

/// <summary>
/// Makes an ID from the parts of a player's computer, so that a banned player who comes back with another account is noticed. It
/// runs in the player's own game. Only the ID leaves it, never what the parts are, and every server gets a different one. Servers that
/// share their bans in one panel get a second one that is the same on all of them.
///
/// Scripts can't read this, so it has to be compiled together with the gamemode: it belongs in the gamemode's Code folder. The panel
/// puts it there along with the addon. The addon works the same without it, but then only knows the ID that players' games keep.
/// If a game update ever breaks it, the gamemode doesn't start. Then delete this file.
/// </summary>
public static class BoxkeeperHardware
{
	/// <summary>32 characters from 0-9 and a-f, or nothing if the game doesn't know the parts.</summary>
	public static string Id( string salt )
	{
		if ( IsUnknown( SystemInfo.ProcessorName ) || IsUnknown( SystemInfo.Gpu ) || SystemInfo.TotalMemory == 0 || SystemInfo.StorageSizeTotal <= 0 ) return "";

		// Only what stays the same for years. The clock speed is measured at every start, and updates change the version of Windows.
		var parts = string.Join( "|", SystemInfo.ProcessorName.Trim(), (int)SystemInfo.ProcessorCount, SystemInfo.TotalMemory, SystemInfo.Gpu.Trim(), SystemInfo.StorageSizeTotal, salt );
		return Convert.ToHexString( SHA256.HashData( Encoding.UTF8.GetBytes( parts ) ) ).Substring( 0, 32 ).ToLowerInvariant();
	}

	static bool IsUnknown( string part ) => string.IsNullOrWhiteSpace( part ) || part == "unset";
}
