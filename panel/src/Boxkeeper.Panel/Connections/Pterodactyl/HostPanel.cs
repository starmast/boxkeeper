using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Boxkeeper.Panel.Connections.Pterodactyl;

/// <summary>A server that an API key can reach.</summary>
public sealed record HostedServer(string Id, string Name, string? Node);

/// <summary>The host's panel answered, but not with what was asked for.</summary>
public sealed class HostRefusedException(HttpStatusCode status, Text text) : ProblemException(text)
{
	public HttpStatusCode Status => status;
}

/// <summary>A host's Pterodactyl or Pelican panel, used with one person's API key.</summary>
public sealed class HostPanel(IHttpClientFactory http, Uri address, string key)
{
	public const string Client = "hosts";
	private const int Tries = 4;
	private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(60);
	private static readonly TimeSpan Usual = TimeSpan.FromSeconds(30);

	/// <summary>Packing and downloading many files. The host itself gives up after 15 minutes.</summary>
	private static readonly TimeSpan Long = TimeSpan.FromMinutes(16);

	public Uri Address => address;

	/// <summary>Every server this key can reach.</summary>
	public async Task<List<HostedServer>> ServersAsync(CancellationToken cancel)
	{
		var found = new List<HostedServer>();
		for (var page = 1; page <= 20; page++)
		{
			var (servers, pages) = await GetAsync($"?page={page}", answer => (
				answer.GetProperty("data").EnumerateArray().Select(d => d.GetProperty("attributes")).Select(s => new HostedServer(
					s.GetProperty("identifier").GetString()!, s.GetProperty("name").GetString()!, s.TryGetProperty("node", out var node) ? node.GetString() : null)).ToList(),
				answer.TryGetProperty("meta", out var meta) ? meta.GetProperty("pagination").GetProperty("total_pages").GetInt32() : 1), cancel);
			found.AddRange(servers);
			if (page >= pages) break;
		}
		return found;
	}

	/// <param name="read">Takes what is needed out of the answer.</param>
	public async Task<T> GetAsync<T>(string path, Func<JsonElement, T> read, CancellationToken cancel)
	{
		using var response = await SendAsync(HttpMethod.Get, path, null, Usual, cancel);
		return await UnderstandAsync(response, read, cancel);
	}

	private static async Task<T> UnderstandAsync<T>(HttpResponseMessage response, Func<JsonElement, T> read, CancellationToken cancel)
	{
		try { return read(await response.Content.ReadFromJsonAsync<JsonElement>(cancel)); }
		catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentNullException or NotSupportedException)
		{
			throw new ProblemException(NotAnAnswer, e);
		}
	}

	public async Task<byte[]> ReadAsync(string path, CancellationToken cancel)
	{
		using var response = await SendAsync(HttpMethod.Get, path, null, Usual, cancel);
		return await response.Content.ReadAsByteArrayAsync(cancel);
	}

	public async Task PostAsync(string path, object body, CancellationToken cancel) =>
		(await SendAsync(HttpMethod.Post, path, () => JsonContent.Create(body), Usual, cancel)).Dispose();

	/// <summary>The same for something that can take minutes and has an answer.</summary>
	public async Task<T> PostAsync<T>(string path, object body, Func<JsonElement, T> read, CancellationToken cancel)
	{
		using var response = await SendAsync(HttpMethod.Post, path, () => JsonContent.Create(body), Long, cancel);
		return await UnderstandAsync(response, read, cancel);
	}

	public async Task PostAsync(string path, byte[] body, CancellationToken cancel) =>
		(await SendAsync(HttpMethod.Post, path, () => new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("text/plain") } }, Usual, cancel)).Dispose();

	/// <summary>Downloads from an address that the host's panel gave us, which has its own key inside. Large files don't stay in memory.</summary>
	public async Task<Stream> DownloadAsync(string link, CancellationToken cancel)
	{
		using var client = http.CreateClient(Client);
		using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
		limit.CancelAfter(Long);
		var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Options = FileOptions.DeleteOnClose | FileOptions.Asynchronous };
		if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
		var file = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), options);
		try
		{
			using var response = await client.GetAsync(new Uri(link), HttpCompletionOption.ResponseHeadersRead, limit.Token);
			response.EnsureSuccessStatusCode();
			await response.Content.CopyToAsync(file, limit.Token);
			file.Position = 0;
			return file;
		}
		catch (Exception e)
		{
			await file.DisposeAsync();
			if (e is HttpRequestException or UriFormatException) throw new ProblemException($"A file couldn't be downloaded from the host: {e.Message}", e);
			if (e is OperationCanceledException && !cancel.IsCancellationRequested) throw new ProblemException($"The host took too long to send a file.", e);
			throw;
		}
	}

	private static Text NotAnAnswer => $"That address answered with something that isn't a Pterodactyl or Pelican panel. If it is one, it may be blocking programs that aren't browsers.";

	private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Func<HttpContent>? content, TimeSpan most, CancellationToken cancel)
	{
		using var client = http.CreateClient(Client);
		for (var attempt = 1; ; attempt++)
		{
			using var request = new HttpRequestMessage(method, new Uri(address, "/api/client" + path)) { Content = content?.Invoke() };
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
			request.Headers.Accept.ParseAdd("application/json");

			using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
			limit.CancelAfter(most);
			HttpResponseMessage response;
			try { response = await client.SendAsync(request, limit.Token); }
			catch (HttpRequestException e) { throw new ProblemException($"The host's panel at {address.Host} can't be reached: {e.Message}", e); }
			catch (OperationCanceledException e) when (!cancel.IsCancellationRequested) { throw new ProblemException($"The host's panel at {address.Host} didn't answer in time.", e); }

			if (response.IsSuccessStatusCode) return response;
			using (response)
			{
				if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt == Tries) throw await ProblemAsync(response, cancel);

				// The key has a limited number of requests a minute, shared by everything that uses it.
				var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 * attempt);
				await Task.Delay(wait < LongestWait ? wait : LongestWait, cancel);
			}
		}
	}

	private static async Task<ProblemException> ProblemAsync(HttpResponseMessage response, CancellationToken cancel)
	{
		var status = response.StatusCode;
		if ((int)status is >= 300 and < 400) return new ProblemException($"The host's panel has moved to another address. Enter the address you see in your browser there.") { NeedsNewSettings = true };

		string? detail = null;
		try
		{
			var answer = await response.Content.ReadFromJsonAsync<JsonElement>(cancel);
			detail = answer.GetProperty("errors")[0].GetProperty("detail").GetString();
		}
		catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or NotSupportedException) { }

		return status switch
		{
			HttpStatusCode.Unauthorized => new ProblemException($"The host's panel doesn't accept this API key. Make a new one there and enter it here.") { NeedsNewSettings = true },
			HttpStatusCode.Forbidden when detail is null => new ProblemException(NotAnAnswer),
			HttpStatusCode.Forbidden => new HostRefusedException(status, $"The host's panel doesn't allow this API key to do that."),
			HttpStatusCode.NotFound when detail is null => new ProblemException(NotAnAnswer),
			HttpStatusCode.TooManyRequests => new HostRefusedException(status, $"The host's panel says there were too many requests. Try again in a minute."),
			_ => new HostRefusedException(status, $"The host's panel refused: {detail ?? $"error {(int)status}"}"),
		};
	}
}
