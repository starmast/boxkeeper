using Sandbox.UI;

/// <summary>Boxkeeper's own window, for every gamemode.</summary>
public sealed class BoxkeeperWindow : PanelComponent
{
	protected override void OnTreeFirstBuilt()
	{
		base.OnTreeFirstBuilt();
		Panel.StyleSheet.Parse( BoxkeeperStyle.Css );
		Panel.AddClass( "boxkeeper-screen" );

		var window = Panel.AddChild<Panel>( "boxkeeper-window" );
		var top = window.AddChild<Panel>( "boxkeeper-top" );
		top.AddChild<Label>( "boxkeeper-brand" ).Text = "Boxkeeper";
		var close = new BoxkeeperMenuButton( null, "close", () => BoxkeeperClient.CloseMenu() );
		top.AddChild( close );
		window.AddChild( new BoxkeeperMenu() );
	}
}

/// <summary>A button with an icon and text.</summary>
public sealed class BoxkeeperMenuButton : Panel
{
	public BoxkeeperMenuButton( string text, string icon, Action click )
	{
		AddClass( "boxkeeper-button" );
		if ( !string.IsNullOrEmpty( icon ) ) AddChild( new IconPanel( icon ) );
		if ( !string.IsNullOrEmpty( text ) ) BoxkeeperStyle.Text( this, "boxkeeper-button-text", text );
		AddEventListener( "onclick", click );
	}
}

/// <summary>The menu itself. It draws whatever page the server sent, inside our window or a page of the gamemode's own menu.</summary>
public sealed class BoxkeeperMenu : Panel
{
	readonly Panel _tabs;
	readonly Panel _head;
	readonly Panel _form;
	readonly Panel _list;
	readonly Label _reply;
	readonly TextEntry _command;
	Dictionary<string, string> _words = new();
	int _drawn = -1;
	string _drawnPage;
	List<BoxkeeperChoice> _reasons = new();
	float _nextAsk;

	public BoxkeeperMenu()
	{
		AddClass( "boxkeeper-menu" );
		StyleSheet.Parse( BoxkeeperStyle.Css );
		_tabs = AddChild<Panel>( "boxkeeper-tabs" );
		var main = AddChild<Panel>( "boxkeeper-main" );
		_head = main.AddChild<Panel>( "boxkeeper-head" );
		_form = main.AddChild<Panel>( "boxkeeper-form" );
		_list = main.AddChild<Panel>( "boxkeeper-list" );
		_reply = BoxkeeperStyle.Text( main, "boxkeeper-reply", "" );
		_command = new TextEntry();
		_command.AddClass( "boxkeeper-entry" );
		_command.AddEventListener( "onsubmit", SendCommand );
		main.AddChild( _command );
	}

	/// <summary>A text of the menu itself, in the language of the server.</summary>
	string Word( string english ) => _words.TryGetValue( english, out var other ) ? other : english;

	void SendCommand()
	{
		if ( string.IsNullOrWhiteSpace( _command.Text ) ) return;
		BoxkeeperNet.Type( _command.Text );
		_command.Text = "";
	}

	public override void Tick()
	{
		base.Tick();
		if ( !IsVisible ) return;

		var state = BoxkeeperClient.Now();
		if ( RealTime.Now >= _nextAsk )
		{
			_nextAsk = RealTime.Now + 2;
			BoxkeeperNet.AskPage( state.Page );
		}
		if ( _drawn == state.Changes ) return;
		_drawn = state.Changes;
		Draw( state );
	}

	void Draw( BoxkeeperClientState state )
	{
		_reply.Text = state.ReplyText;
		_reply.SetClass( "boxkeeper-bad", !state.ReplyOk );
		if ( state.Data == null ) return;

		if ( _drawnPage != state.Page ) CloseForm();
		_drawnPage = state.Page;
		_reasons = state.Data.Reasons;
		_words = state.Data.Words;
		_command.Placeholder = Word( "Type a command, such as !help" );
		DrawTabs( state );
		DrawHead( state.Data.Table );
		DrawRows( state.Data.Table );
	}

