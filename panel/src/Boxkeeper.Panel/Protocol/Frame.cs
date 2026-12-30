using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Boxkeeper.Panel.Protocol;

/// <summary>
/// The wrapper around every file shared with the addon: a header with a version and a checksum, then the body, which is compressed
/// when it is long. See protocol/README.md.
/// </summary>
public static class Frame
{
	/// <summary>Goes up only when a change would make the other side misunderstand a file. New fields don't need it.</summary>
	public const int Version = 1;

	private const int WorthPacking = 2048;
	private const int LargestBody = 32 * 1024 * 1024;

	private static ReadOnlySpan<byte> Name => "BOXKEEPER"u8;

	/// <summary>Every header is as long as this one.</summary>
	private static readonly int HeaderLength = Header("json", []).Length;

	public static byte[] Encode(string body)
	{
		var stored = Encoding.UTF8.GetBytes(body);
		var kind = "json";
		if (stored.Length > WorthPacking) (stored, kind) = (Pack(stored), "gzip");
		return [.. Header(kind, stored), .. stored];
	}

	private static byte[] Header(string kind, ReadOnlySpan<byte> stored) =>
		[.. Name, .. Encoding.ASCII.GetBytes($"{Version} {kind} {Convert.ToHexStringLower(SHA256.HashData(stored))}\n")];

	/// <summary>Which version of the protocol a file was written with. Null when it isn't ours or that part hasn't arrived.</summary>
	/// <remarks>The first word looks the same in every version, so this also works for files from later ones.</remarks>
	public static int? VersionOf(ReadOnlySpan<byte> file)
	{
		if (!file.StartsWith(Name)) return null;
		var rest = file[Name.Length..];
		var space = rest[..Math.Min(rest.Length, 6)].IndexOf((byte)' ');
		if (space <= 0 || rest[..space].ContainsAnyExceptInRange((byte)'0', (byte)'9')) return null;
		return int.Parse(rest[..space]);
	}

	/// <summary>The body, or null when the file is incomplete, damaged, not ours or from another version.</summary>
	public static string? Decode(ReadOnlySpan<byte> file)
	{
		if (file.Length < HeaderLength) return null;
		var header = file[..HeaderLength];
		var stored = file[HeaderLength..];
		if (header.SequenceEqual(Header("json", stored))) return stored.Length > LargestBody ? null : Encoding.UTF8.GetString(stored);
		return header.SequenceEqual(Header("gzip", stored)) ? Unpack(stored.ToArray()) : null;
	}

	private static byte[] Pack(byte[] bytes)
	{
		using var to = new MemoryStream();
		using (var zip = new GZipStream(to, CompressionLevel.Fastest)) zip.Write(bytes);
		return to.ToArray();
	}

	/// <summary>Null when it isn't compressed after all, or when it would become too large. A few kilobytes can hold gigabytes.</summary>
	private static string? Unpack(byte[] bytes)
	{
		try
		{
			using var zip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
			using var body = new MemoryStream();
			var part = new byte[64 * 1024];
			while (zip.Read(part) is > 0 and var read)
			{
				if (body.Length + read > LargestBody) return null;
				body.Write(part, 0, read);
			}
			return Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length);
		}
		catch (InvalidDataException) { return null; }
	}
}
