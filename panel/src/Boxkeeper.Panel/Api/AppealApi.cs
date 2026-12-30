using Boxkeeper.Panel.Auth;
using Boxkeeper.Panel.Protocol;
using Boxkeeper.Panel.Servers;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel.Api;

/// <summary>Where players find the page for appeals.</summary>
/// <param name="publicUrl">The address people use, if the owner has set one.</param>
public sealed class AppealAddress(Uri? publicUrl)
{
	/// <summary>Such as "panel.example.com/appeal", which is short enough for the message to a banned player. Null when only the browser knows the address.</summary>
	public string? Text => publicUrl is null ? null : publicUrl.Authority + AppealApi.Page;
}

/// <summary>
/// Banned players write here, and staff answer. Anyone with a Steam account can use the players' part, so it only ever says something about the
/// person who is signed in: never who banned them, nor what staff think of them.
/// </summary>
public static class AppealApi
{
	/// <summary>The page for players.</summary>
	public const string Page = "/appeal";

	private const string Lift = "boxkeeper.unban", Shorten = "boxkeeper.ban";
	private const int AtOnce = 50, TextInLog = 300;

	/// <summary>As long as the addon allows.</summary>
	private const long MostMinutes = 10 * 365 * 1440;

	/// <param name="Place">Which of their bans, by where it counts, and <paramref name="At"/> when it was given.</param>
	public sealed record WriteRequest(string? Place, long? At, string? Text);

	/// <param name="Action">"lift", "shorten" or "refuse".</param>
	/// <param name="Minutes">For "shorten": how long the ban goes on from now.</param>
	public sealed record AnswerRequest(string? Action, long? Minutes, string? Text);

	public sealed record RulesRequest(bool? IsOn, int? RetryDays);

	public static void Map(IEndpointRouteBuilder app)
	{
		app.MapGet("/api/appeal", Own).RequireRateLimiting(Security.AppealLimit);
		app.MapPost("/api/appeal", Write).RequireRateLimiting(Security.AppealLimit);
		app.MapGet("/api/appeals", All).NeedsAccess();
		app.MapGet("/api/appeals/waiting", (Rights rights, Appeals appeals) =>
		{
			var waiting = appeals.Waiting().Count(rights.MaySee);
			return new { isShown = waiting > 0 || (appeals.Rules.IsOn && rights.MayAnswerSomewhere), waiting };
		}).NeedsAccess();
		app.MapPost("/api/appeals/{id:long}", Answer).NeedsAccess();
		app.MapPost("/api/panel/appeals", ChangeRules).NeedsPanelOwner();
	}

	private static IResult Bad(Text problem) => Results.BadRequest(new Problem(problem));
	private static IResult Gone(Text problem) => Results.Conflict(new Problem(problem));
	private static IResult Forbidden(Text problem) => Results.Json(new Problem(problem), statusCode: StatusCodes.Status403Forbidden);
	private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	// For players

	private static IResult Own(CurrentUser user, Appeals appeals, ServerList servers)
	{
		if (!appeals.Rules.IsOn) return Results.Ok(new { isOn = false });
		if (user.SteamId is not { } id) return Results.Ok(new { isOn = true, steamId = (string?)null });

		var theirs = appeals.Of(id);
		var bans = appeals.BansOf(id);
		object? Shown(Appeal? a) => a is null ? null : new { a.Text, a.At, a.State, a.Answer, a.AnsweredAt, a.Until };
		IEnumerable<string> Names(List<string> ids) => ids.Select(servers.Find).OfType<RunningServer>().Select(s => s.Game.DisplayName);
		return Results.Ok(new
		{
			isOn = true, steamId = id, most = Appeals.LongestText,
			bans = bans.Select(b =>
			{
				var last = Appeals.LatestFor(b, theirs);
				var next = last is null ? 0 : appeals.NextAfter(last);
				return new { b.Place, b.Ban.At, servers = Names(b.Servers), b.Ban.Reason, b.Ban.Until, b.Ban.Number, appeal = Shown(last), nextAt = next, canWrite = next <= Now() };
			}),
			past = theirs.Where(a => a.State != Appeal.Over && bans.All(b => Appeals.LatestFor(b, [a]) is null)).Take(5).Select(a => new { servers = Names(a.Servers), a.Ban.Reason, a.Ban.Number, appeal = Shown(a) }),
		});
	}

