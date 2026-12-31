using System.Data.Common;
using System.Globalization;
using System.Text;

namespace Boxkeeper.Panel.Storage;

/// <summary>A connection to the database, in the middle of some work.</summary>
public sealed class Session(DbConnection db, DbTransaction? transaction, Dialect dialect)
{
	public Dialect Dialect => dialect;

	/// <summary>How much text goes into one statement. Some databases refuse one that is too long.</summary>
	private const int MostText = 1_000_000;

	/// <summary>How many seconds a statement may take, 0 for as long as it needs, or null for the usual half a minute.</summary>
	public int? Longest { get; init; }

	/// <summary>Runs one or more statements. Returns how many rows they changed, or found if those were like that already.</summary>
	public int Execute(string sql, params ReadOnlySpan<(string Name, object? Value)> values)
	{
		using var command = Command(sql, values);
		return command.ExecuteNonQuery();
	}

	public List<T> Rows<T>(string sql, Func<Row, T> read, params ReadOnlySpan<(string Name, object? Value)> values)
	{
		using var command = Command(sql, values);
		using var reader = command.ExecuteReader();
		var rows = new List<T>();
		while (reader.Read()) rows.Add(read(new Row(reader)));
		return rows;
	}

	/// <summary>Like <see cref="Rows"/>, but one after the other, for more of them than fit into memory. Nothing else can use the connection until the end.</summary>
	public IEnumerable<T> Each<T>(string sql, Func<Row, T> read)
	{
		using var command = Command(sql, []);
		using var reader = command.ExecuteReader();
		while (reader.Read()) yield return read(new Row(reader));
	}

	/// <summary>The first number in the answer, or null when there is none.</summary>
	public long? Number(string sql, params ReadOnlySpan<(string Name, object? Value)> values)
	{
		using var command = Command(sql, values);
		return command.ExecuteScalar() is { } value and not DBNull ? Convert.ToInt64(value, CultureInfo.InvariantCulture) : null;
	}

	/// <summary>The first text in the answer, or null when there is none.</summary>
	public string? Text(string sql, params ReadOnlySpan<(string Name, object? Value)> values)
	{
		using var command = Command(sql, values);
		return command.ExecuteScalar() is { } value and not DBNull ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
	}

	/// <summary>Adds a row, and returns the number that the database gave it.</summary>
	public long Add(string sql, params ReadOnlySpan<(string Name, object? Value)> values) => Number(dialect.WithId(sql), values)!.Value;

	/// <summary>Changes a row, or adds it when it isn't there. Only one thing is written at a time, so it can't appear in between.</summary>
	public void Put(string update, string insert, params ReadOnlySpan<(string Name, object? Value)> values)
	{
		if (Execute(update, values) == 0) Execute(insert, values);
	}

	/// <summary>Adds many rows with few statements.</summary>
	/// <param name="into">The table and its columns, such as "[runs] (server, epoch)".</param>
	/// <param name="rows">The values of each row, in the order of the columns.</param>
	public void Insert(string into, IEnumerable<object?[]> rows)
	{
		var sql = new StringBuilder();
		var values = new List<(string, object?)>();
		var size = 0;
		foreach (var row in rows)
		{
			sql.Append(values.Count == 0 ? $"INSERT INTO {into} VALUES (" : ", (");
			for (var i = 0; i < row.Length; i++)
			{
				var name = "v" + values.Count.ToString(CultureInfo.InvariantCulture);
				sql.Append(i == 0 ? "@" : ", @").Append(name);
				values.Add((name, row[i]));
				size += (row[i] as string)?.Length ?? 0;
			}
			sql.Append(')');
			if (values.Count + row.Length > dialect.MostValues || size >= MostText) Send();
		}
		if (values.Count > 0) Send();

		void Send()
		{
			Execute(sql.ToString(), [.. values]);
			sql.Clear();
			values.Clear();
			size = 0;
		}
	}

	private DbCommand Command(string sql, ReadOnlySpan<(string Name, object? Value)> values)
	{
		var command = db.CreateCommand();
		command.CommandText = dialect.Say(sql);
		command.Transaction = transaction;
		if (Longest is { } seconds) command.CommandTimeout = seconds;
		foreach (var (name, value) in values)
		{
			var parameter = command.CreateParameter();
			parameter.ParameterName = "@" + name;
			parameter.Value = value is string text ? Clean(text) : value ?? DBNull.Value;
			command.Parameters.Add(parameter);
		}
		return command;
	}

	/// <summary>Leaves out what a database server refuses in a text: the character NUL, and halves of characters. A game server can send both.</summary>
	public static string Clean(string text)
	{
		if (!text.Contains('\0') && !text.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF')) return text;
		var clean = new StringBuilder(text.Length);
		foreach (var rune in text.EnumerateRunes())
			if (rune.Value != 0) clean.Append(rune.ToString());
		return clean.ToString();
	}

	/// <summary>The first part of a text that is too long to keep.</summary>
	public static string? Cut(string? text, int longest) =>
		text is null || text.Length <= longest ? text : text[..(char.IsHighSurrogate(text[longest - 1]) ? longest - 1 : longest)];
}

/// <summary>A row of an answer. The databases don't agree on the type of a number, such as that of a sum.</summary>
public readonly struct Row(DbDataReader reader)
{
	public string Text(int column) => reader.GetString(column);

	public string? TextOrNull(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);

	public long Number(int column) => Convert.ToInt64(reader.GetValue(column), CultureInfo.InvariantCulture);

	public long? NumberOrNull(int column) => reader.IsDBNull(column) ? null : Number(column);

	public double? RealOrNull(int column) => reader.IsDBNull(column) ? null : Convert.ToDouble(reader.GetValue(column), CultureInfo.InvariantCulture);

	/// <summary>Whatever is there, to put it into another database.</summary>
	public object? Value(int column) => reader.IsDBNull(column) ? null : reader.GetValue(column);
}
