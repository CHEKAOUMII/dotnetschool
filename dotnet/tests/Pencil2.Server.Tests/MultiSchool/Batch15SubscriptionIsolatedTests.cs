using System.Text;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Pure batch-15 tests (no database, no HTTP): subscription decision above
/// the operational state, platform/school identity separation, and export
/// manifest integrity. All identifiers and payloads are synthetic. These
/// tests exercise isolated types that are not wired to the tenant router.
/// </summary>
public sealed class Batch15SubscriptionIsolatedTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid UserId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OperatorId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly DateTimeOffset PeriodStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = new(2026, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GraceEnd = new(2026, 7, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RetentionEnd = new(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MidPeriod = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private static SubscriptionSnapshotIsolated Snapshot(
        SubscriptionState storedState = SubscriptionState.Active,
        DateTimeOffset? periodStart = null,
        DateTimeOffset? periodEnd = null,
        DateTimeOffset? graceEnd = null,
        DateTimeOffset? retentionEnd = null,
        string? lastRenewalOperationId = null) =>
        new(
            TenantA,
            storedState,
            periodStart ?? PeriodStart,
            periodEnd ?? PeriodEnd,
            graceEnd ?? GraceEnd,
            retentionEnd ?? RetentionEnd,
            lastRenewalOperationId);

    private static SubscriptionDecisionResultIsolated Evaluate(
        DateTimeOffset nowUtc,
        TenantOperationalState operationalState,
        SubscriptionSnapshotIsolated subscription,
        SubscriptionOperationKind operationKind) =>
        SubscriptionDecisionIsolated.Evaluate(nowUtc, operationalState, subscription, operationKind);

    private sealed class FakeSubscriptionClock : ISubscriptionClock
    {
        public FakeSubscriptionClock(DateTimeOffset utcNow) => UtcNow = utcNow;

        public DateTimeOffset UtcNow { get; set; }
    }

    // ---------------------------------------------------------------- decision

    [Fact]
    public void ActiveTenantWithActiveSubscriptionAllowsNormalWork()
    {
        SubscriptionDecisionResultIsolated decision = Evaluate(
            MidPeriod, TenantOperationalState.Active, Snapshot(), SubscriptionOperationKind.BusinessWrite);

        Assert.Equal(SubscriptionAccessOutcome.NormalWork, decision.Outcome);
        Assert.Equal(SubscriptionDecisionReason.OperationalActiveSubscriptionActive, decision.Reason);
        Assert.Equal(SubscriptionState.Active, decision.EffectiveSubscriptionState);
        Assert.True(decision.CanPerform);
        Assert.False(decision.IsGraceWarningRequired);
        Assert.False(decision.DeletesDataAutomatically);
    }

    [Fact]
    public void StoredGraceInsidePeriodAllowsWorkWithDirecteurWarning()
    {
        SubscriptionDecisionResultIsolated decision = Evaluate(
            MidPeriod,
            TenantOperationalState.Active,
            Snapshot(SubscriptionState.Grace),
            SubscriptionOperationKind.ImportCommit);

        Assert.Equal(SubscriptionAccessOutcome.WorkWithGraceWarning, decision.Outcome);
        Assert.Equal(SubscriptionDecisionReason.SubscriptionGracePeriod, decision.Reason);
        Assert.True(decision.IsGraceWarningRequired);
        Assert.True(decision.CanPerform);
    }

    [Fact]
    public void ClockCrossingExpiryAndGraceTransitionsActiveThenGraceThenReadOnly()
    {
        FakeSubscriptionClock clock = new(new DateTimeOffset(2026, 6, 29, 0, 0, 0, TimeSpan.Zero));
        SubscriptionSnapshotIsolated snapshot = Snapshot();

        SubscriptionDecisionResultIsolated active = SubscriptionDecisionIsolated.Evaluate(
            clock, TenantOperationalState.Active, snapshot, SubscriptionOperationKind.BusinessWrite);
        Assert.Equal(SubscriptionAccessOutcome.NormalWork, active.Outcome);
        Assert.True(active.CanPerform);

        clock.UtcNow = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
        SubscriptionDecisionResultIsolated grace = SubscriptionDecisionIsolated.Evaluate(
            clock, TenantOperationalState.Active, snapshot, SubscriptionOperationKind.BusinessWrite);
        Assert.Equal(SubscriptionAccessOutcome.WorkWithGraceWarning, grace.Outcome);
        Assert.True(grace.IsGraceWarningRequired);
        Assert.True(grace.CanPerform);

        clock.UtcNow = new DateTimeOffset(2026, 7, 15, 0, 0, 0, TimeSpan.Zero);
        SubscriptionDecisionResultIsolated readOnly = SubscriptionDecisionIsolated.Evaluate(
            clock, TenantOperationalState.Active, snapshot, SubscriptionOperationKind.BusinessWrite);
        Assert.Equal(SubscriptionAccessOutcome.ReadOnly, readOnly.Outcome);
        Assert.False(readOnly.CanPerform);
    }

    [Theory]
    [InlineData(SubscriptionOperationKind.Read, true)]
    [InlineData(SubscriptionOperationKind.AuthorizedExport, true)]
    [InlineData(SubscriptionOperationKind.FullExport, true)]
    [InlineData(SubscriptionOperationKind.Authentication, true)]
    [InlineData(SubscriptionOperationKind.AuditWrite, true)]
    [InlineData(SubscriptionOperationKind.Backup, true)]
    [InlineData(SubscriptionOperationKind.SideEffectRead, false)]
    [InlineData(SubscriptionOperationKind.BusinessWrite, false)]
    [InlineData(SubscriptionOperationKind.ImportPreview, false)]
    [InlineData(SubscriptionOperationKind.ImportCommit, false)]
    [InlineData(SubscriptionOperationKind.Approval, false)]
    [InlineData(SubscriptionOperationKind.BackgroundWrite, false)]
    public void ExpiredSubscriptionReadOnlyOutcomeOperationMatrix(SubscriptionOperationKind operationKind, bool expected)
    {
        DateTimeOffset afterGrace = new(2026, 7, 15, 0, 0, 0, TimeSpan.Zero);
        SubscriptionDecisionResultIsolated decision = Evaluate(
            afterGrace, TenantOperationalState.Active, Snapshot(), operationKind);

        Assert.Equal(SubscriptionAccessOutcome.ReadOnly, decision.Outcome);
        Assert.Equal(SubscriptionState.ReadOnly, decision.EffectiveSubscriptionState);
        Assert.Equal(expected, decision.CanPerform);
    }

    [Fact]
    public void StoredExpiredSubscriptionInsidePeriodMapsToReadOnlyOutcome()
    {
        SubscriptionDecisionResultIsolated decision = Evaluate(
            MidPeriod,
            TenantOperationalState.Active,
            Snapshot(SubscriptionState.Expired),
            SubscriptionOperationKind.BusinessWrite);

        Assert.Equal(SubscriptionAccessOutcome.ReadOnly, decision.Outcome);
        Assert.Equal(SubscriptionDecisionReason.SubscriptionExpired, decision.Reason);
        Assert.False(decision.CanPerform);
    }

    [Fact]
    public void StoredReadOnlyInsidePeriodIsNotWidenedByContractDates()
    {
        SubscriptionDecisionResultIsolated decision = Evaluate(
            MidPeriod,
            TenantOperationalState.Active,
            Snapshot(SubscriptionState.ReadOnly),
            SubscriptionOperationKind.Authentication);

        Assert.Equal(SubscriptionState.ReadOnly, decision.EffectiveSubscriptionState);
        Assert.Equal(SubscriptionAccessOutcome.ReadOnly, decision.Outcome);
        Assert.True(decision.CanPerform);
    }

    [Fact]
    public void SuspensionOverridesActiveSubscriptionFullBlockButSystemContinuationsContinue()
    {
        SubscriptionDecisionResultIsolated login = Evaluate(
            MidPeriod, TenantOperationalState.Suspended, Snapshot(), SubscriptionOperationKind.Authentication);
        Assert.Equal(SubscriptionAccessOutcome.FullBlock, login.Outcome);
        Assert.Equal(SubscriptionDecisionReason.OperationalSuspended, login.Reason);
        Assert.False(login.CanPerform);

        Assert.False(Evaluate(MidPeriod, TenantOperationalState.Suspended, Snapshot(), SubscriptionOperationKind.Read).CanPerform);
        Assert.False(Evaluate(MidPeriod, TenantOperationalState.Suspended, Snapshot(), SubscriptionOperationKind.BusinessWrite).CanPerform);
        Assert.True(Evaluate(MidPeriod, TenantOperationalState.Suspended, Snapshot(), SubscriptionOperationKind.AuditWrite).CanPerform);
        Assert.True(Evaluate(MidPeriod, TenantOperationalState.Suspended, Snapshot(), SubscriptionOperationKind.Backup).CanPerform);
        Assert.True(Evaluate(MidPeriod, TenantOperationalState.Suspended, Snapshot(), SubscriptionOperationKind.OperationalProcedure).CanPerform);
    }

    [Fact]
    public void MaintenanceOverridesExpiredSubscriptionFullBlockNotReadOnly()
    {
        DateTimeOffset afterGrace = new(2026, 7, 15, 0, 0, 0, TimeSpan.Zero);
        SubscriptionDecisionResultIsolated decision = Evaluate(
            afterGrace, TenantOperationalState.Maintenance, Snapshot(), SubscriptionOperationKind.Read);

        Assert.Equal(SubscriptionAccessOutcome.FullBlock, decision.Outcome);
        Assert.Equal(SubscriptionDecisionReason.OperationalMaintenance, decision.Reason);
        Assert.False(decision.CanPerform);
    }

    [Theory]
    [InlineData(TenantOperationalState.Provisioning, SubscriptionDecisionReason.OperationalProvisioning)]
    [InlineData(TenantOperationalState.AwaitingActivation, SubscriptionDecisionReason.OperationalAwaitingActivation)]
    public void ProvisioningStatesAdmitOnlyTheAuthorizedProcedure(
        TenantOperationalState operationalState,
        SubscriptionDecisionReason expectedReason)
    {
        SubscriptionDecisionResultIsolated decision = Evaluate(
            MidPeriod, operationalState, Snapshot(), SubscriptionOperationKind.BusinessWrite);

        Assert.Equal(SubscriptionAccessOutcome.FullBlock, decision.Outcome);
        Assert.Equal(expectedReason, decision.Reason);
        Assert.False(decision.CanPerform);
        Assert.False(Evaluate(MidPeriod, operationalState, Snapshot(), SubscriptionOperationKind.Authentication).CanPerform);
        Assert.True(Evaluate(MidPeriod, operationalState, Snapshot(), SubscriptionOperationKind.OperationalProcedure).CanPerform);
        Assert.True(Evaluate(MidPeriod, operationalState, Snapshot(), SubscriptionOperationKind.AuditWrite).CanPerform);
    }

    [Fact]
    public void ArchivedTenantAllowsFullExportViaProcedureAndNeverDeletesAutomatically()
    {
        SubscriptionDecisionResultIsolated export = Evaluate(
            MidPeriod, TenantOperationalState.Archived, Snapshot(), SubscriptionOperationKind.FullExport);
        Assert.Equal(SubscriptionAccessOutcome.FullBlock, export.Outcome);
        Assert.Equal(SubscriptionDecisionReason.OperationalArchived, export.Reason);
        Assert.True(export.CanPerform);

        Assert.False(Evaluate(MidPeriod, TenantOperationalState.Archived, Snapshot(), SubscriptionOperationKind.Authentication).CanPerform);
        Assert.False(Evaluate(MidPeriod, TenantOperationalState.Archived, Snapshot(), SubscriptionOperationKind.BusinessWrite).CanPerform);
        Assert.False(Evaluate(MidPeriod, TenantOperationalState.Archived, Snapshot(), SubscriptionOperationKind.AuthorizedExport).CanPerform);

        DateTimeOffset beyondRetention = new(2027, 6, 1, 0, 0, 0, TimeSpan.Zero);
        SubscriptionDecisionResultIsolated late = Evaluate(
            beyondRetention, TenantOperationalState.Archived, Snapshot(), SubscriptionOperationKind.FullExport);
        Assert.False(late.DeletesDataAutomatically);
        Assert.True(late.CanPerform);
    }

    [Theory]
    [InlineData(TenantOperationalState.Unknown)]
    [InlineData((TenantOperationalState)999)]
    public void UnknownOperationalStateFailsClosed(TenantOperationalState operationalState)
    {
        SubscriptionDecisionResultIsolated decision = Evaluate(
            MidPeriod, operationalState, Snapshot(), SubscriptionOperationKind.BusinessWrite);

        Assert.Equal(SubscriptionAccessOutcome.FullBlock, decision.Outcome);
        Assert.Equal(SubscriptionDecisionReason.OperationalStateUnknown, decision.Reason);
        Assert.False(decision.CanPerform);
        Assert.True(Evaluate(MidPeriod, operationalState, Snapshot(), SubscriptionOperationKind.AuditWrite).CanPerform);
    }

    [Fact]
    public void UnknownStoredSubscriptionFailsClosed()
    {
        SubscriptionDecisionResultIsolated decision = Evaluate(
            MidPeriod,
            TenantOperationalState.Active,
            Snapshot(SubscriptionState.Unknown),
            SubscriptionOperationKind.Authentication);

        Assert.Equal(SubscriptionAccessOutcome.FullBlock, decision.Outcome);
        Assert.Equal(SubscriptionDecisionReason.SubscriptionStateUnknown, decision.Reason);
        Assert.False(decision.CanPerform);
    }

    [Fact]
    public void InvalidContractDatesFailClosed()
    {
        SubscriptionSnapshotIsolated[] invalid =
        [
            Snapshot(graceEnd: PeriodEnd),
            Snapshot(periodEnd: PeriodStart.AddDays(-1)),
        ];

        foreach (SubscriptionSnapshotIsolated snapshot in invalid)
        {
            SubscriptionDecisionResultIsolated decision = Evaluate(
                MidPeriod, TenantOperationalState.Active, snapshot, SubscriptionOperationKind.BusinessWrite);
            Assert.Equal(SubscriptionAccessOutcome.FullBlock, decision.Outcome);
            Assert.Equal(SubscriptionDecisionReason.SubscriptionContractInvalid, decision.Reason);
            Assert.False(decision.CanPerform);
        }
    }

    [Fact]
    public void SubscriptionNotYetStartedFullBlocksSchoolWork()
    {
        DateTimeOffset beforeStart = new(2025, 12, 1, 0, 0, 0, TimeSpan.Zero);
        SubscriptionDecisionResultIsolated decision = Evaluate(
            beforeStart, TenantOperationalState.Active, Snapshot(), SubscriptionOperationKind.Read);

        Assert.Equal(SubscriptionState.NotStarted, decision.EffectiveSubscriptionState);
        Assert.Equal(SubscriptionAccessOutcome.FullBlock, decision.Outcome);
        Assert.Equal(SubscriptionDecisionReason.SubscriptionNotStarted, decision.Reason);
        Assert.False(decision.CanPerform);
    }

    [Theory]
    [InlineData("Provisioning", TenantOperationalState.Provisioning)]
    [InlineData("AwaitingActivation", TenantOperationalState.AwaitingActivation)]
    [InlineData("Active", TenantOperationalState.Active)]
    [InlineData("Maintenance", TenantOperationalState.Maintenance)]
    [InlineData("Suspended", TenantOperationalState.Suspended)]
    [InlineData("Archived", TenantOperationalState.Archived)]
    public void OperationsStateParsingAcceptsTheSixStoredValues(string stored, TenantOperationalState expected)
    {
        Assert.True(SubscriptionDecisionIsolated.TryParseOperationalState(stored, out TenantOperationalState actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("active")]
    [InlineData("ACTIVE")]
    [InlineData("Deleted")]
    [InlineData("")]
    [InlineData(" Active")]
    [InlineData(null)]
    public void OperationsStateParsingRejectsAnythingElse(string? stored)
    {
        Assert.False(SubscriptionDecisionIsolated.TryParseOperationalState(stored, out TenantOperationalState actual));
        Assert.Equal(TenantOperationalState.Unknown, actual);
    }

    // ----------------------------------------------------------------- renewal

    [Fact]
    public void RenewalDuringSuspensionKeepsTenantSuspendedAndRevivesNoSession()
    {
        SubscriptionSnapshotIsolated expired = Snapshot(SubscriptionState.Expired);
        SubscriptionRenewalResultIsolated renewal = SubscriptionDecisionIsolated.ApplyRenewal(
            expired,
            TenantOperationalState.Suspended,
            "renewal-op-1",
            new DateTimeOffset(2026, 7, 15, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 7, 14, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 7, 28, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2028, 7, 14, 0, 0, 0, TimeSpan.Zero));

        Assert.False(renewal.AlreadyApplied);
        Assert.Equal(TenantOperationalState.Suspended, renewal.OperationalState);
        Assert.False(renewal.RevivesExistingSessions);
        Assert.False(renewal.ReactivatesOperationalState);
        Assert.Equal(SubscriptionState.Active, renewal.Subscription.StoredState);

        DateTimeOffset renewedNow = new(2026, 8, 1, 0, 0, 0, TimeSpan.Zero);
        SubscriptionDecisionResultIsolated stillBlocked = Evaluate(
            renewedNow, TenantOperationalState.Suspended, renewal.Subscription, SubscriptionOperationKind.BusinessWrite);
        Assert.Equal(SubscriptionAccessOutcome.FullBlock, stillBlocked.Outcome);
        Assert.Equal(SubscriptionDecisionReason.OperationalSuspended, stillBlocked.Reason);
        Assert.False(stillBlocked.CanPerform);

        // The subscription itself really is renewed: only the operational
        // suspension — which a separate reactivation must lift — blocks work.
        SubscriptionDecisionResultIsolated ifReactivated = Evaluate(
            renewedNow, TenantOperationalState.Active, renewal.Subscription, SubscriptionOperationKind.BusinessWrite);
        Assert.Equal(SubscriptionAccessOutcome.NormalWork, ifReactivated.Outcome);
        Assert.True(ifReactivated.CanPerform);
    }

    [Fact]
    public void RenewalDuringMaintenanceKeepsMaintenanceState()
    {
        SubscriptionRenewalResultIsolated renewal = SubscriptionDecisionIsolated.ApplyRenewal(
            Snapshot(),
            TenantOperationalState.Maintenance,
            "renewal-op-maintenance",
            PeriodStart,
            PeriodEnd.AddYears(1),
            GraceEnd.AddYears(1),
            RetentionEnd.AddYears(1));

        Assert.Equal(TenantOperationalState.Maintenance, renewal.OperationalState);
        Assert.False(renewal.ReactivatesOperationalState);

        SubscriptionDecisionResultIsolated decision = Evaluate(
            MidPeriod, renewal.OperationalState, renewal.Subscription, SubscriptionOperationKind.Read);
        Assert.Equal(SubscriptionAccessOutcome.FullBlock, decision.Outcome);
        Assert.Equal(SubscriptionDecisionReason.OperationalMaintenance, decision.Reason);
    }

    [Fact]
    public void RenewalWithSameOperationIdIsSingleEffect()
    {
        SubscriptionRenewalResultIsolated first = SubscriptionDecisionIsolated.ApplyRenewal(
            Snapshot(),
            TenantOperationalState.Active,
            "renewal-op-42",
            PeriodStart,
            PeriodEnd,
            GraceEnd,
            RetentionEnd);

        SubscriptionRenewalResultIsolated replay = SubscriptionDecisionIsolated.ApplyRenewal(
            first.Subscription,
            TenantOperationalState.Active,
            "renewal-op-42",
            PeriodStart,
            PeriodEnd.AddYears(5),
            GraceEnd.AddYears(5),
            RetentionEnd.AddYears(5));

        Assert.True(replay.AlreadyApplied);
        Assert.Equal(first.Subscription, replay.Subscription);
        Assert.Equal(PeriodEnd, replay.Subscription.PeriodEndUtc);
    }

    [Fact]
    public void RenewalRejectsInvalidPeriodAndBlankOperationId()
    {
        Assert.ThrowsAny<ArgumentException>(() => SubscriptionDecisionIsolated.ApplyRenewal(
            Snapshot(), TenantOperationalState.Active, "renewal-op-x", PeriodStart, PeriodEnd, PeriodEnd, RetentionEnd));
        Assert.ThrowsAny<ArgumentException>(() => SubscriptionDecisionIsolated.ApplyRenewal(
            Snapshot(), TenantOperationalState.Active, "  ", PeriodStart, PeriodEnd, GraceEnd, RetentionEnd));
    }

    // ---------------------------------------------------------------- identity

    [Fact]
    public void PlatformOperatorHasNoSchoolSessionAndReadsNoBusinessRows()
    {
        ActorIdentityIsolated actor = ActorIdentityIsolated.FromPlatformOperator(OperatorId);

        Assert.True(PlatformSchoolIdentityGateIsolated.CanAccessPlatformAdministration(actor));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanOpenSchoolSession(actor));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanReadTenantBusinessRows(actor, TenantA));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanReadTenantBusinessRows(actor, TenantB));
        Assert.True(PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(actor, TenantA));
    }

    [Theory]
    [InlineData(SchoolRole.Directeur)]
    [InlineData(SchoolRole.Censeur)]
    [InlineData(SchoolRole.Surveillant)]
    [InlineData(SchoolRole.Specialiste)]
    public void SchoolActorsNeverReachPlatformAdministration(SchoolRole role)
    {
        ActorIdentityIsolated actor = ActorIdentityIsolated.FromSchool(TenantA, UserId, role);

        Assert.True(PlatformSchoolIdentityGateIsolated.CanOpenSchoolSession(actor));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanAccessPlatformAdministration(actor));
        Assert.True(PlatformSchoolIdentityGateIsolated.CanReadTenantBusinessRows(actor, TenantA));
    }

    [Fact]
    public void FullExportAuthorizationRequiresDirecteurOfSameTenantOrPlatformOperator()
    {
        Assert.True(PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(
            ActorIdentityIsolated.FromSchool(TenantA, UserId, SchoolRole.Directeur), TenantA));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(
            ActorIdentityIsolated.FromSchool(TenantA, UserId, SchoolRole.Directeur), TenantB));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(
            ActorIdentityIsolated.FromSchool(TenantA, UserId, SchoolRole.Censeur), TenantA));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(
            ActorIdentityIsolated.FromSchool(TenantA, UserId, SchoolRole.Surveillant), TenantA));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(
            ActorIdentityIsolated.FromSchool(TenantA, UserId, SchoolRole.Specialiste), TenantA));
        Assert.True(PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(
            ActorIdentityIsolated.FromPlatformOperator(OperatorId), TenantB));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(
            ActorIdentityIsolated.FromPlatformOperator(OperatorId), Guid.Empty));
    }

    [Fact]
    public void CrossTenantSchoolActorReadsNoOtherTenantRows()
    {
        ActorIdentityIsolated actorB = ActorIdentityIsolated.FromSchool(TenantB, UserId, SchoolRole.Directeur);

        Assert.False(PlatformSchoolIdentityGateIsolated.CanReadTenantBusinessRows(actorB, TenantA));
        Assert.True(PlatformSchoolIdentityGateIsolated.CanReadTenantBusinessRows(actorB, TenantB));
    }

    [Fact]
    public void ActorIdentityHasExactlyOneSide()
    {
        ActorIdentityIsolated school = ActorIdentityIsolated.FromSchool(TenantA, UserId, SchoolRole.Censeur);
        Assert.Equal(ActorKind.School, school.Kind);
        Assert.NotNull(school.School);
        Assert.Null(school.PlatformOperator);
        Assert.Equal(TenantA, school.School.TenantId);
        Assert.Equal(SchoolRole.Censeur, school.School.Role);

        ActorIdentityIsolated platform = ActorIdentityIsolated.FromPlatformOperator(OperatorId);
        Assert.Equal(ActorKind.PlatformOperator, platform.Kind);
        Assert.Null(platform.School);
        Assert.NotNull(platform.PlatformOperator);
        Assert.Equal(OperatorId, platform.PlatformOperator.OperatorId);
    }

    [Theory]
    [InlineData("directeur", SchoolRole.Directeur)]
    [InlineData("censeur", SchoolRole.Censeur)]
    [InlineData("surveillant", SchoolRole.Surveillant)]
    [InlineData("specialiste", SchoolRole.Specialiste)]
    public void SchoolRoleStoredKeysAcceptOnlyTheFourStoredKeys(string storedKey, SchoolRole expected)
    {
        Assert.True(SchoolRoleKeysIsolated.TryParseStoredKey(storedKey, out SchoolRole actual));
        Assert.Equal(expected, actual);
        Assert.Equal(storedKey, SchoolRoleKeysIsolated.ToStoredKey(expected));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("principal")]
    [InlineData("platform-operator")]
    [InlineData("Directeur")]
    [InlineData("directeur ")]
    [InlineData("")]
    [InlineData(null)]
    public void SchoolRoleStoredKeysRejectPlatformAndLegacyNames(string? storedKey)
    {
        Assert.False(SchoolRoleKeysIsolated.TryParseStoredKey(storedKey, out SchoolRole _));
    }

    [Fact]
    public void IdentityConstructorsRejectEmptyIdsAndUndefinedRoles()
    {
        Assert.ThrowsAny<ArgumentException>(() => new PlatformOperatorIdentityIsolated(Guid.Empty));
        Assert.ThrowsAny<ArgumentException>(() => new SchoolActorIdentityIsolated(Guid.Empty, UserId, SchoolRole.Directeur));
        Assert.ThrowsAny<ArgumentException>(() => new SchoolActorIdentityIsolated(TenantA, Guid.Empty, SchoolRole.Directeur));
        Assert.ThrowsAny<ArgumentException>(() => new SchoolActorIdentityIsolated(TenantA, UserId, (SchoolRole)999));
    }

    // ---------------------------------------------------------------- manifest

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static ExportFileEntryIsolated Entry(string path, string contentText)
    {
        byte[] bytes = Bytes(contentText);
        return new ExportFileEntryIsolated(
            path,
            ExportPackageManifestIsolated.ComputeSha256Hex(bytes),
            bytes.Length);
    }

    private static ExportPackageManifestIsolated ManifestA() => new(
        TenantA,
        "export-op-a",
        new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
        [
            Entry("data/roster.csv", "synthetic-roster-a"),
            Entry("data/grades.csv", "synthetic-grades-a"),
        ]);

    private static List<ExportFileContentIsolated> ContentsA() =>
    [
        new ExportFileContentIsolated("data/roster.csv", Bytes("synthetic-roster-a")),
        new ExportFileContentIsolated("data/grades.csv", Bytes("synthetic-grades-a")),
    ];

    [Fact]
    public void IntactPackageVerifiesForItsOwnTenant()
    {
        ExportManifestVerificationResultIsolated result = ManifestA().Verify(TenantA, ContentsA());

        Assert.Equal(ExportManifestVerificationStatus.Valid, result.Status);
        Assert.True(result.IsValid);
    }

    [Fact]
    public void ManifestFilesAreSortedAndFingerprintIsOrderIndependent()
    {
        ExportPackageManifestIsolated manifest = ManifestA();
        Assert.Equal("data/grades.csv", manifest.Files[0].RelativePath);
        Assert.Equal("data/roster.csv", manifest.Files[1].RelativePath);

        ExportPackageManifestIsolated reversed = new(
            TenantA,
            "export-op-a",
            manifest.CreatedAtUtc,
            [manifest.Files[1], manifest.Files[0]]);
        Assert.Equal(
            ExportPackageManifestIsolated.ComputeManifestFingerprint(manifest),
            ExportPackageManifestIsolated.ComputeManifestFingerprint(reversed));
    }

    [Fact]
    public void MissingFileIsRejectedWithItsPath()
    {
        List<ExportFileContentIsolated> actual = [new ExportFileContentIsolated("data/roster.csv", Bytes("synthetic-roster-a"))];

        ExportManifestVerificationResultIsolated result = ManifestA().Verify(TenantA, actual);

        Assert.Equal(ExportManifestVerificationStatus.MissingFile, result.Status);
        Assert.Equal("data/grades.csv", result.OffendingPath);
        Assert.False(result.IsValid);
    }

    [Fact]
    public void TamperedContentIsRejectedWithItsPath()
    {
        List<ExportFileContentIsolated> actual = ContentsA();
        actual[1] = new ExportFileContentIsolated("data/grades.csv", Bytes("synthetic-grades-TAMPERED"));

        ExportManifestVerificationResultIsolated result = ManifestA().Verify(TenantA, actual);

        Assert.Equal(ExportManifestVerificationStatus.FingerprintMismatch, result.Status);
        Assert.Equal("data/grades.csv", result.OffendingPath);
    }

    [Fact]
    public void OtherTenantTagIsRejected()
    {
        ExportManifestVerificationResultIsolated result = ManifestA().Verify(TenantB, ContentsA());

        Assert.Equal(ExportManifestVerificationStatus.TenantTagMismatch, result.Status);
        Assert.False(result.IsValid);
    }

    [Fact]
    public void TamperedManifestEntryIsRejectedByTheSidecarFingerprint()
    {
        ExportPackageManifestIsolated manifest = ManifestA();
        string sidecar = ExportPackageManifestIsolated.ComputeManifestFingerprint(manifest);
        ExportPackageManifestIsolated tampered = manifest with
        {
            Files =
            [
                Entry("data/grades.csv", "forged-grades"),
                manifest.Files[1],
            ],
        };

        ExportManifestVerificationResultIsolated withSidecar = tampered.Verify(TenantA, ContentsA(), sidecar);
        Assert.Equal(ExportManifestVerificationStatus.ManifestFingerprintMismatch, withSidecar.Status);

        ExportManifestVerificationResultIsolated withoutSidecar = tampered.Verify(TenantA, ContentsA());
        Assert.Equal(ExportManifestVerificationStatus.FingerprintMismatch, withoutSidecar.Status);
        Assert.Equal("data/grades.csv", withoutSidecar.OffendingPath);
    }

    [Fact]
    public void UnexpectedExtraFileIsRejectedWithItsPath()
    {
        List<ExportFileContentIsolated> actual = ContentsA();
        actual.Add(new ExportFileContentIsolated("data/extra.csv", Bytes("synthetic-extra")));

        ExportManifestVerificationResultIsolated result = ManifestA().Verify(TenantA, actual);

        Assert.Equal(ExportManifestVerificationStatus.UnexpectedFile, result.Status);
        Assert.Equal("data/extra.csv", result.OffendingPath);
    }

    [Fact]
    public void ManifestCreationRejectsDuplicatesTraversalAndBadFingerprints()
    {
        Assert.ThrowsAny<ArgumentException>(() => new ExportPackageManifestIsolated(
            TenantA,
            "export-op-dup",
            MidPeriod,
            [Entry("data/roster.csv", "one"), Entry("data/roster.csv", "two")]));
        Assert.ThrowsAny<ArgumentException>(() => new ExportFileEntryIsolated(
            "../outside.csv",
            ExportPackageManifestIsolated.ComputeSha256Hex(Bytes("synthetic")),
            9));
        Assert.ThrowsAny<ArgumentException>(() => new ExportFileEntryIsolated("data/roster.csv", "not-a-fingerprint", 3));
        Assert.ThrowsAny<ArgumentException>(() => new ExportPackageManifestIsolated(
            TenantA,
            "export-op-empty",
            MidPeriod,
            []));
    }
}