	private static IResult Write(WriteRequest request, CurrentUser user, Appeals appeals, Log log)
	{
		if (!appeals.Rules.IsOn) return Results.NotFound(new Problem($"Bans can't be appealed here."));
		if (user.SteamId is not { } id) return Results.Json(new Problem($"Sign in with Steam first."), statusCode: StatusCodes.Status401Unauthorized);
		if (appeals.Write(id, request.Place, request.At, request.Text, out var written) is { } problem) return Bad(problem);

		var text = written!.Text.Replace('\n', ' ');
		log.Add(written, "appeal.new", null, $"{written.Name} appeals their ban: {(text.Length > TextInLog ? text[..TextInLog] + "…" : text)}");
		return Results.NoContent();
	}

	// For staff

	/// <summary>What someone may do about appeals.</summary>
	public sealed class Rights(CurrentUser user, ServerList servers, SharingStore sharing, Appeals appeals)
	{
		private readonly SharingConfig _config = sharing.Config;

		public CurrentUser User => user;

		private bool Can(string server, string permission) => servers.Find(server) is { } there && user.Can(there.Game, "panel.access") && user.Can(there.Game, permission);

		/// <summary>A server where someone may change a ban that counts there. One that only receives can't change shared ones.</summary>
		public GameServer? Through(ActiveBan ban, bool isShortening) =>
			ban.Servers.Where(s => (!ban.IsShared || !_config.OnlyReceive.Contains(s)) && Can(s, Lift) && (!isShortening || Can(s, Shorten)))
				.Select(s => servers.Find(s)!.Game).OrderBy(s => s.Status != ServerStatus.Online).FirstOrDefault();

		/// <summary>Whether someone may change it for all servers at once, because of a shared rank.</summary>
		public bool IsForAll(ActiveBan ban, bool isShortening) =>
			ban.IsShared && SharingApi.In(ban.Place, user, _config) is var rights && rights.Can(Lift) && (!isShortening || rights.Can(Shorten));

		public bool May(ActiveBan ban, bool isShortening = false) => IsForAll(ban, isShortening) || Through(ban, isShortening) is not null;

		/// <summary>Nobody reads the appeal against their own ban here, because this says who gave it. An owner of the panel knows that anyway.</summary>
		public bool MaySee(Appeal appeal)
		{
			if (user.IsPanelOwner) return true;
			if (appeal.SteamId == user.SteamId) return false;
			var bans = appeals.BansFor(appeal);
			return bans.Count > 0 ? bans.All(b => May(b)) : appeal.Servers.Any(s => !(appeal.Servers.Count > 1 && _config.OnlyReceive.Contains(s)) && Can(s, Lift));
		}

		public bool MayAnswerSomewhere => user.IsPanelOwner || servers.All.Any(s => Can(s.Game.Id, Lift));
	}

	private static IResult All(Rights rights, Appeals appeals, ServerList servers, SharingStore sharing, Database database, bool answered = false, long? before = null)
	{
		// People may not see all of them, so go on until the page is full.
		var shown = new List<Appeal>();
		if (!answered) shown = [.. appeals.Waiting().Where(rights.MaySee)];
		else
		{
			for (var last = before ?? long.MaxValue; shown.Count < AtOnce;)
			{
				var next = appeals.Answered(last, AtOnce);
				shown.AddRange(next.Where(rights.MaySee).Take(AtOnce - shown.Count));
				if (next.Count < AtOnce) break;
				last = next[^1].Id;
			}
		}
		return Results.Ok(shown.Select(a => Describe(a, rights, appeals, servers, sharing.Config, database)));
	}

