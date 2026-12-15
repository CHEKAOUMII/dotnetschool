using Pencil2.Migrator.Schools.Invitations;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Isolated, not activated: pure batch 14 setup-wizard, handover and recovery
/// tests (spec §5.2–§5.3, parallel-acceptance P14-W01/W02 and P14-R01–R03).
/// No database, no account creation and no secret values are involved.
/// </summary>
public sealed class Batch14SetupAndRecoveryIsolatedTests
{
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid TenantB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void WizardHasFiveScreensAndAdvancesInOrder()
    {
        Assert.Equal(5, IsolatedSetupWizardSteps.Count);

        var service = new IsolatedSetupWizardStateService();
        IsolatedSetupWizardResult started = service.TryStartOrResume(TenantA, "DEMO-A", Now);
        Assert.Equal(IsolatedSetupWizardApplyOutcome.Applied, started.Outcome);
        Assert.Equal(IsolatedSetupWizardStep.DocumentIdentity, started.Progress!.CurrentStep);

        foreach (IsolatedSetupWizardStep step in IsolatedSetupWizardSteps.All)
        {
            IsolatedSetupWizardResult result = service.TryCompleteStep(
                TenantA, "DEMO-A", step, Now.AddMinutes(1));
            Assert.Equal(IsolatedSetupWizardApplyOutcome.Applied, result.Outcome);
            Assert.Contains(step, result.Progress!.CompletedSteps);
        }

        IsolatedSetupWizardProgress finished = service.Load(TenantA, "DEMO-A")!;
        Assert.Equal(IsolatedSetupWizardStep.FinalVerification, finished.CurrentStep);
        Assert.Equal(5, finished.CompletedSteps.Count);
    }

    [Fact]
    public void WizardCannotSkipAheadToALaterScreen()
    {
        var service = new IsolatedSetupWizardStateService();
        service.TryStartOrResume(TenantA, "DEMO-A", Now);

        IsolatedSetupWizardResult skipped = service.TryCompleteStep(
            TenantA, "DEMO-A", IsolatedSetupWizardStep.Team, Now.AddMinutes(1));

        Assert.Equal(IsolatedSetupWizardApplyOutcome.RejectedOutOfOrder, skipped.Outcome);
        Assert.Equal(
            IsolatedSetupWizardStep.DocumentIdentity,
            service.Load(TenantA, "DEMO-A")!.CurrentStep);
    }

    [Fact]
    public void WizardProgressResumesAtEveryScreenWithoutDuplication()
    {
        var service = new IsolatedSetupWizardStateService();
        service.TryStartOrResume(TenantA, "DEMO-A", Now);

        foreach (IsolatedSetupWizardStep step in IsolatedSetupWizardSteps.All)
        {
            service.TryCompleteStep(TenantA, "DEMO-A", step, Now.AddMinutes(1));

            // Close/reopen simulation: resume reloads exactly the stored screen.
            IsolatedSetupWizardResult resumed = service.TryStartOrResume(
                TenantA, "DEMO-A", Now.AddMinutes(2));
            Assert.Equal(IsolatedSetupWizardApplyOutcome.Applied, resumed.Outcome);
            Assert.Equal(
                service.Load(TenantA, "DEMO-A")!.CurrentStep,
                resumed.Progress!.CurrentStep);
            Assert.Equal(
                service.Load(TenantA, "DEMO-A")!.CompletedSteps,
                resumed.Progress.CompletedSteps);
        }
    }

    [Fact]
    public void ProgressOfOneSchoolCannotBeAppliedToAnother()
    {
        var service = new IsolatedSetupWizardStateService();
        IsolatedSetupWizardProgress progressA =
            service.TryStartOrResume(TenantA, "DEMO-A", Now).Progress!;
        service.TryCompleteStep(TenantA, "DEMO-A", IsolatedSetupWizardStep.DocumentIdentity, Now.AddMinutes(1));
        progressA = service.Load(TenantA, "DEMO-A")!;

        IsolatedSetupWizardResult foreign = service.TrySaveProgress(
            TenantB, "DEMO-B", progressA, Now.AddMinutes(2));

        Assert.Equal(IsolatedSetupWizardApplyOutcome.RejectedSchoolMismatch, foreign.Outcome);
        Assert.Null(service.Load(TenantB, "DEMO-B"));
        Assert.Equal(progressA.CurrentStep, service.Load(TenantA, "DEMO-A")!.CurrentStep);
    }

