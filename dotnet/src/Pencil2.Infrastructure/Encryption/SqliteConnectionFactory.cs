// F8: SQLCipher connection helpers (Microsoft.Data.Sqlite + SQLitePCLRaw.bundle_e_sqlcipher).
// The key is applied through raw.sqlite3_key(handle, span) as the FIRST operation on every
// fresh connection, so key bytes never appear in command text.

using Microsoft.Data.Sqlite;

namespace Pencil2.Infrastructure.Encryption;

public static class SqliteConnectionFactory
{
    static SqliteConnectionFactory()
    {
        // Deterministic provider selection: run any Microsoft.Data.Sqlite static
        // initialization first, then force the SQLCipher native provider so a
        // transitively restored stock bundle can never win. Verified at runtime
        // by SqlCipherProviderTests (PRAGMA cipher_version must be non-empty).
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(SqliteConnection).TypeHandle);
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_e_sqlcipher());
    }

    /// <summary>
    /// No-op that triggers the static constructor: call once at startup (and
    /// from tests) to guarantee the SQLCipher provider is selected before any
    /// connection opens.
    /// </summary>
    public static void EnsureInitialized()
    {
    }

    /// <summary>
    /// Fails closed when encryption is enabled but the active SQLite provider is
    /// not SQLCipher: an empty <c>PRAGMA cipher_version</c> means the database would
    /// silently open as plaintext.
    /// </summary>
    public static void AssertCipherProvider() => AssertCipherProvider(ProbeCipherVersion);

    internal static void AssertCipherProvider(Func<string?> cipherVersionProbe)
    {
        ArgumentNullException.ThrowIfNull(cipherVersionProbe);
        if (string.IsNullOrWhiteSpace(cipherVersionProbe()))
        {
            throw new InvalidOperationException(
                "Encryption is enabled but SQLCipher is not the active SQLite provider " +
                "(PRAGMA cipher_version is empty). Refusing to open the database as plaintext.");
        }
    }

    private static string? ProbeCipherVersion()
    {
        using SqliteConnection connection = Create(":memory:");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA cipher_version;";
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    // Standard pragmas, ported from Electron main/db/context.js applyConnectionPragmas (R3).
    public const string StandardPragmas =
        "PRAGMA journal_mode = WAL; " +
        "PRAGMA foreign_keys = ON; " +
        "PRAGMA busy_timeout = 5000; " +
        "PRAGMA synchronous = NORMAL; " +
        "PRAGMA temp_store = MEMORY; " +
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

        ApplyKey(connection, key);
        ExecuteStandardPragmas(connection);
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

        ApplyKey(connection, key);
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = StandardPragmas;
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await ValidateAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the key through <c>sqlite3_key(handle, span)</c>, so the raw key
    /// bytes are never formatted into a command string. SQLCipher copies the key
    /// internally; the caller keeps ownership of the buffer and can zero it.
    /// </summary>
    private static void ApplyKey(SqliteConnection connection, byte[]? key)
    {
        if (key is null)
        {
            return;
        }

        if (key.Length == 0)
        {
            throw new ArgumentException("Database key must not be empty.", nameof(key));
        }

        int rc = SQLitePCL.raw.sqlite3_key(connection.Handle, key);
        if (rc != SQLitePCL.raw.SQLITE_OK)
        {
            throw new InvalidOperationException($"sqlite3_key failed with SQLite result code {rc}.");
        }
    }

    private static void ExecuteStandardPragmas(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = StandardPragmas;
        cmd.ExecuteNonQuery();
    }

    /// <summary>True when the file opens with this key (null key = plaintext file).</summary>
    public static bool TryValidateKey(string dbPath, byte[]? key)
    {
        string connectionString = BuildConnectionString(dbPath);
        try
        {
            using (var connection = new SqliteConnection(connectionString))
            {
                ApplyKeyAndPragmas(connection, key);
                return true;
            }
        }
        catch (SqliteException)
        {
            return false;
        }
        finally
        {
            // Clear the pool AFTER the probe connection is disposed, so the
            // leased handle cannot be returned to the pool afterwards.
            using var probe = new SqliteConnection(connectionString);
            SqliteConnection.ClearPool(probe);
        }
    }

    /// <summary>
    /// Opens an existing database read-only and unpooled: backup validation must
    /// not switch the file to WAL or leave <c>-wal</c>/<c>-shm</c> sidecars.
    /// </summary>
    public static SqliteConnection OpenReadOnly(string dbPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        return new SqliteConnection(builder.ToString());
    }

    /// <summary>Applies the SQLCipher key through <c>sqlite3_key</c> without journal pragmas.</summary>
    public static void ApplyKeyOnly(SqliteConnection connection, byte[]? key)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.State != System.Data.ConnectionState.Open)
        {
            connection.Open();
        }

        ApplyKey(connection, key);
    }

    /// <summary>Read-only key probe that creates no sidecars (backup validation).</summary>
    public static bool TryValidateKeyReadOnly(string dbPath, byte[]? key)
    {
        try
        {
            using SqliteConnection connection = OpenReadOnly(dbPath);
            ApplyKeyOnly(connection, key);
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT count(*) FROM sqlite_master;";
            command.ExecuteScalar(); // throws "file is not a database" on wrong key
            return true;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    /// <summary>Read-only integrity check (backup validation never writes).</summary>
    public static string IntegrityCheckReadOnly(string dbPath, byte[]? key)
    {
        using SqliteConnection connection = OpenReadOnly(dbPath);
        ApplyKeyOnly(connection, key);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)
            ?? string.Empty;
    }

    /// <summary>
    /// Sets/changes the encryption key of a database file (plaintext -> key, or rekey).
    /// Fails closed: the old key is validated before the rekey runs, so a wrong
    /// key throws instead of corrupting the file; the new key is verified after.
    /// </summary>
    public static void Rekey(string dbPath, byte[]? oldKey, byte[] newKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        ArgumentNullException.ThrowIfNull(newKey);
        if (newKey.Length == 0)
        {
            throw new ArgumentException("New key must not be empty.", nameof(newKey));
        }

        if (!File.Exists(dbPath))
        {
            throw new FileNotFoundException("Database file not found.", dbPath);
        }

        // Idle pooled connections may hold locks on the file: release them first.
        SqliteConnection.ClearAllPools();
        if (!TryValidateKey(dbPath, oldKey))
        {
            throw new InvalidOperationException(
                oldKey == null
                    ? "Cannot rekey: the database is encrypted or unreadable (expected plaintext)."
                    : "Cannot rekey: wrong old key or unreadable database.");
        }

        using (SqliteConnection connection = Create(dbPath))
        {
            connection.Open();
            ApplyKey(connection, oldKey);
            using (SqliteCommand cmd = connection.CreateCommand())
            {
                // M: fold the WAL back into the main file under the old key
                // before rekeying; otherwise the sidecar can keep the old key.
                cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                cmd.ExecuteNonQuery();
            }

            // The span API exists in SQLitePCLRaw 2.1.11: rekey without ever
            // formatting the key into a PRAGMA string.
            int rc = SQLitePCL.raw.sqlite3_rekey(connection.Handle, newKey);
            if (rc != SQLitePCL.raw.SQLITE_OK)
            {
                throw new InvalidOperationException($"sqlite3_rekey failed with SQLite result code {rc}.");
            }
        }

        // Pooled connections still hold the old key: purge them, then verify.
        SqliteConnection.ClearAllPools();
        if (!TryValidateKey(dbPath, newKey))
        {
            throw new InvalidOperationException("Rekey failed verification with the new key.");
        }
    }

    public static string IntegrityCheck(string dbPath, byte[]? key)
    {
        using var connection = Create(dbPath);
        ApplyKeyAndPragmas(connection, key);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";
        return Convert.ToString(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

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
