namespace Pencil2.Migrator.Schools.DirectorLicenses.Recovery;

/// <summary>
/// Restore gate for director-license recovery (contracts §9, verification
/// V19/V22/V31). A restored registry/school snapshot is re-checked against
/// the independent external ledger before any user path may open:
/// <list type="bullet">
/// <item>no ledger, a gapped/tampered/unauthenticated ledger, or a snapshot
/// claiming ledger sequences the external ledger does not have blocks
/// everything;</item>
/// <item>a purged archive generation never reopens, even from an older
/// backup restored after the purge;</item>
/// <item>revocations and purge decisions recorded after the snapshot point
/// must be proven applied, the effective access generation must be past
/// every revoked generation, and restored sessions must be invalidated -
/// otherwise the restore stays isolated with user access closed.</item>
/// </list>
/// The gate performs no restore, deletion or activation itself.
/// </summary>
public static class DirectorLicenseRestoreGate
{
    /// <summary>
    /// Evaluates one restored candidate against the external ledger.
    /// </summary>
    /// <param name="candidate">Restored snapshot facts.</param>
    /// <param name="ledgerEntries">
    /// Verified external evidence, or null when the external ledger is
    /// unavailable (which blocks activation). An empty list is a verified
    /// genesis ledger with no evidence yet.
    /// </param>
    /// <param name="authenticationKey">Ledger HMAC key, when entries are authenticated.</param>
    public static DirectorLicenseRestoreVerdict Evaluate(
        DirectorLicenseRestoreCandidate candidate,
        IReadOnlyList<DirectorLicenseExternalLedgerEntry>? ledgerEntries,
        byte[]? authenticationKey = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.TenantId == Guid.Empty)
        {
            throw new ArgumentException("A restore candidate requires a non-empty tenant id.", nameof(candidate));
        }

        if (candidate.ArchiveGeneration < 1
            || candidate.RestoredAccessGeneration < 1
            || candidate.EffectiveAccessGeneration < 1
            || candidate.SnapshotLedgerSequence < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(candidate),
                "Generations must be at least 1 and the snapshot ledger sequence at least 0.");
        }

        var blockers = new List<string>();
        bool hardBlocked = false;
        void Add(string blocker, bool hard)
        {
            if (!blockers.Contains(blocker, StringComparer.Ordinal))
            {
                blockers.Add(blocker);
            }

            hardBlocked |= hard;
        }

        if (candidate.EffectiveAccessGeneration < candidate.RestoredAccessGeneration)
        {
            Add(DirectorLicenseRecoveryBlockers.RestoreAccessGenerationDecreased, hard: true);
        }

        DirectorLicenseExternalLedgerVerification verification =
            DirectorLicenseExternalLedger.Verify(ledgerEntries, authenticationKey);
        if (!verification.IsValid)
        {
            foreach (string blocker in verification.Blockers)
            {
                Add(blocker, hard: true);
            }

            return new DirectorLicenseRestoreVerdict(DirectorLicenseRestoreDecision.Blocked, blockers);
        }

        IReadOnlyList<DirectorLicenseExternalLedgerEntry> entries = ledgerEntries!;
        if (candidate.SnapshotLedgerSequence > verification.LastSequence)
        {
            // The snapshot claims evidence the external ledger has never
            // recorded: a gap in the independent reference, not a restore
            // that may proceed on trust.
            Add(DirectorLicenseRecoveryBlockers.RestoreSnapshotAheadOfLedger, hard: true);
        }

        List<DirectorLicenseExternalLedgerEntry> relevant = entries
            .Where(entry => entry.TenantId == candidate.TenantId)
            .ToList();

        bool generationPurged = relevant.Any(entry =>
            (entry.ArchiveGeneration ?? entry.Generation) == candidate.ArchiveGeneration
            && DirectorLicenseExternalLedger.IsPurgeKind(entry.Kind));
        bool provenReplacement = candidate.ReplacementAccessGeneration is long replacement
            && replacement > 1 && replacement <= candidate.RestoredAccessGeneration
            && candidate.ReplacedArchiveId is Guid replacedId
            && relevant.Any(entry => entry.ArchiveId == replacedId
                && entry.ArchiveGeneration == candidate.ArchiveGeneration
                && entry.AccessGeneration == replacement - 1
                && entry.Kind is DirectorLicenseExternalEventKind.OperationallyDeleted
                    or DirectorLicenseExternalEventKind.BackupExpiryVerified);
        if (generationPurged && !provenReplacement)
        {
            Add(DirectorLicenseRecoveryBlockers.RestoreGenerationPurged, hard: true);
        }

        bool anyLaterRevocation = relevant.Any(entry =>
            entry.Kind == DirectorLicenseExternalEventKind.Revocation
            && entry.Seq > candidate.SnapshotLedgerSequence);
        bool revokedGenerationStillEffective = relevant.Any(entry =>
            entry.Kind == DirectorLicenseExternalEventKind.Revocation
            && (entry.AccessGeneration ?? entry.Generation) >= candidate.EffectiveAccessGeneration);
        if (revokedGenerationStillEffective
            || (anyLaterRevocation && !candidate.RevocationsApplied))
        {
            Add(DirectorLicenseRecoveryBlockers.RestoreRevocationNotApplied, hard: false);
        }

        bool anyLaterPurge = relevant.Any(entry =>
            DirectorLicenseExternalLedger.IsPurgeKind(entry.Kind)
            && (entry.ArchiveGeneration ?? entry.Generation) == candidate.ArchiveGeneration
            && entry.Seq > candidate.SnapshotLedgerSequence);
        if (anyLaterPurge && !candidate.PurgeDecisionsApplied)
        {
            Add(DirectorLicenseRecoveryBlockers.RestorePurgeNotApplied, hard: false);
        }

        if (!candidate.SessionsInvalidated)
        {
            Add(DirectorLicenseRecoveryBlockers.RestoreOldSessionsNotInvalidated, hard: false);
        }

        if (blockers.Count == 0)
        {
            return new DirectorLicenseRestoreVerdict(DirectorLicenseRestoreDecision.AllowActivation, blockers);
        }

        return new DirectorLicenseRestoreVerdict(
            hardBlocked ? DirectorLicenseRestoreDecision.Blocked : DirectorLicenseRestoreDecision.IsolatedOnly,
            blockers);
    }
}
