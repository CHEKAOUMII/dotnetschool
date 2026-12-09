namespace Pencil2.Migrator;

/// <summary>
/// Specification of a single database table to reconcile between source and target connections.
/// </summary>
public sealed record ReconcileTableSpec(
    string TableName,
    IReadOnlyList<string> OrderedColumns,
    IReadOnlyList<string> PrimaryKeyColumns,
    IReadOnlyDictionary<string, Type> ColumnClrTypes);

/// <summary>
/// Reconciliation result for a single table comparing source and target row counts and canonical SHA-256 digests.
/// </summary>
public sealed record TableReconciliationResult(
    string TableName,
    long SourceRowCount,
    long TargetRowCount,
    string SourceSha256,
    string TargetSha256,
    bool IsMatch,
    string? FirstMismatchDetail);

/// <summary>
/// Aggregate reconciliation report across all checked tables for a migration verification run.
/// </summary>
public sealed record ReconciliationReport(
    bool Is100PercentMatch,
    DateTimeOffset VerifiedAtUtc,
    int TablesChecked,
    int MatchedTables,
    int MismatchedTables,
    long TotalSourceRows,
    long TotalTargetRows,
    IReadOnlyList<TableReconciliationResult> Tables);
