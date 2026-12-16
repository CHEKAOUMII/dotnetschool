using Npgsql;
using NpgsqlTypes;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tenancy.Subscriptions;
using Pencil2.Server.Tests.MultiSchool;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Stage-08 entitlement engine (V11/V12/V25/V29): the unified per-tenant
/// evaluator across Legacy / Shadow / Personal / Frozen, the separate
/// Paid / Grant / Trial licence kinds with half-open periods, and the
/// Africa/Casablanca 12-month calendar. Pure cases need no database.
/// Trial allocation and start belong to unit 12A and licence ledger writes
/// to unit 09; here only the stored trial/licence rows are judged. The one
/// PostgreSQL case runs on the disposable loopback fixture (synthetic data
/// only) and proves the Npgsql reader against the integration schema.
/// </summary>
public sealed class DirectorLicense08EntitlementEvaluatorTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid TenantB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid DirectorA = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
    private static readonly Guid DirectorB = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
    private static readonly Guid AssignmentA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AssignmentB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid WorkspaceId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LongBefore = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LongAfter = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------ V25: modes

    private static RegistrySubscriptionRecord LegacyActive(Guid tenantId) => new(
        tenantId, SubscriptionState.Active, LongBefore, LongAfter,
        LongAfter.AddDays(14), LongAfter.AddDays(180), "synthetic-legacy-op", null, 1);

    private static RegistrySubscriptionRecord LegacyExpired(Guid tenantId) => new(
        tenantId, SubscriptionState.Active,
        new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2025, 1, 31, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero),
        "synthetic-legacy-op", null, 1);

    private static DirectorAssignmentSnapshot Assignment(
        string status,
        Guid directorId = default,
        Guid tenantId = default,
        long? localUserId = 7,
        long version = 3,
        DateTimeOffset? startsAt = null,
        DateTimeOffset? endsAt = null,
        Guid id = default) =>
        new(
            id == Guid.Empty ? AssignmentA : id,
            directorId == Guid.Empty ? DirectorA : directorId,
            tenantId == Guid.Empty ? TenantA : tenantId,
            localUserId,
            status,
            version,
            startsAt ?? LongBefore,
            endsAt);

    private static DirectorLicenseSnapshot License(
        string kind,
        DateTimeOffset? startsAt = null,
        DateTimeOffset? endsAt = null,
        Guid directorId = default) =>
        new(
            directorId == Guid.Empty ? DirectorA : directorId,
            kind,
            startsAt ?? LongBefore,
            endsAt ?? LongAfter,
            2,
            Guid.NewGuid());

    private static DirectorEntitlementFacts Facts(
        string? rawMode,
        DirectorAssignmentSnapshot[]? assignments = null,
        DirectorLicenseSnapshot? license = null,
        DirectorTrialSnapshot? trial = null)
    {
        var licenses = new Dictionary<Guid, DirectorLicenseSnapshot?>();
        var trials = new Dictionary<Guid, DirectorTrialSnapshot?>();
        if (license is not null)
        {
            licenses[license.DirectorId] = license;
        }

        if (trial is not null)
        {
            trials[trial.DirectorId] = trial;
        }

        DirectorEntitlementModeSnapshot mode = rawMode is null
            ? DirectorEntitlementModeSnapshot.NotMigrated
            : new DirectorEntitlementModeSnapshot(
                true, DirectorEntitlementModes.Parse(rawMode), rawMode, 4, Guid.NewGuid(), Now);
        return new DirectorEntitlementFacts(
            mode, assignments ?? [], licenses, trials);
    }

    private static DirectorEntitlementFacts PersonalPaidFacts(
        string kind = DirectorLicenseKinds.Paid,
        string assignmentStatus = DirectorAssignmentStatuses.Active,
        DateTimeOffset? assignmentEndsAt = null,
        DateTimeOffset? licenseStartsAt = null,
        DateTimeOffset? licenseEndsAt = null,
        long? localUserId = 7,
        long version = 3)
    {
        DirectorAssignmentSnapshot assignment = Assignment(
            assignmentStatus, localUserId: localUserId, version: version, endsAt: assignmentEndsAt);
        DirectorLicenseSnapshot license = License(kind, licenseStartsAt, licenseEndsAt);
        return new DirectorEntitlementFacts(
            new DirectorEntitlementModeSnapshot(
                true, DirectorEntitlementMode.Personal, DirectorEntitlementModes.Personal, 1, null, Now),
            [assignment],
            new Dictionary<Guid, DirectorLicenseSnapshot?> { [DirectorA] = license },
            new Dictionary<Guid, DirectorTrialSnapshot?>());
    }

    private static DirectorEntitlementDecision Decide(
        DirectorEntitlementFacts facts,
        RegistrySubscriptionRecord? legacy,
        bool isWrite,
        TenantOperationalState operational = TenantOperationalState.Active,
        bool legacyGateEnabled = true,
        DirectorEntitlementEvaluationContext? context = null,
        Guid? tenantId = null) =>
        DirectorEntitlementEvaluator.Decide(
            Now, operational, tenantId ?? TenantA, legacy, legacyGateEnabled, facts, isWrite, context);

    [Fact]
    public void V25LegacyModeLegacyGovernsEvenWhenPersonalExpired()
    {
        DirectorEntitlementFacts facts = Facts(
            DirectorEntitlementModes.Legacy,
            [Assignment(DirectorAssignmentStatuses.Active)],
            License(DirectorLicenseKinds.Paid,
                endsAt: new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero)));

        DirectorEntitlementDecision decision = Decide(facts, LegacyActive(TenantA), isWrite: true);

        Assert.True(decision.Allowed);
        Assert.Equal(DirectorEntitlementMode.Legacy, decision.Mode);
        Assert.Equal(DirectorEntitlementSource.Legacy, decision.GoverningSource);
        Assert.Equal(SubscriptionEnforcementDecisionReason(), decision.ReasonCode);
        Assert.True(decision.PersonalAllowed is false);
        Assert.False(decision.ShadowDiffers);
    }

    private static string SubscriptionEnforcementDecisionReason() =>
        SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, LegacyActive(TenantA), TenantA, Now, true, true).ReasonCode;

    [Fact]
    public void V25LegacyModeMissingSubscriptionDeniesEvenWhenPersonalValid()
    {
        DirectorEntitlementFacts facts = Facts(
            DirectorEntitlementModes.Legacy,
            [Assignment(DirectorAssignmentStatuses.Active)],
            License(DirectorLicenseKinds.Paid));

        DirectorEntitlementDecision decision = Decide(facts, legacy: null, isWrite: true);

        Assert.False(decision.Allowed);
        Assert.Equal(SubscriptionEnforcement.SubscriptionMissingCode, decision.ReasonCode);
        Assert.True(decision.PersonalAllowed);
    }

    [Fact]
    public void V25LegacyModeGateOffKeepsTodaysOperationalDecision()
    {
        DirectorEntitlementFacts facts = Facts(DirectorEntitlementModes.Legacy);

        DirectorEntitlementDecision active = Decide(
            facts, legacy: null, isWrite: true, legacyGateEnabled: false);
        Assert.True(active.Allowed);
        Assert.False(active.GateEnabled);

        DirectorEntitlementDecision suspended = Decide(
            facts, legacy: null, isWrite: true, legacyGateEnabled: false,
            operational: TenantOperationalState.Suspended);
        Assert.False(suspended.Allowed);
        Assert.Equal(SubscriptionEnforcement.GateDisabledOperationalInactiveCode, suspended.ReasonCode);
    }

    [Fact]
    public void V25NoModeRowNotMigratedTenantStaysLegacy()
    {
        DirectorEntitlementDecision decision = Decide(Facts(null), LegacyActive(TenantA), isWrite: true);

        Assert.False(decision.ModeRowPresent);
        Assert.Equal(DirectorEntitlementMode.Legacy, decision.Mode);
        Assert.Equal(DirectorEntitlementSource.Legacy, decision.GoverningSource);
        Assert.True(decision.Allowed);
    }

    [Fact]
    public void V25ShadowModeLegacyGovernsAndDifferenceIsReportedNotLicensed()
    {
        DirectorAssignmentSnapshot assignment = Assignment(DirectorAssignmentStatuses.Active);
        DirectorLicenseSnapshot paid = License(DirectorLicenseKinds.Paid);
        DirectorEntitlementFacts facts = Facts(
            DirectorEntitlementModes.Shadow, [assignment], paid);

        // Legacy expired, personal valid: Shadow must still deny writes.
        DirectorEntitlementDecision write = Decide(facts, LegacyExpired(TenantA), isWrite: true);
        Assert.False(write.Allowed);
        Assert.Equal(DirectorEntitlementSource.Legacy, write.GoverningSource);
        Assert.True(write.PersonalAllowed);
        Assert.False(write.LegacyAllowed);
        Assert.True(write.ShadowDiffers);
        Assert.True(write.IsReadOnlyOutcome);

        DirectorEntitlementDecision read = Decide(facts, LegacyExpired(TenantA), isWrite: false);
        Assert.True(read.Allowed);
        Assert.False(read.ShadowDiffers);

        // Legacy valid, personal expired: Shadow still allows the write.
        DirectorEntitlementFacts expiredPersonal = Facts(
            DirectorEntitlementModes.Shadow, [assignment],
            License(DirectorLicenseKinds.Paid,
                endsAt: new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero)));
        DirectorEntitlementDecision allowedWrite = Decide(expiredPersonal, LegacyActive(TenantA), isWrite: true);
        Assert.True(allowedWrite.Allowed);
        Assert.True(allowedWrite.ShadowDiffers);
        Assert.Equal(DirectorEntitlementReasonCodes.LicenseExpired, allowedWrite.PersonalReasonCode);
    }

    [Fact]
    public void V25PersonalModePersonalGovernsAndLegacyIsIgnored()
    {
        DirectorEntitlementFacts facts = PersonalPaidFacts();

        // Legacy contract missing entirely (would deny): Personal allows.
        DirectorEntitlementDecision decision = Decide(facts, legacy: null, isWrite: true);
        Assert.True(decision.Allowed);
        Assert.Equal(DirectorEntitlementSource.Personal, decision.GoverningSource);
        Assert.Equal(DirectorEntitlementReasonCodes.LicensePaidActive, decision.ReasonCode);
        Assert.Equal(DirectorLicenseKind.Paid, decision.LicenseKind);
        Assert.Equal(DirectorA, decision.DirectorId);
        Assert.Equal(AssignmentA, decision.AssignmentId);
        Assert.Equal(3L, decision.AssignmentVersion);

        // Legacy contract valid (would allow): personal expired denies writes.
        DirectorEntitlementFacts expired = PersonalPaidFacts(
            licenseEndsAt: new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero));
        DirectorEntitlementDecision deniedWrite = Decide(expired, LegacyActive(TenantA), isWrite: true);
        Assert.False(deniedWrite.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.LicenseExpired, deniedWrite.ReasonCode);
    }

    [Fact]
    public void V25FrozenModeStopsReadsAndWrites()
    {
        DirectorEntitlementFacts facts = Facts(
            DirectorEntitlementModes.Frozen,
            [Assignment(DirectorAssignmentStatuses.Active)],
            License(DirectorLicenseKinds.Paid));

        foreach (bool isWrite in new[] { false, true })
        {
            DirectorEntitlementDecision decision = Decide(facts, LegacyActive(TenantA), isWrite);
            Assert.False(decision.Allowed);
            Assert.Equal(DirectorEntitlementSource.Frozen, decision.GoverningSource);
            Assert.Equal(DirectorEntitlementReasonCodes.Frozen, decision.ReasonCode);
        }
    }

    [Fact]
    public void V25UnknownStoredModeFailsClosedCaseSensitively()
    {
        foreach (string rawMode in new[] { "personal", "LEGACY", "Shadow ", string.Empty })
        {
            DirectorEntitlementFacts facts = Facts(
                rawMode,
                [Assignment(DirectorAssignmentStatuses.Active)],
                License(DirectorLicenseKinds.Paid));

            DirectorEntitlementDecision decision = Decide(facts, LegacyActive(TenantA), isWrite: false);
            Assert.False(decision.Allowed);
            Assert.Equal(DirectorEntitlementMode.Unknown, decision.Mode);
            Assert.Equal(DirectorEntitlementReasonCodes.ModeUnknown, decision.ReasonCode);
        }
    }

    // -------------------------------------------- V12: personal entitlement

    [Fact]
    public void V12PersonalExpiredReadAllowedWriteDeniedWithReadOnlyOutcome()
    {
        DirectorEntitlementFacts facts = PersonalPaidFacts(
            licenseEndsAt: new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero));

        DirectorEntitlementDecision read = Decide(facts, legacy: null, isWrite: false);
        Assert.True(read.Allowed);
        Assert.True(read.IsReadOnlyOutcome);
        Assert.Equal(DirectorEntitlementReasonCodes.LicenseExpired, read.ReasonCode);

        // Every write shape is denied, office-binding creation included:
        // the write policy routes those rows through isWrite:true (covered
        // in Batch15SubscriptionWriteCoverageTests).
        DirectorEntitlementDecision write = Decide(facts, legacy: null, isWrite: true);
        Assert.False(write.Allowed);
        Assert.True(write.IsReadOnlyOutcome);
    }

    [Fact]
    public void V12PersonalGrantAllowsFullWorkAndStaysDistinctFromPaid()
    {
        DirectorEntitlementFacts facts = PersonalPaidFacts(kind: DirectorLicenseKinds.Grant);

        DirectorEntitlementDecision decision = Decide(facts, legacy: null, isWrite: true);

        Assert.True(decision.Allowed);
        Assert.Equal(DirectorLicenseKind.Grant, decision.LicenseKind);
        Assert.Equal(DirectorEntitlementReasonCodes.LicenseGrantActive, decision.ReasonCode);
    }

    [Fact]
    public void V12PersonalTrialLicenceNeverOpensTheSchool()
    {
        DirectorEntitlementFacts facts = PersonalPaidFacts(kind: DirectorLicenseKinds.Trial);

        foreach (bool isWrite in new[] { false, true })
        {
            DirectorEntitlementDecision decision = Decide(facts, legacy: null, isWrite);
            Assert.False(decision.Allowed);
            Assert.Equal(DirectorEntitlementReasonCodes.TrialDoesNotOpenSchool, decision.ReasonCode);
            Assert.Equal(DirectorLicenseKind.Trial, decision.LicenseKind);
        }
    }

    [Fact]
    public void V12PersonalPeriodIsHalfOpenStartInclusiveEndExclusive()
    {
        // At the exact start instant the licence covers; at the exact end
        // instant it has expired (read-only outcome, writes denied).
        DirectorEntitlementFacts atStart = PersonalPaidFacts(licenseStartsAt: Now);
        Assert.True(Decide(atStart, legacy: null, isWrite: true).Allowed);

        DirectorEntitlementFacts atEnd = PersonalPaidFacts(licenseEndsAt: Now);
        DirectorEntitlementDecision endWrite = Decide(atEnd, legacy: null, isWrite: true);
        Assert.False(endWrite.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.LicenseExpired, endWrite.ReasonCode);
        Assert.True(Decide(atEnd, legacy: null, isWrite: false).Allowed);

        DirectorEntitlementFacts tickBeforeEnd = PersonalPaidFacts(
            licenseEndsAt: Now.AddTicks(1));
        Assert.True(Decide(tickBeforeEnd, legacy: null, isWrite: true).Allowed);
    }

    [Fact]
    public void V12PersonalNotStartedAndMissingLicenceDenyReadsToo()
    {
        DirectorEntitlementFacts future = PersonalPaidFacts(
            licenseStartsAt: Now.AddDays(1), licenseEndsAt: Now.AddDays(90));
        DirectorEntitlementDecision notStarted = Decide(future, legacy: null, isWrite: false);
        Assert.False(notStarted.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.LicenseNotStarted, notStarted.ReasonCode);

        DirectorEntitlementFacts noLicense = new(
            new DirectorEntitlementModeSnapshot(
                true, DirectorEntitlementMode.Personal, DirectorEntitlementModes.Personal, 1, null, Now),
            [Assignment(DirectorAssignmentStatuses.Active)],
            new Dictionary<Guid, DirectorLicenseSnapshot?>(),
            new Dictionary<Guid, DirectorTrialSnapshot?>());
        DirectorEntitlementDecision missing = Decide(noLicense, legacy: null, isWrite: false);
        Assert.False(missing.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.LicenseMissing, missing.ReasonCode);
    }

    [Fact]
    public void V12PersonalOperationalSuspensionWinsOverValidPaidLicence()
    {
        DirectorEntitlementDecision decision = Decide(
            PersonalPaidFacts(), legacy: null, isWrite: true,
            operational: TenantOperationalState.Suspended);

        Assert.False(decision.Allowed);
        Assert.Equal("OperationalSuspended", decision.ReasonCode);
    }

    [Fact]
    public void V12PersonalVerifiedAssignmentGrantsNothing()
    {
        DirectorEntitlementDecision decision = Decide(
            PersonalPaidFacts(assignmentStatus: DirectorAssignmentStatuses.Verified),
            legacy: null, isWrite: true);

        Assert.False(decision.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.AssignmentNotActive, decision.ReasonCode);
    }

    [Fact]
    public void V12PersonalEndingAssignmentAllowsOnlyBeforeCutoff()
    {
        DirectorEntitlementFacts beforeCutoff = PersonalPaidFacts(
            assignmentStatus: DirectorAssignmentStatuses.Ending,
            assignmentEndsAt: Now.AddDays(1));
        Assert.True(Decide(beforeCutoff, legacy: null, isWrite: true).Allowed);

        DirectorEntitlementFacts atCutoff = PersonalPaidFacts(
            assignmentStatus: DirectorAssignmentStatuses.Ending,
            assignmentEndsAt: Now);
        DirectorEntitlementDecision at = Decide(atCutoff, legacy: null, isWrite: false);
        Assert.False(at.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.AssignmentEnded, at.ReasonCode);

        DirectorEntitlementFacts noCutoff = PersonalPaidFacts(
            assignmentStatus: DirectorAssignmentStatuses.Ending, assignmentEndsAt: null);
        DirectorEntitlementDecision missingCutoff = Decide(noCutoff, legacy: null, isWrite: true);
        Assert.False(missingCutoff.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.AssignmentEndingWithoutCutoff, missingCutoff.ReasonCode);
    }

    [Fact]
    public void V12PersonalActiveAssignmentPastEndByTimeDeniesBeforeWorkerReacts()
    {
        DirectorEntitlementFacts facts = PersonalPaidFacts(assignmentEndsAt: Now.AddSeconds(-1));

        DirectorEntitlementDecision decision = Decide(facts, legacy: null, isWrite: false);

        Assert.False(decision.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.AssignmentEnded, decision.ReasonCode);
    }

    [Fact]
    public void V12PersonalMultipleGrantingAssignmentsFailClosed()
    {
        DirectorAssignmentSnapshot first = Assignment(DirectorAssignmentStatuses.Active);
        DirectorAssignmentSnapshot second = Assignment(
            DirectorAssignmentStatuses.Active, directorId: DirectorB, id: AssignmentB);
        var facts = new DirectorEntitlementFacts(
            new DirectorEntitlementModeSnapshot(
                true, DirectorEntitlementMode.Personal, DirectorEntitlementModes.Personal, 1, null, Now),
            [first, second],
            new Dictionary<Guid, DirectorLicenseSnapshot?>
            {
                [DirectorA] = License(DirectorLicenseKinds.Paid),
                [DirectorB] = License(DirectorLicenseKinds.Paid, directorId: DirectorB),
            },
            new Dictionary<Guid, DirectorTrialSnapshot?>());

        DirectorEntitlementDecision decision = Decide(facts, legacy: null, isWrite: true);

        Assert.False(decision.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.MultipleGrantingAssignments, decision.ReasonCode);
    }

    [Fact]
    public void V12PersonalSessionPinsMismatchDeniesMatchAllows()
    {
        DirectorEntitlementFacts facts = PersonalPaidFacts();

        var matching = new DirectorEntitlementEvaluationContext(
            ExpectedDirectorId: DirectorA, ExpectedLocalUserId: 7, ExpectedAssignmentVersion: 3);
        Assert.True(Decide(facts, legacy: null, isWrite: true, context: matching).Allowed);

        DirectorEntitlementDecision wrongDirector = Decide(
            facts, legacy: null, isWrite: true,
            context: new DirectorEntitlementEvaluationContext(ExpectedDirectorId: DirectorB));
        Assert.False(wrongDirector.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.AssignmentDirectorMismatch, wrongDirector.ReasonCode);

        DirectorEntitlementDecision wrongUser = Decide(
            facts, legacy: null, isWrite: true,
            context: new DirectorEntitlementEvaluationContext(ExpectedLocalUserId: 99));
        Assert.False(wrongUser.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.AssignmentLocalUserMismatch, wrongUser.ReasonCode);

        DirectorEntitlementDecision wrongVersion = Decide(
            facts, legacy: null, isWrite: true,
            context: new DirectorEntitlementEvaluationContext(ExpectedAssignmentVersion: 2));
        Assert.False(wrongVersion.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.AssignmentVersionMismatch, wrongVersion.ReasonCode);
        Assert.Equal(3, wrongVersion.AssignmentVersion);
    }

    [Fact]
    public void V12PersonalForeignTenantAssignmentIsIgnored()
    {
        DirectorEntitlementFacts facts = Facts(
            DirectorEntitlementModes.Personal,
            [Assignment(DirectorAssignmentStatuses.Active, tenantId: TenantB)],
            License(DirectorLicenseKinds.Paid));

        DirectorEntitlementDecision decision = Decide(facts, legacy: null, isWrite: false);

        Assert.False(decision.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.AssignmentMissing, decision.ReasonCode);
    }

    [Fact]
    public void V12EvaluatorRejectsEmptyTenantId()
    {
        Assert.Throws<ArgumentException>(() => Decide(
            PersonalPaidFacts(), legacy: null, isWrite: true, tenantId: Guid.Empty));
    }

    // --------------------------------------------------------- V11: trial

    private static DirectorTrialSnapshot Trial(
        string status,
        DateTimeOffset? startsAt = null,
        DateTimeOffset? endsAt = null,
        Guid directorId = default) =>
        new(
            directorId == Guid.Empty ? DirectorA : directorId,
            TenantA,
            WorkspaceId,
            status,
            startsAt ?? LongBefore,
            endsAt ?? LongBefore.AddDays(30),
            1);

    [Fact]
    public void V11TrialActiveInsideWindowAllowsExactThirtyDayPeriod()
    {
        var start = new DateTimeOffset(2026, 6, 1, 8, 30, 0, TimeSpan.Zero);
        DateTimeOffset end = DirectorCalendar.AddTrialEnd(start);
        Assert.Equal(TimeSpan.FromDays(30), end - start);
        Assert.Equal(start.AddHours(720), end);

        DirectorTrialSnapshot trial = Trial(DirectorTrialStatuses.TrialActive, start, end);
        DirectorTrialDecision decision = DirectorEntitlementEvaluator.DecideTrialWorkspace(
            Now, DirectorA, WorkspaceId, trial, license: null,
            Assignment(DirectorAssignmentStatuses.Verified));

        Assert.True(decision.Allowed);
        Assert.Equal(DirectorTrialStatuses.TrialActive, decision.ReasonCode);
        Assert.Equal(end, decision.TrialEndsAtUtc);
        Assert.Equal(WorkspaceId, decision.WorkspaceId);
    }

    [Fact]
    public void V11TrialWindowBoundariesStartInclusiveEndExclusive()
    {
        var start = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset end = start.AddDays(30);
        DirectorTrialSnapshot trial = Trial(DirectorTrialStatuses.TrialActive, start, end);

        Assert.True(DirectorEntitlementEvaluator.DecideTrialWorkspace(
            start, DirectorA, WorkspaceId, trial, null, null).Allowed);
        Assert.True(DirectorEntitlementEvaluator.DecideTrialWorkspace(
            end.AddSeconds(-1), DirectorA, WorkspaceId, trial, null, null).Allowed);

        DirectorTrialDecision atEnd = DirectorEntitlementEvaluator.DecideTrialWorkspace(
            end, DirectorA, WorkspaceId, trial, null, null);
        Assert.False(atEnd.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.TrialExpiredCode, atEnd.ReasonCode);

        DirectorTrialDecision before = DirectorEntitlementEvaluator.DecideTrialWorkspace(
            start.AddSeconds(-1), DirectorA, WorkspaceId, trial, null, null);
        Assert.False(before.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.TrialNotStarted, before.ReasonCode);
    }

    [Fact]
    public void V11TrialThirtyDaysAcrossLeapFebruaryIsExactHours()
    {
        var start = new DateTimeOffset(2028, 2, 15, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset end = DirectorCalendar.AddTrialEnd(start);

        Assert.Equal(new DateTimeOffset(2028, 3, 16, 0, 0, 0, TimeSpan.Zero), end);
        Assert.Equal(TimeSpan.FromHours(720), end - start);
    }

    [Fact]
    public void V11TrialNotStartedOrInactiveStatusesDenyWithoutAllowing()
    {
        (string Status, string Code)[] cases =
        [
            ("Ready", DirectorEntitlementReasonCodes.TrialNotStarted),
            ("Eligible", DirectorEntitlementReasonCodes.TrialNotStarted),
            ("WaitingForCapacity", DirectorEntitlementReasonCodes.TrialNotActive),
            ("TrialReview", DirectorEntitlementReasonCodes.TrialNotActive),
            (DirectorTrialStatuses.TrialExpired, DirectorEntitlementReasonCodes.TrialExpiredCode),
            (DirectorTrialStatuses.ConversionPending, DirectorEntitlementReasonCodes.TrialNotActive),
            ("Denied", DirectorEntitlementReasonCodes.TrialNotActive),
            ("Converted", DirectorEntitlementReasonCodes.TrialNotActive),
            ("Ended", DirectorEntitlementReasonCodes.TrialExpiredCode),
            ("Bogus", DirectorEntitlementReasonCodes.TrialStatusUnknown),
        ];

        foreach ((string status, string code) in cases)
        {
            DirectorTrialDecision decision = DirectorEntitlementEvaluator.DecideTrialWorkspace(
                Now, DirectorA, WorkspaceId, Trial(status), null, null);
            Assert.False(decision.Allowed);
            Assert.Equal(code, decision.ReasonCode);
        }
    }

    [Fact]
    public void V11TrialMissingMismatchedOrDatelessFailClosed()
    {
        DirectorTrialDecision missing = DirectorEntitlementEvaluator.DecideTrialWorkspace(
            Now, DirectorA, WorkspaceId, trial: null, null, null);
        Assert.False(missing.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.TrialMissing, missing.ReasonCode);

        DirectorTrialDecision wrongDirector = DirectorEntitlementEvaluator.DecideTrialWorkspace(
            Now, DirectorB, WorkspaceId, Trial(DirectorTrialStatuses.TrialActive), null, null);
        Assert.False(wrongDirector.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.TrialDirectorMismatch, wrongDirector.ReasonCode);

        DirectorTrialDecision wrongWorkspace = DirectorEntitlementEvaluator.DecideTrialWorkspace(
            Now, DirectorA, Guid.NewGuid(), Trial(DirectorTrialStatuses.TrialActive), null, null);
        Assert.False(wrongWorkspace.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.TrialWorkspaceMismatch, wrongWorkspace.ReasonCode);

        DirectorTrialDecision dateless = DirectorEntitlementEvaluator.DecideTrialWorkspace(
            Now, DirectorA, WorkspaceId,
            new DirectorTrialSnapshot(
                DirectorA, TenantA, WorkspaceId, DirectorTrialStatuses.TrialActive, null, null, 1),
            null, null);
        Assert.False(dateless.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.TrialContractInvalid, dateless.ReasonCode);
    }

    [Fact]
    public void V11TrialLicenceProjectionOutsideWindowFailsClosed()
    {
        DirectorTrialSnapshot trial = Trial(DirectorTrialStatuses.TrialActive);
        DirectorLicenseSnapshot staleProjection = License(
            DirectorLicenseKinds.Trial,
            startsAt: LongBefore, endsAt: LongBefore.AddDays(10));

        DirectorTrialDecision decision = DirectorEntitlementEvaluator.DecideTrialWorkspace(
            Now, DirectorA, WorkspaceId, trial, staleProjection, null);

        Assert.False(decision.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.TrialExpiredCode, decision.ReasonCode);
        Assert.Equal(DirectorLicenseKind.Trial, decision.LicenseKind);
    }

    // ------------------------------------------------------ V29: calendar

    private static TimeZoneInfo Casablanca() =>
        TimeZoneInfo.TryFindSystemTimeZoneById(DirectorCalendar.ZoneId, out TimeZoneInfo? zone) && zone is not null
            ? zone
            : TimeZoneInfo.FindSystemTimeZoneById("Morocco Standard Time");

    private static DateTimeOffset WallToUtc(TimeZoneInfo zone, DateTime wall)
    {
        Assert.False(zone.IsInvalidTime(wall), $"Wall {wall:O} must be unambiguous in this tzdata.");
        Assert.False(zone.IsAmbiguousTime(wall), $"Wall {wall:O} must be unambiguous in this tzdata.");
        return new DateTimeOffset(wall, zone.GetUtcOffset(wall)).ToUniversalTime();
    }

    [Fact]
    public void V29AddYearPreservesCasablancaWallClockAndReturnsUtc()
    {
        TimeZoneInfo zone = Casablanca();
        var wall = new DateTime(2026, 1, 15, 11, 0, 0, DateTimeKind.Unspecified);
        DateTimeOffset start = WallToUtc(zone, wall);

        DateTimeOffset result = DirectorCalendar.AddYear(start);

        Assert.Equal(TimeSpan.Zero, result.Offset);
        DateTimeOffset localResult = TimeZoneInfo.ConvertTime(result, zone);
        Assert.Equal(wall.AddYears(1), localResult.DateTime);
    }

    [Fact]
    public void V29AddYearFeb29ClampsToLastValidDayOfFebruary()
    {
        TimeZoneInfo zone = Casablanca();
        var wall = new DateTime(2028, 2, 29, 10, 0, 0, DateTimeKind.Unspecified);
        DateTimeOffset start = WallToUtc(zone, wall);

        DateTimeOffset result = DirectorCalendar.AddYear(start);

        DateTimeOffset localResult = TimeZoneInfo.ConvertTime(result, zone);
        Assert.Equal(new DateTime(2029, 2, 28, 10, 0, 0), localResult.DateTime);
        Assert.Equal(TimeSpan.Zero, result.Offset);
    }

    [Fact]
    public void V29LastValidLocalDateMidnightEndIsPreviousDayNoonEndIsSameDay()
    {
        TimeZoneInfo zone = Casablanca();

        DateTimeOffset midnightEnd = WallToUtc(zone, new DateTime(2027, 1, 16, 0, 0, 0));
        Assert.Equal(new DateOnly(2027, 1, 15), DirectorCalendar.LastValidLocalDate(midnightEnd));

        DateTimeOffset noonEnd = WallToUtc(zone, new DateTime(2027, 1, 15, 12, 0, 0));
        Assert.Equal(new DateOnly(2027, 1, 15), DirectorCalendar.LastValidLocalDate(noonEnd));

        DateTimeOffset justAfterMidnight = WallToUtc(zone, new DateTime(2027, 1, 16, 0, 0, 1));
        Assert.Equal(new DateOnly(2027, 1, 16), DirectorCalendar.LastValidLocalDate(justAfterMidnight));
    }

    // The Windows and IANA rules can model Ramadan with opposite signs.
    // Locate actual local gaps/folds rather than assuming a positive DST delta.
    private static DateTime FindWallTime(TimeZoneInfo zone, bool gap)
    {
        for (var day = new DateTime(2024, 1, 1); day.Year <= 2032; day = day.AddDays(1))
        {
            for (int hour = 0; hour < 24; hour++)
            {
                DateTime wall = day.AddHours(hour).AddMinutes(30);
                DateTime previous = wall.AddYears(-1);
                if ((gap ? zone.IsInvalidTime(wall) : zone.IsAmbiguousTime(wall))
                    && !zone.IsInvalidTime(previous) && !zone.IsAmbiguousTime(previous))
                {
                    return wall;
                }
            }
        }

        throw new InvalidOperationException("Casablanca transition not found in local tzdata.");
    }

    [Fact]
    public void V29AddYearGapWallTimeUsesFirstValidLocalTimeAfterGap()
    {
        TimeZoneInfo zone = Casablanca();
        DateTime gapWall = FindWallTime(zone, gap: true);
        Assert.True(zone.IsInvalidTime(gapWall), $"Wall {gapWall:O} must fall in the gap.");

        DateTime startWall = gapWall.AddYears(-1);
        Assert.False(zone.IsInvalidTime(startWall));
        Assert.False(zone.IsAmbiguousTime(startWall));
        DateTimeOffset start = new DateTimeOffset(startWall, zone.GetUtcOffset(startWall)).ToUniversalTime();

        DateTimeOffset result = DirectorCalendar.AddYear(start);

        DateTime firstValidWall = gapWall;
        while (zone.IsInvalidTime(firstValidWall))
        {
            firstValidWall = firstValidWall.AddMinutes(1);
        }
        DateTimeOffset expected =
            new DateTimeOffset(firstValidWall, zone.GetUtcOffset(firstValidWall)).ToUniversalTime();
        Assert.Equal(expected, result);
        Assert.Equal(firstValidWall, TimeZoneInfo.ConvertTime(result, zone).DateTime);
        Assert.Equal(TimeSpan.Zero, result.Offset);
    }

    [Fact]
    public void V29AddYearAmbiguousWallTimeUsesFirstOccurrence()
    {
        TimeZoneInfo zone = Casablanca();
        DateTime ambiguousWall = FindWallTime(zone, gap: false);
        Assert.True(zone.IsAmbiguousTime(ambiguousWall), $"Wall {ambiguousWall:O} must be ambiguous.");

        DateTime startWall = ambiguousWall.AddYears(-1);
        Assert.False(zone.IsInvalidTime(startWall));
        Assert.False(zone.IsAmbiguousTime(startWall));
        DateTimeOffset start = new DateTimeOffset(startWall, zone.GetUtcOffset(startWall)).ToUniversalTime();

        DateTimeOffset result = DirectorCalendar.AddYear(start);

        TimeSpan[] offsets = zone.GetAmbiguousTimeOffsets(ambiguousWall);
        DateTimeOffset firstOccurrence =
            new DateTimeOffset(ambiguousWall, offsets.Max()).ToUniversalTime();
        DateTimeOffset secondOccurrence =
            new DateTimeOffset(ambiguousWall, offsets.Min()).ToUniversalTime();
        Assert.Equal(firstOccurrence, result);
        Assert.NotEqual(secondOccurrence, result);
    }

    [Fact]
    public void DecideTrialTenantGovernsOpenReadWriteAndExpiryWithoutLegacySubscription()
    {
        Guid trialId = Guid.NewGuid();
        Guid workspaceId = WorkspaceId;
        Guid directorId = DirectorA;
        Guid schoolId = TenantA;

        var activeAssignment = new DirectorAssignmentSnapshot(
            Guid.NewGuid(), directorId, schoolId, null, DirectorAssignmentStatuses.Active, 1, null, null);
        var activeTrial = new DirectorTrialSnapshot(
            directorId, schoolId, workspaceId, DirectorTrialStatuses.TrialActive, LongBefore, LongAfter, 1);
        var readyTrial = new DirectorTrialSnapshot(
            directorId, schoolId, workspaceId, DirectorTrialStatuses.Ready, null, null, 1);
        var expiredTrial = new DirectorTrialSnapshot(
            directorId, schoolId, workspaceId, DirectorTrialStatuses.TrialActive, LongBefore, Now, 1);

        // Ready allows read only inside explicit ReadyOpen flow, never regular reads/writes.
        DirectorEntitlementDecision readyOpen = DirectorEntitlementEvaluator.DecideTrialTenant(
            Now, TenantOperationalState.Active, workspaceId,
            new DirectorTrialTenantFacts(readyTrial, activeAssignment, true, null),
            isWrite: false, allowReadyOpen: true);
        DirectorEntitlementDecision readyWrite = DirectorEntitlementEvaluator.DecideTrialTenant(
            Now, TenantOperationalState.Active, workspaceId,
            new DirectorTrialTenantFacts(readyTrial, activeAssignment, true, null),
            isWrite: true, allowReadyOpen: true);
        Assert.True(readyOpen.Allowed);
        Assert.False(readyWrite.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.TrialNotStarted, readyWrite.ReasonCode);

        // Active trial allows both read and write without any Paid license or legacy subscription.
        DirectorEntitlementDecision activeWrite = DirectorEntitlementEvaluator.DecideTrialTenant(
            Now, TenantOperationalState.Active, workspaceId,
            new DirectorTrialTenantFacts(activeTrial, activeAssignment, true, null),
            isWrite: true);
        Assert.True(activeWrite.Allowed);
        Assert.Equal(DirectorTrialStatuses.TrialActive, activeWrite.ReasonCode);
        Assert.Equal(DirectorEntitlementSource.Personal, activeWrite.GoverningSource);

        // At exclusive trial expiry, both reads and writes fail closed.
        DirectorEntitlementDecision expiredRead = DirectorEntitlementEvaluator.DecideTrialTenant(
            Now, TenantOperationalState.Active, workspaceId,
            new DirectorTrialTenantFacts(expiredTrial, activeAssignment, true, null),
            isWrite: false);
        Assert.False(expiredRead.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.TrialExpiredCode, expiredRead.ReasonCode);

        // Ended assignment or active Paid license blocks trial slot access.
        var endedAssignment = activeAssignment with { Status = DirectorAssignmentStatuses.Ending, EndsAtUtc = Now };
        DirectorEntitlementDecision assignmentEnded = DirectorEntitlementEvaluator.DecideTrialTenant(
            Now, TenantOperationalState.Active, workspaceId,
            new DirectorTrialTenantFacts(activeTrial, endedAssignment, true, null),
            isWrite: false);
        Assert.False(assignmentEnded.Allowed);

        var paidLicense = new DirectorLicenseSnapshot(
            directorId, "Paid", LongBefore, LongAfter, 1, trialId);
        DirectorEntitlementDecision superseded = DirectorEntitlementEvaluator.DecideTrialTenant(
            Now, TenantOperationalState.Active, workspaceId,
            new DirectorTrialTenantFacts(activeTrial, activeAssignment, true, paidLicense),
            isWrite: true);
        Assert.False(superseded.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.TrialNotActive, superseded.ReasonCode);

        // Missing trial row fails closed.
        DirectorEntitlementDecision missing = DirectorEntitlementEvaluator.DecideTrialTenant(
            Now, TenantOperationalState.Active, workspaceId,
            new DirectorTrialTenantFacts(null, null, false, null),
            isWrite: false);
        Assert.False(missing.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.TrialMissing, missing.ReasonCode);
    }

    // ------------------------------------------------- store over PostgreSQL

    [MultiSchoolPostgreSqlFact]
    public async Task StoreLoadsModeAssignmentLicenceAndTrialAndEvaluatorGoverns()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        await using (var setup = new NpgsqlCommand("""
            CREATE SCHEMA IF NOT EXISTS director;
            DROP TABLE IF EXISTS director.entitlement_sources;
            DROP TABLE IF EXISTS director.assignments;
            DROP TABLE IF EXISTS director.licenses;
            DROP TABLE IF EXISTS director.trials;
            CREATE TABLE director.entitlement_sources(
                tenant_id uuid primary key, mode text, revision bigint default 1,
                migration_operation_id uuid unique null, switched_at timestamptz null);
            CREATE TABLE director.assignments(
                id uuid primary key, director_id uuid, tenant_id uuid, local_user_id bigint null,
                status text, version bigint default 1, starts_at timestamptz null, ends_at timestamptz null);
            CREATE TABLE director.licenses(
                director_id uuid primary key, kind text, starts_at timestamptz, ends_at timestamptz,
                revision bigint default 1, operation_id uuid unique);
            CREATE TABLE director.trials(
                director_id uuid primary key, tenant_id uuid, workspace_id uuid unique, status text,
                starts_at timestamptz null, ends_at timestamptz null, revision bigint default 1);
            """, connection))
        {
            await setup.ExecuteNonQueryAsync();
        }

        Guid tenantId = Guid.NewGuid();
        Guid directorId = Guid.NewGuid();
        Guid assignmentId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO director.entitlement_sources (tenant_id, mode) VALUES (@tenant_id, 'Personal');
            INSERT INTO director.assignments
                (id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at)
            VALUES (@assignment_id, @director_id, @tenant_id, 7, 'Active', 3, @start, NULL);
            INSERT INTO director.licenses
                (director_id, kind, starts_at, ends_at, revision, operation_id)
            VALUES (@director_id, 'Paid', @start, @end, 2, @operation_id);
            INSERT INTO director.trials
                (director_id, tenant_id, workspace_id, status, starts_at, ends_at)
            VALUES (@director_id, @tenant_id, @workspace_id, 'TrialActive', @start, @trial_end);
            """, connection))
        {
            insert.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            insert.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = directorId });
            insert.Parameters.Add(new NpgsqlParameter("assignment_id", NpgsqlDbType.Uuid) { Value = assignmentId });
            insert.Parameters.Add(new NpgsqlParameter("workspace_id", NpgsqlDbType.Uuid) { Value = WorkspaceId });
            insert.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId });
            insert.Parameters.Add(new NpgsqlParameter("start", NpgsqlDbType.TimestampTz) { Value = LongBefore });
            insert.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.TimestampTz) { Value = LongAfter });
            insert.Parameters.Add(new NpgsqlParameter("trial_end", NpgsqlDbType.TimestampTz)
            {
                Value = LongBefore.AddDays(30),
            });
            await insert.ExecuteNonQueryAsync();
        }

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        var store = new DirectorEntitlementStore(source);
        DirectorEntitlementFacts facts = await store.LoadForTenantAsync(tenantId);

        Assert.True(facts.Mode.RowPresent);
        Assert.Equal(DirectorEntitlementMode.Personal, facts.Mode.Mode);
        Assert.Single(facts.Assignments);
        Assert.Equal(assignmentId, facts.Assignments[0].Id);
        Assert.Equal(DirectorLicenseKind.Paid, facts.LicensesByDirector[directorId]?.Kind);
        Assert.Equal(DirectorTrialStatuses.TrialActive, facts.TrialsByDirector[directorId]?.Status);

        DirectorEntitlementDecision decision = DirectorEntitlementEvaluator.Decide(
            Now, TenantOperationalState.Active, tenantId, legacySubscription: null,
            legacyGateEnabled: true, facts, isWrite: true);
        Assert.True(decision.Allowed);
        Assert.Equal(DirectorEntitlementReasonCodes.LicensePaidActive, decision.ReasonCode);

        // Unknown tenant: not migrated -> Legacy mode row absent.
        DirectorEntitlementFacts unknown = await store.LoadForTenantAsync(Guid.NewGuid());
        Assert.False(unknown.Mode.RowPresent);
        Assert.Equal(DirectorEntitlementMode.Legacy, unknown.Mode.Mode);
        Assert.Empty(unknown.Assignments);
    }
}
