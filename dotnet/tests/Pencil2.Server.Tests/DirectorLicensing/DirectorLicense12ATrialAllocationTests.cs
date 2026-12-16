using Microsoft.AspNetCore.Http;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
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
/// Unit 12A (implementation plan P12A; acceptance V04, V11, V16, V28):
/// isolated trial allocation from the provisioned pool, first use, owner
/// review and persistence on the shared <c>director.trials</c> row.
/// PostgreSQL cases create one disposable loopback database per test (core
/// tables mirrored from the parent 00-core.sql plus this unit's SQL file),
/// drive time through a mutable <see cref="TimeProvider"/>, and never touch a
/// source-school database: pool slots are synthetic references only.
/// </summary>
public sealed class DirectorLicense12ATrialAllocationTests
{
    private static readonly DateTimeOffset T0 = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan TrialPeriod = TimeSpan.FromDays(30);

    // ------------------------------------------------------------------
    // Pure policy / contract tests (no database is opened).
    // ------------------------------------------------------------------

    [Fact]
    public void OptionsDefaultToThirtyDayTrial()
    {
        Assert.Equal(30, new TrialAllocationOptions().TrialDays);
        Assert.Equal(TrialPeriod, new TrialAllocationOptions().TrialDuration);
        var service = new TrialAllocationService(
            new MutableTrialTimeProvider(T0), new TrialAllocationOptions { TrialDays = 7 });
        Assert.Equal(TimeSpan.FromDays(7), service.TrialDuration);
    }

    [Fact]
    public void ServiceRejectsOutOfRangeTrialDays()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrialAllocationService(
            new MutableTrialTimeProvider(T0), new TrialAllocationOptions { TrialDays = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrialAllocationService(
            new MutableTrialTimeProvider(T0), new TrialAllocationOptions { TrialDays = 366 }));
    }

