using System.Security.Cryptography;

namespace Pencil2.Infrastructure.Auth;

/// <summary>
/// Minimal RFC 7914 scrypt (Salsa20/8) in pure managed C# so legacy Electron
/// <c>scrypt$salt$hash</c> passwords verify with no extra NuGet dependency.
/// Only the single-block path (p = 1) is needed; general p is supported.
/// </summary>
internal static class Scrypt
{
    public static byte[] DeriveKey(byte[] password, byte[] salt, int n, int r, int p, int dkLen)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(salt);
        if (n <= 1 || (n & (n - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(n), "N must be a power of two greater than 1.");
        }

        if (r <= 0 || p <= 0 || dkLen <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(r), "r, p and dkLen must be positive.");
        }

        if (r > 255 || p > 255)
        {
            throw new ArgumentOutOfRangeException(nameof(r), "r and p must be <= 255 for Salsa20/8.");
        }

        if ((long)r * p >= (1L << 30) / 128)
        {
            throw new ArgumentOutOfRangeException(nameof(r), "r * p must be less than 2^30 / 128 (RFC 7914, Section 2).");
        }

        int blockLen = 128 * r;
        byte[] b = Rfc2898(password, salt, p * blockLen, iterations: 1);

        byte[] v = new byte[blockLen];
        byte[] t = new byte[blockLen];
        uint[] xy = new uint[64 * r];
        // V is n blocks of blockLen bytes; n=16384, r=8 -> 128 MiB worst case, as scrypt intends.
        byte[] vCache = new byte[(long)n * blockLen];

        for (int i = 0; i < p; i++)
        {
            Buffer.BlockCopy(b, i * blockLen, t, 0, blockLen);
            for (int j = 0; j < n; j++)
            {
                Buffer.BlockCopy(t, 0, vCache, (int)((long)j * blockLen), blockLen);
                BlockMix(t, v, xy, r);
            }
            for (int j = 0; j < n; j++)
            {
                int k = (int)(ToUInt32LE(t, (2 * r - 1) * 64) & (uint)(n - 1));
                Buffer.BlockCopy(vCache, (int)((long)k * blockLen), v, 0, blockLen);
                XorInto(t, v);
                BlockMix(t, v, xy, r);
            }
            Buffer.BlockCopy(t, 0, b, i * blockLen, blockLen);
        }

        return Rfc2898(password, b, dkLen, iterations: 1);
    }

    private static byte[] Rfc2898(byte[] password, byte[] salt, int dkLen, int iterations)
    {
        return Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, dkLen);
    }

    private static void BlockMix(byte[] b, byte[] y, uint[] xy, int r)
    {
        Buffer.BlockCopy(b, (2 * r - 1) * 64, xy, 0, 64);
        int yOff = 0;
        for (int i = 0; i < 2 * r; i++)
        {
            for (int j = 0; j < 16; j++)
            {
                xy[j] ^= ToUInt32LE(b, (i * 64) + (j * 4));
            }

            Salsa208(xy);
            Buffer.BlockCopy(xy, 0, y, yOff, 64);
            yOff += 64;
        }
        // B'[i] = Y[2i], B'[r+i] = Y[2i+1]
        for (int i = 0; i < r; i++)
        {
            Buffer.BlockCopy(y, (i * 2) * 64, b, i * 64, 64);
            Buffer.BlockCopy(y, ((i * 2) + 1) * 64, b, (r + i) * 64, 64);
        }
    }

    private static void Salsa208(uint[] b)
    {
        uint x00 = b[0], x01 = b[1], x02 = b[2], x03 = b[3];
        uint x04 = b[4], x05 = b[5], x06 = b[6], x07 = b[7];
        uint x08 = b[8], x09 = b[9], x10 = b[10], x11 = b[11];
        uint x12 = b[12], x13 = b[13], x14 = b[14], x15 = b[15];

        for (int i = 0; i < 8; i += 2)
        {
            x04 ^= Rotl(x00 + x12, 7); x08 ^= Rotl(x04 + x00, 9);
            x12 ^= Rotl(x08 + x04, 13); x00 ^= Rotl(x12 + x08, 18);
            x09 ^= Rotl(x05 + x01, 7); x13 ^= Rotl(x09 + x05, 9);
            x01 ^= Rotl(x13 + x09, 13); x05 ^= Rotl(x01 + x13, 18);
            x14 ^= Rotl(x10 + x06, 7); x02 ^= Rotl(x14 + x10, 9);
            x06 ^= Rotl(x02 + x14, 13); x10 ^= Rotl(x06 + x02, 18);
            x03 ^= Rotl(x15 + x11, 7); x07 ^= Rotl(x03 + x15, 9);
            x11 ^= Rotl(x07 + x03, 13); x15 ^= Rotl(x11 + x07, 18);

            x01 ^= Rotl(x00 + x03, 7); x02 ^= Rotl(x01 + x00, 9);
            x03 ^= Rotl(x02 + x01, 13); x00 ^= Rotl(x03 + x02, 18);
            x06 ^= Rotl(x05 + x04, 7); x07 ^= Rotl(x06 + x05, 9);
            x04 ^= Rotl(x07 + x06, 13); x05 ^= Rotl(x04 + x07, 18);
            x11 ^= Rotl(x10 + x09, 7); x08 ^= Rotl(x11 + x10, 9);
            x09 ^= Rotl(x08 + x11, 13); x10 ^= Rotl(x09 + x08, 18);
            x12 ^= Rotl(x15 + x14, 7); x13 ^= Rotl(x12 + x15, 9);
            x14 ^= Rotl(x13 + x12, 13); x15 ^= Rotl(x14 + x13, 18);
        }

        b[0] += x00; b[1] += x01; b[2] += x02; b[3] += x03;
        b[4] += x04; b[5] += x05; b[6] += x06; b[7] += x07;
        b[8] += x08; b[9] += x09; b[10] += x10; b[11] += x11;
        b[12] += x12; b[13] += x13; b[14] += x14; b[15] += x15;
    }

    private static uint Rotl(uint v, int c) => (v << c) | (v >> (32 - c));

    private static uint ToUInt32LE(byte[] buf, int off) =>
        (uint)(buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24));

    private static void XorInto(byte[] into, byte[] other)
    {
        for (int i = 0; i < into.Length; i++)
        {
            into[i] ^= other[i];
        }
    }
}
