using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Pencil2.Migrator;

/// <summary>
/// Opens plaintext or SQLCipher-encrypted SQLite databases read-only and executes
/// ADR-0003 Phase 4 pre-flight integrity, foreign-key, and schema checks.
/// </summary>
public static class SqliteSourceInspector
{
    private static readonly byte[] SqliteHeaderMagic = "SQLite format 3\0"u8.ToArray();

    static SqliteSourceInspector()
    {
        RuntimeHelpers.RunClassConstructor(typeof(SqliteConnection).TypeHandle);
        SQLitePCL.Batteries_V2.Init();
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_e_sqlcipher());
    }

    /// <summary>
    /// Ensures the SQLite/SQLCipher native provider is initialized.
    /// </summary>
    public static void EnsureInitialized()
    {
    }

    /// <summary>
    /// Opens <paramref name="sqlitePath"/> in read-only, unpooled mode and applies the configured
    /// SQLCipher key mode (including raw desktop binary keys via <c>sqlite3_key</c>).
    /// </summary>
    public static Task<SqliteConnection> OpenSourceConnectionAsync(
        string sqlitePath,
        string? passphrase,
        CancellationToken ct = default)
    {
        SqliteKeyMode mode = string.IsNullOrEmpty(passphrase)
            ? SqliteKeyMode.None
            : TryExtractRawHexKey(passphrase, out _)
                ? SqliteKeyMode.PreDerivedHexKey
                : SqliteKeyMode.Passphrase;
        return OpenSourceConnectionAsync(sqlitePath, passphrase, mode, ct);
    }

    /// <summary>
    /// Opens <paramref name="sqlitePath"/> in read-only, unpooled mode using an explicit <see cref="SqliteKeyMode"/>.
    /// </summary>
    public static async Task<SqliteConnection> OpenSourceConnectionAsync(
        string sqlitePath,
        string? keyMaterial,
        SqliteKeyMode keyMode,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sqlitePath);

        if (!File.Exists(sqlitePath))
        {
            throw new FileNotFoundException("Source SQLite database file was not found.", sqlitePath);
        }

        if (keyMode != SqliteKeyMode.None && string.IsNullOrEmpty(keyMaterial))
        {
            throw new ArgumentException("SQLite key material must be provided for the selected key mode.", nameof(keyMaterial));
        }

        if (keyMaterial is not null && keyMaterial.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("SQLite key material must not contain null characters.", nameof(keyMaterial));
        }

        SqliteConnectionStringBuilder builder = new()
        {
            DataSource = sqlitePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };

        SqliteConnection connection = new(builder.ToString());
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);

            switch (keyMode)
            {
                case SqliteKeyMode.None:
                    break;

                case SqliteKeyMode.DesktopRawKeyBase64:
                {
                    await AssertCipherProviderAsync(connection, ct).ConfigureAwait(false);
                    byte[] keyBytes;
                    try
                    {
                        keyBytes = Convert.FromBase64String(keyMaterial!.Trim());
                    }
                    catch (FormatException)
                    {
                        throw new ArgumentException("Desktop SQLCipher key must be valid Base64.", nameof(keyMaterial));
                    }

                    if (keyBytes.Length == 0)
                    {
                        throw new ArgumentException("Desktop SQLCipher key must not be empty.", nameof(keyMaterial));
                    }

                    try
                    {
                        int rc = SQLitePCL.raw.sqlite3_key(connection.Handle, keyBytes);
                        if (rc != SQLitePCL.raw.SQLITE_OK)
                        {
                            throw new InvalidOperationException($"sqlite3_key failed with SQLite result code {rc}.");
                        }
                    }
                    finally
                    {
                        Array.Clear(keyBytes);
                    }

                    break;
                }

                case SqliteKeyMode.PreDerivedHexKey:
                    await AssertCipherProviderAsync(connection, ct).ConfigureAwait(false);
                    await ApplyPreDerivedHexKeyAsync(connection, keyMaterial!, ct).ConfigureAwait(false);
                    break;

                case SqliteKeyMode.Passphrase:
                    await AssertCipherProviderAsync(connection, ct).ConfigureAwait(false);
                    await ApplyTextPassphraseKeyAsync(connection, keyMaterial!, ct).ConfigureAwait(false);
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(keyMode), keyMode, "Unsupported SQLite key mode.");
            }

            await using (SqliteCommand pragmaFk = connection.CreateCommand())
            {
                pragmaFk.CommandText = "PRAGMA foreign_keys = ON;";
                await pragmaFk.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await using (SqliteCommand probe = connection.CreateCommand())
            {
                probe.CommandText = "SELECT count(*) FROM sqlite_master;";
                await probe.ExecuteScalarAsync(ct).ConfigureAwait(false);
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Runs pre-flight integrity, foreign-key, schema parity, and row-count checks
    /// against the Pencil2 domain model.
    /// </summary>
    public static Task<PreflightCheckResult> InspectAsync(
        string sqlitePath,
        string? passphrase = null,
        CancellationToken ct = default)
    {
        IReadOnlyList<TableSchemaDescriptor> expectedTables = SchemaTopologicalOrder.BuildForPencil2Model();
        return InspectAsync(sqlitePath, passphrase, expectedTables, ct);
    }

    /// <summary>
    /// Runs pre-flight integrity, foreign-key, schema parity, and row-count checks
    /// against <paramref name="expectedTables"/>.
    /// </summary>
    public static Task<PreflightCheckResult> InspectAsync(
        string sqlitePath,
        string? passphrase,
        IReadOnlyList<TableSchemaDescriptor> expectedTables,
        CancellationToken ct = default)
    {
        SqliteKeyMode mode = string.IsNullOrEmpty(passphrase)
            ? SqliteKeyMode.None
            : TryExtractRawHexKey(passphrase, out _)
                ? SqliteKeyMode.PreDerivedHexKey
                : SqliteKeyMode.Passphrase;
        return InspectAsync(sqlitePath, passphrase, mode, expectedTables, ct);
    }

    /// <summary>
    /// Runs pre-flight integrity, foreign-key, schema parity, and row-count checks
    /// against <paramref name="expectedTables"/> using an explicit <see cref="SqliteKeyMode"/>.
    /// </summary>
    public static async Task<PreflightCheckResult> InspectAsync(
        string sqlitePath,
        string? keyMaterial,
        SqliteKeyMode keyMode,
        IReadOnlyList<TableSchemaDescriptor> expectedTables,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sqlitePath);
        ArgumentNullException.ThrowIfNull(expectedTables);

        if (!File.Exists(sqlitePath))
        {
            return new PreflightCheckResult(
                Passed: false,
                IsSqlCipherEncrypted: false,
                IntegrityCheckOutput: string.Empty,
                ForeignKeyViolationCount: 0,
                MissingTables: expectedTables.Select(static t => t.TableName).ToList(),
                ExtraTables: [],
                SourceRowCounts: [],
                Errors: [$"Source SQLite database file was not found: '{sqlitePath}'."]);
        }

        bool isSqlCipherEncrypted = !HasPlaintextSqliteHeader(sqlitePath);
        List<string> errors = [];

        SqliteConnection connection;
        try
        {
            connection = await OpenSourceConnectionAsync(sqlitePath, keyMaterial, keyMode, ct).ConfigureAwait(false);
        }
        catch (SqliteException ex)
        {
            errors.Add(
                $"Failed to open or decrypt source SQLite database (SQLite error {ex.SqliteErrorCode}). " +
                "Verify the database file and key.");
            return new PreflightCheckResult(
                Passed: false,
                IsSqlCipherEncrypted: isSqlCipherEncrypted,
                IntegrityCheckOutput: string.Empty,
                ForeignKeyViolationCount: 0,
                MissingTables: [],
                ExtraTables: [],
                SourceRowCounts: [],
                Errors: errors);
        }
        catch (ArgumentException ex)
        {
            errors.Add(ex.Message);
            return new PreflightCheckResult(
                Passed: false,
                IsSqlCipherEncrypted: isSqlCipherEncrypted,
                IntegrityCheckOutput: string.Empty,
                ForeignKeyViolationCount: 0,
                MissingTables: [],
                ExtraTables: [],
                SourceRowCounts: [],
                Errors: errors);
        }

        await using (connection)
        {
            return await InspectOpenConnectionAsync(connection, isSqlCipherEncrypted, expectedTables, ct)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Runs pre-flight checks against an already-open SQLite connection (inside its active read snapshot
    /// if a transaction is open), avoiding closing and reopening between pre-flight and copy.
    /// </summary>
    public static async Task<PreflightCheckResult> InspectOpenConnectionAsync(
        SqliteConnection connection,
        bool isSqlCipherEncrypted,
        IReadOnlyList<TableSchemaDescriptor> expectedTables,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(expectedTables);

        List<string> errors = [];
        string integrityOutput = await RunIntegrityCheckAsync(connection, ct).ConfigureAwait(false);
        if (!string.Equals(integrityOutput, "ok", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"SQLite PRAGMA integrity_check failed: '{integrityOutput}'.");
        }

        (int fkViolationCount, IReadOnlyList<string> fkTables) =
            await RunForeignKeyCheckAsync(connection, ct).ConfigureAwait(false);
        if (fkViolationCount > 0)
        {
            errors.Add(
                $"SQLite PRAGMA foreign_key_check found {fkViolationCount} violation(s) " +
                $"in table(s): {string.Join(", ", fkTables)}.");
        }

        HashSet<string> actualTables = await ReadActualTablesAsync(connection, ct).ConfigureAwait(false);
        HashSet<string> expectedTableNames = expectedTables
            .Select(static t => t.TableName)
            .ToHashSet(StringComparer.Ordinal);

        List<string> missingTables = expectedTableNames
            .Where(name => !actualTables.Contains(name))
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToList();
        if (missingTables.Count > 0)
        {
            errors.Add(
                $"Source SQLite database is missing {missingTables.Count} expected table(s): " +
                $"{string.Join(", ", missingTables)}.");
        }

        List<string> extraTables = actualTables
            .Where(name => !expectedTableNames.Contains(name))
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToList();
        if (extraTables.Count > 0)
        {
            errors.Add(
                $"Source SQLite database contains {extraTables.Count} unexpected extra table(s): " +
                $"{string.Join(", ", extraTables)}.");
        }

        List<TableRowCount> rowCounts = new(expectedTables.Count);
        foreach (TableSchemaDescriptor table in expectedTables)
        {
            if (!actualTables.Contains(table.TableName))
            {
                continue;
            }

            long count = await CountTableRowsAsync(connection, table.TableName, expectedTableNames, ct)
                .ConfigureAwait(false);
            rowCounts.Add(new TableRowCount(table.TableName, count));
        }

        bool passed = errors.Count == 0
            && string.Equals(integrityOutput, "ok", StringComparison.OrdinalIgnoreCase)
            && fkViolationCount == 0
            && missingTables.Count == 0
            && extraTables.Count == 0;

        return new PreflightCheckResult(
            Passed: passed,
            IsSqlCipherEncrypted: isSqlCipherEncrypted,
            IntegrityCheckOutput: integrityOutput,
            ForeignKeyViolationCount: fkViolationCount,
            MissingTables: missingTables,
            ExtraTables: extraTables,
            SourceRowCounts: rowCounts,
            Errors: errors);
    }

    /// <summary>
    /// Reads SQLite <c>sqlite_sequence</c> high-water marks (if present) so PostgreSQL sequence
    /// resets never reuse historical AUTOINCREMENT IDs that were deleted before migration.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, long>> ReadSequenceHighWaterMarksAsync(
        SqliteConnection connection,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Dictionary<string, long> result = new(StringComparer.Ordinal);

        await using SqliteCommand checkCmd = connection.CreateCommand();
        checkCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'sqlite_sequence';";
        long exists = Convert.ToInt64(await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        if (exists == 0)
        {
            return result;
        }

        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT name, seq FROM sqlite_sequence;";
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(0) && !reader.IsDBNull(1))
            {
                result[reader.GetString(0)] = reader.GetInt64(1);
            }
        }

        return result;
    }

    internal static bool IsFileSqlCipherEncrypted(string sqlitePath) => !HasPlaintextSqliteHeader(sqlitePath);

    private static async Task AssertCipherProviderAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA cipher_version;";
        object? result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        string? version = Convert.ToString(result, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(version))
        {
            throw new InvalidOperationException(
                "SQLCipher passphrase was provided, but SQLCipher is not the active SQLite provider (PRAGMA cipher_version is empty).");
        }
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "SQLite PRAGMA key does not support parameter binding; hex key is strictly hex-validated.")]
    private static async Task ApplyPreDerivedHexKeyAsync(
        SqliteConnection connection,
        string rawHexKey,
        CancellationToken ct)
    {
        string trimmed = rawHexKey.Trim();
        string hexBody = TryExtractRawHexKey(trimmed, out string? extracted)
            ? extracted!
            : trimmed;

        if (hexBody.Length is not (64 or 96) || !hexBody.All(IsAsciiHexDigit))
        {
            throw new ArgumentException(
                "Pre-derived SQLCipher hex key must be 64 or 96 hexadecimal characters (optionally wrapped in x'...').",
                nameof(rawHexKey));
        }

        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"PRAGMA key = \"x'{hexBody}'\";";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "SQLite PRAGMA key does not support parameter binding; passphrase is single-quote escaped.")]
    private static async Task ApplyTextPassphraseKeyAsync(
        SqliteConnection connection,
        string passphrase,
        CancellationToken ct)
    {
        string escaped = passphrase.Replace("'", "''", StringComparison.Ordinal);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"PRAGMA key = '{escaped}';";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static bool IsAsciiHexDigit(char c) =>
        (c >= '0' && c <= '9')
        || (c >= 'a' && c <= 'f')
        || (c >= 'A' && c <= 'F');

    private static bool TryExtractRawHexKey(string passphrase, out string? hexBody)
    {
        hexBody = null;
        if (passphrase.Length < 4)
        {
            return false;
        }

        if ((passphrase[0] != 'x' && passphrase[0] != 'X')
            || passphrase[1] != '\''
            || passphrase[^1] != '\'')
        {
            return false;
        }

        string candidate = passphrase[2..^1];
        if (candidate.Length is not (64 or 96))
        {
            return false;
        }

        foreach (char c in candidate)
        {
            if (!Uri.IsHexDigit(c))
            {
                return false;
            }
        }

        hexBody = candidate;
        return true;
    }

    private static bool HasPlaintextSqliteHeader(string sqlitePath)
    {
        byte[] buffer = new byte[SqliteHeaderMagic.Length];
        using FileStream stream = new(sqlitePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
            if (read == 0)
            {
                return false;
            }

            totalRead += read;
        }

        return buffer.AsSpan().SequenceEqual(SqliteHeaderMagic);
    }

    private static async Task<string> RunIntegrityCheckAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";

        List<string> lines = [];
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            string value = reader.IsDBNull(0)
                ? string.Empty
                : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
            lines.Add(value);
        }

        if (lines.Count == 0)
        {
            return string.Empty;
        }

        if (lines.Count == 1)
        {
            return lines[0];
        }

        StringBuilder builder = new();
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                builder.AppendLine();
            }

            builder.Append(lines[i]);
        }

        return builder.ToString();
    }

    private static async Task<(int Count, IReadOnlyList<string> Tables)> RunForeignKeyCheckAsync(
        SqliteConnection connection,
        CancellationToken ct)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_key_check;";

        int count = 0;
        SortedSet<string> violatingTables = new(StringComparer.Ordinal);
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            count++;
            if (!reader.IsDBNull(0))
            {
                string? tableName = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
                if (!string.IsNullOrWhiteSpace(tableName))
                {
                    violatingTables.Add(tableName);
                }
            }
        }

        return (count, violatingTables.ToList());
    }

    private static async Task<HashSet<string>> ReadActualTablesAsync(
        SqliteConnection connection,
        CancellationToken ct)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT name FROM sqlite_master " +
            "WHERE type = 'table' " +
            "AND name NOT LIKE 'sqlite_%' " +
            "AND name NOT IN ('__EFMigrationsHistory', '__EFMigrationsLock') " +
            "ORDER BY name;";

        HashSet<string> tables = new(StringComparer.Ordinal);
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(0))
            {
                tables.Add(reader.GetString(0));
            }
        }

        return tables;
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Table identifier is validated against EF Core IModel metadata allow-list and quoted via QuoteIdentifier.")]
    private static async Task<long> CountTableRowsAsync(
        SqliteConnection connection,
        string tableName,
        HashSet<string> allowedTables,
        CancellationToken ct)
    {
        if (!allowedTables.Contains(tableName))
        {
            throw new InvalidOperationException($"Table '{tableName}' is not present in the expected EF Core model.");
        }

        string quotedTable = SchemaTopologicalOrder.QuoteIdentifier(tableName);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {quotedTable};";
        object? result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }
}