	void DrawTabs( BoxkeeperClientState state )
	{
		_tabs.DeleteChildren( true );
		foreach ( var tab in state.Data.Tabs )
		{
			var button = new BoxkeeperMenuButton( tab.Title, tab.Icon, () => BoxkeeperClient.GoTo( tab.Id ) );
			button.AddClass( "boxkeeper-tab" );
			button.SetClass( "boxkeeper-on", state.Page.Split( ':' )[0] == tab.Id );
			_tabs.AddChild( button );
		}
	}

	void DrawHead( BoxkeeperTable table )
	{
		_head.DeleteChildren( true );
		if ( table.Back != null ) _head.AddChild( new BoxkeeperMenuButton( Word( "Back" ), "arrow_back", () => BoxkeeperClient.GoTo( table.Back ) ) );
		BoxkeeperStyle.Text( _head, "boxkeeper-title", table.Title );
		if ( !string.IsNullOrEmpty( table.Note ) ) BoxkeeperStyle.Text( _head, "boxkeeper-note", table.Note );
		AddButtons( _head, table.Buttons );
	}

	void DrawRows( BoxkeeperTable table )
	{
		_list.DeleteChildren( true );
		foreach ( var row in table.Rows ) DrawRow( row );
	}

	void DrawRow( BoxkeeperRow row )
	{
		var line = _list.AddChild<Panel>( "boxkeeper-row" );
		if ( row.Avatar != null )
		{
			var picture = line.AddChild<Image>( "boxkeeper-avatar" );
			picture.SetProperty( "src", "avatar:" + row.Avatar );
		}
		var words = line.AddChild<Panel>( "boxkeeper-words" );
		BoxkeeperStyle.Text( words, "boxkeeper-name", row.Title );
		if ( !string.IsNullOrEmpty( row.Detail ) ) BoxkeeperStyle.Text( words, "boxkeeper-note", row.Detail );
		if ( row.Open != null )
		{
			line.AddClass( "boxkeeper-link" );
			line.AddEventListener( "onclick", () => BoxkeeperClient.GoTo( row.Open ) );
		}
		AddButtons( line, row.Buttons );
	}

	void AddButtons( Panel parent, List<BoxkeeperButton> buttons )
	{
		if ( buttons.Count == 0 ) return;
		var group = parent.AddChild<Panel>( "boxkeeper-buttons" );
		foreach ( var button in buttons )
			group.AddChild( new BoxkeeperMenuButton( button.Text, button.Icon, () => Click( button ) ) );
	}

	void Click( BoxkeeperButton button )
	{
		if ( button.Open != null ) BoxkeeperClient.GoTo( button.Open );
		else if ( button.Asks.Count > 0 || button.Confirm ) OpenForm( button );
		else Send( button.Request );
	}

	static void Send( BoxkeeperRequest request ) => BoxkeeperNet.Request( JsonSerializer.Serialize( request, BoxkeeperNet.Options ) );

	void CloseForm()
	{
		_form.DeleteChildren( true );
		_form.SetClass( "boxkeeper-open", false );
	}

	void OpenForm( BoxkeeperButton button )
	{
		CloseForm();
		_form.SetClass( "boxkeeper-open", true );
		var name = string.IsNullOrEmpty( button.Request.Name ) ? "" : ": " + button.Request.Name;
		BoxkeeperStyle.Text( _form, "boxkeeper-name", button.Text + name );
		if ( !string.IsNullOrEmpty( button.Hint ) ) BoxkeeperStyle.Text( _form, "boxkeeper-note", button.Hint );

		var fields = new Dictionary<string, TextEntry>();
		if ( button.Asks.Contains( "reason" ) && _reasons.Count > 0 )
		{
			var group = _form.AddChild<Panel>( "boxkeeper-buttons" );
			foreach ( var reason in _reasons ) group.AddChild( new BoxkeeperMenuButton( reason.Text, null, () => Pick( reason, fields ) ) );
		}
		foreach ( var ask in button.Asks ) fields[ask] = AddField( ask, ask == "rank" || (ask == "value" && !button.Asks.Contains( "rank" )) ? button.Choices : new List<string>() );
		var end = _form.AddChild<Panel>( "boxkeeper-buttons" );
		var go = new BoxkeeperMenuButton( button.Text, button.Icon, () => Submit( button, fields ) );
		go.AddClass( "boxkeeper-on" );
		end.AddChild( go );
		end.AddChild( new BoxkeeperMenuButton( Word( "Cancel" ), null, CloseForm ) );
		if ( fields.Count > 0 ) fields.Values.First().Focus();
	}

