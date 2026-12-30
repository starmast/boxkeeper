using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FluentFTP;
using FluentFTP.Exceptions;

namespace Boxkeeper.Panel.Connections;

/// <param name="trustNew">Accept a certificate that nobody vouches for and that hasn't been seen before. Only for the first connection.</param>
public sealed class FtpFiles(HostAddress host, bool trustNew = false) : FileServer<AsyncFtpClient>(host, trustNew)
{
	private const int Patience = 20_000;

	protected override async Task<AsyncFtpClient> ConnectAsync(CancellationToken cancel)
	{
		var isWrong = false;
		var client = new AsyncFtpClient(Host.Address, Host.User, Host.Secret, Host.Port == 0 ? 21 : Host.Port, new FtpConfig
		{
			// Never falls back to no encryption by itself, because someone in between could cause that on purpose.
			EncryptionMode = Host.AllowPlain ? FtpEncryptionMode.None : FtpEncryptionMode.Explicit,
			ConnectTimeout = Patience, ReadTimeout = Patience, DataConnectionConnectTimeout = Patience, DataConnectionReadTimeout = Patience,
			SocketKeepAlive = true, RetryAttempts = 1,
		});
		client.Encoding = Encoding.UTF8; // Without this, other letters than a to z are lost where the server doesn't say that it knows UTF-8.
		client.ValidateCertificate += (_, e) =>
		{
			var isKnown = e.PolicyErrors == SslPolicyErrors.None && Host.Fingerprint == "";
			using var certificate = new X509Certificate2(e.Certificate);
			e.Accept = isKnown || Trusts("SHA256:" + Convert.ToBase64String(SHA256.HashData(certificate.RawData)).TrimEnd('='));
			isWrong |= !e.Accept;
		};
		try
		{
			await client.Connect(cancel);
			Start = await client.GetWorkingDirectory(cancel);
			return client;
		}
		catch (Exception e)
		{
			client.Dispose();
			if (isWrong) throw WrongFingerprint();
			if (e is FtpAuthenticationException) throw WrongPassword(e);
			throw;
		}
	}

	protected override bool IsConnected(AsyncFtpClient client) => client.IsConnected;

	protected override bool IsLost(Exception e) =>
		e is SocketException or IOException or TimeoutException or ObjectDisposedException or FtpMissingSocketException || (e is FtpCommandException command && command.CompletionCode is "421")
		|| (e is FtpException && e.InnerException is { } inner && IsLost(inner));

	protected override ProblemException? Explain(Exception e) => e switch
	{
		FtpSecurityNotAvailableException => new ProblemException($"This host's FTP has no encryption. Use SFTP if the host offers it.", e) { NeedsNewSettings = true },
		_ when Mentions(e, "reuse") => new ProblemException($"This host's FTP asks for something that Boxkeeper can't do (TLS session reuse). Use SFTP if the host offers it.", e) { NeedsNewSettings = true },
		TimeoutException => NoAnswer(e),
		SocketException or IOException or ObjectDisposedException or FtpMissingSocketException => new ProblemException($"The file server at {Host.Address} can't be reached: {e.Message}", e),
		AuthenticationException => new ProblemException($"The encrypted connection to the host's FTP failed: {e.Message}", e),
		FtpException => new ProblemException($"The host's file server refused: {e.InnerException?.Message ?? e.Message}", e),
		_ => null,
	};

	private static bool Mentions(Exception? e, string word) => e is not null && (e.Message.Contains(word, StringComparison.OrdinalIgnoreCase) || Mentions(e.InnerException, word));

	private static bool IsMissing(Exception e) => e is FtpMissingObjectException || (e is FtpCommandException command && command.CompletionCode is "550" or "450") || (e is FtpException && e.InnerException is { } inner && IsMissing(inner));

	protected override async Task<byte[]?> ReadAsync(AsyncFtpClient client, string path, CancellationToken cancel)
	{
		try { return await client.DownloadBytes(path, cancel); }
		catch (Exception e) when (IsMissing(e)) { return null; }
	}

	protected override async Task<List<ServerFile>> ListAsync(AsyncFtpClient client, string path, CancellationToken cancel)
	{
		try
		{
			return [.. (await client.GetListing(path, cancel)).Where(f => f.Type is FtpObjectType.File or FtpObjectType.Directory)
				.Select(f => new ServerFile(f.Name, f.Type == FtpObjectType.Directory, Math.Max(0, f.Size)))];
		}
		catch (Exception e) when (IsMissing(e)) { return []; }
	}

	protected override async Task UploadAsync(AsyncFtpClient client, string path, byte[] contents, CancellationToken cancel)
	{
		if (await client.UploadBytes(contents, path, FtpRemoteExists.OverwriteInPlace, createRemoteDir: true, token: cancel) == FtpStatus.Failed)
			throw new ProblemException($"The host's file server didn't take the file {path}.");
	}

	protected override async Task ReplaceAsync(AsyncFtpClient client, string from, string target, CancellationToken cancel)
	{
		if (!await client.MoveFile(from, target, FtpRemoteExists.Overwrite, cancel)) throw new ProblemException($"The host's file server didn't rename the file {from}.");
	}

	protected override async Task DeleteAsync(AsyncFtpClient client, string path, CancellationToken cancel)
	{
		try { await client.DeleteFile(path, cancel); }
		catch (Exception e) when (IsMissing(e)) { }
	}
}
