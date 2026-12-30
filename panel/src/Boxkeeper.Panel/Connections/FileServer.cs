namespace Boxkeeper.Panel.Connections;

/// <summary>Files on a host's file server.</summary>
public interface IFileServer : IServerFiles, IAsyncDisposable
{
	/// <summary>What identifies the file server, or empty when a certificate proves who it is. See <see cref="HostAddress"/>.</summary>
	string Fingerprint { get; }

	/// <summary>The folder that this username starts in.</summary>
	string Start { get; }
}

/// <summary>
/// Files on a host's file server. Does one thing at a time over one connection, and connects again when that was lost.
/// </summary>
public abstract class FileServer<TClient> : IFileServer where TClient : class, IDisposable
{
	private readonly HostAddress _host;
	private readonly bool _trustNew;
	private readonly MissingFiles _missing;
	private readonly SemaphoreSlim _turn = new(1, 1);
	private TClient? _client;

	protected FileServer(HostAddress host, bool trustNew)
	{
		(_host, _trustNew, Fingerprint) = (host, trustNew, host.Fingerprint);
		_missing = new MissingFiles(ListFullAsync, IsUnclear);
	}

	protected HostAddress Host => _host;

	public string Fingerprint { get; private set; }

	public string Start { get; protected set; } = "/";

	/// <summary>Whether to go on with a file server that shows this fingerprint.</summary>
	protected bool Trusts(string fingerprint)
	{
		if (_host.Fingerprint == fingerprint) return true;
		if (!_trustNew || _host.Fingerprint != "") return false;
		Fingerprint = fingerprint;
		return true;
	}

	protected ProblemException WrongFingerprint() => new(
		$"The file server at {_host.Address} isn't the one from last time, or it changed its key. If your host says that it did, connect again in the settings.") { NeedsNewSettings = true };

	protected ProblemException WrongPassword(Exception e) => new($"The host doesn't accept this username or password.", e) { NeedsNewSettings = true };

	protected abstract Task<TClient> ConnectAsync(CancellationToken cancel);

	protected abstract bool IsConnected(TClient client);

	/// <summary>True when the connection itself failed, so that a new one may work.</summary>
	protected abstract bool IsLost(Exception e);

	/// <summary>Puts a failure in words, or returns null for one that isn't about the connection.</summary>
	protected abstract ProblemException? Explain(Exception e);

	/// <summary>Whether a failure, already explained, can also mean that there is no such file.</summary>
	protected virtual bool IsUnclear(Exception e) => false;

	private async Task<T> DoAsync<T>(Func<TClient, Task<T>> work, CancellationToken cancel)
	{
		await _turn.WaitAsync(cancel);
		try
		{
			// Hosts hang up after a while. That only shows when the old connection is used.
			if (_client is { } old && IsConnected(old))
			{
				try { return await work(old); }
				catch (Exception e) when (IsLost(e) && !cancel.IsCancellationRequested) { }
			}
			_client?.Dispose();
			_client = null;
			_client = await ConnectAsync(cancel);
			return await work(_client);
		}
		catch (Exception e) when (e is not (ProblemException or OperationCanceledException) && Explain(e) is { } problem) { throw problem; }
		catch (OperationCanceledException e) when (!cancel.IsCancellationRequested) { throw NoAnswer(e); }
		finally { _turn.Release(); }
	}

	protected ProblemException NoAnswer(Exception e) => new($"The file server at {_host.Address} didn't answer in time.", e);

	private string Full(string path) => RemotePath.Join(_host.Folder, path);

	public Task<byte[]?> ReadAsync(string path, CancellationToken cancel) =>
		_missing.AskAsync(Full(path), () => DoAsync(c => ReadAsync(c, Full(path), cancel), cancel), cancel);

	public Task<IReadOnlyList<ServerFile>> ListAsync(string folder, CancellationToken cancel) => ListFullAsync(Full(folder), cancel);

	private async Task<IReadOnlyList<ServerFile>> ListFullAsync(string path, CancellationToken cancel) =>
		await _missing.AskAsync(path, () => DoAsync<IReadOnlyList<ServerFile>?>(async c =>
			[.. (await ListAsync(c, path, cancel)).Where(f => f.Name is not ("." or "..")).OrderBy(f => f.Name, StringComparer.Ordinal)], cancel), cancel) ?? [];

	public Task WriteAsync(string path, byte[] contents, CancellationToken cancel) => DoAsync(async c =>
	{
		// Written under another name first, so that nobody reads half of it.
		var full = Full(path);
		await UploadAsync(c, full + ".tmp", contents, cancel);
		await ReplaceAsync(c, full + ".tmp", full, cancel);
		return true;
	}, cancel);

	public Task DeleteAsync(string path, CancellationToken cancel) => _missing.AskAsync(Full(path), () => DoAsync<string?>(async c =>
	{
		await DeleteAsync(c, Full(path), cancel);
		return null;
	}, cancel), cancel);

	/// <summary>Null when there is no such file.</summary>
	protected abstract Task<byte[]?> ReadAsync(TClient client, string path, CancellationToken cancel);

	/// <summary>Empty when there is no such folder. Leaves out links.</summary>
	protected abstract Task<List<ServerFile>> ListAsync(TClient client, string path, CancellationToken cancel);

	/// <summary>Writes a file, and makes the folders it needs.</summary>
	protected abstract Task UploadAsync(TClient client, string path, byte[] contents, CancellationToken cancel);

	/// <summary>Renames a file onto one that may exist.</summary>
	protected abstract Task ReplaceAsync(TClient client, string from, string target, CancellationToken cancel);

	/// <summary>Does nothing when there is no such file.</summary>
	protected abstract Task DeleteAsync(TClient client, string path, CancellationToken cancel);

	public async ValueTask DisposeAsync()
	{
		await _turn.WaitAsync();
		_client?.Dispose();
		_client = null;
		_turn.Dispose();
		GC.SuppressFinalize(this);
	}
}
