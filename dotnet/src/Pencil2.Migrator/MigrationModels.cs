namespace Pencil2.Migrator;

/// <summary>Keying mode used to unlock a source SQLite/SQLCipher database.</summary>
public enum SqliteKeyMode
{
    /// <summary>Plaintext (unencrypted) SQLite database.</summary>
    None = 0,

    /// <summary>SQLCipher text passphrase passed via <c>PRAGMA key = '...'</c>.</summary>
    Passphrase = 1,

    /// <summary>
    /// Base64-encoded raw binary key passed directly to <c>sqlite3_key(handle, bytes)</c>,
    /// matching the production desktop <c>SqliteConnectionFactory</c> / <c>DatabaseKeyManager</c> key path.
    /// </summary>
    DesktopRawKeyBase64 = 2,

    /// <summary>Pre-derived 64-hex-character SQLCipher raw key passed via <c>PRAGMA key = "x'...'"</c>.</summary>
    PreDerivedHexKey = 3,
}

/// <summary>Describes a single column in a domain table derived from EF Core metadata.</summary>
public sealed record ColumnDescriptor(
    string ColumnName,
    Type ClrType,
    bool IsNullable,
    bool IsIdentityOrAutoIncrement);

/// <summary>Describes a domain table and its foreign-key dependencies.</summary>
public sealed record TableSchemaDescriptor(
    string TableName,
    IReadOnlyList<ColumnDescriptor> Columns,
    IReadOnlyList<string> PrimaryKeyColumns,
    IReadOnlyList<string> ReferencedParentTables,
    bool HasSelfReference);

/// <summary>Row count observed for a source SQLite table.</summary>
public sealed record TableRowCount(
    string TableName,
    long RowCount);

/// <summary>Result of SQLite/SQLCipher pre-flight integrity and schema checks.</summary>
public sealed record PreflightCheckResult(
    bool Passed,
    bool IsSqlCipherEncrypted,
    string IntegrityCheckOutput,
    int ForeignKeyViolationCount,
    IReadOnlyList<string> MissingTables,
    IReadOnlyList<string> ExtraTables,
    IReadOnlyList<TableRowCount> SourceRowCounts,
    IReadOnlyList<string> Errors);

/// <summary>Options controlling a SQLite-to-PostgreSQL migration run.</summary>
public sealed record MigrationOptions(
    string SqlitePath,
    string? SqlitePassphrase,
    string PostgresConnectionString,
    bool DryRun,
    bool TruncateTarget,
    int BatchSize = 500,
    SqliteKeyMode KeyMode = SqliteKeyMode.Passphrase,
    bool ApplyMigrations = false);

/// <summary>Per-table summary emitted by a migration execution.</summary>
public sealed record TableCopySummary(
    string TableName,
    long RowsCopied,
    long? SequenceResetTo);

/// <summary>
/// Outcome of a schema-only PostgreSQL upgrade. The payload is migration IDs and counts;
/// it does not include copied rows or connection settings.
/// </summary>
public sealed record SchemaApplyResult(
    bool Succeeded,
    bool WasDryRun,
    string? ExpectedHeadMigrationId,
    IReadOnlyList<string> AppliedMigrationIds,
    IReadOnlyList<string> PendingMigrationIds,
    IReadOnlyList<string> AppliedThisRunMigrationIds,
    int MigrationsApplied,
    int ChangedObjectCount,
    IReadOnlyList<string> Errors);

/// <summary>Overall outcome of a SQLite-to-PostgreSQL migration execution.</summary>
public sealed record MigrationExecutionResult(
    bool Succeeded,
    bool WasDryRun,
    int TablesCopied,
    long TotalRowsCopied,
    int SequencesSynchronized,
    IReadOnlyList<TableCopySummary> TableSummaries,
    IReadOnlyList<string> Errors,
    ReconciliationReport? Reconciliation = null);
