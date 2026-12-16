using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tests.MultiSchool;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// A1 &amp; A3 remediation tests: pure deadline/pre-purge recheck boundaries
/// (runnable everywhere) plus live PostgreSQL 19 journeys covering resumable
/// archive sealing, late-worker auto-reservation, unsettled-payment/request holds,
/// concurrency, evidence failures, existing-school handover restore, and clean
/// new-generation activation after operational deletion without reopening old data.
/// </summary>
public sealed class DirectorLicenseArchivesRemediationTests : IClassFixture<DisposableCluster>
{
    private static readonly DateTimeOffset CutoffUtc = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PurgeAtUtc = new(2027, 4, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly DisposableCluster _cluster;

    public DirectorLicenseArchivesRemediationTests(DisposableCluster cluster) => _cluster = cluster;

    // ------------------------------------------------------------------ pure A1 boundary & pre-purge recheck tests

    [Fact]
    public void A1DeadlineDispositionAutoReservesStrictlyBeforeDeadlineEvenWhenWorkerIsLate()
    {
        DirectorArchiveSnapshot archive = SealedArchive();
        var candidate = Candidate(
            archive.TenantId,
            assignmentProvenAt: PurgeAtUtc.AddSeconds(-1),
            licenseProvenAt: PurgeAtUtc.AddSeconds(-1));

        // Worker runs 10 days after purge_at, but both assignment and Paid license were proven 1s before purge_at.
        DirectorArchiveRules.DeadlineDisposition lateWorkerDisposition = DirectorArchiveRules.EvaluateDeadlineDisposition(
            archive,
            nowUtc: PurgeAtUtc.AddDays(10),
            [candidate],
            hasPendingPreDeadlinePayment: false,
            hasPendingPreDeadlineRequest: false);

        Assert.Equal(DirectorArchiveRules.DeadlineDispositionKind.Reserve, lateWorkerDisposition.Kind);
        Assert.Equal(candidate, lateWorkerDisposition.MatchedSuccessor);
    }

    [Fact]
    public void A1DeadlineDispositionRejectsAtExactBoundaryAndLateRegistration()
    {
        DirectorArchiveSnapshot archive = SealedArchive();
        var atExactDeadline = Candidate(
            archive.TenantId,
            assignmentProvenAt: PurgeAtUtc,
            licenseProvenAt: PurgeAtUtc.AddDays(-5));
        var lateRegistration = Candidate(
            archive.TenantId,
            assignmentProvenAt: PurgeAtUtc.AddSeconds(1),
            licenseProvenAt: PurgeAtUtc.AddSeconds(1));

        DirectorArchiveRules.DeadlineDisposition atBoundary = DirectorArchiveRules.EvaluateDeadlineDisposition(
            archive,
            nowUtc: PurgeAtUtc,
            [atExactDeadline],
            hasPendingPreDeadlinePayment: false,
            hasPendingPreDeadlineRequest: false);
        Assert.Equal(DirectorArchiveRules.DeadlineDispositionKind.PurgeDue, atBoundary.Kind);

        DirectorArchiveRules.DeadlineDisposition late = DirectorArchiveRules.EvaluateDeadlineDisposition(
            archive,
            nowUtc: PurgeAtUtc.AddHours(1),
            [lateRegistration],
            hasPendingPreDeadlinePayment: false,
            hasPendingPreDeadlineRequest: false);
        Assert.Equal(DirectorArchiveRules.DeadlineDispositionKind.PurgeDue, late.Kind);
    }

    [Fact]
    public void A1DeadlineDispositionHoldsOnPendingPreDeadlinePaymentOrRequestAndNeverExtendsDeadline()
    {
        DirectorArchiveSnapshot archive = SealedArchive();

        // Before deadline: pending payment/request does not prematurely force Hold.
        DirectorArchiveRules.DeadlineDisposition beforeDeadline = DirectorArchiveRules.EvaluateDeadlineDisposition(
            archive,
            nowUtc: PurgeAtUtc.AddSeconds(-1),
            candidates: [],
            hasPendingPreDeadlinePayment: true,
            hasPendingPreDeadlineRequest: false);
        Assert.Equal(DirectorArchiveRules.DeadlineDispositionKind.NoChange, beforeDeadline.Kind);

        // At/after deadline: unsettled pre-deadline payment forces Hold(UnsettledPayment).
        DirectorArchiveRules.DeadlineDisposition unsettledPayment = DirectorArchiveRules.EvaluateDeadlineDisposition(
            archive,
            nowUtc: PurgeAtUtc,
            candidates: [],
            hasPendingPreDeadlinePayment: true,
            hasPendingPreDeadlineRequest: false);
        Assert.Equal(DirectorArchiveRules.DeadlineDispositionKind.Hold, unsettledPayment.Kind);
        Assert.Equal(DirectorArchiveReasonCodes.UnsettledPayment, unsettledPayment.ReasonCode);

        // Pending pre-deadline handover request forces Hold(PendingPreDeadlineRequest).
        DirectorArchiveRules.DeadlineDisposition pendingRequest = DirectorArchiveRules.EvaluateDeadlineDisposition(
            archive,
            nowUtc: PurgeAtUtc.AddMinutes(5),
            candidates: [],
            hasPendingPreDeadlinePayment: false,
            hasPendingPreDeadlineRequest: true);
        Assert.Equal(DirectorArchiveRules.DeadlineDispositionKind.Hold, pendingRequest.Kind);
        Assert.Equal(DirectorArchiveReasonCodes.PendingPreDeadlineRequest, pendingRequest.ReasonCode);

        // Tampered deadline (not cutoff + 90 * 24h) is held, never silently extended.
        DirectorArchiveSnapshot extended = archive with { PurgeAtUtc = PurgeAtUtc.AddDays(1) };
        DirectorArchiveRules.DeadlineDisposition tampered = DirectorArchiveRules.EvaluateDeadlineDisposition(
            extended,
            nowUtc: CutoffUtc.AddDays(10),
            candidates: [],
            hasPendingPreDeadlinePayment: false,
            hasPendingPreDeadlineRequest: false);
        Assert.Equal(DirectorArchiveRules.DeadlineDispositionKind.Hold, tampered.Kind);
        Assert.Equal(DirectorArchiveReasonCodes.ManifestOrGenerationMismatch, tampered.ReasonCode);
    }

    [Fact]
    public void A1PrePurgeRecheckBlocksDeletionOnPreDeadlineRightOrPendingPayment()
    {
        DirectorArchiveSnapshot dueArchive = SealedArchive() with { Status = DirectorArchiveStatuses.PurgePending };

        // Pre-deadline successor discovered right before purge -> holds instead of deleting.
        (bool canPurgeClaim, string reasonClaim, bool holdClaim) = DirectorArchiveRules.EvaluatePrePurgeRecheck(
            dueArchive,
            nowUtc: PurgeAtUtc.AddDays(1),
            hasOpenHold: false,
            hasActiveClaim: false,
            [Candidate(dueArchive.TenantId, PurgeAtUtc.AddSeconds(-1), PurgeAtUtc.AddSeconds(-1))],
            hasPendingPreDeadlinePayment: false,
            hasPendingPreDeadlineRequest: false);
        Assert.False(canPurgeClaim);
        Assert.True(holdClaim);
        Assert.Equal(DirectorArchiveReasonCodes.PreDeadlineRightRequiresReview, reasonClaim);

        // Before deadline instant -> refused, not purged.
        (bool canPurgeEarly, string reasonEarly, bool holdEarly) = DirectorArchiveRules.EvaluatePrePurgeRecheck(
            dueArchive,
            nowUtc: PurgeAtUtc.AddSeconds(-1),
            hasOpenHold: false,
            hasActiveClaim: false,
            [],
            hasPendingPreDeadlinePayment: false,
            hasPendingPreDeadlineRequest: false);
        Assert.False(canPurgeEarly);
        Assert.False(holdEarly);
        Assert.Equal(DirectorArchiveReasonCodes.PurgeDeadlineNotReached, reasonEarly);
    }

    // ------------------------------------------------------------------ PostgreSQL 19 A1 & A3 tests

    [MultiSchoolPostgreSqlFact]
    public async Task A1SealPendingIsResumableOnTransientErrorHoldsOnIntegrityFailureAndSealsOnValidProof()
    {
        await using var env = await RemediationEnv.CreateAsync(_cluster);
        var clock = new MutableClock(CutoffUtc.AddDays(1));
        var service = env.CreateArchiveService(clock);

        Guid archiveId = await env.InsertArchiveAsync(generation: 1, status: DirectorArchiveStatuses.Archiving, CutoffUtc);

        // Transient unavailability leaves Archiving intact for resume.
        var transient = new StubSealVerifier(new DirectorArchiveSealVerificationResult(false, false, null, "SchoolSourceUnavailable"));
        DirectorArchiveSealPassResult pass1 = await service.SealPendingAsync(env.RegistrySource, transient, clock.Now.AddDays(7), default);
        Assert.Equal(0, pass1.SealedCount);
        Assert.Equal(0, pass1.HeldCount);
        Assert.Equal(1, pass1.DeferredCount);
        Assert.Equal(DirectorArchiveStatuses.Archiving, (await service.GetAsync(env.RegistrySource, archiveId, default))!.Status);

        // Valid proof seals the archive and leaves purge_at unchanged.
        var valid = new StubSealVerifier(new DirectorArchiveSealVerificationResult(true, true, "seal-v1:g1:abc"));
        DirectorArchiveSealPassResult pass2 = await service.SealPendingAsync(env.RegistrySource, valid, clock.Now.AddDays(7), default);
        Assert.Equal(1, pass2.SealedCount);
        Assert.Single(pass2.SealedTenantIds, env.TenantId);
        DirectorArchiveResponse? sealedArchive = await service.GetAsync(env.RegistrySource, archiveId, default);
        Assert.Equal(DirectorArchiveStatuses.Sealed, sealedArchive!.Status);
        Assert.Equal("seal-v1:g1:abc", sealedArchive.ManifestRef);
        Assert.Equal(PurgeAtUtc, sealedArchive.PurgeAtUtc);

        // Explicit integrity failure on a second generation moves Archiving -> Hold.
        Guid archive2Id = await env.InsertArchiveAsync(generation: 2, status: DirectorArchiveStatuses.Archiving, CutoffUtc.AddDays(10));
        var corrupted = new StubSealVerifier(new DirectorArchiveSealVerificationResult(true, false, null, DirectorArchiveReasonCodes.IntegrityCheckFailed));
        DirectorArchiveSealPassResult pass3 = await service.SealPendingAsync(env.RegistrySource, corrupted, clock.Now.AddDays(7), default);
        Assert.Equal(1, pass3.HeldCount);
        DirectorArchiveResponse? heldArchive = await service.GetAsync(env.RegistrySource, archive2Id, default);
        Assert.Equal(DirectorArchiveStatuses.Hold, heldArchive!.Status);
        Assert.NotNull(heldArchive.OpenHold);
        Assert.Equal(DirectorArchiveReasonCodes.IntegrityCheckFailed, heldArchive.OpenHold!.Reason);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task A1SweepAutoReservesLateWorkerHoldsPendingPreDeadlinePaymentAndRejectsLateRegistration()
    {
        await using var env = await RemediationEnv.CreateAsync(_cluster);
        var clock = new MutableClock(PurgeAtUtc.AddDays(5));
        var service = env.CreateArchiveService(clock);

        // 1. Archive with proven pre-deadline assignment + Paid license: late worker still auto-reserves!
        Guid archive1 = await env.InsertArchiveAsync(generation: 1, status: DirectorArchiveStatuses.Sealed, CutoffUtc, manifestRef: "m1");
        Guid successor1 = await env.SeedDirectorAsync("succ1@synthetic.test");
        Guid assign1 = await env.SeedAssignmentAsync(successor1, "Verified", PurgeAtUtc.AddSeconds(-1));
        await env.SeedPaidLicenseAsync(successor1, PurgeAtUtc.AddSeconds(-1), PurgeAtUtc.AddDays(365), PurgeAtUtc.AddSeconds(-1));

        DirectorArchiveSweepResult sweep1 = await service.SweepDueAsync(env.RegistrySource, default);
        Assert.Equal(1, sweep1.BecameReserved);
        Assert.Equal(0, sweep1.BecamePurgePending);
        DirectorArchiveResponse? reserved = await service.GetAsync(env.RegistrySource, archive1, default);
        Assert.Equal(DirectorArchiveStatuses.Reserved, reserved!.Status);
        Assert.Equal(PurgeAtUtc, reserved.PurgeAtUtc);

        // 2. Archive with pre-deadline pending subscription request: Sweep moves to Hold(UnsettledPayment).
        Guid tenant2 = Guid.NewGuid();
        Guid archive2 = await env.InsertArchiveAsync(generation: 1, status: DirectorArchiveStatuses.Sealed, CutoffUtc, manifestRef: "m2", tenantId: tenant2);
        Guid successor2 = await env.SeedDirectorAsync("succ2@synthetic.test");
        await env.SeedAssignmentAsync(successor2, "Verified", PurgeAtUtc.AddDays(-5), tenantId: tenant2);
        await env.SeedPendingSubscriptionRequestAsync(successor2, tenant2, PurgeAtUtc.AddMinutes(-1));

        DirectorArchiveSweepResult sweep2 = await service.SweepDueAsync(env.RegistrySource, default);
        Assert.Equal(1, sweep2.BecameHold);
        Assert.Equal(DirectorArchiveStatuses.Hold, (await service.GetAsync(env.RegistrySource, archive2, default))!.Status);

        // 3. Archive with late registration at exact purge_at: moves to PurgeOverdue, NOT Reserved.
        Guid tenant3 = Guid.NewGuid();
        Guid archive3 = await env.InsertArchiveAsync(generation: 1, status: DirectorArchiveStatuses.Sealed, CutoffUtc, manifestRef: "m3", tenantId: tenant3);
        Guid successor3 = await env.SeedDirectorAsync("succ3@synthetic.test");
        await env.SeedAssignmentAsync(successor3, "Verified", PurgeAtUtc, tenantId: tenant3);
        await env.SeedPaidLicenseAsync(successor3, PurgeAtUtc, PurgeAtUtc.AddDays(365), PurgeAtUtc);

        DirectorArchiveSweepResult sweep3 = await service.SweepDueAsync(env.RegistrySource, default);
        Assert.Equal(1, sweep3.BecamePurgePending);
        Assert.Equal(1, sweep3.BecamePurgeOverdue);
        Assert.Equal(DirectorArchiveStatuses.PurgeOverdue, (await service.GetAsync(env.RegistrySource, archive3, default))!.Status);
        _ = assign1;
    }

    [MultiSchoolPostgreSqlFact]
    public async Task A1ConcurrentSweepAndBeginPurgeSerializeCleanlyAndPrePurgeRecheckBlocksDeletion()
    {
        await using var env = await RemediationEnv.CreateAsync(_cluster);
        var clock = new MutableClock(PurgeAtUtc.AddDays(2));
        var proof = new StubExternalProof(revocation: true, purgeDecision: true);
        var executor = new StubPurgeExecutor();
        var purgeService = env.CreateArchiveService(
            clock, proof: proof, executor: executor, options: new DirectorArchiveOptions(PurgeExecutionEnabled: true));

        Guid archiveId = await env.InsertArchiveAsync(generation: 1, status: DirectorArchiveStatuses.PurgePending, CutoffUtc, manifestRef: "m1");
        Guid successor = await env.SeedDirectorAsync("concurrent@synthetic.test");
        await env.SeedAssignmentAsync(successor, "Verified", PurgeAtUtc.AddSeconds(-10));
        await env.SeedPaidLicenseAsync(successor, PurgeAtUtc.AddSeconds(-10), PurgeAtUtc.AddDays(365), PurgeAtUtc.AddSeconds(-10));

        // Concurrent BeginPurge vs SweepDue: BeginPurge recheck must detect the pre-deadline right and move to Hold without executing any purge item.
        using var gate = new ManualResetEventSlim(false);
        Task<DirectorArchiveTransitionResult> purgeTask = Task.Run(async () =>
        {
            gate.Wait();
            return await purgeService.BeginPurgeAsync(env.RegistrySource, archiveId, 1, "ext-decision-1", default);
        });
        Task<DirectorArchiveSweepResult> sweepTask = Task.Run(async () =>
        {
            gate.Wait();
            return await purgeService.SweepDueAsync(env.RegistrySource, default);
        });
        gate.Set();
        await Task.WhenAll(purgeTask, sweepTask);

        DirectorArchiveTransitionResult purgeResult = await purgeTask;
        Assert.Equal(DirectorArchiveStatuses.Hold, purgeResult.Status);
        Assert.Empty(executor.Executed);
        Assert.Equal(DirectorArchiveStatuses.Hold, (await purgeService.GetAsync(env.RegistrySource, archiveId, default))!.Status);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task A3ExistingSchoolHandoverRestoresArchiveActivatesSuccessorWithoutRevivingOldUsersOrOffices()
    {
        await using var env = await RemediationEnv.CreateAsync(_cluster, withSchoolDb: true);
        var clock = new MutableClock(CutoffUtc.AddDays(10));
        var ledgerSetup = env.CreateSignedLedgerWithRevocation();
        var externalProof = new DirectorExternalLedgerArchiveProof(ledgerSetup.LedgerPath, ledgerSetup.PublicKeyPath);
        var archiveService = env.CreateArchiveService(clock, proof: externalProof);

        await env.SeedPredecessorSchoolUsersAndSuspendedOfficeAsync();
        Guid archiveId = await env.InsertArchiveAsync(generation: 1, status: DirectorArchiveStatuses.Reserved, CutoffUtc, manifestRef: "seal-v1:g1:xyz");
        Guid successor = await env.SeedDirectorAsync("handover@synthetic.test");
        Guid assignmentId = await env.SeedExistingSchoolHandoverRequestAndAssignmentAsync(successor, CutoffUtc.AddDays(5));
        await env.SeedPaidLicenseAsync(successor, CutoffUtc.AddDays(5), CutoffUtc.AddDays(370), CutoffUtc.AddDays(5));
        await env.InsertClaimAsync(archiveId, successor, assignmentId, CutoffUtc.AddDays(5));

        int activated = await DirectorExistingSchoolHandover.RunAsync(
            env.RegistrySource,
            env.ResolveSchoolAsync,
            archiveService,
            externalProof,
            (_, _) => ledgerSetup.CheckpointRef,
            clock,
            default);

        Assert.Equal(1, activated);
        Assert.Equal(DirectorArchiveStatuses.Restored, (await archiveService.GetAsync(env.RegistrySource, archiveId, default))!.Status);
        Assert.Equal("Active", await env.ReadAssignmentStatusAsync(assignmentId));
        Assert.Equal("Completed", await env.ReadSchoolRequestStatusAsync(assignmentId));
        Assert.Equal("Active", await env.ReadTenantStatusAsync());
        Assert.Equal("Personal", await env.ReadEntitlementModeAsync());
        Assert.True(await env.IsPredecessorDirecteurDisabledAsync());
        Assert.Equal(0L, await env.CountSchoolSessionsAsync());
        Assert.True(await env.IsOfficeBindingStillSuspendedAsync());
        // FirstActivation must never be a bypass for ExistingSchool with archives.
        Assert.Equal(0, await DirectorFirstActivation.RunAsync(env.RegistrySource, env.ResolveSchoolAsync, clock, default));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task A3CleanNewGenerationAfterPurgeActivatesOnlyOnCleanDbWithoutReopeningOldArchive()
    {
        await using var env = await RemediationEnv.CreateAsync(_cluster, withSchoolDb: true);
        var clock = new MutableClock(PurgeAtUtc.AddDays(5));
        Guid archiveId = await env.InsertArchiveAsync(generation: 1, status: DirectorArchiveStatuses.OperationallyDeleted, CutoffUtc, manifestRef: "seal-v1:g1:xyz");
        long closed = await env.ReadTenantAccessGenerationAsync();
        var ledgerSetup = env.CreateSignedLedgerWithPurge(archiveId, closed);
        var externalProof = new DirectorExternalLedgerArchiveProof(ledgerSetup.LedgerPath, ledgerSetup.PublicKeyPath);
        Assert.True(await externalProof.VerifyDeletionAsync(archiveId, env.TenantId, 1, closed, ledgerSetup.CheckpointRef, default));
        Assert.False(await externalProof.VerifyDeletionAsync(archiveId, env.TenantId, 1, closed + 1, ledgerSetup.CheckpointRef, default));
        Assert.False(await externalProof.VerifyDeletionAsync(archiveId, env.TenantId, 1, closed, "ledger-seq:forged", default));
        Assert.False(await externalProof.VerifyBackupExpiryAsync(archiveId, env.TenantId, 1, ledgerSetup.CheckpointRef, default));
        var archiveService = env.CreateArchiveService(clock, proof: externalProof);

        Guid successor = await env.SeedDirectorAsync("clean-gen@synthetic.test");
        Guid assignmentId = await env.SeedExistingSchoolHandoverRequestAndAssignmentAsync(successor, PurgeAtUtc.AddDays(1));
        await env.SeedPaidLicenseAsync(successor, PurgeAtUtc.AddDays(1), PurgeAtUtc.AddDays(366), PurgeAtUtc.AddDays(1));

        // 1. Dirty school database (leftover prior users) must fail closed and refuse activation!
        await env.SeedPredecessorSchoolUsersAndSuspendedOfficeAsync();
        int dirtyAttempt = await DirectorExistingSchoolHandover.RunAsync(
            env.RegistrySource,
            env.ResolveSchoolAsync,
            archiveService,
            externalProof,
            (_, _) => ledgerSetup.CheckpointRef,
            clock,
            default);
        Assert.Equal(0, dirtyAttempt);
        Assert.Equal("Verified", await env.ReadAssignmentStatusAsync(assignmentId));

        // 2. Clean new-generation database succeeds, bumps access_generation, and keeps old archive OperationallyDeleted.
        await env.ResetSchoolDatabaseCleanAsync();
        long accessGenBefore = await env.ReadTenantAccessGenerationAsync();
        int cleanAttempt = await DirectorExistingSchoolHandover.RunAsync(
            env.RegistrySource,
            env.ResolveSchoolAsync,
            archiveService,
            externalProof,
            (_, _) => ledgerSetup.CheckpointRef,
            clock,
            default);
        Assert.Equal(1, cleanAttempt);
        Assert.Equal(DirectorArchiveStatuses.OperationallyDeleted, (await archiveService.GetAsync(env.RegistrySource, archiveId, default))!.Status);
        Assert.Equal("Active", await env.ReadAssignmentStatusAsync(assignmentId));
        Assert.Equal("Completed", await env.ReadSchoolRequestStatusAsync(assignmentId));
        Assert.Equal("Active", await env.ReadTenantStatusAsync());
        Assert.True(await env.ReadTenantAccessGenerationAsync() > accessGenBefore);
    }

    // ------------------------------------------------------------------ helpers

    private static DirectorArchiveSnapshot SealedArchive() => new(
        Id: Guid.NewGuid(),
        TenantId: Guid.NewGuid(),
        Generation: 1,
        CutoffUtc: CutoffUtc,
        PurgeAtUtc: PurgeAtUtc,
        Status: DirectorArchiveStatuses.Sealed,
        Revision: 2,
        ClaimId: null,
        ManifestRef: "seal-v1:g1:abc");

    private static DirectorArchiveRules.DeadlineSuccessorCandidate Candidate(
        Guid tenantId,
        DateTimeOffset assignmentProvenAt,
        DateTimeOffset licenseProvenAt,
        string licenseKind = "Paid") => new(
        Eligibility: new DirectorArchiveEligibilitySnapshot(
            AssignmentId: Guid.NewGuid(),
            DirectorId: Guid.NewGuid(),
            TenantId: tenantId,
            AssignmentStatus: "Verified",
            AssignmentStartsAtUtc: assignmentProvenAt,
            AssignmentEndsAtUtc: PurgeAtUtc.AddDays(365),
            LicenseKind: licenseKind,
            LicenseStartsAtUtc: licenseProvenAt,
            LicenseEndsAtUtc: PurgeAtUtc.AddDays(365),
            LicenseRevision: 1),
        AssignmentProvenAtUtc: assignmentProvenAt,
        LicenseProvenAtUtc: licenseProvenAt,
        AlreadyClaimedElsewhere: false);

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class StubSealVerifier(DirectorArchiveSealVerificationResult result) : IDirectorArchiveSealVerifier
    {
        public Task<DirectorArchiveSealVerificationResult> VerifyAndBuildManifestAsync(DirectorArchiveSnapshot archive, CancellationToken ct) =>
            Task.FromResult(result);
    }

    private sealed class StubExternalProof(bool revocation, bool purgeDecision) : IDirectorArchiveExternalProof
    {
        public Task<bool> VerifyRevocationCheckpointAsync(Guid tenantId, long generation, string checkpointRef, CancellationToken ct) =>
            Task.FromResult(revocation);

        public Task<bool> VerifyPurgeDecisionAsync(Guid archiveId, Guid tenantId, long generation, string proofRef, CancellationToken ct) =>
            Task.FromResult(purgeDecision);

        public Task<bool> VerifyBackupExpiryAsync(Guid archiveId, Guid tenantId, long generation, string proofRef, CancellationToken ct) =>
            Task.FromResult(true);
    }

    private sealed class StubPurgeExecutor : IDirectorArchivePurgeExecutor
    {
        public List<DirectorArchivePurgeItem> Executed { get; } = [];
        public Task<DirectorArchivePurgeItemOutcome> ExecuteItemAsync(DirectorArchivePurgeItem item, CancellationToken ct)
        {
            Executed.Add(item);
            return Task.FromResult(new DirectorArchivePurgeItemOutcome(true));
        }
    }

    private sealed class RemediationEnv : IAsyncDisposable
    {
        private readonly string _tempDir;
        public MultiSchoolFixture Fixture { get; }
        public NpgsqlDataSource RegistrySource { get; }
        public NpgsqlDataSource? SchoolSource { get; }
        public Guid TenantId { get; }

        private RemediationEnv(MultiSchoolFixture fixture, NpgsqlDataSource registrySource, NpgsqlDataSource? schoolSource, Guid tenantId, string tempDir)
        {
            Fixture = fixture;
            RegistrySource = registrySource;
            SchoolSource = schoolSource;
            TenantId = tenantId;
            _tempDir = tempDir;
        }

        public static async Task<RemediationEnv> CreateAsync(DisposableCluster cluster, bool withSchoolDb = false)
        {
            MultiSchoolFixture fixture = await cluster.GetAsync();
            var registrySource = NpgsqlDataSource.Create(fixture.RegistryAdmin);
            Guid tenantId = fixture.IdA;

            await using (NpgsqlConnection conn = await registrySource.OpenConnectionAsync())
            {
                await RegistrySchema.MigrateAsync(conn);
                await using var drop = new NpgsqlCommand("DROP SCHEMA IF EXISTS director CASCADE;", conn);
                await drop.ExecuteNonQueryAsync();

                string coreSql = await ReadDirectorSqlAsync("Schema/00-core.sql");
                string subSql = await ReadDirectorSqlAsync("SubscriptionRequests/SubscriptionRequests.sql");
                string archivesSql = await ReadDirectorSqlAsync("Archives/Archives.sql");
                string provisioningSql = await ReadDirectorSqlAsync("Provisioning/Provisioning.sql");
                string transferSql = await ReadDirectorSqlAsync("Transfers/Transfers.sql");
                string generationSql = await ReadDirectorSqlAsync("Transfers/z-generation-evidence.sql");
                string guardsSql = await ReadDirectorSqlAsync("Schema/17-guards.sql");
                await using (var ddl = new NpgsqlCommand(string.Join("\n", coreSql, subSql, archivesSql,
                    provisioningSql, transferSql, generationSql, guardsSql), conn))
                {
                    await ddl.ExecuteNonQueryAsync();
                }

                await using var seedTenant = new NpgsqlCommand(
                    """
                    INSERT INTO registry.tenants (tenant_id, login_code_normalized, display_name, status, cluster_id, database_name, credential_ref, credential_version, school_code_normalized, tenant_kind, school_code_verified_at, access_generation)
                    VALUES (@id, 'SCH-A', 'Synthetic School A', 'Archived', 'c1', 'school_a', 'ref-a', 1, 'SCH-A', 'Production', now(), 2)
                    ON CONFLICT (tenant_id) DO UPDATE SET status = 'Archived';
                    """, conn);
                seedTenant.Parameters.AddWithValue("id", tenantId);
                await seedTenant.ExecuteNonQueryAsync();
            }

            NpgsqlDataSource? schoolSource = null;
            if (withSchoolDb)
            {
                schoolSource = NpgsqlDataSource.Create(fixture.AdminA);
                await using NpgsqlConnection sConn = await schoolSource.OpenConnectionAsync();
                await using var sCmd = new NpgsqlCommand(
                    """
                    DROP SCHEMA IF EXISTS school_identity CASCADE;
                    CREATE SCHEMA school_identity;
                    CREATE TABLE school_identity.identity (tenant_id uuid PRIMARY KEY);
                    INSERT INTO school_identity.identity (tenant_id) VALUES (@id);
                    DROP TABLE IF EXISTS public.server_sessions, public.server_user_session_generations, public.settings, public.users CASCADE;
                    CREATE TABLE public.users (
                        id bigserial PRIMARY KEY,
                        name text NOT NULL UNIQUE,
                        full_name text NOT NULL,
                        role text NOT NULL,
                        password_hash text NULL,
                        disabled boolean NOT NULL DEFAULT false,
                        must_change_password boolean NOT NULL DEFAULT false,
                        director_account_id uuid NULL,
                        is_personally_managed_director boolean NOT NULL DEFAULT false,
                        revision bigint NOT NULL DEFAULT 1,
                        created_at text NOT NULL
                    );
                    CREATE TABLE public.settings (key text PRIMARY KEY, value text NOT NULL);
                    CREATE TABLE public.server_sessions (
                        token_hash text PRIMARY KEY,
                        user_id bigint NOT NULL,
                        tenant_id uuid NULL
                    );
                    CREATE TABLE public.server_user_session_generations (
                        user_id bigint PRIMARY KEY,
                        latest_generation bigint NOT NULL,
                        min_valid_generation bigint NOT NULL,
                        updated_at_utc text NOT NULL
                    );
                    """, sConn);
                sCmd.Parameters.AddWithValue("id", tenantId);
                await sCmd.ExecuteNonQueryAsync();
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "nibras-rem-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            return new RemediationEnv(fixture, registrySource, schoolSource, tenantId, tempDir);
        }

        public DirectorArchiveLifecycleService CreateArchiveService(
            TimeProvider clock,
            IDirectorArchiveExternalProof? proof = null,
            IDirectorArchivePurgeExecutor? executor = null,
            DirectorArchiveOptions? options = null) =>
            new(
                new DirectorDatabase(RegistrySource, RegistrySource, RegistrySource, RegistrySource),
                new RejectAllOwnerSessions(),
                clock,
                options ?? new DirectorArchiveOptions(PurgeExecutionEnabled: false),
                proof,
                executor);

        public Task<NpgsqlDataSource?> ResolveSchoolAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult(tenantId == TenantId ? SchoolSource : null);

        public async Task<Guid> InsertArchiveAsync(long generation, string status, DateTimeOffset cutoff, string? manifestRef = null, Guid? tenantId = null)
        {
            Guid id = Guid.NewGuid();
            await using NpgsqlConnection conn = await RegistrySource.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO director.archives (id, tenant_id, generation, cutoff, purge_at, status, revision, manifest_ref)
                VALUES (@id, @tenant_id, @gen, @cutoff, @purge_at, @status, 1, @manifest_ref)
                """, conn);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("tenant_id", tenantId ?? TenantId);
            cmd.Parameters.AddWithValue("gen", generation);
            cmd.Parameters.AddWithValue("cutoff", cutoff);
            cmd.Parameters.AddWithValue("purge_at", DirectorArchiveRules.ComputePurgeAt(cutoff));
            cmd.Parameters.AddWithValue("status", status);
            cmd.Parameters.Add(new NpgsqlParameter("manifest_ref", NpgsqlDbType.Text) { Value = (object?)manifestRef ?? DBNull.Value });
            await cmd.ExecuteNonQueryAsync();
            return id;
        }

        public async Task<Guid> SeedDirectorAsync(string contact)
        {
            Guid id = Guid.NewGuid();
            await using NpgsqlConnection conn = await RegistrySource.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO director.accounts (id, full_name, contact, verified_at, password_hash, status)
                VALUES (@id, 'Successor Director', @contact, @verified, 'hash', 'Active')
                """, conn);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("contact", contact);
            cmd.Parameters.AddWithValue("verified", CutoffUtc.AddDays(-10));
            await cmd.ExecuteNonQueryAsync();
            return id;
        }

        public async Task<Guid> SeedAssignmentAsync(Guid directorId, string status, DateTimeOffset startsAt, Guid? tenantId = null)
        {
            Guid id = Guid.NewGuid();
            await using NpgsqlConnection conn = await RegistrySource.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO director.assignments (id, director_id, tenant_id, status, starts_at)
                VALUES (@id, @director, @tenant, @status, @starts_at)
                """, conn);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("director", directorId);
            cmd.Parameters.AddWithValue("tenant", tenantId ?? TenantId);
            cmd.Parameters.AddWithValue("status", status);
            cmd.Parameters.AddWithValue("starts_at", startsAt);
            await cmd.ExecuteNonQueryAsync();
            return id;
        }

        public async Task SeedPaidLicenseAsync(Guid directorId, DateTimeOffset startsAt, DateTimeOffset endsAt, DateTimeOffset ledgerCreatedAt)
        {
            Guid opId = Guid.NewGuid();
            await using NpgsqlConnection conn = await RegistrySource.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO director.licenses (director_id, kind, starts_at, ends_at, revision, operation_id)
                VALUES (@director, 'Paid', @starts_at, @ends_at, 1, @op_id);
                INSERT INTO director.license_ledger (operation_id, director_id, request_id, kind, starts_at, ends_at, payment_ref, created_at)
                VALUES (@op_id, @director, @req_id, 'Paid', @starts_at, @ends_at, @pay_ref, @created_at);
                """, conn);
            cmd.Parameters.AddWithValue("director", directorId);
            cmd.Parameters.AddWithValue("starts_at", startsAt);
            cmd.Parameters.AddWithValue("ends_at", endsAt);
            cmd.Parameters.AddWithValue("op_id", opId);
            cmd.Parameters.AddWithValue("req_id", Guid.NewGuid());
            cmd.Parameters.AddWithValue("pay_ref", "pay-" + opId.ToString("N"));
            cmd.Parameters.AddWithValue("created_at", ledgerCreatedAt);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task SeedPendingSubscriptionRequestAsync(Guid directorId, Guid tenantId, DateTimeOffset createdAt)
        {
            await using NpgsqlConnection conn = await RegistrySource.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO director.subscription_requests
                    (id, director_id, tenant_id, kind, status, idempotency_key, create_fingerprint, created_at)
                VALUES (@id, @director, @tenant, 'Purchase', 'Pending', @key, 'fp', @created_at)
                """, conn);
            cmd.Parameters.AddWithValue("id", Guid.NewGuid());
            cmd.Parameters.AddWithValue("director", directorId);
            cmd.Parameters.AddWithValue("tenant", tenantId);
            cmd.Parameters.AddWithValue("key", "k-" + Guid.NewGuid().ToString("N"));
            cmd.Parameters.AddWithValue("created_at", createdAt);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<Guid> SeedExistingSchoolHandoverRequestAndAssignmentAsync(Guid directorId, DateTimeOffset startsAt)
        {
            Guid requestId = Guid.NewGuid();
            await using NpgsqlConnection conn = await RegistrySource.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO director.school_requests (id, director_id, tenant_id, kind, school_code, school_name, academy, directorate, cycles, status, revision)
                VALUES (@id, @director, @tenant, 'JoinExisting', 'SCH-A', 'School A', 'Acad', 'Dir', ARRAY['secondary_collegial'], 'AwaitingHandover', 1);
                INSERT INTO director.entitlement_sources (tenant_id, mode) VALUES (@tenant, 'Shadow');
                UPDATE director.entitlement_sources SET mode='Personal', migration_operation_id=@id WHERE tenant_id=@tenant;
                INSERT INTO director.assignments (id, director_id, tenant_id, status, starts_at)
                VALUES (@id, @director, @tenant, 'Verified', @starts_at);
                """, conn);
            cmd.Parameters.AddWithValue("id", requestId);
            cmd.Parameters.AddWithValue("director", directorId);
            cmd.Parameters.AddWithValue("tenant", TenantId);
            cmd.Parameters.AddWithValue("starts_at", startsAt);
            await cmd.ExecuteNonQueryAsync();
            return requestId;
        }

        public async Task InsertClaimAsync(Guid archiveId, Guid directorId, Guid assignmentId, DateTimeOffset provenAt)
        {
            Guid claimId = Guid.NewGuid();
            await using NpgsqlConnection conn = await RegistrySource.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO director.archive_claims
                    (id, archive_id, tenant_id, generation, director_id, assignment_id, license_revision, assignment_proven_at, license_proven_at, reserved_at, status)
                VALUES (@id, @archive_id, @tenant, 1, @director, @assignment, 1, @proven_at, @proven_at, @proven_at, 'Reserved');
                UPDATE director.archives SET claim_id = @id WHERE id = @archive_id;
                """, conn);
            cmd.Parameters.AddWithValue("id", claimId);
            cmd.Parameters.AddWithValue("archive_id", archiveId);
            cmd.Parameters.AddWithValue("tenant", TenantId);
            cmd.Parameters.AddWithValue("director", directorId);
            cmd.Parameters.AddWithValue("assignment", assignmentId);
            cmd.Parameters.AddWithValue("proven_at", provenAt);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task SeedPredecessorSchoolUsersAndSuspendedOfficeAsync()
        {
            await using NpgsqlConnection sConn = await SchoolSource!.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO public.users (name, full_name, role, password_hash, disabled, director_account_id, is_personally_managed_director, created_at)
                VALUES ('old-dir', 'Old Director', 'directeur', 'old-hash', false, @old_dir, true, '2026-01-01T00:00:00Z');
                INSERT INTO public.server_sessions (token_hash, user_id, tenant_id)
                VALUES ('old-session-hash', 1, @tenant);
                INSERT INTO public.settings (key, value)
                VALUES ('office_binding.device.dev1', '{"status":"Suspended"}');
                """, sConn);
            cmd.Parameters.AddWithValue("old_dir", Guid.NewGuid());
            cmd.Parameters.AddWithValue("tenant", TenantId);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task ResetSchoolDatabaseCleanAsync()
        {
            await using NpgsqlConnection sConn = await SchoolSource!.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand("TRUNCATE public.users, public.settings, public.server_sessions RESTART IDENTITY;", sConn);
            await cmd.ExecuteNonQueryAsync();
        }

        public (string LedgerPath, string PublicKeyPath, string CheckpointRef) CreateSignedLedgerWithRevocation()
        {
            string ledgerPath = Path.Combine(_tempDir, "ledger.jsonl");
            string privPath = Path.Combine(_tempDir, "priv.pem");
            string pubPath = Path.Combine(_tempDir, "pub.pem");
            using var rsa = RSA.Create(2048);
            File.WriteAllText(privPath, rsa.ExportPkcs8PrivateKeyPem());
            File.WriteAllText(pubPath, rsa.ExportSubjectPublicKeyInfoPem());

            DirectorSignedExternalLedger.AppendAndSignAtomic(
                ledgerPath, privPath, pubPath,
                [
                    new DirectorSignedLedgerAppendRequest(
                        Guid.NewGuid(),
                        DirectorSignedLedgerEventKind.Revocation,
                        TenantId,
                        Generation: 1,
                        ArchiveId: null,
                        OccurredAtUtc: CutoffUtc,
                        CutoffAtUtc: CutoffUtc,
                        PurgeAtUtc: PurgeAtUtc,
                        ArchiveGeneration: 1,
                        AccessGeneration: 1),
                ]);
            DirectorSignedExternalLedger.TryLoadAndVerify(ledgerPath, pubPath, out IReadOnlyList<DirectorSignedLedgerEntry> entries, out _);
            return (ledgerPath, pubPath, DirectorExternalLedgerArchiveProof.BuildCheckpointRef(entries[^1]));
        }

        public (string LedgerPath, string PublicKeyPath, string CheckpointRef) CreateSignedLedgerWithPurge(Guid archiveId, long closed)
        {
            string ledgerPath = Path.Combine(_tempDir, "ledger-purge.jsonl");
            string privPath = Path.Combine(_tempDir, "priv-p.pem");
            string pubPath = Path.Combine(_tempDir, "pub-p.pem");
            using var rsa = RSA.Create(2048);
            File.WriteAllText(privPath, rsa.ExportPkcs8PrivateKeyPem());
            File.WriteAllText(pubPath, rsa.ExportSubjectPublicKeyInfoPem());

            DirectorSignedExternalLedger.AppendAndSignAtomic(
                ledgerPath, privPath, pubPath,
                [
                    new DirectorSignedLedgerAppendRequest(
                        Guid.NewGuid(),
                        DirectorSignedLedgerEventKind.OperationallyDeleted,
                        TenantId,
                        Generation: 1,
                        ArchiveId: archiveId,
                        OccurredAtUtc: PurgeAtUtc.AddDays(1),
                        CutoffAtUtc: CutoffUtc,
                        PurgeAtUtc: PurgeAtUtc,
                        ArchiveGeneration: 1,
                        AccessGeneration: closed),
                ]);
            DirectorSignedExternalLedger.TryLoadAndVerify(ledgerPath, pubPath, out IReadOnlyList<DirectorSignedLedgerEntry> entries, out _);
            return (ledgerPath, pubPath, DirectorExternalLedgerArchiveProof.BuildCheckpointRef(entries[^1]));
        }

        public async Task<string> ReadAssignmentStatusAsync(Guid assignmentId) =>
            await ScalarAsync<string>("SELECT status FROM director.assignments WHERE id = @id", assignmentId);

        public async Task<string> ReadSchoolRequestStatusAsync(Guid requestId) =>
            await ScalarAsync<string>("SELECT status FROM director.school_requests WHERE id = @id", requestId);

        public async Task<string> ReadTenantStatusAsync() =>
            await ScalarAsync<string>("SELECT status FROM registry.tenants WHERE tenant_id = @id", TenantId);

        public async Task<long> ReadTenantAccessGenerationAsync() =>
            await ScalarAsync<long>("SELECT access_generation FROM registry.tenants WHERE tenant_id = @id", TenantId);

        public async Task<string> ReadEntitlementModeAsync() =>
            await ScalarAsync<string>("SELECT mode FROM director.entitlement_sources WHERE tenant_id = @id", TenantId);

        public async Task<bool> IsPredecessorDirecteurDisabledAsync()
        {
            await using NpgsqlConnection conn = await SchoolSource!.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand("SELECT disabled FROM public.users WHERE name = 'old-dir'", conn);
            return Convert.ToBoolean(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        }

        public async Task<long> CountSchoolSessionsAsync()
        {
            await using NpgsqlConnection conn = await SchoolSource!.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand("SELECT count(*) FROM public.server_sessions", conn);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        }

        public async Task<bool> IsOfficeBindingStillSuspendedAsync()
        {
            await using NpgsqlConnection conn = await SchoolSource!.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand("SELECT value FROM public.settings WHERE key = 'office_binding.device.dev1'", conn);
            string? val = await cmd.ExecuteScalarAsync() as string;
            return val is not null && val.Contains("Suspended", StringComparison.Ordinal);
        }

        private async Task<T> ScalarAsync<T>(string sql, Guid id)
        {
            await using NpgsqlConnection conn = await RegistrySource.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", id);
            return (T)(await cmd.ExecuteScalarAsync())!;
        }

        private static async Task<string> ReadDirectorSqlAsync(
            string relativePath,
            [System.Runtime.CompilerServices.CallerFilePath] string callerPath = "")
        {
            foreach (string start in new[]
            {
                Path.GetDirectoryName(callerPath) ?? string.Empty,
                AppContext.BaseDirectory,
                Directory.GetCurrentDirectory(),
            })
            {
                if (string.IsNullOrWhiteSpace(start))
                {
                    continue;
                }

                var dir = new DirectoryInfo(start);
                for (int i = 0; i < 12 && dir is not null; i++)
                {
                    string candidate = Path.Combine(dir.FullName, "dotnet", "src", "Pencil2.Server", "DirectorLicensing", relativePath);
                    if (File.Exists(candidate))
                    {
                        return await File.ReadAllTextAsync(candidate);
                    }

                    dir = dir.Parent;
                }
            }

            throw new FileNotFoundException("SQL file not found: " + relativePath);
        }

        public async ValueTask DisposeAsync()
        {
            if (SchoolSource is not null)
            {
                await SchoolSource.DisposeAsync();
            }

            await RegistrySource.DisposeAsync();
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        private sealed class RejectAllOwnerSessions : IOwnerSessions
        {
            public Task<Guid?> AuthenticateAsync(HttpContext context, CancellationToken ct) => Task.FromResult<Guid?>(null);
            public Task<bool> ConsumeAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid o, string s, Guid ch, string p, string r, Guid rid, long rev, string act, string pay, CancellationToken ct) =>
                Task.FromResult(false);
        }
    }
}
