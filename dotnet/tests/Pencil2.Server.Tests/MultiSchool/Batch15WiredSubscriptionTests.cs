using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch-15 wired tests (feature 15, gate disabled by default) on synthetic
/// data only: the subscription enforcement decision composed above tenant
/// routing, the PostgreSQL registry subscription store behind
/// subscription-registry-migration.sql.txt, and platform-operator
/// administration. Pure cases run without a database; store cases run on the
/// disposable loopback PostgreSQL 19 fixture (skipped unless configured,
/// failing explicitly in required mode). No contractual period, grace or
/// retention value is asserted as decided — every date is an explicit test
/// parameter.
/// </summary>
public sealed class Batch15WiredSubscriptionTests(
    DisposableCluster cluster,
    ITestOutputHelper output) : IClassFixture<DisposableCluster>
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

    private static RegistrySubscriptionRecord Record(
        Guid tenantId,
        SubscriptionState storedState = SubscriptionState.Active,
        DateTimeOffset? periodStart = null,
        DateTimeOffset? periodEnd = null,
        DateTimeOffset? graceEnd = null,
        DateTimeOffset? retentionEnd = null,
        string? lastRenewalOperationId = null,
        string? lastSuspensionOperationId = null,
        long revision = 1) =>
        new(
            tenantId,
            storedState,
            periodStart ?? PeriodStart,
            periodEnd ?? PeriodEnd,
            graceEnd ?? GraceEnd,
            retentionEnd ?? RetentionEnd,
            lastRenewalOperationId,
            lastSuspensionOperationId,
            revision);

    private static ActorIdentityIsolated Operator() => ActorIdentityIsolated.FromPlatformOperator(OperatorId);

    private static ActorIdentityIsolated School(Guid tenantId, SchoolRole role) =>
        ActorIdentityIsolated.FromSchool(tenantId, UserId, role);

    // ------------------------------------------------------------- gate off

    [Fact]
    public void GateOffOperationalActiveAllowsReadAndWriteEvenWithExpiredOrMissingSubscription()
    {
        RegistrySubscriptionRecord?[] subscriptions =
        [
            null,
            Record(TenantA, SubscriptionState.Expired),
            new RegistrySubscriptionRecord(TenantA, SubscriptionState.Unknown, null, null, null, null, null, null, 1),
        ];

        foreach (RegistrySubscriptionRecord? subscription in subscriptions)
        {
            foreach (bool isWrite in new[] { false, true })
            {
                SubscriptionEnforcementDecision decision = SubscriptionEnforcement.Decide(
                    TenantOperationalState.Active, subscription, MidPeriod, isWrite, gateEnabled: false);

                Assert.True(decision.Allowed);
                Assert.False(decision.GateEnabled);
                Assert.Equal(SubscriptionEnforcement.GateDisabledOperationalActiveCode, decision.ReasonCode);
                Assert.False(decision.DeletesDataAutomatically);
            }
        }
    }

    [Theory]
    [InlineData(TenantOperationalState.Suspended)]
    [InlineData(TenantOperationalState.Maintenance)]
    [InlineData(TenantOperationalState.Provisioning)]
    [InlineData(TenantOperationalState.AwaitingActivation)]
    [InlineData(TenantOperationalState.Archived)]
    [InlineData(TenantOperationalState.Unknown)]
    public void GateOffNonActiveOperationalStateStillDeniesAsToday(TenantOperationalState operational)
    {
        foreach (bool isWrite in new[] { false, true })
        {
            SubscriptionEnforcementDecision decision = SubscriptionEnforcement.Decide(
                operational, Record(TenantA), MidPeriod, isWrite, gateEnabled: false);

            Assert.False(decision.Allowed);
            Assert.Equal(SubscriptionEnforcement.GateDisabledOperationalInactiveCode, decision.ReasonCode);
        }
    }

    // -------------------------------------------------------------- gate on

    [Theory]
    [InlineData(TenantOperationalState.Suspended, "OperationalSuspended")]
    [InlineData(TenantOperationalState.Maintenance, "OperationalMaintenance")]
    public void GateOnOperationalBlockOverridesActiveSubscription(
        TenantOperationalState operational,
        string expectedReason)
    {
        foreach (bool isWrite in new[] { false, true })
        {
            SubscriptionEnforcementDecision decision = SubscriptionEnforcement.Decide(
                operational, Record(TenantA), MidPeriod, isWrite, gateEnabled: true);

            Assert.False(decision.Allowed);
            Assert.Equal(expectedReason, decision.ReasonCode);
            Assert.Equal(operational, decision.OperationalState);
        }
    }

    [Theory]
    [InlineData("2025-12-31T23:59:59Z", false, false)]
    [InlineData("2025-12-31T23:59:59Z", true, false)]
    [InlineData("2026-01-01T00:00:00Z", true, true)]
    [InlineData("2026-01-01T00:00:00Z", false, true)]
    [InlineData("2026-03-01T00:00:00Z", true, true)]
    [InlineData("2026-06-29T23:59:59Z", true, true)]
    [InlineData("2026-06-30T00:00:00Z", true, true)]
    [InlineData("2026-06-30T00:00:00Z", false, true)]
    [InlineData("2026-07-13T23:59:59Z", true, true)]
    [InlineData("2026-07-14T00:00:00Z", true, false)]
    [InlineData("2026-07-14T00:00:00Z", false, true)]
    [InlineData("2026-08-01T00:00:00Z", true, false)]
    [InlineData("2026-08-01T00:00:00Z", false, true)]
    public void GateOnBoundaryMatrixWithInjectedClock(string nowIso, bool isWrite, bool expectedAllowed)
    {
        DateTimeOffset now = DateTimeOffset.Parse(nowIso, CultureInfo.InvariantCulture);
        SubscriptionEnforcementDecision decision = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, Record(TenantA), now, isWrite, gateEnabled: true);

        Assert.Equal(expectedAllowed, decision.Allowed);
        Assert.True(decision.GateEnabled);
        Assert.False(decision.DeletesDataAutomatically);
    }

    [Fact]
    public void GateOnGraceWarnsDirectorAndRequiresExplicitGraceEnd()
    {
        DateTimeOffset inGrace = new(2026, 7, 5, 0, 0, 0, TimeSpan.Zero);
        SubscriptionEnforcementDecision grace = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, Record(TenantA), inGrace, isWrite: true, gateEnabled: true);
        Assert.True(grace.Allowed);
        Assert.True(grace.IsGraceWarningRequired);
        Assert.Equal(SubscriptionState.Grace, grace.EffectiveSubscriptionState);
        Assert.Equal("SubscriptionGracePeriod", grace.ReasonCode);

        // Without an explicit grace end there is no grace interval: the same
        // instant after the period end is read-only, so writes are denied.
        RegistrySubscriptionRecord noGrace = new(
            TenantA, SubscriptionState.Active, PeriodStart, PeriodEnd, null, RetentionEnd, null, null, 1);
        SubscriptionEnforcementDecision write = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, noGrace, inGrace, isWrite: true, gateEnabled: true);
        Assert.False(write.Allowed);
        Assert.False(write.IsGraceWarningRequired);
        Assert.Equal(SubscriptionState.ReadOnly, write.EffectiveSubscriptionState);

        SubscriptionEnforcementDecision read = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, noGrace, inGrace, isWrite: false, gateEnabled: true);
        Assert.True(read.Allowed);
    }

    [Fact]
    public void GateOnReadOnlyStoredStateAllowsReadsOnly()
    {
        RegistrySubscriptionRecord readOnly = Record(TenantA, SubscriptionState.ReadOnly);

        SubscriptionEnforcementDecision read = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, readOnly, MidPeriod, isWrite: false, gateEnabled: true);
        Assert.True(read.Allowed);
        Assert.Equal("SubscriptionReadOnly", read.ReasonCode);

        SubscriptionEnforcementDecision write = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, readOnly, MidPeriod, isWrite: true, gateEnabled: true);
        Assert.False(write.Allowed);
        Assert.Equal("SubscriptionReadOnly", write.ReasonCode);
    }

    [Fact]
    public void GateOnExpiredStoredStateIsReadOnlyReadsAllowedWritesDenied()
    {
        // Coordinator alignment (wave-7, spec section 6.2 + isolated layer):
        // effective Expired has the read-only outcome - reads continue,
        // writes are denied, reason code from the isolated layer. Only
        // Unknown/missing contracts deny reads as well.
        RegistrySubscriptionRecord expired = Record(TenantA, SubscriptionState.Expired);

        SubscriptionEnforcementDecision read = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, expired, MidPeriod, isWrite: false, gateEnabled: true);
        Assert.True(read.Allowed);
        Assert.Equal(SubscriptionState.Expired, read.EffectiveSubscriptionState);
        Assert.Equal("SubscriptionExpired", read.ReasonCode);

        SubscriptionEnforcementDecision write = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, expired, MidPeriod, isWrite: true, gateEnabled: true);
        Assert.False(write.Allowed);
        Assert.Equal(SubscriptionState.Expired, write.EffectiveSubscriptionState);
        Assert.Equal("SubscriptionExpired", write.ReasonCode);
    }

    [Fact]
    public void GateOnMissingOrDatelessSubscriptionFailsClosed()
    {
        foreach (bool isWrite in new[] { false, true })
        {
            SubscriptionEnforcementDecision missing = SubscriptionEnforcement.Decide(
                TenantOperationalState.Active, subscription: null, MidPeriod, isWrite, gateEnabled: true);
            Assert.False(missing.Allowed);
            Assert.Equal(SubscriptionEnforcement.SubscriptionMissingCode, missing.ReasonCode);

            RegistrySubscriptionRecord dateless = new(
                TenantA, SubscriptionState.Active, null, null, null, null, null, null, 1);
            SubscriptionEnforcementDecision unknown = SubscriptionEnforcement.Decide(
                TenantOperationalState.Active, dateless, MidPeriod, isWrite, gateEnabled: true);
            Assert.False(unknown.Allowed);
            Assert.Equal(SubscriptionState.Unknown, unknown.EffectiveSubscriptionState);
            Assert.Equal("SubscriptionStateUnknown", unknown.ReasonCode);
        }
    }

    [Fact]
    public void GateOnTenantMismatchIsDeniedAndMatchingTenantDecides()
    {
        RegistrySubscriptionRecord recordA = Record(TenantA);

        SubscriptionEnforcementDecision mismatch = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, recordA, TenantB, MidPeriod, isWrite: true, gateEnabled: true);
        Assert.False(mismatch.Allowed);
        Assert.Equal(SubscriptionEnforcement.SubscriptionTenantMismatchCode, mismatch.ReasonCode);

        SubscriptionEnforcementDecision matching = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, recordA, TenantA, MidPeriod, isWrite: true, gateEnabled: true);
        Assert.True(matching.Allowed);
    }

    // ---------------------------------------------------------------- actors

    [Fact]
    public void PlatformOperatorCannotOpenSchoolSessionOrReadBusinessRows()
    {
        ActorIdentityIsolated actor = Operator();

        Assert.True(PlatformSchoolIdentityGateIsolated.CanAccessPlatformAdministration(actor));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanOpenSchoolSession(actor));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanReadTenantBusinessRows(actor, TenantA));
        Assert.False(PlatformSchoolIdentityGateIsolated.CanReadTenantBusinessRows(actor, TenantB));
    }

    [Fact]
    public async Task DirecteurCannotCallPlatformAdministration()
    {
        await using NpgsqlDataSource offline = new NpgsqlDataSourceBuilder(
            "Host=127.0.0.1;Port=1;Database=postgres;Username=postgres").Build();
        PlatformAdminService service = new(new RegistrySubscriptionStore(offline));
        Guid operationId = Guid.NewGuid();

        // Every ADR-0004 school role, Directeur included, is rejected before
        // any store access (the offline source is never opened).
        foreach (SchoolRole role in Enum.GetValues<SchoolRole>())
        {
            ActorIdentityIsolated directeur = School(TenantA, role);
            Assert.False(PlatformSchoolIdentityGateIsolated.CanAccessPlatformAdministration(directeur));

            await Assert.ThrowsAsync<PlatformSubscriptionAccessDeniedException>(() => service.RenewAsync(
                directeur, TenantA, operationId, PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic renewal"));
            await Assert.ThrowsAsync<PlatformSubscriptionAccessDeniedException>(() => service.ExtendAsync(
                directeur, TenantA, operationId, PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic extend"));
            await Assert.ThrowsAsync<PlatformSubscriptionAccessDeniedException>(() => service.SuspendSubscriptionAsync(
                directeur, TenantA, operationId, "synthetic suspend"));
        }
    }

    // ------------------------------------------------------------ export gate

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
        MidPeriod,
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
    public async Task VerifyExportPackageRequiresPlatformOperatorOrSameTenantDirecteur()
    {
        await using NpgsqlDataSource offline = new NpgsqlDataSourceBuilder(
            "Host=127.0.0.1;Port=1;Database=postgres;Username=postgres").Build();
        PlatformAdminService service = new(new RegistrySubscriptionStore(offline));
        ExportPackageManifestIsolated manifest = ManifestA();

        Assert.True(service.VerifyExportPackage(Operator(), manifest, ContentsA()).IsValid);
        Assert.True(service.VerifyExportPackage(School(TenantA, SchoolRole.Directeur), manifest, ContentsA()).IsValid);
        Assert.Throws<PlatformSubscriptionAccessDeniedException>(
            () => service.VerifyExportPackage(School(TenantB, SchoolRole.Directeur), manifest, ContentsA()));
        Assert.Throws<PlatformSubscriptionAccessDeniedException>(
            () => service.VerifyExportPackage(School(TenantA, SchoolRole.Censeur), manifest, ContentsA()));

        List<ExportFileContentIsolated> tampered = ContentsA();
        tampered[0] = new ExportFileContentIsolated("data/roster.csv", Bytes("tampered-content"));
        ExportManifestVerificationResultIsolated result =
            service.VerifyExportPackage(Operator(), manifest, tampered);
        Assert.Equal(ExportManifestVerificationStatus.FingerprintMismatch, result.Status);
    }

    // ------------------------------------------------------- live PostgreSQL

    [MultiSchoolPostgreSqlFact]
    public async Task SuspendedTenantWithActiveSubscriptionIsDeniedWhenGateOn()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Suspended", "B15SUSP");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);
        PlatformAdminService service = new(store);

        PlatformSubscriptionMutationResult renewed = await service.RenewAsync(
            Operator(), tenantId, Guid.NewGuid(), PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            "synthetic renewal for suspended tenant");
        Assert.False(renewed.AlreadyApplied);

        RegistrySubscriptionRecord? record = await store.GetAsync(tenantId);
        Assert.NotNull(record);
        Assert.Equal(SubscriptionState.Active, record.StoredState);

        Assert.True(SubscriptionDecisionIsolated.TryParseOperationalState("Suspended", out TenantOperationalState operational));
        foreach (bool isWrite in new[] { false, true })
        {
            SubscriptionEnforcementDecision denied = SubscriptionEnforcement.Decide(
                operational, record, MidPeriod, isWrite, gateEnabled: true);
            Assert.False(denied.Allowed);
            Assert.Equal("OperationalSuspended", denied.ReasonCode);

            // Gate-off parity is today's router behaviour: still denied.
            SubscriptionEnforcementDecision gateOff = SubscriptionEnforcement.Decide(
                operational, record, MidPeriod, isWrite, gateEnabled: false);
            Assert.False(gateOff.Allowed);
        }

        SubscriptionEnforcementDecision control = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, record, MidPeriod, isWrite: true, gateEnabled: true);
        Assert.True(control.Allowed);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task RenewIsOperationIdIdempotentAndNeverChangesAccessGeneration()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Active", "B15REN");

        (long RevisionBefore, long GenerationBefore) = await TenantCountersAsync(db.RegistryAdmin, tenantId);

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);
        PlatformAdminService service = new(store);
        Guid firstOperation = Guid.NewGuid();

        Stopwatch stopwatch = Stopwatch.StartNew();
        PlatformSubscriptionMutationResult applied = await service.RenewAsync(
            Operator(), tenantId, firstOperation, PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            "synthetic first renewal");
        stopwatch.Stop();
        output.WriteLine($"First wired renew round-trip: {stopwatch.ElapsedMilliseconds} ms");

        Assert.False(applied.AlreadyApplied);
        Assert.False(applied.RevivesExistingSessions);
        Assert.False(applied.ReactivatesOperationalState);
        Assert.False(applied.DeletesDataAutomatically);
        Assert.False(applied.TouchesAccessGeneration);
        Assert.Equal(1L, applied.Subscription.Revision);

        // Replay with the same operation id but different dates: no second
        // effect, no second audit row, record byte-identical.
        PlatformSubscriptionMutationResult replay = await service.RenewAsync(
            Operator(), tenantId, firstOperation, PeriodStart, PeriodEnd.AddYears(3),
            GraceEnd.AddYears(3), RetentionEnd.AddYears(3), "synthetic replay with other dates");
        Assert.True(replay.AlreadyApplied);
        Assert.Equal(applied.Subscription, replay.Subscription);
        Assert.Equal(PeriodEnd, replay.Subscription.PeriodEndUtc);
        Assert.Equal(1, await AuditCountAsync(db.RegistryAdmin, tenantId, firstOperation));

        Guid secondOperation = Guid.NewGuid();
        PlatformSubscriptionMutationResult extended = await service.ExtendAsync(
            Operator(), tenantId, secondOperation, PeriodStart, PeriodEnd.AddYears(1),
            GraceEnd.AddYears(1), RetentionEnd.AddYears(1), "synthetic extension");
        Assert.False(extended.AlreadyApplied);
        Assert.Equal(2L, extended.Subscription.Revision);
        Assert.Equal(PeriodEnd.AddYears(1), extended.Subscription.PeriodEndUtc);
        Assert.Equal(1, await AuditCountAsync(db.RegistryAdmin, tenantId, secondOperation));

        (long revisionAfter, long generationAfter) = await TenantCountersAsync(db.RegistryAdmin, tenantId);
        Assert.Equal(RevisionBefore, revisionAfter);
        Assert.Equal(GenerationBefore, generationAfter);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SubscriptionOfTenantANeverGovernsTenantB()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantA = await InsertTenantAsync(db.RegistryAdmin, "Active", "B15AA");
        Guid tenantB = await InsertTenantAsync(db.RegistryAdmin, "Active", "B15BB");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);
        PlatformAdminService service = new(store);

        await service.RenewAsync(
            Operator(), tenantA, Guid.NewGuid(), PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            "synthetic renewal A");
        await service.SuspendSubscriptionAsync(
            Operator(), tenantA, Guid.NewGuid(), "synthetic subscription suspension A");
        await service.RenewAsync(
            Operator(), tenantB, Guid.NewGuid(), PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            "synthetic renewal B");

        RegistrySubscriptionRecord? recordA = await store.GetAsync(tenantA);
        RegistrySubscriptionRecord? recordB = await store.GetAsync(tenantB);
        Assert.NotNull(recordA);
        Assert.NotNull(recordB);
        Assert.Equal(tenantA, recordA.TenantId);
        Assert.Equal(tenantB, recordB.TenantId);
        Assert.Equal(SubscriptionState.ReadOnly, recordA.StoredState);
        Assert.Equal(SubscriptionState.Active, recordB.StoredState);

        Assert.False(SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, recordA, MidPeriod, isWrite: true, gateEnabled: true).Allowed);
        Assert.True(SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, recordA, MidPeriod, isWrite: false, gateEnabled: true).Allowed);
        Assert.True(SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, recordB, MidPeriod, isWrite: true, gateEnabled: true).Allowed);

        // Even if a caller fetched the wrong row, the tenant-bound overload
        // refuses to let A's record govern B.
        SubscriptionEnforcementDecision mismatch = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, recordA, tenantB, MidPeriod, isWrite: true, gateEnabled: true);
        Assert.False(mismatch.Allowed);
        Assert.Equal(SubscriptionEnforcement.SubscriptionTenantMismatchCode, mismatch.ReasonCode);

        Assert.Null(await store.GetAsync(Guid.NewGuid()));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task MissingOrDatelessStoredSubscriptionFailsClosedWhenGateOn()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Active", "B15MISS");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);

        Assert.Null(await store.GetAsync(tenantId));
        foreach (bool isWrite in new[] { false, true })
        {
            Assert.False(SubscriptionEnforcement.Decide(
                TenantOperationalState.Active, subscription: null, MidPeriod, isWrite, gateEnabled: true).Allowed);
            Assert.True(SubscriptionEnforcement.Decide(
                TenantOperationalState.Active, subscription: null, MidPeriod, isWrite, gateEnabled: false).Allowed);
        }

        // A stored row with null period bounds: the Unknown contract persists.
        Guid operationId = Guid.NewGuid();
        RegistrySubscriptionRecord? inserted = await store.InsertAsync(
            new RegistrySubscriptionWrite(
                tenantId, SubscriptionState.Unknown, null, null, null, null, null, null),
            new RegistrySubscriptionAudit(
                operationId, "platform-operator:" + OperatorId.ToString("D"),
                "subscription.probe", "synthetic dateless contract", "Applied"));
        Assert.NotNull(inserted);
        Assert.False(inserted.HasContractDates);

        foreach (bool isWrite in new[] { false, true })
        {
            SubscriptionEnforcementDecision decision = SubscriptionEnforcement.Decide(
                TenantOperationalState.Active, inserted, MidPeriod, isWrite, gateEnabled: true);
            Assert.False(decision.Allowed);
            Assert.Equal(SubscriptionState.Unknown, decision.EffectiveSubscriptionState);
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SuspendIsIdempotentAndAuditRowsCarryNoForbiddenMarkers()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Active", "B15SUS");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);
        PlatformAdminService service = new(store);

        await service.RenewAsync(
            Operator(), tenantId, Guid.NewGuid(), PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            "synthetic renewal before suspension");

        Guid suspendOperation = Guid.NewGuid();
        PlatformSubscriptionMutationResult suspended = await service.SuspendSubscriptionAsync(
            Operator(), tenantId, suspendOperation, "synthetic commercial suspension");
        Assert.False(suspended.AlreadyApplied);
        Assert.Equal(SubscriptionState.ReadOnly, suspended.Subscription.StoredState);
        Assert.False(suspended.RevivesExistingSessions);

        PlatformSubscriptionMutationResult replay = await service.SuspendSubscriptionAsync(
            Operator(), tenantId, suspendOperation, "synthetic replay");
        Assert.True(replay.AlreadyApplied);
        Assert.Equal(suspended.Subscription, replay.Subscription);
        Assert.Equal(1, await AuditCountAsync(db.RegistryAdmin, tenantId, suspendOperation));

        // Renewing again restores Active, but replaying the old suspension
        // operation must stay a no-op (it must not re-suspend the tenant).
        await service.RenewAsync(
            Operator(), tenantId, Guid.NewGuid(), PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            "synthetic renewal after suspension");
        PlatformSubscriptionMutationResult lateReplay = await service.SuspendSubscriptionAsync(
            Operator(), tenantId, suspendOperation, "synthetic late replay");
        Assert.True(lateReplay.AlreadyApplied);
        Assert.Equal(SubscriptionState.Active, lateReplay.Subscription.StoredState);

        // A school actor attempting the same mutation writes nothing.
        long revisionBeforeDenied = (await store.GetAsync(tenantId))!.Revision;
        await Assert.ThrowsAsync<PlatformSubscriptionAccessDeniedException>(() =>
            service.SuspendSubscriptionAsync(
                School(tenantId, SchoolRole.Directeur), tenantId, Guid.NewGuid(), "directeur must not suspend"));
        Assert.Equal(revisionBeforeDenied, (await store.GetAsync(tenantId))!.Revision);

        // Marker scan over every audit text column written for this tenant.
        string auditText = await ScalarStringAsync(
            db.RegistryAdmin,
            """
            SELECT string_agg(
                coalesce(actor, '') || '|' || coalesce(action, '') || '|' ||
                coalesce(reason, '') || '|' || coalesce(outcome, '') || '|' ||
                coalesce(error_code, ''), ';')
            FROM registry.audit_events WHERE tenant_id = @tenant_id
            """,
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        Assert.Contains("platform-operator:" + OperatorId.ToString("D"), auditText);
        Assert.Contains("subscription.suspend", auditText);
        string[] forbiddenMarkers =
        [
            "STUDENT-MARKER",
            "SESSION-TOKEN",
            "Password=",
            "PENCIL2_TEST_POSTGRES",
            "vault://",
            "credential_ref",
        ];
        foreach (string marker in forbiddenMarkers)
        {
            Assert.True(
                auditText.IndexOf(marker, StringComparison.OrdinalIgnoreCase) < 0,
                $"Audit text must not contain marker '{marker}'.");
        }

        // Append-only guard still rejects an update of the audit rows.
        PostgresException appendOnly = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            db.RegistryAdmin,
            "UPDATE registry.audit_events SET outcome = 'Forged' WHERE tenant_id = @tenant_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId }));
        Assert.Equal("42501", appendOnly.SqlState);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task StoredRecordBoundaryDecisionsFollowInjectedClock()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Active", "B15BND");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);
        PlatformAdminService service = new(store);
        await service.RenewAsync(
            Operator(), tenantId, Guid.NewGuid(), PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            "synthetic boundary contract");

        RegistrySubscriptionRecord? record = await store.GetAsync(tenantId);
        Assert.NotNull(record);

        Assert.False(SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, record, PeriodStart.AddSeconds(-1), isWrite: true, gateEnabled: true).Allowed);
        Assert.True(SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, record, PeriodStart, isWrite: true, gateEnabled: true).Allowed);

        SubscriptionEnforcementDecision atEnd = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, record, PeriodEnd, isWrite: true, gateEnabled: true);
        Assert.True(atEnd.Allowed);
        Assert.True(atEnd.IsGraceWarningRequired);
        Assert.Equal(SubscriptionState.Grace, atEnd.EffectiveSubscriptionState);

        Assert.False(SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, record, GraceEnd, isWrite: true, gateEnabled: true).Allowed);
        Assert.True(SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, record, GraceEnd, isWrite: false, gateEnabled: true).Allowed);
    }

    // ------------------------------------------- wave-8 write gate / panel MFA

    private static SubscriptionWritePathEntry InventoryEntry(string file, string route, string handler) =>
        SubscriptionWritePathInventory.Entries.Single(e =>
            e.EndpointFile == file && e.RouteTemplate == route && e.HandlerName == handler);

    [Fact]
    public void Wave8InventoryCoversEveryWriteVerbRouteExactlyOnceWithExpectedKindCounts()
    {
        IReadOnlyList<SubscriptionWritePathEntry> entries = SubscriptionWritePathInventory.Entries;

        // 125 POST/PUT/DELETE/PATCH mappings scanned across Endpoints/*.cs + 5 Tenancy mappings.
        Assert.Equal(130, entries.Count);
        Assert.Equal(130, entries.Distinct().Count());

        Assert.Equal(103, entries.Count(e => e.Kind == SubscriptionWritePathKind.BusinessWrite));
        Assert.Equal(2, entries.Count(e => e.Kind == SubscriptionWritePathKind.ImportPreview));
        Assert.Equal(1, entries.Count(e => e.Kind == SubscriptionWritePathKind.SideEffectRead));
        Assert.Equal(19, entries.Count(e => e.Kind == SubscriptionWritePathKind.ReadQuery));
        Assert.Equal(3, entries.Count(e => e.Kind == SubscriptionWritePathKind.Authentication));
        Assert.Equal(2, entries.Count(e => e.Kind == SubscriptionWritePathKind.AuditContinuation));
        Assert.Equal(106, SubscriptionWritePathInventory.WriteGatedEntries.Count());

        // Sensitive commits and staged previews are write-gated.
        Assert.True(InventoryEntry("ImportCenterEndpoints.cs", "/commit", "CommitAsync").IsWriteGated);
        Assert.True(InventoryEntry("ImportCenterEndpoints.cs", "/preview", "PreviewAsync").IsWriteGated);
        Assert.True(InventoryEntry("MassarRosterPreviewEndpoints.cs", "/preview", "PreviewAsync").IsWriteGated);
        Assert.Equal(SubscriptionWritePathKind.ImportPreview,
            InventoryEntry("ImportCenterEndpoints.cs", "/preview", "PreviewAsync").Kind);

        // Side-effect read: preparing a confirmed correction mutates state.
        Assert.Equal(SubscriptionWritePathKind.SideEffectRead,
            InventoryEntry("DailyAbsencesEndpoints.cs", "/corrections/prepare", "PrepareCorrection").Kind);

        // POST-as-read queries are not write-gated.
        Assert.False(InventoryEntry("GradeStoreEndpoints.cs", "/list", "ListAsync").IsWriteGated);
        Assert.False(InventoryEntry("RosterEndpoints.cs", "/search", "SearchStudentsAsync").IsWriteGated);
        Assert.False(InventoryEntry("TimetableRedistributionEndpoints.cs", "/grade-impact", "EvaluateGradeImpactAsync").IsWriteGated);
        Assert.False(InventoryEntry("StudentManagementEndpoints.cs", "/status/query", "QueryStatusAsync").IsWriteGated);

        // Authentication and audit continuations stay available read-only.
        Assert.False(InventoryEntry("AuthEndpoints.cs", "/login", "LoginAsync").IsWriteGated);
        Assert.False(InventoryEntry("AuthEndpoints.cs", "/change-password", "ChangePasswordAsync").IsWriteGated);
        Assert.False(InventoryEntry("StudentAccessOutputEndpoints.cs", "/api/v1/students/access-codes/output-audit", "RecordAsync").IsWriteGated);
        Assert.False(InventoryEntry("TimetableAndImportExtrasEndpoints.cs", "/audit", "RecordAuditAsync").IsWriteGated);
    }

    [Fact]
    public async Task Wave8WriteGateOffNeverQueriesStore()
    {
        // Offline datasource (nothing listening): gate off must not open it.
        await using NpgsqlDataSource offline = new NpgsqlDataSourceBuilder(
            "Host=127.0.0.1;Port=1;Database=postgres;Username=postgres").Build();
        SubscriptionWriteGate gate = new(new RegistrySubscriptionStore(offline), TimeProvider.System, gateEnabled: false);

        SubscriptionEnforcementDecision allowed = await gate.RequireWriteAllowedAsync(TenantA, TenantOperationalState.Active);
        Assert.True(allowed.Allowed);
        Assert.False(allowed.GateEnabled);

        SubscriptionWriteDeniedException denied = await Assert.ThrowsAsync<SubscriptionWriteDeniedException>(
            () => gate.RequireWriteAllowedAsync(TenantA, TenantOperationalState.Suspended));
        Assert.Equal(SubscriptionEnforcement.GateDisabledOperationalInactiveCode, denied.ReasonCode);
    }

    private static string MakePasswordHash(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        Span<byte> hash = stackalloc byte[32];
        Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt, hash, 600_000, HashAlgorithmName.SHA256);
        return Convert.ToBase64String(salt) + "." + Convert.ToBase64String(hash);
    }

    private static string TotpCode(string base32Secret, DateTimeOffset now)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        byte[] key = new byte[20];
        int buffer = 0;
        int bufferedBits = 0;
        int output = 0;
        foreach (char digit in base32Secret)
        {
            int value = alphabet.IndexOf(digit);
            buffer = (buffer << 5) | value;
            bufferedBits += 5;
            if (bufferedBits >= 8)
            {
                bufferedBits -= 8;
                key[output++] = (byte)(buffer >> bufferedBits);
                buffer &= (1 << bufferedBits) - 1;
            }
        }

        Span<byte> counter = stackalloc byte[8];
        Span<byte> digest = stackalloc byte[20];
        long step = now.ToUnixTimeSeconds() / 30;
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
#pragma warning disable CA5350
        HMACSHA1.HashData(key, counter, digest);
