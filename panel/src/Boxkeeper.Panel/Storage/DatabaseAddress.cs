using System.Data.Common;
using System.Net;
using System.Net.Sockets;
using MySqlConnector;
using Npgsql;

namespace Boxkeeper.Panel.Storage;

public enum DatabaseKind { File, Postgres, MySql }

/// <summary>Where the panel keeps its data.</summary>
/// <param name="Connection">What the driver needs. It has the password in it, so it is never shown or logged.</param>
/// <param name="Place">The file, or the name of the computer.</param>
/// <param name="IsExposed">Whether the way there may lead through other networks, without a check that it is the right computer at the end.</param>
public sealed record DatabaseAddress(DatabaseKind Kind, string Connection, string Place, bool IsExposed = false)
{
	/// <summary>What tells this database from others. The user isn't part of it, because the data is the same for each of them.</summary>
	public string Name { get; private init; } = "the panel's own file";

	/// <summary>Whom the panel signs in as there.</summary>
	public string User { get; private init; } = "";

	/// <summary>Hosts often allow only a few connections. The panel writes one thing at a time, so it doesn't need many.</summary>
	private const int Connections = 10;

	/// <summary>Seconds to wait for a connection. People may be waiting for a page in the meantime.</summary>
	private const int Longest = 5;

	public static DatabaseAddress OfFile(string file) => new(DatabaseKind.File, file, file);

	/// <summary>Neither the address nor the password.</summary>
	public override string ToString() => Kind == DatabaseKind.File ? Path.GetFileName(Place) : $"{Kind} on {Place}";

	/// <summary>The address that the owner chose: an option, or else the first line of a file in the data folder. Null when they didn't.</summary>
	/// <param name="options">Only the panel's own, because "Database" is a name that other programs use too.</param>
	public static DatabaseAddress? Chosen(IConfiguration options, string data)
	{
		var address = options["Database"];
		var file = Path.Combine(data, "database.txt");
		if (string.IsNullOrWhiteSpace(address) && File.Exists(file)) address = File.ReadLines(file).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
		return string.IsNullOrWhiteSpace(address) ? null : Parse(address, options["DatabasePassword"]);
	}

	/// <summary>The address of another database that the data should come from, or null.</summary>
	public static DatabaseAddress? Source(IConfiguration options) => options["CopyFrom"] is { } address && !string.IsNullOrWhiteSpace(address) ? Parse(address, options["CopyFromPassword"]) : null;

	/// <summary>Reads an address such as postgres://user:password@db.example.com/boxkeeper.</summary>
	/// <param name="password">Counts instead of the one in the address.</param>
	public static DatabaseAddress Parse(string address, string? password = null)
	{
		// What is wrong is never repeated, because the password may be in it.
		var kind = address.Trim().Split("://") is [var scheme, _, ..] ? scheme.ToLowerInvariant() switch
		{
			"postgres" or "postgresql" => DatabaseKind.Postgres,
			"mysql" or "mariadb" => DatabaseKind.MySql,
			_ => DatabaseKind.File,
		} : DatabaseKind.File;
		if (kind == DatabaseKind.File) throw new DatabaseRefusedException("The address of a database starts with postgres://, mysql:// or mariadb://.");
		if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.Host == "" || uri.Fragment != "" || uri.AbsolutePath.Trim('/') is not { Length: > 0 } name || name.Contains('/'))
			throw new DatabaseRefusedException("The address of the database can't be read. It looks like postgres://user:password@db.example.com/boxkeeper. If the password has special characters, leave it out there and give it with BOXKEEPER_DatabasePassword.");

