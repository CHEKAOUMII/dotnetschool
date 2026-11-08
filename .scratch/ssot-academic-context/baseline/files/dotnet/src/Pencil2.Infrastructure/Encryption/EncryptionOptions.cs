// F8: encryption settings. Encryption is ON by default; disable only for dev/tests.

namespace Pencil2.Infrastructure.Encryption;

public sealed class EncryptionOptions
{
    public const string SectionName = "Encryption";

    /// <summary>Default true. When false the DB file is plaintext (dev/tests only).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>File holding the wrapped DB key (DPAPI + password + recovery slots).</summary>
    public string KeyFileName { get; set; } = "keys.json";

    /// <summary>PBKDF2-SHA256 iterations for the password-derived KEK (D4).</summary>
    public int Pbkdf2Iterations { get; set; } = 600_000;
}
