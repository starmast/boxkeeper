using System.Security.Cryptography;
using System.Text;

namespace Boxkeeper.Panel.Auth;

/// <summary>Stores the recovery password as a slow, salted hash.</summary>
public static class Passwords
{
	public const int MinLength = 10;
	public const int MaxLength = 1000;
	private const int Iterations = 600_000;

	/// <summary>Why this can't be the recovery password, or null.</summary>
	public static Text? Problem(string? password) =>
		password is null || password.Length < MinLength ? (Text)$"The recovery password needs at least {MinLength} characters."
		: password.Length > MaxLength ? (Text)$"That password is too long." : null;

	public static string Hash(string password)
	{
		var salt = RandomNumberGenerator.GetBytes(16);
		return $"pbkdf2-sha256.{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(Derive(password, salt, Iterations))}";
	}

	public static bool Matches(string password, string stored)
	{
		var parts = stored.Split('.');
		if (parts.Length != 4 || !int.TryParse(parts[1], out var iterations)) return false;
		return CryptographicOperations.FixedTimeEquals(Derive(password, Convert.FromBase64String(parts[2]), iterations), Convert.FromBase64String(parts[3]));
	}

	private static byte[] Derive(string password, byte[] salt, int iterations) =>
		Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);

	/// <summary>Changes whenever the password does, which signs out older sessions.</summary>
	public static string Stamp(string stored) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(stored)))[..16];
}

/// <summary>The one-time code that proves whoever is setting up the panel can see the computer it runs on.</summary>
public sealed class SetupCode
{
	// No letters or digits that look alike.
	private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

	public string Value { get; } = RandomNumberGenerator.GetString(Alphabet, 10);

	public bool Matches(string? code) =>
		CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Value), Encoding.UTF8.GetBytes((code ?? "").Trim().ToUpperInvariant()));
}