    [Fact]
    public void SchoolCodeStaysPinnedForTheWholeWizardRun()
    {
        var service = new IsolatedSetupWizardStateService();
        IsolatedSetupWizardProgress started =
            service.TryStartOrResume(TenantA, "DEMO-A", Now).Progress!;
        var renamed = new IsolatedSetupWizardProgress(
            TenantA,
            "DEMO-OTHER",
            IsolatedSetupWizardStep.Team,
            [IsolatedSetupWizardStep.DocumentIdentity],
            Now.AddMinutes(1),
            importDeferred: false,
            approvedImportOperationIds: null);

        IsolatedSetupWizardResult result = service.TrySaveProgress(
            TenantA, "DEMO-A", renamed, Now.AddMinutes(2));

        Assert.Equal(IsolatedSetupWizardApplyOutcome.RejectedSchoolMismatch, result.Outcome);
        Assert.Equal("DEMO-A", started.SchoolCode);
        Assert.Equal("DEMO-A", service.Load(TenantA, "DEMO-A")!.SchoolCode);
        Assert.Null(service.Load(TenantA, "DEMO-OTHER"));
    }

    [Fact]
    public void ImportMayBeDeferredAndDuplicateApprovalOperationIsIdempotent()
    {
        var service = new IsolatedSetupWizardStateService();
        service.TryStartOrResume(TenantA, "DEMO-A", Now);

        IsolatedSetupWizardResult deferred = service.TryDeferImport(
            TenantA, "DEMO-A", Now.AddMinutes(1));
        Assert.Equal(IsolatedSetupWizardApplyOutcome.Applied, deferred.Outcome);
        Assert.True(deferred.Progress!.ImportDeferred);
        Assert.Contains(IsolatedSetupWizardStep.Import, deferred.Progress.CompletedSteps);

        IsolatedSetupWizardResult first = service.TryRecordApprovedImportOperation(
            TenantA, "DEMO-A", "import-op-1", Now.AddMinutes(2));
        IsolatedSetupWizardResult duplicate = service.TryRecordApprovedImportOperation(
            TenantA, "DEMO-A", "import-op-1", Now.AddMinutes(3));

        Assert.Equal(IsolatedSetupWizardApplyOutcome.Applied, first.Outcome);
        Assert.Equal(IsolatedSetupWizardApplyOutcome.AlreadyRecordedBySameOperation, duplicate.Outcome);
        Assert.Equal(["import-op-1"], service.Load(TenantA, "DEMO-A")!.ApprovedImportOperationIds);
    }

    [Fact]
    public void HandoverRevocationIsBlockedBeforeSuccessorLoginSucceeds()
    {
        IsolatedDirectorHandoverEvidence evidence = ReadyHandover() with
        {
            SuccessorLoginVerified = false,
        };

        IsolatedDirectorHandoverDecision decision = IsolatedDirectorHandoverGate.Evaluate(evidence);

        Assert.False(decision.IsPredecessorRevocationAllowed);
        Assert.Contains(IsolatedDirectorHandoverBlocker.SuccessorLoginNotVerified, decision.Blockers);
        Assert.False(decision.CreatesAccounts);
        Assert.False(decision.RevokesPredecessor);
    }

    [Fact]
    public void HandoverIsAllowedOnlyAfterDelegationReadySuccessorAndVerifiedLogin()
    {
        IsolatedDirectorHandoverDecision decision =
            IsolatedDirectorHandoverGate.Evaluate(ReadyHandover());

        Assert.True(decision.IsPredecessorRevocationAllowed);
        Assert.Empty(decision.Blockers);
        Assert.False(decision.CreatesAccounts);
        Assert.False(decision.RevokesPredecessor);
    }

    [Fact]
    public void HandoverRejectsSuccessorFromAnotherSchoolAndNonDirectorSuccessor()
    {
        IsolatedDirectorHandoverEvidence crossSchool = ReadyHandover() with
        {
            SuccessorTenantId = TenantB,
        };
        IsolatedDirectorHandoverEvidence notDirector = ReadyHandover() with
        {
            SuccessorIsActiveDirector = false,
        };
        IsolatedDirectorHandoverEvidence noDelegation = ReadyHandover() with
        {
            DelegationVerified = false,
        };

        Assert.Contains(
            IsolatedDirectorHandoverBlocker.SuccessorBelongsToAnotherSchool,
            IsolatedDirectorHandoverGate.Evaluate(crossSchool).Blockers);
        Assert.False(IsolatedDirectorHandoverGate.Evaluate(crossSchool).IsPredecessorRevocationAllowed);
        Assert.Contains(
            IsolatedDirectorHandoverBlocker.SuccessorIsNotActiveDirector,
            IsolatedDirectorHandoverGate.Evaluate(notDirector).Blockers);
        Assert.Contains(
            IsolatedDirectorHandoverBlocker.DelegationNotVerified,
            IsolatedDirectorHandoverGate.Evaluate(noDelegation).Blockers);
    }

