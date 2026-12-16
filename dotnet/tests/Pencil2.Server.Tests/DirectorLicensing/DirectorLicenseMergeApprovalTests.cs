using System.Collections.Concurrent;
using System.Globalization;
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
/// Owner merge-approval slice: the platform queue keyed by assignment id
/// and the proof-bound Approve decision that creates the destination
/// approval. Pure payload/destination rules and HTTP validation run
/// without PostgreSQL; persistence tests run on the disposable PostgreSQL
/// 19 fixture with synthetic data only. Approval must create exactly one
/// trial_destination_approvals row constrained to the trial workspace
/// (operation id = workspace GUID, destination version 0, SchoolWork
/// scope), and every ineligible or stale decision must fail before the
/// proof is consumed.
/// </summary>
public sealed class DirectorLicenseMergeApprovalTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private const string ActorHeader = "X-Test-Actor";
    private const string OwnerCookieValue = "synthetic-owner-token";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset TrialStartedAt = Now.AddDays(-20);

    // ------------------------------------------------------------- pure rules

    [Fact]
    public void DecisionPayloadParsesWorkspaceAndTrialRevision()
    {
        Guid workspaceId = Guid.NewGuid();
        Assert.True(DirectorMergeApprovalValidation.TryParseDecisionPayload(
            "{\"workspaceId\":\"  " + workspaceId + "  \",\"trialRevision\":4}",
            out DirectorMergeApprovalDecisionPayload? parsed, out _));
        Assert.Equal(workspaceId, parsed!.WorkspaceId);
        Assert.Equal(4L, parsed.TrialRevision);
    }

    [Fact]
    public void DecisionPayloadRejectsMalformedUnknownDuplicateAndWronglyTypedInput()
    {
        string workspace = Guid.NewGuid().ToString();
        AssertPayloadError(null, "payload");
        AssertPayloadError("   ", "payload");
        AssertPayloadError("not-json", "payload");
        AssertPayloadError("[1,2]", "payload");
        AssertPayloadError("{}", "workspaceId");
        AssertPayloadError("{\"trialRevision\":1}", "workspaceId");
        AssertPayloadError("{\"workspaceId\":\"" + workspace + "\"}", "trialRevision");
        AssertPayloadError("{\"workspaceId\":123,\"trialRevision\":1}", "workspaceId");
        AssertPayloadError("{\"workspaceId\":\"not-a-guid\",\"trialRevision\":1}", "workspaceId");
        AssertPayloadError("{\"workspaceId\":\"\",\"trialRevision\":1}", "workspaceId");
        AssertPayloadError(
            "{\"workspaceId\":\"" + Guid.Empty + "\",\"trialRevision\":1}", "workspaceId");
        AssertPayloadError(
            "{\"workspaceId\":\"" + workspace + "\",\"trialRevision\":1.5}", "trialRevision");
        AssertPayloadError(
            "{\"workspaceId\":\"" + workspace + "\",\"trialRevision\":-1}", "trialRevision");
        AssertPayloadError(
            "{\"workspaceId\":\"" + workspace + "\",\"trialRevision\":\"4\"}", "trialRevision");
        AssertPayloadError(
            "{\"workspaceId\":\"" + workspace + "\",\"workspaceId\":\"" + workspace + "\",\"trialRevision\":1}",
            "workspaceId");
        AssertPayloadError(
            "{\"workspaceId\":\"" + workspace + "\",\"trialRevision\":1,\"extra\":2}", "payload");
    }

    [Fact]
    public void DestinationResolvesNewGenerationOnlyWithoutAnyArchive()
    {
        Assert.True(DirectorMergeApprovalService.TryResolveDestination(
            [], out string kind, out Guid? archiveId, out long? generation, out long? revision));
        Assert.Equal(TrialMergeDestinationKinds.NewGeneration, kind);
        Assert.Null(archiveId);
        Assert.Null(generation);
        Assert.Null(revision);
    }

    [Fact]
    public void DestinationResolvesRestoredArchiveOnlyForLatestRestoredWithNoneOpen()
    {
        Guid restoredId = Guid.NewGuid();
        Assert.True(DirectorMergeApprovalService.TryResolveDestination(
            [
                new DirectorMergeApprovalService.ArchiveRowData(restoredId, 2, "Restored", 7),
                new DirectorMergeApprovalService.ArchiveRowData(Guid.NewGuid(), 1, "OperationallyDeleted", 3),
            ],
            out string kind, out Guid? archiveId, out long? generation, out long? revision));
        Assert.Equal(TrialMergeDestinationKinds.RestoredArchive, kind);
        Assert.Equal(restoredId, archiveId);
        Assert.Equal(2L, generation);
        Assert.Equal(7L, revision);

        // Latest restored but an older archive is still open.
        Assert.False(DirectorMergeApprovalService.TryResolveDestination(
            [
                new DirectorMergeApprovalService.ArchiveRowData(restoredId, 2, "Restored", 7),
                new DirectorMergeApprovalService.ArchiveRowData(Guid.NewGuid(), 1, "Sealed", 3),
            ],
            out _, out _, out _, out _));

        // Any archive whose latest generation is not Restored.
        Assert.False(DirectorMergeApprovalService.TryResolveDestination(
            [new DirectorMergeApprovalService.ArchiveRowData(Guid.NewGuid(), 1, "OperationallyDeleted", 3)],
            out _, out _, out _, out _));
        Assert.False(DirectorMergeApprovalService.TryResolveDestination(
            [new DirectorMergeApprovalService.ArchiveRowData(Guid.NewGuid(), 1, "Sealed", 1)],
            out _, out _, out _, out _));
        Assert.False(DirectorMergeApprovalService.TryResolveDestination(
            [new DirectorMergeApprovalService.ArchiveRowData(Guid.NewGuid(), 1, "Hold", 1)],
            out _, out _, out _, out _));
    }

    [Fact]
    public void ItemSerializesExactlyTheContractFields()
    {
        var item = new DirectorMergeApprovalItemResponse(
            Guid.NewGuid(), "Director Alpha", "school_name", "CODE-1",
            DirectorMergeApprovalStatuses.Pending, 3, Guid.NewGuid(), 4, Guid.NewGuid(), Now);
        string json = JsonSerializer.Serialize(
            new DirectorMergeApprovalListResponse([item]), WebJson);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonProperty[] topLevel = document.RootElement.EnumerateObject().ToArray();
        Assert.Equal(["items"], topLevel.Select(p => p.Name).ToArray());
        JsonElement row = topLevel[0].Value.EnumerateArray().Single();
        Assert.Equal(
            ["id", "fullName", "schoolName", "schoolCode", "status", "revision",
             "workspaceId", "trialRevision", "tenantId", "createdAt"],
            row.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("Director Alpha", row.GetProperty("fullName").GetString());
        Assert.Equal("Pending", row.GetProperty("status").GetString());
        Assert.Equal(Now, row.GetProperty("createdAt").GetDateTimeOffset());
    }

    // ------------------------------------------------- HTTP validation (no DB)

    [Fact]
    public async Task DecisionValidationFailuresReturn422FieldNamesBeforeAnyProofUse()
    {
        await using MergeApprovalTestHost host = await MergeApprovalTestHost.StartUnusedAsync();
        Guid ownerId = Guid.NewGuid();
        string path = $"/api/v1/platform/merge-approvals/{Guid.NewGuid()}/decision";
        string workspace = Guid.NewGuid().ToString();

        await AssertDecisionErrorAsync(host, ownerId, path,
            "{\"revision\":0,\"challengeId\":\"" + Guid.NewGuid() + "\",\"proof\":\"p\",\"action\":\"Approve\",\"payload\":\"{}\"}",
            "revision");
        await AssertDecisionErrorAsync(host, ownerId, path,
            "{\"revision\":1,\"proof\":\"p\",\"action\":\"Approve\",\"payload\":\"{}\"}",
            "challengeId");
        await AssertDecisionErrorAsync(host, ownerId, path,
            DecisionJson(1, "Approve", "{}", proof: " "), "proof");
        await AssertDecisionErrorAsync(host, ownerId, path,
            DecisionJson(1, "Reject", "{}"), "action");
        await AssertDecisionErrorAsync(host, ownerId, path,
            "{\"revision\":1,\"challengeId\":\"" + Guid.NewGuid() + "\",\"proof\":\"p\",\"action\":\"Approve\"}",
            "payload");
        await AssertDecisionErrorAsync(host, ownerId, path,
            DecisionJson(1, "Approve", "{"), "payload");
        await AssertDecisionErrorAsync(host, ownerId, path,
            DecisionJson(1, "Approve", "{}"), "workspaceId");
        await AssertDecisionErrorAsync(host, ownerId, path,
            DecisionJson(1, "Approve", "{\"workspaceId\":\"" + workspace + "\"}"), "trialRevision");
        await AssertDecisionErrorAsync(host, ownerId, path,
            DecisionJson(1, "Approve",
                "{\"workspaceId\":\"" + workspace + "\",\"trialRevision\":1,\"extra\":2}"), "payload");

        Assert.Empty(host.Stub.Calls);
    }

    [Fact]
    public void TryResolveDestinationHandlesDeletedArchiveNewGenerationAndRejectsOldOrMissingGeneration()
    {
        foreach (string status in new[]
                 {
                     DirectorArchiveStatuses.OperationallyDeleted,
                     DirectorArchiveStatuses.BackupExpiryVerified,
                 })
        {
            var archives = new[]
            {
                new DirectorMergeApprovalService.ArchiveRowData(Guid.NewGuid(), 53L, status, 2L, 4L),
            };

            // Strictly newer active school generation is eligible for NewGeneration merge approval.
            bool newerOk = DirectorMergeApprovalService.TryResolveDestination(
                archives,
                currentAccessGeneration: 4L,
                out string kind,
                out Guid? archiveId,
                out long? archiveGen,
                out long? archiveRev);
            Assert.True(newerOk);
            Assert.Equal(TrialMergeDestinationKinds.NewGeneration, kind);
            Assert.Null(archiveId);
            Assert.Null(archiveGen);
            Assert.Null(archiveRev);

            // Equal, older, or unknown generation fails closed.
            Assert.False(DirectorMergeApprovalService.TryResolveDestination(
                archives, currentAccessGeneration: 3L, out _, out _, out _, out _));
            Assert.False(DirectorMergeApprovalService.TryResolveDestination(
                archives, currentAccessGeneration: 2L, out _, out _, out _, out _));
            Assert.False(DirectorMergeApprovalService.TryResolveDestination(
                archives, currentAccessGeneration: null, out _, out _, out _, out _));
        }
    }

    // ---------------------------------------------------- PostgreSQL 19 paths

    [MultiSchoolPostgreSqlFact]
    public async Task ListAndDetailReturnPendingItemWithExactValuesAndMissingIs404()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Scenario scenario = await SeedAsync(db.RegistryAdmin, new ScenarioOptions
        {
            FullName = "Merge Queue Director",
        });
        await using MergeApprovalTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        using HttpResponseMessage list = await host.Client.SendAsync(Request(
            HttpMethod.Get, "/api/v1/platform/merge-approvals", scenario.OwnerId));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        JsonElement[] items = (await ReadJsonAsync(list)).GetProperty("items").EnumerateArray()
            .Select(element => element.Clone()).ToArray();
        JsonElement item = Assert.Single(items, row => row.GetProperty("id").GetGuid() == scenario.AssignmentId);
        Assert.Equal(
            ["id", "fullName", "schoolName", "schoolCode", "status", "revision",
             "workspaceId", "trialRevision", "tenantId", "createdAt"],
            item.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("Merge Queue Director", item.GetProperty("fullName").GetString());
        Assert.Equal("Synthetic School", item.GetProperty("schoolName").GetString());
        Assert.Equal(scenario.SchoolCode, item.GetProperty("schoolCode").GetString());
        Assert.Equal("Pending", item.GetProperty("status").GetString());
        Assert.Equal(3L, item.GetProperty("revision").GetInt64());
        Assert.Equal(scenario.WorkspaceId, item.GetProperty("workspaceId").GetGuid());
        Assert.Equal(4L, item.GetProperty("trialRevision").GetInt64());
        Assert.Equal(scenario.TenantId, item.GetProperty("tenantId").GetGuid());
        Assert.Equal(TrialStartedAt, item.GetProperty("createdAt").GetDateTimeOffset());

        using HttpResponseMessage detail = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/platform/merge-approvals/{scenario.AssignmentId}", scenario.OwnerId));
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        JsonElement detailBody = await ReadJsonAsync(detail);
        Assert.Equal(scenario.AssignmentId, detailBody.GetProperty("id").GetGuid());
        Assert.Equal("Pending", detailBody.GetProperty("status").GetString());

        using HttpResponseMessage missing = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/platform/merge-approvals/{Guid.NewGuid()}", scenario.OwnerId));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ApproveWithoutArchiveCreatesNewGenerationApprovalBoundToWorkspace()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Scenario scenario = await SeedAsync(db.RegistryAdmin);
        await using MergeApprovalTestHost host = await StartDbHostAsync(db.RegistryAdmin);
        string payload = PayloadFor(scenario.WorkspaceId, 4);
        Guid challengeId = Guid.NewGuid();

        (HttpStatusCode status, JsonElement body) = await PostDecisionAsync(
            host, scenario.OwnerId, scenario.AssignmentId, 3, payload, challengeId);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(scenario.AssignmentId, body.GetProperty("id").GetGuid());
        Assert.Equal("Approved", body.GetProperty("status").GetString());
        Assert.Equal(3L, body.GetProperty("revision").GetInt64());

        MergeApprovalTestHost.StubOwnerSessions.ConsumeCall call = Assert.Single(host.Stub.Calls);
        Assert.Equal(scenario.OwnerId, call.OwnerId);
        Assert.Equal(OwnerCookieValue, call.SessionToken);
        Assert.Equal(challengeId, call.ChallengeId);
        Assert.Equal("synthetic-proof", call.Proof);
        Assert.Equal("merge-approvals", call.Resource);
        Assert.Equal(scenario.AssignmentId, call.ResourceId);
        Assert.Equal(3L, call.Revision);
        Assert.Equal("Approve", call.Action);
        Assert.Equal(payload, call.Payload);

        string row = await ScalarTextAsync(db.RegistryAdmin, """
            SELECT destination_kind || '|' || destination_version::text || '|'
                || array_to_string(allowed_scopes, ',') || '|' || status || '|' || revision::text
                || '|' || (approved_by = @owner_id)::text || '|' || (approval_operation_id = @operation)::text
                || '|' || (id <> @workspace_id)::text || '|' || (archive_id IS NULL)::text
                || '|' || (archive_generation IS NULL)::text || '|' || (archive_revision IS NULL)::text
            FROM director.trial_destination_approvals
            WHERE assignment_id = @assignment_id
            """, command =>
            {
                command.Parameters.AddWithValue("owner_id", scenario.OwnerId);
                command.Parameters.AddWithValue("operation", DirectorMergeApprovalService.OperationId(
                    scenario.AssignmentId, scenario.WorkspaceId));
                command.Parameters.AddWithValue("workspace_id", scenario.WorkspaceId);
                command.Parameters.AddWithValue("assignment_id", scenario.AssignmentId);
            });
        Assert.Equal("NewGeneration|0|SchoolWork|Approved|1|true|true|true|true|true|true", row);
        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.events
            WHERE actor_id = @owner_id AND resource_id = @assignment_id
              AND kind = 'TrialDestinationApprovalApproved' AND occurred_at = @now
            """, command =>
            {
                command.Parameters.AddWithValue("owner_id", scenario.OwnerId);
                command.Parameters.AddWithValue("assignment_id", scenario.AssignmentId);
                command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = Now });
            }));

        using HttpResponseMessage detail = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/platform/merge-approvals/{scenario.AssignmentId}", scenario.OwnerId));
        Assert.Equal("Approved", (await ReadJsonAsync(detail)).GetProperty("status").GetString());
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ApproveWithLatestRestoredArchiveCreatesRestoredArchiveApproval()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Scenario scenario = await SeedAsync(db.RegistryAdmin);
        Guid restoredId = Guid.NewGuid();
        await InsertArchiveAsync(db.RegistryAdmin, Guid.NewGuid(), scenario.TenantId, 1, "OperationallyDeleted", 3);
        await InsertArchiveAsync(db.RegistryAdmin, restoredId, scenario.TenantId, 2, "Restored", 7);
        await using MergeApprovalTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        (HttpStatusCode status, JsonElement body) = await PostDecisionAsync(
            host, scenario.OwnerId, scenario.AssignmentId, 3, PayloadFor(scenario.WorkspaceId, 4));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Approved", body.GetProperty("status").GetString());

        string row = await ScalarTextAsync(db.RegistryAdmin, """
            SELECT destination_kind || '|' || destination_version::text
                || '|' || (archive_id = @archive_id)::text || '|' || archive_generation::text || '|' || archive_revision::text
            FROM director.trial_destination_approvals
            WHERE assignment_id = @assignment_id
            """, command =>
            {
                command.Parameters.AddWithValue("archive_id", restoredId);
                command.Parameters.AddWithValue("assignment_id", scenario.AssignmentId);
            });
        Assert.Equal("RestoredArchive|0|true|2|7", row);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ApproveWithTrialExpiredSucceeds()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Scenario scenario = await SeedAsync(db.RegistryAdmin, new ScenarioOptions
        {
            TrialStatus = "TrialExpired",
            TrialEndsAt = Now.AddDays(-1),
        });
        await using MergeApprovalTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        (HttpStatusCode status, _) = await PostDecisionAsync(
            host, scenario.OwnerId, scenario.AssignmentId, 3, PayloadFor(scenario.WorkspaceId, 4));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1L, await ApprovalCountAsync(db.RegistryAdmin, scenario.AssignmentId));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ApproveBlockedByAnyOpenArchiveOrNonRestoredLatestArchive()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);

        // Latest generation still sealed.
        Scenario sealedScenario = await SeedAsync(db.RegistryAdmin);
        await InsertArchiveAsync(db.RegistryAdmin, Guid.NewGuid(), sealedScenario.TenantId, 1, "Sealed", 1);
        await AssertApproveConflictAsync(
            db.RegistryAdmin, sealedScenario, DirectorMergeApprovalCodes.ArchiveNotRestored);

        // Latest restored, but an older archive is still open.
        Scenario mixedScenario = await SeedAsync(db.RegistryAdmin);
        await InsertArchiveAsync(db.RegistryAdmin, Guid.NewGuid(), mixedScenario.TenantId, 1, "Sealed", 1);
        await InsertArchiveAsync(db.RegistryAdmin, Guid.NewGuid(), mixedScenario.TenantId, 2, "Restored", 5);
        await AssertApproveConflictAsync(
            db.RegistryAdmin, mixedScenario, DirectorMergeApprovalCodes.ArchiveNotRestored);

        // Latest generation closed but never restored.
        Scenario deletedScenario = await SeedAsync(db.RegistryAdmin);
        await InsertArchiveAsync(db.RegistryAdmin, Guid.NewGuid(), deletedScenario.TenantId, 1, "OperationallyDeleted", 2);
        await AssertApproveConflictAsync(
            db.RegistryAdmin, deletedScenario, DirectorMergeApprovalCodes.ArchiveNotRestored);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ApproveBlockedByGrantLicenseUnverifiedAccountAndNonPersonalMode()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);

        Scenario grantScenario = await SeedAsync(db.RegistryAdmin, new ScenarioOptions { LicenseKind = "Grant" });
        await AssertApproveConflictAsync(
            db.RegistryAdmin, grantScenario, DirectorMergeApprovalCodes.LicenseNotValid);

        Scenario expiredScenario = await SeedAsync(db.RegistryAdmin, new ScenarioOptions
        {
            LicenseEndsAt = Now.AddDays(-1),
        });
        await AssertApproveConflictAsync(
            db.RegistryAdmin, expiredScenario, DirectorMergeApprovalCodes.LicenseNotValid);

        Scenario unverifiedScenario = await SeedAsync(db.RegistryAdmin, new ScenarioOptions { Verified = false });
        await AssertApproveConflictAsync(
            db.RegistryAdmin, unverifiedScenario, DirectorMergeApprovalCodes.AccountNotVerified);

        Scenario shadowScenario = await SeedAsync(db.RegistryAdmin, new ScenarioOptions { Mode = "Shadow" });
        await AssertApproveConflictAsync(
            db.RegistryAdmin, shadowScenario, DirectorMergeApprovalCodes.EntitlementModeNotPersonal);

        Scenario noModeScenario = await SeedAsync(db.RegistryAdmin, new ScenarioOptions { Mode = null });
        await AssertApproveConflictAsync(
            db.RegistryAdmin, noModeScenario, DirectorMergeApprovalCodes.EntitlementModeNotPersonal);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ApproveBlockedByStaleRevisionTrialRevisionAndWorkspaceMismatch()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Scenario scenario = await SeedAsync(db.RegistryAdmin);
        await using MergeApprovalTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        (HttpStatusCode staleStatus, JsonElement staleBody) = await PostDecisionAsync(
            host, scenario.OwnerId, scenario.AssignmentId, 2, PayloadFor(scenario.WorkspaceId, 4));
        Assert.Equal(HttpStatusCode.Conflict, staleStatus);
        Assert.Equal("stale_revision_or_state", staleBody.GetProperty("error").GetString());

        (HttpStatusCode trialStatus, JsonElement trialBody) = await PostDecisionAsync(
            host, scenario.OwnerId, scenario.AssignmentId, 3, PayloadFor(scenario.WorkspaceId, 99));
        Assert.Equal(HttpStatusCode.Conflict, trialStatus);
        Assert.Equal("trial_revision_mismatch", trialBody.GetProperty("error").GetString());

        (HttpStatusCode workspaceStatus, JsonElement workspaceBody) = await PostDecisionAsync(
            host, scenario.OwnerId, scenario.AssignmentId, 3, PayloadFor(Guid.NewGuid(), 4));
        Assert.Equal(HttpStatusCode.Conflict, workspaceStatus);
        Assert.Equal("workspace_mismatch", workspaceBody.GetProperty("error").GetString());

        Assert.Empty(host.Stub.Calls);
        Assert.Equal(0L, await ApprovalCountAsync(db.RegistryAdmin, scenario.AssignmentId));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ApproveBlockedWhenTrialConvertedPoolReclaimedOrAssignmentEnded()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);

        Scenario converted = await SeedAsync(db.RegistryAdmin, new ScenarioOptions { TrialStatus = "Converted" });
        await AssertApproveConflictAsync(
            db.RegistryAdmin, converted, DirectorMergeApprovalCodes.TrialNotApprovable, expectDetail404: true);

        Scenario reclaimed = await SeedAsync(db.RegistryAdmin, new ScenarioOptions { PoolStatus = "ReclaimPending" });
        await AssertApproveConflictAsync(
            db.RegistryAdmin, reclaimed, DirectorMergeApprovalCodes.WorkspaceMismatch, expectDetail404: true);

        Scenario ended = await SeedAsync(db.RegistryAdmin, new ScenarioOptions { AssignmentStatus = "Ended" });
        await AssertApproveConflictAsync(
            db.RegistryAdmin, ended, DirectorMergeApprovalCodes.AssignmentNotValid, expectDetail404: true);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task DecisionOnMissingAssignmentReturns404WithoutConsumingProof()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        await using MergeApprovalTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/merge-approvals/{Guid.NewGuid()}/decision",
            Guid.NewGuid(),
            DecisionJson(1, "Approve", PayloadFor(Guid.NewGuid(), 1)), ownerCookie: true));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(host.Stub.Calls);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ProofFailure401AndChangesNothing()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Scenario scenario = await SeedAsync(db.RegistryAdmin);
        var stub = new MergeApprovalTestHost.StubOwnerSessions { ConsumeResult = false };
        await using MergeApprovalTestHost host = await StartDbHostAsync(db.RegistryAdmin, stub);

        (HttpStatusCode status, _) = await PostDecisionAsync(
            host, scenario.OwnerId, scenario.AssignmentId, 3, PayloadFor(scenario.WorkspaceId, 4));
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Single(host.Stub.Calls);
        Assert.Equal(0L, await ApprovalCountAsync(db.RegistryAdmin, scenario.AssignmentId));
        Assert.Equal(0L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.events
            WHERE actor_id = @owner_id AND resource_id = @assignment_id
            """, command =>
            {
                command.Parameters.AddWithValue("owner_id", scenario.OwnerId);
                command.Parameters.AddWithValue("assignment_id", scenario.AssignmentId);
            }));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ReplayBySameOwnerReturnsStoredApprovalWithoutSecondConsumeOrRow()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Scenario scenario = await SeedAsync(db.RegistryAdmin);
        await using MergeApprovalTestHost host = await StartDbHostAsync(db.RegistryAdmin);
        string payload = PayloadFor(scenario.WorkspaceId, 4);

        (HttpStatusCode firstStatus, _) = await PostDecisionAsync(
            host, scenario.OwnerId, scenario.AssignmentId, 3, payload);
        Assert.Equal(HttpStatusCode.OK, firstStatus);

        (HttpStatusCode replayStatus, JsonElement replayBody) = await PostDecisionAsync(
            host, scenario.OwnerId, scenario.AssignmentId, 3, payload);
        Assert.Equal(HttpStatusCode.OK, replayStatus);
        Assert.Equal("Approved", replayBody.GetProperty("status").GetString());
        Assert.Single(host.Stub.Calls);
        Assert.Equal(1L, await ApprovalCountAsync(db.RegistryAdmin, scenario.AssignmentId));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SecondOwnerApprovalConflictsAsDuplicateWithoutConsumingProof()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Scenario scenario = await SeedAsync(db.RegistryAdmin);
        await using MergeApprovalTestHost host = await StartDbHostAsync(db.RegistryAdmin);
        string payload = PayloadFor(scenario.WorkspaceId, 4);

        (HttpStatusCode firstStatus, _) = await PostDecisionAsync(
            host, scenario.OwnerId, scenario.AssignmentId, 3, payload);
        Assert.Equal(HttpStatusCode.OK, firstStatus);

        (HttpStatusCode secondStatus, JsonElement secondBody) = await PostDecisionAsync(
            host, Guid.NewGuid(), scenario.AssignmentId, 3, payload);
        Assert.Equal(HttpStatusCode.Conflict, secondStatus);
        Assert.Equal("duplicate_active_approval", secondBody.GetProperty("error").GetString());
        Assert.Single(host.Stub.Calls);
        Assert.Equal(1L, await ApprovalCountAsync(db.RegistryAdmin, scenario.AssignmentId));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ConcurrentApprovalsFromTwoOwnersLandExactlyOneApproval()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Scenario scenario = await SeedAsync(db.RegistryAdmin);
        await using MergeApprovalTestHost host = await StartDbHostAsync(db.RegistryAdmin);
        string payload = PayloadFor(scenario.WorkspaceId, 4);
        string body = DecisionJson(3, "Approve", payload);

        Task<HttpResponseMessage> first = host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/merge-approvals/{scenario.AssignmentId}/decision",
            Guid.NewGuid(), body, ownerCookie: true));
        Task<HttpResponseMessage> second = host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/merge-approvals/{scenario.AssignmentId}/decision",
            Guid.NewGuid(), body, ownerCookie: true));
        HttpResponseMessage[] responses = await Task.WhenAll(first, second);

        int okCount = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        int conflictCount = responses.Count(r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(1, okCount);
        Assert.Equal(1, conflictCount);
        // The loser may consume its proof and then abort on the serializable
        // snapshot or the one-live-approval index; only the landed effects
        // are asserted here.
        Assert.Equal(1L, await ApprovalCountAsync(db.RegistryAdmin, scenario.AssignmentId));
        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.events
            WHERE resource_id = @assignment_id AND kind = 'TrialDestinationApprovalApproved'
            """, command => command.Parameters.AddWithValue("assignment_id", scenario.AssignmentId)));
        foreach (HttpResponseMessage response in responses)
        {
            response.Dispose();
        }
    }

    // ---------------------------------------------------------------- helpers

    private static void AssertPayloadError(string? payload, string expectedField)
    {
        Assert.False(DirectorMergeApprovalValidation.TryParseDecisionPayload(
            payload, out _, out string? errorField));
        Assert.Equal(expectedField, errorField);
    }

    private static async Task AssertDecisionErrorAsync(
        MergeApprovalTestHost host, Guid ownerId, string path, string body, string expectedField)
    {
        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, path, ownerId, body, ownerCookie: true));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(expectedField, (await ReadJsonAsync(response)).GetProperty("error").GetString());
    }

    private static async Task AssertApproveConflictAsync(
        string adminConnectionString, Scenario scenario, string expectedError, bool expectDetail404 = false)
    {
        await using MergeApprovalTestHost host = await StartDbHostAsync(adminConnectionString);
        if (expectDetail404)
        {
            using HttpResponseMessage detail = await host.Client.SendAsync(Request(
                HttpMethod.Get, $"/api/v1/platform/merge-approvals/{scenario.AssignmentId}", scenario.OwnerId));
            Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        }

        (HttpStatusCode status, JsonElement body) = await PostDecisionAsync(
            host, scenario.OwnerId, scenario.AssignmentId, 3, PayloadFor(scenario.WorkspaceId, 4));
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal(expectedError, body.GetProperty("error").GetString());
        Assert.Empty(host.Stub.Calls);
        Assert.Equal(0L, await ApprovalCountAsync(adminConnectionString, scenario.AssignmentId));
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostDecisionAsync(
        MergeApprovalTestHost host, Guid ownerId, Guid assignmentId, long revision,
        string payload, Guid? challengeId = null)
    {
        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/merge-approvals/{assignmentId}/decision", ownerId,
            DecisionJson(revision, "Approve", payload, challengeId), ownerCookie: true));
        return (response.StatusCode, await ReadJsonAsync(response));
    }

    private static string PayloadFor(Guid workspaceId, long trialRevision) =>
        "{\"workspaceId\":\"" + workspaceId.ToString("D")
        + "\",\"trialRevision\":" + trialRevision.ToString(CultureInfo.InvariantCulture) + "}";

    private static string DecisionJson(long revision, string action, string payload, Guid? challengeId = null, string proof = "synthetic-proof") =>
        JsonSerializer.Serialize(new
        {
            revision,
            challengeId = challengeId ?? Guid.NewGuid(),
            proof,
            action,
            payload,
        }, WebJson);

    private static HttpRequestMessage Request(
        HttpMethod method, string path, Guid actorId, string? json = null, bool ownerCookie = false)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(ActorHeader, actorId.ToString());
        if (ownerCookie)
        {
            request.Headers.Add("Cookie", $"{DirectorActor.OwnerCookie}={OwnerCookieValue}");
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return request;
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(text))
        {
            // 401/404 responses carry no body in this API.
            return default;
        }

        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static async Task<MergeApprovalTestHost> StartDbHostAsync(string registryAdminConnectionString) =>
        await StartDbHostAsync(registryAdminConnectionString, new MergeApprovalTestHost.StubOwnerSessions());

    private static async Task<MergeApprovalTestHost> StartDbHostAsync(
        string registryAdminConnectionString, MergeApprovalTestHost.StubOwnerSessions stub)
    {
        var source = NpgsqlDataSource.Create(registryAdminConnectionString);
        var database = new DirectorDatabase(source, source, source, source);
        return await MergeApprovalTestHost.StartAsync(database, stub, source);
    }

    private static async Task EnsureSchemaAsync(string adminConnectionString)
    {
        string coreSql = ReadDirectorLicensingFile(Path.Combine("Schema", "00-core.sql"));
        string allocationSql = ReadDirectorLicensingFile(Path.Combine("TrialAllocation", "TrialAllocation.sql"));
        string mergeSql = ReadDirectorLicensingFile(Path.Combine("TrialMerge", "TrialMerge.sql"));
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = coreSql + "\n" + allocationSql + "\n" + mergeSql;
        await command.ExecuteNonQueryAsync();
    }

    private static string ReadDirectorLicensingFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string[] roots =
            [
                Path.Combine(directory.FullName, "src", "Pencil2.Server", "DirectorLicensing"),
                Path.Combine(directory.FullName, "dotnet", "src", "Pencil2.Server", "DirectorLicensing"),
            ];
            foreach (string root in roots)
            {
                string candidate = Path.Combine(root, relativePath);
                if (File.Exists(candidate))
                {
                    return File.ReadAllText(candidate);
                }
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"DirectorLicensing file '{relativePath}' was not found above '{AppContext.BaseDirectory}'.");
    }

    private sealed class ScenarioOptions
    {
        public string FullName = "Merge Director";
        public bool Verified = true;
        public string AccountStatus = "Active";
        public string AssignmentStatus = "Active";
        public long AssignmentVersion = 3;
        public string LicenseKind = "Paid";
        public DateTimeOffset LicenseStartsAt = Now.AddDays(-30);
        public DateTimeOffset LicenseEndsAt = Now.AddDays(300);
        public string? Mode = "Personal";
        public string TrialStatus = "TrialActive";
        public long TrialRevision = 4;
        public DateTimeOffset TrialEndsAt = Now.AddDays(10);
        public string PoolStatus = "Allocated";
    }

    private sealed record Scenario(
        Guid DirectorId,
        Guid TenantId,
        Guid WorkspaceId,
        Guid AssignmentId,
        Guid OwnerId,
        string SchoolCode);

    private static async Task<Scenario> SeedAsync(string adminConnectionString, ScenarioOptions? options = null)
    {
        options ??= new ScenarioOptions();
        Guid directorId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid workspaceId = Guid.NewGuid();
        Guid assignmentId = Guid.NewGuid();
        string schoolCode = "MERGE-" + assignmentId.ToString("N")[..8].ToUpperInvariant();

        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();

        await ExecuteAsync(connection, """
            INSERT INTO director.accounts (id, full_name, contact, verified_at, password_hash, status)
            VALUES (@id, @full_name, @contact, @verified_at, 'synthetic-hash', @status)
            """, command =>
            {
                command.Parameters.AddWithValue("id", directorId);
                command.Parameters.AddWithValue("full_name", options.FullName);
                command.Parameters.AddWithValue("contact", $"director-{directorId:N}@synthetic.test");
                command.Parameters.Add(new NpgsqlParameter("verified_at", NpgsqlDbType.TimestampTz)
                {
                    Value = options.Verified ? Now.AddDays(-40) : (object)DBNull.Value,
                });
                command.Parameters.AddWithValue("status", options.AccountStatus);
            });
        await ExecuteAsync(connection, """
            INSERT INTO director.school_profiles
                (tenant_id, school_code, school_name, academy, directorate, commune, cycles)
            VALUES
                (@tenant_id, @school_code, 'Synthetic School', 'Synthetic Academy',
                 'Synthetic Directorate', 'Synthetic Commune', ARRAY['Primaire']::text[])
            """, command =>
            {
                command.Parameters.AddWithValue("tenant_id", tenantId);
                command.Parameters.AddWithValue("school_code", schoolCode);
            });
        await ExecuteAsync(connection, """
            INSERT INTO director.assignments
                (id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at)
            VALUES (@id, @director_id, @tenant_id, 7, @status, @version, @starts_at, NULL)
            """, command =>
            {
                command.Parameters.AddWithValue("id", assignmentId);
                command.Parameters.AddWithValue("director_id", directorId);
                command.Parameters.AddWithValue("tenant_id", tenantId);
                command.Parameters.AddWithValue("status", options.AssignmentStatus);
                command.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Bigint)
                {
                    Value = options.AssignmentVersion,
                });
                command.Parameters.Add(new NpgsqlParameter("starts_at", NpgsqlDbType.TimestampTz)
                {
                    Value = Now.AddDays(-30),
                });
            });
        await ExecuteAsync(connection, """
            INSERT INTO director.licenses (director_id, kind, starts_at, ends_at, revision, operation_id)
            VALUES (@director_id, @kind, @starts_at, @ends_at, 1, @operation_id)
            """, command =>
            {
                command.Parameters.AddWithValue("director_id", directorId);
                command.Parameters.AddWithValue("kind", options.LicenseKind);
                command.Parameters.Add(new NpgsqlParameter("starts_at", NpgsqlDbType.TimestampTz)
                {
                    Value = options.LicenseStartsAt,
                });
                command.Parameters.Add(new NpgsqlParameter("ends_at", NpgsqlDbType.TimestampTz)
                {
                    Value = options.LicenseEndsAt,
                });
                command.Parameters.AddWithValue("operation_id", Guid.NewGuid());
            });
        if (options.Mode is not null)
        {
            await ExecuteAsync(connection, """
                INSERT INTO director.entitlement_sources (tenant_id, mode)
                VALUES (@tenant_id, @mode)
                """, command =>
                {
                    command.Parameters.AddWithValue("tenant_id", tenantId);
                    command.Parameters.AddWithValue("mode", options.Mode);
                });
        }

        await ExecuteAsync(connection, """
            INSERT INTO director.trials
                (director_id, tenant_id, workspace_id, status, starts_at, ends_at, revision)
            VALUES (@director_id, @tenant_id, @workspace_id, @status, @starts_at, @ends_at, @revision)
            """, command =>
            {
                command.Parameters.AddWithValue("director_id", directorId);
                command.Parameters.AddWithValue("tenant_id", tenantId);
                command.Parameters.AddWithValue("workspace_id", workspaceId);
                command.Parameters.AddWithValue("status", options.TrialStatus);
                command.Parameters.Add(new NpgsqlParameter("starts_at", NpgsqlDbType.TimestampTz)
                {
                    Value = TrialStartedAt,
                });
                command.Parameters.Add(new NpgsqlParameter("ends_at", NpgsqlDbType.TimestampTz)
                {
                    Value = options.TrialEndsAt,
                });
                command.Parameters.Add(new NpgsqlParameter("revision", NpgsqlDbType.Bigint)
                {
                    Value = options.TrialRevision,
                });
            });
        await ExecuteAsync(connection, """
            INSERT INTO director.trial_workspaces
                (workspace_id, generation, status, director_id, tenant_id,
                 credential_ref, storage_ref, provisioned_at, allocated_at, revision)
            VALUES (@workspace_id, 1, @status, @director_id, @tenant_id,
                    @credential_ref, @storage_ref, @provisioned_at, @allocated_at, 1)
            """, command =>
            {
                command.Parameters.AddWithValue("workspace_id", workspaceId);
                command.Parameters.AddWithValue("status", options.PoolStatus);
                command.Parameters.AddWithValue("director_id", directorId);
                command.Parameters.AddWithValue("tenant_id", tenantId);
                command.Parameters.AddWithValue("credential_ref", $"cred-{workspaceId:N}");
                command.Parameters.AddWithValue("storage_ref", $"stor-{workspaceId:N}");
                command.Parameters.Add(new NpgsqlParameter("provisioned_at", NpgsqlDbType.TimestampTz)
                {
                    Value = Now.AddDays(-25),
                });
                command.Parameters.Add(new NpgsqlParameter("allocated_at", NpgsqlDbType.TimestampTz)
                {
                    Value = Now.AddDays(-24),
                });
            });

        return new Scenario(directorId, tenantId, workspaceId, assignmentId, Guid.NewGuid(), schoolCode);
    }

    private static async Task InsertArchiveAsync(
        string adminConnectionString, Guid archiveId, Guid tenantId, long generation, string status, long revision)
    {
        DateTimeOffset cutoff = Now.AddDays(-90);
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO director.archives
                (id, tenant_id, generation, cutoff, purge_at, status, revision, claim_id, manifest_ref)
            VALUES (@id, @tenant_id, @generation, @cutoff, @purge_at, @status, @revision, NULL, @manifest_ref)
            """;
        command.Parameters.AddWithValue("id", archiveId);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.Add(new NpgsqlParameter("generation", NpgsqlDbType.Bigint) { Value = generation });
        command.Parameters.Add(new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = cutoff });
        command.Parameters.Add(new NpgsqlParameter("purge_at", NpgsqlDbType.TimestampTz)
        {
            Value = cutoff.AddHours(2160),
        });
        command.Parameters.AddWithValue("status", status);
        command.Parameters.Add(new NpgsqlParameter("revision", NpgsqlDbType.Bigint) { Value = revision });
        command.Parameters.AddWithValue("manifest_ref", $"manifest-{generation}");
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand> configure)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        configure(command);
        await command.ExecuteNonQueryAsync();
    }

    private static Task<long> ApprovalCountAsync(string adminConnectionString, Guid assignmentId) =>
        ScalarLongAsync(adminConnectionString, """
            SELECT count(*) FROM director.trial_destination_approvals
            WHERE assignment_id = @assignment_id AND status = 'Approved'
            """, command => command.Parameters.AddWithValue("assignment_id", assignmentId));

    private static async Task<long> ScalarLongAsync(
        string connectionString, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        configure?.Invoke(command);
        object? scalar = await command.ExecuteScalarAsync();
        return Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    private static async Task<string> ScalarTextAsync(
        string connectionString, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        configure?.Invoke(command);
        object? scalar = await command.ExecuteScalarAsync();
        return scalar as string ?? string.Empty;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MergeApprovalTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly NpgsqlDataSource? _ownedSource;

        private MergeApprovalTestHost(WebApplication app, HttpClient client, StubOwnerSessions stub, NpgsqlDataSource? ownedSource)
        {
            _app = app;
            Client = client;
            Stub = stub;
            _ownedSource = ownedSource;
        }

        internal HttpClient Client { get; }

        internal StubOwnerSessions Stub { get; }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
            if (_ownedSource is not null)
            {
                await _ownedSource.DisposeAsync();
            }
        }

        internal static async Task<MergeApprovalTestHost> StartUnusedAsync()
        {
            string connectionString = new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1",
                Port = 5432,
                Database = "unused_merge_approvals",
                Username = "synthetic_app",
                Password = "synthetic-test-password",
            }.ConnectionString;
            var source = NpgsqlDataSource.Create(connectionString);
            var database = new DirectorDatabase(source, source, source, source);
            return await StartAsync(database, new StubOwnerSessions(), source);
        }

        internal static async Task<MergeApprovalTestHost> StartAsync(
            DirectorDatabase database, StubOwnerSessions stub, NpgsqlDataSource? ownedSource)
        {
            var builder = CompositionTestHost.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Environment.EnvironmentName = "Testing";
            builder.Services.AddSingleton<TimeProvider>(new FixedTimeProvider(Now));
            builder.Services.AddSingleton(database);
            builder.Services.AddSingleton<IOwnerSessions>(stub);
            var module = new DirectorMergeApprovalModule();
            module.Register(builder.Services, builder.Configuration);
            WebApplication app = builder.Build();
            app.Use(async (context, next) =>
            {
                if (context.Request.Headers.TryGetValue(ActorHeader, out var values)
                    && Guid.TryParse(values.ToString(), out Guid actorId))
                {
                    context.Items[typeof(DirectorActor)] = actorId;
                }

                await next();
            });
            module.Map(app);
            await app.StartAsync();
            return new MergeApprovalTestHost(app, app.GetTestClient(), stub, ownedSource);
        }

        internal sealed class StubOwnerSessions : IOwnerSessions
        {
            internal sealed record ConsumeCall(
                Guid OwnerId,
                string SessionToken,
                Guid ChallengeId,
                string Proof,
                string Resource,
                Guid ResourceId,
                long Revision,
                string Action,
                string Payload);

            internal bool ConsumeResult { get; set; } = true;

            internal ConcurrentBag<ConsumeCall> Calls { get; } = [];

            public Task<Guid?> AuthenticateAsync(HttpContext context, CancellationToken ct) =>
                Task.FromResult<Guid?>(null);

            public Task<bool> ConsumeAsync(
                NpgsqlConnection connection, NpgsqlTransaction transaction,
                Guid ownerId, string sessionToken, Guid challengeId, string proof,
                string resource, Guid resourceId, long revision, string action, string payload,
                CancellationToken ct)
            {
                Calls.Add(new ConsumeCall(ownerId, sessionToken, challengeId, proof, resource, resourceId, revision, action, payload));
                return Task.FromResult(ConsumeResult);
            }
        }
    }
}
