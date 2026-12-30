/// <summary>Written by tools/languages.mjs. The languages that the game's texts come in.</summary>
public static class BoxkeeperLanguages
{
	public static readonly string[] All = { "en", "de", "es", "fr", "ru" };

	/// <summary>The translations of a language, or null.</summary>
	public static string Of( string language ) => language switch
	{
		"de" => BoxkeeperTextsDe.Json,
		"es" => BoxkeeperTextsEs.Json,
		"fr" => BoxkeeperTextsFr.Json,
		"ru" => BoxkeeperTextsRu.Json,
		_ => null,
	};
}
