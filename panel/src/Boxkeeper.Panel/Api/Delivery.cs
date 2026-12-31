namespace Boxkeeper.Panel.Api;

/// <summary>How pages and answers get to the browser: smaller, and only once if they can't change.</summary>
public static class Delivery
{
	/// <summary>
	/// Makes pages, scripts and JSON smaller on the way. What a page follows live isn't among the kinds that this is for, so that still arrives at once.
	/// <para>
	/// With HTTPS, the size of an answer can give away a secret in it to someone who can add text of their own to that answer. Other sites can't do that
	/// here, because the browser doesn't send the session's cookie along with their requests.
	/// </para>
	/// </summary>
	public static void AddCompression(this IServiceCollection services) => services.AddResponseCompression(o => o.EnableForHttps = true);

	/// <summary>The names of the files in "assets" change with what is in them, so a browser can keep those. It has to ask about all others each time.</summary>
	public static readonly StaticFileOptions Pages = new()
	{
		OnPrepareResponse = file => file.Context.Response.Headers.CacheControl = file.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache",
	};
}