	private static object Describe(Appeal appeal, Rights rights, Appeals appeals, ServerList servers, SharingConfig config, Database database)
	{
		var user = rights.User;
		var bans = appeals.BansFor(appeal);
		var ban = bans.FirstOrDefault()?.Ban ?? appeal.Ban;
		var open = appeal.Servers.Select(servers.Find).OfType<RunningServer>().Select(s => s.Game).Where(s => user.Can(s, "panel.access")).ToList();
		var records = open.SelectMany(s => s.History?.Entries ?? []).Where(r => r.SteamId == appeal.SteamId).CountBy(r => r.Type).ToDictionary();
		return new
		{
			appeal.Id, appeal.SteamId, appeal.Name, appeal.Text, appeal.At, appeal.State, appeal.By, appeal.Answer, appeal.AnsweredAt, appeal.Until,
			where = servers.Find(appeal.Place) is { } server ? Text.Raw(server.Game.DisplayName) : config.NameOf(appeal.Place),

			// Where to read more about them.
			home = open.FirstOrDefault()?.Id,
			ban = new { ban.Reason, ban.By, ban.At, ban.Until, ban.Number, ban.From }, isBanned = bans.Count > 0,
			isOwnBan = ban.By?.SteamId is { } giver && giver == user.SteamId, wasOwnBan = appeal.By?.SteamId is { } answerer && answerer == ban.By?.SteamId,
			canShorten = bans.Count > 0 && bans.All(b => rights.May(b, isShortening: true)),
			warnings = records.GetValueOrDefault("warn"), kicks = records.GetValueOrDefault("kick"), bans = records.GetValueOrDefault("ban"),
			seconds = open.Sum(s => database.FindPlayers(s.Id, appeal.SteamId, 1).FirstOrDefault()?.Seconds ?? 0),
			earlier = database.Appeals(steamId: appeal.SteamId).Count(a => a.Id < appeal.Id),
		};
	}

	private static async Task<IResult> Answer(long id, AnswerRequest request, Rights rights, Appeals appeals, Log log, SharingStore store, SharedLists lists, ServerList servers, Discord discord, Database database, CancellationToken cancel)
	{
		if (request.Action is not ("lift" or "shorten" or "refuse")) return Bad($"Choose what should happen to the ban.");
		var isShortening = request.Action == "shorten";
		if (isShortening && request.Minutes is null or < 1 or > MostMinutes) return Bad($"That isn't a valid length.");
		var answer = Appeals.Clean(request.Text);
		if (answer.Length > Appeals.LongestAnswer) return Bad($"That is too long. Use up to {Appeals.LongestAnswer} characters.");
		if (appeals.Find(id) is not { } appeal || !rights.MaySee(appeal)) return Results.NotFound(new Problem($"You can't open this appeal."));
		if (appeal.SteamId == rights.User.SteamId) return Forbidden($"This is about your own ban.");
		if (!appeals.Begin(id)) return Gone($"Someone else is answering this right now.");
		try
		{
			// Again, now that nobody else can change it.
			if (appeals.Find(id) is not { State: Appeal.Open }) return Gone($"This has an answer already, or the ban is over.");
			var bans = appeals.BansFor(appeal);
			if (bans.Count == 0) return Gone($"This has an answer already, or the ban is over.");
			if (!bans.All(b => rights.May(b, isShortening))) return Forbidden($"Your rank doesn't allow that.");

			var until = isShortening ? Now() + (request.Minutes!.Value * 60) : (long?)null;
			if (isShortening && !bans.Exists(b => IsShorter(until!.Value, b.Ban))) return Bad($"That isn't shorter than the ban is now.");
			var message = (Text)$"Answered.";
			if (request.Action != "refuse")
			{
				foreach (var ban in bans.Where(b => !isShortening || IsShorter(until!.Value, b.Ban)))
				{
					// A length counts from when the ban was given.
					var minutes = isShortening ? (until!.Value - ban.Ban.At + 59) / 60 : (long?)null;
					if (rights.IsForAll(ban, isShortening))
					{
						var result = SharingApi.Act(ban.Place, "bans", appeal.SteamId, new SharingApi.PunishRequest(null, null, null, minutes), isShortening ? SharingApi.Deed.Edit : SharingApi.Deed.Lift,
							rights.User, store, lists, servers, discord, database);
						if (result is not IStatusCodeHttpResult { StatusCode: StatusCodes.Status200OK }) return result;
						message = $"Done. Servers that are off get it when they are back.";
						continue;
					}
					var outcome = await rights.Through(ban, isShortening)!.SendAsync(rights.User.Actor, isShortening ? "ban.edit" : "unban", new CommandArgs(appeal.SteamId, appeal.Name, Minutes: minutes), cancel);
					if (outcome.Status == "refused") return Gone(outcome.Message);
					message = outcome.Message;
				}
			}

			appeal = appeal with
			{
				State = request.Action switch { "lift" => Appeal.Lifted, "shorten" => Appeal.Shortened, _ => Appeal.Refused },
				By = rights.User.Actor, Answer = answer.Length == 0 ? null : answer, AnsweredAt = Now(), Until = until,
			};
			appeals.Save(appeal);
			log.Add(appeal, "appeal.answer", rights.User.Actor, Sentence(appeal, rights.User.Name, bans[0].Ban));
			return Results.Ok(new Problem(message));
		}
		finally { appeals.End(id); }
	}

