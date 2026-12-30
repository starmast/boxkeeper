namespace Boxkeeper.Panel.Connections;

/// <summary>Paths on a server that isn't this computer. They always use "/".</summary>
public static class RemotePath
{
	/// <summary>A path inside the server's folder. Refuses anything that would leave it.</summary>
	public static string Join(string folder, string path)
	{
		if (path.Contains('\\') || path.Split('/').Any(p => p is "." or "..")) throw new ArgumentException("That path is outside the server's folder.", nameof(path));
		return $"/{folder.Trim('/')}/{path.Trim('/')}".Replace("//", "/", StringComparison.Ordinal);
	}

	/// <summary>The folder that a file or folder is in.</summary>
	public static string Parent(string path) => path[..Math.Max(1, path.LastIndexOf('/'))];
}
