namespace Pencil2.Infrastructure.Importer;

/// <summary>Options for a single Electron import run (F10).</summary>
public sealed record ImportOptions
{
    /// <summary>Path to the source Electron DB file. Opened read-only, never mutated.</summary>
    public required string SourceDbPath { get; init; }

    /// <summary>Minimum expected <c>schema_migrations</c> version in the source.</summary>
    public required int ExpectedSchemaVersion { get; init; }

    /// <summary>When true, validate + count only; no rows are written.</summary>
    public bool DryRun { get; init; }

    /// <summary>Rows per target write batch.</summary>
    public int BatchSize { get; init; } = 500;

    /// <summary>Directory for <c>import-report.json</c> / <c>import-report.md</c>.</summary>
    public string? ReportDirectory { get; init; }
}

/// <summary>A source row rejected during import (never guessed, always reported).</summary>
public sealed record ImportReject(string Table, string Reason, string? LegacyKey, string? Detail);

/// <summary>Per-table outcome of an import run.</summary>
public sealed record TableImportResult(
    string Table, long SourceRows, long ImportedRows, long RejectedRows, ulong Checksum);

/// <summary>Full outcome of an import run, serialized to the report files.</summary>
public sealed record ImportReport(
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FinishedAtUtc,
    string SourceDbPath,
    int SourceSchemaVersion,
    bool DryRun,
    IReadOnlyList<TableImportResult> Tables,
    IReadOnlyList<ImportReject> Rejects)
{
    public IReadOnlyList<string> PostCommitWarnings { get; init; } = [];
    public long TotalSourceRows => Tables.Sum(t => t.SourceRows);
    public long TotalImportedRows => Tables.Sum(t => t.ImportedRows);
    public long TotalRejectedRows => Rejects.Count;
}

/// <summary>How the target stores a source column (drives import-time normalization).</summary>
public enum ImportColumnKind
{
    None,
    Timestamp,
    Date,
}

/// <summary>
/// Outcome of one batch write. Rejected rows are counted and reported instead of
/// aborting the whole import (H23).
/// </summary>
public sealed record ImportBatchResult(long WrittenRows, IReadOnlyList<ImportReject> Rejects)
{
    /// <summary>
    /// Row keys that were quarantined on an earlier attempt and are now written
    /// (the section backfill recovery, C3d): the importer drops their provisional
    /// quarantine rejects so the final counts match the database.
    /// </summary>
    public IReadOnlyList<string> RecoveredRowKeys { get; init; } = [];
}

/// <summary>
/// Target writer port. Implemented over the encrypted EF target by the data
/// package; the importer itself only reads the plaintext source.
/// Writes must be idempotent (upsert by legacy key) for re-runs.
/// </summary>
public interface IImportTarget
{
    Task BeginTableAsync(string table, IReadOnlyList<string> columns, CancellationToken ct = default);
    Task<ImportBatchResult> WriteBatchAsync(
        string table, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, CancellationToken ct = default);

    /// <summary>
    /// Task 20: unresolved-reference rows are written on the target's connection
    /// and transaction, so they commit or roll back with the imported rows.
    /// </summary>
    Task WriteUnresolvedAsync(
        IReadOnlyList<LookupResolve.UnresolvedReferenceRow> rows, CancellationToken ct = default);
    Task CompleteTableAsync(string table, CancellationToken ct = default);
    Task CommitAsync(CancellationToken ct = default);

    /// <summary>
    /// Rolls back an in-flight write transaction. Called by the importer on every
    /// failure path so a failed run never leaves a RESERVED lock behind (H20).
    /// </summary>
    Task RollbackAsync(CancellationToken ct = default);

    /// <summary>
    /// Kinds of the source columns for this table, derived from the target EF model
    /// (H12: every DateTime/DateOnly column, not a hand-written allow-list).
    /// </summary>
    Task<IReadOnlyDictionary<string, ImportColumnKind>> GetColumnKindsAsync(
        string sourceTable,
        IReadOnlyList<string> columns,
        CancellationToken ct = default)
    {
        var kinds = new Dictionary<string, ImportColumnKind>(StringComparer.Ordinal);
        foreach (string column in columns)
        {
            kinds[column] = ImportTables.IsTimestampColumn(sourceTable, column)
                ? ImportColumnKind.Timestamp
                : ImportColumnKind.None;
        }

        return Task.FromResult<IReadOnlyDictionary<string, ImportColumnKind>>(kinds);
    }
}

/// <summary>F10 Electron DB importer contract.</summary>
public interface IElectronDbImporter
{
    Task<ImportReport> ImportAsync(ImportOptions options, IImportTarget target, CancellationToken ct = default);

    /// <summary>
    /// Runs the import against a target created and owned by the importer. The
    /// target is resolved from the service provider and disposed with the run,
    /// so a transient target never lives in the root container.
    /// </summary>
    Task<ImportReport> ImportAsync(ImportOptions options, CancellationToken ct = default);
}
