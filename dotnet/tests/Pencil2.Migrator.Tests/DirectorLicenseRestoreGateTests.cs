using Pencil2.Migrator.Schools.DirectorLicenses.Recovery;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Synthetic restore-gate evidence (contracts §9; verification V19/V22/V31):
/// an older backup restored after a cutoff or purge must not reopen user
/// access, a missing/gapped/unauthenticated external ledger blocks
/// activation, and only a snapshot with later revocations/purge decisions
/// proven applied, a generation past every revocation, and sessions
/// invalidated may activate. No real restore is executed.
/// </summary>
public sealed class DirectorLicenseRestoreGateTests
{
    private static readonly DateTimeOffset Cutoff = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(static value => (byte)value).ToArray();

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _archive = Guid.NewGuid();

    [Fact]
    public void SnapshotAtLedgerHeadWithSessionsInvalidatedMayActivate()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        ledger.Append(Revocation(generation: 4)); // seq 1

        DirectorLicenseRestoreVerdict verdict = DirectorLicenseRestoreGate.Evaluate(
            Candidate(
                archiveGeneration: 3,
                restoredAccessGeneration: 3,
                effectiveAccessGeneration: 5,
                snapshotLedgerSequence: 1),
            ledger.Entries,
            Key);

        Assert.Equal(DirectorLicenseRestoreDecision.AllowActivation, verdict.Decision);
        Assert.True(verdict.IsUserAccessAllowed);
        Assert.Empty(verdict.Blockers);
    }

    [Fact]
    public void VerifiedEmptyLedgerWithInvalidatedSessionsMayActivate()
    {
        DirectorLicenseRestoreVerdict verdict = DirectorLicenseRestoreGate.Evaluate(
            Candidate(archiveGeneration: 1, restoredAccessGeneration: 1, effectiveAccessGeneration: 1, snapshotLedgerSequence: 0),
            [],
            Key);

        Assert.True(verdict.IsUserAccessAllowed, string.Join(",", verdict.Blockers));
    }

    [Fact]
    public void MissingExternalLedgerBlocksActivationV31()
    {
        DirectorLicenseRestoreVerdict verdict = DirectorLicenseRestoreGate.Evaluate(
            Candidate(archiveGeneration: 1, restoredAccessGeneration: 1, effectiveAccessGeneration: 1, snapshotLedgerSequence: 0),
            null,
            Key);

        Assert.Equal(DirectorLicenseRestoreDecision.Blocked, verdict.Decision);
        Assert.False(verdict.IsUserAccessAllowed);
        Assert.Contains(DirectorLicenseRecoveryBlockers.ExternalLedgerUnavailable, verdict.Blockers);
    }

    [Fact]
    public void OldBackupRestoredAfterCutoffStaysIsolatedUntilRevocationAppliedV22()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        ledger.Append(Revocation(generation: 4)); // seq 1, recorded after the snapshot point (0)

        DirectorLicenseRestoreVerdict unapplied = DirectorLicenseRestoreGate.Evaluate(
            Candidate(
                archiveGeneration: 3,
                restoredAccessGeneration: 3,
                effectiveAccessGeneration: 3,
                snapshotLedgerSequence: 0),
            ledger.Entries,
            Key);

        Assert.Equal(DirectorLicenseRestoreDecision.IsolatedOnly, unapplied.Decision);
        Assert.False(unapplied.IsUserAccessAllowed);
        Assert.Contains(DirectorLicenseRecoveryBlockers.RestoreRevocationNotApplied, unapplied.Blockers);

        // Applying the barrier and invalidating sessions, then serving a
        // generation past the revoked one, is the only path back.
        DirectorLicenseRestoreVerdict applied = DirectorLicenseRestoreGate.Evaluate(
            Candidate(
                archiveGeneration: 3,
                restoredAccessGeneration: 3,
                effectiveAccessGeneration: 5,
                snapshotLedgerSequence: 0,
                revocationsApplied: true),
            ledger.Entries,
            Key);
        Assert.Equal(DirectorLicenseRestoreDecision.AllowActivation, applied.Decision);
        Assert.True(applied.IsUserAccessAllowed, string.Join(",", applied.Blockers));
    }

    [Fact]
    public void RevokedGenerationStillEffectiveBlocksEvenWhenSnapshotIncludesRevocation()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        ledger.Append(Revocation(generation: 4));

        DirectorLicenseRestoreVerdict verdict = DirectorLicenseRestoreGate.Evaluate(
            Candidate(
                archiveGeneration: 3,
                restoredAccessGeneration: 4,
                effectiveAccessGeneration: 4,
                snapshotLedgerSequence: 1,
                revocationsApplied: true),
            ledger.Entries,
            Key);

        Assert.Equal(DirectorLicenseRestoreDecision.IsolatedOnly, verdict.Decision);
        Assert.False(verdict.IsUserAccessAllowed);
        Assert.Contains(DirectorLicenseRecoveryBlockers.RestoreRevocationNotApplied, verdict.Blockers);
    }

    [Fact]
    public void RestoredSessionsMustBeInvalidatedBeforeAccessV22()
    {
        DirectorLicenseRestoreVerdict verdict = DirectorLicenseRestoreGate.Evaluate(
            Candidate(
                archiveGeneration: 1,
                restoredAccessGeneration: 1,
                effectiveAccessGeneration: 1,
                snapshotLedgerSequence: 0,
                sessionsInvalidated: false),
            [],
            Key);

        Assert.Equal(DirectorLicenseRestoreDecision.IsolatedOnly, verdict.Decision);
        Assert.False(verdict.IsUserAccessAllowed);
        Assert.Contains(DirectorLicenseRecoveryBlockers.RestoreOldSessionsNotInvalidated, verdict.Blockers);
    }

    [Fact]
    public void OlderBackupOfPurgedGenerationNeverReopensV19()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        ledger.Append(PurgeAt(Cutoff.AddDays(90)));                                   // seq 1, decision
        ledger.Append(OperationallyDeleted(archiveGeneration: 4));                  // seq 2, proven removed

        DirectorLicenseRestoreVerdict verdict = DirectorLicenseRestoreGate.Evaluate(
            Candidate(
                archiveGeneration: 4,
                restoredAccessGeneration: 4,
                effectiveAccessGeneration: 5,
                snapshotLedgerSequence: 0,
                revocationsApplied: true,
                purgeDecisionsApplied: true),
            ledger.Entries,
            Key);

        Assert.Equal(DirectorLicenseRestoreDecision.Blocked, verdict.Decision);
        Assert.False(verdict.IsUserAccessAllowed);
        Assert.Contains(DirectorLicenseRecoveryBlockers.RestoreGenerationPurged, verdict.Blockers);

        // A different (newer) archive generation of the same tenant is unaffected.
        DirectorLicenseRestoreVerdict newer = DirectorLicenseRestoreGate.Evaluate(
            Candidate(
                archiveGeneration: 5,
                restoredAccessGeneration: 5,
                effectiveAccessGeneration: 5,
                snapshotLedgerSequence: 2,
                revocationsApplied: true,
                purgeDecisionsApplied: true),
            ledger.Entries,
            Key);
        Assert.True(newer.IsUserAccessAllowed, string.Join(",", newer.Blockers));
    }

    [Fact]
    public void SnapshotAheadOfExternalLedgerBlocksV31()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        ledger.Append(Revocation(generation: 2));

        DirectorLicenseRestoreVerdict verdict = DirectorLicenseRestoreGate.Evaluate(
            Candidate(
                archiveGeneration: 1,
                restoredAccessGeneration: 1,
                effectiveAccessGeneration: 3,
                snapshotLedgerSequence: 7,
                revocationsApplied: true),
            ledger.Entries,
            Key);

        Assert.Equal(DirectorLicenseRestoreDecision.Blocked, verdict.Decision);
        Assert.False(verdict.IsUserAccessAllowed);
        Assert.Contains(DirectorLicenseRecoveryBlockers.RestoreSnapshotAheadOfLedger, verdict.Blockers);
    }

    [Fact]
    public void TamperedLedgerBlocksEvenIsolatedActivationClaims()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        ledger.Append(Revocation(generation: 2));
        IReadOnlyList<DirectorLicenseExternalLedgerEntry> tampered =
            [ledger.Entries[0] with { Generation = 99 }];

        DirectorLicenseRestoreVerdict verdict = DirectorLicenseRestoreGate.Evaluate(
            Candidate(
                archiveGeneration: 1,
                restoredAccessGeneration: 1,
                effectiveAccessGeneration: 1,
                snapshotLedgerSequence: 0),
            tampered,
            Key);

        Assert.Equal(DirectorLicenseRestoreDecision.Blocked, verdict.Decision);
        Assert.False(verdict.IsUserAccessAllowed);
        Assert.Contains(DirectorLicenseRecoveryBlockers.ExternalLedgerFingerprintMismatch, verdict.Blockers);
    }

    [Fact]
    public void OtherTenantEvidenceDoesNotBlockThisTenantRestore()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        ledger.Append(new DirectorLicenseExternalLedgerAppendRequest(
            EventId: Guid.NewGuid(),
            Kind: DirectorLicenseExternalEventKind.Revocation,
            TenantId: Guid.NewGuid(),
            Generation: 9,
            ArchiveId: null,
            OccurredAtUtc: Cutoff));

        DirectorLicenseRestoreVerdict verdict = DirectorLicenseRestoreGate.Evaluate(
            Candidate(
                archiveGeneration: 1,
                restoredAccessGeneration: 1,
                effectiveAccessGeneration: 1,
                snapshotLedgerSequence: 0),
            ledger.Entries,
            Key);

        Assert.True(verdict.IsUserAccessAllowed, string.Join(",", verdict.Blockers));
    }

    [Fact]
    public void AccessGenerationDecreaseIsBlocked()
    {
        DirectorLicenseRestoreVerdict verdict = DirectorLicenseRestoreGate.Evaluate(
            Candidate(
                archiveGeneration: 1,
                restoredAccessGeneration: 5,
                effectiveAccessGeneration: 4,
                snapshotLedgerSequence: 0),
            [],
            Key);

        Assert.Equal(DirectorLicenseRestoreDecision.Blocked, verdict.Decision);
        Assert.Contains(DirectorLicenseRecoveryBlockers.RestoreAccessGenerationDecreased, verdict.Blockers);
    }

    private DirectorLicenseRestoreCandidate Candidate(
        long archiveGeneration,
        long restoredAccessGeneration,
        long effectiveAccessGeneration,
        long snapshotLedgerSequence,
        bool revocationsApplied = true,
        bool purgeDecisionsApplied = true,
        bool sessionsInvalidated = true) => new(
        TenantId: _tenant,
        ArchiveGeneration: archiveGeneration,
        RestoredAccessGeneration: restoredAccessGeneration,
        EffectiveAccessGeneration: effectiveAccessGeneration,
        SnapshotLedgerSequence: snapshotLedgerSequence,
        RevocationsApplied: revocationsApplied,
        PurgeDecisionsApplied: purgeDecisionsApplied,
        SessionsInvalidated: sessionsInvalidated);

    private DirectorLicenseExternalLedgerAppendRequest Revocation(long generation) => new(
        EventId: Guid.NewGuid(),
        Kind: DirectorLicenseExternalEventKind.Revocation,
        TenantId: _tenant,
        Generation: generation,
        ArchiveId: null,
        OccurredAtUtc: Cutoff);

    private DirectorLicenseExternalLedgerAppendRequest PurgeAt(DateTimeOffset purgeAt) => new(
        EventId: Guid.NewGuid(),
        Kind: DirectorLicenseExternalEventKind.PurgeDecision,
        TenantId: _tenant,
        Generation: 4,
        ArchiveId: _archive,
        OccurredAtUtc: Cutoff.AddDays(90),
        CutoffAtUtc: Cutoff,
        PurgeAtUtc: purgeAt);

    private DirectorLicenseExternalLedgerAppendRequest OperationallyDeleted(long archiveGeneration) => new(
        EventId: Guid.NewGuid(),
        Kind: DirectorLicenseExternalEventKind.OperationallyDeleted,
        TenantId: _tenant,
        Generation: archiveGeneration,
        ArchiveId: _archive,
        OccurredAtUtc: Cutoff.AddDays(91),
        CutoffAtUtc: Cutoff,
        PurgeAtUtc: Cutoff.AddDays(90));
}
