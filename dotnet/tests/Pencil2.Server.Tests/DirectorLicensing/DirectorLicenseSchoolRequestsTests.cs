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
/// Stage 06 (P06, cases V08/V09/V26/V27) school-request slice: director
/// create/read/resubmit and owner queue/decision over the supplied
/// director.school_requests table. Pure normalization/validation and
/// HTTP validation tests run without PostgreSQL; persistence and decision
/// transaction tests run on the disposable PostgreSQL 19 fixture with
/// synthetic accounts/codes only. School approval must never write a
/// licence/ledger/assignment row, and a proof failure or stale revision
/// must leave the request untouched.
/// </summary>
public sealed class DirectorLicenseSchoolRequestsTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private const string ActorHeader = "X-Test-Actor";
    private const string OwnerCookieValue = "synthetic-owner-token";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly string[] PrimaireCycles = ["Primaire"];
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------- pure rules

    [Fact]
    public void NormalizeSchoolCodeTrimsAndUpperCasesBlankIsAbsent()
    {
        Assert.Equal("CODE-A1", SchoolRequestValidation.NormalizeSchoolCode(" code-a1 "));
        Assert.Equal("CODE", SchoolRequestValidation.NormalizeSchoolCode("code"));
        Assert.Null(SchoolRequestValidation.NormalizeSchoolCode(null));
        Assert.Null(SchoolRequestValidation.NormalizeSchoolCode("   "));
    }

    [Fact]
    public void KindAliasesNormalizeToCanonicalValuesUnknownKindRejected()
    {
        Assert.True(SchoolRequestKinds.TryNormalize("NewSchool", out string newKind));
        Assert.Equal(SchoolRequestKinds.NewSchool, newKind);
        Assert.True(SchoolRequestKinds.TryNormalize("create", out string createKind));
        Assert.Equal(SchoolRequestKinds.NewSchool, createKind);
        Assert.True(SchoolRequestKinds.TryNormalize("join-existing", out string joinKind));
        Assert.Equal(SchoolRequestKinds.JoinExisting, joinKind);
        Assert.True(SchoolRequestKinds.TryNormalize("Transfer", out string transferKind));
        Assert.Equal(SchoolRequestKinds.Transfer, transferKind);
        Assert.False(SchoolRequestKinds.TryNormalize("Bogus", out _));
        Assert.False(SchoolRequestKinds.TryNormalize(null, out _));
        Assert.False(SchoolRequestKinds.TryNormalize(" ", out _));
    }

    [Fact]
    public void CreateValidationRequiresCodeNameAndCyclesAndDeduplicatesCycles()
    {
        Assert.False(SchoolRequestValidation.TryValidateCreate(
            "NewSchool", null, "School", null, null, null, PrimaireCycles,
            out _, out string? codeError));
        Assert.Equal("schoolCode", codeError);

        Assert.False(SchoolRequestValidation.TryValidateCreate(
            "NewSchool", "CODE-1", " ", null, null, null, PrimaireCycles,
            out _, out string? nameError));
        Assert.Equal("schoolName", nameError);

        Assert.False(SchoolRequestValidation.TryValidateCreate(
            "NewSchool", "CODE-1", "School", null, null, null, [" ", ""],
            out _, out string? cyclesError));
        Assert.Equal("cycles", cyclesError);

        Assert.False(SchoolRequestValidation.TryValidateCreate(
            "Bogus", "CODE-1", "School", null, null, null, PrimaireCycles,
            out _, out string? kindError));
        Assert.Equal("kind", kindError);

        Assert.True(SchoolRequestValidation.TryValidateCreate(
            "join_existing", " code-1 ", " School ", " Academy ", null, null,
            ["Primaire", " primaire ", "Collégial"],
            out SchoolRequestValidatedInput? input, out _));
        Assert.Equal(SchoolRequestKinds.JoinExisting, input!.Kind);
        Assert.Equal("CODE-1", input.SchoolCode);
        Assert.Equal("School", input.SchoolName);
        Assert.Equal(["Primaire", "Collégial"], input.Cycles);
    }

    [Fact]
    public void DecisionPayloadParsesMessageAndRejectsMalformedPayloads()
    {
        Assert.True(SchoolRequestValidation.TryParseDecisionMessage(
            "{\"message\":\"  Précisez la commune  \"}", out string? message, out _));
        Assert.Equal("Précisez la commune", message);

        Assert.True(SchoolRequestValidation.TryParseDecisionMessage(
            "{}", out string? noMessage, out _));
        Assert.Null(noMessage);

        Assert.False(SchoolRequestValidation.TryParseDecisionMessage(
            "not-json", out _, out string? payloadError));
        Assert.Equal("payload", payloadError);

        Assert.False(SchoolRequestValidation.TryParseDecisionMessage(
            "[]", out _, out string? arrayError));
        Assert.Equal("payload", arrayError);

        Assert.False(SchoolRequestValidation.TryParseDecisionMessage(
            "{\"message\":5}", out _, out string? messageError));
        Assert.Equal("message", messageError);
    }

    [Fact]
    public void ApprovalResolutionExistingProfileRedirectsToHandoverJoinWithoutProfileFails()
    {
        Guid tenantId = Guid.NewGuid();

        Assert.True(SchoolRequestValidation.TryResolveApproval(
            SchoolRequestKinds.NewSchool, null, out string newStatus, out Guid? newTenant));
        Assert.Equal(SchoolRequestStatuses.Approved, newStatus);
        Assert.Null(newTenant);

        Assert.True(SchoolRequestValidation.TryResolveApproval(
            SchoolRequestKinds.NewSchool, tenantId, out string handoverStatus, out Guid? handoverTenant));
        Assert.Equal(SchoolRequestStatuses.AwaitingHandover, handoverStatus);
        Assert.Equal(tenantId, handoverTenant);

        Assert.True(SchoolRequestValidation.TryResolveApproval(
            SchoolRequestKinds.JoinExisting, tenantId, out string joinStatus, out _));
        Assert.Equal(SchoolRequestStatuses.AwaitingHandover, joinStatus);

        Assert.False(SchoolRequestValidation.TryResolveApproval(
            SchoolRequestKinds.JoinExisting, null, out _, out _));
        Assert.False(SchoolRequestValidation.TryResolveApproval(
            SchoolRequestKinds.Transfer, null, out _, out _));
    }

    // ------------------------------------------- HTTP validation (no database)

    [Fact]
    public async Task CreateWithUnknownKindReturns422()
    {
        await using SchoolRequestTestHost host = await SchoolRequestTestHost.StartUnusedAsync();

        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/school-requests", Guid.NewGuid(),
            CreateJson("BogusKind", "CODE-1", PrimaireCycles)));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement body = await ReadJsonAsync(response);
        Assert.Equal("kind", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task CreateWithNoCyclesReturns422()
    {
        await using SchoolRequestTestHost host = await SchoolRequestTestHost.StartUnusedAsync();

        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/school-requests", Guid.NewGuid(),
            CreateJson("NewSchool", "CODE-1", [])));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement body = await ReadJsonAsync(response);
        Assert.Equal("cycles", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task DecisionWithUnknownActionReturns422()
    {
        await using SchoolRequestTestHost host = await SchoolRequestTestHost.StartUnusedAsync();

        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{Guid.NewGuid()}/decision",
            Guid.NewGuid(), DecisionJson(1, "MaybeLater", "hello"), ownerCookie: true));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement body = await ReadJsonAsync(response);
        Assert.Equal("action", body.GetProperty("error").GetString());
        Assert.Empty(host.Stub.Calls);
    }

    [Fact]
    public async Task DecisionWithNonJsonPayloadReturns422()
    {
        await using SchoolRequestTestHost host = await SchoolRequestTestHost.StartUnusedAsync();
        string body = JsonSerializer.Serialize(new
        {
            revision = 1L,
            challengeId = Guid.NewGuid(),
            proof = "synthetic-proof",
            action = "Approve",
            payload = "not-json",
        }, WebJson);

        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{Guid.NewGuid()}/decision",
            Guid.NewGuid(), body, ownerCookie: true));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty(host.Stub.Calls);
    }

    [Fact]
    public async Task DecisionRejectWithoutMessageReturns422()
    {
        await using SchoolRequestTestHost host = await SchoolRequestTestHost.StartUnusedAsync();

        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{Guid.NewGuid()}/decision",
            Guid.NewGuid(), DecisionJson(1, "Reject", "  "), ownerCookie: true));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement body = await ReadJsonAsync(response);
        Assert.Equal("message", body.GetProperty("error").GetString());
        Assert.Empty(host.Stub.Calls);
    }

    [Fact]
    public async Task DecisionWithoutRevisionReturns422()
    {
        await using SchoolRequestTestHost host = await SchoolRequestTestHost.StartUnusedAsync();
        string payload = JsonSerializer.Serialize(new { message = "ok" }, WebJson);
        string body = JsonSerializer.Serialize(new
        {
            challengeId = Guid.NewGuid(),
            proof = "synthetic-proof",
            action = "Approve",
            payload,
        }, WebJson);

        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{Guid.NewGuid()}/decision",
            Guid.NewGuid(), body, ownerCookie: true));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement parsed = await ReadJsonAsync(response);
        Assert.Equal("revision", parsed.GetProperty("error").GetString());
        Assert.Empty(host.Stub.Calls);
    }

    // ---------------------------------------------------- PostgreSQL 19 paths

    [MultiSchoolPostgreSqlFact]
    public async Task CreatePersistsPendingNormalizedRequestAndDirectorReadsOwnOnly()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Director Alpha");
        Guid otherDirectorId = await InsertDirectorAsync(db.RegistryAdmin, "Director Beta");
        string code = UniqueCode("ALPHA");
        await using SchoolRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        using HttpResponseMessage created = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/school-requests", directorId,
            CreateJson("NewSchool", $" {code.ToLowerInvariant()} ", ["Primaire", "Collégial"])));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        JsonElement createdBody = await ReadJsonAsync(created);
        Guid requestId = createdBody.GetProperty("id").GetGuid();
        Assert.Equal(SchoolRequestStatuses.Pending, createdBody.GetProperty("status").GetString());
        Assert.Equal(1L, createdBody.GetProperty("revision").GetInt64());

        using HttpResponseMessage own = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/director/school-requests/{requestId}", directorId));
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        JsonElement ownBody = await ReadJsonAsync(own);
        Assert.Equal(code, ownBody.GetProperty("schoolCode").GetString());
        Assert.Equal("Synthetic School", ownBody.GetProperty("schoolName").GetString());
        Assert.Equal("Synthetic Academy", ownBody.GetProperty("academy").GetString());
        string[] expectedCycles = ["Primaire", "Collégial"];
        Assert.Equal(expectedCycles,
            ownBody.GetProperty("cycles").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null, ownBody.GetProperty("message").ValueKind);

        using HttpResponseMessage foreign = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/director/school-requests/{requestId}", otherDirectorId));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        Assert.Equal(1L, await ScalarLongAsync(
            db.RegistryAdmin,
            "SELECT count(*) FROM director.school_requests WHERE id = @id AND director_id = @director_id AND school_code = @code AND status = 'Pending'",
            command =>
            {
                command.Parameters.AddWithValue("id", requestId);
                command.Parameters.AddWithValue("director_id", directorId);
                command.Parameters.AddWithValue("code", code);
            }));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task CreateSameDirectorDuplicateOpenCodeConflictsCompetingDirectorAllowed()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorA = await InsertDirectorAsync(db.RegistryAdmin, "Director A2");
        Guid directorB = await InsertDirectorAsync(db.RegistryAdmin, "Director B2");
        string code = UniqueCode("RACE");
        await using SchoolRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        using HttpResponseMessage first = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/school-requests", directorA,
            CreateJson("NewSchool", code, PrimaireCycles)));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        using HttpResponseMessage duplicate = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/school-requests", directorA,
            CreateJson("NewSchool", code.ToLowerInvariant(), ["_collégial"])));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using HttpResponseMessage competing = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/school-requests", directorB,
            CreateJson("NewSchool", $" {code} ", PrimaireCycles)));
        Assert.Equal(HttpStatusCode.Created, competing.StatusCode);

        Assert.Equal(2L, await ScalarLongAsync(
            db.RegistryAdmin,
            "SELECT count(*) FROM director.school_requests WHERE school_code = @code AND status = 'Pending'",
            command => command.Parameters.AddWithValue("code", code)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task OwnerListAndDetailReturnDirectorFullNameAndReviewFields()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Owner Queue Director");
        Guid ownerId = Guid.NewGuid();
        string code = UniqueCode("QUEUE");
        await using SchoolRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestId = await CreateRequestAsync(host, directorId, "JoinExisting", code);

        using HttpResponseMessage list = await host.Client.SendAsync(Request(
            HttpMethod.Get, "/api/v1/platform/school-requests", ownerId));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        JsonElement listBody = await ReadJsonAsync(list);
        JsonElement item = listBody.GetProperty("items").EnumerateArray()
            .Single(e => e.GetProperty("id").GetGuid() == requestId);
        Assert.Equal(directorId, item.GetProperty("directorId").GetGuid());
        Assert.Equal("Synthetic School", item.GetProperty("schoolName").GetString());
        Assert.Equal(code, item.GetProperty("schoolCode").GetString());
        Assert.Equal("Owner Queue Director", item.GetProperty("fullName").GetString());
        Assert.Equal("JoinExisting", item.GetProperty("kind").GetString());
        Assert.Equal(SchoolRequestStatuses.Pending, item.GetProperty("status").GetString());
        Assert.Equal(1L, item.GetProperty("revision").GetInt64());
        Assert.Equal(Now, item.GetProperty("createdAt").GetDateTimeOffset());

        using HttpResponseMessage detail = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/platform/school-requests/{requestId}", ownerId));
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        JsonElement detailBody = await ReadJsonAsync(detail);
        Assert.Equal("Synthetic Academy", detailBody.GetProperty("academy").GetString());
        Assert.Equal("Synthetic Directorate", detailBody.GetProperty("directorate").GetString());
        Assert.Equal("Synthetic Commune", detailBody.GetProperty("commune").GetString());

        using HttpResponseMessage missing = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/platform/school-requests/{Guid.NewGuid()}", ownerId));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task OwnerNeedsInfoThenDirectorResubmitReturnsToPendingWithBumpedRevision()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Resubmit Director");
        Guid ownerId = Guid.NewGuid();
        string code = UniqueCode("RESUB");
        await using SchoolRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestId = await CreateRequestAsync(host, directorId, "NewSchool", code);

        using HttpResponseMessage decision = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "NeedsInfo", "Précisez la commune"), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
        JsonElement decided = await ReadJsonAsync(decision);
        Assert.Equal(SchoolRequestStatuses.NeedsInfo, decided.GetProperty("status").GetString());
        Assert.Equal(2L, decided.GetProperty("revision").GetInt64());
        Assert.Equal("Précisez la commune", decided.GetProperty("message").GetString());

        StubOwnerSessions.ConsumeCall call = Assert.Single(host.Stub.Calls);
        Assert.Equal(ownerId, call.OwnerId);
        Assert.Equal(OwnerCookieValue, call.SessionToken);
        Assert.Equal("school-requests", call.Resource);
        Assert.Equal(requestId, call.ResourceId);
        Assert.Equal(1L, call.Revision);
        Assert.Equal("NeedsInfo", call.Action);
        string expectedPayload = JsonSerializer.Serialize(new { message = "Précisez la commune" }, WebJson);
        Assert.Equal(expectedPayload, call.Payload);

        string resubmitBody = JsonSerializer.Serialize(new
        {
            kind = "NewSchool",
            schoolCode = code,
            schoolName = "Synthetic School",
            academy = "Synthetic Academy",
            directorate = "Synthetic Directorate",
            commune = "Commune Précisée",
            cycles = PrimaireCycles,
            revision = 2L,
        }, WebJson);
        using HttpResponseMessage resubmitted = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/director/school-requests/{requestId}/resubmit", directorId,
            resubmitBody));
        Assert.Equal(HttpStatusCode.OK, resubmitted.StatusCode);
        JsonElement resubmittedBody = await ReadJsonAsync(resubmitted);
        Assert.Equal(SchoolRequestStatuses.Pending, resubmittedBody.GetProperty("status").GetString());
        Assert.Equal(3L, resubmittedBody.GetProperty("revision").GetInt64());
        Assert.Equal(JsonValueKind.Null, resubmittedBody.GetProperty("message").ValueKind);
        Assert.Equal("Commune Précisée", resubmittedBody.GetProperty("commune").GetString());

        using HttpResponseMessage secondResubmit = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/director/school-requests/{requestId}/resubmit", directorId,
            resubmitBody));
        Assert.Equal(HttpStatusCode.Conflict, secondResubmit.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task OwnerRejectIsTerminalAndFurtherDecisionConflictsWithoutConsumingProof()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Reject Director");
        Guid ownerId = Guid.NewGuid();
        string code = UniqueCode("REJECT");
        await using SchoolRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestId = await CreateRequestAsync(host, directorId, "NewSchool", code);

        using HttpResponseMessage rejected = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "Reject", "Code non conforme"), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        JsonElement rejectedBody = await ReadJsonAsync(rejected);
        Assert.Equal(SchoolRequestStatuses.Rejected, rejectedBody.GetProperty("status").GetString());
        Assert.Equal(2L, rejectedBody.GetProperty("revision").GetInt64());
        Assert.Single(host.Stub.Calls);

        using HttpResponseMessage again = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{requestId}/decision", ownerId,
            DecisionJson(2, "Approve", string.Empty), ownerCookie: true));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Single(host.Stub.Calls);

        Assert.Equal("Rejected", await ScalarTextAsync(
            db.RegistryAdmin,
            "SELECT status FROM director.school_requests WHERE id = @id",
            command => command.Parameters.AddWithValue("id", requestId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ApproveNewSchoolBecomesApprovedWithoutLicenceLedgerOrAssignment()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Approve New Director");
        Guid ownerId = Guid.NewGuid();
        string code = UniqueCode("APPROVE");
        await using SchoolRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestId = await CreateRequestAsync(host, directorId, "NewSchool", code);

        using HttpResponseMessage approved = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "Approve", string.Empty), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        JsonElement approvedBody = await ReadJsonAsync(approved);
        Assert.Equal(SchoolRequestStatuses.Approved, approvedBody.GetProperty("status").GetString());
        Assert.Equal(2L, approvedBody.GetProperty("revision").GetInt64());
        Assert.Equal(JsonValueKind.Null, approvedBody.GetProperty("tenantId").ValueKind);

        Assert.Equal(0L, await ScalarLongAsync(
            db.RegistryAdmin,
            "SELECT count(*) FROM director.licenses WHERE director_id = @director_id",
            command => command.Parameters.AddWithValue("director_id", directorId)));
        Assert.Equal(0L, await ScalarLongAsync(
            db.RegistryAdmin,
            "SELECT count(*) FROM director.license_ledger WHERE director_id = @director_id",
            command => command.Parameters.AddWithValue("director_id", directorId)));
        Assert.Equal(0L, await ScalarLongAsync(
            db.RegistryAdmin,
            "SELECT count(*) FROM director.assignments WHERE director_id = @director_id",
            command => command.Parameters.AddWithValue("director_id", directorId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ApproveJoinExistingBecomesAwaitingHandoverLinkedToExistingTenant()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Handover Director");
        Guid ownerId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        string code = UniqueCode("HANDOVER");
        await InsertSchoolProfileAsync(db.RegistryAdmin, tenantId, code);
        await using SchoolRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestId = await CreateRequestAsync(host, directorId, "JoinExisting", code);

        using HttpResponseMessage before = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/platform/school-requests/{requestId}", ownerId));
        JsonElement beforeBody = await ReadJsonAsync(before);
        Assert.Equal(tenantId, beforeBody.GetProperty("tenantId").GetGuid());

        using HttpResponseMessage approved = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "Approve", string.Empty), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        JsonElement approvedBody = await ReadJsonAsync(approved);
        Assert.Equal(SchoolRequestStatuses.AwaitingHandover, approvedBody.GetProperty("status").GetString());
        Assert.Equal(tenantId, approvedBody.GetProperty("tenantId").GetGuid());
        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.assignments
            WHERE director_id=@director AND tenant_id=@tenant AND id=@request
              AND status='Verified' AND starts_at IS NOT NULL AND local_user_id IS NULL
            """, command =>
            {
                command.Parameters.AddWithValue("director", directorId);
                command.Parameters.AddWithValue("tenant", tenantId);
                command.Parameters.AddWithValue("request", requestId);
            }));

        Assert.Equal(0L, await ScalarLongAsync(
            db.RegistryAdmin,
            "SELECT count(*) FROM director.licenses WHERE director_id = @director_id",
            command => command.Parameters.AddWithValue("director_id", directorId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ApproveJoinWithoutExistingProfileConflictsAndStaysPending()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Orphan Join Director");
        Guid ownerId = Guid.NewGuid();
        string code = UniqueCode("ORPHAN");
        await using SchoolRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestId = await CreateRequestAsync(host, directorId, "JoinExisting", code);

        using HttpResponseMessage approved = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "Approve", string.Empty), ownerCookie: true));
        Assert.Equal(HttpStatusCode.Conflict, approved.StatusCode);
        JsonElement body = await ReadJsonAsync(approved);
        Assert.Equal("existing_school_not_found", body.GetProperty("error").GetString());
        Assert.Empty(host.Stub.Calls);

        Assert.Equal("Pending:1", await ScalarTextAsync(
            db.RegistryAdmin,
            "SELECT status || ':' || revision FROM director.school_requests WHERE id = @id",
            command => command.Parameters.AddWithValue("id", requestId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task CompetingApprovalsOnlyFirstApprovalReservesTheNormalizedCode()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorA = await InsertDirectorAsync(db.RegistryAdmin, "Compete A");
        Guid directorB = await InsertDirectorAsync(db.RegistryAdmin, "Compete B");
        Guid ownerId = Guid.NewGuid();
        string code = UniqueCode("COMPETE");
        await using SchoolRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid first = await CreateRequestAsync(host, directorA, "NewSchool", code);
        Guid second = await CreateRequestAsync(host, directorB, "NewSchool", code);

        using HttpResponseMessage firstApproval = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{first}/decision", ownerId,
            DecisionJson(1, "Approve", string.Empty), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, firstApproval.StatusCode);

        using HttpResponseMessage secondApproval = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{second}/decision", ownerId,
            DecisionJson(1, "Approve", string.Empty), ownerCookie: true));
        Assert.Equal(HttpStatusCode.Conflict, secondApproval.StatusCode);
        JsonElement body = await ReadJsonAsync(secondApproval);
        Assert.Equal("competing_request_reserved", body.GetProperty("error").GetString());
        Assert.Single(host.Stub.Calls);

        Assert.Equal("Pending:1", await ScalarTextAsync(
            db.RegistryAdmin,
            "SELECT status || ':' || revision FROM director.school_requests WHERE id = @id",
            command => command.Parameters.AddWithValue("id", second)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ConcurrentCompetingApprovalsExactlyOneWins()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorA = await InsertDirectorAsync(db.RegistryAdmin, "Race A");
        Guid directorB = await InsertDirectorAsync(db.RegistryAdmin, "Race B");
        Guid ownerId = Guid.NewGuid();
        string code = UniqueCode("CONCUR");
        await using SchoolRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid first = await CreateRequestAsync(host, directorA, "NewSchool", code);
        Guid second = await CreateRequestAsync(host, directorB, "NewSchool", code);
        string firstBody = DecisionJson(1, "Approve", string.Empty);
        string secondBody = DecisionJson(1, "Approve", string.Empty);

        Task<HttpResponseMessage> firstTask = host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{first}/decision", ownerId,
            firstBody, ownerCookie: true));
        Task<HttpResponseMessage> secondTask = host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{second}/decision", ownerId,
            secondBody, ownerCookie: true));
        HttpResponseMessage[] responses = await Task.WhenAll(firstTask, secondTask);

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        foreach (HttpResponseMessage response in responses)
        {
            response.Dispose();
        }

        Assert.Equal(1L, await ScalarLongAsync(
            db.RegistryAdmin,
            "SELECT count(*) FROM director.school_requests WHERE school_code = @code AND status = 'Approved'",
            command => command.Parameters.AddWithValue("code", code)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ProofFailureAndStaleRevisionLeaveRequestUntouched()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Proof Director");
        Guid ownerId = Guid.NewGuid();
        string code = UniqueCode("PROOF");
        await using SchoolRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestId = await CreateRequestAsync(host, directorId, "NewSchool", code);

        host.Stub.ConsumeResult = false;
        using HttpResponseMessage proofFailed = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "Approve", string.Empty), ownerCookie: true));
        Assert.Equal(HttpStatusCode.Unauthorized, proofFailed.StatusCode);
        Assert.Single(host.Stub.Calls);

        host.Stub.ConsumeResult = true;
        using HttpResponseMessage stale = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{requestId}/decision", ownerId,
            DecisionJson(99, "Approve", string.Empty), ownerCookie: true));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Single(host.Stub.Calls);

        Assert.Equal("Pending:1", await ScalarTextAsync(
            db.RegistryAdmin,
            "SELECT status || ':' || revision FROM director.school_requests WHERE id = @id",
            command => command.Parameters.AddWithValue("id", requestId)));

        using HttpResponseMessage approved = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/school-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "Approve", string.Empty), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
    }

    // ---------------------------------------------------------------- helpers

    private static async Task<SchoolRequestTestHost> StartDbHostAsync(string registryAdminConnectionString)
    {
        var source = NpgsqlDataSource.Create(registryAdminConnectionString);
        var database = new DirectorDatabase(source, source, source, source);
        return await SchoolRequestTestHost.StartAsync(database, new StubOwnerSessions(), source);
    }

    private static async Task<Guid> CreateRequestAsync(
        SchoolRequestTestHost host, Guid directorId, string kind, string schoolCode)
    {
        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/school-requests", directorId,
            CreateJson(kind, schoolCode, PrimaireCycles)));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        JsonElement body = await ReadJsonAsync(response);
        return body.GetProperty("id").GetGuid();
    }

    private static string CreateJson(string kind, string schoolCode, string[] cycles) =>
        JsonSerializer.Serialize(new
        {
            kind,
            schoolCode,
            schoolName = "Synthetic School",
            academy = "Synthetic Academy",
            directorate = "Synthetic Directorate",
            commune = "Synthetic Commune",
            cycles,
        }, WebJson);

    private static string DecisionJson(long revision, string action, string? message)
    {
        string payload = JsonSerializer.Serialize(new { message }, WebJson);
        return JsonSerializer.Serialize(new
        {
            revision,
            challengeId = Guid.NewGuid(),
            proof = "synthetic-proof",
            action,
            payload,
        }, WebJson);
    }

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
        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static string UniqueCode(string prefix) =>
        prefix + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private static async Task EnsureSchemaAsync(string adminConnectionString)
    {
        string coreSql = ReadDirectorLicensingFile(Path.Combine("Schema", "00-core.sql"));
        string unitSql = ReadDirectorLicensingFile(Path.Combine("SchoolRequests", "SchoolRequests.sql"));
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = coreSql + "\n" + unitSql;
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

    private static async Task<Guid> InsertDirectorAsync(
        string adminConnectionString, string fullName)
    {
        Guid directorId = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO director.accounts (id, full_name, contact, verified_at, password_hash, status)
            VALUES (@id, @full_name, @contact, @verified_at, 'synthetic-hash', 'Active')
            """;
        command.Parameters.AddWithValue("id", directorId);
        command.Parameters.AddWithValue("full_name", fullName);
        command.Parameters.AddWithValue("contact", $"director-{directorId:N}@synthetic.test");
        command.Parameters.Add(new NpgsqlParameter("verified_at", NpgsqlDbType.TimestampTz) { Value = Now });
        await command.ExecuteNonQueryAsync();
        return directorId;
    }

    private static async Task InsertSchoolProfileAsync(
        string adminConnectionString, Guid tenantId, string normalizedCode)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO director.school_profiles
                (tenant_id, school_code, school_name, academy, directorate, commune, cycles)
            VALUES
                (@tenant_id, @school_code, 'Synthetic School', 'Synthetic Academy',
                 'Synthetic Directorate', 'Synthetic Commune', ARRAY['Primaire']::text[])
            """;
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("school_code", normalizedCode);
        await command.ExecuteNonQueryAsync();
    }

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

    private sealed class StubOwnerSessions : IOwnerSessions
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

        internal List<ConsumeCall> Calls { get; } = [];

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

    private sealed class SchoolRequestTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly NpgsqlDataSource? _ownedSource;

        private SchoolRequestTestHost(WebApplication app, HttpClient client, StubOwnerSessions stub, NpgsqlDataSource? ownedSource)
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

        internal static async Task<SchoolRequestTestHost> StartUnusedAsync()
        {
            string connectionString = new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1",
                Port = 5432,
                Database = "unused_school_requests",
                Username = "synthetic_app",
                Password = "synthetic-test-password",
            }.ConnectionString;
            var source = NpgsqlDataSource.Create(connectionString);
            var database = new DirectorDatabase(source, source, source, source);
            return await StartAsync(database, new StubOwnerSessions(), source);
        }

        internal static async Task<SchoolRequestTestHost> StartAsync(
            DirectorDatabase database, StubOwnerSessions stub, NpgsqlDataSource? ownedSource = null)
        {
            var builder = CompositionTestHost.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Environment.EnvironmentName = "Testing";
            builder.Services.AddSingleton<TimeProvider>(new FixedTimeProvider(Now));
            builder.Services.AddSingleton(database);
            builder.Services.AddSingleton<IOwnerSessions>(stub);
            var module = new SchoolRequestModule();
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
            return new SchoolRequestTestHost(app, app.GetTestClient(), stub, ownedSource);
        }
    }
}
