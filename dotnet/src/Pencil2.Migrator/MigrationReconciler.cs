using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Pencil2.Migrator;

/// <summary>
/// Deterministic cross-engine database reconciler comparing row counts and canonical SHA-256 digests
/// across any pair of open <see cref="DbConnection"/> instances (SQLite or PostgreSQL).
/// </summary>
public sealed partial class MigrationReconciler
{
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new <see cref="MigrationReconciler"/> using <see cref="TimeProvider.System"/>.
    /// </summary>
    public MigrationReconciler()
        : this(TimeProvider.System)
    {
    }

    /// <summary>
    /// Initializes a new <see cref="MigrationReconciler"/> with the specified <see cref="TimeProvider"/>.
    /// </summary>
    public MigrationReconciler(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Reconciles every table in <paramref name="tables"/> between <paramref name="sourceConnection"/>
    /// and <paramref name="targetConnection"/> using pinned read-only transactions when no ambient
    /// transactions are provided, returning a deterministic verification report.
    /// </summary>
    public Task<ReconciliationReport> ReconcileAsync(
        DbConnection sourceConnection,
        DbConnection targetConnection,
        IReadOnlyList<ReconcileTableSpec> tables,
        CancellationToken ct = default) =>
        ReconcileAsync(sourceConnection, targetConnection, tables, sourceTransaction: null, targetTransaction: null, ct);

    /// <summary>
    /// Reconciles every table in <paramref name="tables"/> within explicit transactions (for example,
    /// inside an active migration transaction before commit or dry-run rollback) so every table count,
    /// hash, and diagnostic read observes a single consistent snapshot.
    /// </summary>
    public async Task<ReconciliationReport> ReconcileAsync(
        DbConnection sourceConnection,
        DbConnection targetConnection,
        IReadOnlyList<ReconcileTableSpec> tables,
        DbTransaction? sourceTransaction,
        DbTransaction? targetTransaction,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sourceConnection);
        ArgumentNullException.ThrowIfNull(targetConnection);
        ArgumentNullException.ThrowIfNull(tables);

        EnsureOpenConnection(sourceConnection, nameof(sourceConnection));
        EnsureOpenConnection(targetConnection, nameof(targetConnection));

        bool sourceIsPostgres = IsPostgresConnection(sourceConnection);
        bool targetIsPostgres = IsPostgresConnection(targetConnection);

        ValidatedTablePlan[] plans = ValidateAndBuildPlans(tables, sourceIsPostgres, targetIsPostgres);

        DbTransaction? ownedSourceTx = null;
        DbTransaction? ownedTargetTx = null;
        try
        {
            if (sourceTransaction is null)
            {
                ownedSourceTx = sourceIsPostgres
                    ? await sourceConnection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct).ConfigureAwait(false)
                    : await sourceConnection.BeginTransactionAsync(ct).ConfigureAwait(false);
                if (sourceIsPostgres)
                {
                    await ExecuteNoOpReadOnlyGuardAsync(sourceConnection, ownedSourceTx, ct).ConfigureAwait(false);
                }
            }

            if (targetTransaction is null)
            {
                ownedTargetTx = targetIsPostgres
                    ? await targetConnection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct).ConfigureAwait(false)
                    : await targetConnection.BeginTransactionAsync(ct).ConfigureAwait(false);
                if (targetIsPostgres)
                {
                    await ExecuteNoOpReadOnlyGuardAsync(targetConnection, ownedTargetTx, ct).ConfigureAwait(false);
                }
            }

            DbTransaction? activeSourceTx = sourceTransaction ?? ownedSourceTx;
            DbTransaction? activeTargetTx = targetTransaction ?? ownedTargetTx;

            List<TableReconciliationResult> results = new List<TableReconciliationResult>(plans.Length);
            int matchedTables = 0;
            int mismatchedTables = 0;
            long totalSourceRows = 0;
            long totalTargetRows = 0;

