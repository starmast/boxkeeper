// Lets players vote to kick someone, and staff ask everyone a question.
var module = BoxkeeperModule.This();
module.NumberSetting( "players", 4, 2, 64, "How many people have to be here for a vote to kick someone." );
module.NumberSetting( "share", 60, 51, 100, "How many percent of the others have to agree to a kick. Not voting counts as no." );
module.NumberSetting( "seconds", 30, 10, 300, "How long a vote takes." );
module.NumberSetting( "pause", 5, 0, 1440, "How many minutes have to pass between two votes to kick." );

Vote now = null;
var pauseUntil = 0.0;

string Id( Connection player ) => player.SteamId.ToString();
int Others() => Connection.All.Count( c => Id( c ) != now.SteamId );

void Begin( BoxkeeperActor by, string question, string steamId, string name )
{
	now = new Vote { Question = question, SteamId = steamId, Name = name, By = by, Ends = RealTime.NowDouble + module.GetNumber( "seconds" ) };
	if ( by.SteamId != null && steamId != null ) now.Votes[by.SteamId] = true;
	BoxkeeperNotice.Everyone( BoxkeeperSay.It( "Vote: {0} Type !yes or !no. It takes {1} seconds.", question, module.GetNumber( "seconds" ) ) );
	module.Log( "start", by, steamId, BoxkeeperSay.It( "{0} started a vote: {1}", by.Name, question ) );
}

void End()
{
	var vote = now;
	var here = Connection.All.Select( c => Id( c ) ).ToList();
	var yes = vote.Votes.Count( v => v.Value && here.Contains( v.Key ) );
	var no = vote.Votes.Count( v => !v.Value && here.Contains( v.Key ) );
	var isKick = vote.SteamId != null;
	var passed = isKick && here.Count >= module.GetNumber( "players" ) && yes * 100 >= module.GetNumber( "share" ) * Others();
	now = null;
	if ( isKick ) pauseUntil = RealTime.NowDouble + module.GetNumber( "pause" ) * 60;

	var result = BoxkeeperSay.It( "The vote is over. {0} {1} yes, {2} no.", vote.Question, yes, no );
	if ( isKick ) result = BoxkeeperSay.Both( result, BoxkeeperSay.It( passed ? "They are kicked." : "They stay." ) );
	BoxkeeperNotice.Everyone( result );
	module.Log( "end", null, vote.SteamId, result );
	if ( passed && here.Contains( vote.SteamId ) ) module.Do( "kick", new BoxkeeperArgs { SteamId = vote.SteamId, Reason = BoxkeeperSay.It( "Voted out: {0}", vote.Reason ) } );
}

BoxkeeperResult Answer( BoxkeeperActor by, bool yes )
{
	if ( now == null ) return BoxkeeperResult.No( "There is no vote right now." );
	if ( by.SteamId == null || BoxkeeperPlayers.Online( by.SteamId ) == null ) return BoxkeeperResult.No( "Only players can vote." );
	if ( by.SteamId == now.SteamId ) return BoxkeeperResult.No( "You can't vote about yourself." );
	now.Votes[by.SteamId] = yes;
	return BoxkeeperResult.Done( yes ? "You voted yes." : "You voted no." );
}

var kick = module.Command( "votekick", "player reason", null, "Start a vote to kick a player.", ( by, args ) =>
{
	var reason = BoxkeeperText.Clean( args.Reason, 100 );
	if ( now != null ) return BoxkeeperResult.No( "There already is a vote." );
	if ( reason == "" ) return BoxkeeperResult.No( "Say why they should go." );
	var why = module.WhyNotWrite( by.SteamId, reason );
	if ( why != null ) return BoxkeeperResult.No( why );
	if ( module.Server.Ranks.Has( args.SteamId, "boxkeeper.staff" ) ) return BoxkeeperResult.No( "You can't vote about staff." );
	if ( Connection.All.Count < module.GetNumber( "players" ) ) return BoxkeeperResult.No( "Not enough people are on the server for that. It needs at least {0}.", module.GetNumber( "players" ) );
	if ( RealTime.NowDouble < pauseUntil ) return BoxkeeperResult.No( "The last vote was only just now. Wait {0}.", BoxkeeperText.Length( (long)(pauseUntil - RealTime.NowDouble) ) );
	Begin( by, BoxkeeperSay.It( "Kick {0}? Reason: {1}.", args.Name, reason ), args.SteamId, args.Name );
	now.Reason = reason;
	return BoxkeeperResult.Done( "The vote has started." );
} );
kick.Online = true;
kick.AnyRank = true;

module.Command( "vote", "text", "boxkeeper.staff", "Ask everyone a question that they answer with yes or no.", ( by, args ) =>
{
	if ( now != null ) return BoxkeeperResult.No( "There already is a vote." );
	Begin( by, BoxkeeperText.Clean( args.Text, 150 ), null, null );
	return BoxkeeperResult.Done( "The vote has started." );
} );
module.Command( "yes", "", null, "Vote yes.", ( by, args ) => Answer( by, true ) );
module.Command( "no", "", null, "Vote no.", ( by, args ) => Answer( by, false ) );

module.EverySecond( () =>
{
	if ( now != null && RealTime.NowDouble >= now.Ends ) End();
} );

public sealed class Vote
{
	public string Question { get; set; }
	public string SteamId { get; set; }
	public string Name { get; set; }
	public string Reason { get; set; }
	public BoxkeeperActor By { get; set; }
	public double Ends { get; set; }
	public Dictionary<string, bool> Votes { get; set; } = new();
}
