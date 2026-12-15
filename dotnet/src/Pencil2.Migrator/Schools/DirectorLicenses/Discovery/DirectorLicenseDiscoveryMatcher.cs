using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Discovery;

/// <summary>
/// Pure, in-memory 17A matching simulation over typed legacy snapshots
/// (spec appendix 11, verification V21/V24): a director in two institutions,
/// an institution without a director, an institutional (tenant-named) balance,
/// multiple directors, and missing or conflicting dates. The matcher writes
/// nothing and never guesses ownership of an unresolved balance.
/// </summary>
public static class DirectorLicenseDiscoveryMatcher
{
    private static readonly HashSet<string> StatesRequiringPeriod = new(StringComparer.OrdinalIgnoreCase)
    {
        "Active", "Grace", "ReadOnly", "Expired",
    };

    /// <summary>
    /// Classifies every institution exactly once, in input order, and stamps
    /// the report with a deterministic fingerprint of the snapshot.
    /// </summary>
    /// <param name="institutions">Typed legacy snapshots, synthetic or read from PostgreSQL.</param>
    /// <returns>The classified report; <c>ClassifiedCount</c> equals the input count.</returns>
    public static DirectorLicenseDiscoveryReport Match(
        IReadOnlyList<DirectorLicenseLegacyInstitution> institutions)
    {
        ArgumentNullException.ThrowIfNull(institutions);
        foreach (DirectorLicenseLegacyInstitution institution in institutions)
        {
            ArgumentNullException.ThrowIfNull(institution);
            if (institution.TenantId == Guid.Empty)
            {
                throw new ArgumentException("A legacy institution snapshot requires a non-empty tenant id.", nameof(institutions));
            }

            if (institution.LedgerEntryCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(institutions), institution.LedgerEntryCount, "Ledger entry count cannot be negative.");
            }

            foreach (DirectorLicenseLegacyDirector? director in institution.Directors)
            {
                ArgumentNullException.ThrowIfNull(director);
            }
        }

        HashSet<Guid> duplicatedTenantIds = institutions
            .GroupBy(static institution => institution.TenantId)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .ToHashSet();

        Dictionary<string, HashSet<Guid>> tenantsByFingerprint = new(StringComparer.OrdinalIgnoreCase);
        foreach (DirectorLicenseLegacyInstitution institution in institutions)
        {
            foreach (string fingerprint in institution.Directors
                         .Select(static director => NormalizeFingerprint(director.Fingerprint))
                         .Where(static fingerprint => fingerprint is not null)
                         .Select(static fingerprint => fingerprint!))
            {
                if (!tenantsByFingerprint.TryGetValue(fingerprint, out HashSet<Guid>? tenants))
                {
                    tenants = [];
                    tenantsByFingerprint[fingerprint] = tenants;
                }

                tenants.Add(institution.TenantId);
            }
        }

        HashSet<string> sharedFingerprints = tenantsByFingerprint
            .Where(static pair => pair.Value.Count > 1)
            .Select(static pair => pair.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var classified = new List<DirectorLicenseDiscoveryInstitution>(institutions.Count);
        foreach (DirectorLicenseLegacyInstitution institution in institutions)
        {
            classified.Add(Classify(institution, duplicatedTenantIds.Contains(institution.TenantId), sharedFingerprints));
        }

        return new DirectorLicenseDiscoveryReport(SnapshotFingerprint.Compute(institutions), classified);
    }