    [Fact]
    public void SoleDirectorRecoveryChecklistAuthorizesOnlyCompleteLimitedEvidence()
    {
        IsolatedSoleDirectorRecoveryDecision decision =
            IsolatedSoleDirectorRecoveryChecklist.Evaluate(ReadyRecovery(), Now);

        Assert.True(decision.IsLimitedResetAuthorized);
        Assert.Empty(decision.Blockers);
        Assert.False(decision.CreatesAccounts);
        Assert.False(decision.ReinitializesDatabase);
        Assert.True(decision.RequiresSessionRevocation);
    }

    [Fact]
    public void SoleDirectorRecoveryIsBlockedByEachMissingPrecondition()
    {
        AssertRecoveryBlocked(
            ReadyRecovery() with { IndependentDelegationVerified = false },
            IsolatedSoleDirectorRecoveryBlocker.IndependentDelegationNotVerified);
        AssertRecoveryBlocked(
            ReadyRecovery() with { OperatorDecisionRecorded = false },
            IsolatedSoleDirectorRecoveryBlocker.OperatorDecisionNotRecorded);
        AssertRecoveryBlocked(
            ReadyRecovery() with { LimitedResetWindowEndsAtUtc = Now },
            IsolatedSoleDirectorRecoveryBlocker.ResetWindowMissingOrExpired);
        AssertRecoveryBlocked(
            ReadyRecovery() with { SessionsRevocationConfirmed = false },
            IsolatedSoleDirectorRecoveryBlocker.SessionRevocationNotConfirmed);
        AssertRecoveryBlocked(
            ReadyRecovery() with { DatabaseContainsExistingUsers = false },
            IsolatedSoleDirectorRecoveryBlocker.NoExistingUsersToRecover);
        AssertRecoveryBlocked(
            ReadyRecovery() with { ReinitializationRequested = true },
            IsolatedSoleDirectorRecoveryBlocker.DatabaseReinitializationForbidden);
    }

    [Fact]
    public void RecoveryChecklistNeverCreatesAccountsOrReinitializesEvenWhenBlocked()
    {
        IsolatedSoleDirectorRecoveryDecision blocked =
            IsolatedSoleDirectorRecoveryChecklist.Evaluate(
                new IsolatedSoleDirectorRecoveryEvidence { TenantId = TenantA }, Now);

        Assert.False(blocked.IsLimitedResetAuthorized);
        Assert.False(blocked.CreatesAccounts);
        Assert.False(blocked.ReinitializesDatabase);
        Assert.Contains(IsolatedSoleDirectorRecoveryBlocker.IndependentDelegationNotVerified, blocked.Blockers);
        Assert.Contains(IsolatedSoleDirectorRecoveryBlocker.OperatorDecisionNotRecorded, blocked.Blockers);
        Assert.Contains(IsolatedSoleDirectorRecoveryBlocker.ResetWindowMissingOrExpired, blocked.Blockers);
        Assert.Contains(IsolatedSoleDirectorRecoveryBlocker.SessionRevocationNotConfirmed, blocked.Blockers);
    }

    private static IsolatedDirectorHandoverEvidence ReadyHandover() => new()
    {
        TenantId = TenantA,
        SuccessorTenantId = TenantA,
        DelegationVerified = true,
        SuccessorAccountReady = true,
        SuccessorLoginVerified = true,
        SuccessorIsActiveDirector = true,
        PredecessorIsStillActiveBeforeHandover = true,
    };

    private static IsolatedSoleDirectorRecoveryEvidence ReadyRecovery() => new()
    {
        TenantId = TenantA,
        IndependentDelegationVerified = true,
        DelegationReference = "delegation-ref",
        OperatorDecisionRecorded = true,
        OperatorDecisionReference = "operator-decision-ref",
        LimitedResetWindowEndsAtUtc = Now.AddHours(2),
        SessionsRevocationConfirmed = true,
        DatabaseContainsExistingUsers = true,
        ReinitializationRequested = false,
    };

    private static void AssertRecoveryBlocked(
        IsolatedSoleDirectorRecoveryEvidence evidence,
        IsolatedSoleDirectorRecoveryBlocker expectedBlocker)
    {
        IsolatedSoleDirectorRecoveryDecision decision =
            IsolatedSoleDirectorRecoveryChecklist.Evaluate(evidence, Now);

        Assert.False(decision.IsLimitedResetAuthorized);
        Assert.Contains(expectedBlocker, decision.Blockers);
        Assert.False(decision.CreatesAccounts);
        Assert.False(decision.ReinitializesDatabase);
    }
}
