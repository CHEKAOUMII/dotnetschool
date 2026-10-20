// Legacy Electron `scrypt$salt$hash` verification uses the single tested
// RFC 7914 implementation in Pencil2.Infrastructure.Encryption.ScryptKdf.
using Pencil2.Infrastructure.Encryption;

namespace Pencil2.Infrastructure.Auth;

internal static class Scrypt
{
    public static byte[] DeriveKey(byte[] password, byte[] salt, int n, int r, int p, int dkLen) =>
        ScryptKdf.DeriveKey(password, salt, n, r, p, dkLen);
}
