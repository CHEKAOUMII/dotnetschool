using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
/// Stage 09 (P09, cases V05/V06/V12/V13/V23/V26/V27) subscription-request
/// slice: director create with Idempotency-Key, owner queue list/detail and
/// proof-bound decisions. Pure validation/period tests and HTTP validation
/// tests run without PostgreSQL; persistence, approval ledger, replay and
/// concurrency tests run on the disposable PostgreSQL 19 fixture with
/// synthetic data only. Approval must write exactly one licence ledger entry
/// and one durable outbox row; a rejected/failed decision must change no
/// balance, and the director must never see the internal note or the
/// settlement reference.
/// </summary>
public sealed class DirectorLicenseSubscriptionRequestsTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private const string ActorHeader = "X-Test-Actor";
    private const string OwnerCookieValue = "synthetic-owner-token";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PaidEndsSoon = new(2027, 6, 15, 10, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------- pure rules

    [Fact]
    public void KindAliasesNormalizeToCanonicalValuesUnknownKindRejected()
    {
        Assert.True(SubscriptionRequestKinds.TryNormalize("Purchase", out string purchase));
        Assert.Equal(SubscriptionRequestKinds.Purchase, purchase);
        Assert.True(SubscriptionRequestKinds.TryNormalize("new-purchase", out string aliased));
        Assert.Equal(SubscriptionRequestKinds.Purchase, aliased);
        Assert.True(SubscriptionRequestKinds.TryNormalize(" Renewal ", out string renewal));
        Assert.Equal(SubscriptionRequestKinds.Renewal, renewal);
        Assert.True(SubscriptionRequestKinds.TryNormalize("renew", out string renewAlias));
        Assert.Equal(SubscriptionRequestKinds.Renewal, renewAlias);
        Assert.False(SubscriptionRequestKinds.TryNormalize("Grant", out _));
        Assert.False(SubscriptionRequestKinds.TryNormalize("Trial", out _));
        Assert.False(SubscriptionRequestKinds.TryNormalize(null, out _));
        Assert.False(SubscriptionRequestKinds.TryNormalize(" ", out _));
    }

    [Fact]
    public void DecisionPayloadParsesTrimmedFieldsAndTreatsBlankAsAbsent()
    {
        Assert.True(SubscriptionRequestValidation.TryParseDecisionPayload(
            "{\"message\":\"  activated  \",\"paymentRef\":\" PAY-1 \",\"internalNote\":\"checked\",\"licenseRevision\":3}",
            out SubscriptionRequestDecisionPayload? parsed, out _));
        Assert.Equal("activated", parsed!.Message);
        Assert.Equal("PAY-1", parsed.PaymentRef);
        Assert.Equal("checked", parsed.InternalNote);
        Assert.Equal(3L, parsed.LicenseRevision);

        Assert.True(SubscriptionRequestValidation.TryParseDecisionPayload(
            "{\"message\":\"  \",\"paymentRef\":null}", out SubscriptionRequestDecisionPayload? blank, out _));
        Assert.Null(blank!.Message);
        Assert.Null(blank.PaymentRef);
        Assert.Null(blank.InternalNote);
        Assert.Null(blank.LicenseRevision);

        Assert.True(SubscriptionRequestValidation.TryParseDecisionPayload(
            "{}", out SubscriptionRequestDecisionPayload? empty, out _));
        Assert.Null(empty!.Message);
        Assert.Null(empty.PaymentRef);
        Assert.Null(empty.InternalNote);
        Assert.Null(empty.LicenseRevision);
    }

    [Fact]
    public void DecisionPayloadRejectsMalformedUnknownDuplicateAndWronglyTypedInput()
    {
        AssertPayloadError("not-json", "payload");
        AssertPayloadError("[1,2]", "payload");
        AssertPayloadError("{\"unknown\":\"x\"}", "payload");
        AssertPayloadError("{\"message\":5}", "message");
        AssertPayloadError("{\"paymentRef\":true}", "paymentRef");
        AssertPayloadError("{\"licenseRevision\":-1}", "licenseRevision");
        AssertPayloadError("{\"licenseRevision\":\"0\"}", "licenseRevision");
        AssertPayloadError("{\"message\":\"a\",\"message\":\"b\"}", "message");
        AssertPayloadError("{\"paymentRef\":\"" + new string('p', 201) + "\"}", "paymentRef");
        AssertPayloadError("   ", "payload");
        AssertPayloadError(null, "payload");
    }

    [Fact]
    public void DecisionPayloadRequirementsApproveNeedsPaymentRefAndLicenseRevisionRejectAndNeedsInfoNeedMessage()
    {
        var bare = new SubscriptionRequestDecisionPayload(null, null, null);
        Assert.True(SubscriptionRequestValidation.TryValidatePayloadForAction(
            SubscriptionRequestActions.Approve,
            new SubscriptionRequestDecisionPayload(null, "PAY-1", null, 0), out _));
        Assert.False(SubscriptionRequestValidation.TryValidatePayloadForAction(
            SubscriptionRequestActions.Approve,
            new SubscriptionRequestDecisionPayload(null, "PAY-1", null, null), out string? approveRevisionError));
        Assert.Equal("licenseRevision", approveRevisionError);
        Assert.False(SubscriptionRequestValidation.TryValidatePayloadForAction(
            SubscriptionRequestActions.Approve, bare, out string? approveError));
        Assert.Equal("paymentRef", approveError);

        Assert.False(SubscriptionRequestValidation.TryValidatePayloadForAction(
            SubscriptionRequestActions.Reject, bare, out string? rejectError));
        Assert.Equal("message", rejectError);
        Assert.False(SubscriptionRequestValidation.TryValidatePayloadForAction(
            SubscriptionRequestActions.NeedsInfo, bare, out string? needsInfoError));
        Assert.Equal("message", needsInfoError);
        Assert.True(SubscriptionRequestValidation.TryValidatePayloadForAction(
            SubscriptionRequestActions.Reject,
            new SubscriptionRequestDecisionPayload("reason", null, null), out _));
    }

    [Fact]
    public void PaidPeriodEarlyRenewalStartsAtPaidEndExpiredTrialAndGrantStartNow()
    {
        static DateTimeOffset AddYear(DateTimeOffset start) => start.AddYears(1);

        Assert.True(SubscriptionRequestValidation.TryComputePaidPeriod(
            "Paid", PaidEndsSoon, Now, AddYear, out DateTimeOffset earlyStart, out DateTimeOffset earlyEnd));
        Assert.Equal(PaidEndsSoon, earlyStart);
        Assert.Equal(PaidEndsSoon.AddYears(1), earlyEnd);

        Assert.True(SubscriptionRequestValidation.TryComputePaidPeriod(
            "Paid", Now.AddDays(-1), Now, AddYear, out DateTimeOffset lateStart, out _));
        Assert.Equal(Now, lateStart);

        // The paid end itself is exclusive: at the exact end a new period starts now.
        Assert.True(SubscriptionRequestValidation.TryComputePaidPeriod(
            "Paid", Now, Now, AddYear, out DateTimeOffset boundaryStart, out _));
        Assert.Equal(Now, boundaryStart);

        Assert.True(SubscriptionRequestValidation.TryComputePaidPeriod(
            "Trial", Now.AddDays(10), Now, AddYear, out DateTimeOffset trialStart, out _));
        Assert.Equal(Now, trialStart);

        Assert.True(SubscriptionRequestValidation.TryComputePaidPeriod(
            "Grant", Now.AddDays(10), Now, AddYear, out DateTimeOffset grantStart, out _));
        Assert.Equal(Now, grantStart);

        Assert.True(SubscriptionRequestValidation.TryComputePaidPeriod(
            null, null, Now, AddYear, out DateTimeOffset freshStart, out DateTimeOffset freshEnd));
        Assert.Equal(Now, freshStart);
        Assert.Equal(Now.AddYears(1), freshEnd);

        Assert.False(SubscriptionRequestValidation.TryComputePaidPeriod(
            null, null, Now, start => start, out _, out _));
    }

    [Fact]
    public void FingerprintsAreStableForSameInputsAndChangeWithAnyInput()
    {
        Assert.Equal(
            SubscriptionRequestValidation.CreateFingerprint(SubscriptionRequestKinds.Purchase),
            SubscriptionRequestValidation.CreateFingerprint(SubscriptionRequestKinds.Purchase));
        Assert.NotEqual(
            SubscriptionRequestValidation.CreateFingerprint(SubscriptionRequestKinds.Purchase),
            SubscriptionRequestValidation.CreateFingerprint(SubscriptionRequestKinds.Renewal));

        string baseline = SubscriptionRequestValidation.DecisionFingerprint("Approve", 1, "{\"paymentRef\":\"P1\"}");
        Assert.Equal(baseline, SubscriptionRequestValidation.DecisionFingerprint("Approve", 1, "{\"paymentRef\":\"P1\"}"));
        Assert.NotEqual(baseline, SubscriptionRequestValidation.DecisionFingerprint("Approve", 1, "{\"paymentRef\":\"P2\"}"));
        Assert.NotEqual(baseline, SubscriptionRequestValidation.DecisionFingerprint("Reject", 1, "{\"paymentRef\":\"P1\"}"));
        Assert.NotEqual(baseline, SubscriptionRequestValidation.DecisionFingerprint("Approve", 2, "{\"paymentRef\":\"P1\"}"));
    }

    [Fact]
    public void OwnerListItemSerializesExactlyTheContractFields()
    {
        var item = new SubscriptionRequestOwnerListItemResponse(
            Guid.NewGuid(), Guid.NewGuid(), "Director Alpha", null, null,
            SubscriptionRequestKinds.Purchase, SubscriptionRequestStatuses.Pending, 1, Now);
        string json = JsonSerializer.Serialize(
            new SubscriptionRequestOwnerListResponse([item]), WebJson);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonProperty[] topLevel = document.RootElement.EnumerateObject().ToArray();
        Assert.Equal(["items"], topLevel.Select(p => p.Name).ToArray());
        JsonElement row = topLevel[0].Value.EnumerateArray().Single();
        Assert.Equal(
            ["id", "directorId", "fullName", "schoolName", "schoolCode", "kind", "status", "revision", "createdAt"],
            row.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("Director Alpha", row.GetProperty("fullName").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("schoolName").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("schoolCode").ValueKind);
    }

    [Fact]
    public void DirectorResponseNeverSerializesInternalNoteOrPaymentRef()
    {
        var detail = new SubscriptionRequestDirectorResponse(
            Guid.NewGuid(), SubscriptionRequestKinds.Purchase, SubscriptionRequestStatuses.Approved, 2,
            "activated", Now, Now.AddYears(1), Now, Now);
        string json = JsonSerializer.Serialize(detail, WebJson);
        Assert.DoesNotContain("internalNote", json, StringComparison.Ordinal);
        Assert.DoesNotContain("paymentRef", json, StringComparison.Ordinal);
        Assert.Contains("activated", json, StringComparison.Ordinal);
    }

    [Fact]
    public void UnitSqlCreatesSubscriptionRequestsTransitionLogAndUniquenessIndexes()
    {
        string sql = ReadDirectorLicensingFile(Path.Combine("SubscriptionRequests", "SubscriptionRequests.sql"));
        Assert.Contains("create table if not exists director.subscription_requests", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("create table if not exists director.subscription_request_events", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("subscription_requests_director_idempotency_idx", sql, StringComparison.Ordinal);
        Assert.Contains("subscription_requests_one_open_per_director_kind_idx", sql, StringComparison.Ordinal);
        Assert.Contains("'NeedsInfo', 'Approved', 'Rejected'", sql, StringComparison.Ordinal);
        Assert.Contains("decision_fingerprint", sql, StringComparison.Ordinal);
        Assert.Contains("decision_operation_id uuid null unique", sql, StringComparison.Ordinal);
    }

    // ------------------------------------------------- HTTP validation (no DB)

    [Fact]
    public async Task CreateWithoutIdempotencyKeyReturns422NamingTheField()
    {
        await using SubscriptionRequestTestHost host = await SubscriptionRequestTestHost.StartUnusedAsync();
        Guid directorId = Guid.NewGuid();

        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/subscription-requests", directorId,
            CreateJson("Purchase")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement body = await ReadJsonAsync(response);
        Assert.Equal("idempotencyKey", body.GetProperty("error").GetString());

        using HttpResponseMessage unknownKind = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/subscription-requests", directorId,
            CreateJson("Grant"), idempotencyKey: "key-1"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownKind.StatusCode);
        Assert.Equal("kind", (await ReadJsonAsync(unknownKind)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task DecisionValidationFailuresReturn422FieldNamesBeforeAnyProofUse()
    {
        await using SubscriptionRequestTestHost host = await SubscriptionRequestTestHost.StartUnusedAsync();
        Guid ownerId = Guid.NewGuid();
        Guid requestId = Guid.NewGuid();
        string path = $"/api/v1/platform/subscription-requests/{requestId}/decision";

        await AssertDecisionErrorAsync(host, ownerId, path,
            "{\"revision\":0,\"challengeId\":\"" + Guid.NewGuid() + "\",\"proof\":\"p\",\"action\":\"Approve\",\"payload\":\"{}\"}",
            "revision");
        await AssertDecisionErrorAsync(host, ownerId, path,
            "{\"revision\":1,\"proof\":\"p\",\"action\":\"Approve\",\"payload\":\"{}\"}",
            "challengeId");
        await AssertDecisionErrorAsync(host, ownerId, path,
            "{\"revision\":1,\"challengeId\":\"" + Guid.NewGuid() + "\",\"proof\":\" \",\"action\":\"Approve\",\"payload\":\"{}\"}",
            "proof");
        await AssertDecisionErrorAsync(host, ownerId, path,
            DecisionJson(1, "Delete", "{}"), "action");
        await AssertDecisionErrorAsync(host, ownerId, path,
            "{\"revision\":1,\"challengeId\":\"" + Guid.NewGuid() + "\",\"proof\":\"p\",\"action\":\"Approve\"}",
            "payload");
        await AssertDecisionErrorAsync(host, ownerId, path,
            DecisionJson(1, "Approve", "{"), "payload");
        await AssertDecisionErrorAsync(host, ownerId, path,
            DecisionJson(1, "Approve", "{}"), "paymentRef");
        await AssertDecisionErrorAsync(host, ownerId, path,
            DecisionJson(1, "Approve", PayloadJson("ok", "PAY-NO-REV", null)), "licenseRevision");
        await AssertDecisionErrorAsync(host, ownerId, path,
            DecisionJson(1, "Reject", "{}"), "message");
        await AssertDecisionErrorAsync(host, ownerId, path,
            DecisionJson(1, "NeedsInfo", PayloadJson(null, "PAY-1", null)), "message");

        Assert.Empty(host.Stub.Calls);
    }

    [Fact]
    public async Task OwnerListInvalidStatusOrKindReturns422()
    {
        await using SubscriptionRequestTestHost host = await SubscriptionRequestTestHost.StartUnusedAsync();
        Guid ownerId = Guid.NewGuid();

        using HttpResponseMessage badStatus = await host.Client.SendAsync(Request(
            HttpMethod.Get, "/api/v1/platform/subscription-requests?status=Bogus", ownerId));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badStatus.StatusCode);
        Assert.Equal("status", (await ReadJsonAsync(badStatus)).GetProperty("error").GetString());

        using HttpResponseMessage badKind = await host.Client.SendAsync(Request(
            HttpMethod.Get, "/api/v1/platform/subscription-requests?kind=Trial", ownerId));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badKind.StatusCode);
        Assert.Equal("kind", (await ReadJsonAsync(badKind)).GetProperty("error").GetString());
    }

    // ---------------------------------------------------- PostgreSQL 19 paths

    [MultiSchoolPostgreSqlFact]
    public async Task CreateThenReplaySameKeyReturnsSameRequestConflictsAreStableAndForeignReadIs404()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Replay Director");
        Guid otherDirectorId = await InsertDirectorAsync(db.RegistryAdmin, "Foreign Director");
        await using SubscriptionRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        using HttpResponseMessage created = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/subscription-requests", directorId,
            CreateJson("Purchase"), idempotencyKey: "create-key-1"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        JsonElement createdBody = await ReadJsonAsync(created);
        Guid requestId = createdBody.GetProperty("id").GetGuid();
        Assert.Equal(SubscriptionRequestStatuses.Pending, createdBody.GetProperty("status").GetString());
        Assert.Equal(1L, createdBody.GetProperty("revision").GetInt64());
        Assert.Equal(Now, createdBody.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, createdBody.GetProperty("message").ValueKind);
        Assert.Contains(requestId.ToString(), created.Headers.Location?.ToString(), StringComparison.Ordinal);

        using HttpResponseMessage replay = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/subscription-requests", directorId,
            CreateJson("Purchase"), idempotencyKey: "create-key-1"));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(requestId, (await ReadJsonAsync(replay)).GetProperty("id").GetGuid());

        using HttpResponseMessage foreign = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/director/subscription-requests/{requestId}", otherDirectorId));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        using HttpResponseMessage keyReuse = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/subscription-requests", directorId,
            CreateJson("Renewal"), idempotencyKey: "create-key-1"));
        Assert.Equal(HttpStatusCode.Conflict, keyReuse.StatusCode);
        Assert.Equal("idempotency_key_conflict",
            (await ReadJsonAsync(keyReuse)).GetProperty("error").GetString());

        using HttpResponseMessage secondOpen = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/subscription-requests", directorId,
            CreateJson("Purchase"), idempotencyKey: "create-key-2"));
        Assert.Equal(HttpStatusCode.Conflict, secondOpen.StatusCode);
        Assert.Equal("duplicate_open_request",
            (await ReadJsonAsync(secondOpen)).GetProperty("error").GetString());

        using HttpResponseMessage otherKind = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/subscription-requests", directorId,
            CreateJson("Renewal"), idempotencyKey: "create-key-3"));
        Assert.Equal(HttpStatusCode.Created, otherKind.StatusCode);
        Assert.NotEqual(requestId, (await ReadJsonAsync(otherKind)).GetProperty("id").GetGuid());

        Assert.Equal(2L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.subscription_requests WHERE director_id = @director_id
            """, command => command.Parameters.AddWithValue("director_id", directorId)));
        Assert.Equal(2L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.events
            WHERE resource_id = @request_id OR resource_id IN
                (SELECT id FROM director.subscription_requests WHERE director_id = @director_id)
            """, command =>
            {
                command.Parameters.AddWithValue("request_id", requestId);
                command.Parameters.AddWithValue("director_id", directorId);
            }));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ApproveEarlyRenewalExtendsPaidBalanceOnceWritesLedgerOutboxEventsAndReplayReturnsStoredResult()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        string fullName = "Approve Director " + Guid.NewGuid().ToString("N")[..6];
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, fullName);
        Guid ownerId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        await InsertSchoolProfileAsync(db.RegistryAdmin, tenantId, "APPROVE-001");
        await InsertAssignmentAsync(db.RegistryAdmin, directorId, tenantId);
        Guid existingOperationId = Guid.NewGuid();
        await InsertLicenseAsync(db.RegistryAdmin, directorId, "Paid", Now.AddDays(-184), PaidEndsSoon, existingOperationId);
        await using SubscriptionRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestId = await CreateRequestAsync(host, directorId, "Renewal", "approve-key");

        using HttpResponseMessage previewDetail = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/platform/subscription-requests/{requestId}", ownerId));
        Assert.Equal(HttpStatusCode.OK, previewDetail.StatusCode);
        JsonElement previewBody = await ReadJsonAsync(previewDetail);
        Assert.Equal(1L, previewBody.GetProperty("currentLicenseRevision").GetInt64());
        Assert.Equal("Paid", previewBody.GetProperty("currentLicenseKind").GetString());
        Assert.Equal(PaidEndsSoon, previewBody.GetProperty("currentLicenseEndsAt").GetDateTimeOffset());
        Assert.Equal(PaidEndsSoon, previewBody.GetProperty("expectedLicenseStartsAt").GetDateTimeOffset());
        Assert.Equal(DirectorCalendar.AddYear(PaidEndsSoon), previewBody.GetProperty("expectedLicenseEndsAt").GetDateTimeOffset());

        string payload = PayloadJson("activated", "PAY-09-APPROVE", "receipt checked by owner", licenseRevision: 1);
        Guid challengeId = Guid.NewGuid();

        using HttpResponseMessage decided = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "Approve", payload, challengeId), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
        JsonElement decidedBody = await ReadJsonAsync(decided);
        Guid operationId = decidedBody.GetProperty("operationId").GetGuid();
        Assert.Equal(SubscriptionRequestStatuses.Approved, decidedBody.GetProperty("status").GetString());
        Assert.Equal(2L, decidedBody.GetProperty("revision").GetInt64());
        Assert.False(decidedBody.GetProperty("alreadyApplied").GetBoolean());
        Assert.Equal(PaidEndsSoon, decidedBody.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(DirectorCalendar.AddYear(PaidEndsSoon), decidedBody.GetProperty("endsAt").GetDateTimeOffset());
        DateTimeOffset expectedEndsAt = DirectorCalendar.AddYear(PaidEndsSoon);

        SubscriptionRequestTestHost.StubOwnerSessions.ConsumeCall call = Assert.Single(host.Stub.Calls);
        Assert.Equal(ownerId, call.OwnerId);
        Assert.Equal(OwnerCookieValue, call.SessionToken);
        Assert.Equal(challengeId, call.ChallengeId);
        Assert.Equal("synthetic-proof", call.Proof);
        Assert.Equal("subscription-requests", call.Resource);
        Assert.Equal(requestId, call.ResourceId);
        Assert.Equal(1L, call.Revision);
        Assert.Equal("Approve", call.Action);
        Assert.Equal(payload, call.Payload);

        // Owner queue row: exactly the contract fields with the school snapshot.
        using HttpResponseMessage list = await host.Client.SendAsync(Request(
            HttpMethod.Get,
            "/api/v1/platform/subscription-requests?search=" + Uri.EscapeDataString(fullName), ownerId));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        JsonElement item = (await ReadJsonAsync(list)).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(
            ["id", "directorId", "fullName", "schoolName", "schoolCode", "kind", "status", "revision", "createdAt"],
            item.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(requestId, item.GetProperty("id").GetGuid());
        Assert.Equal(directorId, item.GetProperty("directorId").GetGuid());
        Assert.Equal(fullName, item.GetProperty("fullName").GetString());
        Assert.Equal("Synthetic School", item.GetProperty("schoolName").GetString());
        Assert.Equal("APPROVE-001", item.GetProperty("schoolCode").GetString());
        Assert.Equal("Renewal", item.GetProperty("kind").GetString());
        Assert.Equal("Approved", item.GetProperty("status").GetString());
        Assert.Equal(2L, item.GetProperty("revision").GetInt64());
        Assert.Equal(Now, item.GetProperty("createdAt").GetDateTimeOffset());

        using HttpResponseMessage detail = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/platform/subscription-requests/{requestId}", ownerId));
        JsonElement detailBody = await ReadJsonAsync(detail);
        Assert.Equal("activated", detailBody.GetProperty("message").GetString());
        Assert.Equal("PAY-09-APPROVE", detailBody.GetProperty("paymentRef").GetString());
        Assert.Equal("receipt checked by owner", detailBody.GetProperty("internalNote").GetString());
        Assert.Equal(operationId, detailBody.GetProperty("decisionOperationId").GetGuid());
        Assert.Equal(ownerId, detailBody.GetProperty("decidedBy").GetGuid());

        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.licenses
            WHERE director_id = @director_id AND kind = 'Paid' AND revision = 2
              AND operation_id = @operation_id AND starts_at = @starts_at AND ends_at = @ends_at
            """, command =>
            {
                command.Parameters.AddWithValue("director_id", directorId);
                command.Parameters.AddWithValue("operation_id", operationId);
                // The active window must still cover today after an early renewal.
                command.Parameters.Add(new NpgsqlParameter("starts_at", NpgsqlDbType.TimestampTz) { Value = Now.AddDays(-184) });
                command.Parameters.Add(new NpgsqlParameter("ends_at", NpgsqlDbType.TimestampTz) { Value = expectedEndsAt });
            }));
        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.license_ledger
            WHERE operation_id = @operation_id AND director_id = @director_id
              AND request_id = @request_id AND kind = 'Paid' AND payment_ref = 'PAY-09-APPROVE'
              AND starts_at = @renewal_start
            """, command =>
            {
                command.Parameters.AddWithValue("renewal_start", PaidEndsSoon);
                command.Parameters.AddWithValue("operation_id", operationId);
                command.Parameters.AddWithValue("director_id", directorId);
                command.Parameters.AddWithValue("request_id", requestId);
            }));
        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.outbox
            WHERE recipient_id = @director_id AND kind = 'SubscriptionRequestApproved'
              AND delivered_at IS NULL AND dedup_key = @dedup_key
            """, command =>
            {
                command.Parameters.AddWithValue("director_id", directorId);
                command.Parameters.AddWithValue("dedup_key", $"subscription-request-decision:{operationId:D}");
            }));
        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.events
            WHERE actor_id = @owner_id AND resource_id = @request_id AND kind = 'SubscriptionRequestApproved'
            """, command =>
            {
                command.Parameters.AddWithValue("owner_id", ownerId);
                command.Parameters.AddWithValue("request_id", requestId);
            }));
        Assert.Equal(2L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.subscription_request_events WHERE request_id = @request_id
            """, command => command.Parameters.AddWithValue("request_id", requestId)));

        // Byte-identical retry: stored result, no second consume, no second entry.
        using HttpResponseMessage replayed = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "Approve", payload, challengeId), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, replayed.StatusCode);
        JsonElement replayedBody = await ReadJsonAsync(replayed);
        Assert.True(replayedBody.GetProperty("alreadyApplied").GetBoolean());
        Assert.Equal(operationId, replayedBody.GetProperty("operationId").GetGuid());
        Assert.Single(host.Stub.Calls);
        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.license_ledger WHERE request_id = @request_id
            """, command => command.Parameters.AddWithValue("request_id", requestId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ApproveWithoutBalanceStartsNowAndDuplicatePaymentRefConflictsWithoutConsumingProof()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorA = await InsertDirectorAsync(db.RegistryAdmin, "Payer A");
        Guid directorB = await InsertDirectorAsync(db.RegistryAdmin, "Payer B");
        Guid ownerId = Guid.NewGuid();
        await using SubscriptionRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestA = await CreateRequestAsync(host, directorA, "Purchase", "pay-key-a");
        Guid requestB = await CreateRequestAsync(host, directorB, "Purchase", "pay-key-b");
        string payload = PayloadJson("activated", "PAY-DUP-1", null, licenseRevision: 0);

        using HttpResponseMessage approvedA = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{requestA}/decision", ownerId,
            DecisionJson(1, "Approve", payload), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, approvedA.StatusCode);
        JsonElement approvedBody = await ReadJsonAsync(approvedA);
        Assert.Equal(Now, approvedBody.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(DirectorCalendar.AddYear(Now), approvedBody.GetProperty("endsAt").GetDateTimeOffset());

        using HttpResponseMessage approvedB = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{requestB}/decision", ownerId,
            DecisionJson(1, "Approve", payload), ownerCookie: true));
        Assert.Equal(HttpStatusCode.Conflict, approvedB.StatusCode);
        Assert.Equal("payment_ref_already_used",
            (await ReadJsonAsync(approvedB)).GetProperty("error").GetString());
        Assert.Single(host.Stub.Calls);

        Assert.Equal("Pending:1", await ScalarTextAsync(db.RegistryAdmin, """
            SELECT status || ':' || revision FROM director.subscription_requests WHERE id = @request_id
            """, command => command.Parameters.AddWithValue("request_id", requestB)));
        Assert.Equal(0L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.licenses WHERE director_id = @director_id
            """, command => command.Parameters.AddWithValue("director_id", directorB)));
        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.license_ledger WHERE payment_ref = 'PAY-DUP-1'
            """));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task RejectKeepsPaidBalanceAndDirectorSeesOnlyTheAnnouncedMessage()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Reject Director");
        Guid ownerId = Guid.NewGuid();
        Guid existingOperationId = Guid.NewGuid();
        await InsertLicenseAsync(db.RegistryAdmin, directorId, "Paid", Now.AddDays(-30), PaidEndsSoon, existingOperationId);
        await using SubscriptionRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestId = await CreateRequestAsync(host, directorId, "Renewal", "reject-key");
        string payload = PayloadJson("payment was not received", "PAY-REJECTED-1", "owner-only remark");
        using HttpResponseMessage rejected = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "Reject", payload), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        JsonElement rejectedBody = await ReadJsonAsync(rejected);
        Assert.Equal(SubscriptionRequestStatuses.Rejected, rejectedBody.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, rejectedBody.GetProperty("startsAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, rejectedBody.GetProperty("endsAt").ValueKind);

        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.licenses
            WHERE director_id = @director_id AND operation_id = @operation_id AND revision = 1 AND ends_at = @ends_at
            """, command =>
            {
                command.Parameters.AddWithValue("director_id", directorId);
                command.Parameters.AddWithValue("operation_id", existingOperationId);
                command.Parameters.Add(new NpgsqlParameter("ends_at", NpgsqlDbType.TimestampTz) { Value = PaidEndsSoon });
            }));
        Assert.Equal(0L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.license_ledger WHERE request_id = @request_id
            """, command => command.Parameters.AddWithValue("request_id", requestId)));

        using HttpResponseMessage directorView = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/director/subscription-requests/{requestId}", directorId));
        string directorJson = await directorView.Content.ReadAsStringAsync();
        Assert.Contains("payment was not received", directorJson, StringComparison.Ordinal);
        Assert.DoesNotContain("owner-only remark", directorJson, StringComparison.Ordinal);
        Assert.DoesNotContain("PAY-REJECTED-1", directorJson, StringComparison.Ordinal);
        Assert.DoesNotContain("internalNote", directorJson, StringComparison.Ordinal);
        Assert.DoesNotContain("paymentRef", directorJson, StringComparison.Ordinal);

        using HttpResponseMessage ownerView = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/platform/subscription-requests/{requestId}", ownerId));
        JsonElement ownerBody = await ReadJsonAsync(ownerView);
        Assert.Equal("PAY-REJECTED-1", ownerBody.GetProperty("paymentRef").GetString());
        Assert.Equal("owner-only remark", ownerBody.GetProperty("internalNote").GetString());

        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.outbox
            WHERE recipient_id = @director_id AND kind = 'SubscriptionRequestRejected' AND delivered_at IS NULL
            """, command => command.Parameters.AddWithValue("director_id", directorId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task NeedsInfoResubmitThenApproveFullLifecycleOldDecisionReplayStillReturnsItsStoredResult()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Lifecycle Director");
        Guid ownerId = Guid.NewGuid();
        await using SubscriptionRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestId = await CreateRequestAsync(host, directorId, "Purchase", "lifecycle-key");
        string needsInfoPayload = PayloadJson("send the settlement proof", null, "waiting on ");
        Guid needsInfoChallenge = Guid.NewGuid();
        using HttpResponseMessage needsInfo = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "NeedsInfo", needsInfoPayload, needsInfoChallenge), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, needsInfo.StatusCode);
        JsonElement needsInfoBody = await ReadJsonAsync(needsInfo);
        Assert.Equal(SubscriptionRequestStatuses.NeedsInfo, needsInfoBody.GetProperty("status").GetString());
        Assert.Equal(2L, needsInfoBody.GetProperty("revision").GetInt64());
        Assert.Single(host.Stub.Calls);

        // While NeedsInfo awaits the director, no new owner decision may land.
        string earlyApprovePayload = PayloadJson(null, "PAY-LATE", null, licenseRevision: 0);
        using HttpResponseMessage early = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{requestId}/decision", ownerId,
            DecisionJson(2, "Approve", earlyApprovePayload), ownerCookie: true));
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("stale_revision_or_state", (await ReadJsonAsync(early)).GetProperty("error").GetString());

        using HttpResponseMessage resubmitted = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/director/subscription-requests/{requestId}/resubmit", directorId,
            JsonSerializer.Serialize(new { revision = 2L }, WebJson)));
        Assert.Equal(HttpStatusCode.OK, resubmitted.StatusCode);
        JsonElement resubmittedBody = await ReadJsonAsync(resubmitted);
        Assert.Equal(SubscriptionRequestStatuses.Pending, resubmittedBody.GetProperty("status").GetString());
        Assert.Equal(3L, resubmittedBody.GetProperty("revision").GetInt64());
        Assert.Equal(JsonValueKind.Null, resubmittedBody.GetProperty("message").ValueKind);

        // Retrying the landed NeedsInfo decision returns its stored result
        // without consuming a proof again or touching the reopened request.
        using HttpResponseMessage replayedNeedsInfo = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "NeedsInfo", needsInfoPayload, needsInfoChallenge), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, replayedNeedsInfo.StatusCode);
        JsonElement replayedBody = await ReadJsonAsync(replayedNeedsInfo);
        Assert.True(replayedBody.GetProperty("alreadyApplied").GetBoolean());
        Assert.Equal(SubscriptionRequestStatuses.NeedsInfo, replayedBody.GetProperty("status").GetString());
        Assert.Equal(2L, replayedBody.GetProperty("revision").GetInt64());
        Assert.Single(host.Stub.Calls);

        using HttpResponseMessage approved = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{requestId}/decision", ownerId,
            DecisionJson(3, "Approve", PayloadJson("activated", "PAY-LATE", null, licenseRevision: 0)), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        JsonElement approvedBody = await ReadJsonAsync(approved);
        Assert.Equal(SubscriptionRequestStatuses.Approved, approvedBody.GetProperty("status").GetString());
        Assert.Equal(4L, approvedBody.GetProperty("revision").GetInt64());
        Assert.Equal(Now, approvedBody.GetProperty("startsAt").GetDateTimeOffset());

        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.license_ledger WHERE request_id = @request_id AND payment_ref = 'PAY-LATE'
            """, command => command.Parameters.AddWithValue("request_id", requestId)));
        // Submitted, NeedsInfo, Resubmitted and Approved each produce a durable event.
        Assert.Equal(4L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.subscription_request_events WHERE request_id = @request_id
            """, command => command.Parameters.AddWithValue("request_id", requestId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ProofFailureChangesNoStatusBalanceLedgerOrOutbox()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Proof Director");
        Guid ownerId = Guid.NewGuid();
        var stub = new SubscriptionRequestTestHost.StubOwnerSessions { ConsumeResult = false };
        await using SubscriptionRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin, stub);

        Guid requestId = await CreateRequestAsync(host, directorId, "Purchase", "proof-key");
        using HttpResponseMessage refused = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "Approve", PayloadJson("activated", "PAY-REFUSED-1", null, licenseRevision: 0)), ownerCookie: true));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Single(host.Stub.Calls);

        Assert.Equal("Pending:1", await ScalarTextAsync(db.RegistryAdmin, """
            SELECT status || ':' || revision FROM director.subscription_requests WHERE id = @request_id
            """, command => command.Parameters.AddWithValue("request_id", requestId)));
        Assert.Equal(0L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.licenses WHERE director_id = @director_id
            """, command => command.Parameters.AddWithValue("director_id", directorId)));
        Assert.Equal(0L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.license_ledger WHERE request_id = @request_id
            """, command => command.Parameters.AddWithValue("request_id", requestId)));
        Assert.Equal(0L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.outbox WHERE recipient_id = @director_id
            """, command => command.Parameters.AddWithValue("director_id", directorId)));
        Assert.Equal(0L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.events WHERE resource_id = @request_id AND kind <> 'SubscriptionRequestCreated'
            """, command => command.Parameters.AddWithValue("request_id", requestId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ConcurrentDecisionsExactlyOneLandsAndLoserConflicts()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Concurrent Director");
        Guid ownerId = Guid.NewGuid();
        await using SubscriptionRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestId = await CreateRequestAsync(host, directorId, "Purchase", "race-key");
        string approveBody = DecisionJson(1, "Approve", PayloadJson("activated", "PAY-RACE-1", null, licenseRevision: 0));
        string rejectBody = DecisionJson(1, "Reject", PayloadJson("not settled", null, null));
        string path = $"/api/v1/platform/subscription-requests/{requestId}/decision";

        Task<HttpResponseMessage> approveTask = host.Client.SendAsync(Request(
            HttpMethod.Post, path, ownerId, approveBody, ownerCookie: true));
        Task<HttpResponseMessage> rejectTask = host.Client.SendAsync(Request(
            HttpMethod.Post, path, ownerId, rejectBody, ownerCookie: true));
        HttpResponseMessage[] responses = await Task.WhenAll(approveTask, rejectTask);

        int okCount = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        int conflictCount = responses.Count(r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(1, okCount);
        Assert.Equal(1, conflictCount);

        string finalStatus = await ScalarTextAsync(db.RegistryAdmin, """
            SELECT status FROM director.subscription_requests WHERE id = @request_id
            """, command => command.Parameters.AddWithValue("request_id", requestId));
        long ledgerCount = await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.license_ledger WHERE request_id = @request_id
            """, command => command.Parameters.AddWithValue("request_id", requestId));
        Assert.Equal(finalStatus == SubscriptionRequestStatuses.Approved ? 1L : 0L, ledgerCount);
        Assert.Equal(1L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.outbox
            WHERE recipient_id = @director_id AND dedup_key LIKE 'subscription-request-decision:%'
            """, command => command.Parameters.AddWithValue("director_id", directorId)));
        foreach (HttpResponseMessage response in responses)
        {
            response.Dispose();
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task DecisionOnMissingRequestReturns404AndOwnerListShowsNullSchoolWhenNoneAssigned()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        string fullName = "No School Director " + Guid.NewGuid().ToString("N")[..6];
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, fullName);
        Guid ownerId = Guid.NewGuid();
        await using SubscriptionRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        using HttpResponseMessage missing = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{Guid.NewGuid()}/decision", ownerId,
            DecisionJson(1, "Reject", PayloadJson("no such request", null, null)), ownerCookie: true));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Empty(host.Stub.Calls);

        Guid requestId = await CreateRequestAsync(host, directorId, "Purchase", "noschool-key");
        using HttpResponseMessage list = await host.Client.SendAsync(Request(
            HttpMethod.Get,
            "/api/v1/platform/subscription-requests?search=" + Uri.EscapeDataString(fullName), ownerId));
        JsonElement item = (await ReadJsonAsync(list)).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(requestId, item.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("schoolName").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("schoolCode").ValueKind);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V13ApproveWithStaleLicenseRevisionConflictsWithoutConsumingProofOrMutatingLicense()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Stale Rev Director");
        Guid ownerId = Guid.NewGuid();
        DateTimeOffset rev1End = PaidEndsSoon;
        await InsertLicenseAsync(db.RegistryAdmin, directorId, "Paid", Now.AddDays(-180), rev1End, Guid.NewGuid());
        await using SubscriptionRequestTestHost host = await StartDbHostAsync(db.RegistryAdmin);

        Guid requestId = await CreateRequestAsync(host, directorId, "Renewal", "stale-rev-key");

        // Owner sees revision 1 in detail preview.
        using HttpResponseMessage beforeDetail = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/platform/subscription-requests/{requestId}", ownerId));
        Assert.Equal(HttpStatusCode.OK, beforeDetail.StatusCode);
        JsonElement beforeBody = await ReadJsonAsync(beforeDetail);
        Assert.Equal(1L, beforeBody.GetProperty("currentLicenseRevision").GetInt64());
        Assert.Equal(rev1End, beforeBody.GetProperty("expectedLicenseStartsAt").GetDateTimeOffset());
        Assert.Equal(DirectorCalendar.AddYear(rev1End), beforeBody.GetProperty("expectedLicenseEndsAt").GetDateTimeOffset());

        // Concurrently, the director's licence is bumped to revision 2 (e.g. another approved grant/renewal).
        DateTimeOffset rev2End = DirectorCalendar.AddYear(rev1End);
        await using (var conn = new NpgsqlConnection(db.RegistryAdmin))
        {
            await conn.OpenAsync();
            await using var bump = conn.CreateCommand();
            bump.CommandText = """
                UPDATE director.licenses
                SET revision = 2,
                    ends_at = @ends_at,
                    operation_id = @op
                WHERE director_id = @director_id
                """;
            bump.Parameters.Add(new NpgsqlParameter("ends_at", NpgsqlDbType.TimestampTz) { Value = rev2End });
            bump.Parameters.AddWithValue("op", Guid.NewGuid());
            bump.Parameters.AddWithValue("director_id", directorId);
            await bump.ExecuteNonQueryAsync();
        }

        // Submitting Approve bound to stale licenseRevision=1 MUST conflict (409 license_revision_changed)
        // WITHOUT consuming the owner proof or writing a decision/ledger/outbox row.
        using HttpResponseMessage staleResponse = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "Approve", PayloadJson("approved", "PAY-STALE-1", null, licenseRevision: 1)),
            ownerCookie: true));
        Assert.Equal(HttpStatusCode.Conflict, staleResponse.StatusCode);
        Assert.Equal("license_revision_changed", (await ReadJsonAsync(staleResponse)).GetProperty("error").GetString());
        Assert.Empty(host.Stub.Calls);

        Assert.Equal("Pending:1", await ScalarTextAsync(db.RegistryAdmin, """
            SELECT status || ':' || revision FROM director.subscription_requests WHERE id = @request_id
            """, command => command.Parameters.AddWithValue("request_id", requestId)));
        Assert.Equal(0L, await ScalarLongAsync(db.RegistryAdmin, """
            SELECT count(*) FROM director.license_ledger WHERE request_id = @request_id
            """, command => command.Parameters.AddWithValue("request_id", requestId)));

        // Re-fetching detail surfaces currentLicenseRevision=2 and updated expected preview dates; approving succeeds.
        using HttpResponseMessage afterDetail = await host.Client.SendAsync(Request(
            HttpMethod.Get, $"/api/v1/platform/subscription-requests/{requestId}", ownerId));
        JsonElement afterBody = await ReadJsonAsync(afterDetail);
        Assert.Equal(2L, afterBody.GetProperty("currentLicenseRevision").GetInt64());
        Assert.Equal(rev2End, afterBody.GetProperty("expectedLicenseStartsAt").GetDateTimeOffset());
        Assert.Equal(DirectorCalendar.AddYear(rev2End), afterBody.GetProperty("expectedLicenseEndsAt").GetDateTimeOffset());

        using HttpResponseMessage okResponse = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/subscription-requests/{requestId}/decision", ownerId,
            DecisionJson(1, "Approve", PayloadJson("approved", "PAY-STALE-1", null, licenseRevision: 2)),
            ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, okResponse.StatusCode);
        JsonElement okBody = await ReadJsonAsync(okResponse);
        Assert.Equal(rev2End, okBody.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(DirectorCalendar.AddYear(rev2End), okBody.GetProperty("endsAt").GetDateTimeOffset());
        Assert.Single(host.Stub.Calls);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V13RealOwnerChallengeProofRejectsTamperedOrStaleLicenseRevision()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using (var conn = new NpgsqlConnection(db.RegistryAdmin))
        {
            await conn.OpenAsync();
            string sql = ReadDirectorLicensingFile(Path.Combine("Schema", "00-core.sql")) + "\n"
                + ReadDirectorLicensingFile(Path.Combine("OwnerAuth", "OwnerAuth.sql")) + "\n"
                + ReadDirectorLicensingFile(Path.Combine("SubscriptionRequests", "SubscriptionRequests.sql"));
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }

        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Real Challenge Director");
        await InsertLicenseAsync(db.RegistryAdmin, directorId, "Paid", Now.AddDays(-180), PaidEndsSoon, Guid.NewGuid());

        Guid ownerId = Guid.NewGuid();
        byte[] totpKey = [11, 22, 33, 44, 55, 66, 77, 88, 99, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30];
        const string password = "synthetic-owner-password-v13";
        string ownerContact = "owner-" + ownerId.ToString("N")[..8] + "@synthetic.test";
        await using (var conn = new NpgsqlConnection(db.RegistryAdmin))
        {
            await conn.OpenAsync();
            await using var insertOwner = conn.CreateCommand();
            insertOwner.CommandText = """
                INSERT INTO director.owner_accounts (id, contact, password_hash, totp_secret_base32, status)
                VALUES (@id, @contact, @password_hash, @totp_secret_base32, 'Active')
                """;
            insertOwner.Parameters.AddWithValue("id", ownerId);
            insertOwner.Parameters.AddWithValue("contact", ownerContact);
            insertOwner.Parameters.AddWithValue("password_hash", OwnerAuthCrypto.HashPassword(password));
            insertOwner.Parameters.AddWithValue("totp_secret_base32", DirectorLicenseOwnerAuthTests.EncodeBase32(totpKey));
            await insertOwner.ExecuteNonQueryAsync();
        }

        await using var dataSource = NpgsqlDataSource.Create(db.RegistryAdmin);
        var database = new DirectorDatabase(dataSource, dataSource, dataSource, dataSource);
        var builder = CompositionTestHost.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Testing";
        builder.Services.AddSingleton<TimeProvider>(new FixedTimeProvider(Now));
        builder.Services.AddSingleton(database);
        var ownerAuthModule = new OwnerAuthDirectorModule();
        var subReqModule = new SubscriptionRequestsModule();
        ownerAuthModule.Register(builder.Services, builder.Configuration);
        subReqModule.Register(builder.Services, builder.Configuration);
        await using WebApplication app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api/v1/platform/subscription-requests"))
            {
                Guid? owner = await context.RequestServices.GetRequiredService<IOwnerSessions>()
                    .AuthenticateAsync(context, context.RequestAborted);
                if (owner is null)
                {
                    context.Response.StatusCode = 401;
                    return;
                }

                context.Items[typeof(DirectorActor)] = owner.Value;
            }
            else if (context.Request.Headers.TryGetValue(ActorHeader, out var values)
                && Guid.TryParse(values.ToString(), out Guid actorId))
            {
                context.Items[typeof(DirectorActor)] = actorId;
            }

            await next();
        });
        ownerAuthModule.Map(app);
        subReqModule.Map(app);
        await app.StartAsync();

        using HttpClient client = app.GetTestServer().CreateClient();
        client.BaseAddress = new Uri("https://localhost");

        string totpCode = DirectorLicenseOwnerAuthTests.ComputeTotpCode(totpKey, Now.ToUnixTimeSeconds() / 30);

        using HttpResponseMessage loginResp = await client.SendAsync(new HttpRequestMessage(
            HttpMethod.Post, "/api/v1/platform/owner/login")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { contact = ownerContact, password, code = totpCode }, WebJson),
                Encoding.UTF8, "application/json"),
        });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        JsonElement loginBody = await ReadJsonAsync(loginResp);
        string csrfToken = loginBody.GetProperty("csrfToken").GetString()!;
        string cookieHeader = string.Join("; ", loginResp.Headers.GetValues("Set-Cookie").Select(v => v.Split(';')[0]));

        HttpRequestMessage OwnerPost(string url, string json)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("Cookie", cookieHeader);
            req.Headers.Add("X-CSRF-Token", csrfToken);
            req.Headers.Add("Origin", "https://localhost");
            return req;
        }

        Guid requestId = await CreateRequestAsync(client, directorId, "Renewal", "real-v13-key");
        string boundPayload = PayloadJson("approved", "PAY-V13-1", null, licenseRevision: 1);

        // Issue a real step-up challenge bound to licenseRevision = 1.
        using HttpResponseMessage chResp = await client.SendAsync(OwnerPost(
            "/api/v1/platform/decision-challenges",
            JsonSerializer.Serialize(new
            {
                resource = "subscription-requests",
                resourceId = requestId,
                revision = 1L,
                action = "Approve",
                payload = boundPayload,
                code = DirectorLicenseOwnerAuthTests.ComputeTotpCode(totpKey, (Now.ToUnixTimeSeconds() / 30) + 1),
            }, WebJson)));
        Assert.Equal(HttpStatusCode.Created, chResp.StatusCode);
        JsonElement chBody = await ReadJsonAsync(chResp);
        Guid challengeId = chBody.GetProperty("challengeId").GetGuid();
        string proof = chBody.GetProperty("proof").GetString()!;

        // 1. A changed payment reference at the current revision must fail proof verification.
        string tamperedPayload = PayloadJson("approved", "PAY-V13-2", null, licenseRevision: 1);
        using HttpResponseMessage tamperedResp = await client.SendAsync(OwnerPost(
            $"/api/v1/platform/subscription-requests/{requestId}/decision",
            JsonSerializer.Serialize(new { revision = 1L, challengeId, proof, action = "Approve", payload = tamperedPayload }, WebJson)));
        Assert.Equal(HttpStatusCode.Unauthorized, tamperedResp.StatusCode);

        // 2. Bumping license revision in DB causes 409 license_revision_changed BEFORE proof consumption.
        await using (var conn = new NpgsqlConnection(db.RegistryAdmin))
        {
            await conn.OpenAsync();
            await using var bump = conn.CreateCommand();
            bump.CommandText = "UPDATE director.licenses SET revision = 2 WHERE director_id = @id";
            bump.Parameters.AddWithValue("id", directorId);
            await bump.ExecuteNonQueryAsync();
        }

        using HttpResponseMessage staleRevResp = await client.SendAsync(OwnerPost(
            $"/api/v1/platform/subscription-requests/{requestId}/decision",
            JsonSerializer.Serialize(new { revision = 1L, challengeId, proof, action = "Approve", payload = boundPayload }, WebJson)));
        Assert.Equal(HttpStatusCode.Conflict, staleRevResp.StatusCode);
        Assert.Equal("license_revision_changed", (await ReadJsonAsync(staleRevResp)).GetProperty("error").GetString());
        Assert.Equal(0L, await ScalarLongAsync(db.RegistryAdmin,
            "SELECT count(*) FROM director.owner_decision_challenges WHERE id = @id AND consumed_at IS NOT NULL",
            c => c.Parameters.AddWithValue("id", challengeId)));
    }

    // ---------------------------------------------------------------- helpers

    private static void AssertPayloadError(string? payload, string expectedField)
    {
        Assert.False(SubscriptionRequestValidation.TryParseDecisionPayload(
            payload, out _, out string? errorField));
        Assert.Equal(expectedField, errorField);
    }

    private static async Task AssertDecisionErrorAsync(
        SubscriptionRequestTestHost host, Guid ownerId, string path, string body, string expectedField)
    {
        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, path, ownerId, body, ownerCookie: true));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(expectedField, (await ReadJsonAsync(response)).GetProperty("error").GetString());
    }

    private static async Task<SubscriptionRequestTestHost> StartDbHostAsync(string registryAdminConnectionString) =>
        await StartDbHostAsync(registryAdminConnectionString, new SubscriptionRequestTestHost.StubOwnerSessions());

    private static async Task<SubscriptionRequestTestHost> StartDbHostAsync(
        string registryAdminConnectionString, SubscriptionRequestTestHost.StubOwnerSessions stub)
    {
        var source = NpgsqlDataSource.Create(registryAdminConnectionString);
        var database = new DirectorDatabase(source, source, source, source);
        return await SubscriptionRequestTestHost.StartAsync(database, stub, source);
    }

    private static Task<Guid> CreateRequestAsync(
        SubscriptionRequestTestHost host, Guid directorId, string kind, string idempotencyKey) =>
        CreateRequestAsync(host.Client, directorId, kind, idempotencyKey);

    private static async Task<Guid> CreateRequestAsync(
        HttpClient client, Guid directorId, string kind, string idempotencyKey)
    {
        using HttpResponseMessage response = await client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/subscription-requests", directorId,
            CreateJson(kind), idempotencyKey: idempotencyKey));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        JsonElement body = await ReadJsonAsync(response);
        return body.GetProperty("id").GetGuid();
    }

    private static string CreateJson(string kind) =>
        JsonSerializer.Serialize(new { kind }, WebJson);

    private static string PayloadJson(
        string? message, string? paymentRef, string? internalNote, long? licenseRevision = null)
    {
        var payload = new JsonObject();
        if (message is not null)
        {
            payload["message"] = message;
        }

        if (paymentRef is not null)
        {
            payload["paymentRef"] = paymentRef;
        }

        if (internalNote is not null)
        {
            payload["internalNote"] = internalNote;
        }

        if (licenseRevision is not null)
        {
            payload["licenseRevision"] = licenseRevision.Value;
        }

        return payload.ToJsonString();
    }

    private static string DecisionJson(long revision, string action, string payload, Guid? challengeId = null) =>
        JsonSerializer.Serialize(new
        {
            revision,
            challengeId = challengeId ?? Guid.NewGuid(),
            proof = "synthetic-proof",
            action,
            payload,
        }, WebJson);

    private static HttpRequestMessage Request(
        HttpMethod method, string path, Guid actorId, string? json = null,
        string? idempotencyKey = null, bool ownerCookie = false)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(ActorHeader, actorId.ToString());
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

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

    private static async Task EnsureSchemaAsync(string adminConnectionString)
    {
        string coreSql = ReadDirectorLicensingFile(Path.Combine("Schema", "00-core.sql"));
        string unitSql = ReadDirectorLicensingFile(Path.Combine("SubscriptionRequests", "SubscriptionRequests.sql"));
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = coreSql + "\n" + unitSql;
        await command.ExecuteNonQueryAsync();
    }

    private static string ReadDirectorLicensingFile(
        string relativePath, [CallerFilePath] string callerFilePath = "")
    {
        string[] rootsToSearch =
        [
            Path.GetDirectoryName(callerFilePath) ?? string.Empty,
            AppContext.BaseDirectory,
        ];
        foreach (string start in rootsToSearch)
        {
            var directory = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start);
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
        }

        throw new InvalidOperationException(
            $"DirectorLicensing file '{relativePath}' was not found above '{AppContext.BaseDirectory}'.");
    }

    private static async Task<Guid> InsertDirectorAsync(string adminConnectionString, string fullName)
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

    private static async Task InsertAssignmentAsync(
        string adminConnectionString, Guid directorId, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO director.assignments
                (id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at)
            VALUES (@id, @director_id, @tenant_id, 7, 'Active', 1, @starts_at, NULL)
            """;
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("director_id", directorId);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.Add(new NpgsqlParameter("starts_at", NpgsqlDbType.TimestampTz) { Value = Now.AddDays(-30) });
        await command.ExecuteNonQueryAsync();
    }

    private static async Task InsertLicenseAsync(
        string adminConnectionString, Guid directorId, string kind,
        DateTimeOffset startsAt, DateTimeOffset endsAt, Guid operationId)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO director.licenses (director_id, kind, starts_at, ends_at, revision, operation_id)
            VALUES (@director_id, @kind, @starts_at, @ends_at, 1, @operation_id)
            """;
        command.Parameters.AddWithValue("director_id", directorId);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.Add(new NpgsqlParameter("starts_at", NpgsqlDbType.TimestampTz) { Value = startsAt });
        command.Parameters.Add(new NpgsqlParameter("ends_at", NpgsqlDbType.TimestampTz) { Value = endsAt });
        command.Parameters.AddWithValue("operation_id", operationId);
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

    private sealed class SubscriptionRequestTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly NpgsqlDataSource? _ownedSource;

        private SubscriptionRequestTestHost(WebApplication app, HttpClient client, StubOwnerSessions stub, NpgsqlDataSource? ownedSource)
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

        internal static async Task<SubscriptionRequestTestHost> StartUnusedAsync()
        {
            string connectionString = new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1",
                Port = 5432,
                Database = "unused_subscription_requests",
                Username = "synthetic_app",
                Password = "synthetic-test-password",
            }.ConnectionString;
            var source = NpgsqlDataSource.Create(connectionString);
            var database = new DirectorDatabase(source, source, source, source);
            return await StartAsync(database, new StubOwnerSessions(), source);
        }

        internal static async Task<SubscriptionRequestTestHost> StartAsync(
            DirectorDatabase database, StubOwnerSessions stub, NpgsqlDataSource? ownedSource)
        {
            var builder = CompositionTestHost.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Environment.EnvironmentName = "Testing";
            builder.Services.AddSingleton<TimeProvider>(new FixedTimeProvider(Now));
            builder.Services.AddSingleton(database);
            builder.Services.AddSingleton<IOwnerSessions>(stub);
            var module = new SubscriptionRequestsModule();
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
            return new SubscriptionRequestTestHost(app, app.GetTestClient(), stub, ownedSource);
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
