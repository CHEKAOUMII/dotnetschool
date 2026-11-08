using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Infrastructure.Encryption;

/// <summary>
/// RFC 7914 scrypt key derivation built on .NET primitives (HMAC-SHA-256
/// from the BCL plus a managed Salsa20/8 ROMix). No extra NuGet dependency.
/// <para />
/// The <c>Electron*</c> constants mirror the original Electron app
/// (<c>main/auth/password.js</c> <c>hashPassword</c>/<c>verifyPassword</c>:
/// N=16384, r=8, p=1, 64-byte key, 16-byte salt). Node passes the stored
/// hex salt as a UTF-8 string, so the salt bytes are the UTF-8 encoding of
/// the hex text, not the hex-decoded bytes.
/// </summary>
public static class ScryptKdf
{
    public const int ElectronN = 16384;
    public const int ElectronR = 8;
    public const int ElectronP = 1;
    public const int ElectronKeyLength = 64;
    public const int ElectronSaltLength = 16;

    /// <summary>
    /// Derives <paramref name="dkLen" /> bytes with scrypt(P, S, N, r, p).
    /// See RFC 7914, Sections 2 and 6.
    /// </summary>
    public static byte[] DeriveKey(byte[] password, byte[] salt, int n, int r, int p, int dkLen)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(salt);
        if (n <= 1 || (n & (n - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(n), "N must be a power of two greater than 1 (RFC 7914, Section 2).");
        }

        if (r < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(r), "r must be at least 1.");
        }