    private static DirectorLicenseDiscoveryInstitution Classify(
        DirectorLicenseLegacyInstitution institution,
        bool duplicatedTenantRow,
        HashSet<string> sharedFingerprints)
    {
        var conflicts = new List<string>();
        var notes = new List<string>();
        IReadOnlyList<DirectorLicenseLegacyDirector> directors = institution.Directors;
        int directorCount = directors.Count;
        int disabledDirectorCount = directors.Count(static director => director.Disabled);
        bool observationProvided = institution.DirectorObservationProvided;

        if (duplicatedTenantRow)
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.DuplicateTenantRow);
        }

        if (!observationProvided)
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.DirectorObservationMissing);
        }
        else if (directorCount == 0)
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.NoDirector);
        }

        if (directorCount > 1)
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.MultipleDirectors);
        }

        bool identityUnproven = observationProvided
            && directors.Any(static director => NormalizeFingerprint(director.Fingerprint) is null);
        if (identityUnproven)
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.DirectorIdentityUnproven);
        }

        bool sharedDirector = directors
            .Select(static director => NormalizeFingerprint(director.Fingerprint))
            .Any(fingerprint => fingerprint is not null && sharedFingerprints.Contains(fingerprint));
        if (sharedDirector)
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.DirectorInMultipleInstitutions);
        }

        if (disabledDirectorCount > 0)
        {
            notes.Add(DirectorLicenseDiscoveryNotes.DisabledDirectorPreserved);
        }

        if (string.Equals(institution.TenantStatus?.Trim(), "Suspended", StringComparison.OrdinalIgnoreCase))
        {
            notes.Add(DirectorLicenseDiscoveryNotes.SuspendedTenantPreserved);
        }

        DateTimeOffset? start = institution.PeriodStartUtc;
        DateTimeOffset? end = institution.PeriodEndUtc;
        bool hasDatedBalance = start is not null && end is not null;
        DirectorLicenseBalanceSource balanceSource = hasDatedBalance
            ? DirectorLicenseBalanceSource.InstitutionalSubscription
            : institution.LedgerEntryCount > 0
                ? DirectorLicenseBalanceSource.LedgerOnly
                : DirectorLicenseBalanceSource.None;

        bool dateConflict = false;
        if ((start is null) != (end is null))
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.ConflictingDates);
            dateConflict = true;
        }

        bool stateRequiresPeriod = institution.SubscriptionState is not null
            && StatesRequiringPeriod.Contains(institution.SubscriptionState.Trim());
        if (stateRequiresPeriod && !hasDatedBalance)
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.MissingPeriodDates);
            dateConflict = true;
        }

        if (string.Equals(institution.SubscriptionState?.Trim(), "Grace", StringComparison.OrdinalIgnoreCase)
            && institution.GraceEndUtc is null)
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.MissingPeriodDates);
            dateConflict = true;
        }

        if (start is not null && end is not null && end.Value <= start.Value)
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.ConflictingDates);
            dateConflict = true;
        }

        if (institution.GraceEndUtc is not null
            && (end is null || institution.GraceEndUtc.Value <= end.Value))
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.ConflictingDates);
            dateConflict = true;
        }

        if (institution.RetentionEndUtc is not null
            && start is not null
            && institution.RetentionEndUtc.Value < start.Value)
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.ConflictingDates);
            dateConflict = true;
        }

        if (hasDatedBalance
            && institution.LedgerLatestPeriodStartUtc is not null
            && institution.LedgerLatestPeriodEndUtc is not null
            && (institution.LedgerLatestPeriodStartUtc.Value != start!.Value
                || institution.LedgerLatestPeriodEndUtc.Value != end!.Value))
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.LedgerPeriodMismatch);
            dateConflict = true;
        }

        if (balanceSource == DirectorLicenseBalanceSource.LedgerOnly)
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.LedgerWithoutContract);
        }

        bool soleProvenDirector = observationProvided
            && directorCount == 1
            && !identityUnproven
            && !sharedDirector;
        if (hasDatedBalance && !soleProvenDirector && observationProvided)
        {
            conflicts.Add(DirectorLicenseDiscoveryConflicts.InstitutionalBalanceWithoutProvenOwner);
        }

        List<string> distinctConflicts = conflicts.Distinct(StringComparer.Ordinal).ToList();

        (DirectorLicenseMatchState state, DirectorLicenseTreatmentDestination destination) =
            (duplicatedTenantRow, dateConflict, !observationProvided, sharedDirector,
             balanceSource, directorCount, identityUnproven, hasDatedBalance) switch
        {
            (true, _, _, _, _, _, _, _) =>
                (DirectorLicenseMatchState.NeedsManualReview, DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion),
            (_, true, _, _, _, _, _, _) =>
                (DirectorLicenseMatchState.ConflictingDates, DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion),
            (_, _, true, _, _, _, _, _) =>
                (DirectorLicenseMatchState.NeedsManualReview, DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion),
            (_, _, _, true, _, _, _, _) =>
                (DirectorLicenseMatchState.DirectorInMultipleInstitutions,
                 hasDatedBalance
                     ? DirectorLicenseTreatmentDestination.PreserveInstitutionalBalancePendingOwnership
                     : DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion),
            (_, _, _, _, DirectorLicenseBalanceSource.LedgerOnly, _, _, _) =>
                (DirectorLicenseMatchState.LedgerWithoutContract, DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion),
            (_, _, _, _, _, 0, _, true) =>
                (DirectorLicenseMatchState.InstitutionalBalanceNoDirector, DirectorLicenseTreatmentDestination.PreserveInstitutionalBalancePendingOwnership),
            (_, _, _, _, _, 0, _, _) =>
                (DirectorLicenseMatchState.NoDirector, DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion),
            (_, _, _, _, _, > 1, _, true) =>
                (DirectorLicenseMatchState.MultipleDirectors, DirectorLicenseTreatmentDestination.PreserveInstitutionalBalancePendingOwnership),
            (_, _, _, _, _, > 1, _, _) =>
                (DirectorLicenseMatchState.MultipleDirectors, DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion),
            (_, _, _, _, _, 1, true, _) =>
                (DirectorLicenseMatchState.DirectorIdentityUnproven, DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion),
            (_, _, _, _, _, 1, _, true) =>
                (DirectorLicenseMatchState.ReadySingleDirector, DirectorLicenseTreatmentDestination.LinkDirectorAndPreserveBalance),
            (_, _, _, _, _, 1, _, _) =>
                (DirectorLicenseMatchState.SingleDirectorNoLegacyBalance, DirectorLicenseTreatmentDestination.NoLegacyBalanceToConvert),
            _ =>
                (DirectorLicenseMatchState.NeedsManualReview, DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion),
        };

        return new DirectorLicenseDiscoveryInstitution(
            TenantId: institution.TenantId,
            TenantStatus: institution.TenantStatus,
            MatchState: state,
            DirectorCount: directorCount,
            DisabledDirectorCount: disabledDirectorCount,
            BalanceSource: balanceSource,
            PeriodStartUtc: start,
            PeriodEndUtc: end,
            Conflicts: distinctConflicts,
            Notes: notes,
            Destination: destination);
    }

    internal static string? NormalizeFingerprint(string? fingerprint)
    {
        string trimmed = (fingerprint ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    internal static class SnapshotFingerprint
    {
        // CredentialRef is deliberately excluded: credential rotation is not a data change.
        internal static string Compute(IReadOnlyList<DirectorLicenseLegacyInstitution> institutions)
        {
            var lines = institutions
                .Select(static institution => CanonicalLine(institution))
                .OrderBy(static line => line, StringComparer.Ordinal)
                .ToList();
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
            return Convert.ToHexStringLower(hash);
        }

        private static string CanonicalLine(DirectorLicenseLegacyInstitution institution)
        {
            string directors = string.Join(
                ",",
                institution.Directors
                    .OrderBy(static director => NormalizeFingerprint(director.Fingerprint) ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(static director => director.LocalUserId ?? long.MinValue)
                    .ThenBy(static director => director.Disabled)
                    .Select(static director => string.Create(
                        CultureInfo.InvariantCulture,
                        $"{NormalizeFingerprint(director.Fingerprint)?.ToLowerInvariant() ?? "-"}/{(director.LocalUserId?.ToString(CultureInfo.InvariantCulture) ?? "-")}/{(director.Disabled ? "1" : "0")}")));
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{institution.TenantId:D}|{institution.TenantStatus ?? "-"}|{institution.TenantKind ?? "-"}|{institution.ClusterId ?? "-"}|{institution.DatabaseName ?? "-"}|{institution.SubscriptionState ?? "-"}|{Format(institution.PeriodStartUtc)}|{Format(institution.PeriodEndUtc)}|{Format(institution.GraceEndUtc)}|{Format(institution.RetentionEndUtc)}|{Format(institution.LedgerLatestPeriodStartUtc)}|{Format(institution.LedgerLatestPeriodEndUtc)}|{institution.LedgerEntryCount}|{(institution.DirectorObservationProvided ? "1" : "0")}|{directors}");
        }

        private static string Format(DateTimeOffset? value) =>
            value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "-";
    }
}
