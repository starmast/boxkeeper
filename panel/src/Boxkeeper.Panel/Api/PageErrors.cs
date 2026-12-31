namespace Boxkeeper.Panel.Api;

/// <summary>Writes mistakes in the panel's pages into its log. Otherwise only the browser that had them would know.</summary>
public sealed class PageErrors(ILogger<PageErrors> logger, TimeProvider clock)
{
	/// <summary>How many to write down in an hour. A page can make the same mistake again and again, and anyone who can sign in can send some.</summary>
	private const int Most = 20;

	private readonly Lock _lock = new();
	private readonly HashSet<string> _known = [];
	private DateTimeOffset _since;

	/// <param name="Stack">Where in the pages it happened.</param>
	/// <param name="Page">The part of the address after the #.</param>
	public sealed record Mistake(string? Message, string? Stack, string? Page);

	public void Note(Mistake mistake)
	{
		var message = Short(mistake.Message, 500);
		lock (_lock)
		{
			if (clock.GetUtcNow() - _since > TimeSpan.FromHours(1))
			{
				_since = clock.GetUtcNow();
				_known.Clear();
			}
			if (_known.Count >= Most || !_known.Add(message)) return;
		}
		logger.LogWarning("The page {Page} made a mistake: {Message}\n{Stack}", Short(mistake.Page, 100), message, Short(mistake.Stack, 4000));
	}

	private static string Short(string? text, int most) => text is null ? "?" : text.Length <= most ? text : text[..most] + "…";
}
