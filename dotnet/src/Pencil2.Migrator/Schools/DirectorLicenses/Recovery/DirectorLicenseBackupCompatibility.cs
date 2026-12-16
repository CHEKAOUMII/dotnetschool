using System.Text.RegularExpressions;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Recovery;

/// <summary>
/// Backup target compatibility for director-license generations
/// (contracts §9, verification V19/V31), mirroring
/// <c>deploy/postgresql/scripts/backup.sh</c>: nightly backup includes
/// every registry tenant row in whatever status it carries, and excludes
/// a target only when the independent external ledger proves that exact
/// tenant generation was operationally deleted (or backup-expired).
/// A new generation is never excluded merely because an older generation
/// of the same institution was purged, and a live target with no such
/// proof is always included - if its database is in fact missing, the
/// dump stage fails explicitly instead of the target being skipped.
/// This planner only decides inclusion; it backups and deletes nothing.
/// </summary>
public static class DirectorLicenseBackupCompatibility
{
    /// <summary>Reason code recorded for an included live target.</summary>
    public const string IncludeLiveTargetReason = "include-live-target";

    /// <summary>Reason code recorded for a generation-specific proven purge exclusion.</summary>
    public const string ExcludeProvenPurgedReason = "exclude-proven-purged-generation";

    private static readonly Regex DatabaseNamePattern =
        new("^[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Legacy/default planning with no external ledger consulted: every
    /// row is included, in every registry status. This preserves the
    /// pre-director-license <c>backup.sh</c> behaviour exactly.
    /// </summary>
    public static DirectorLicenseBackupCompatibilityResult Plan(
        IReadOnlyList<DirectorLicenseBackupTenantRow> rows)
    {
        ValidateRows(rows);
        return new DirectorLicenseBackupCompatibilityResult(
            DiscoveryFailed: false,
            Blockers: [],
            Targets: rows
                .Select(row => new DirectorLicenseBackupTargetPlan(
                    row,
                    DirectorLicenseBackupTargetDisposition.Include,
                    IncludeLiveTargetReason))
                .ToArray());
    }

    /// <summary>
    /// Generation-aware planning against the verified external ledger.
    /// A null, gapped, tampered or unauthenticated ledger fails discovery
    /// (the caller must abort and claim no backup coverage) rather than
    /// guessing which targets to skip.
    /// </summary>
    public static DirectorLicenseBackupCompatibilityResult Plan(
        IReadOnlyList<DirectorLicenseBackupTenantRow> rows,
        IReadOnlyList<DirectorLicenseExternalLedgerEntry>? ledgerEntries,
        byte[]? authenticationKey = null)
    {
        ValidateRows(rows);

        DirectorLicenseExternalLedgerVerification verification =
            DirectorLicenseExternalLedger.Verify(ledgerEntries, authenticationKey);
        if (!verification.IsValid)
        {
            return new DirectorLicenseBackupCompatibilityResult(
                DiscoveryFailed: true,
                Blockers: verification.Blockers.ToArray(),
                Targets: []);
        }

        IReadOnlyList<DirectorLicenseExternalLedgerEntry> entries = ledgerEntries!;
        var plans = new List<DirectorLicenseBackupTargetPlan>(rows.Count);
        foreach (DirectorLicenseBackupTenantRow row in rows)
        {
            bool provenPurged = string.Equals(row.Status, "Archived", StringComparison.Ordinal)
                && row.ArchiveGeneration is { } archiveGeneration
                && (string.Equals(row.ArchiveStatus, "OperationallyDeleted", StringComparison.Ordinal)
                    || string.Equals(row.ArchiveStatus, "BackupExpiryVerified", StringComparison.Ordinal))
                && DirectorLicenseExternalLedger.HasProvenPurge(
                    entries, row.TenantId, archiveGeneration, row.AccessGeneration);
            plans.Add(provenPurged
                ? new DirectorLicenseBackupTargetPlan(
                    row,
                    DirectorLicenseBackupTargetDisposition.ExcludeProvenPurgedGeneration,
                    ExcludeProvenPurgedReason)
                : new DirectorLicenseBackupTargetPlan(
                    row,
                    DirectorLicenseBackupTargetDisposition.Include,
                    IncludeLiveTargetReason));
        }

        return new DirectorLicenseBackupCompatibilityResult(
            DiscoveryFailed: false,
            Blockers: [],
            Targets: plans);
    }

    private static void ValidateRows(IReadOnlyList<DirectorLicenseBackupTenantRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var seenTenants = new HashSet<Guid>();
        foreach (DirectorLicenseBackupTenantRow row in rows)
        {
            ArgumentNullException.ThrowIfNull(row);
            if (row.TenantId == Guid.Empty)
            {
                throw new ArgumentException("A backup tenant row requires a non-empty tenant id.", nameof(rows));
            }

            if (string.IsNullOrWhiteSpace(row.DatabaseName)
                || !DatabaseNamePattern.IsMatch(row.DatabaseName))
            {
                throw new ArgumentException(
                    "A backup tenant row requires a plain database name.", nameof(rows));
            }

            if (row.AccessGeneration < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(rows), row.AccessGeneration, "Access generation must be at least 1.");
            }

            if (row.ArchiveGeneration is < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(rows), row.ArchiveGeneration, "Archive generation must be at least 1.");
            }

            if (!seenTenants.Add(row.TenantId))
            {
                throw new ArgumentException(
                    "Duplicate tenant rows cannot be planned for backup; discovery must be unambiguous.",
                    nameof(rows));
            }
        }
    }
}