            foreach (ValidatedTablePlan plan in plans)
            {
                ct.ThrowIfCancellationRequested();

                TableReconciliationResult result = await ReconcileTableAsync(
                    sourceConnection,
                    activeSourceTx,
                    targetConnection,
                    activeTargetTx,
                    plan,
                    ct).ConfigureAwait(false);

                results.Add(result);
                totalSourceRows += result.SourceRowCount;
                totalTargetRows += result.TargetRowCount;

                if (result.IsMatch)
                {
                    matchedTables++;
                }
                else
                {
                    mismatchedTables++;
                }
            }

            bool is100PercentMatch = mismatchedTables == 0 && results.Count == tables.Count;

            return new ReconciliationReport(
                Is100PercentMatch: is100PercentMatch,
                VerifiedAtUtc: _timeProvider.GetUtcNow(),
                TablesChecked: results.Count,
                MatchedTables: matchedTables,
                MismatchedTables: mismatchedTables,
                TotalSourceRows: totalSourceRows,
                TotalTargetRows: totalTargetRows,
                Tables: results);
        }
        finally
        {
            if (ownedTargetTx is not null)
            {
                await ownedTargetTx.DisposeAsync().ConfigureAwait(false);
            }

            if (ownedSourceTx is not null)
            {
                await ownedSourceTx.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static bool IsPostgresConnection(DbConnection connection) =>
        connection.GetType().FullName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

    private static async Task ExecuteNoOpReadOnlyGuardAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken ct)
    {
        await using DbCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SET TRANSACTION READ ONLY;";
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<TableReconciliationResult> ReconcileTableAsync(
        DbConnection sourceConnection,
        DbTransaction? sourceTransaction,
        DbConnection targetConnection,
        DbTransaction? targetTransaction,
        ValidatedTablePlan plan,
        CancellationToken ct)
    {
        long sourceCount = await QueryRowCountAsync(sourceConnection, sourceTransaction, plan.SourceCountSql, ct).ConfigureAwait(false);
        long targetCount = await QueryRowCountAsync(targetConnection, targetTransaction, plan.TargetCountSql, ct).ConfigureAwait(false);

        string sourceSha256 = await ComputeTableHashAsync(sourceConnection, sourceTransaction, plan.SourceSelectOrderedSql, plan, ct).ConfigureAwait(false);
        string targetSha256 = await ComputeTableHashAsync(targetConnection, targetTransaction, plan.TargetSelectOrderedSql, plan, ct).ConfigureAwait(false);

        bool countsMatch = sourceCount == targetCount;
        bool hashesMatch = string.Equals(sourceSha256, targetSha256, StringComparison.Ordinal);

        if (countsMatch && hashesMatch)
        {
            return new TableReconciliationResult(
                TableName: plan.Spec.TableName,
                SourceRowCount: sourceCount,
                TargetRowCount: targetCount,
                SourceSha256: sourceSha256,
                TargetSha256: targetSha256,
                IsMatch: true,
                FirstMismatchDetail: null);
        }

        string mismatchDetail = !countsMatch
            ? $"Row count mismatch in table '{plan.Spec.TableName}': source={sourceCount}, target={targetCount}."
            : await FindFirstMismatchDetailAsync(sourceConnection, sourceTransaction, targetConnection, targetTransaction, plan, ct).ConfigureAwait(false);

        return new TableReconciliationResult(
            TableName: plan.Spec.TableName,
            SourceRowCount: sourceCount,
            TargetRowCount: targetCount,
            SourceSha256: sourceSha256,
            TargetSha256: targetSha256,
            IsMatch: false,
            FirstMismatchDetail: mismatchDetail);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "SQL text is built exclusively from double-quoted identifiers validated against ^[A-Za-z_][A-Za-z0-9_]*$.")]
    private static async Task<long> QueryRowCountAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string countSql,
        CancellationToken ct)
    {
        await using DbCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = countSql;

        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (scalar is null || scalar is DBNull)
        {
            throw new InvalidOperationException("COUNT(*) query returned null.");
        }

        return Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "SQL text is built exclusively from double-quoted identifiers validated against ^[A-Za-z_][A-Za-z0-9_]*$.")]
    private static async Task<string> ComputeTableHashAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string selectSql,
        ValidatedTablePlan plan,
        CancellationToken ct)
    {
        await using DbCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = selectSql;

        await using DbDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        using StreamingIncrementalTableHash hasher = new StreamingIncrementalTableHash();

        int columnCount = plan.OrderedColumnTypes.Length;
        string[] canonicalRow = new string[columnCount];

        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            for (int i = 0; i < columnCount; i++)
            {
                object? rawValue = await reader.IsDBNullAsync(i, ct).ConfigureAwait(false)
                    ? DBNull.Value
                    : reader.GetValue(i);
                canonicalRow[i] = CanonicalRowHasher.FormatCell(rawValue, plan.OrderedColumnTypes[i]);
            }

            hasher.AppendRow(canonicalRow);
        }

        return hasher.FinishHex();
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "SQL text is built exclusively from double-quoted identifiers validated against ^[A-Za-z_][A-Za-z0-9_]*$.")]
    private static async Task<string> FindFirstMismatchDetailAsync(
        DbConnection sourceConnection,
        DbTransaction? sourceTransaction,
        DbConnection targetConnection,
        DbTransaction? targetTransaction,
        ValidatedTablePlan plan,
        CancellationToken ct)
    {
        await using DbCommand sourceCommand = sourceConnection.CreateCommand();
        sourceCommand.Transaction = sourceTransaction;
        sourceCommand.CommandText = plan.SourceDiagnosticSelectSql;

        await using DbCommand targetCommand = targetConnection.CreateCommand();
        targetCommand.Transaction = targetTransaction;
        targetCommand.CommandText = plan.TargetDiagnosticSelectSql;

        await using DbDataReader sourceReader = await sourceCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await using DbDataReader targetReader = await targetCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);

        int pkCount = plan.PrimaryKeyTypes.Length;
        int columnCount = plan.OrderedColumnTypes.Length;
        long rowIndex = 0;

        while (await sourceReader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!await targetReader.ReadAsync(ct).ConfigureAwait(false))
            {
                return $"Row count drifted during verification for table '{plan.Spec.TableName}' at row index {rowIndex}.";
            }

            string? pkDifference = await CheckPrimaryKeyDifferenceAsync(
                sourceReader,
                targetReader,
                plan,
                rowIndex,
                ct).ConfigureAwait(false);
            if (pkDifference is not null)
            {
                return pkDifference;
            }

            string pkSummary = await ReadPrimaryKeySummaryAsync(
                sourceReader,
                plan.Spec.PrimaryKeyColumns,
                ct).ConfigureAwait(false);

            for (int i = 0; i < columnCount; i++)
            {
                int ordinal = pkCount + i;
                object? srcRaw = await sourceReader.IsDBNullAsync(ordinal, ct).ConfigureAwait(false)
                    ? DBNull.Value
                    : sourceReader.GetValue(ordinal);
                object? tgtRaw = await targetReader.IsDBNullAsync(ordinal, ct).ConfigureAwait(false)
                    ? DBNull.Value
                    : targetReader.GetValue(ordinal);

                Type clrType = plan.OrderedColumnTypes[i];
                string srcCanonical = CanonicalRowHasher.FormatCell(srcRaw, clrType);
                string tgtCanonical = CanonicalRowHasher.FormatCell(tgtRaw, clrType);

                if (!string.Equals(srcCanonical, tgtCanonical, StringComparison.Ordinal))
                {
                    return $"First mismatch in table '{plan.Spec.TableName}' at PK ({pkSummary}), column '{plan.Spec.OrderedColumns[i]}'.";
                }
            }

            rowIndex++;
        }

        if (await targetReader.ReadAsync(ct).ConfigureAwait(false))
        {
            return $"Row count drifted during verification for table '{plan.Spec.TableName}' at row index {rowIndex}.";
        }

        return $"SHA-256 mismatch detected in table '{plan.Spec.TableName}', but lockstep re-read found identical rows (possible concurrent write).";
    }

    private static async Task<string?> CheckPrimaryKeyDifferenceAsync(
        DbDataReader sourceReader,
        DbDataReader targetReader,
        ValidatedTablePlan plan,
        long rowIndex,
        CancellationToken ct)
    {
        for (int p = 0; p < plan.PrimaryKeyTypes.Length; p++)
        {
            object? srcRaw = await sourceReader.IsDBNullAsync(p, ct).ConfigureAwait(false)
                ? DBNull.Value
                : sourceReader.GetValue(p);
            object? tgtRaw = await targetReader.IsDBNullAsync(p, ct).ConfigureAwait(false)
                ? DBNull.Value
                : targetReader.GetValue(p);

            string srcPk = CanonicalRowHasher.FormatCell(srcRaw, plan.PrimaryKeyTypes[p]);
            string tgtPk = CanonicalRowHasher.FormatCell(tgtRaw, plan.PrimaryKeyTypes[p]);

            if (!string.Equals(srcPk, tgtPk, StringComparison.Ordinal))
            {
                string srcSummary = await ReadPrimaryKeySummaryAsync(sourceReader, plan.Spec.PrimaryKeyColumns, ct).ConfigureAwait(false);
                string tgtSummary = await ReadPrimaryKeySummaryAsync(targetReader, plan.Spec.PrimaryKeyColumns, ct).ConfigureAwait(false);
                return $"First mismatch in table '{plan.Spec.TableName}' at row {rowIndex}: primary key differs (source PK: {srcSummary}, target PK: {tgtSummary}).";
            }
        }

        return null;
    }

    private static async Task<string> ReadPrimaryKeySummaryAsync(
        DbDataReader reader,
        IReadOnlyList<string> primaryKeyColumns,
        CancellationToken ct)
    {
        string[] parts = new string[primaryKeyColumns.Count];
        for (int p = 0; p < primaryKeyColumns.Count; p++)
        {
            string formattedValue = await reader.IsDBNullAsync(p, ct).ConfigureAwait(false)
                ? "NULL"
                : FormatPkDisplayValue(reader.GetValue(p));
            parts[p] = $"{primaryKeyColumns[p]}={formattedValue}";
        }

        return string.Join(", ", parts);
    }

    private static string FormatPkDisplayValue(object value)
    {
        return value switch
        {
            sbyte or byte or short or ushort or int or uint or long or ulong =>
                Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
            byte[] bytes =>
                $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))[..12]}",
            _ =>
                $"sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)))[..12]}"
        };
    }

    private static void EnsureOpenConnection(DbConnection connection, string paramName)
    {
        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException($"Connection '{paramName}' must be open before calling ReconcileAsync.");
        }
    }

    private static ValidatedTablePlan[] ValidateAndBuildPlans(
        IReadOnlyList<ReconcileTableSpec> tables,
        bool sourceIsPostgres,
        bool targetIsPostgres)
    {
        ValidatedTablePlan[] plans = new ValidatedTablePlan[tables.Count];

        for (int t = 0; t < tables.Count; t++)
        {
            ReconcileTableSpec spec = tables[t]
                ?? throw new ArgumentException($"Table specification at index {t} cannot be null.", nameof(tables));

            string quotedTable = QuoteIdentifier(spec.TableName, nameof(tables));
            string sourceTableRef = sourceIsPostgres ? $"public.{quotedTable}" : quotedTable;
            string targetTableRef = targetIsPostgres ? $"public.{quotedTable}" : quotedTable;

            if (spec.OrderedColumns is null || spec.OrderedColumns.Count == 0)
            {
                throw new ArgumentException($"Table '{spec.TableName}' must specify at least one ordered column.", nameof(tables));
            }

            if (spec.PrimaryKeyColumns is null || spec.PrimaryKeyColumns.Count == 0)
            {
                throw new ArgumentException($"Table '{spec.TableName}' must specify at least one primary key column.", nameof(tables));
            }

            if (spec.ColumnClrTypes is null)
            {
                throw new ArgumentException($"Table '{spec.TableName}' must provide ColumnClrTypes.", nameof(tables));
            }

            string[] quotedColumns = new string[spec.OrderedColumns.Count];
            Type[] columnTypes = new Type[spec.OrderedColumns.Count];

            for (int c = 0; c < spec.OrderedColumns.Count; c++)
            {
                string col = spec.OrderedColumns[c];
                quotedColumns[c] = QuoteIdentifier(col, nameof(tables));

                if (!spec.ColumnClrTypes.TryGetValue(col, out Type? clrType) || clrType is null)
                {
                    throw new ArgumentException(
                        $"Missing CLR type mapping for column '{col}' in table '{spec.TableName}'.",
                        nameof(tables));
                }

                columnTypes[c] = clrType;
            }

            string[] quotedPks = new string[spec.PrimaryKeyColumns.Count];
            string[] sourceOrderByClauses = new string[spec.PrimaryKeyColumns.Count];
            string[] targetOrderByClauses = new string[spec.PrimaryKeyColumns.Count];
            Type[] pkTypes = new Type[spec.PrimaryKeyColumns.Count];

            for (int p = 0; p < spec.PrimaryKeyColumns.Count; p++)
            {
                string pk = spec.PrimaryKeyColumns[p];
                string quotedPk = QuoteIdentifier(pk, nameof(tables));
                quotedPks[p] = quotedPk;
                Type pkType = spec.ColumnClrTypes.TryGetValue(pk, out Type? resolvedType) && resolvedType is not null
                    ? resolvedType
                    : typeof(string);
                pkTypes[p] = pkType;

                bool isTextPk = Nullable.GetUnderlyingType(pkType) is null && pkType == typeof(string);
                sourceOrderByClauses[p] = isTextPk
                    ? (sourceIsPostgres ? $"{quotedPk} COLLATE \"C\" ASC" : $"{quotedPk} COLLATE BINARY ASC")
                    : $"{quotedPk} ASC";
                targetOrderByClauses[p] = isTextPk
                    ? (targetIsPostgres ? $"{quotedPk} COLLATE \"C\" ASC" : $"{quotedPk} COLLATE BINARY ASC")
                    : $"{quotedPk} ASC";
            }

            string sourceOrderBySql = string.Join(", ", sourceOrderByClauses);
            string targetOrderBySql = string.Join(", ", targetOrderByClauses);
            string selectColumnsSql = string.Join(", ", quotedColumns);
            string diagnosticSelectColumnsSql = string.Concat(
                string.Join(", ", quotedPks),
                ", ",
                selectColumnsSql);

            plans[t] = new ValidatedTablePlan(
                Spec: spec,
                OrderedColumnTypes: columnTypes,
                PrimaryKeyTypes: pkTypes,
                SourceCountSql: $"SELECT COUNT(*) FROM {sourceTableRef}",
                TargetCountSql: $"SELECT COUNT(*) FROM {targetTableRef}",
                SourceSelectOrderedSql: $"SELECT {selectColumnsSql} FROM {sourceTableRef} ORDER BY {sourceOrderBySql}",
                TargetSelectOrderedSql: $"SELECT {selectColumnsSql} FROM {targetTableRef} ORDER BY {targetOrderBySql}",
                SourceDiagnosticSelectSql: $"SELECT {diagnosticSelectColumnsSql} FROM {sourceTableRef} ORDER BY {sourceOrderBySql}",
                TargetDiagnosticSelectSql: $"SELECT {diagnosticSelectColumnsSql} FROM {targetTableRef} ORDER BY {targetOrderBySql}");
        }

        return plans;
    }

    private static string QuoteIdentifier(string identifier, string paramName)
    {
        if (string.IsNullOrWhiteSpace(identifier) || !ValidIdentifierRegex().IsMatch(identifier))
        {
            throw new ArgumentException(
                $"Invalid SQL identifier '{identifier}'. Identifiers must match ^[A-Za-z_][A-Za-z0-9_]*$.",
                paramName);
        }

        return $"\"{identifier}\"";
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidIdentifierRegex();

    private sealed record ValidatedTablePlan(
        ReconcileTableSpec Spec,
        Type[] OrderedColumnTypes,
        Type[] PrimaryKeyTypes,
        string SourceCountSql,
        string TargetCountSql,
        string SourceSelectOrderedSql,
        string TargetSelectOrderedSql,
        string SourceDiagnosticSelectSql,
        string TargetDiagnosticSelectSql);
}