	private static bool IsShorter(long until, Punishment ban) => ban.Until == 0 || until < ban.Until;

	private static Text Sentence(Appeal appeal, string who, Punishment ban)
	{
		Text sentence = appeal.State switch
		{
			Appeal.Lifted => $"{who} lifted {appeal.Name}'s ban after an appeal.",
			Appeal.Shortened => $"{who} shortened {appeal.Name}'s ban after an appeal.",
			_ => $"{who} said no to {appeal.Name}'s appeal.",
		};
		if (appeal.By?.SteamId is { } id && id == ban.By?.SteamId) sentence += $"{who} had given this ban.";
		return appeal.Answer is { } answer ? sentence + $"Answer: {answer.Replace('\n', ' ')}" : sentence;
	}

	private static IResult ChangeRules(RulesRequest request, CurrentUser user, Appeals appeals, Database database)
	{
		if (request.RetryDays is < 1 or > Appeals.MostDays) return Bad($"Use a number of days from 1 to {Appeals.MostDays}.");
		var before = appeals.Rules;
		appeals.Use(new AppealRules(request.IsOn ?? before.IsOn, request.RetryDays ?? before.RetryDays));
		database.AddPanelActivity(Database.PanelItself, "panel.appeals", user.Actor,
			appeals.Rules.IsOn ? (Text)$"{user.Name} lets banned players appeal. Days until they can ask again: {appeals.Rules.RetryDays}." : $"{user.Name} turned off appeals.");
		return Results.NoContent();
	}

	/// <summary>Writes down what happened with appeals: in the server's log, or in the panel's when several servers share the ban.</summary>
	public sealed class Log(ServerList servers, SharingStore sharing, Discord discord, Database database)
	{
		public void Add(Appeal appeal, string type, Actor? actor, Text message)
		{
			if (servers.Find(appeal.Place) is { } server)
			{
				server.Game.Log(type, actor, message, appeal.SteamId, appeal.Name);
				return;
			}
			var where = sharing.Config.NameOf(appeal.Place);
			database.AddPanelActivity(Database.PanelItself, type, actor, $"{message} ({where})", appeal.SteamId, appeal.Name);
			discord.Tell(appeal.Servers.Select(servers.Find).OfType<RunningServer>().Select(s => s.Game), where, "appeals", message);
		}
	}
}