		var login = uri.UserInfo.Split(':', 2).Select(Uri.UnescapeDataString).ToArray();
		var host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host.Trim('[', ']') : uri.Host;
		DbConnectionStringBuilder options = kind == DatabaseKind.Postgres
			// Without the last one, it looks for Kerberos at every start. Where that isn't installed, such as in the Docker image, that prints an error.
			? new NpgsqlConnectionStringBuilder { Host = host, ApplicationName = "Boxkeeper", MaxPoolSize = Connections, Timeout = Longest, GssEncryptionMode = GssEncryptionMode.Disable }
			: new MySqlConnectionStringBuilder { Server = host, ApplicationName = "Boxkeeper", MaximumPoolSize = Connections, ConnectionTimeout = Longest };
		options["Database"] = Uri.UnescapeDataString(name);
		options["Username"] = login[0];
		if ((password ?? login.ElementAtOrDefault(1)) is { Length: > 0 } secret) options["Password"] = secret;
		if (uri.Port > 0) options["Port"] = uri.Port;

		foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
		{
			var (key, value) = part.Split('=', 2) is [var left, var right] ? (Uri.UnescapeDataString(left), Uri.UnescapeDataString(right)) : (part, "");
			try { Use(options, key, value); }
			catch (Exception e) when (e is ArgumentException or FormatException or InvalidCastException or OverflowException or InvalidOperationException)
			{
				throw new DatabaseRefusedException($"The database doesn't know the option \"{key}\" in its address, or not with that value.");
			}
		}

		// The panel counts on these two: rows that already were as they should be count as changed, and a try costs one trip to the database less.
		if (options is MySqlConnectionStringBuilder mySql)
		{
			mySql.UseAffectedRows = false;
			mySql.ConnectionReset = false;
		}
		var port = uri.Port > 0 ? uri.Port : kind == DatabaseKind.Postgres ? 5432 : 3306;
		return new DatabaseAddress(kind, options.ConnectionString, uri.Host, IsFar(host) && !IsChecked(options)) { Name = $"{kind} {uri.Host.ToLowerInvariant()}:{port}/{Uri.UnescapeDataString(name)}", User = login[0] };
	}

	/// <summary>Takes over an option. The two databases have their own words for the ones about encryption, and people know them from other programs.</summary>
	private static void Use(DbConnectionStringBuilder options, string key, string value)
	{
		static string Plain(string text) => text.Replace("-", "").Replace("_", "").Replace(" ", "").ToLowerInvariant();
		var isPostgres = options is NpgsqlConnectionStringBuilder;
		switch (Plain(key))
		{
			case "sslmode":
				options["SSL Mode"] = Plain(value) switch
				{
					"verifyfull" or "verifyidentity" => "VerifyFull",
					"verifyca" => "VerifyCA",
					"require" or "required" => isPostgres ? "Require" : "Required",
					"prefer" or "preferred" => isPostgres ? "Prefer" : "Preferred",
					"disable" or "disabled" or "none" => isPostgres ? "Disable" : "None",
					_ => throw new FormatException(),
				};
				break;
			case "sslrootcert" or "sslca": options[isPostgres ? "Root Certificate" : "SSL CA"] = value; break;
			default: options[key] = value; break;
		}
	}

	private static bool IsChecked(DbConnectionStringBuilder options) => options switch
	{
		NpgsqlConnectionStringBuilder postgres => postgres.SslMode == Npgsql.SslMode.VerifyFull,
		MySqlConnectionStringBuilder mySql => mySql.SslMode == MySqlSslMode.VerifyFull,
		_ => true,
	};

	/// <summary>Whether a computer may be on another network. One with a short name, such as another container, isn't.</summary>
	private static bool IsFar(string host)
	{
		if (!IPAddress.TryParse(host, out var address)) return host.Contains('.') && !host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) && !host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase);
		if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
		if (IPAddress.IsLoopback(address)) return false;
		var bytes = address.GetAddressBytes();
		return address.AddressFamily == AddressFamily.InterNetworkV6
			? !address.IsIPv6LinkLocal && !address.IsIPv6UniqueLocal
			: !(bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and < 32) || (bytes[0] == 192 && bytes[1] == 168));
	}
}
