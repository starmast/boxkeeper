using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Storage;
using Microsoft.Extensions.DependencyInjection;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

public sealed partial class TextTests : IDisposable
{
	private readonly PanelFixture _panel = new();
	public void Dispose() => _panel.Dispose();

	[Fact]
	public void Puts_parts_in_their_places_in_every_language()
	{
		string name = "Pat {1}", word = "x";
		Text text = $"{name} banned {word}.";
		Assert.Equal("Pat {1} banned x.", text.ToString());
		Assert.Equal("Pat {1} hat x gebannt.", text.In("de"));
		Assert.Equal("Pat {1} banned x.", text.In("tlh"));

		Text inside = $"This didn't work: {text} {(Text)$"Sign in first."}";
		Assert.EndsWith("Pat {1} hat x gebannt. Melde dich zuerst an.", inside.In("de"));
		Assert.Equal("Sign in first.", Text.Raw("Sign in first.").In("de"));
	}

	[Theory]
	[InlineData("en", 1, 0)]
	[InlineData("en", 0, 1)]
	[InlineData("de", 21, 1)]
	[InlineData("fr", 0, 0)]
	[InlineData("fr", 2, 1)]
	[InlineData("ru", 1, 0)]
	[InlineData("ru", 21, 0)]
	[InlineData("ru", 11, 2)]
	[InlineData("ru", 3, 1)]
	[InlineData("ru", 13, 2)]
	[InlineData("ru", 104, 1)]
	[InlineData("ru", 0, 2)]
	public void Knows_which_form_goes_with_a_number(string language, long number, int form) => Assert.Equal(form, Texts.Form(language, number));

	[Fact]
	public void Counts()
	{
		static Text Days(long days) => Text.Count(days, "1 day", $"{days} days");
		Assert.Equal(["1 day", "2 days", "0 days"], new[] { Days(1), Days(2), Days(0) }.Select(t => t.ToString()));
		Assert.Equal(["1 Tag", "2 Tage"], new[] { Days(1), Days(2) }.Select(t => t.In("de")));
	}

	[Theory]
	[InlineData("de-AT,de;q=0.9,en;q=0.8", "Melde dich zuerst an.")]
	[InlineData("tlh, de;q=0.5", "Melde dich zuerst an.")]
	[InlineData("en-GB,de;q=0.9", "Sign in first.")]
	[InlineData("tlh", "Sign in first.")]
	[InlineData("../../x", "Sign in first.")]
	public async Task Answers_in_the_language_of_the_browser(string languages, string answer)
	{
		await _panel.SetUpAsync();
		using var request = new HttpRequestMessage(HttpMethod.Get, "/api/servers");
		request.Headers.TryAddWithoutValidation("Accept-Language", languages);
		var response = await _panel.Browser().SendAsync(request);
		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
		Assert.Equal(answer, await MessageOf(response));
	}

	[Fact]
	public async Task Keeps_one_language_in_each_log()
	{
		var browser = await _panel.SetUpAsync();
		var database = _panel.Services.GetRequiredService<Database>();
		string? Newest(string server) => database.FindActivity(new ActivityFilter(server)).FirstOrDefault()?.Message;

		Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsJsonAsync("/api/panel/language", new { language = "tlh" })).StatusCode);
		Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsJsonAsync("/api/panel/language", new { language = "de" })).StatusCode);
		Assert.EndsWith(" hat die Sprache dieses Protokolls geändert.", Newest(Database.PanelItself));

		// The server's own log follows the server, whoever does something there.
		browser.DefaultRequestHeaders.AcceptLanguage.ParseAdd("fr");
		_panel.Addon.Settings["language"] = "de";
		_panel.Addon.Rev++;
		await Eventually(() => _panel.Game.Language == "de");
		_panel.Game.Log("test", null, $"Sign in first.");
		Assert.Equal("Melde dich zuerst an.", Newest("s001"));

		// The server learns which language the answer should have.
		await CommandAsync(browser, "note", new { steamId = Player, text = "Hello" });
		Assert.Equal("fr", _panel.Addon.Received.Single(c => c.Type == "note").Language);
	}

	[GeneratedRegex(@"\{\d\}")]
	private static partial Regex Place { get; }

	[Fact]
	public void Translations_have_the_same_parts_as_the_English()
	{
		foreach (var language in Texts.All.Where(l => l != Texts.English))
		{
			var forms = Texts.Find(language, "{0} days")!;
			Assert.Equal(language == "ru" ? 3 : 2, forms.Length);
			Assert.Contains(forms, form => Place.IsMatch(form));
		}
	}
}
