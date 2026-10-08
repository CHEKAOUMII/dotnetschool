namespace Pencil2.Application.Auth;

/// <summary>
/// Password hashing port. Implementations must verify legacy Electron
/// <c>scrypt$salt$hash</c> values (N=16384, r=8, p=1, 64-byte key) and
/// produce modern hashes for new passwords. See F9.
/// </summary>
public interface IPasswordHasher
{
    /// <summary>Hashes a new password with the current algorithm.</summary>
    string Hash(string password);

    /// <summary>Verifies a password against any supported stored format.</summary>
    bool Verify(string password, string? storedHash);

    /// <summary>
    /// True when the stored hash uses a legacy format and should be
    /// re-hashed on successful login.
    /// </summary>
    bool NeedsRehash(string? storedHash);
}
