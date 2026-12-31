using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Boxkeeper.Panel.Updates;
using static Boxkeeper.Panel.Tests.PanelFixture;

namespace Boxkeeper.Panel.Tests;

/// <summary>The switch that starts the panel together with Windows. What Windows itself does with it can't be tested here.</summary>
public sealed class StartWithWindowsTests
{
	private static readonly string Home = Path.Combine(Path.GetTempPath(), "my panel"), Program = Path.Combine(Home, "Boxkeeper.exe"), Usual = Path.Combine(Home, "boxkeeper-data");

	/// <summary>The same, without the registry.</summary>
	private sealed class Pretend(string data, params string[] arguments) : StartWithWindows(arguments, Program, data)
	{
		public string? Entry { get; set; }

		public override bool IsPossible => true;

		protected override string? Read() => Entry;

		protected override void Write(string? command) => Entry = command;
	}

	[Fact]
	public void It_starts_the_installed_program_with_the_options_that_stay()
	{
		var plain = new Pretend(Usual);
		Assert.False(plain.IsOn);
		Assert.Null(plain.Use(true));
		Assert.Equal($"\"{Program}\" --Minimized true", plain.Entry);
		Assert.True(plain.IsOn);

		// The launcher adds some for the version that it starts.
		var other = Path.Combine(Path.GetTempPath(), "other");
		var more = new Pretend(other, "--Url", "http://127.0.0.1:40126", "--updates=off", "--ResetPassword", "true", "--Data", "other", "--Data", other, "--OpenBrowser", "false", "--ResetPassword", "false");
		Assert.Null(more.Use(true));
		Assert.Equal($"\"{Program}\" --Data \"{other}\" --updates \"off\" --Url \"http://127.0.0.1:40126\" --Minimized true", more.Entry);

		Assert.Null(more.Use(false));
		Assert.Null(more.Entry);
	}

	[Fact]
	public void It_leaves_another_program_alone()
	{
		var start = new Pretend(Usual) { Entry = "\"C:\\Elsewhere\\Boxkeeper.exe\" --Minimized true" };
		Assert.False(start.IsOn);
		Assert.Null(start.Use(false));
		Assert.NotNull(start.Entry);
	}

	[Theory]
	[InlineData("--Database", "postgres://boxkeeper:secret@localhost/boxkeeper", "database.txt")]
	[InlineData("--DatabasePassword", "secret", "database.txt")]
	[InlineData("--Kestrel:Certificates:Default:Password", "secret", "Kestrel:Certificates:Default:Password")]
	public void A_password_never_gets_in_there(string option, string value, string hint)
	{
		var start = new Pretend(Usual, option, value);
		var problem = start.Use(true)?.ToString();
		Assert.Contains(hint, problem);
		Assert.DoesNotContain("secret", problem);
		Assert.Null(start.Entry);
	}

	[Fact]
	public void What_was_set_for_one_window_counts_too()
	{
		Environment.SetEnvironmentVariable("BOXKEEPER_Proxy", "10.0.0.2");
		try
		{
			var start = new Pretend(Usual);
			Assert.Null(start.Use(true));
			Assert.Contains("--Proxy \"10.0.0.2\"", start.Entry);
		}
		finally { Environment.SetEnvironmentVariable("BOXKEEPER_Proxy", null); }
	}

	[Fact]
	public void Windows_ignores_a_command_that_is_too_long()
	{
		var start = new Pretend(Path.Combine(Path.GetTempPath(), new string('a', 250)));
		Assert.Contains("260", start.Use(true)?.ToString());
		Assert.Null(start.Entry);
	}

	[Fact]
	public async Task Only_an_owner_of_the_panel_can_choose_it()
	{
		var start = new Pretend(Usual);
		using var panel = new PanelFixture { Start = start };
		using var owner = await panel.SetUpAsync();
		Assert.False((await StateAsync(owner)).GetProperty("isOn").GetBoolean());
		Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync("/api/panel/start", new { isOn = true })).StatusCode);
		Assert.True((await StateAsync(owner)).GetProperty("isOn").GetBoolean());
		Assert.Contains("starts with Windows", await owner.GetStringAsync("/api/panel/activity"));

		using var admin = await panel.SteamBrowserAsync(Admin);
		Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/panel/start", new { isOn = false })).StatusCode);
		Assert.True(start.IsOn);
	}

	private static async Task<JsonElement> StateAsync(HttpClient browser) => (await browser.GetFromJsonAsync<JsonElement>("/api/panel")).GetProperty("start");
}