        if (p < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(p), "p must be at least 1.");
        }

        if (dkLen < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(dkLen), "dkLen must be at least 1.");
        }

        if ((long)r * p >= (1L << 30) / 128)
        {
            throw new ArgumentOutOfRangeException(nameof(r), "r * p must be less than 2^30 / 128 (RFC 7914, Section 2).");
        }

        long blockLength = 128L * r;
        long bLength = (long)p * blockLength;
        long vLength = (long)n * blockLength;
        if (blockLength > int.MaxValue || bLength > int.MaxValue || vLength > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(n), "Parameters require more than 2 GiB of working memory.");
        }

        int blockLen = (int)blockLength;
        byte[] b = Pbkdf2Sha256SingleIteration(password, salt, (int)bLength);
        byte[] t = new byte[blockLen];
        byte[] y = new byte[blockLen];
        byte[] v = new byte[(int)vLength];
        uint[] salsa = new uint[16];

        for (int i = 0; i < p; i++)
        {
            Buffer.BlockCopy(b, i * blockLen, t, 0, blockLen);
            ROMix(t, y, v, salsa, n, r, blockLen);
            Buffer.BlockCopy(t, 0, b, i * blockLen, blockLen);
        }

        byte[] derived = Pbkdf2Sha256SingleIteration(password, b, dkLen);
        CryptographicOperations.ZeroMemory(b);
        CryptographicOperations.ZeroMemory(t);
        CryptographicOperations.ZeroMemory(v);
        return derived;
    }

    /// <summary>
    /// Derives a key with the password encoded as UTF-8, matching Node's
    /// <c>scryptSync(passwordString, ...)</c> convention.
    /// </summary>
    public static byte[] DeriveKey(string password, byte[] salt, int n, int r, int p, int dkLen)
    {
        ArgumentNullException.ThrowIfNull(password);
        return DeriveKey(Encoding.UTF8.GetBytes(password), salt, n, r, p, dkLen);
    }

    /// <summary>
    /// Derives a key with both password and salt encoded as UTF-8, matching
    /// Node's <c>scryptSync(passwordString, saltHexString, ...)</c> exactly as
    /// the original app calls it (the hex salt is NOT hex-decoded).
    /// </summary>
    public static byte[] DeriveKey(string password, string salt, int n, int r, int p, int dkLen)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(salt);
        return DeriveKey(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(salt), n, r, p, dkLen);
    }

    /// <summary>
    /// PBKDF2-HMAC-SHA-256 with a single iteration, the only iteration count
    /// scrypt uses. Written out (instead of
    /// <see cref="Rfc2898DeriveBytes.Pbkdf2(byte[], byte[], int, HashAlgorithmName, int)" />)
    /// so empty passwords and salts work exactly like the RFC vectors require:
    /// DK = T1 || T2 || ... with Ti = HMAC(P, S || INT32_BE(i)).
    /// </summary>
    private static byte[] Pbkdf2Sha256SingleIteration(byte[] password, byte[] salt, int dkLen)
    {
        using var hmac = new HMACSHA256(password);
        byte[] derived = new byte[dkLen];
        byte[] block = new byte[salt.Length + 4];
        Buffer.BlockCopy(salt, 0, block, 0, salt.Length);
        int written = 0;
        uint counter = 1;
        while (written < dkLen)
        {
            block[salt.Length] = (byte)(counter >> 24);
            block[salt.Length + 1] = (byte)(counter >> 16);
            block[salt.Length + 2] = (byte)(counter >> 8);
            block[salt.Length + 3] = (byte)counter;
            byte[] u = hmac.ComputeHash(block);
            int take = Math.Min(u.Length, dkLen - written);
            Buffer.BlockCopy(u, 0, derived, written, take);
            written += take;
            counter++;
        }

        CryptographicOperations.ZeroMemory(block);
        return derived;
    }

    /// <summary>scryptROMix (RFC 7914, Section 5), in place over <paramref name="t" />.</summary>
    private static void ROMix(byte[] t, byte[] y, byte[] v, uint[] salsa, int n, int r, int blockLen)
    {
        for (int j = 0; j < n; j++)
        {
            Buffer.BlockCopy(t, 0, v, j * blockLen, blockLen);
            BlockMix(t, y, salsa, r);
        }

        uint mask = (uint)(n - 1);
        for (int j = 0; j < n; j++)
        {
            int k = (int)(ReadUInt32LE(t, ((2 * r) - 1) * 64) & mask);
            int vOff = k * blockLen;
            for (int q = 0; q < blockLen; q++)
            {
                t[q] ^= v[vOff + q];
            }

            BlockMix(t, y, salsa, r);
        }
    }

    /// <summary>scryptBlockMix (RFC 7914, Section 4), in place over <paramref name="b" />.</summary>
    private static void BlockMix(byte[] b, byte[] y, uint[] salsa, int r)
    {
        for (int w = 0; w < 16; w++)
        {
            salsa[w] = ReadUInt32LE(b, (((2 * r) - 1) * 64) + (w * 4));
        }

        for (int i = 0; i < 2 * r; i++)
        {
            for (int w = 0; w < 16; w++)
            {
                salsa[w] ^= ReadUInt32LE(b, (i * 64) + (w * 4));
            }

            Salsa208(salsa);
            for (int w = 0; w < 16; w++)
            {
                WriteUInt32LE(y, (i * 64) + (w * 4), salsa[w]);
            }
        }

        for (int i = 0; i < r; i++)
        {
            Buffer.BlockCopy(y, (i * 2) * 64, b, i * 64, 64);
            Buffer.BlockCopy(y, ((i * 2) + 1) * 64, b, (r + i) * 64, 64);
        }
    }

    /// <summary>The Salsa20/8 core (RFC 7914, Section 3), in place over 16 words.</summary>
    private static void Salsa208(uint[] x)
    {
        uint x00 = x[0];
        uint x01 = x[1];
        uint x02 = x[2];
        uint x03 = x[3];
        uint x04 = x[4];
        uint x05 = x[5];
        uint x06 = x[6];
        uint x07 = x[7];
        uint x08 = x[8];
        uint x09 = x[9];
        uint x10 = x[10];
        uint x11 = x[11];
        uint x12 = x[12];
        uint x13 = x[13];
        uint x14 = x[14];
        uint x15 = x[15];

        for (int i = 0; i < 8; i += 2)
        {
            x04 ^= RotateLeft(x00 + x12, 7);
            x08 ^= RotateLeft(x04 + x00, 9);
            x12 ^= RotateLeft(x08 + x04, 13);
            x00 ^= RotateLeft(x12 + x08, 18);
            x09 ^= RotateLeft(x05 + x01, 7);
            x13 ^= RotateLeft(x09 + x05, 9);
            x01 ^= RotateLeft(x13 + x09, 13);
            x05 ^= RotateLeft(x01 + x13, 18);
            x14 ^= RotateLeft(x10 + x06, 7);
            x02 ^= RotateLeft(x14 + x10, 9);
            x06 ^= RotateLeft(x02 + x14, 13);
            x10 ^= RotateLeft(x06 + x02, 18);
            x03 ^= RotateLeft(x15 + x11, 7);
            x07 ^= RotateLeft(x03 + x15, 9);
            x11 ^= RotateLeft(x07 + x03, 13);
            x15 ^= RotateLeft(x11 + x07, 18);

            x01 ^= RotateLeft(x00 + x03, 7);
            x02 ^= RotateLeft(x01 + x00, 9);
            x03 ^= RotateLeft(x02 + x01, 13);
            x00 ^= RotateLeft(x03 + x02, 18);
            x06 ^= RotateLeft(x05 + x04, 7);
            x07 ^= RotateLeft(x06 + x05, 9);
            x04 ^= RotateLeft(x07 + x06, 13);
            x05 ^= RotateLeft(x04 + x07, 18);
            x11 ^= RotateLeft(x10 + x09, 7);
            x08 ^= RotateLeft(x11 + x10, 9);
            x09 ^= RotateLeft(x08 + x11, 13);
            x10 ^= RotateLeft(x09 + x08, 18);
            x12 ^= RotateLeft(x15 + x14, 7);
            x13 ^= RotateLeft(x12 + x15, 9);
            x14 ^= RotateLeft(x13 + x12, 13);
            x15 ^= RotateLeft(x14 + x13, 18);
        }

        x[0] += x00;
        x[1] += x01;
        x[2] += x02;
        x[3] += x03;
        x[4] += x04;
        x[5] += x05;
        x[6] += x06;
        x[7] += x07;
        x[8] += x08;
        x[9] += x09;
        x[10] += x10;
        x[11] += x11;
        x[12] += x12;
        x[13] += x13;
        x[14] += x14;
        x[15] += x15;
    }

    private static uint RotateLeft(uint value, int bits) => (value << bits) | (value >> (32 - bits));

    private static uint ReadUInt32LE(byte[] buffer, int offset) =>
        (uint)(buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24));

    private static void WriteUInt32LE(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }
}