	/// <summary>Fills in a reason and the length that goes with it. Both can still be changed.</summary>
	static void Pick( BoxkeeperChoice reason, Dictionary<string, TextEntry> fields )
	{
		fields["reason"].Text = reason.Text;
		if ( reason.Length != null && fields.TryGetValue( "length", out var length ) ) length.Text = reason.Length;
	}

	TextEntry AddField( string ask, List<string> choices )
	{
		var entry = new TextEntry();
		entry.AddClass( "boxkeeper-entry" );
		entry.Placeholder = Word( Placeholder( ask ) );
		_form.AddChild( entry );

		var quick = ask == "length" ? new List<string> { "30m", "2h", "1d", "1w", "perm" } : choices;
		if ( quick.Count == 0 ) return entry;
		var group = _form.AddChild<Panel>( "boxkeeper-buttons" );
		foreach ( var choice in quick ) group.AddChild( new BoxkeeperMenuButton( choice, null, () => entry.Text = choice ) );
		return entry;
	}

	static string Placeholder( string ask )
	{
		if ( ask == "length" ) return "How long: 30m, 2h, 1d, 2w or perm";
		if ( ask == "reason" ) return "Reason";
		if ( ask == "steamid" ) return "Steam ID (17 digits)";
		if ( ask == "rank" ) return "Rank";
		if ( ask == "value" ) return "New value";
		return "Write here";
	}

	void Submit( BoxkeeperButton button, Dictionary<string, TextEntry> fields )
	{
		var request = button.Request;
		foreach ( var field in fields )
		{
			var text = field.Value.Text;
			if ( field.Key == "length" ) request.Length = text;
			else if ( field.Key == "reason" ) request.Reason = text;
			else if ( field.Key == "steamid" ) request.SteamId = text;
			else if ( field.Key == "rank" ) request.Rank = text;
			else request.Text = text;
		}
		Send( request );
		CloseForm();
	}
}

/// <summary>Short messages at the top of the screen that go away by themselves.</summary>
public sealed class BoxkeeperToasts : PanelComponent
{
	readonly List<BoxkeeperToast> _toasts = new();
	bool _ready;

	protected override void OnTreeFirstBuilt()
	{
		base.OnTreeFirstBuilt();
		Panel.StyleSheet.Parse( BoxkeeperStyle.Css );
		Panel.AddClass( "boxkeeper-toasts" );
		_ready = true;
	}

	public void Add( string text, bool important ) =>
		_toasts.Add( new BoxkeeperToast { Text = text, Important = important, Seconds = Math.Min( 20, 5 + text.Length / 15f ) } );

	protected override void OnUpdate()
	{
		if ( !_ready ) return;
		foreach ( var toast in _toasts.ToList() )
		{
			if ( toast.Label == null )
			{
				toast.Label = BoxkeeperStyle.Text( Panel, "boxkeeper-toast", toast.Text );
				toast.Label.SetClass( "boxkeeper-important", toast.Important );
				toast.Ends = RealTime.Now + toast.Seconds;
			}
			else if ( RealTime.Now > toast.Ends )
			{
				toast.Label.Delete();
				_toasts.Remove( toast );
			}
		}
	}
}

public sealed class BoxkeeperToast
{
	public string Text;
	public bool Important;
	public float Seconds;
	public float Ends;
	public Label Label;
}

public static class BoxkeeperStyle
{
	/// <summary>Adds text exactly as written. Without this, a name starting with # would be looked up as a translation.</summary>
	public static Label Text( Panel parent, string name, string text )
	{
		var label = parent.AddChild<Label>( name );
		label.Tokenize = false;
		label.Text = text;
		return label;
	}

