using System.Security.Cryptography;
using Pencil2.Application.Auth;

namespace Pencil2.Infrastructure.Auth;

/// <summary>
/// F9 password hasher: verifies legacy Electron <c>scrypt$salt$hash</c>
/// (N=16384, r=8, p=1, 16-byte salt, 64-byte key, salt passed as the hex
/// string exactly like Node's <c>scryptSync(plain, saltHex, ...)</c>) and
/// hashes new passwords with PBKDF2-SHA256 (600k iterations, D4).
/// </summary>
public sealed class PasswordHasher : IPasswordHasher
{
    private const int ScryptN = 16384;
    private const int ScryptR = 8;
    private const int ScryptP = 1;
    private const int ScryptKeyLength = 64;

    private const int Pbkdf2Iterations = 600_000;
    private const int Pbkdf2SaltLength = 16;
    private const int Pbkdf2KeyLength = 32;

    /// <summary>H16: a tampered hash row may not request unbounded CPU or memory.</summary>
    private const int Pbkdf2MaxIterations = 2_000_000;

    public string Hash(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(Pbkdf2SaltLength);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(
            password ?? string.Empty, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, Pbkdf2KeyLength);
        return $"pbkdf2${Pbkdf2Iterations}${Convert.ToHexString(salt).ToLowerInvariant()}${Convert.ToHexString(key).ToLowerInvariant()}";
    }

    public bool Verify(string password, string? storedHash)
    {
        string value = storedHash ?? string.Empty;
        string[] parts = value.Split('$');
        if (parts.Length == 3 && parts[0] == "scrypt")
        {
            return VerifyScrypt(password ?? string.Empty, parts[1], parts[2]);
        }

        if (parts.Length == 4 && parts[0] == "pbkdf2")
        {
            return VerifyPbkdf2(password ?? string.Empty, parts[1], parts[2], parts[3]);
        }

        return false;
    }

    public bool NeedsRehash(string? storedHash)
    {
        string value = storedHash ?? string.Empty;
        string[] parts = value.Split('$');
        // Anything that is not a current pbkdf2 hash gets re-hashed on login.
        return parts.Length != 4 || parts[0] != "pbkdf2" || parts[1] != Pbkdf2Iterations.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool VerifyScrypt(string password, string saltHex, string expectedHex)
    {
        if (string.IsNullOrEmpty(saltHex) || string.IsNullOrEmpty(expectedHex))
        {
            return false;
        }

        byte[] expected;
        try
        {
            expected = Convert.FromHexString(expectedHex);
        }
        catch (FormatException)
        {
            return false;
        }
        if (expected.Length != ScryptKeyLength)
        {
            return false;
        }

        // Node passes the hex salt string as UTF-8 bytes; mirror that exactly.
        byte[] saltBytes = System.Text.Encoding.UTF8.GetBytes(saltHex);
        byte[] passwordBytes = System.Text.Encoding.UTF8.GetBytes(password);
        byte[] computed;
        try
        {
            computed = Scrypt.DeriveKey(passwordBytes, saltBytes, ScryptN, ScryptR, ScryptP, ScryptKeyLength);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(expected, computed);
    }

    private static bool VerifyPbkdf2(string password, string iterationsText, string saltHex, string expectedHex)
    {
        if (!int.TryParse(iterationsText, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int iterations)
            || iterations <= 0
            || iterations > Pbkdf2MaxIterations)
        {
            return false;
        }

        byte[] salt, expected;
        try
        {
            salt = Convert.FromHexString(saltHex);
            expected = Convert.FromHexString(expectedHex);
        }
        catch (FormatException)
        {
            return false;
        }

        // H16: the stored key must be exactly the current output size; anything
        // else would derive an arbitrary amount of data from attacker input.
        if (expected.Length != Pbkdf2KeyLength)
        {
            return false;
        }

        byte[] computed = Rfc2898DeriveBytes.Pbkdf2(
            password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(expected, computed);
    }
}
