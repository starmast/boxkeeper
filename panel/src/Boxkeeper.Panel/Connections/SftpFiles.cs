using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Boxkeeper.Panel.Connections;

/// <param name="trustNew">Accept a file server that hasn't been seen before. Only for the first connection.</param>
public sealed class SftpFiles(HostAddress host, bool trustNew = false) : FileServer<SftpClient>(host, trustNew)
{
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
	private bool _canReplace = true;

	protected override async Task<SftpClient> ConnectAsync(CancellationToken cancel)
	{
		// Some hosts only offer the second way, which asks a question and gets the password as the answer.
		var asked = new KeyboardInteractiveAuthenticationMethod(Host.User);
		asked.AuthenticationPrompt += (_, e) => { foreach (var prompt in e.Prompts) prompt.Response = Host.Secret; };
		var how = new Renci.SshNet.ConnectionInfo(Host.Address, Host.Port == 0 ? 22 : Host.Port, Host.User, new PasswordAuthenticationMethod(Host.User, Host.Secret), asked) { Timeout = Patience };

		var client = new SftpClient(how) { OperationTimeout = Patience, KeepAliveInterval = TimeSpan.FromSeconds(30) };
		var isWrong = false;
		client.HostKeyReceived += (_, e) => e.CanTrust = !(isWrong = !Trusts("SHA256:" + e.FingerPrintSHA256));
		try
		{
			await client.ConnectAsync(cancel);
			Start = client.WorkingDirectory;
			return client;
		}
		catch (Exception e)
		{
			client.Dispose();
			if (isWrong) throw WrongFingerprint();
			if (e is SshAuthenticationException) throw WrongPassword(e);
			throw;
		}
	}

	protected override bool IsConnected(SftpClient client) => client.IsConnected;

	protected override bool IsLost(Exception e) => e is SshConnectionException or SocketException or ObjectDisposedException or SshOperationTimeoutException;

	protected override bool IsUnclear(Exception e) => e.InnerException is SftpException and not SftpPermissionDeniedException;

	protected override ProblemException? Explain(Exception e) => e switch
	{
		SshOperationTimeoutException => NoAnswer(e),
		SocketException or SshConnectionException or ObjectDisposedException => new ProblemException($"The file server at {Host.Address} can't be reached: {e.Message}", e),
		SftpPermissionDeniedException => new ProblemException($"The host doesn't let this username use the server's files.", e),
		SshException => new ProblemException($"The host's file server refused: {e.Message}", e),
		_ => null,
	};

	protected override async Task<byte[]?> ReadAsync(SftpClient client, string path, CancellationToken cancel)
	{
		using var memory = new MemoryStream();
		try { await client.DownloadFileAsync(path, memory, cancel); }
		catch (SftpPathNotFoundException) { return null; }
		return memory.ToArray();
	}

	protected override async Task<List<ServerFile>> ListAsync(SftpClient client, string path, CancellationToken cancel)
	{
		var found = new List<ServerFile>();
		try
		{
			await foreach (var file in client.ListDirectoryAsync(path, cancel))
				if (file.IsDirectory || file.IsRegularFile) found.Add(new ServerFile(file.Name, file.IsDirectory, file.Length, file.LastWriteTimeUtc));
		}
		catch (SftpPathNotFoundException) { return []; }
		return found;
	}

	protected override async Task UploadAsync(SftpClient client, string path, byte[] contents, CancellationToken cancel)
	{
		using var memory = new MemoryStream(contents);
		try { await client.UploadFileAsync(memory, path, cancel); }
		catch (SftpException)
		{
			await MakeFolderAsync(client, RemotePath.Parent(path), cancel);
			memory.Position = 0;
			await client.UploadFileAsync(memory, path, cancel);
		}
	}

	private static async Task MakeFolderAsync(SftpClient client, string path, CancellationToken cancel)
	{
		if (path == "/" || await ExistsAsync()) return;
		await MakeFolderAsync(client, RemotePath.Parent(path), cancel);
		await client.CreateDirectoryAsync(path, cancel);

		async Task<bool> ExistsAsync()
		{
			try { return await client.ExistsAsync(path, cancel); }
			catch (SftpException) { return false; }
		}
	}

	protected override async Task ReplaceAsync(SftpClient client, string from, string target, CancellationToken cancel)
	{
		// The usual rename refuses to replace a file. This extension does it in one step, but not every server has it.
		if (_canReplace)
		{
			try
			{
				await Task.Run(() => client.RenameFile(from, target, isPosix: true), cancel);
				return;
			}
			catch (Exception e) when (e is NotSupportedException or SftpException) { }
		}
		await DeleteAsync(client, target, cancel);
		await client.RenameFileAsync(from, target, cancel);
		_canReplace = false; // That helped, so start with it next time.
	}

	protected override async Task DeleteAsync(SftpClient client, string path, CancellationToken cancel)
	{
		try { await client.DeleteFileAsync(path, cancel); }
		catch (SftpPathNotFoundException) { }
	}
}