	public const string Css = @"
.boxkeeper-screen { position: absolute; width: 100%; height: 100%; justify-content: center; align-items: center; pointer-events: none; font-family: Poppins, Inter; }
.boxkeeper-window { width: 860px; height: 620px; background-color: #1b1f27; color: #e8ebf0; flex-direction: column; border-radius: 10px; pointer-events: all; overflow: hidden; box-shadow: 0px 8px 40px rgba( 0, 0, 0, 0.5 ); }
.boxkeeper-top { flex-direction: row; justify-content: space-between; align-items: center; padding: 10px 16px; background-color: #14171d; flex-shrink: 0; }
.boxkeeper-brand { font-size: 18px; font-weight: 600; }
.boxkeeper-menu { flex-direction: row; flex-grow: 1; flex-shrink: 1; min-height: 0; font-size: 14px; color: #e8ebf0; font-family: Poppins, Inter; }
.boxkeeper-tabs { flex-direction: column; width: 170px; padding: 10px; gap: 2px; background-color: #171a21; flex-shrink: 0; overflow-y: scroll; min-height: 0; }
.boxkeeper-main { flex-direction: column; flex-grow: 1; flex-shrink: 1; min-width: 0; padding: 14px 16px; gap: 10px; }
.boxkeeper-head { flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px; flex-shrink: 0; }
.boxkeeper-title { font-size: 18px; font-weight: 600; }
.boxkeeper-note { color: #a3abb8; font-size: 13px; white-space: normal; }
.boxkeeper-list { flex-direction: column; gap: 6px; overflow-y: scroll; flex-grow: 1; flex-shrink: 1; min-height: 0; }
.boxkeeper-row { flex-direction: row; align-items: center; gap: 10px; padding: 8px 10px; background-color: #232833; border-radius: 6px; flex-shrink: 0; }
.boxkeeper-link { cursor: pointer; }
.boxkeeper-link:hover { background-color: #2c3340; }
.boxkeeper-avatar { width: 34px; height: 34px; border-radius: 4px; flex-shrink: 0; }
.boxkeeper-words { flex-direction: column; flex-grow: 1; flex-shrink: 1; flex-basis: 0px; min-width: 180px; }
.boxkeeper-name { font-weight: 600; white-space: normal; }
.boxkeeper-buttons { flex-direction: row; flex-wrap: wrap; gap: 6px; flex-shrink: 1; }
.boxkeeper-button { flex-direction: row; align-items: center; gap: 5px; padding: 6px 10px; background-color: #353d4c; border-radius: 5px; cursor: pointer; pointer-events: all; flex-shrink: 0; }
.boxkeeper-button:hover { background-color: #455066; }
.boxkeeper-button-text { white-space: nowrap; }
.boxkeeper-button iconpanel { font-size: 16px; }
.boxkeeper-tab { background-color: rgba( 0, 0, 0, 0 ); padding: 6px 10px; }
.boxkeeper-on { background-color: #2f6fdb; color: white; }
.boxkeeper-on:hover { background-color: #4180e8; }
.boxkeeper-form { display: none; flex-direction: column; gap: 8px; padding: 12px; background-color: #2a3140; border-radius: 6px; flex-shrink: 0; }
.boxkeeper-form.boxkeeper-open { display: flex; }
.boxkeeper-entry { background-color: #11141a; color: #e8ebf0; padding: 8px 10px; border-radius: 5px; min-height: 34px; flex-shrink: 0; pointer-events: all; caret-color: #e8ebf0; }
.boxkeeper-reply { color: #8fd19e; white-space: normal; flex-shrink: 0; }
.boxkeeper-bad { color: #f0a0a0; }
.boxkeeper-toasts { position: absolute; top: 90px; width: 100%; flex-direction: column; align-items: center; gap: 8px; pointer-events: none; font-family: Poppins, Inter; }
.boxkeeper-toast { max-width: 620px; white-space: normal; padding: 12px 18px; background-color: rgba( 20, 23, 29, 0.94 ); color: #e8ebf0; border-radius: 8px; font-size: 15px; }
.boxkeeper-important { border-left: 4px solid #f0b429; }
";
}
