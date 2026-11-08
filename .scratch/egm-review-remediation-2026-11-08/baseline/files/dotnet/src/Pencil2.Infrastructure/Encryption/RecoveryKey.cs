// F8: recovery key — 160-bit entropy, Crockford Base32, 8 groups of 4 chars.
// Generated at first run, shown once, required checkbox «تم حفظ مفتاح الاسترداد».

using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Infrastructure.Encryption;

public static class RecoveryKey
{
    public const int EntropyBytes = 20;

    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"; // no I, L, O, U

    public static byte[] Generate()
    {
        byte[] bytes = new byte[EntropyBytes];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    public static string Format(byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (raw.Length != EntropyBytes)
        {
            throw new ArgumentException($"Recovery key must be {EntropyBytes} bytes.", nameof(raw));
        }

        var chars = new StringBuilder(32);
        int buffer = 0;
        int bitsLeft = 0;
        foreach (byte b in raw)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                bitsLeft -= 5;
                chars.Append(Alphabet[(buffer >> bitsLeft) & 31]);
            }
        }

        string flat = chars.ToString();
        var grouped = new StringBuilder(39);
        for (int i = 0; i < flat.Length; i++)
        {
            if (i > 0 && i % 4 == 0)
            {
                grouped.Append('-');
            }

            grouped.Append(flat[i]);
        }

        return grouped.ToString();
    }

    public static bool TryParse(string? formatted, out byte[] raw)
    {
        raw = [];
        if (string.IsNullOrWhiteSpace(formatted))
        {
            return false;
        }

        string flat = formatted.Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();
        if (flat.Length != 32)
        {
            return false;
        }

        byte[] result = new byte[EntropyBytes];
        int buffer = 0;
        int bitsLeft = 0;
        int pos = 0;
        foreach (char c in flat)
        {
            int index = Alphabet.IndexOf(c, StringComparison.Ordinal);
            if (index < 0)
            {
                return false;
            }

            buffer = (buffer << 5) | index;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bitsLeft -= 8;
                if (pos >= result.Length)
                {
                    return false;
                }

                result[pos++] = (byte)((buffer >> bitsLeft) & 0xFF);
            }
        }

        raw = result;
        return pos == result.Length;
    }
}
