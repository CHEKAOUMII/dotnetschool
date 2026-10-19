// Step 2b: provenance on rejects/unmatched values (extends the ImportReject /
// coercion pattern for lookup-bound columns ONLY) + the target-side quarantine
// predicate: a NULL for a NOT NULL lookup-bound column quarantines the row
// (counted, never silent) instead of neutral coercion — §4 empty-is-NULL.
using System.Globalization;

namespace Pencil2.Infrastructure.Importer.LookupResolve;

/// <summary>Original text + suggestion + rule carried on every lookup reject.</summary>
public sealed record LookupProvenance(
    string RawText,
    string? SuggestedCanonical,
    double? Score,
    string Rule);

public static class LookupImportProvenance
{
    /// <summary>
    /// Builds the reject for a quarantined/refused lookup row. Detail always
    /// carries column + raw text + suggestion + score + rule (counts and
    /// checksums alone cannot catch a wrong mapping).
    /// </summary>
    public static ImportReject ToReject(
        string table, string? legacyKey, string column, string reason, LookupProvenance provenance) =>
        new(table, reason, legacyKey, string.Format(
            CultureInfo.InvariantCulture,
            "column={0} raw='{1}' suggested='{2}' score={3} rule={4}",
            column,
            provenance.RawText,
            provenance.SuggestedCanonical ?? string.Empty,
            provenance.Score?.ToString("F3", CultureInfo.InvariantCulture) ?? string.Empty,
            provenance.Rule));

    public static bool IsLookupBoundColumn(string table, string column) =>
        LookupResolveTables.BoundColumns.TryGetValue(table, out IReadOnlyList<BoundColumn>? bounds)
        && bounds.Any(b => string.Equals(b.Column, column, StringComparison.Ordinal));

    /// <summary>
    /// Target-side predicate (called from SqliteImportTarget LOOKUP-COERCION-2B
    /// region): true when any NOT NULL lookup-bound target column reads NULL,
    /// in which case the caller quarantines the row instead of coercing.
    /// </summary>
    public static bool QuarantineRow(
        string table,
        IReadOnlyList<string> targetColumns,
        IReadOnlyDictionary<string, object?> row,
        IReadOnlyDictionary<string, string> notNullDefaults,
        IReadOnlyDictionary<string, string> sourceByTarget)
    {
        if (!LookupResolveTables.BoundColumns.TryGetValue(table, out IReadOnlyList<BoundColumn>? bounds))
        {
            return false;
        }

        var targets = new HashSet<string>(targetColumns, StringComparer.Ordinal);
        foreach (BoundColumn bound in bounds)
        {
            if (!targets.Contains(bound.Column) || !notNullDefaults.ContainsKey(bound.Column))
            {
                continue;
            }

            string source = sourceByTarget.TryGetValue(bound.Column, out string? mapped) ? mapped : bound.Column;
            if (!row.TryGetValue(source, out object? value) || value is null)
            {
                return true;
            }
        }

        return false;
    }
}
