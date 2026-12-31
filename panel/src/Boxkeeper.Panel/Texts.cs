using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Boxkeeper.Panel.Connections;
using Boxkeeper.Panel.Storage;

namespace Boxkeeper.Panel;

/// <summary>
/// A sentence for people. It is written in English and can still be said in another language, because it keeps its parts:
/// Text problem = $"There can be {most} groups.". It always takes the $, also without any parts. An ordinary string doesn't become one by
/// itself, so the compiler finds sentences that were glued together and couldn't be translated.
/// </summary>
[InterpolatedStringHandler]
[JsonConverter(typeof(TextJson))]
public sealed partial class Text : IEquatable<Text>
{
	private readonly StringBuilder _english;
	private readonly List<object?> _parts;
	private string? _one;
	private bool _isRaw;

	public Text(int literalLength, int formattedCount)
	{
		_english = new StringBuilder(literalLength + formattedCount * 3);
		_parts = new List<object?>(formattedCount);
	}

	public void AppendLiteral(string text) => _english.Append(text);

	public void AppendFormatted<T>(T value, string? format = null)
	{
		_english.Append('{').Append(_parts.Count).Append('}');
		_parts.Add(value is Text or null ? value : value is IFormattable number ? number.ToString(format, CultureInfo.InvariantCulture) : value.ToString());
	}

	[GeneratedRegex(@"\{(\d)\}")]
	private static partial Regex Place { get; }

	/// <summary>Something that isn't translated, such as a name, or an answer that is in the right language already.</summary>
	public static Text Raw(string text)
	{
		var raw = new Text(text.Length, 0) { _isRaw = true };
		raw.AppendLiteral(text);
		return raw;
	}

	/// <summary>For a sentence that depends on a number, which has to be its first part.</summary>
	/// <param name="one">What it says for 1, with the same parts.</param>
	public static Text Count(long number, string one, Text many)
	{
		many._parts[0] = number;
		many._one = one;
		return many;
	}

	/// <summary>One sentence after the other.</summary>
	public static Text operator +(Text first, Text second) => Join(" ", [first, second]);

	public static Text Join(string separator, IEnumerable<Text> texts) => texts.Aggregate((before, next) => $"{before}{separator}{next}");

	public string In(string language)
	{
		var text = _english.ToString();
		var count = _parts is [long number, ..] ? number : 0;
		if (!_isRaw && Texts.Find(language, text) is { } forms) text = forms[Math.Min(Texts.Form(language, count), forms.Length - 1)];
		else if (_one is not null && count == 1) text = _one;
		return _parts.Count == 0 ? text : Place.Replace(text, place => place.ValueSpan[1] - '0' is var i && i < _parts.Count
			? _parts[i] is Text part ? part.In(language) : Convert.ToString(_parts[i], CultureInfo.InvariantCulture) ?? "" : place.Value);
	}

	/// <summary>In English.</summary>
	public override string ToString() => In(Texts.English);

	public bool Equals(Text? other) => other is not null && ToString() == other.ToString();
	public override bool Equals(object? obj) => Equals(obj as Text);
	public override int GetHashCode() => ToString().GetHashCode(StringComparison.Ordinal);
	public static bool operator ==(Text? a, Text? b) => a is null ? b is null : a.Equals(b);
	public static bool operator !=(Text? a, Text? b) => !(a == b);
}

/// <summary>Writes a sentence in the language of whoever asked.</summary>
public sealed class TextJson : JsonConverter<Text>
{
	public override Text? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetString() is { } text ? Text.Raw(text) : null;
	public override void Write(Utf8JsonWriter writer, Text value, JsonSerializerOptions options) => writer.WriteStringValue(value.In(Texts.Current));
}

/// <summary>The translations. They come from the folder "languages", where every line is found by its English text.</summary>
public static class Texts
{
	public const string English = "en";

	private static readonly AsyncLocal<string?> Asker = new();
	private static readonly FrozenDictionary<string, FrozenDictionary<string, string[]>> Languages = Read();

	/// <summary>The language of whoever sent the request that is being answered. English outside of one.</summary>
	public static string Current => Asker.Value ?? English;

	public static IEnumerable<string> All => Languages.Keys.Prepend(English);

	public static bool IsKnown(string? language) => language == English || (language is not null && Languages.ContainsKey(language));

	/// <summary>The translation, with one form for each kind of number if the sentence depends on one. Null when there is none.</summary>
	public static string[]? Find(string language, string english) => Languages.GetValueOrDefault(language)?.GetValueOrDefault(english);

	/// <summary>Which form goes with a number. The addon (say.server.csx) and the web pages (texts.ts) have the same rules.</summary>
	public static int Form(string language, long number)
	{
		var (tens, ones) = (Math.Abs(number % 100), Math.Abs(number % 10));
		return language switch
		{
			"ru" => ones == 1 && tens != 11 ? 0 : ones is >= 2 and <= 4 && tens is < 12 or > 14 ? 1 : 2,
			"fr" => number is 0 or 1 ? 0 : 1,
			_ => number == 1 ? 0 : 1,
		};
	}

	/// <summary>What went wrong, for people. Only the panel's own sentences have translations.</summary>
	public static Text Said(this Exception e) => e switch
	{
		ProblemException problem => problem.Text,
		DatabaseException => DatabaseException.Text,
		_ => Text.Raw(e.Message),
	};

	/// <summary>Answers each request in the language it asks for. The panel's pages send the one that was chosen there.</summary>
	public static void UseLanguages(this WebApplication app) => app.Use((context, next) =>
	{
		Asker.Value = context.Request.Headers.AcceptLanguage.ToString().Split(',').Select(l => l.Split(';', '-')[0].Trim().ToLowerInvariant()).FirstOrDefault(IsKnown);
		return next(context);
	});

	private static FrozenDictionary<string, FrozenDictionary<string, string[]>> Read()
	{
		const string Folder = "languages/";
		var assembly = typeof(Texts).Assembly;
		return assembly.GetManifestResourceNames().Where(n => n.StartsWith(Folder, StringComparison.Ordinal)).ToFrozenDictionary(n => Path.GetFileNameWithoutExtension(n[Folder.Length..]), name =>
		{
			using var file = JsonDocument.Parse(assembly.GetManifestResourceStream(name)!);
			return file.RootElement.GetProperty("texts").EnumerateObject()
				.Select(t => (t.Name, Forms: t.Value.ValueKind == JsonValueKind.Array ? t.Value.EnumerateArray().Select(form => form.GetString()!).ToArray() : [t.Value.GetString()!]))
				.Where(t => t.Forms.Length > 0 && t.Forms.All(form => form != "")) // Empty ones still have to be translated.
				.ToFrozenDictionary(t => t.Name, t => t.Forms);
		});
	}
}
