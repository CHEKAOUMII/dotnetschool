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
    public long TotalSourceRows => Tables.Sum(t => t.SourceRows);
    public long TotalImportedRows => Tables.Sum(t => t.ImportedRows);
    public long TotalRejectedRows => Rejects.Count;
}

/// <summary>
/// Target writer port. Implemented over the encrypted EF target by the data
/// package; the importer itself only reads the plaintext source.
/// Writes must be idempotent (upsert by legacy key) for re-runs.
/// </summary>
public interface IImportTarget
{
    Task BeginTableAsync(string table, IReadOnlyList<string> columns, CancellationToken ct = default);
    Task WriteBatchAsync(string table, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, CancellationToken ct = default);
    Task CompleteTableAsync(string table, CancellationToken ct = default);
    Task CommitAsync(CancellationToken ct = default);
}

/// <summary>F10 Electron DB importer contract.</summary>
public interface IElectronDbImporter
{
    Task<ImportReport> ImportAsync(ImportOptions options, IImportTarget target, CancellationToken ct = default);
}
