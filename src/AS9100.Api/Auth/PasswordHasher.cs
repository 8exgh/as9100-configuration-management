using System.Security.Cryptography;

namespace AS9100.Api.Auth;

/// <summary>
/// PBKDF2-SHA256 password hashing with no external dependency. The stored format is
/// <c>pbkdf2.&lt;iterations&gt;.&lt;salt-b64&gt;.&lt;hash-b64&gt;</c>, so the iteration count can
/// be raised later without invalidating existing hashes — old ones keep verifying with their own
/// recorded count.
/// </summary>
public static class PasswordHasher
{
    private const int Iterations = 210_000; // OWASP's 2023+ floor for PBKDF2-SHA256.
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"pbkdf2.{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('.');
        if (parts is not ["pbkdf2", var iterationsText, var saltText, var hashText])
            return false;
        if (!int.TryParse(iterationsText, out var iterations))
            return false;

        var salt = Convert.FromBase64String(saltText);
        var expected = Convert.FromBase64String(hashText);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);

        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
