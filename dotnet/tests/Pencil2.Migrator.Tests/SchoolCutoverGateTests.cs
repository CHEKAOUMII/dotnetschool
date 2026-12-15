using Pencil2.Migrator.Schools.Adoption;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Pure rehearsal-decision tests for the adoption cutover gate (spec §4.1–§4.3,
/// batch 12). The gate consumes recorded evidence only: these tests feed it
/// complete and incomplete synthetic evidence packages, never a database.
/// A ready rehearsal verdict is synthetic-data evidence, not a production
/// authorization — D01–D08 remain external human decisions.
/// </summary>
public sealed class SchoolCutoverGateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private const string Owner = "operations-owner";

    [Fact]
    public void CompleteRehearsalEvidenceIsReadyAndAuthorizesNoProduction()
    {
        SchoolRehearsalDecision decision = SchoolCutoverGate.EvaluateRehearsalReadiness(ReadyEvidence(), Now);

        Assert.True(decision.IsReady);
        Assert.Empty(decision.Blockers);
        Assert.False(decision.AuthorizesProductionCutover);
    }

    [Fact]
    public void EmptyEvidenceAssumesNothingAndBlocksEveryArea()
    {
        SchoolRehearsalDecision decision = SchoolCutoverGate.EvaluateRehearsalReadiness(new SchoolCutoverEvidence(), Now);

        Assert.False(decision.IsReady);
        Assert.Contains(SchoolCutoverBlocker.ActiveDirecteurMissing, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.LoginCodeNotAvailableToAuthorizedUsers, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.OfficeInventoryMissing, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.ImportDispositionNotRecorded, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.LegacyInstitutionIdentityNotMatched, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.PreCutoverDraftRestoreNotVerified, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.WritesNotStopped, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.InFlightRequestsNotDrained, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.LastCompletedWriteNotRecorded, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.BackgroundTaskStatesNotRecorded, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.ComparisonFingerprintNotRecorded, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.BaselineCountsNotRecorded, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.AdoptTargetNotConfirmed, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.DecisionOwnerMissing, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.RollbackNotRehearsed, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.RollbackTimingNotRecorded, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.LastSafeRollbackPointNotRecorded, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.RollbackWindowNotRecorded, decision.Blockers);
    }

    [Fact]
    public void MissingActiveDirecteurOrLoginCodeBlocksRehearsal()
    {
        SchoolCutoverEvidence noDirecteur = ReadyEvidence() with { ActiveDirecteurCount = 0 };
        SchoolCutoverEvidence noLoginCode = ReadyEvidence() with { LoginCodeAvailableToAuthorizedUsers = false };

        Assert.Contains(
            SchoolCutoverBlocker.ActiveDirecteurMissing,
            SchoolCutoverGate.EvaluateRehearsalReadiness(noDirecteur, Now).Blockers);
        Assert.Contains(
            SchoolCutoverBlocker.LoginCodeNotAvailableToAuthorizedUsers,
            SchoolCutoverGate.EvaluateRehearsalReadiness(noLoginCode, Now).Blockers);
    }

    [Fact]
    public void EveryOfficeMustHoldACompatibleClient()
    {
        SchoolCutoverEvidence oneOfficeBehind = ReadyEvidence() with { OfficesWithCompatibleClientPrepared = 1 };

        SchoolRehearsalDecision decision = SchoolCutoverGate.EvaluateRehearsalReadiness(oneOfficeBehind, Now);

        Assert.False(decision.IsReady);
        Assert.Contains(SchoolCutoverBlocker.OfficesWithoutCompatibleClient, decision.Blockers);
    }

    [Fact]
    public void OpenImportsAndMissingExplicitDispositionBlockRehearsal()
    {
        SchoolCutoverEvidence stillOpen = ReadyEvidence() with { OpenImportCount = 2 };
        SchoolCutoverEvidence noAgreement = ReadyEvidence() with { OpenImportsResolvedByExplicitAgreement = false };

        Assert.Contains(
            SchoolCutoverBlocker.OpenImportOperationsRemain,
            SchoolCutoverGate.EvaluateRehearsalReadiness(stillOpen, Now).Blockers);
        Assert.Contains(
            SchoolCutoverBlocker.ImportDispositionNotRecorded,
            SchoolCutoverGate.EvaluateRehearsalReadiness(noAgreement, Now).Blockers);
    }

    [Fact]
    public void UnmatchedInstitutionIdentityOrUnverifiedDraftRestoreBlocksRehearsal()
    {
        SchoolCutoverEvidence unmatched = ReadyEvidence() with { LegacyInstitutionIdMatchesPermanentId = false };
        SchoolCutoverEvidence draftNotRestored = ReadyEvidence() with { PreCutoverDraftRestoreVerified = false };

        Assert.Contains(
            SchoolCutoverBlocker.LegacyInstitutionIdentityNotMatched,
            SchoolCutoverGate.EvaluateRehearsalReadiness(unmatched, Now).Blockers);
        Assert.Contains(
            SchoolCutoverBlocker.PreCutoverDraftRestoreNotVerified,
            SchoolCutoverGate.EvaluateRehearsalReadiness(draftNotRestored, Now).Blockers);
    }

    [Fact]
    public void WriteStopEvidenceMustShowStopDrainLastWriteAndTaskStates()
    {
        SchoolCutoverEvidence evidence = ReadyEvidence() with
        {
            WritesStoppedAtUtc = null,
            InFlightRequestsDrained = false,
            LastCompletedWriteAtUtc = null,
            BackgroundTaskStatesRecorded = false,
        };

        SchoolRehearsalDecision decision = SchoolCutoverGate.EvaluateRehearsalReadiness(evidence, Now);

        Assert.Contains(SchoolCutoverBlocker.WritesNotStopped, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.InFlightRequestsNotDrained, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.LastCompletedWriteNotRecorded, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.BackgroundTaskStatesNotRecorded, decision.Blockers);
    }

    [Fact]
    public void ComparisonNeedsFingerprintBaselineConfirmedTargetAndNoUnexplainedDifference()
    {
        SchoolCutoverEvidence missingBaseline = ReadyEvidence() with
        {
            ComparisonFingerprintRecorded = false,
            BaselineCountsRecorded = false,
            AdoptPreviewTargetConfirmed = false,
            ComparisonDifferenceCount = 3,
            ExplainedComparisonDifferenceCount = 1,
        };

        SchoolRehearsalDecision decision = SchoolCutoverGate.EvaluateRehearsalReadiness(missingBaseline, Now);

        Assert.Contains(SchoolCutoverBlocker.ComparisonFingerprintNotRecorded, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.BaselineCountsNotRecorded, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.AdoptTargetNotConfirmed, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.UnexplainedComparisonDifferences, decision.Blockers);

        // Fully explained differences are the expected operational ones (§4.2 step 6).
        SchoolCutoverEvidence explained = ReadyEvidence() with
        {
            ComparisonDifferenceCount = 3,
            ExplainedComparisonDifferenceCount = 3,
        };
        Assert.True(SchoolCutoverGate.EvaluateRehearsalReadiness(explained, Now).IsReady);
    }

    [Fact]
    public void MissingDecisionOwnerBlocksRehearsal()
    {
        SchoolCutoverEvidence unnamed = ReadyEvidence() with { DecisionOwnerId = "   " };

        SchoolRehearsalDecision decision = SchoolCutoverGate.EvaluateRehearsalReadiness(unnamed, Now);

        Assert.Contains(SchoolCutoverBlocker.DecisionOwnerMissing, decision.Blockers);
    }

    [Fact]
    public void RollbackMustBeRehearsedTimedAndWindowedBeforeTheWindow()
    {
        SchoolCutoverEvidence evidence = ReadyEvidence() with
        {
            RollbackRehearsed = false,
            RollbackDuration = TimeSpan.Zero,
            LastSafeRollbackPointUtc = null,
            RollbackWindowEndsAtUtc = null,
        };

        SchoolRehearsalDecision decision = SchoolCutoverGate.EvaluateRehearsalReadiness(evidence, Now);

        Assert.Contains(SchoolCutoverBlocker.RollbackNotRehearsed, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.RollbackTimingNotRecorded, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.LastSafeRollbackPointNotRecorded, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.RollbackWindowNotRecorded, decision.Blockers);
    }

    [Fact]
    public void RehearsalReadinessRejectsAnAlreadyExhaustedRollbackWindow()
    {
        SchoolCutoverEvidence evidence = ReadyEvidence() with { RollbackWindowEndsAtUtc = Now };

        SchoolRehearsalDecision decision = SchoolCutoverGate.EvaluateRehearsalReadiness(evidence, Now);

        Assert.Contains(SchoolCutoverBlocker.RollbackWindowExhausted, decision.Blockers);
    }

    [Fact]
    public void InconsistentEvidenceCountsBlockInsteadOfBeingGuessed()
    {
        SchoolCutoverEvidence preparedBeyondInventory = ReadyEvidence() with
        {
            OfficesWithCompatibleClientPrepared = 3,
        };
        SchoolCutoverEvidence explainedBeyondDifferences = ReadyEvidence() with
        {
            ComparisonDifferenceCount = 1,
            ExplainedComparisonDifferenceCount = 2,
        };

        Assert.Contains(
            SchoolCutoverBlocker.InvalidEvidenceCounts,
            SchoolCutoverGate.EvaluateRehearsalReadiness(preparedBeyondInventory, Now).Blockers);
        Assert.Contains(
            SchoolCutoverBlocker.InvalidEvidenceCounts,
            SchoolCutoverGate.EvaluateRehearsalReadiness(explainedBeyondDifferences, Now).Blockers);
    }

    [Fact]
    public void BeforeWritesOpenThePreviousPairMayBeRestored()
    {
        SchoolRollbackDecision decision = SchoolCutoverGate.EvaluateRollbackSafety(
            ReadyEvidence(),
            ReadyRequestBeforeWrites(),
            Now);

        Assert.True(decision.IsRollbackAllowed);
        Assert.Equal(SchoolRollbackRoute.PreviousPairBeforeWrites, decision.Route);
        Assert.Empty(decision.Blockers);
    }

    [Fact]
    public void BeforeWritesRollbackStillNeedsVerifiedDestinationPairAndInvalidatedSessions()
    {
        SchoolRollbackRequest request = ReadyRequestBeforeWrites() with
        {
            DestinationVerified = false,
            PreviousServerClientPairAvailable = false,
            OldSessionsInvalidated = false,
        };

        SchoolRollbackDecision decision = SchoolCutoverGate.EvaluateRollbackSafety(ReadyEvidence(), request, Now);

        Assert.False(decision.IsRollbackAllowed);
        Assert.Equal(SchoolRollbackRoute.None, decision.Route);
        Assert.Contains(SchoolCutoverBlocker.RollbackDestinationNotVerified, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.PreviousPairUnavailable, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.OldSessionsNotInvalidated, decision.Blockers);
    }

    [Fact]
    public void SchemaRestoreRollbackRequiresTheRehearsalVerifiedBackup()
    {
        SchoolCutoverEvidence evidence = ReadyEvidence() with { BackupRestoreVerified = false };
        SchoolRollbackRequest request = ReadyRequestBeforeWrites() with { SchemaRestoreRequired = true };

        SchoolRollbackDecision decision = SchoolCutoverGate.EvaluateRollbackSafety(evidence, request, Now);

        Assert.False(decision.IsRollbackAllowed);
        Assert.Contains(SchoolCutoverBlocker.VerifiedBackupRequiredForSchemaRestore, decision.Blockers);
    }

    [Fact]
    public void AfterWritesOpenRollbackIsAllowedWhenEveryNewWriteIsRecovered()
    {
        SchoolRollbackRequest request = ReadyRequestAfterWrites(newWritesSinceCutover: 5, newWritesRecovered: 5);

        SchoolRollbackDecision decision = SchoolCutoverGate.EvaluateRollbackSafety(ReadyEvidence(), request, Now);

        Assert.True(decision.IsRollbackAllowed);
        Assert.Equal(SchoolRollbackRoute.OlderPairWithReconciliation, decision.Route);
        Assert.Empty(decision.Blockers);
    }

    [Fact]
    public void AfterWritesOpenDocumentedLossApprovedByTheDecisionOwnerMayRollBack()
    {
        SchoolRollbackRequest request = ReadyRequestAfterWrites(newWritesSinceCutover: 5, newWritesRecovered: 3) with
        {
            DocumentedLossRecorded = true,
            LossApproverId = Owner,
        };

        SchoolRollbackDecision decision = SchoolCutoverGate.EvaluateRollbackSafety(ReadyEvidence(), request, Now);

        Assert.True(decision.IsRollbackAllowed);
        Assert.Equal(SchoolRollbackRoute.OlderPairWithReconciliation, decision.Route);
    }

    [Fact]
    public void AfterWritesOpenUnrecoveredWritesWithoutOwnerApprovalAreBlocked()
    {
        SchoolRollbackRequest approvedBySomeoneElse = ReadyRequestAfterWrites(5, 3) with
        {
            DocumentedLossRecorded = true,
            LossApproverId = "another-operator",
        };
        SchoolRollbackRequest undocumentedLoss = ReadyRequestAfterWrites(5, 3) with
        {
            DocumentedLossRecorded = false,
            LossApproverId = Owner,
        };

        SchoolRollbackDecision wrongApprover = SchoolCutoverGate.EvaluateRollbackSafety(
            ReadyEvidence(), approvedBySomeoneElse, Now);
        SchoolRollbackDecision undocumented = SchoolCutoverGate.EvaluateRollbackSafety(
            ReadyEvidence(), undocumentedLoss, Now);

        Assert.False(wrongApprover.IsRollbackAllowed);
        Assert.Equal(SchoolRollbackRoute.None, wrongApprover.Route);
        Assert.Contains(SchoolCutoverBlocker.LossApprovalByDecisionOwnerMissing, wrongApprover.Blockers);

        Assert.False(undocumented.IsRollbackAllowed);
        Assert.Contains(SchoolCutoverBlocker.DocumentedLossNotRecorded, undocumented.Blockers);
    }

    [Fact]
    public void AfterWritesOpenRollbackNeedsStoppedPreservedInventoriedAndPlannedReconciliation()
    {
        SchoolRollbackRequest request = ReadyRequestAfterWrites(5, 5) with
        {
            AffectedWritesStopped = false,
            PostCutoverStatePreserved = false,
            PostCutoverOperationsInventoried = false,
            ReconciliationPlanRecorded = false,
        };

        SchoolRollbackDecision decision = SchoolCutoverGate.EvaluateRollbackSafety(ReadyEvidence(), request, Now);

        Assert.False(decision.IsRollbackAllowed);
        Assert.Equal(SchoolRollbackRoute.None, decision.Route);
        Assert.Contains(SchoolCutoverBlocker.AffectedWritesNotStopped, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.PostCutoverStateNotPreserved, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.PostCutoverOperationsNotInventoried, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.ReconciliationPlanNotRecorded, decision.Blockers);
    }

    [Fact]
    public void RollbackMustFitInsideTheRemainingWindow()
    {
        SchoolCutoverEvidence evidence = ReadyEvidence() with
        {
            RollbackDuration = TimeSpan.FromMinutes(10),
            RollbackWindowEndsAtUtc = Now.AddMinutes(30),
        };

        // Five minutes remain but the rehearsed rollback needs ten: blocked.
        SchoolRollbackDecision tooLate = SchoolCutoverGate.EvaluateRollbackSafety(
            evidence, ReadyRequestBeforeWrites(), Now.AddMinutes(25));
        Assert.False(tooLate.IsRollbackAllowed);
        Assert.Contains(SchoolCutoverBlocker.RollbackWindowExhausted, tooLate.Blockers);

        // Exactly the rehearsed duration remains: it still fits.
        SchoolRollbackDecision exactFit = SchoolCutoverGate.EvaluateRollbackSafety(
            evidence, ReadyRequestBeforeWrites(), Now.AddMinutes(20));
        Assert.True(exactFit.IsRollbackAllowed);
    }

    [Fact]
    public void RollbackWithoutRehearsedTimingOrOwnerIsBlocked()
    {
        SchoolCutoverEvidence evidence = ReadyEvidence() with
        {
            DecisionOwnerId = null,
            RollbackRehearsed = false,
            RollbackDuration = TimeSpan.Zero,
        };

        SchoolRollbackDecision decision = SchoolCutoverGate.EvaluateRollbackSafety(
            evidence, ReadyRequestBeforeWrites(), Now);

        Assert.False(decision.IsRollbackAllowed);
        Assert.Contains(SchoolCutoverBlocker.DecisionOwnerMissing, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.RollbackNotRehearsed, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.RollbackTimingNotRecorded, decision.Blockers);
    }

    [Fact]
    public void LegacySingleSchoolPairCannotBeRestoredOnceASecondTenantIsActive()
    {
        SchoolRollbackRequest legacyTarget = ReadyRequestBeforeWrites() with
        {
            ActiveTenantCount = 2,
            TargetsSingleDestinationLegacyPair = true,
        };
        SchoolRollbackRequest multiTenantAwareTarget = ReadyRequestBeforeWrites() with
        {
            ActiveTenantCount = 2,
            TargetsSingleDestinationLegacyPair = false,
        };

        SchoolRollbackDecision legacy = SchoolCutoverGate.EvaluateRollbackSafety(
            ReadyEvidence(), legacyTarget, Now);
        SchoolRollbackDecision aware = SchoolCutoverGate.EvaluateRollbackSafety(
            ReadyEvidence(), multiTenantAwareTarget, Now);

        Assert.False(legacy.IsRollbackAllowed);
        Assert.Contains(SchoolCutoverBlocker.LegacySingleSchoolRollbackForbidden, legacy.Blockers);
        Assert.True(aware.IsRollbackAllowed);
    }

    [Fact]
    public void RecoveredMoreWritesThanIssuedIsInconsistentEvidence()
    {
        SchoolRollbackRequest request = ReadyRequestAfterWrites(3, 5);

        SchoolRollbackDecision decision = SchoolCutoverGate.EvaluateRollbackSafety(ReadyEvidence(), request, Now);

        Assert.False(decision.IsRollbackAllowed);
        Assert.Contains(SchoolCutoverBlocker.InvalidEvidenceCounts, decision.Blockers);
    }

    [Fact]
    public void NullEvidenceOrRequestThrowsInsteadOfPassing()
    {
        Assert.Throws<ArgumentNullException>(
            () => SchoolCutoverGate.EvaluateRehearsalReadiness(null!, Now));
        Assert.Throws<ArgumentNullException>(
            () => SchoolCutoverGate.EvaluateRollbackSafety(null!, ReadyRequestBeforeWrites(), Now));
        Assert.Throws<ArgumentNullException>(
            () => SchoolCutoverGate.EvaluateRollbackSafety(ReadyEvidence(), null!, Now));
    }

    [Fact]
    public void RehearsalCannotOpenWithMissingBackupFutureWritesOrInsufficientTime()
    {
        SchoolCutoverEvidence evidence = ReadyEvidence() with
        {
            BackupRestoreVerified = false,
            LastCompletedWriteAtUtc = Now.AddMinutes(1),
            RollbackWindowEndsAtUtc = Now.AddMinutes(9),
        };
        var decision = SchoolCutoverGate.EvaluateRehearsalReadiness(evidence, Now);
        Assert.False(decision.IsReady);
        Assert.Contains(SchoolCutoverBlocker.BackupRestoreNotVerified, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.FutureWriteTimestamp, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.RollbackWindowExhausted, decision.Blockers);
    }

    [Fact]
    public void BeforeWritesShortcutCannotIgnoreWritesOrExpiredSafePoint()
    {
        var request = ReadyRequestBeforeWrites() with { NewWritesSinceCutover = 1 };
        var decision = SchoolCutoverGate.EvaluateRollbackSafety(ReadyEvidence(), request, Now.AddMinutes(21));
        Assert.False(decision.IsRollbackAllowed);
        Assert.Contains(SchoolCutoverBlocker.InvalidEvidenceCounts, decision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.SafeRollbackPointPassed, decision.Blockers);
    }

    private static SchoolCutoverEvidence ReadyEvidence() => new()
    {
        ActiveDirecteurCount = 1,
        LoginCodeAvailableToAuthorizedUsers = true,
        OfficeCount = 2,
        OfficesWithCompatibleClientPrepared = 2,
        OpenImportCount = 0,
        OpenImportsResolvedByExplicitAgreement = true,
        LegacyInstitutionIdMatchesPermanentId = true,
        PreCutoverDraftRestoreVerified = true,
        WritesStoppedAtUtc = Now.AddMinutes(-30),
        LastCompletedWriteAtUtc = Now.AddMinutes(-31),
        InFlightRequestsDrained = true,
        BackgroundTaskStatesRecorded = true,
        ComparisonFingerprintRecorded = true,
        BaselineCountsRecorded = true,
        AdoptPreviewTargetConfirmed = true,
        ComparisonDifferenceCount = 2,
        ExplainedComparisonDifferenceCount = 2,
        BackupRestoreVerified = true,
        DecisionOwnerId = Owner,
        RollbackRehearsed = true,
        RollbackDuration = TimeSpan.FromMinutes(10),
        LastSafeRollbackPointUtc = Now.AddMinutes(20),
        RollbackWindowEndsAtUtc = Now.AddHours(2),
    };

    private static SchoolRollbackRequest ReadyRequestBeforeWrites() => new()
    {
        WritesOpened = false,
        DestinationVerified = true,
        PreviousServerClientPairAvailable = true,
        OldSessionsInvalidated = true,
        SchemaRestoreRequired = false,
        ActiveTenantCount = 1,
        TargetsSingleDestinationLegacyPair = true,
    };

    private static SchoolRollbackRequest ReadyRequestAfterWrites(int newWritesSinceCutover, int newWritesRecovered) => new()
    {
        WritesOpened = true,
        DestinationVerified = true,
        PreviousServerClientPairAvailable = true,
        OldSessionsInvalidated = true,
        SchemaRestoreRequired = false,
        AffectedWritesStopped = true,
        PostCutoverStatePreserved = true,
        PostCutoverOperationsInventoried = true,
        ReconciliationPlanRecorded = true,
        NewWritesSinceCutover = newWritesSinceCutover,
        NewWritesRecovered = newWritesRecovered,
        ActiveTenantCount = 1,
        TargetsSingleDestinationLegacyPair = true,
    };
}
