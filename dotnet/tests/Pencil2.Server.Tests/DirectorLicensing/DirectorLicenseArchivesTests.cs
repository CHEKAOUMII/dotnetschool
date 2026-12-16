using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tests.MultiSchool;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Unit 15 archive lifecycle (implementation plan P15; acceptance V18/V19/V31).
/// Pure boundaries (90 x 24h deadline, strict-before claim proofs, effective overdue display,
/// hold review lateness, backup classification, deterministic generation-scoped purge plans) run
/// without a database. The PostgreSQL cases seed the parent-owned <c>director.archives</c> row in
/// Archiving (as unit 14 cutover would), apply this unit's Archives.sql, and drive the real
/// service transitions; the physical purge executor and the external proof verifier are fakes, so
/// no destructive operation ever runs. Trial-workspace rows are seeded to prove a purge of one
/// generation never touches successor trial data.
/// </summary>
public sealed class DirectorLicenseArchivesTests : IClassFixture<DisposableCluster>
{
    private static readonly DateTimeOffset CutoffUtc = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);

    // 2027-01-01T10:00Z + 90*24h = 2027-04-01T10:00Z (verification section 2 reference times).
    private static readonly DateTimeOffset PurgeAtUtc = new(2027, 4, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly DisposableCluster _cluster;

    public DirectorLicenseArchivesTests(DisposableCluster cluster) => _cluster = cluster;

    // ------------------------------------------------------------------ pure rules

    [Fact]
    public void V31DeadlineIsExactly90Times24HoursFromCutoff()
    {
        Assert.Equal(PurgeAtUtc, DirectorArchiveRules.ComputePurgeAt(CutoffUtc));
        Assert.Equal(TimeSpan.FromHours(90 * 24), DirectorArchiveRules.ComputePurgeAt(CutoffUtc) - CutoffUtc);
        // A leap-year cutoff keeps the fixed duration (not calendar months).
        var leapCutoff = new DateTimeOffset(2028, 1, 31, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(leapCutoff.AddDays(90), DirectorArchiveRules.ComputePurgeAt(leapCutoff));
    }

    [Fact]
    public void V18ClaimProofStrictlyBeforeDeadlinePassesAtDeadlineFails()
    {
        Assert.True(DirectorArchiveRules.IsProofInTime(PurgeAtUtc.AddSeconds(-1), PurgeAtUtc));
        Assert.False(DirectorArchiveRules.IsProofInTime(PurgeAtUtc, PurgeAtUtc));
        Assert.False(DirectorArchiveRules.IsProofInTime(PurgeAtUtc.AddSeconds(1), PurgeAtUtc));

        DirectorArchiveEligibilitySnapshot snapshot = EligibleSnapshot();
        (bool before, string beforeCode) = DirectorArchiveRules.EvaluateEligibility(
            snapshot, snapshot.DirectorId, snapshot.TenantId, expectedLicenseRevision: 3,
            PurgeAtUtc.AddSeconds(-1), PurgeAtUtc.AddSeconds(-1), PurgeAtUtc);
        Assert.True(before);
        Assert.Equal(DirectorArchiveReasonCodes.Applied, beforeCode);

        (bool at, string atCode) = DirectorArchiveRules.EvaluateEligibility(
            snapshot, snapshot.DirectorId, snapshot.TenantId, expectedLicenseRevision: 3,
            PurgeAtUtc, PurgeAtUtc, PurgeAtUtc);
        Assert.False(at);
        Assert.Equal(DirectorArchiveReasonCodes.ProofAtOrAfterDeadline, atCode);
    }

    [Fact]
    public void V18EligibilityRequiresVerifiedAssignmentAndPaidLicenseCoveringTheProof()
    {
        DirectorArchiveEligibilitySnapshot snapshot = EligibleSnapshot();
        DateTimeOffset proof = PurgeAtUtc.AddDays(-10);

        Assert.True(Evaluate(snapshot with { AssignmentStatus = "Verified" }, proof).Eligible);

        Assert.Equal(
            DirectorArchiveReasonCodes.AssignmentNotVerifiedAtProof,
            Evaluate(snapshot with { AssignmentStatus = "Pending" }, proof).ReasonCode);
        Assert.Equal(
            DirectorArchiveReasonCodes.AssignmentNotVerifiedAtProof,
            Evaluate(snapshot with { AssignmentStartsAtUtc = proof.AddDays(1) }, proof).ReasonCode);
        Assert.Equal(
            DirectorArchiveReasonCodes.AssignmentNotVerifiedAtProof,
            Evaluate(snapshot with { AssignmentEndsAtUtc = proof }, proof).ReasonCode);

        // Trial/Grant balance kinds never reserve an archive (spec section 6).
        Assert.Equal(
            DirectorArchiveReasonCodes.LicenseNotPaidActiveAtProof,
            Evaluate(snapshot with { LicenseKind = "Trial" }, proof).ReasonCode);
        Assert.Equal(
            DirectorArchiveReasonCodes.LicenseNotPaidActiveAtProof,
            Evaluate(snapshot with { LicenseKind = "Grant" }, proof).ReasonCode);
        Assert.Equal(
            DirectorArchiveReasonCodes.LicenseNotPaidActiveAtProof,
            Evaluate(snapshot with { LicenseEndsAtUtc = proof.AddDays(-1) }, proof).ReasonCode);
        Assert.Equal(
            DirectorArchiveReasonCodes.LicenseRevisionMismatch,
            DirectorArchiveRules.EvaluateEligibility(
                snapshot, snapshot.DirectorId, snapshot.TenantId, expectedLicenseRevision: 99, proof, proof, PurgeAtUtc).ReasonCode);
    }

    [Fact]
    public void V31EffectiveStatusOverdueIsComputedFromTheDeadlineWithoutClaimingDeletion()
    {
        Assert.Equal("Sealed", DirectorArchiveRules.EffectiveStatus("Sealed", PurgeAtUtc, PurgeAtUtc.AddSeconds(-1), purgeExecutionEnabled: false));
        Assert.Equal("PurgeOverdue", DirectorArchiveRules.EffectiveStatus("Sealed", PurgeAtUtc, PurgeAtUtc, purgeExecutionEnabled: false));
        Assert.Equal("PurgePending", DirectorArchiveRules.EffectiveStatus("Sealed", PurgeAtUtc, PurgeAtUtc.AddDays(1), purgeExecutionEnabled: true));
        Assert.Equal("PurgeOverdue", DirectorArchiveRules.EffectiveStatus("PurgePending", PurgeAtUtc, PurgeAtUtc.AddSeconds(1), purgeExecutionEnabled: false));
        // A proven reservation is never display-overdue, and nothing here says "deleted".
        Assert.Equal("Reserved", DirectorArchiveRules.EffectiveStatus("Reserved", PurgeAtUtc, PurgeAtUtc.AddDays(30), purgeExecutionEnabled: false));
        Assert.Equal("Hold", DirectorArchiveRules.EffectiveStatus("Hold", PurgeAtUtc, PurgeAtUtc.AddDays(30), purgeExecutionEnabled: false));
    }

    [Fact]
    public void V31HoldReviewOverdueAndResumeDestinationByDeadlineState()
    {
        DateTimeOffset reviewDue = PurgeAtUtc.AddDays(-30);
        Assert.False(DirectorArchiveRules.IsReviewOverdue(reviewDue, reviewDue.AddSeconds(-1)));
        Assert.False(DirectorArchiveRules.IsReviewOverdue(reviewDue, reviewDue));
        Assert.True(DirectorArchiveRules.IsReviewOverdue(reviewDue, reviewDue.AddSeconds(1)));

        // Proven prior right resumes as Reserved even after the deadline; no new right is created.
        Assert.Equal("Reserved", DirectorArchiveRules.ResumeStatusAfterHold(Guid.NewGuid(), "manifest-1", PurgeAtUtc.AddDays(5), PurgeAtUtc));
        Assert.Equal("Archiving", DirectorArchiveRules.ResumeStatusAfterHold(null, null, PurgeAtUtc.AddDays(-5), PurgeAtUtc));
        Assert.Equal("Archiving", DirectorArchiveRules.ResumeStatusAfterHold(null, "  ", PurgeAtUtc.AddDays(5), PurgeAtUtc));
        Assert.Equal("Sealed", DirectorArchiveRules.ResumeStatusAfterHold(null, "manifest-1", PurgeAtUtc.AddSeconds(-1), PurgeAtUtc));
        Assert.Equal("PurgePending", DirectorArchiveRules.ResumeStatusAfterHold(null, "manifest-1", PurgeAtUtc, PurgeAtUtc));
    }

    [Fact]
    public void V19PurgePlanIsDeterministicAndScopedToOneArchiveGeneration()
    {
        Guid archiveId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();

        string first = DirectorArchiveRules.ComputePlanId(archiveId, tenantId, generation: 1, "manifest-a");
        string replay = DirectorArchiveRules.ComputePlanId(archiveId, tenantId, generation: 1, "manifest-a");
        string otherGeneration = DirectorArchiveRules.ComputePlanId(archiveId, tenantId, generation: 2, "manifest-a");
        string otherManifest = DirectorArchiveRules.ComputePlanId(archiveId, tenantId, generation: 1, "manifest-b");

        Assert.Equal(first, replay);
        Assert.NotEqual(first, otherGeneration);
        Assert.NotEqual(first, otherManifest);

        IReadOnlyList<DirectorArchivePurgeItem> items = DirectorArchiveRules.BuildPurgeItems(tenantId, generation: 2, "manifest-a");
        Assert.Equal(4, items.Count);
        Assert.All(items, item =>
        {
            Assert.Contains(tenantId.ToString("N"), item.ItemRef, StringComparison.Ordinal);
            Assert.Contains(":g2:", item.ItemRef, StringComparison.Ordinal);
            Assert.Contains("manifest-a", item.ItemRef, StringComparison.Ordinal);
            Assert.Equal("Pending", item.Status);
        });
        Assert.Equal(
            items.Select(item => item.Kind).OrderBy(kind => kind, StringComparer.Ordinal),
            items.Select(item => item.Kind).OrderBy(kind => kind, StringComparer.Ordinal));
    }

    [Fact]
    public void V31BackupClassificationOnlyAProvenDeletedGenerationMayBeExcluded()
    {
        Assert.Equal(
            DirectorArchiveBackupClassification.ExcludedProvenDeleted,
            DirectorArchiveRules.ClassifyBackupTarget("OperationallyDeleted", targetExists: false));
        Assert.Equal(
            DirectorArchiveBackupClassification.ExcludedProvenDeleted,
            DirectorArchiveRules.ClassifyBackupTarget("BackupExpiryVerified", targetExists: false));
        // A missing live target is an explicit error, never a silent skip (V31).
        Assert.Equal(
            DirectorArchiveBackupClassification.MissingLiveTarget,
            DirectorArchiveRules.ClassifyBackupTarget("Sealed", targetExists: false));
        Assert.Equal(
            DirectorArchiveBackupClassification.MissingLiveTarget,
            DirectorArchiveRules.ClassifyBackupTarget("Archiving", targetExists: false));
        Assert.Equal(
            DirectorArchiveBackupClassification.Included,
            DirectorArchiveRules.ClassifyBackupTarget("Sealed", targetExists: true));
        Assert.Equal(
            DirectorArchiveBackupClassification.Included,
            DirectorArchiveRules.ClassifyBackupTarget("Active", targetExists: true));
    }

    // ------------------------------------------------------------------ module / HTTP surface (no database opened)

    [Fact]
    public async Task ModuleMapsAbsoluteArchiveRoutes()
    {
        var builder = CompositionTestHost.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Testing";
        await using NpgsqlDataSource source = NpgsqlDataSource.Create(FakeConnectionString("unused"));
        builder.Services.AddSingleton(new DirectorDatabase(source, source, source, source));
        builder.Services.AddSingleton<IOwnerSessions>(new FakeOwnerSessions(Guid.NewGuid()));
        builder.Services.AddSingleton<TimeProvider>(new MutableClock(CutoffUtc));

        var module = new DirectorArchivesModule();
        module.Register(builder.Services, builder.Configuration);
        await using WebApplication app = builder.Build();
        module.Map(app);

        HashSet<string> routes = ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources
            .SelectMany(dataSource => dataSource.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains(routes, route => route.Contains("/api/v1/platform/archives/{archiveId", StringComparison.Ordinal));
        Assert.Contains(routes, route => route.Contains("/api/v1/platform/archives/{archiveId", StringComparison.Ordinal) && route.EndsWith("/hold", StringComparison.Ordinal));
        Assert.Contains(routes, route => route.Contains("/api/v1/platform/archives/{archiveId", StringComparison.Ordinal) && route.EndsWith("/release", StringComparison.Ordinal));
        Assert.Contains(routes, route => route.Contains("/api/v1/platform/archives/{archiveId", StringComparison.Ordinal) && route.EndsWith("/claim", StringComparison.Ordinal));
        Assert.Contains(routes, route => route.Contains("/api/v1/platform/archives/{archiveId", StringComparison.Ordinal) && route.EndsWith("/purge-plan", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HttpDecisionsInvalidEnvelopeOrPayloadReturn422WithoutTouchingTheDatabase()
    {
        var clock = new MutableClock(CutoffUtc.AddDays(1));
        var ownerSessions = new FakeOwnerSessions(Guid.NewGuid());
        await using NpgsqlDataSource source = NpgsqlDataSource.Create(FakeConnectionString("unused"));
        await using WebApplication app = await BuildHostAsync(new DirectorDatabase(source, source, source, source), ownerSessions, clock);
        using HttpClient client = CreateClient(app, includeCookie: true);
        Guid archiveId = Guid.NewGuid();

        // Missing proof.
        HttpResponseMessage missingProof = await client.PostAsync(
            $"/api/v1/platform/archives/{archiveId}/hold",
            JsonBody(Envelope(revision: 1, proof: " ", action: "hold", payload: "{\"reason\":\"x\"}")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missingProof.StatusCode);

        // Wrong action for this route.
        HttpResponseMessage wrongAction = await client.PostAsync(
            $"/api/v1/platform/archives/{archiveId}/hold",
            JsonBody(Envelope(revision: 1, proof: "proof-1", action: "release", payload: "{\"reason\":\"x\"}")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongAction.StatusCode);

        // Payload that is not a JSON object string.
        HttpResponseMessage badPayload = await client.PostAsync(
            $"/api/v1/platform/archives/{archiveId}/hold",
            JsonBody(Envelope(revision: 1, proof: "proof-1", action: "hold", payload: "not-json")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badPayload.StatusCode);
        string badPayloadBody = await badPayload.Content.ReadAsStringAsync();
        Assert.Contains("InvalidPayload", badPayloadBody, StringComparison.Ordinal);

        // Claim payload missing the assignment id.
        HttpResponseMessage badClaim = await client.PostAsync(
            $"/api/v1/platform/archives/{archiveId}/claim",
            JsonBody(Envelope(revision: 1, proof: "proof-1", action: "claim", payload: "{\"directorId\":\"" + Guid.NewGuid() + "\"}")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badClaim.StatusCode);

        Assert.Empty(ownerSessions.Calls);
    }

    [Fact]
    public async Task HttpDecisionsMissingOwnerCookieReturn401BeforeAnyDecision()
    {
        var clock = new MutableClock(CutoffUtc.AddDays(1));
        var ownerSessions = new FakeOwnerSessions(Guid.NewGuid());
        await using NpgsqlDataSource source = NpgsqlDataSource.Create(FakeConnectionString("unused"));
        await using WebApplication app = await BuildHostAsync(new DirectorDatabase(source, source, source, source), ownerSessions, clock);
        using HttpClient client = CreateClient(app, includeCookie: false);

        HttpResponseMessage response = await client.PostAsync(
            $"/api/v1/platform/archives/{Guid.NewGuid()}/hold",
            JsonBody(Envelope(revision: 1, proof: "proof-1", action: "hold", payload: "{\"reason\":\"x\",\"reviewDueAtUtc\":\"2027-02-01T10:00:00Z\"}")));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(ownerSessions.Calls);
    }

    // ------------------------------------------------------------------ PostgreSQL lifecycle

    [MultiSchoolPostgreSqlFact]
    public async Task V18ReserveBeforeDeadlineRestoreDelayedAfterDeadlineIsNeverPurged()
    {
        ArchiveScenario scenario = await SetupAsync();
        var clock = new MutableClock(PurgeAtUtc.AddSeconds(-1));
        var proof = new FakeExternalProof();
        DirectorArchiveLifecycleService service = CreateService(scenario.Source, clock, proof: proof);

        DirectorArchiveTransitionResult seal = await service.SealAsync(
            scenario.Source, scenario.ArchiveId, expectedRevision: 1, "manifest-g1", integrityOk: true, holdReviewDueAtUtc: null, default);
        Assert.True(seal.Applied);
        Assert.Equal("Sealed", seal.Status);

        // Proven one second before the deadline; processing finishes long after it.
        DirectorArchiveTransitionResult reserve = await service.ReserveAsync(
            scenario.Source, scenario.ArchiveId, seal.Revision!.Value,
            new DirectorArchiveClaimInput(scenario.DirectorId, scenario.AssignmentId, LicenseRevision: 3, PurgeAtUtc.AddSeconds(-1), PurgeAtUtc.AddSeconds(-1)),
            default);
        Assert.True(reserve.Applied);
        Assert.Equal("Reserved", reserve.Status);
        Assert.NotNull(reserve.ClaimId);

        clock.Now = PurgeAtUtc.AddDays(10);
        DirectorArchiveSweepResult sweep = await service.SweepDueAsync(scenario.Source, default);
        Assert.Equal(0, sweep.BecamePurgePending);
        DirectorArchiveResponse? reserved = await service.GetAsync(scenario.Source, scenario.ArchiveId, default);
        Assert.Equal("Reserved", reserved!.Status);

        DirectorArchiveTransitionResult begin = await service.BeginRestoreAsync(
            scenario.Source, scenario.ArchiveId, reserve.Revision!.Value,
            expectedGeneration: 1, "manifest-g1", "checkpoint-1", PurgeAtUtc.AddDays(20), default);
        Assert.True(begin.Applied);
        Assert.Equal("Restoring", begin.Status);

        DirectorArchiveTransitionResult complete = await service.CompleteRestoreAsync(
            scenario.Source, scenario.ArchiveId, begin.Revision!.Value, default);
        Assert.True(complete.Applied);
        Assert.Equal("Restored", complete.Status);

        DirectorArchivePurgePlanResponse? plan = await service.RecordPurgePlanAsync(scenario.Source, scenario.ArchiveId, default);
        Assert.NotNull(plan);
        Assert.False(plan!.Executable);
        Assert.Contains("AlreadyRestored", plan.Blockers);
        Assert.Equal(PurgeAtUtc, (await ReadArchiveRowAsync(scenario.Source, scenario.ArchiveId)).PurgeAtUtc);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V18NewClaimAtAndAfterDeadlineRejectedProofBeforeDeadlineStillReserves()
    {
        ArchiveScenario scenario = await SetupAsync();
        ArchiveSeed second = scenario.SeedArchive(generation: 2, status: "Archiving", manifestRef: null);
        var clock = new MutableClock(CutoffUtc.AddDays(1));
        DirectorArchiveLifecycleService service = CreateService(scenario.Source, clock);

        DirectorArchiveTransitionResult seal1 = await service.SealAsync(scenario.Source, scenario.ArchiveId, 1, "manifest-g1", true, null, default);
        DirectorArchiveTransitionResult seal2 = await service.SealAsync(scenario.Source, second.Id, 1, "manifest-g2", true, null, default);
        Assert.True(seal1.Applied);
        Assert.True(seal2.Applied);

        // Proof created at the deadline instant is already too late (exclusive bound).
        clock.Now = PurgeAtUtc;
        DirectorArchiveTransitionResult atDeadline = await service.ReserveAsync(
            scenario.Source, scenario.ArchiveId, seal1.Revision!.Value,
            new DirectorArchiveClaimInput(scenario.DirectorId, scenario.AssignmentId, 3, PurgeAtUtc, PurgeAtUtc), default);
        Assert.False(atDeadline.Applied);
        Assert.Equal(DirectorArchiveReasonCodes.ProofAtOrAfterDeadline, atDeadline.ReasonCode);

        clock.Now = PurgeAtUtc.AddSeconds(1);
        DirectorArchiveTransitionResult afterDeadline = await service.ReserveAsync(
            scenario.Source, scenario.ArchiveId, seal1.Revision!.Value,
            new DirectorArchiveClaimInput(scenario.DirectorId, scenario.AssignmentId, 3, PurgeAtUtc.AddSeconds(1), PurgeAtUtc.AddSeconds(1)), default);
        Assert.False(afterDeadline.Applied);
        Assert.Equal(DirectorArchiveReasonCodes.ProofAtOrAfterDeadline, afterDeadline.ReasonCode);
        Assert.Equal("Sealed", (await service.GetAsync(scenario.Source, scenario.ArchiveId, default))!.Status);

        // A proof genuinely made before the deadline still reserves when executed at the deadline.
        DirectorArchiveTransitionResult provenBefore = await service.ReserveAsync(
            scenario.Source, second.Id, seal2.Revision!.Value,
            new DirectorArchiveClaimInput(scenario.DirectorId, scenario.AssignmentId, 3, PurgeAtUtc.AddSeconds(-5), PurgeAtUtc.AddSeconds(-5)), default);
        Assert.True(provenBefore.Applied);
        Assert.Equal("Reserved", provenBefore.Status);

        // The unreserved generation is swept due; with execution disabled it lands PurgeOverdue.
        clock.Now = PurgeAtUtc.AddDays(1);
        DirectorArchiveSweepResult sweep = await service.SweepDueAsync(scenario.Source, default);
        Assert.Equal(1, sweep.BecamePurgePending);
        Assert.Equal(1, sweep.BecamePurgeOverdue);
        DirectorArchiveResponse? overdue = await service.GetAsync(scenario.Source, scenario.ArchiveId, default);
        Assert.Equal("PurgeOverdue", overdue!.Status);
        Assert.Equal("PurgeOverdue", overdue.EffectiveStatus);
        Assert.Equal(PurgeAtUtc, overdue.PurgeAtUtc);
        Assert.Equal("Reserved", (await service.GetAsync(scenario.Source, second.Id, default))!.Status);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V18UnsettledPaymentHoldBlocksPurgeWithoutGrantingAccessThenReleaseResumesOverdue()
    {
        ArchiveScenario scenario = await SetupAsync();
        var clock = new MutableClock(PurgeAtUtc.AddDays(2));
        var ownerSessions = new FakeOwnerSessions(scenario.OwnerId);
        DirectorArchiveLifecycleService service = CreateService(scenario.Source, clock, ownerSessions: ownerSessions);

        DirectorArchiveTransitionResult seal = await service.SealAsync(scenario.Source, scenario.ArchiveId, 1, "manifest-g1", true, null, default);
        Assert.True(seal.Applied);

        // Owner-side unsettled pre-deadline payment: hold blocks purge, grants nothing.
        DirectorArchiveTransitionResult hold = await service.HoldAsync(
            scenario.Source, scenario.ArchiveId, seal.Revision!.Value,
            DirectorArchiveReasonCodes.UnsettledPayment, PurgeAtUtc.AddDays(12), default);
        Assert.True(hold.Applied);
        Assert.Equal("Hold", hold.Status);

        DirectorArchiveSweepResult sweep = await service.SweepDueAsync(scenario.Source, default);
        Assert.Equal(0, sweep.BecamePurgePending);
        DirectorArchivePurgePlanResponse? plan = await service.RecordPurgePlanAsync(scenario.Source, scenario.ArchiveId, default);
        Assert.Contains("HoldActive", plan!.Blockers);
        Assert.Contains(DirectorArchiveReasonCodes.UnsettledPayment, plan.Blockers);
        Assert.False(plan.Executable);

        DirectorArchiveTransitionResult restore = await service.BeginRestoreAsync(
            scenario.Source, scenario.ArchiveId, hold.Revision!.Value, 1, "manifest-g1", "checkpoint-1", PurgeAtUtc.AddDays(20), default);
        Assert.False(restore.Applied);
        Assert.Equal("Hold", (await service.GetAsync(scenario.Source, scenario.ArchiveId, default))!.Status);

        // Owner release after the deadline: purge-due again, deadline unchanged (still overdue).
        await using WebApplication app = await BuildHostAsync(
            new DirectorDatabase(scenario.Source, scenario.Source, scenario.Source, scenario.Source), ownerSessions, clock);
        using HttpClient client = CreateClient(app, includeCookie: true);
        string payload = JsonSerializer.Serialize(new Dictionary<string, object?> { ["reason"] = "payment settled" });
        HttpResponseMessage release = await client.PostAsync(
            $"/api/v1/platform/archives/{scenario.ArchiveId}/release",
            JsonBody(Envelope(hold.Revision!.Value, "proof-release", "release", payload)));
        Assert.Equal(HttpStatusCode.OK, release.StatusCode);
        DirectorArchiveResponse? after = await service.GetAsync(scenario.Source, scenario.ArchiveId, default);
        Assert.Equal("PurgePending", after!.Status);
        Assert.Equal("PurgeOverdue", after.EffectiveStatus);
        Assert.Equal(PurgeAtUtc, after.PurgeAtUtc);
        Assert.Single(ownerSessions.Calls);
        Assert.Equal("release", ownerSessions.Calls[0].Action);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V19PurgeDryRunReplayPartialFailureResumeGenerationScopedAndTrialUntouched()
    {
        ArchiveScenario scenario = await SetupAsync(seedPaidLicense: false);
        ArchiveSeed newer = scenario.SeedArchive(generation: 2, status: "Archiving", manifestRef: null, cutoff: CutoffUtc.AddDays(120));
        var clock = new MutableClock(PurgeAtUtc.AddDays(3));
        DirectorArchiveLifecycleService service = CreateService(scenario.Source, clock);
        var executor = new FakePurgeExecutor(item => string.Equals(item.Kind, "documents", StringComparison.Ordinal)
            ? new DirectorArchivePurgeItemOutcome(false, "synthetic partial failure")
            : new DirectorArchivePurgeItemOutcome(true));
        DirectorArchiveLifecycleService purgeService = CreateService(
            scenario.Source, clock, proof: new FakeExternalProof(), executor: executor,
            options: new DirectorArchiveOptions(PurgeExecutionEnabled: true));

        DirectorArchiveTransitionResult seal = await service.SealAsync(scenario.Source, scenario.ArchiveId, 1, "manifest-g1", true, null, default);
        DirectorArchiveTransitionResult sealNewer = await service.SealAsync(scenario.Source, newer.Id, 1, "manifest-g2", true, null, default);
        Assert.True(seal.Applied && sealNewer.Applied);

        DirectorArchiveSweepResult sweep = await service.SweepDueAsync(scenario.Source, default);
        Assert.Equal(1, sweep.BecamePurgePending);

        // Dry-run replay: same plan id, four pending items, archive status untouched.
        DirectorArchivePurgePlanResponse? firstPlan = await service.RecordPurgePlanAsync(scenario.Source, scenario.ArchiveId, default);
        DirectorArchivePurgePlanResponse? replayPlan = await service.RecordPurgePlanAsync(scenario.Source, scenario.ArchiveId, default);
        Assert.NotNull(firstPlan);
        Assert.Equal(firstPlan!.PlanId, replayPlan!.PlanId);
        Assert.True(firstPlan.DryRun);
        Assert.False(firstPlan.Executable);
        Assert.Equal(4, firstPlan.Items.Count);
        Assert.All(firstPlan.Items, item => Assert.Equal("Pending", item.Status));
        Assert.Contains(":g1:", firstPlan.Items[0].ItemRef, StringComparison.Ordinal);
        // Execution is disabled on this service, so the sweep already persisted PurgeOverdue;
        // building the dry-run plan did not move the status any further.
        Assert.Equal("PurgeOverdue", (await service.GetAsync(scenario.Source, scenario.ArchiveId, default))!.Status);

        DirectorArchiveResponse? beforePurge = await service.GetAsync(scenario.Source, scenario.ArchiveId, default);
        DirectorArchiveTransitionResult begin = await purgeService.BeginPurgeAsync(
            scenario.Source, scenario.ArchiveId, beforePurge!.Revision, "external-decision-1", default);
        Assert.True(begin.Applied);
        Assert.Equal(DirectorArchiveReasonCodes.PartialPurgeFailure, begin.ReasonCode);
        Assert.Equal("Purging", begin.Status);
        Assert.Equal(4, executor.Executed.Count);

        DirectorArchivePurgePlanResponse? partialPlan = await service.RecordPurgePlanAsync(scenario.Source, scenario.ArchiveId, default);
        Assert.Contains(partialPlan!.Items, item => item.Kind == "documents" && item.Status == "Failed");
        Assert.Contains(partialPlan.Items, item => item.Kind == "school-database" && item.Status == "Deleted");

        // Retry executes only the remaining item.
        executor.Handler = _ => new DirectorArchivePurgeItemOutcome(true);
        executor.Executed.Clear();
        DirectorArchiveResponse? purging = await service.GetAsync(scenario.Source, scenario.ArchiveId, default);
        DirectorArchiveTransitionResult resume = await purgeService.ResumePurgeAsync(
            scenario.Source, scenario.ArchiveId, purging!.Revision, "external-decision-1", default);
        Assert.True(resume.Applied);
        Assert.Equal("OperationallyDeleted", resume.Status);
        Assert.Single(executor.Executed);
        Assert.Equal("documents", executor.Executed[0].Kind);

        // Replay after operational deletion is a no-op conflict and executes nothing.
        DirectorArchiveResponse? deleted = await service.GetAsync(scenario.Source, scenario.ArchiveId, default);
        DirectorArchiveTransitionResult replay = await purgeService.BeginPurgeAsync(
            scenario.Source, scenario.ArchiveId, deleted!.Revision, "external-decision-1", default);
        Assert.False(replay.Applied);
        Assert.Single(executor.Executed);

        // The newer generation and the successor trial workspace are untouched.
        Assert.Equal("Sealed", (await service.GetAsync(scenario.Source, newer.Id, default))!.Status);
        Assert.Equal("TrialActive", await ReadTrialStatusAsync(scenario.Source, scenario.DirectorId));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V19RestoreAfterOperationalDeletionAndManifestMismatchAreRejected()
    {
        ArchiveScenario scenario = await SetupAsync();
        ArchiveSeed second = scenario.SeedArchive(generation: 2, status: "Archiving", manifestRef: null);
        var clock = new MutableClock(PurgeAtUtc.AddDays(-1));
        var executor = new FakePurgeExecutor(_ => new DirectorArchivePurgeItemOutcome(true));
        DirectorArchiveLifecycleService service = CreateService(scenario.Source, clock, proof: new FakeExternalProof());
        DirectorArchiveLifecycleService purgeService = CreateService(
            scenario.Source, clock, proof: new FakeExternalProof(), executor: executor,
            options: new DirectorArchiveOptions(PurgeExecutionEnabled: true));

        // Manifest/generation mismatch at restore: held for review, never restored.
        DirectorArchiveTransitionResult seal = await service.SealAsync(scenario.Source, scenario.ArchiveId, 1, "manifest-g1", true, null, default);
        DirectorArchiveTransitionResult reserve = await service.ReserveAsync(
            scenario.Source, scenario.ArchiveId, seal.Revision!.Value,
            new DirectorArchiveClaimInput(scenario.DirectorId, scenario.AssignmentId, 3, PurgeAtUtc.AddDays(-1), PurgeAtUtc.AddDays(-1)), default);
        Assert.True(reserve.Applied);
        DirectorArchiveTransitionResult mismatch = await service.BeginRestoreAsync(
            scenario.Source, scenario.ArchiveId, reserve.Revision!.Value,
            expectedGeneration: 1, "manifest-OTHER-generation", "checkpoint-1", PurgeAtUtc.AddDays(5), default);
        Assert.True(mismatch.Applied);
        Assert.Equal(DirectorArchiveReasonCodes.ManifestOrGenerationMismatch, mismatch.ReasonCode);
        Assert.Equal("Hold", (await service.GetAsync(scenario.Source, scenario.ArchiveId, default))!.Status);

        // Operational deletion of the second generation: no resurrection from an older backup.
        clock.Now = PurgeAtUtc.AddDays(2);
        DirectorArchiveTransitionResult seal2 = await service.SealAsync(scenario.Source, second.Id, 1, "manifest-g2", true, null, default);
        Assert.True(seal2.Applied);
        await service.SweepDueAsync(scenario.Source, default);
        DirectorArchiveResponse? due = await service.GetAsync(scenario.Source, second.Id, default);
        DirectorArchiveTransitionResult purge = await purgeService.BeginPurgeAsync(
            scenario.Source, second.Id, due!.Revision, "external-decision-2", default);
        Assert.Equal("OperationallyDeleted", purge.Status);

        DirectorArchiveResponse? deleted = await service.GetAsync(scenario.Source, second.Id, default);
        DirectorArchiveTransitionResult lateReserve = await service.ReserveAsync(
            scenario.Source, second.Id, deleted!.Revision,
            new DirectorArchiveClaimInput(scenario.DirectorId, scenario.AssignmentId, 3, PurgeAtUtc.AddDays(-1), PurgeAtUtc.AddDays(-1)), default);
        Assert.False(lateReserve.Applied);
        DirectorArchiveTransitionResult lateRestore = await service.BeginRestoreAsync(
            scenario.Source, second.Id, deleted.Revision, 2, "manifest-g2", "checkpoint-1", PurgeAtUtc.AddDays(9), default);
        Assert.False(lateRestore.Applied);
        Assert.Equal("OperationallyDeleted", (await service.GetAsync(scenario.Source, second.Id, default))!.Status);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V31HoldMissedReviewStaysHoldAndReleaseResumesByDeadlineState()
    {
        ArchiveScenario scenario = await SetupAsync();
        ArchiveSeed second = scenario.SeedArchive(generation: 2, status: "Archiving", manifestRef: null);
        var clock = new MutableClock(CutoffUtc.AddDays(40));
        var ownerSessions = new FakeOwnerSessions(scenario.OwnerId);
        DirectorArchiveLifecycleService service = CreateService(scenario.Source, clock, ownerSessions: ownerSessions);

        DirectorArchiveTransitionResult seal = await service.SealAsync(scenario.Source, scenario.ArchiveId, 1, "manifest-g1", true, null, default);
        DirectorArchiveTransitionResult seal2 = await service.SealAsync(scenario.Source, second.Id, 1, "manifest-g2", true, null, default);
        Assert.True(seal.Applied && seal2.Applied);
        DateTimeOffset reviewDue = CutoffUtc.AddDays(50);
        DirectorArchiveTransitionResult hold1 = await service.HoldAsync(scenario.Source, scenario.ArchiveId, seal.Revision!.Value, "awaiting successor documents", reviewDue, default);
        DirectorArchiveTransitionResult hold2 = await service.HoldAsync(scenario.Source, second.Id, seal2.Revision!.Value, "awaiting successor documents", reviewDue, default);
        Assert.True(hold1.Applied && hold2.Applied);

        // Review missed by a day, still before the archive deadline: hold persists, overdue flagged.
        clock.Now = reviewDue.AddDays(1);
        DirectorArchiveResponse? held = await service.GetAsync(scenario.Source, scenario.ArchiveId, default);
        Assert.Equal("Hold", held!.Status);
        Assert.NotNull(held.OpenHold);
        Assert.True(held.OpenHold!.ReviewOverdue);
        Assert.Equal(PurgeAtUtc, held.PurgeAtUtc);
        DirectorArchiveSweepResult sweep = await service.SweepDueAsync(scenario.Source, default);
        Assert.Equal(0, sweep.BecamePurgePending);

        await using WebApplication app = await BuildHostAsync(
            new DirectorDatabase(scenario.Source, scenario.Source, scenario.Source, scenario.Source), ownerSessions, clock);
        using HttpClient client = CreateClient(app, includeCookie: true);

        // Release before the deadline resumes Sealed; the missed review neither extended nor freed it.
        string releasePayload = JsonSerializer.Serialize(new Dictionary<string, object?> { ["reason"] = "documents received" });
        HttpResponseMessage release1 = await client.PostAsync(
            $"/api/v1/platform/archives/{scenario.ArchiveId}/release",
            JsonBody(Envelope(held.Revision, "proof-r1", "release", releasePayload)));
        Assert.Equal(HttpStatusCode.OK, release1.StatusCode);
        DirectorArchiveResponse? resumed = await service.GetAsync(scenario.Source, scenario.ArchiveId, default);
        Assert.Equal("Sealed", resumed!.Status);
        Assert.Equal(PurgeAtUtc, resumed.PurgeAtUtc);

        // Release after the deadline resumes purge-due (display-overdue), never a late claim.
        clock.Now = PurgeAtUtc.AddDays(2);
        DirectorArchiveResponse? held2 = await service.GetAsync(scenario.Source, second.Id, default);
        HttpResponseMessage release2 = await client.PostAsync(
            $"/api/v1/platform/archives/{second.Id}/release",
            JsonBody(Envelope(held2!.Revision, "proof-r2", "release", releasePayload)));
        Assert.Equal(HttpStatusCode.OK, release2.StatusCode);
        DirectorArchiveResponse? resumed2 = await service.GetAsync(scenario.Source, second.Id, default);
        Assert.Equal("PurgePending", resumed2!.Status);
        Assert.Equal("PurgeOverdue", resumed2.EffectiveStatus);
        Assert.Equal(PurgeAtUtc, resumed2.PurgeAtUtc);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V31BackupExpiryRequiresExternalProofAndDeletionIsNotClaimedEarly()
    {
        ArchiveScenario scenario = await SetupAsync();
        var clock = new MutableClock(PurgeAtUtc.AddDays(1));
        DirectorArchiveLifecycleService noProofService = CreateService(scenario.Source, clock);
        DirectorArchiveLifecycleService rejectingService = CreateService(
            scenario.Source, clock, proof: new FakeExternalProof(backupExpiry: false));
        DirectorArchiveLifecycleService acceptingService = CreateService(
            scenario.Source, clock, proof: new FakeExternalProof(backupExpiry: true));

        // Seed behaves like a generation already operationally purged by the external worker.
        ArchiveSeed deleted = scenario.SeedArchive(generation: 7, status: "OperationallyDeleted", manifestRef: "manifest-g7");
        DirectorArchiveResponse? before = await acceptingService.GetAsync(scenario.Source, deleted.Id, default);
        Assert.Equal("OperationallyDeleted", before!.Status);

        DirectorArchiveTransitionResult noVerifier = await noProofService.VerifyBackupExpiryAsync(
            scenario.Source, deleted.Id, before.Revision, "backup-expiry-proof-1", default);
        Assert.False(noVerifier.Applied);
        Assert.Equal(DirectorArchiveReasonCodes.ExternalProofMissingOrRejected, noVerifier.ReasonCode);

        DirectorArchiveTransitionResult rejected = await rejectingService.VerifyBackupExpiryAsync(
            scenario.Source, deleted.Id, before.Revision, "backup-expiry-proof-1", default);
        Assert.False(rejected.Applied);
        Assert.Equal("OperationallyDeleted", (await acceptingService.GetAsync(scenario.Source, deleted.Id, default))!.Status);

        DirectorArchiveTransitionResult verified = await acceptingService.VerifyBackupExpiryAsync(
            scenario.Source, deleted.Id, before.Revision, "backup-expiry-proof-1", default);
        Assert.True(verified.Applied);
        Assert.Equal("BackupExpiryVerified", verified.Status);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V18HttpOwnerDecisionConsumesBoundProofOnceWrongRevisionAndProofRejected()
    {
        ArchiveScenario scenario = await SetupAsync();
        var clock = new MutableClock(CutoffUtc.AddDays(10));
        var ownerSessions = new FakeOwnerSessions(scenario.OwnerId);
        DirectorArchiveLifecycleService service = CreateService(scenario.Source, clock, ownerSessions: ownerSessions);

        DirectorArchiveTransitionResult seal = await service.SealAsync(scenario.Source, scenario.ArchiveId, 1, "manifest-g1", true, null, default);
        Assert.True(seal.Applied);
        long revision = seal.Revision!.Value;

        await using WebApplication app = await BuildHostAsync(
            new DirectorDatabase(scenario.Source, scenario.Source, scenario.Source, scenario.Source), ownerSessions, clock);
        using HttpClient client = CreateClient(app, includeCookie: true);

        string holdPayload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["reason"] = "court preservation request",
            ["reviewDueAtUtc"] = "2027-03-01T10:00:00Z",
        });
        Guid challengeId = Guid.NewGuid();
        HttpResponseMessage hold = await client.PostAsync(
            $"/api/v1/platform/archives/{scenario.ArchiveId}/hold",
            JsonBody(Envelope(revision, "proof-hold", "hold", holdPayload, challengeId)));
        Assert.Equal(HttpStatusCode.OK, hold.StatusCode);
        string holdBody = await hold.Content.ReadAsStringAsync();
        Assert.Contains("\"status\":\"Hold\"", holdBody, StringComparison.Ordinal);

        // The proof was consumed inside the decision transaction, bound to this archive/revision/action/payload.
        FakeOwnerSessions.CallsRecord call = Assert.Single(ownerSessions.Calls);
        Assert.Equal(scenario.OwnerId, call.OwnerId);
        Assert.Equal("owner-token", call.SessionToken);
        Assert.Equal(challengeId, call.ChallengeId);
        Assert.Equal("proof-hold", call.Proof);
        Assert.Equal("archives", call.Resource);
        Assert.Equal(scenario.ArchiveId, call.ResourceId);
        Assert.Equal(revision, call.Revision);
        Assert.Equal("hold", call.Action);
        Assert.Equal(holdPayload, call.Payload);

        DirectorArchiveResponse? held = await service.GetAsync(scenario.Source, scenario.ArchiveId, default);
        Assert.Equal("Hold", held!.Status);
        Assert.Equal(revision + 1, held.Revision);

        // Stale revision: conflict, and no further proof is consumed.
        string releasePayload = JsonSerializer.Serialize(new Dictionary<string, object?> { ["reason"] = "preservation lifted" });
        HttpResponseMessage stale = await client.PostAsync(
            $"/api/v1/platform/archives/{scenario.ArchiveId}/release",
            JsonBody(Envelope(revision, "proof-release", "release", releasePayload)));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Single(ownerSessions.Calls);

        // Rejected proof: 403 and the archive remains held.
        ownerSessions.Result = false;
        HttpResponseMessage rejected = await client.PostAsync(
            $"/api/v1/platform/archives/{scenario.ArchiveId}/release",
            JsonBody(Envelope(held.Revision, "proof-release", "release", releasePayload)));
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
        Assert.Equal("Hold", (await service.GetAsync(scenario.Source, scenario.ArchiveId, default))!.Status);

        ownerSessions.Result = true;
        HttpResponseMessage released = await client.PostAsync(
            $"/api/v1/platform/archives/{scenario.ArchiveId}/release",
            JsonBody(Envelope(held.Revision, "proof-release-2", "release", releasePayload)));
        Assert.Equal(HttpStatusCode.OK, released.StatusCode);
        Assert.Equal("Sealed", (await service.GetAsync(scenario.Source, scenario.ArchiveId, default))!.Status);
        Assert.Equal(3, ownerSessions.Calls.Count);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V18HttpClaimReservesOnlyWithServerVerifiedAssignmentAndPaidLicense()
    {
        ArchiveScenario scenario = await SetupAsync();
        var clock = new MutableClock(PurgeAtUtc.AddSeconds(-1));
        var ownerSessions = new FakeOwnerSessions(scenario.OwnerId);
        DirectorArchiveLifecycleService service = CreateService(scenario.Source, clock, ownerSessions: ownerSessions);

        DirectorArchiveTransitionResult seal = await service.SealAsync(scenario.Source, scenario.ArchiveId, 1, "manifest-g1", true, null, default);
        Assert.True(seal.Applied);

        await using WebApplication app = await BuildHostAsync(
            new DirectorDatabase(scenario.Source, scenario.Source, scenario.Source, scenario.Source), ownerSessions, clock);
        using HttpClient client = CreateClient(app, includeCookie: true);

        string claimPayload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["directorId"] = scenario.DirectorId.ToString(),
            ["assignmentId"] = scenario.AssignmentId.ToString(),
            ["licenseRevision"] = 3,
            ["assignmentProvenAtUtc"] = "2027-03-31T10:00:00Z",
            ["licenseProvenAtUtc"] = "2027-03-31T10:00:00Z",
        });
        // 2027-03-31T10:00:00Z is strictly before the 2027-04-01T10:00:00Z deadline.
        HttpResponseMessage claim = await client.PostAsync(
            $"/api/v1/platform/archives/{scenario.ArchiveId}/claim",
            JsonBody(Envelope(seal.Revision!.Value, "proof-claim", "claim", claimPayload)));
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        string claimBody = await claim.Content.ReadAsStringAsync();
        Assert.Contains("\"status\":\"Reserved\"", claimBody, StringComparison.Ordinal);

        DirectorArchiveResponse? reserved = await service.GetAsync(scenario.Source, scenario.ArchiveId, default);
        Assert.Equal("Reserved", reserved!.Status);
        Assert.NotNull(reserved.ClaimId);
        Assert.NotNull(reserved.ActiveClaim);
        Assert.Equal(scenario.DirectorId, reserved.ActiveClaim!.DirectorId);
        Assert.Single(ownerSessions.Calls);
        Assert.Equal("claim", ownerSessions.Calls[0].Action);
    }

    // ------------------------------------------------------------------ helpers

    private static (bool Eligible, string ReasonCode) Evaluate(DirectorArchiveEligibilitySnapshot snapshot, DateTimeOffset proof) =>
        DirectorArchiveRules.EvaluateEligibility(
            snapshot, snapshot.DirectorId, snapshot.TenantId, expectedLicenseRevision: 3, proof, proof, PurgeAtUtc);

    private static DirectorArchiveEligibilitySnapshot EligibleSnapshot() => new(
        AssignmentId: Guid.NewGuid(),
        DirectorId: Guid.NewGuid(),
        TenantId: Guid.NewGuid(),
        AssignmentStatus: "Verified",
        AssignmentStartsAtUtc: PurgeAtUtc.AddDays(-120),
        AssignmentEndsAtUtc: PurgeAtUtc.AddDays(120),
        LicenseKind: "Paid",
        LicenseStartsAtUtc: PurgeAtUtc.AddDays(-120),
        LicenseEndsAtUtc: PurgeAtUtc.AddDays(120),
        LicenseRevision: 3);

    private static string FakeConnectionString(string database) =>
        new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = 5432,
            Database = database,
            Username = "synthetic_app",
            Password = "synthetic-test-password",
        }.ConnectionString;

    private static DirectorArchiveLifecycleService CreateService(
        NpgsqlDataSource source,
        MutableClock clock,
        FakeOwnerSessions? ownerSessions = null,
        IDirectorArchiveExternalProof? proof = null,
        IDirectorArchivePurgeExecutor? executor = null,
        DirectorArchiveOptions? options = null) =>
        new(
            new DirectorDatabase(source, source, source, source),
            ownerSessions ?? new FakeOwnerSessions(Guid.NewGuid()),
            clock,
            options ?? new DirectorArchiveOptions(PurgeExecutionEnabled: false),
            proof,
            executor);

    private static async Task<WebApplication> BuildHostAsync(DirectorDatabase database, FakeOwnerSessions ownerSessions, MutableClock clock)
    {
        var builder = CompositionTestHost.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Testing";
        builder.Services.AddSingleton(database);
        builder.Services.AddSingleton<IOwnerSessions>(ownerSessions);
        builder.Services.AddSingleton<TimeProvider>(clock);
        var module = new DirectorArchivesModule();
        module.Register(builder.Services, builder.Configuration);
        WebApplication app = builder.Build();
        // Stands in for the parent host endpoint filter that stamps the verified owner actor.
        app.Use(async (HttpContext context, Func<Task> next) =>
        {
            context.Items[typeof(DirectorActor)] = ownerSessions.OwnerId;
            await next();
        });
        module.Map(app);
        await app.StartAsync();
        return app;
    }

    private static HttpClient CreateClient(WebApplication app, bool includeCookie)
    {
        HttpClient client = app.GetTestServer().CreateClient();
        if (includeCookie)
        {
            client.DefaultRequestHeaders.Add("Cookie", DirectorActor.OwnerCookie + "=owner-token");
        }

        return client;
    }

    private static string Envelope(long revision, string proof, string action, string payload, Guid? challengeId = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["revision"] = revision,
            ["challengeId"] = (challengeId ?? Guid.NewGuid()).ToString(),
            ["proof"] = proof,
            ["action"] = action,
            ["payload"] = payload,
        });

    private static StringContent JsonBody(string json) =>
        new(json, Encoding.UTF8, "application/json");

    private async Task<ArchiveScenario> SetupAsync(bool seedPaidLicense = true)
    {
        MultiSchoolFixture fixture = await _cluster.GetAsync();
        var source = NpgsqlDataSource.Create(fixture.RegistryAdmin);
        await using NpgsqlConnection connection = await source.OpenConnectionAsync();
        string sql = """
            DROP SCHEMA IF EXISTS director CASCADE;
            CREATE SCHEMA director;
            CREATE TABLE director.accounts (
                id uuid PRIMARY KEY, full_name text, contact text UNIQUE, verified_at timestamptz NULL,
                password_hash text, security_version bigint DEFAULT 1, status text DEFAULT 'Pending',
                created_at timestamptz DEFAULT now());
            CREATE TABLE director.assignments (
                id uuid PRIMARY KEY, director_id uuid, tenant_id uuid, local_user_id bigint NULL,
                status text, version bigint DEFAULT 1, starts_at timestamptz NULL, ends_at timestamptz NULL);
            CREATE TABLE director.licenses (
                director_id uuid PRIMARY KEY, kind text, starts_at timestamptz, ends_at timestamptz,
                revision bigint DEFAULT 1, operation_id uuid UNIQUE);
            CREATE TABLE director.archives (
                id uuid PRIMARY KEY, tenant_id uuid, generation bigint, cutoff timestamptz,
                purge_at timestamptz, status text, revision bigint DEFAULT 1, claim_id uuid NULL,
                manifest_ref text NULL, UNIQUE (tenant_id, generation));
            CREATE TABLE director.trials (
                director_id uuid PRIMARY KEY, tenant_id uuid, workspace_id uuid UNIQUE, status text,
                starts_at timestamptz NULL, ends_at timestamptz NULL, revision bigint DEFAULT 1);
            """;
        await using (var command = new NpgsqlCommand(sql, connection))
        {
            await command.ExecuteNonQueryAsync();
        }

        string archivesSql = await ReadArchivesSqlAsync();
        await using (var command = new NpgsqlCommand(archivesSql, connection))
        {
            await command.ExecuteNonQueryAsync();
        }

        var scenario = new ArchiveScenario(source, fixture.RegistryAdmin);
        await scenario.SeedSuccessorAsync(connection, seedPaidLicense);
        ArchiveSeed archive = scenario.SeedArchiveOnConnection(connection, generation: 1, status: "Archiving", manifestRef: null);
        scenario.ArchiveId = archive.Id;
        return scenario;
    }

    private static async Task<string> ReadArchivesSqlAsync(
        [System.Runtime.CompilerServices.CallerFilePath] string callerPath = "")
    {
        foreach (string start in new[]
        {
            Path.GetDirectoryName(callerPath) ?? string.Empty,
            AppContext.BaseDirectory,
        })
        {
            if (string.IsNullOrWhiteSpace(start))
            {
                continue;
            }

            var directory = new DirectoryInfo(start);
            for (int depth = 0; depth < 12 && directory is not null; depth++)
            {
                string candidate = Path.Combine(
                    directory.FullName,
                    "dotnet", "src", "Pencil2.Server", "DirectorLicensing", "Archives", "Archives.sql");
                if (File.Exists(candidate))
                {
                    return await File.ReadAllTextAsync(candidate);
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Archives.sql was not found above the test output directory.");
    }

    private static async Task<(DateTimeOffset CutoffUtc, DateTimeOffset PurgeAtUtc)> ReadArchiveRowAsync(
        NpgsqlDataSource source, Guid archiveId)
    {
        await using NpgsqlConnection connection = await source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT cutoff, purge_at FROM director.archives WHERE id = @id", connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = archiveId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (
            reader.GetFieldValue<DateTimeOffset>(0).ToUniversalTime(),
            reader.GetFieldValue<DateTimeOffset>(1).ToUniversalTime());
    }

    private static async Task<string> ReadTrialStatusAsync(NpgsqlDataSource source, Guid directorId)
    {
        await using NpgsqlConnection connection = await source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT status FROM director.trials WHERE director_id = @id", connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = directorId });
        object? scalar = await command.ExecuteScalarAsync();
        return Assert.IsType<string>(scalar);
    }

    private sealed record ArchiveSeed(Guid Id, Guid TenantId, long Generation);

    private sealed class ArchiveScenario(NpgsqlDataSource source, string connectionString)
    {
        public NpgsqlDataSource Source { get; } = source;

        public string ConnectionString { get; } = connectionString;

        public Guid TenantId { get; private set; } = Guid.NewGuid();

        public Guid DirectorId { get; private set; } = Guid.NewGuid();

        public Guid AssignmentId { get; private set; } = Guid.NewGuid();

        public Guid OwnerId { get; } = Guid.NewGuid();

        public Guid ArchiveId { get; set; }

        public async Task SeedSuccessorAsync(NpgsqlConnection connection, bool seedPaidLicense = true)
        {
            await using var account = new NpgsqlCommand(
                """
                INSERT INTO director.accounts (id, full_name, contact, verified_at, password_hash, status)
                VALUES (@id, 'Synthetic Successor', @contact, @verified_at, 'synthetic-hash', 'Active')
                """, connection);
            account.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = DirectorId });
            account.Parameters.Add(new NpgsqlParameter("contact", NpgsqlDbType.Text) { Value = "successor-" + DirectorId.ToString("N") + "@synthetic.test" });
            account.Parameters.Add(new NpgsqlParameter("verified_at", NpgsqlDbType.TimestampTz) { Value = CutoffUtc.AddDays(-60) });
            await account.ExecuteNonQueryAsync();

            await using var assignment = new NpgsqlCommand(
                """
                INSERT INTO director.assignments (id, director_id, tenant_id, status, starts_at, ends_at)
                VALUES (@id, @director_id, @tenant_id, 'Verified', @starts_at, @ends_at)
                """, connection);
            assignment.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = AssignmentId });
            assignment.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = DirectorId });
            assignment.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = TenantId });
            assignment.Parameters.Add(new NpgsqlParameter("starts_at", NpgsqlDbType.TimestampTz) { Value = CutoffUtc.AddDays(-90) });
            assignment.Parameters.Add(new NpgsqlParameter("ends_at", NpgsqlDbType.TimestampTz) { Value = PurgeAtUtc.AddDays(365) });
            await assignment.ExecuteNonQueryAsync();

            await using var license = new NpgsqlCommand(
                """
                INSERT INTO director.licenses (director_id, kind, starts_at, ends_at, revision, operation_id)
                VALUES (@director_id, @kind, @starts_at, @ends_at, 3, @operation_id)
                """, connection);
            license.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = DirectorId });
            license.Parameters.Add(new NpgsqlParameter("kind", NpgsqlDbType.Text) { Value = seedPaidLicense ? "Paid" : "Trial" });
            license.Parameters.Add(new NpgsqlParameter("starts_at", NpgsqlDbType.TimestampTz) { Value = CutoffUtc.AddDays(-90) });
            license.Parameters.Add(new NpgsqlParameter("ends_at", NpgsqlDbType.TimestampTz) { Value = PurgeAtUtc.AddDays(365) });
            license.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
            await license.ExecuteNonQueryAsync();

            await using var trial = new NpgsqlCommand(
                """
                INSERT INTO director.trials (director_id, tenant_id, workspace_id, status, starts_at, ends_at)
                VALUES (@director_id, @tenant_id, @workspace_id, 'TrialActive', @starts_at, @ends_at)
                """, connection);
            trial.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = DirectorId });
            trial.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = TenantId });
            trial.Parameters.Add(new NpgsqlParameter("workspace_id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
            trial.Parameters.Add(new NpgsqlParameter("starts_at", NpgsqlDbType.TimestampTz) { Value = CutoffUtc.AddDays(-5) });
            trial.Parameters.Add(new NpgsqlParameter("ends_at", NpgsqlDbType.TimestampTz) { Value = CutoffUtc.AddDays(25) });
            await trial.ExecuteNonQueryAsync();
        }

        public ArchiveSeed SeedArchiveOnConnection(NpgsqlConnection connection, long generation, string status, string? manifestRef, DateTimeOffset? cutoff = null)
        {
            Guid archiveId = Guid.NewGuid();
            DateTimeOffset effectiveCutoff = cutoff ?? CutoffUtc;
            using var command = new NpgsqlCommand(
                """
                INSERT INTO director.archives (id, tenant_id, generation, cutoff, purge_at, status, revision, manifest_ref)
                VALUES (@id, @tenant_id, @generation, @cutoff, @purge_at, @status, 1, @manifest_ref)
                """, connection);
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = archiveId });
            command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = TenantId });
            command.Parameters.Add(new NpgsqlParameter("generation", NpgsqlDbType.Bigint) { Value = generation });
            command.Parameters.Add(new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = effectiveCutoff });
            command.Parameters.Add(new NpgsqlParameter("purge_at", NpgsqlDbType.TimestampTz) { Value = DirectorArchiveRules.ComputePurgeAt(effectiveCutoff) });
            command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = status });
            command.Parameters.Add(new NpgsqlParameter("manifest_ref", NpgsqlDbType.Text) { Value = (object?)manifestRef ?? DBNull.Value });
            command.ExecuteNonQuery();
            return new ArchiveSeed(archiveId, TenantId, generation);
        }

        public ArchiveSeed SeedArchive(long generation, string status, string? manifestRef, DateTimeOffset? cutoff = null)
        {
            using var connection = new NpgsqlConnection(ConnectionString);
            connection.Open();
            return SeedArchiveOnConnection(connection, generation, status, manifestRef, cutoff);
        }
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeOwnerSessions(Guid ownerId) : IOwnerSessions
    {
        public Guid OwnerId { get; } = ownerId;

        public bool Result { get; set; } = true;

        public List<CallsRecord> Calls { get; } = [];

        public sealed record CallsRecord(
            Guid OwnerId,
            string SessionToken,
            Guid ChallengeId,
            string Proof,
            string Resource,
            Guid ResourceId,
            long Revision,
            string Action,
            string Payload);

        public Task<Guid?> AuthenticateAsync(HttpContext context, CancellationToken ct) =>
            Task.FromResult<Guid?>(OwnerId);

        public Task<bool> ConsumeAsync(
            NpgsqlConnection connection,
            NpgsqlTransaction transaction,
            Guid consumeOwnerId,
            string sessionToken,
            Guid challengeId,
            string proof,
            string resource,
            Guid resourceId,
            long revision,
            string action,
            string payload,
            CancellationToken ct)
        {
            Calls.Add(new CallsRecord(consumeOwnerId, sessionToken, challengeId, proof, resource, resourceId, revision, action, payload));
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeExternalProof(bool revocation = true, bool purgeDecision = true, bool backupExpiry = true) : IDirectorArchiveExternalProof
    {
        public List<string> Checkpoints { get; } = [];

        public Task<bool> VerifyRevocationCheckpointAsync(Guid tenantId, long generation, string checkpointRef, CancellationToken ct)
        {
            Checkpoints.Add(checkpointRef);
            return Task.FromResult(revocation);
        }

        public Task<bool> VerifyPurgeDecisionAsync(Guid archiveId, Guid tenantId, long generation, string proofRef, CancellationToken ct) =>
            Task.FromResult(purgeDecision);

        public Task<bool> VerifyBackupExpiryAsync(Guid archiveId, Guid tenantId, long generation, string proofRef, CancellationToken ct) =>
            Task.FromResult(backupExpiry);
    }

    private sealed class FakePurgeExecutor(Func<DirectorArchivePurgeItem, DirectorArchivePurgeItemOutcome> handler) : IDirectorArchivePurgeExecutor
    {
        public Func<DirectorArchivePurgeItem, DirectorArchivePurgeItemOutcome> Handler { get; set; } = handler;

        public List<DirectorArchivePurgeItem> Executed { get; } = [];

        public Task<DirectorArchivePurgeItemOutcome> ExecuteItemAsync(DirectorArchivePurgeItem item, CancellationToken ct)
        {
            Executed.Add(item);
            return Task.FromResult(Handler(item));
        }
    }
}
