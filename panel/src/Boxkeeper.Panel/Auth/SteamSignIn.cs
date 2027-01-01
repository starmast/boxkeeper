using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Boxkeeper.Panel.Servers;

namespace Boxkeeper.Panel.Auth;

public sealed class SteamOptions
{
	/// <summary>Only changed by tests.</summary>
	public string Endpoint { get; set; } = "https://steamcommunity.com/openid/login";
}

/// <summary>"Sign in through Steam". Steam tells us the player's ID; we never see their password.</summary>
public sealed partial class SteamSignIn(HttpClient http, IOptions<SteamOptions> options)
{
	private const string Namespace = "http://specs.openid.net/auth/2.0";
	private const string AnyIdentity = Namespace + "/identifier_select";

	[GeneratedRegex(@"^https://steamcommunity\.com/openid/id/([0-9]{17})\z")]
	private static partial Regex SteamIdentity { get; }

	public string RedirectUrl(string site, string returnTo) => QueryHelpers.AddQueryString(options.Value.Endpoint, new Dictionary<string, string?>
	{
		["openid.ns"] = Namespace,
		["openid.mode"] = "checkid_setup",
		["openid.return_to"] = returnTo,
		["openid.realm"] = site,
		["openid.identity"] = AnyIdentity,
		["openid.claimed_id"] = AnyIdentity,
	});

	/// <summary>The Steam ID that Steam confirms, or null. Anyone can type a reply into the address bar, so Steam is asked directly.</summary>
	public async Task<string?> ConfirmAsync(IQueryCollection reply, string returnTo, CancellationToken cancel)
	{
		// Only fields with exactly these names, once each, count. The same ones go to Steam, so it checks what is used here.
		var question = reply.Where(p => p.Key.StartsWith("openid.", StringComparison.Ordinal) && p.Value.Count == 1).ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal);
		string Field(string name) => question.GetValueOrDefault("openid." + name, "");
		if (Field("mode") != "id_res" || Field("ns") != Namespace) return null;
		if (Field("op_endpoint") != options.Value.Endpoint || Field("return_to") != returnTo) return null;

		// Steam only vouches for the fields it lists as signed.
		var signed = Field("signed").Split(',');
		if (new[] { "claimed_id", "identity", "op_endpoint", "return_to", "response_nonce" }.Except(signed).Any()) return null;

		var claimed = Field("claimed_id");
		var match = SteamIdentity.Match(claimed);
		if (!match.Success || !SharingRules.IsSteamId(match.Groups[1].Value) || Field("identity") != claimed) return null;

		question["openid.mode"] = "check_authentication";
		using var response = await http.PostAsync(options.Value.Endpoint, new FormUrlEncodedContent(question), cancel);
		if (!response.IsSuccessStatusCode) return null;

		var answer = await response.Content.ReadAsStringAsync(cancel);
		return answer.Split('\n').Contains("is_valid:true") ? match.Groups[1].Value : null;
	}
}
