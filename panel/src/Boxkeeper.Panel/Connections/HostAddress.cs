using System.Net;
using System.Net.Sockets;

namespace Boxkeeper.Panel.Connections;

/// <summary>How to reach a server at a game host.</summary>
/// <param name="Kind">"pterodactyl", "sftp" or "ftp", or "plugin" for a server that calls the panel by itself.</param>
/// <param name="Address">The address of the host's web panel, or the name of its file server.</param>
/// <param name="Port">0 for the usual one.</param>
/// <param name="Secret">An API key or a password. For a plugin, the key it has to show.</param>
/// <param name="ServerId">Which server in the host's panel.</param>
/// <param name="Folder">Where the server's files are, seen through this connection. Empty for the top.</param>
/// <param name="Fingerprint">Of the file server's key, from the first time. Empty when it hasn't been seen, or when a certificate proves who it is.</param>
/// <param name="AllowPlain">Use FTP without encryption.</param>
public sealed record HostAddress(
	string Kind, string Address, int Port = 0, string User = "", string Secret = "", string ServerId = "", string Folder = "", string Fingerprint = "",
	bool AllowPlain = false)
{
	/// <summary>What is wrong with it, or null.</summary>
	public Text? Problem()
	{
		if (Kind == "plugin") return Secret == "" ? (Text)$"Make a new key for the plugin." : null;
		if (Secret.Length is 0 or > 500 || Secret.Any(char.IsControl)) return Kind == "pterodactyl" ? (Text)$"Enter an API key." : $"Enter the password.";
		if (Folder.Length > 300 || Folder.Any(char.IsControl) || Folder.Split('/', '\\').Contains("..")) return $"That folder can't be used.";
		if (Kind == "pterodactyl" && (Secret.StartsWith("ptla_", StringComparison.Ordinal) || Secret.StartsWith("papp_", StringComparison.Ordinal)))
			return $"That is a key for running the whole host. Make one in your own account there, under API credentials.";
		if (Kind == "pterodactyl") return WebAddress(Address) is null ? (Text)$"Enter the address of your host's panel, such as https://panel.example.com." : null;
		if (Kind is not ("sftp" or "ftp")) return $"Choose how your host lets you in.";
		if (Uri.CheckHostName(Address) == UriHostNameType.Unknown) return $"Enter the name of the file server, such as node1.example.com, without anything before or after it.";
		if (Port is < 0 or > 65535) return $"Ports go from 1 to 65535.";
		if (User.Length is 0 or > 200 || User.Any(char.IsControl)) return $"Enter the username.";
		return null;
	}

	/// <summary>The address of a web panel without anything after the name, or null when it isn't one that is safe to send a key to.</summary>
	public static Uri? WebAddress(string text)
	{
		if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
		if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var address) || address.UserInfo != "") return null;
		if (address.Scheme != Uri.UriSchemeHttps && !(address.Scheme == Uri.UriSchemeHttp && IsNearby(address.Host))) return null;
		return new Uri(address.GetLeftPart(UriPartial.Authority));
	}

	/// <summary>True for this computer and the local network, where HTTPS is often missing.</summary>
	private static bool IsNearby(string host)
	{
		if (!IPAddress.TryParse(host.Trim('[', ']'), out var ip)) return !host.Contains('.') || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase);
		if (IPAddress.IsLoopback(ip) || ip.IsIPv6UniqueLocal || ip.IsIPv6LinkLocal) return true;
		return ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes() is [10, ..] or [192, 168, ..] or [172, >= 16 and <= 31, ..];
	}
}