#pragma warning restore CA5350
        int offset = digest[^1] & 0x0f;
        int codeValue = (BinaryPrimitives.ReadInt32BigEndian(digest[offset..]) & int.MaxValue) % 1_000_000;
        return codeValue.ToString("D6", CultureInfo.InvariantCulture);
    }

    private static (PlatformOperatorMfaService Service, string PasswordA, string SecretA, string PasswordB, string SecretB)
        MakeMfaService(bool enabled, TimeSpan? sessionLifetime = null)
    {
        const string secretA = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        const string secretB = "ZYXWVUTSRQPONMLKJIHGFEDCBA765432";
        string passwordA = "synthetic-operator-a-password";
        string passwordB = "synthetic-operator-b-password";
        var store = new InMemoryPlatformOperatorCredentialStore();
        store.Add(new PlatformOperatorCredentialMaterial(OperatorId, "operator-a", MakePasswordHash(passwordA), secretA, Enabled: true));
        store.Add(new PlatformOperatorCredentialMaterial(
            Guid.Parse("55555555-5555-5555-5555-555555555555"), "operator-b", MakePasswordHash(passwordB), secretB, Enabled: true));
        var options = new PlatformOperatorMfaOptions
        {
            Enabled = enabled,
            SessionLifetime = sessionLifetime ?? TimeSpan.FromMinutes(15),
        };
        return (new PlatformOperatorMfaService(store, TimeProvider.System, options), passwordA, secretA, passwordB, secretB);
    }

    [Fact]
    public void Wave8MfaDisabledByDefaultDeniesEvenValidCredentials()
    {
        (PlatformOperatorMfaService disabled, string passwordA, string secretA, _, _) = MakeMfaService(enabled: false);
        Assert.False(disabled.Enabled);
        Assert.Null(disabled.Authenticate("operator-a", passwordA, TotpCode(secretA, DateTimeOffset.UtcNow)));

        // The parameterless options object is disabled by definition.
        Assert.False(new PlatformOperatorMfaOptions().Enabled);
        Assert.False(new PlatformPanelOptions().Enabled);
    }

    [Fact]
    public void Wave8MfaIsPerOperatorWithReplayProtectionAndNoSharedToken()
    {
        (PlatformOperatorMfaService mfa, string passwordA, string secretA, string passwordB, string secretB) =
            MakeMfaService(enabled: true);
        Guid operatorB = Guid.Parse("55555555-5555-5555-5555-555555555555");
        string codeA = TotpCode(secretA, DateTimeOffset.UtcNow);

        // Wrong password and unknown operator are indistinguishable failures.
        Assert.Null(mfa.Authenticate("operator-a", "wrong-password", codeA));
        Assert.Null(mfa.Authenticate("operator-unknown", passwordA, codeA));
        Assert.Null(mfa.Authenticate("operator-a", passwordA, "000000"));

        PlatformOperatorSession? sessionA = mfa.Authenticate("operator-a", passwordA, codeA);
        Assert.NotNull(sessionA);
        Assert.Equal(OperatorId, sessionA.OperatorId);
        Assert.True(mfa.IsAuthenticated(OperatorId, sessionA.Token));
        Assert.True(mfa.TryGetOperatorId(sessionA.Token, out Guid resolvedA));
        Assert.Equal(OperatorId, resolvedA);

        // Replay of the same TOTP code is rejected (monotonic step), even
        // with the correct password.
        Assert.Null(mfa.Authenticate("operator-a", passwordA, codeA));

        // Operator B is fully independent: its code works, its session does
        // not authenticate as A and vice versa, and revoking A leaves B live.
        PlatformOperatorSession? sessionB = mfa.Authenticate("operator-b", passwordB, TotpCode(secretB, DateTimeOffset.UtcNow));
        Assert.NotNull(sessionB);
        Assert.False(mfa.IsAuthenticated(OperatorId, sessionB.Token));
        Assert.False(mfa.IsAuthenticated(operatorB, sessionA.Token));

        mfa.Revoke(OperatorId, sessionA.Token);
        Assert.False(mfa.IsAuthenticated(OperatorId, sessionA.Token));
        Assert.False(mfa.TryGetOperatorId(sessionA!.Token, out _));
        Assert.True(mfa.IsAuthenticated(operatorB, sessionB.Token));
    }

    [Fact]
    public void Wave8MfaExpiredSessionIsRejected()
    {
        (PlatformOperatorMfaService mfa, string passwordA, string secretA, _, _) =
            MakeMfaService(enabled: true, sessionLifetime: TimeSpan.Zero);

        PlatformOperatorSession? session = mfa.Authenticate("operator-a", passwordA, TotpCode(secretA, DateTimeOffset.UtcNow));
        Assert.NotNull(session);
        Assert.False(mfa.IsAuthenticated(OperatorId, session.Token));
        Assert.False(mfa.TryGetOperatorId(session.Token, out _));
    }

    [Fact]
    public async Task Wave8PanelWithoutLiveOperatorSessionIsDeniedBeforeStoreAccess()
    {
        await using NpgsqlDataSource offline = new NpgsqlDataSourceBuilder(
            "Host=127.0.0.1;Port=1;Database=postgres;Username=postgres").Build();
        RegistrySubscriptionStore store = new(offline);
        PlatformAdminService admin = new(store);
        (PlatformOperatorMfaService mfa, string passwordA, string secretA, _, _) = MakeMfaService(enabled: true);
        PlatformOperatorSession? session = mfa.Authenticate("operator-a", passwordA, TotpCode(secretA, DateTimeOffset.UtcNow));
        Assert.NotNull(session);

        // Panel disabled: even a live MFA session is refused.
        PlatformPanelService disabledPanel = new(store, admin, mfa, TimeProvider.System, panelEnabled: false);
        await Assert.ThrowsAsync<PlatformPanelAccessDeniedException>(() =>
            disabledPanel.RenewAsync(OperatorId, session!.Token, TenantA, Guid.NewGuid(),
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic"));

        // Panel enabled but no / bogus / foreign-operator token: refused
        // before the (offline) store could ever be opened.
        PlatformPanelService panel = new(store, admin, mfa, TimeProvider.System, panelEnabled: true);
        await Assert.ThrowsAsync<PlatformPanelAccessDeniedException>(() =>
            panel.RenewAsync(OperatorId, null, TenantA, Guid.NewGuid(),
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic"));
        await Assert.ThrowsAsync<PlatformPanelAccessDeniedException>(() =>
            panel.SuspendSubscriptionAsync(OperatorId, "bogus-token", TenantA, Guid.NewGuid(), "synthetic"));
        await Assert.ThrowsAsync<PlatformPanelAccessDeniedException>(() =>
            panel.GetSubscriptionViewAsync(
                Guid.Parse("55555555-5555-5555-5555-555555555555"), session!.Token, TenantA, TenantOperationalState.Active));
        await Assert.ThrowsAsync<PlatformPanelAccessDeniedException>(() =>
            panel.ExtendAsync(OperatorId, null, TenantA, Guid.NewGuid(),
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic"));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task Wave8WriteGateEnforcesRepresentativePathsOnScram()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Active", "B15W8G");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);
        PlatformAdminService service = new(store);
        SubscriptionWriteGate gate = new(store, TimeProvider.System, gateEnabled: true);

        // Guarded-write evidence: the delegate runs only past the gate.
        int guardedWrites = 0;
        async Task GuardedWriteAsync(TenantOperationalState operational)
        {
            await gate.RequireWriteAllowedAsync(tenantId, operational);
            guardedWrites++;
        }

        // Missing subscription: fail closed for writes and reads (gate on).
        SubscriptionWriteDeniedException missing = await Assert.ThrowsAsync<SubscriptionWriteDeniedException>(
            () => GuardedWriteAsync(TenantOperationalState.Active));
        Assert.Equal(SubscriptionEnforcement.SubscriptionMissingCode, missing.ReasonCode);
        Assert.Equal(0, guardedWrites);
        await Assert.ThrowsAsync<SubscriptionWriteDeniedException>(
            () => gate.RequireAllowedAsync(tenantId, TenantOperationalState.Active, isWrite: false));

        // Active contract (clock pinned inside the period by a fixed provider
        // is unavailable here; the contract spans 2026 and the lab clock is
        // real, so use a window around today with explicit synthetic dates).
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(-30);
        DateTimeOffset end = DateTimeOffset.UtcNow.AddDays(30);
        await service.RenewAsync(Operator(), tenantId, Guid.NewGuid(), start, end, end.AddDays(7), end.AddDays(90),
            "synthetic wave8 write-gate contract");

        await GuardedWriteAsync(TenantOperationalState.Active);
        Assert.Equal(1, guardedWrites);

        // Operational suspension wins over an active subscription.
        SubscriptionWriteDeniedException suspendedOp = await Assert.ThrowsAsync<SubscriptionWriteDeniedException>(
            () => GuardedWriteAsync(TenantOperationalState.Suspended));
        Assert.Equal("OperationalSuspended", suspendedOp.ReasonCode);
        Assert.Equal(1, guardedWrites);

        // Commercial suspension: writes denied, reads continue.
        await service.SuspendSubscriptionAsync(Operator(), tenantId, Guid.NewGuid(), "synthetic wave8 suspension");
        SubscriptionWriteDeniedException readOnly = await Assert.ThrowsAsync<SubscriptionWriteDeniedException>(
            () => GuardedWriteAsync(TenantOperationalState.Active));
        Assert.Equal("SubscriptionReadOnly", readOnly.ReasonCode);
        Assert.Equal(1, guardedWrites);
        SubscriptionEnforcementDecision read = await gate.RequireAllowedAsync(
            tenantId, TenantOperationalState.Active, isWrite: false);
        Assert.True(read.Allowed);
        Assert.Equal(SubscriptionState.ReadOnly, read.EffectiveSubscriptionState);

        // Derived expiry (period + grace in the past): read-only outcome.
        DateTimeOffset oldStart = DateTimeOffset.UtcNow.AddDays(-400);
        DateTimeOffset oldEnd = DateTimeOffset.UtcNow.AddDays(-370);
        await service.RenewAsync(Operator(), tenantId, Guid.NewGuid(), oldStart, oldEnd, oldEnd.AddDays(7), oldEnd.AddDays(90),
            "synthetic wave8 expired contract");
        SubscriptionWriteDeniedException expired = await Assert.ThrowsAsync<SubscriptionWriteDeniedException>(
            () => GuardedWriteAsync(TenantOperationalState.Active));
        Assert.Equal("SubscriptionReadOnly", expired.ReasonCode);
        Assert.Equal(1, guardedWrites);
        Assert.True((await gate.RequireAllowedAsync(tenantId, TenantOperationalState.Active, isWrite: false)).Allowed);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task Wave8PanelWithMfaSessionRenewsAndSuspendsOnScramWithoutTouchingGenerations()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Active", "B15W8P");
        (long RevisionBefore, long GenerationBefore) = await TenantCountersAsync(db.RegistryAdmin, tenantId);

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);
        PlatformAdminService admin = new(store);
        (PlatformOperatorMfaService mfa, string passwordA, string secretA, _, _) = MakeMfaService(enabled: true);
        PlatformPanelService panel = new(store, admin, mfa, TimeProvider.System, panelEnabled: true);

        // No session: denied, and the subscription revision does not move.
        await Assert.ThrowsAsync<PlatformPanelAccessDeniedException>(() =>
            panel.RenewAsync(OperatorId, null, tenantId, Guid.NewGuid(),
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic no-session renew"));
        Assert.Null(await store.GetAsync(tenantId));

        PlatformOperatorSession? session = mfa.Authenticate("operator-a", passwordA, TotpCode(secretA, DateTimeOffset.UtcNow));
        Assert.NotNull(session);

        PlatformSubscriptionMutationResult renewed = await panel.RenewAsync(
            OperatorId, session!.Token, tenantId, Guid.NewGuid(),
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic panel renewal");
        Assert.False(renewed.AlreadyApplied);
        Assert.Equal(SubscriptionState.Active, renewed.Subscription.StoredState);

        PlatformSubscriptionMutationResult suspended = await panel.SuspendSubscriptionAsync(
            OperatorId, session.Token, tenantId, Guid.NewGuid(), "synthetic panel suspension");
        Assert.Equal(SubscriptionState.ReadOnly, suspended.Subscription.StoredState);

        PlatformPanelSubscriptionView view = await panel.GetSubscriptionViewAsync(
            OperatorId, session.Token, tenantId, TenantOperationalState.Active);
        Assert.Equal(SubscriptionState.ReadOnly, view.EffectiveSubscriptionState);

        // School actors still cannot mutate through the admin service.
        await Assert.ThrowsAsync<PlatformSubscriptionAccessDeniedException>(() =>
            admin.SuspendSubscriptionAsync(School(tenantId, SchoolRole.Directeur), tenantId, Guid.NewGuid(), "directeur denied"));

        (long revisionAfter, long generationAfter) = await TenantCountersAsync(db.RegistryAdmin, tenantId);
        Assert.Equal(RevisionBefore, revisionAfter);
        Assert.Equal(GenerationBefore, generationAfter);

        string auditText = await ScalarStringAsync(
            db.RegistryAdmin,
            "SELECT string_agg(actor || '|' || action, ';') FROM registry.audit_events WHERE tenant_id = @tenant_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        Assert.Contains("platform-operator:" + OperatorId.ToString("D"), auditText);
        Assert.Contains("subscription.renew", auditText);
        Assert.Contains("subscription.suspend", auditText);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task Wave8ConcurrentRenewAndSuspendLeaveGenerationsUntouchedOnScram()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Active", "B15W8C");
        (long RevisionBefore, long GenerationBefore) = await TenantCountersAsync(db.RegistryAdmin, tenantId);

        async Task<PlatformAdminService> NewServiceAsync()
        {
            NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
            return new PlatformAdminService(new RegistrySubscriptionStore(source));
        }

        PlatformAdminService seedService = await NewServiceAsync();
        await seedService.RenewAsync(Operator(), tenantId, Guid.NewGuid(),
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic wave8 seed");

        Guid renewOperation = Guid.NewGuid();
        Guid suspendOperation = Guid.NewGuid();
        PlatformAdminService renewService = await NewServiceAsync();
        PlatformAdminService suspendService = await NewServiceAsync();

        PlatformSubscriptionMutationResult[] results = await Task.WhenAll(
            Task.Run(() => renewService.RenewAsync(Operator(), tenantId, renewOperation,
                PeriodStart, PeriodEnd.AddYears(1), GraceEnd.AddYears(1), RetentionEnd.AddYears(1),
                "synthetic concurrent renew")),
            Task.Run(() => suspendService.SuspendSubscriptionAsync(Operator(), tenantId, suspendOperation,
                "synthetic concurrent suspend")));

        Assert.All(results, r => Assert.False(r.AlreadyApplied));
        Assert.Equal(1, await AuditCountAsync(db.RegistryAdmin, tenantId, renewOperation));
        Assert.Equal(1, await AuditCountAsync(db.RegistryAdmin, tenantId, suspendOperation));

        await using NpgsqlDataSource verifySource = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionRecord? final = await new RegistrySubscriptionStore(verifySource).GetAsync(tenantId);
        Assert.NotNull(final);
        // Seed (rev 1) + exactly two applied mutations; whichever landed last
        // owns the stored state, and both operation markers survive.
        Assert.Equal(3L, final.Revision);
        Assert.Contains(final.StoredState, new[] { SubscriptionState.Active, SubscriptionState.ReadOnly });
        Assert.Equal(renewOperation.ToString("D"), final.LastRenewalOperationId);
        Assert.Equal(suspendOperation.ToString("D"), final.LastSuspensionOperationId);

        (long revisionAfter, long generationAfter) = await TenantCountersAsync(db.RegistryAdmin, tenantId);
        Assert.Equal(RevisionBefore, revisionAfter);
        Assert.Equal(GenerationBefore, generationAfter);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task Wave8ConcurrentSameOperationRenewAppliesOnceOnScram()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyMigrationAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Active", "B15W8S");

        async Task<PlatformAdminService> NewServiceAsync() =>
            new(new RegistrySubscriptionStore(new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build()));

        PlatformAdminService seedService = await NewServiceAsync();
        await seedService.RenewAsync(Operator(), tenantId, Guid.NewGuid(),
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic wave8 seed");

        Guid sharedOperation = Guid.NewGuid();
        PlatformAdminService serviceA = await NewServiceAsync();
        PlatformAdminService serviceB = await NewServiceAsync();

        PlatformSubscriptionMutationResult[] results = await Task.WhenAll(
            Task.Run(() => serviceA.RenewAsync(Operator(), tenantId, sharedOperation,
                PeriodStart, PeriodEnd.AddYears(1), GraceEnd.AddYears(1), RetentionEnd.AddYears(1),
                "synthetic same-operation renew A")),
            Task.Run(() => serviceB.RenewAsync(Operator(), tenantId, sharedOperation,
                PeriodStart, PeriodEnd.AddYears(2), GraceEnd.AddYears(2), RetentionEnd.AddYears(2),
                "synthetic same-operation renew B")));

        Assert.Equal(1, results.Count(r => !r.AlreadyApplied));
        Assert.Equal(1, results.Count(r => r.AlreadyApplied));
        Assert.Equal(results[0].Subscription, results[1].Subscription);
        Assert.Equal(1, await AuditCountAsync(db.RegistryAdmin, tenantId, sharedOperation));
    }

    // ------------------------------------------------------------ PG helpers

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only migration application; the SQL text is the owned subscription-registry-migration.sql.txt file and values are parameterized.")]
    private static async Task ApplyMigrationAsync(MultiSchoolFixture db)
    {
        string sql = await ReadMigrationSqlAsync();
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ReadMigrationSqlAsync([CallerFilePath] string callerFilePath = "")
    {
        // Search from this source file's compile-time directory, the test base
        // directory, the working directory and the assembly location upwards
        // (an isolated --artifacts-path build moves the latter three outside
        // the repository; CallerFilePath keeps the repo-relative walk exact).
        // PENCIL2_SUBSCRIPTION_MIGRATION_PATH overrides for coordinator labs.
        string[] roots =
        [
            Path.GetDirectoryName(callerFilePath) ?? string.Empty,
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
            Path.GetDirectoryName(typeof(Batch15WiredSubscriptionTests).Assembly.Location) ?? string.Empty,
        ];
        string? overridePath = Environment.GetEnvironmentVariable("PENCIL2_SUBSCRIPTION_MIGRATION_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return await File.ReadAllTextAsync(overridePath.Trim());
        }

        foreach (string root in roots)
        {
            DirectoryInfo? directory = string.IsNullOrEmpty(root) ? null : new DirectoryInfo(root);
            for (int depth = 0; depth < 16 && directory is not null; depth++)
            {
                string candidate = Path.Combine(
                    directory.FullName,
                    "dotnet", "src", "Pencil2.Server", "Tenancy", "Subscriptions",
                    "subscription-registry-migration.sql.txt");
                if (File.Exists(candidate))
                {
                    return await File.ReadAllTextAsync(candidate);
                }

                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException(
            "Could not locate subscription-registry-migration.sql.txt within the repository tree from the test base directory.");
    }

    private static async Task<Guid> InsertTenantAsync(string connectionString, string status, string loginCodePrefix)
    {
        Guid tenantId = Guid.NewGuid();
        string suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status,
                 cluster_id, database_name, credential_ref)
            VALUES (@tenant_id, @login_code, 'Trial', 'Synthetic batch15 school', @status,
                    @cluster_id, @database_name, 'vault://synthetic-batch15')
            """,
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("login_code", NpgsqlDbType.Text) { Value = loginCodePrefix + "-" + suffix },
            new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = status },
            new NpgsqlParameter("cluster_id", NpgsqlDbType.Text) { Value = "b15-" + suffix.ToLowerInvariant() },
            new NpgsqlParameter("database_name", NpgsqlDbType.Text) { Value = "b15_school_" + suffix.ToLowerInvariant() });
        return tenantId;
    }

    private static async Task<(long Revision, long Generation)> TenantCountersAsync(string connectionString, Guid tenantId)
    {
        long revision = Convert.ToInt64(await ExecuteScalarAsync(
            connectionString,
            "SELECT revision FROM registry.tenants WHERE tenant_id = @tenant_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId }), CultureInfo.InvariantCulture);
        long generation = Convert.ToInt64(await ExecuteScalarAsync(
            connectionString,
            "SELECT access_generation FROM registry.tenants WHERE tenant_id = @tenant_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId }), CultureInfo.InvariantCulture);
        return (revision, generation);
    }

    private static async Task<long> AuditCountAsync(string connectionString, Guid tenantId, Guid operationId) =>
        Convert.ToInt64(await ExecuteScalarAsync(
            connectionString,
            "SELECT count(*) FROM registry.audit_events WHERE tenant_id = @tenant_id AND operation_id = @operation_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId }), CultureInfo.InvariantCulture);

    private static async Task<string> ScalarStringAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters) =>
        Assert.IsType<string>(await ExecuteScalarAsync(connectionString, sql, parameters));

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; call sites pass fixed synthetic SQL and values go through parameters.")]
    private static async Task ExecuteAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (NpgsqlParameter parameter in parameters)
        {
            command.Parameters.Add(parameter);
        }

        await command.ExecuteNonQueryAsync();
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; call sites pass fixed synthetic SQL and values go through parameters.")]
    private static async Task<object?> ExecuteScalarAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (NpgsqlParameter parameter in parameters)
        {
            command.Parameters.Add(parameter);
        }

        return await command.ExecuteScalarAsync();
    }
}
