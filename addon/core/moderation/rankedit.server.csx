/// <summary>
/// Creating, changing and deleting ranks. Nobody can use this to give themselves or others more than they have: people can
/// only touch ranks below their own, and only hand out permissions they hold.
/// </summary>
public sealed class BoxkeeperRankEditor
{
	const int MostRanks = 20;
	const string SharedRank = "Several servers share this rank. Change it in the panel, under Sharing.";

	readonly BoxkeeperServer _server;

	public BoxkeeperRankEditor( BoxkeeperServer server ) { _server = server; }

	public void Register()
	{
		Add( "rank.save", "Create or change ranks.", Save );
		Add( "rank.delete", "Delete ranks.", Delete );
	}

	void Add( string type, string help, Func<BoxkeeperActor, BoxkeeperArgs, BoxkeeperResult> run ) =>
		_server.Commands.Add( new BoxkeeperCommandInfo { Type = type, Permission = "boxkeeper.ranks.edit", Help = help, Run = run } );

	/// <summary>The highest immunity this person may give a rank.</summary>
	int Below( BoxkeeperActor actor ) => actor.Kind == "console" ? 100 : _server.Ranks.Of( actor.SteamId ).Immunity;

	BoxkeeperResult Save( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var wanted = Clean( args.NewRank );
		var problem = Problem( by, wanted );
		if ( problem != null ) return BoxkeeperResult.No( problem );

		var isNew = _server.Ranks.Find( wanted.Id ) == null;
		_server.Ranks.Save( wanted );
		var sentence = isNew ? BoxkeeperSay.It( "{0} created the rank {1}.", by.Name, wanted.Name ) : BoxkeeperSay.It( "{0} changed the rank {1}.", by.Name, wanted.Name );
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "rank.save", Actor = by, Rank = wanted.Id, Message = sentence } );
		return BoxkeeperResult.Done( isNew ? "Created {0}." : "Changed {0}.", wanted.Name );
	}

	static BoxkeeperRank Clean( BoxkeeperRank rank )
	{
		if ( rank == null ) return new BoxkeeperRank { Id = "", Name = "" };
		var permissions = rank.Permissions ?? new List<string>();
		return new BoxkeeperRank
		{
			Id = BoxkeeperText.Clean( rank.Id, 20 ).ToLower(),
			Name = BoxkeeperText.Clean( rank.Name, 30 ),
			Immunity = rank.Immunity,
			Inherits = string.IsNullOrEmpty( rank.Inherits ) ? null : rank.Inherits,
			Permissions = permissions.Select( p => BoxkeeperText.Clean( p, 60 ) ).Where( p => p != "" ).Distinct().Take( 100 ).ToList()
		};
	}

	/// <summary>Why this change isn't allowed, or null if it is.</summary>
	string Problem( BoxkeeperActor by, BoxkeeperRank wanted )
	{
		if ( wanted.Id == "" || !wanted.Id.All( c => (c >= 'a' && c <= 'z') || char.IsDigit( c ) || c == '_' ) )
			return "A rank's ID can only use the letters a to z, numbers and _.";
		if ( wanted.Name == "" ) return "The rank needs a name.";
		if ( wanted.Id == "owner" ) return "The Owner rank can't be changed.";
		if ( _server.Ranks.IsShared( wanted.Id ) ) return SharedRank;

		var ranks = _server.Ranks;
		var before = ranks.Find( wanted.Id );
		if ( before == null && ranks.OwnCount() >= MostRanks ) return BoxkeeperSay.It( "There can be at most {0} ranks.", MostRanks );

		if ( wanted.Id == "player" )
		{
			if ( wanted.Immunity != 0 || wanted.Inherits != null ) return "The Player rank is for everyone, so it stays the lowest.";
		}
		else if ( wanted.Immunity < 1 || wanted.Immunity > 99 ) return "Strength has to be from 1 to 99.";

		var below = Below( by );
		if ( wanted.Immunity >= below || (before != null && before.Immunity >= below) ) return "You can only change ranks below your own.";

		// A rank is always stronger than the one it builds on, which also means they can't go round in a circle.
		var parent = wanted.Inherits == null ? null : ranks.Find( wanted.Inherits );
		if ( wanted.Inherits != null && parent == null ) return "The rank it builds on doesn't exist.";
		if ( parent != null && parent.Immunity >= wanted.Immunity ) return BoxkeeperSay.It( "It has to be stronger than {0}, which it builds on.", parent.Name );
		var child = ranks.All().FirstOrDefault( r => r.Inherits == wanted.Id && r.Immunity <= wanted.Immunity );
		if ( child != null ) return BoxkeeperSay.It( "It has to be weaker than {0}, which builds on it.", child.Name );

		if ( by.Kind == "console" ) return null;
		var had = before == null ? new List<string>() : ranks.Everything( before );
		var gets = wanted.Permissions.Concat( parent == null ? new List<string>() : ranks.Everything( parent ) );
		var extra = gets.FirstOrDefault( p => !had.Contains( p ) && !ranks.Has( by.SteamId, p ) );
		return extra == null ? null : BoxkeeperSay.It( "You can't give out {0}, because you don't have it yourself.", extra );
	}

	BoxkeeperResult Delete( BoxkeeperActor by, BoxkeeperArgs args )
	{
		var rank = _server.Ranks.Find( args.Rank );
		if ( rank == null ) return BoxkeeperResult.No( "There is no such rank." );
		if ( _server.Ranks.IsShared( rank.Id ) ) return BoxkeeperResult.No( SharedRank );
		if ( rank.Id == "owner" || rank.Id == "player" ) return BoxkeeperResult.No( "Every server needs the {0} rank.", rank.Name );
		if ( rank.Immunity >= Below( by ) ) return BoxkeeperResult.No( "You can only change ranks below your own." );

		var child = _server.Ranks.All().FirstOrDefault( r => r.Inherits == rank.Id );
		if ( child != null ) return BoxkeeperResult.No( "{0} builds on this rank. Change that first.", child.Name );
		var holder = _server.Ranks.Users().FirstOrDefault( u => u.Rank == rank.Id || u.After == rank.Id );
		if ( holder != null ) return BoxkeeperResult.No( "{0} still has this rank. Give them another one first.", holder.Name );

		_server.Ranks.Delete( rank.Id );
		_server.Bridge.Emit( new BoxkeeperEvent { Type = "rank.delete", Actor = by, Rank = rank.Id, Message = BoxkeeperSay.It( "{0} deleted the rank {1}.", by.Name, rank.Name ) } );
		return BoxkeeperResult.Done( "Deleted {0}.", rank.Name );
	}
}
