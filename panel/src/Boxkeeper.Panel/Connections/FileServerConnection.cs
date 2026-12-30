namespace Boxkeeper.Panel.Connections;

/// <summary>A rented server that can only be reached through its files, over SFTP or FTP.</summary>
public sealed class FileServerConnection(IFileServer files, TimeSpan pace) : IServerConnection
{
	public IServerFiles Files => files;
	public IServerPower? Power => null;
	public TimeSpan Pace => pace;
	public Text? Trouble => null;

	public ValueTask DisposeAsync() => files.DisposeAsync();
}