    [Fact]
    public async Task ModuleMapsAbsoluteTrialRoutesAndNoMergeRoutes()
    {
        await using NpgsqlDataSource unused = NpgsqlDataSource.Create(FakeConnectionString());
        (WebApplication app, _) = await BuildTrialHostAsync(services =>
        {
            services.AddSingleton(new DirectorDatabase(unused, unused, unused, unused));
            services.AddSingleton<IOwnerSessions>(new FakeTrialOwnerSessions());
        });
        await using (app)
        {
            // Routes are enumerated before the first request; the host below
            // also proves the unauthenticated path, see the next test.
            var routes = new HashSet<string>(
                ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources
                    .SelectMany(ds => ds.Endpoints)
                    .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
                    .Select(e => e.RoutePattern.RawText ?? string.Empty),
                StringComparer.Ordinal);
            Assert.Contains("/api/v1/director/trial-workspaces/{id:guid}/open", routes);
            Assert.Contains("/api/v1/director/trial-reviews", routes);
            Assert.Contains("/api/v1/director/trial-reviews/{id:guid}", routes);
            Assert.Contains("/api/v1/platform/trial-reviews/{id:guid}", routes);
            Assert.Contains("/api/v1/platform/trial-reviews/{id:guid}/decision", routes);
            Assert.DoesNotContain(routes, r => r.Contains("merge", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task HttpWithoutVerifiedActorReturns401BeforeTouchingDatabase()
    {
        await using NpgsqlDataSource unused = NpgsqlDataSource.Create(FakeConnectionString());
        (WebApplication app, HttpClient client) = await BuildTrialHostAsync(services =>
        {
            services.AddSingleton(new DirectorDatabase(unused, unused, unused, unused));
            services.AddSingleton<IOwnerSessions>(new FakeTrialOwnerSessions());
        });
        await using (app)
        using (client)
        {
            using HttpResponseMessage open = await client.PostAsync(
                $"/api/v1/director/trial-workspaces/{Guid.NewGuid()}/open", null)
                ;
            Assert.Equal(HttpStatusCode.Unauthorized, open.StatusCode);
            Assert.Contains("DIRECTOR_SESSION_REQUIRED", await open.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            using HttpResponseMessage decision = await client.PostAsJsonAsync(
                $"/api/v1/platform/trial-reviews/{Guid.NewGuid()}/decision",
                new { revision = 1L, challengeId = Guid.NewGuid(), proof = "p", action = "Eligible", payload = "{}" })
                ;
            Assert.Equal(HttpStatusCode.Unauthorized, decision.StatusCode);
            Assert.Contains("OWNER_SESSION_REQUIRED", await decision.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task DecideReviewValidationFailsBeforeProofOrDatabase()
    {
        await using NpgsqlDataSource unused = NpgsqlDataSource.Create(FakeConnectionString());
        var service = new TrialAllocationService(new MutableTrialTimeProvider(T0));
        var sessions = new FakeTrialOwnerSessions();
        Guid ownerId = Guid.NewGuid();
        Guid reviewId = Guid.NewGuid();

        TrialReviewDecisionRequest[] invalid =
        [
            new(1, Guid.NewGuid(), "proof", "ApproveEverything", "{\"outcome\":\"ApproveEverything\"}"),
            new(1, Guid.NewGuid(), "proof", "Eligible", "{\"outcome\":\"Denied\",\"message\":\"x\"}"),
            new(1, Guid.NewGuid(), "proof", "Denied", "{\"outcome\":\"Denied\"}"),
            new(1, Guid.NewGuid(), "", "Eligible", "{\"outcome\":\"Eligible\"}"),
            new(0, Guid.NewGuid(), "proof", "Eligible", "{\"outcome\":\"Eligible\"}"),
            new(1, Guid.NewGuid(), "proof", "Eligible", "not-json"),
        ];
        foreach (TrialReviewDecisionRequest request in invalid)
        {
            TrialAllocationValidationException ex = await Assert.ThrowsAsync<TrialAllocationValidationException>(
                () => service.DecideReviewAsync(unused, sessions, ownerId, "token", reviewId, request, default))
                ;
            Assert.False(string.IsNullOrEmpty(ex.Code));
        }

        Assert.Equal(0, sessions.ConsumeCalls);
    }

    [Fact]
    public void UnitSqlDefinesPoolAndReviewsWithoutRedefiningCoreTables()
    {
        string sql = File.ReadAllText(Path.Combine(
            FindRepoRoot(),
            "dotnet/src/Pencil2.Server/DirectorLicensing/TrialAllocation/TrialAllocation.sql"));
        Assert.Contains("CREATE TABLE IF NOT EXISTS director.trial_workspaces", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE IF NOT EXISTS director.trial_reviews", sql, StringComparison.Ordinal);
        Assert.Contains("trial_workspaces_storage_ref_key", sql, StringComparison.Ordinal);
        Assert.Contains("trial_workspaces_one_allocated_per_director_idx", sql, StringComparison.Ordinal);
        Assert.Contains("trial_reviews_one_pending_per_director_idx", sql, StringComparison.Ordinal);
        Assert.Contains("'ReclaimPending'", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("CREATE TABLE IF NOT EXISTS director.trials", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("CREATE TABLE IF NOT EXISTS director.assignments", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("Host=", sql, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // PostgreSQL allocation / first-use cases.
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task AllocateReadyWithoutConsumingThenFirstOpenStartsThirtyDays()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId);
        await db.ProvisionAsync(workspaceId);

        TrialWorkspaceState allocated = await db.Service.AllocateAsync(
            db.DataSource, directorId, tenantId, priorBenefitSuspected: false, default);
        Assert.Equal(TrialStatuses.Ready, allocated.Status);
        Assert.Equal(workspaceId, allocated.WorkspaceId);
        Assert.Null(allocated.StartsAt);
        Assert.Null(allocated.EndsAt);
        Assert.Equal(1, allocated.WorkspaceGeneration);

        TrialWorkspaceState opened = await db.Service.OpenAsync(
            db.DataSource, workspaceId, directorId, default);
        Assert.Equal(TrialStatuses.TrialActive, opened.Status);
        Assert.Equal(T0, opened.StartsAt);
        Assert.Equal(T0.Add(TrialPeriod), opened.EndsAt);

        db.Clock.Now = T0.AddDays(29);
        TrialWorkspaceState reopened = await db.Service.OpenAsync(
            db.DataSource, workspaceId, directorId, default);
        Assert.Equal(T0, reopened.StartsAt);
        Assert.Equal(T0.Add(TrialPeriod), reopened.EndsAt);
        Assert.Equal(opened.Revision, reopened.Revision);
        Assert.Equal(1, await db.EventCountAsync(TrialAllocationService.TrialStartedEvent, workspaceId));
        Assert.Equal(1, await db.EventCountAsync(TrialAllocationService.TrialWorkspaceAllocatedEvent, workspaceId));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task OpenAtExactEndExpiresOnceWithExclusiveEnd()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId);
        await db.ProvisionAsync(workspaceId);
        await db.Service.AllocateAsync(db.DataSource, directorId, tenantId, false, default);
        TrialWorkspaceState opened = await db.Service.OpenAsync(db.DataSource, workspaceId, directorId, default);

        db.Clock.Now = T0.Add(TrialPeriod).AddSeconds(-1);
        TrialWorkspaceState stillActive = await db.Service.OpenAsync(db.DataSource, workspaceId, directorId, default);
        Assert.Equal(TrialStatuses.TrialActive, stillActive.Status);

        db.Clock.Now = T0.Add(TrialPeriod);
        TrialWorkspaceState expired = await db.Service.OpenAsync(db.DataSource, workspaceId, directorId, default);
        Assert.Equal(TrialStatuses.TrialExpired, expired.Status);
        Assert.Equal(opened.Revision + 1, expired.Revision);

        db.Clock.Now = T0.Add(TrialPeriod).AddDays(1);
        TrialWorkspaceState again = await db.Service.OpenAsync(db.DataSource, workspaceId, directorId, default);
        Assert.Equal(TrialStatuses.TrialExpired, again.Status);
        Assert.Equal(expired.Revision, again.Revision);
        Assert.Equal(1, await db.EventCountAsync(TrialAllocationService.TrialExpiredEvent, workspaceId));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task AllocatePoolExhaustedWaitsWithoutConsumptionThenAllocates()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId);

        TrialWorkspaceState waiting = await db.Service.AllocateAsync(
            db.DataSource, directorId, tenantId, false, default);
        Assert.Equal(TrialStatuses.WaitingForCapacity, waiting.Status);
        Assert.Null(waiting.WorkspaceId);
        Assert.Null(waiting.StartsAt);

        Guid workspaceId = Guid.NewGuid();
        await db.ProvisionAsync(workspaceId);
        db.Clock.Now = T0.AddDays(3);
        TrialWorkspaceState ready = await db.Service.AllocateAsync(
            db.DataSource, directorId, tenantId, false, default);
        Assert.Equal(TrialStatuses.Ready, ready.Status);
        Assert.Equal(workspaceId, ready.WorkspaceId);

        TrialWorkspaceState opened = await db.Service.OpenAsync(db.DataSource, workspaceId, directorId, default);
        Assert.Equal(T0.AddDays(3), opened.StartsAt);
        Assert.Equal(T0.AddDays(33), opened.EndsAt);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task AllocateConcurrentlyForLastSlotExactlyOneWinner()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(first, tenantId);
        await db.SeedAssignmentAsync(second, tenantId);
        await db.ProvisionAsync(workspaceId);

        (TrialWorkspaceState a, TrialWorkspaceState b) = await RunConcurrentlyAsync(
            () => db.Service.AllocateAsync(db.DataSource, first, tenantId, false, default),
            () => db.Service.AllocateAsync(db.DataSource, second, tenantId, false, default))
            ;

        Assert.Equal(
            new[] { TrialStatuses.Ready, TrialStatuses.WaitingForCapacity },
            new[] { a.Status, b.Status }.OrderBy(s => s, StringComparer.Ordinal).ToArray());
        (string poolStatus, Guid? holder, _) = await db.PoolStateAsync(workspaceId);
        Assert.Equal(TrialWorkspaceStatuses.Allocated, poolStatus);
        Guid winner = a.Status == TrialStatuses.Ready ? first : second;
        Assert.Equal(winner, holder);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task OpenConcurrentlySinglePersistedStart()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId);
        await db.ProvisionAsync(workspaceId);
        await db.Service.AllocateAsync(db.DataSource, directorId, tenantId, false, default);

        (TrialWorkspaceState a, TrialWorkspaceState b) = await RunConcurrentlyAsync(
            () => db.Service.OpenAsync(db.DataSource, workspaceId, directorId, default),
            () => db.Service.OpenAsync(db.DataSource, workspaceId, directorId, default))
            ;

        Assert.Equal(TrialStatuses.TrialActive, a.Status);
        Assert.Equal(TrialStatuses.TrialActive, b.Status);
        Assert.Equal(a.StartsAt, b.StartsAt);
        Assert.Equal(a.EndsAt, b.EndsAt);
        Assert.Equal(1, await db.EventCountAsync(TrialAllocationService.TrialStartedEvent, workspaceId));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task AllocateWithoutCurrentAssignmentForbiddenAndNoTrialRow()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid tenantId = Guid.NewGuid();
        await db.ProvisionAsync(Guid.NewGuid());

        Guid noAssignment = Guid.NewGuid();
        TrialAllocationForbiddenException missing = await Assert.ThrowsAsync<TrialAllocationForbiddenException>(
            () => db.Service.AllocateAsync(db.DataSource, noAssignment, tenantId, false, default))
            ;
        Assert.Equal("TRIAL_ASSIGNMENT_NOT_CURRENT", missing.Code);
        Assert.Null(await TrialAllocationService.GetTrialAsync(db.DataSource, noAssignment, default));

        Guid ended = Guid.NewGuid();
        await db.SeedAssignmentAsync(ended, tenantId, status: "Ended");
        await Assert.ThrowsAsync<TrialAllocationForbiddenException>(
            () => db.Service.AllocateAsync(db.DataSource, ended, tenantId, false, default));

        Guid endsNow = Guid.NewGuid();
        await db.SeedAssignmentAsync(endsNow, tenantId, endsAt: T0);
        await Assert.ThrowsAsync<TrialAllocationForbiddenException>(
            () => db.Service.AllocateAsync(db.DataSource, endsNow, tenantId, false, default));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task AllocateActiveAssignmentIsCurrent()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId, status: "Active");
        await db.ProvisionAsync(workspaceId);

        TrialWorkspaceState state = await db.Service.AllocateAsync(
            db.DataSource, directorId, tenantId, false, default);
        Assert.Equal(TrialStatuses.Ready, state.Status);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task OpenOtherDirectorsWorkspaceIsNotFoundAndDoesNotStart()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid owner = Guid.NewGuid();
        Guid other = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(owner, tenantId);
        await db.SeedAssignmentAsync(other, tenantId);
        await db.ProvisionAsync(workspaceId);
        await db.Service.AllocateAsync(db.DataSource, owner, tenantId, false, default);

        TrialAllocationNotFoundException ex = await Assert.ThrowsAsync<TrialAllocationNotFoundException>(
            () => db.Service.OpenAsync(db.DataSource, workspaceId, other, default));
        Assert.Equal("TRIAL_WORKSPACE_NOT_FOUND", ex.Code);

        TrialWorkspaceState? state = await TrialAllocationService.GetTrialAsync(db.DataSource, owner, default);
        Assert.NotNull(state);
        Assert.Equal(TrialStatuses.Ready, state.Status);
        Assert.Null(state.StartsAt);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task EndBeforeStartReclaimsPoolCleaningRotatesThenReusable()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid successor = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId);
        await db.SeedAssignmentAsync(successor, tenantId);
        await db.ProvisionAsync(workspaceId);
        await db.Service.AllocateAsync(db.DataSource, directorId, tenantId, false, default);

        TrialWorkspaceState ended = await db.Service.EndTrialAsync(
            db.DataSource, directorId, tenantId, default);
        Assert.Equal(TrialStatuses.Ended, ended.Status);
        (string poolStatus, Guid? holder, long generation) = await db.PoolStateAsync(workspaceId);
        Assert.Equal(TrialWorkspaceStatuses.ReclaimPending, poolStatus);
        Assert.Equal(directorId, holder);
        Assert.Equal(1, generation);

        // The ended trial stays ended and its slot is not silently reused.
        TrialWorkspaceState again = await db.Service.AllocateAsync(
            db.DataSource, directorId, tenantId, false, default);
        Assert.Equal(TrialStatuses.Ended, again.Status);

        TrialPoolWorkspaceState cleaned = await db.Service.MarkWorkspaceCleanedAsync(
            db.DataSource, workspaceId, Trial12ADatabase.CredentialRef(workspaceId) + "-rotated", default)
            ;
        Assert.Equal(TrialWorkspaceStatuses.Available, cleaned.Status);
        Assert.Equal(2, cleaned.Generation);
        Assert.Null(cleaned.DirectorId);

        TrialWorkspaceState ready = await db.Service.AllocateAsync(
            db.DataSource, successor, tenantId, false, default);
        Assert.Equal(TrialStatuses.Ready, ready.Status);
        Assert.Equal(workspaceId, ready.WorkspaceId);
        Assert.Equal(2, ready.WorkspaceGeneration);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ExpiredTrialCannotBeRevivedByReviewOrAllocation()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId);
        await db.ProvisionAsync(workspaceId);
        await db.Service.AllocateAsync(db.DataSource, directorId, tenantId, false, default);
        await db.Service.OpenAsync(db.DataSource, workspaceId, directorId, default);
        db.Clock.Now = T0.Add(TrialPeriod);
        TrialWorkspaceState expired = await db.Service.OpenAsync(db.DataSource, workspaceId, directorId, default);

        TrialAllocationConflictException ex = await Assert.ThrowsAsync<TrialAllocationConflictException>(
            () => db.Service.RequestReviewAsync(db.DataSource, directorId, tenantId, "reinstall gave it back", default))
            ;
        Assert.Equal("TRIAL_REVIEW_NOT_AVAILABLE", ex.Code);

        TrialWorkspaceState allocated = await db.Service.AllocateAsync(
            db.DataSource, directorId, tenantId, false, default);
        Assert.Equal(TrialStatuses.TrialExpired, allocated.Status);
        Assert.Equal(expired.Revision, allocated.Revision);
    }

    // ------------------------------------------------------------------
    // PostgreSQL review cases (owner verification contract).
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task SuspectedPriorBenefitOwnerEligibleDecisionAllocatesPoolAndOpens()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId);
        await db.ProvisionAsync(workspaceId);

        TrialWorkspaceState suspected = await db.Service.AllocateAsync(
            db.DataSource, directorId, tenantId, priorBenefitSuspected: true, default);
        Assert.Equal(TrialStatuses.TrialReview, suspected.Status);
        Assert.Null(suspected.WorkspaceId);
        (string poolStatus, Guid? holder, _) = await db.PoolStateAsync(workspaceId);
        Assert.Equal(TrialWorkspaceStatuses.Available, poolStatus);
        Assert.Null(holder);

        (Guid reviewId, long revision) = await db.PendingReviewAsync(directorId);
        var sessions = new FakeTrialOwnerSessions();
        const string payload = "{\"outcome\":\"Eligible\",\"message\":\"identity checked\"}";
        TrialReviewDecisionResult decision = await db.Service.DecideReviewAsync(
            db.DataSource, sessions, ownerId, "synthetic-owner-token", reviewId,
            new TrialReviewDecisionRequest(revision, Guid.NewGuid(), "synthetic-proof", "Eligible", payload),
            default);

        Assert.Equal(TrialReviewStatuses.Eligible, decision.Review.Status);
        Assert.Equal(TrialStatuses.Ready, decision.Trial.Status);
        Assert.Equal(workspaceId, decision.Trial.WorkspaceId);
        Assert.Equal(1, sessions.ConsumeCalls);
        Assert.NotNull(sessions.LastCall);
        (Guid callOwner, string callToken, _, string callProof, string resource, Guid resourceId,
            long callRevision, string action, string callPayload) = sessions.LastCall.Value;
        Assert.Equal(ownerId, callOwner);
        Assert.Equal("synthetic-owner-token", callToken);
        Assert.Equal("synthetic-proof", callProof);
        Assert.Equal("trial-reviews", resource);
        Assert.Equal(reviewId, resourceId);
        Assert.Equal(revision, callRevision);
        Assert.Equal("Eligible", action);
        Assert.Equal(payload, callPayload);

        TrialWorkspaceState opened = await db.Service.OpenAsync(db.DataSource, workspaceId, directorId, default);
        Assert.Equal(TrialStatuses.TrialActive, opened.Status);
        Assert.Equal(T0, opened.StartsAt);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ReviewDeniedMessageDeclaredToDirectorAssignmentAndPoolUntouched()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId);
        await db.ProvisionAsync(workspaceId);
        await db.Service.AllocateAsync(db.DataSource, directorId, tenantId, true, default);
        (Guid reviewId, long revision) = await db.PendingReviewAsync(directorId);
        (string assignmentStatus, long assignmentVersion) = await db.AssignmentStateAsync(directorId, tenantId);

        TrialReviewDecisionResult decision = await db.Service.DecideReviewAsync(
            db.DataSource, new FakeTrialOwnerSessions(), ownerId, "token", reviewId,
            new TrialReviewDecisionRequest(
                revision, Guid.NewGuid(), "proof", "Denied",
                "{\"outcome\":\"Denied\",\"message\":\"A prior trial was already used.\"}"),
            default);

        Assert.Equal(TrialReviewStatuses.Denied, decision.Review.Status);
        Assert.Equal(TrialStatuses.Denied, decision.Trial.Status);
        TrialReviewState seen = await TrialAllocationService.GetReviewAsync(db.DataSource, reviewId, directorId, default);
        Assert.Equal("A prior trial was already used.", seen.OwnerMessage);
        Assert.Equal(assignmentStatus, (await db.AssignmentStateAsync(directorId, tenantId)).Status);
        Assert.Equal(assignmentVersion, (await db.AssignmentStateAsync(directorId, tenantId)).Version);
        (string poolStatus, Guid? holder, _) = await db.PoolStateAsync(workspaceId);
        Assert.Equal(TrialWorkspaceStatuses.Available, poolStatus);
        Assert.Null(holder);

        TrialWorkspaceState again = await db.Service.AllocateAsync(
            db.DataSource, directorId, tenantId, false, default);
        Assert.Equal(TrialStatuses.Denied, again.Status);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ReviewSuspendedThenDirectorResubmitsThenEligibleAllocates()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId);
        await db.ProvisionAsync(workspaceId);
        await db.Service.AllocateAsync(db.DataSource, directorId, tenantId, true, default);
        (Guid firstReviewId, long firstRevision) = await db.PendingReviewAsync(directorId);

        TrialReviewDecisionResult suspended = await db.Service.DecideReviewAsync(
            db.DataSource, new FakeTrialOwnerSessions(), ownerId, "token", firstReviewId,
            new TrialReviewDecisionRequest(
                firstRevision, Guid.NewGuid(), "proof", "Suspended",
                "{\"outcome\":\"Suspended\",\"message\":\"Further proof is required.\"}"),
            default);
        Assert.Equal(TrialReviewStatuses.Suspended, suspended.Review.Status);
        Assert.Equal(TrialStatuses.TrialReview, suspended.Trial.Status);

        TrialReviewState second = await db.Service.RequestReviewAsync(
            db.DataSource, directorId, tenantId, "ministry reference attached", default);
        Assert.NotEqual(firstReviewId, second.Id);
        Assert.Equal(TrialReviewStatuses.Pending, second.Status);

        TrialReviewDecisionResult eligible = await db.Service.DecideReviewAsync(
            db.DataSource, new FakeTrialOwnerSessions(), ownerId, "token", second.Id,
            new TrialReviewDecisionRequest(
                second.Revision, Guid.NewGuid(), "proof", "Eligible", "{\"outcome\":\"Eligible\"}"),
            default);
        Assert.Equal(TrialStatuses.Ready, eligible.Trial.Status);
        Assert.Equal(workspaceId, eligible.Trial.WorkspaceId);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task DecideReviewProofRejectedLeavesEverythingUnchanged()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId);
        await db.ProvisionAsync(workspaceId);
        await db.Service.AllocateAsync(db.DataSource, directorId, tenantId, true, default);
        (Guid reviewId, long revision) = await db.PendingReviewAsync(directorId);

        var sessions = new FakeTrialOwnerSessions { AcceptProofs = false };
        TrialAllocationForbiddenException ex = await Assert.ThrowsAsync<TrialAllocationForbiddenException>(
            () => db.Service.DecideReviewAsync(
                db.DataSource, sessions, Guid.NewGuid(), "token", reviewId,
                new TrialReviewDecisionRequest(
                    revision, Guid.NewGuid(), "bad-proof", "Eligible", "{\"outcome\":\"Eligible\"}"),
                default));
        Assert.Equal("TRIAL_DECISION_PROOF_REJECTED", ex.Code);
        Assert.Equal(1, sessions.ConsumeCalls);

        TrialReviewState review = await TrialAllocationService.GetReviewAsync(db.DataSource, reviewId, directorId, default);
        Assert.Equal(TrialReviewStatuses.Pending, review.Status);
        Assert.Equal(revision, review.Revision);
        TrialWorkspaceState? trial = await TrialAllocationService.GetTrialAsync(db.DataSource, directorId, default);
        Assert.NotNull(trial);
        Assert.Equal(TrialStatuses.TrialReview, trial.Status);
        (string poolStatus, _, _) = await db.PoolStateAsync(workspaceId);
        Assert.Equal(TrialWorkspaceStatuses.Available, poolStatus);
        Assert.Equal(0, await db.EventCountAsync("TrialReviewEligible", reviewId));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task DecideReviewRevisionMismatchDoesNotConsumeAndReplayConflicts()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId);
        await db.Service.AllocateAsync(db.DataSource, directorId, tenantId, true, default);
        (Guid reviewId, long revision) = await db.PendingReviewAsync(directorId);
        var sessions = new FakeTrialOwnerSessions();
        var request = new TrialReviewDecisionRequest(
            revision, Guid.NewGuid(), "proof", "Denied",
            "{\"outcome\":\"Denied\",\"message\":\"already used\"}");

        TrialAllocationConflictException mismatch = await Assert.ThrowsAsync<TrialAllocationConflictException>(
            () => db.Service.DecideReviewAsync(
                db.DataSource, sessions, ownerId, "token", reviewId,
                new TrialReviewDecisionRequest(
                    revision + 5, request.ChallengeId, "proof", request.Action, request.Payload),
                default));
        Assert.Equal("TRIAL_REVIEW_REVISION_MISMATCH", mismatch.Code);
        Assert.Equal(0, sessions.ConsumeCalls);

        await db.Service.DecideReviewAsync(db.DataSource, sessions, ownerId, "token", reviewId, request, default)
            ;
        Assert.Equal(1, sessions.ConsumeCalls);

        TrialAllocationConflictException replay = await Assert.ThrowsAsync<TrialAllocationConflictException>(
            () => db.Service.DecideReviewAsync(db.DataSource, sessions, ownerId, "token", reviewId, request, default))
            ;
        Assert.Equal("TRIAL_REVIEW_NOT_PENDING", replay.Code);
        Assert.Equal(1, sessions.ConsumeCalls);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task HttpEndToEndReviewDecisionAndFirstOpen()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        Guid directorId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        await db.SeedAssignmentAsync(directorId, tenantId);
        await db.ProvisionAsync(workspaceId);
        var sessions = new FakeTrialOwnerSessions();

        (WebApplication app, HttpClient client) = await BuildTrialHostAsync(services =>
        {
            services.AddSingleton<TimeProvider>(db.Clock);
            services.AddSingleton(new DirectorDatabase(db.DataSource, db.DataSource, db.DataSource, db.DataSource));
            services.AddSingleton<IOwnerSessions>(sessions);
        });
        await using (app)
        using (client)
        {
            client.DefaultRequestHeaders.Add("X-Test-Actor", directorId.ToString());

            using HttpResponseMessage created = await client.PostAsJsonAsync(
                "/api/v1/director/trial-reviews",
                new { tenantId, reason = "suspected prior benefit, please review" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using JsonDocument createdBody = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            Guid reviewId = createdBody.RootElement.GetProperty("reviewId").GetGuid();
            long revision = createdBody.RootElement.GetProperty("revision").GetInt64();
            Assert.Equal("Pending", createdBody.RootElement.GetProperty("status").GetString());

            const string payload = "{\"outcome\":\"Eligible\",\"message\":\"reviewed\"}";
            client.DefaultRequestHeaders.Remove("X-Test-Actor");
            using var decisionRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/platform/trial-reviews/{reviewId}/decision");
            decisionRequest.Headers.Add("X-Test-Actor", ownerId.ToString());
            decisionRequest.Headers.Add("Cookie", $"{DirectorActor.OwnerCookie}=synthetic-owner-token");
            decisionRequest.Content = JsonContent.Create(new
            {
                revision,
                challengeId = Guid.NewGuid(),
                proof = "synthetic-proof",
                action = "Eligible",
                payload,
            });
            using HttpResponseMessage decided = await client.SendAsync(decisionRequest);
            Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
            using JsonDocument decidedBody = JsonDocument.Parse(await decided.Content.ReadAsStringAsync());
            Assert.Equal("Eligible", decidedBody.RootElement.GetProperty("status").GetString());
            Assert.Equal("Ready", decidedBody.RootElement.GetProperty("trialStatus").GetString());
            Assert.Equal(workspaceId, decidedBody.RootElement.GetProperty("workspaceId").GetGuid());
            Assert.Equal("synthetic-owner-token", sessions.LastCall?.Token);
            client.DefaultRequestHeaders.Add("X-Test-Actor", directorId.ToString());

            using HttpResponseMessage opened = await client.PostAsync(
                $"/api/v1/director/trial-workspaces/{workspaceId}/open", null);
            Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
            using JsonDocument openedBody = JsonDocument.Parse(await opened.Content.ReadAsStringAsync());
            Assert.Equal("TrialActive", openedBody.RootElement.GetProperty("status").GetString());
            Assert.Equal(T0, openedBody.RootElement.GetProperty("startsAt").GetDateTimeOffset());
            Assert.Equal(T0.Add(TrialPeriod), openedBody.RootElement.GetProperty("endsAt").GetDateTimeOffset());
        }
    }

    // ------------------------------------------------------------------
    // Helpers.
    // ------------------------------------------------------------------

    private static string FakeConnectionString() => new NpgsqlConnectionStringBuilder
    {
        Host = "127.0.0.1",
        Port = 5432,
        Database = "pencil2_trial12a_unused",
        Username = "synthetic_app",
        Password = "synthetic-test-password",
        Pooling = false,
    }.ConnectionString;

    private static async Task<(WebApplication App, HttpClient Client)> BuildTrialHostAsync(
        Action<IServiceCollection> configureServices)
    {
        var builder = CompositionTestHost.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Testing";
        configureServices(builder.Services);
        var module = new TrialAllocationModule();
        module.Register(builder.Services, builder.Configuration);
        WebApplication app = builder.Build();
        // Test-only stand-in for the parent endpoint filter: the verified
        // actor arrives through the same Items slot DirectorActor.Id reads.
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.TryGetValue("X-Test-Actor", out var value)
                && Guid.TryParse(value.ToString(), out Guid actor))
            {
                context.Items[typeof(DirectorActor)] = actor;
            }

            await next();
        });
        module.Map(app);
        await app.StartAsync();
        return (app, app.GetTestClient());
    }

    private static async Task<(T First, T Second)> RunConcurrentlyAsync<T>(
        Func<Task<T>> first, Func<Task<T>> second)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<T> Run(Func<Task<T>> work)
        {
            await gate.Task;
            return await work();
        }

        Task<T> firstTask = Run(first);
        Task<T> secondTask = Run(second);
        gate.SetResult();
        return (await firstTask, await secondTask);
    }

    [Fact]
    public async Task PoolLifecycleRefusesUnverifiedSlotProvisionWithoutTouchingDatabase()
    {
        var service = new TrialAllocationService(new MutableTrialTimeProvider(T0));
        var op = new FakePoolSlotOperator { VerifyResult = false };
        var pool = new TrialPoolLifecycleService(service, op, new MutableTrialTimeProvider(T0));
        await using var unused = new NpgsqlDataSourceBuilder(
            "Host=127.0.0.1;Database=unused_pool;Username=unused;Password=unused").Build();

        TrialAllocationConflictException ex = await Assert.ThrowsAsync<TrialAllocationConflictException>(
            () => pool.ProvisionSlotAsync(unused, Guid.NewGuid(), "cred-1", "storage-1", CancellationToken.None));
        Assert.Equal("TRIAL_WORKSPACE_PROVISION_NOT_VERIFIED", ex.Code);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task PoolLifecycleReclaimsCleansRotatesBumpsGenerationAndPromotesWaitingDirector()
    {
        await using Trial12ADatabase db = await Trial12ADatabase.CreateAsync();
        var op = new FakePoolSlotOperator();
        var pool = new TrialPoolLifecycleService(db.Service, op, db.Clock);

        Guid slotId = Guid.NewGuid();
        TrialPoolWorkspaceState provisioned = await pool.ProvisionSlotAsync(
            db.DataSource, slotId, Trial12ADatabase.CredentialRef(slotId), Trial12ADatabase.StorageRef(slotId), default);
        Assert.Equal(1L, provisioned.Generation);
        Assert.Equal(TrialWorkspaceStatuses.Available, provisioned.Status);

        Guid firstDirector = Guid.NewGuid();
        Guid firstSchool = Guid.NewGuid();
        Guid secondDirector = Guid.NewGuid();
        Guid secondSchool = Guid.NewGuid();
        await db.SeedAssignmentAsync(firstDirector, firstSchool, "Active");
        await db.SeedAssignmentAsync(secondDirector, secondSchool, "Active");

        TrialWorkspaceState firstAlloc = await db.Service.AllocateAsync(db.DataSource, firstDirector, firstSchool, false, default);
        Assert.Equal(slotId, firstAlloc.WorkspaceId);
        _ = await db.Service.OpenAsync(db.DataSource, slotId, firstDirector, default);

        // Waiting director hits capacity while slot is occupied.
        TrialWorkspaceState waiting = await db.Service.AllocateAsync(db.DataSource, secondDirector, secondSchool, false, default);
        Assert.Equal(TrialStatuses.WaitingForCapacity, waiting.Status);

        // MarkConversionPendingAsync transitions TrialActive -> ConversionPending.
        await using (NpgsqlConnection conn = await db.DataSource.OpenConnectionAsync())
        await using (NpgsqlTransaction tx = await conn.BeginTransactionAsync())
        {
            Assert.True(await TrialAllocationService.MarkConversionPendingAsync(conn, tx, firstDirector, T0, default));
            await tx.CommitAsync();
        }

        // Simulate completed merge conversion -> Converted.
        await using (NpgsqlConnection conn = await db.DataSource.OpenConnectionAsync())
        await using (NpgsqlCommand convert = conn.CreateCommand())
        {
            convert.CommandText = "UPDATE director.trials SET status = 'Converted', revision = revision + 1 WHERE director_id = @d";
            convert.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Uuid) { Value = firstDirector });
            await convert.ExecuteNonQueryAsync();
        }

        // First cycle: clean/verify fails -> slot reclaims to ReclaimPending, does NOT become Available yet.
        op.CleanSuccess = false;
        TrialPoolCycleResult failClean = await pool.RunPoolCycleAsync(db.DataSource, default);
        Assert.Equal(1, failClean.ReclaimedCount);
        Assert.Equal(0, failClean.CleanedCount);
        Assert.Equal(0, failClean.AllocatedWaitingCount);
        Assert.Contains(slotId, op.ClosedWorkspaces);

        // Second cycle: clean+rotate+verify succeeds -> Available(gen=2) -> secondDirector promoted immediately.
        op.CleanSuccess = true;
        TrialPoolCycleResult recovered = await pool.RunPoolCycleAsync(db.DataSource, default);
        Assert.Equal(0, recovered.ReclaimedCount);
        Assert.Equal(1, recovered.CleanedCount);
        Assert.Equal(1, recovered.AllocatedWaitingCount);

        (string slotStatus, Guid? holder, long gen) = await db.PoolStateAsync(slotId);
        Assert.Equal(TrialWorkspaceStatuses.Allocated, slotStatus);
        Assert.Equal(secondDirector, holder);
        Assert.Equal(2L, gen);

        // First director's Converted trial was detached (workspace_id IS NULL).
        await using (NpgsqlConnection conn = await db.DataSource.OpenConnectionAsync())
        await using (NpgsqlCommand detached = conn.CreateCommand())
        {
            detached.CommandText = "SELECT workspace_id FROM director.trials WHERE director_id = @d";
            detached.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Uuid) { Value = firstDirector });
            Assert.IsType<DBNull>(await detached.ExecuteScalarAsync());
        }
    }

    private sealed class FakePoolSlotOperator : ITrialPoolSlotOperator
    {
        public bool VerifyResult { get; set; } = true;
        public bool CleanSuccess { get; set; } = true;
        public List<Guid> ClosedWorkspaces { get; } = [];

        public Task<bool> VerifyProvisionedSlotAsync(
            Guid workspaceId, string credentialRef, string storageRef, CancellationToken ct) =>
            Task.FromResult(VerifyResult);

        public Task CloseSlotAsync(Guid workspaceId, string storageRef, CancellationToken ct)
        {
            ClosedWorkspaces.Add(workspaceId);
            return Task.CompletedTask;
        }

        public Task<string?> CleanRotateAndVerifyAsync(
            Guid workspaceId, long currentGeneration, long nextGeneration, string currentCredentialRef, string storageRef, CancellationToken ct) =>
            Task.FromResult<string?>(CleanSuccess ? $"{currentCredentialRef}-gen{nextGeneration}" : null);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "dotnet", "Pencil2.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        // Fall back to the dotnet folder's parent chain matching AGENTS.md.
        directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException($"Could not find the repository root above {AppContext.BaseDirectory}.");
    }

    private sealed class MutableTrialTimeProvider : TimeProvider
    {
        internal MutableTrialTimeProvider(DateTimeOffset now) => Now = now;

        internal DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeTrialOwnerSessions : IOwnerSessions
    {
        internal bool AcceptProofs { get; set; } = true;

        internal int ConsumeCalls { get; private set; }

        internal (Guid OwnerId, string Token, Guid ChallengeId, string Proof, string Resource,
            Guid ResourceId, long Revision, string Action, string Payload)? LastCall { get; private set; }

        public Task<Guid?> AuthenticateAsync(HttpContext context, CancellationToken ct) =>
            Task.FromResult<Guid?>(null);

        public Task<bool> ConsumeAsync(
            NpgsqlConnection connection,
            NpgsqlTransaction transaction,
            Guid ownerId,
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
            ConsumeCalls++;
            LastCall = (ownerId, sessionToken, challengeId, proof, resource, resourceId, revision, action, payload);
            _ = connection;
            _ = transaction;
            _ = ct;
            return Task.FromResult(AcceptProofs);
        }
    }

    /// <summary>One disposable synthetic registry database with the core tables plus unit SQL.</summary>
    private sealed class Trial12ADatabase : IAsyncDisposable
    {
        private const string DatabasePrefix = "pencil2_trial12a_";

        private readonly string _maintenanceConnectionString;

        private Trial12ADatabase(
            NpgsqlDataSource dataSource,
            string databaseName,
            string maintenanceConnectionString)
        {
            DataSource = dataSource;
            DatabaseName = databaseName;
            _maintenanceConnectionString = maintenanceConnectionString;
            Clock = new MutableTrialTimeProvider(T0);
            Service = new TrialAllocationService(Clock);
        }

        internal NpgsqlDataSource DataSource { get; }

        internal string DatabaseName { get; }

        internal MutableTrialTimeProvider Clock { get; }

        internal TrialAllocationService Service { get; }

        internal static string CredentialRef(Guid workspaceId) =>
            string.Concat("synthetic-credential-", workspaceId.ToString("N"));

        internal static string StorageRef(Guid workspaceId) =>
            string.Concat("synthetic-storage-", workspaceId.ToString("N"));

        internal static async Task<Trial12ADatabase> CreateAsync()
        {
            string? baseConnectionString = MultiSchoolFixture.ResolveBaseConnectionString(
                Environment.GetEnvironmentVariable(MultiSchoolFixture.Postgres19ConnectionStringVariable),
                Environment.GetEnvironmentVariable(MultiSchoolFixture.PostgresConnectionStringVariable),
                MultiSchoolFixture.IsRequiredMode)
                ?? throw new InvalidOperationException(
                    "Set PENCIL2_TEST_POSTGRES19_CS to a disposable loopback PostgreSQL 19 server.");
            if (!MultiSchoolFixture.IsLoopbackConnectionString(baseConnectionString))
            {
                throw new InvalidOperationException(
                    "Unit 12A tests refuse non-loopback PostgreSQL hosts.");
            }

            var maintenanceBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString)
            {
                Database = "postgres",
                Pooling = false,
                CommandTimeout = 120,
            };
            string maintenance = maintenanceBuilder.ConnectionString;

            await using (var probe = new NpgsqlConnection(maintenance))
            {
                await probe.OpenAsync();
                await using NpgsqlCommand version = probe.CreateCommand();
                version.CommandText = "SELECT current_setting('server_version_num')::integer";
                object? scalar = await version.ExecuteScalarAsync();
                MultiSchoolFixture.RequirePostgreSql19(Convert.ToInt32(scalar, System.Globalization.CultureInfo.InvariantCulture));
            }

            string databaseName = DatabasePrefix + Guid.NewGuid().ToString("N");
            string connectionString = new NpgsqlConnectionStringBuilder(baseConnectionString)
            {
                Database = databaseName,
                Pooling = false,
                CommandTimeout = 120,
            }.ConnectionString;

            try
            {
                await using (var connection = new NpgsqlConnection(maintenance))
                {
                    await connection.OpenAsync();
                    await using NpgsqlCommand create = connection.CreateCommand();
                    create.CommandText = $"CREATE DATABASE \"{databaseName}\"";
                    await create.ExecuteNonQueryAsync();
                }

                await using (var connection = new NpgsqlConnection(connectionString))
                {
                    await connection.OpenAsync();
                    await using NpgsqlCommand schema = connection.CreateCommand();
                    schema.CommandText = CoreSchemaSql + "\n" + UnitSql();
                    await schema.ExecuteNonQueryAsync();
                }
            }
            catch
            {
                await DropDatabaseAsync(maintenance, databaseName);
                throw;
            }

            return new Trial12ADatabase(
                NpgsqlDataSource.Create(connectionString), databaseName, maintenance);
        }

        private static string UnitSql() => File.ReadAllText(Path.Combine(
            FindRepoRoot(),
            "dotnet/src/Pencil2.Server/DirectorLicensing/TrialAllocation/TrialAllocation.sql"));

        internal async Task SeedAssignmentAsync(
            Guid directorId,
            Guid tenantId,
            string status = "Verified",
            DateTimeOffset? endsAt = null)
        {
            await using NpgsqlConnection connection = DataSource.CreateConnection();
            await connection.OpenAsync();
            await using (NpgsqlCommand account = connection.CreateCommand())
            {
                account.CommandText = """
                    INSERT INTO director.accounts
                        (id, full_name, contact, verified_at, password_hash, security_version, status, created_at)
                    VALUES (@id, 'Synthetic Director', @contact, @now, 'synthetic-hash', 1, 'Verified', @now)
                    ON CONFLICT (id) DO NOTHING
                    """;
                account.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = directorId });
                account.Parameters.Add(new NpgsqlParameter("contact", NpgsqlDbType.Text)
                {
                    Value = string.Concat("synthetic-", directorId.ToString("N"), "@example.invalid"),
                });
                account.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = T0 });
                await account.ExecuteNonQueryAsync();
            }

            await using NpgsqlCommand assignment = connection.CreateCommand();
            assignment.CommandText = """
                INSERT INTO director.assignments
                    (id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at)
                VALUES (@id, @director_id, @tenant_id, NULL, @status, 1, NULL, @ends_at)
                """;
            assignment.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
            assignment.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = directorId });
            assignment.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            assignment.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = status });
            assignment.Parameters.Add(new NpgsqlParameter(
                "ends_at", NpgsqlDbType.TimestampTz)
            {
                Value = endsAt is null ? DBNull.Value : endsAt.Value,
            });
            await assignment.ExecuteNonQueryAsync();
        }

        internal Task<TrialPoolWorkspaceState> ProvisionAsync(Guid workspaceId) =>
            Service.ProvisionWorkspaceAsync(
                DataSource, workspaceId, CredentialRef(workspaceId), StorageRef(workspaceId), default);

        internal async Task<(string Status, Guid? DirectorId, long Generation)> PoolStateAsync(Guid workspaceId)
        {
            await using NpgsqlConnection connection = DataSource.CreateConnection();
            await connection.OpenAsync();
            await using NpgsqlCommand command = connection.CreateCommand();
            command.CommandText = """
                SELECT status, director_id, generation
                FROM director.trial_workspaces WHERE workspace_id = @workspace_id
                """;
            command.Parameters.Add(new NpgsqlParameter("workspace_id", NpgsqlDbType.Uuid) { Value = workspaceId });
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync(), "pool row missing");
            return (
                reader.GetFieldValue<string>(0),
                reader.IsDBNull(1) ? null : reader.GetFieldValue<Guid>(1),
                reader.GetFieldValue<long>(2));
        }

        internal async Task<(string Status, long Version)> AssignmentStateAsync(Guid directorId, Guid tenantId)
        {
            await using NpgsqlConnection connection = DataSource.CreateConnection();
            await connection.OpenAsync();
            await using NpgsqlCommand command = connection.CreateCommand();
            command.CommandText = """
                SELECT status, version FROM director.assignments
                WHERE director_id = @director_id AND tenant_id = @tenant_id
                """;
            command.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = directorId });
            command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync(), "assignment row missing");
            return (reader.GetFieldValue<string>(0), reader.GetFieldValue<long>(1));
        }

        internal async Task<(Guid ReviewId, long Revision)> PendingReviewAsync(Guid directorId)
        {
            await using NpgsqlConnection connection = DataSource.CreateConnection();
            await connection.OpenAsync();
            await using NpgsqlCommand command = connection.CreateCommand();
            command.CommandText = """
                SELECT id, revision FROM director.trial_reviews
                WHERE director_id = @director_id AND status = 'Pending'
                """;
            command.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = directorId });
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync(), "pending review missing");
            return (reader.GetFieldValue<Guid>(0), reader.GetFieldValue<long>(1));
        }

        internal async Task<int> EventCountAsync(string kind, Guid? resourceId = null)
        {
            await using NpgsqlConnection connection = DataSource.CreateConnection();
            await connection.OpenAsync();
            await using NpgsqlCommand command = connection.CreateCommand();
            command.CommandText = resourceId is null
                ? "SELECT count(*) FROM director.events WHERE kind = @kind"
                : "SELECT count(*) FROM director.events WHERE kind = @kind AND resource_id = @resource_id";
            command.Parameters.Add(new NpgsqlParameter("kind", NpgsqlDbType.Text) { Value = kind });
            if (resourceId is not null)
            {
                command.Parameters.Add(new NpgsqlParameter("resource_id", NpgsqlDbType.Uuid) { Value = resourceId.Value });
            }

            object? scalar = await command.ExecuteScalarAsync();
            return Convert.ToInt32(scalar, System.Globalization.CultureInfo.InvariantCulture);
        }

        public async ValueTask DisposeAsync()
        {
            await DataSource.DisposeAsync();
            await DropDatabaseAsync(_maintenanceConnectionString, DatabaseName);
        }

        private static async Task DropDatabaseAsync(string maintenanceConnectionString, string databaseName)
        {
            if (!IsOwnedDatabaseName(databaseName))
            {
                return;
            }

            await using NpgsqlConnection connection = new(maintenanceConnectionString);
            await connection.OpenAsync();
            await using NpgsqlCommand drop = connection.CreateCommand();
            drop.CommandText = $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)";
            await drop.ExecuteNonQueryAsync();
        }

        private static bool IsOwnedDatabaseName(string? name) =>
            name is not null
            && name.StartsWith(DatabasePrefix, StringComparison.Ordinal)
            && Guid.TryParseExact(name.AsSpan(DatabasePrefix.Length), "N", out _);

        // Mirror of the parent core tables this unit reads/writes (00-core.sql
        // column definitions verbatim for these four tables, triggers omitted).
        private const string CoreSchemaSql = """
            CREATE SCHEMA director;
            CREATE TABLE director.accounts (
                id uuid PRIMARY KEY,
                full_name text NOT NULL,
                contact text NOT NULL UNIQUE,
                verified_at timestamptz,
                password_hash text NOT NULL,
                security_version bigint NOT NULL DEFAULT 1,
                status text NOT NULL DEFAULT 'Pending',
                created_at timestamptz NOT NULL DEFAULT now()
            );
            CREATE TABLE director.assignments (
                id uuid PRIMARY KEY,
                director_id uuid NOT NULL REFERENCES director.accounts(id),
                tenant_id uuid NOT NULL,
                local_user_id bigint,
                status text NOT NULL,
                version bigint NOT NULL DEFAULT 1,
                starts_at timestamptz,
                ends_at timestamptz
            );
            CREATE TABLE director.trials (
                director_id uuid PRIMARY KEY REFERENCES director.accounts(id),
                tenant_id uuid NOT NULL,
                workspace_id uuid UNIQUE,
                status text NOT NULL,
                starts_at timestamptz,
                ends_at timestamptz,
                revision bigint NOT NULL DEFAULT 1
            );
            CREATE TABLE director.events (
                id uuid PRIMARY KEY,
                actor_id uuid NOT NULL,
                resource_id uuid NOT NULL,
                kind text NOT NULL,
                occurred_at timestamptz NOT NULL DEFAULT now()
            );
            """;
    }
}
