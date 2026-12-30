/// <summary>
/// Texts for people, in the language of this server. Write whole sentences in English with {0} for whatever changes, and never glue parts together:
/// other languages put them in another order. tools/languages.mjs collects the texts and tells which translations are missing.
/// </summary>
public static class BoxkeeperSay
{
	static readonly Dictionary<string, Dictionary<string, List<string>>> Known = new();
	static readonly BoxkeeperSaying Now = new();

	/// <summary>The language of this server, such as "de".</summary>
	public static string Language() => Now.Language;

	public static void Use( string language ) => Now.Language = language;

	/// <summary>A text on its own. One that is no key, such as a sentence that is already translated, stays as it is.</summary>
	public static string It( string text ) => text == null ? null : Keep( new BoxkeeperLine { Text = text } );

	// Separate methods, because the game can't call a script's method with more than a few arguments once it has been called often.

	public static string It( string text, object a ) => Keep( new BoxkeeperLine { Text = text, Parts = new[] { a } } );
	public static string It( string text, object a, object b ) => Keep( new BoxkeeperLine { Text = text, Parts = new[] { a, b } } );
	public static string It( string text, object a, object b, object c ) => Keep( new BoxkeeperLine { Text = text, Parts = new[] { a, b, c } } );
	public static string It( string text, object a, object b, object c, object d ) => Keep( new BoxkeeperLine { Text = text, Parts = new[] { a, b, c, d } } );

	/// <summary>For more parts than that.</summary>
	public static string With( string text, object[] parts ) => Keep( new BoxkeeperLine { Text = text, Parts = parts } );

	/// <summary>For a text that depends on a number, which is {0}.</summary>
	/// <param name="one">The English text for 1.</param>
	/// <param name="many">The English text for all other numbers.</param>
	public static string Count( long count, string one, string many ) => Keep( new BoxkeeperLine { Text = many, One = one, Parts = new object[] { count } } );
	public static string Count( long count, string one, string many, object b ) => Keep( new BoxkeeperLine { Text = many, One = one, Parts = new object[] { count, b } } );
	public static string Count( long count, string one, string many, object b, object c ) => Keep( new BoxkeeperLine { Text = many, One = one, Parts = new object[] { count, b, c } } );

	/// <summary>For a description that has one sentence on each line.</summary>
	public static string Lines( string text ) => text == null ? null : string.Join( " ", text.Split( '\n' ).Select( line => It( line ) ) );

	/// <summary>One after the other.</summary>
	public static string Both( string first, string second ) => It( "{0} {1}", first, second );

	// Answers to the panel. Whoever asked may read another language than the server, so while a command from there runs, this remembers how each
	// sentence was made. Then the answer can be put together again.

	public static void Remember() => Now.Made = new Dictionary<string, BoxkeeperLine>();

	/// <summary>Something that was said since <see cref="Remember"/>, in another language. This also ends the remembering.</summary>
	public static string Again( string said, string language )
	{
		var made = Now.Made;
		Now.Made = null;
		return made == null || language == null || language == Now.Language || said == null ? said : Again( said, language, made, 0 );
	}

	static string Again( string said, string language, Dictionary<string, BoxkeeperLine> made, int depth )
	{
		if ( depth > 5 || !made.TryGetValue( said, out var line ) ) return said;
		var parts = line.Parts?.Select( p => p is string text ? Again( text, language, made, depth + 1 ) : p ).ToArray();
		return Make( new BoxkeeperLine { Text = line.Text, One = line.One, Parts = parts }, language );
	}

	static string Keep( BoxkeeperLine line )
	{
		var said = Make( line, Now.Language );
		if ( Now.Made != null && !Now.Made.ContainsKey( said ) ) Now.Made[said] = line;
		return said;
	}

	static string Make( BoxkeeperLine line, string language )
	{
		var count = line.Parts != null && line.Parts[0] is long number ? number : 0;
		var forms = Find( language, line.Text );
		var text = forms != null ? forms[Math.Min( Form( language, count ), forms.Count - 1 )] : line.One != null && count == 1 ? line.One : line.Text;
		return line.Parts == null ? text : Fill( text, line.Parts );
	}

	/// <summary>Puts the parts in their places. In one go, so that a name with {1} in it stays as it is.</summary>
	static string Fill( string text, object[] parts )
	{
		var pieces = text.Split( '{' );
		var all = pieces[0];
		foreach ( var piece in pieces.Skip( 1 ) )
		{
			var isPlace = piece.Length > 1 && piece[1] == '}' && piece[0] >= '0' && piece[0] - '0' < parts.Length;
			all += isPlace ? parts[piece[0] - '0'] + piece.Substring( 2 ) : "{" + piece;
		}
		return all;
	}

	/// <summary>The translation of a text, with one form for each kind of number, or null.</summary>
	static List<string> Find( string language, string text )
	{
		if ( language == "en" ) return null;
		if ( !Known.TryGetValue( language, out var texts ) )
		{
			var json = BoxkeeperLanguages.Of( language );
			Known[language] = texts = json == null ? new Dictionary<string, List<string>>() : JsonSerializer.Deserialize<Dictionary<string, List<string>>>( json );
		}
		return texts.TryGetValue( text, out var forms ) ? forms : null;
	}

	/// <summary>Which form goes with a number. panel/web/src/texts.ts and Texts.cs have the same rules.</summary>
	public static int Form( string language, long count )
	{
		if ( language == "fr" ) return count < 2 ? 0 : 1;
		if ( language != "ru" ) return count == 1 ? 0 : 1;
		var last = count % 10;
		var isTeen = count % 100 >= 11 && count % 100 <= 14;
		return last == 1 && !isTeen ? 0 : last >= 2 && last <= 4 && !isTeen ? 1 : 2;
	}
}

public sealed class BoxkeeperSaying
{
	public string Language { get; set; } = "en";

	/// <summary>How each sentence was made, or null when nobody will ask.</summary>
	public Dictionary<string, BoxkeeperLine> Made { get; set; }
}

public sealed class BoxkeeperLine
{
	/// <summary>In English, with {0}, {1} and so on for what goes in. Translations are found by it.</summary>
	public string Text { get; set; }

	/// <summary>The English text for when {0} is 1, or null if that makes no difference.</summary>
	public string One { get; set; }

	public object[] Parts { get; set; }
}
