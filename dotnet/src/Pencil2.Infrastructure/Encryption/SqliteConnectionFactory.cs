// F8: SQLCipher connection helpers (Microsoft.Data.Sqlite + SQLitePCLRaw.bundle_e_sqlcipher).
// The key is applied via `PRAGMA key = "x'hex'"` as the FIRST statement on every fresh
// connection (see SqlitePragmaInterceptor), which works regardless of provider Password semantics.

using Microsoft.Data.Sqlite;

namespace Pencil2.Infrastructure.Encryption;

public static class SqliteConnectionFactory
{
    // Standard pragmas, ported from Electron main/db/context.js applyConnectionPragmas (R3).
    public const string StandardPragmas =
        "PRAGMA journal_mode = WAL; " +
        "PRAGMA foreign_keys = ON; " +
        "PRAGMA busy_timeout = 5000; " +
        "PRAGMA synchronous = NORMAL; " +
        "PRAGMA wal_autocheckpoint = 1000;";

    public static string BuildConnectionString(string dbPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        return new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
    }

    public static SqliteConnection Create(string dbPath) =>
        new(BuildConnectionString(dbPath));

    /// <summary>Opens the connection, applies the SQLCipher key first, then pragmas, then validates.</summary>
    public static void ApplyKeyAndPragmas(SqliteConnection connection, byte[]? key)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.State != System.Data.ConnectionState.Open)
        {
            connection.Open();
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = (key != null ? KeyPragma(key) : string.Empty) + StandardPragmas;
            cmd.ExecuteNonQuery();
        }

        Validate(connection);
    }

    public static async Task ApplyKeyAndPragmasAsync(
        SqliteConnection connection,
        byte[]? key,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = (key != null ? KeyPragma(key) : string.Empty) + StandardPragmas;
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await ValidateAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>True when the file opens with this key (null key = plaintext file).</summary>
    public static bool TryValidateKey(string dbPath, byte[]? key)
    {
        try
        {
            using var connection = Create(dbPath);
            ApplyKeyAndPragmas(connection, key);
            return true;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    /// <summary>Sets/changes the encryption key of a database file (plaintext -> key, or rekey).</summary>
    public static void Rekey(string dbPath, byte[]? oldKey, byte[] newKey)
    {
        ArgumentNullException.ThrowIfNull(newKey);
        using var connection = Create(dbPath);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = (oldKey != null ? KeyPragma(oldKey) : string.Empty) + $"PRAGMA rekey = \"x'{Convert.ToHexString(newKey)}\";";
        cmd.ExecuteNonQuery();
    }

    public static string IntegrityCheck(string dbPath, byte[]? key)
    {
        using var connection = Create(dbPath);
        ApplyKeyAndPragmas(connection, key);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";
        return Convert.ToString(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static string KeyPragma(byte[] key) => $"PRAGMA key = \"x'{Convert.ToHexString(key)}\";";

    private static void Validate(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master;";
        cmd.ExecuteScalar(); // throws "file is not a database" on wrong key
    }

    private static async Task ValidateAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master;";
        await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }
}
