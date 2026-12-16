using System.Globalization;
using System.Net;
using System.Security.Cryptography;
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
/// Stage 14 (P14, cases V15/V17/V27/V30) director transfer cutover: director
/// request, owner proof-bound cutoff confirmation, time-effective source
/// closure, office suspension / session revocation / unspent-token disposal
/// in the school database, idempotent Archiving row for stage 15, resume
/// after a database failure, and the no-double-access destination gate.
/// Pure rules and HTTP validation run without PostgreSQL; persistence tests
/// run on the disposable PostgreSQL 19 fixture with synthetic data only.
/// The personal licence must survive a departure byte-for-byte, and no
/// previously revoked office may be revived by the cutover.
/// </summary>
public sealed class DirectorLicense14TransfersTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private const string ActorHeader = "X-Test-Actor";
    private const string OwnerCookieValue = "synthetic-owner-token";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Cutoff = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly string[] ClosedTenantStatuses = ["Archiving", "Suspended"];

    // ------------------------------------------------------------- pure rules

    [Fact]
    public void PayloadConfirmParsesCutoffAndPurgeAtIsCutoffPlusNinetyDays()
    {
        Assert.True(DirectorTransferValidation.TryParseDecisionPayload(
            "{\"cutoffUtc\":\"2027-01-01T10:00:00.0000000+00:00\",\"reason\":\" Mutation \"}",
            DirectorTransferActions.Confirm, Now, out DirectorTransferDecisionInput? input, out _));
        Assert.Equal(Cutoff, input!.CutoffUtc);
        Assert.Equal("Mutation", input.Reason);
        Assert.Equal(new DateTimeOffset(2027, 4, 1, 10, 0, 0, TimeSpan.Zero),
            DirectorTransferRules.ComputePurgeAt(Cutoff));
    }

    [Fact]
    public void PayloadRejectRequiresReasonConfirmRequiresFutureCutoff()
    {
        Assert.False(DirectorTransferValidation.TryParseDecisionPayload(
            "{\"reason\":\"  \"}", DirectorTransferActions.Reject, Now, out _, out string? reasonError));
        Assert.Equal("reason", reasonError);

        Assert.True(DirectorTransferValidation.TryParseDecisionPayload(
            "{\"reason\":\"Départ confirmé\"}", DirectorTransferActions.Reject, Now,
            out DirectorTransferDecisionInput? rejectInput, out _));
        Assert.Equal("Départ confirmé", rejectInput!.Reason);
        Assert.Null(rejectInput.CutoffUtc);

        Assert.False(DirectorTransferValidation.TryParseDecisionPayload(
            "{\"cutoffUtc\":\"2026-12-15T09:00:00+00:00\"}", DirectorTransferActions.Confirm, Now,
            out _, out string? cutoffError));
        Assert.Equal("cutoffUtc", cutoffError);

        Assert.False(DirectorTransferValidation.TryParseDecisionPayload(
            "{\"cutoffUtc\":5}", DirectorTransferActions.Confirm, Now, out _, out string? typeError));
        Assert.Equal("cutoffUtc", typeError);

        Assert.False(DirectorTransferValidation.TryParseDecisionPayload(
            "not-json", DirectorTransferActions.Confirm, Now, out _, out string? payloadError));
        Assert.Equal("payload", payloadError);
    }

    [Fact]
    public void ActionsNormalizeSpellingsUnknownRejected()
    {
        Assert.True(DirectorTransferActions.TryNormalize("Confirm", out string confirm));
        Assert.Equal(DirectorTransferActions.Confirm, confirm);
        Assert.True(DirectorTransferActions.TryNormalize("schedule", out string schedule));
        Assert.Equal(DirectorTransferActions.Confirm, schedule);
        Assert.True(DirectorTransferActions.TryNormalize("REJECT", out string reject));
        Assert.Equal(DirectorTransferActions.Reject, reject);
        Assert.False(DirectorTransferActions.TryNormalize("Approve", out _));
        Assert.False(DirectorTransferActions.TryNormalize(null, out _));
        Assert.False(DirectorTransferActions.TryNormalize(" ", out _));
    }

    [Fact]
    public void EffectiveStatusScheduledDueReadsCutoffEffectiveFutureStaysScheduled()
    {
        Assert.Equal(DirectorTransferStatuses.CutoffEffective,
            DirectorTransferRules.EffectiveStatus(DirectorTransferStatuses.Scheduled, Cutoff, Cutoff));
        Assert.Equal(DirectorTransferStatuses.CutoffEffective,
            DirectorTransferRules.EffectiveStatus(DirectorTransferStatuses.Scheduled, Cutoff, Cutoff.AddSeconds(1)));
        Assert.Equal(DirectorTransferStatuses.Scheduled,
            DirectorTransferRules.EffectiveStatus(DirectorTransferStatuses.Scheduled, Cutoff, Cutoff.AddSeconds(-1)));
        Assert.Equal(DirectorTransferStatuses.Requested,
            DirectorTransferRules.EffectiveStatus(DirectorTransferStatuses.Requested, null, Cutoff.AddDays(1)));
        Assert.True(DirectorTransferRules.IsDue(DirectorTransferStatuses.Scheduled, Cutoff, Cutoff));
        Assert.False(DirectorTransferRules.IsDue(DirectorTransferStatuses.Scheduled, Cutoff, Cutoff.AddSeconds(-1)));
    }

    [Fact]
    public void DestinationCanCompleteRequiresEndedSourceSingleActiveTargetAndNoOtherGranting()
    {
        Assert.True(DirectorTransferRules.DestinationCanComplete(true, "Active", 0));
        Assert.False(DirectorTransferRules.DestinationCanComplete(false, "Active", 0));
        Assert.False(DirectorTransferRules.DestinationCanComplete(true, "Verified", 0));
        Assert.False(DirectorTransferRules.DestinationCanComplete(true, "Ending", 0));
        Assert.False(DirectorTransferRules.DestinationCanComplete(true, null, 0));
        Assert.False(DirectorTransferRules.DestinationCanComplete(true, "Active", 1));
    }

    [Fact]
    public void OpenStatusesExcludeTerminalOutcomes()
    {
        Assert.True(DirectorTransferStatuses.IsOpen(DirectorTransferStatuses.Requested));
        Assert.True(DirectorTransferStatuses.IsOpen(DirectorTransferStatuses.AwaitingDestination));
        Assert.False(DirectorTransferStatuses.IsOpen(DirectorTransferStatuses.Rejected));
        Assert.False(DirectorTransferStatuses.IsOpen(DirectorTransferStatuses.Completed));
        Assert.False(DirectorTransferStatuses.IsOpen(null));
    }

    // ------------------------------------------- HTTP validation (no database)

    [Fact]
    public async Task ConfirmWithUnknownActionReturns422()
    {
        await using TransferTestHost host = await TransferTestHost.StartUnusedAsync();

        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/transfers/{Guid.NewGuid()}/confirm",
            Guid.NewGuid(), DecisionJson(1, "Approve", "{\"cutoffUtc\":\"2027-01-01T10:00:00+00:00\"}"),
            ownerCookie: true));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement body = await ReadJsonAsync(response);
        Assert.Equal("action", body.GetProperty("error").GetString());
        Assert.Empty(host.Stub.Calls);
    }

    [Fact]
    public async Task ConfirmRejectWithoutReasonReturns422()
    {
        await using TransferTestHost host = await TransferTestHost.StartUnusedAsync();

        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/transfers/{Guid.NewGuid()}/confirm",
            Guid.NewGuid(), DecisionJson(1, "Reject", "{}"), ownerCookie: true));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement body = await ReadJsonAsync(response);
        Assert.Equal("reason", body.GetProperty("error").GetString());
        Assert.Empty(host.Stub.Calls);
    }

    [Fact]
    public async Task ConfirmWithPastCutoffReturns422()
    {
        await using TransferTestHost host = await TransferTestHost.StartUnusedAsync();

        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/transfers/{Guid.NewGuid()}/confirm",
            Guid.NewGuid(), DecisionJson(1, "Confirm", "{\"cutoffUtc\":\"2026-12-15T09:00:00+00:00\"}"),
            ownerCookie: true));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement body = await ReadJsonAsync(response);
        Assert.Equal("cutoffUtc", body.GetProperty("error").GetString());
        Assert.Empty(host.Stub.Calls);
    }

    // ---------------------------------------------------- PostgreSQL 19 paths

    [MultiSchoolPostgreSqlFact]
    public async Task FullJourneyConfirmCutoffClosesSourceSuspendsOfficesAndCompletesDestinationOnce()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        await EnsureSchoolSchemaAsync(db.AdminA);

        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Departing Director");
        Guid sourceTenantId = await InsertTenantAsync(db.RegistryAdmin, 5);
        Guid targetTenantId = await InsertTenantAsync(db.RegistryAdmin, 1);
        Guid otherTenantId = await InsertTenantAsync(db.RegistryAdmin, 1);
        Guid sourceAssignmentId = await InsertAssignmentAsync(
            db.RegistryAdmin, directorId, sourceTenantId, localUserId: 7, "Active", version: 2);
        Guid targetAssignmentId = await InsertAssignmentAsync(
            db.RegistryAdmin, directorId, targetTenantId, localUserId: 11, "Verified", version: 1);
        Guid otherAssignmentId = await InsertAssignmentAsync(
            db.RegistryAdmin, directorId, otherTenantId, localUserId: 12, "Verified", version: 1);
        await InsertPaidLicenseAsync(db.RegistryAdmin, directorId);
        await SeedSchoolOfficesAsync(db.AdminA, sourceTenantId);

        await using TransferTestHost host = await StartDbHostAsync(db.RegistryAdmin);
        var registrySource = NpgsqlDataSource.Create(db.RegistryAdmin);
        var schoolSource = NpgsqlDataSource.Create(db.AdminA);
        try
        {
            var lifecycle = new DirectorTransferLifecycleService(host.Clock);
            DirectorTransferSchoolSourceResolver resolveSchool =
                (tenantId, ct) => Task.FromResult<NpgsqlDataSource?>(schoolSource);

            Guid transferId = await CreateTransferAsync(host, directorId, targetTenantId);

            using HttpResponseMessage duplicate = await host.Client.SendAsync(Request(
                HttpMethod.Post, "/api/v1/director/transfers", directorId,
                CreateJson(null, targetTenantId)));
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

            using HttpResponseMessage foreign = await host.Client.SendAsync(Request(
                HttpMethod.Get, $"/api/v1/director/transfers/{transferId}", Guid.NewGuid()));
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

            string confirmPayload = JsonSerializer.Serialize(
                new { cutoffUtc = Cutoff.ToString("O") }, WebJson);
            using HttpResponseMessage confirmed = await host.Client.SendAsync(Request(
                HttpMethod.Post, $"/api/v1/platform/transfers/{transferId}/confirm", Guid.NewGuid(),
                DecisionJson(1, "Confirm", confirmPayload), ownerCookie: true));
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            JsonElement confirmedBody = await ReadJsonAsync(confirmed);
            Assert.Equal(DirectorTransferStatuses.Scheduled, confirmedBody.GetProperty("status").GetString());
            Assert.Equal(Cutoff, confirmedBody.GetProperty("cutoffUtc").GetDateTimeOffset());
            Assert.Equal(new DateTimeOffset(2027, 4, 1, 10, 0, 0, TimeSpan.Zero),
                confirmedBody.GetProperty("purgeAtUtc").GetDateTimeOffset());
            Assert.Equal(2L, confirmedBody.GetProperty("revision").GetInt64());

            StubOwnerSessions.ConsumeCall call = Assert.Single(host.Stub.Calls);
            Assert.Equal("transfers", call.Resource);
            Assert.Equal(transferId, call.ResourceId);
            Assert.Equal(1L, call.Revision);
            Assert.Equal("Confirm", call.Action);
            Assert.Equal(confirmPayload, call.Payload);

            // Confirmed: assignment Ending at the cutoff, version raised,
            // licence and registry tenant still untouched before the instant.
            Assert.True(await ScalarBoolAsync(
                db.RegistryAdmin,
                """
                SELECT status = 'Ending' AND version = 3 AND ends_at = @cutoff
                FROM director.assignments WHERE id = @id
                """,
                command =>
                {
                    command.Parameters.AddWithValue("id", sourceAssignmentId);
                    command.Parameters.Add(new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = Cutoff });
                }));

            // Worker running before the cutoff changes nothing (other tests
            // in this class share the fixture registry, so filter by id).
            IReadOnlyList<DirectorTransferRecord> early = await lifecycle.RunDueAsync(
                registrySource, resolveSchool, CancellationToken.None);
            Assert.DoesNotContain(early, record => record.Id == transferId);
            Assert.Equal(0L, await ScalarLongAsync(
                db.RegistryAdmin,
                "SELECT count(*) FROM director.archives WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", sourceTenantId)));

            // At the confirmed instant the source closes even though the
            // destination assignment is only Verified.
            host.Clock.Now = Cutoff;
            IReadOnlyList<DirectorTransferRecord> ran = await lifecycle.RunDueAsync(
                registrySource, resolveSchool, CancellationToken.None);
            DirectorTransferRecord record = ran.Single(candidate => candidate.Id == transferId);
            Assert.Equal(DirectorTransferStatuses.AwaitingDestination, record.Status);
            Assert.Equal(1L, record.ArchiveGeneration ?? -1);

            Assert.Equal("Ended:4", await ScalarTextAsync(
                db.RegistryAdmin,
                "SELECT status || ':' || version FROM director.assignments WHERE id = @id",
                command => command.Parameters.AddWithValue("id", sourceAssignmentId)));
            string tenantState = await ScalarTextAsync(
                db.RegistryAdmin,
                "SELECT status || ':' || access_generation FROM registry.tenants WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", sourceTenantId));
            string[] tenantParts = tenantState.Split(':');
            Assert.Contains(tenantParts[0], ClosedTenantStatuses);
            Assert.Equal("6", tenantParts[1]);

            Assert.True(await ScalarBoolAsync(
                db.RegistryAdmin,
                """
                SELECT status = 'Archiving' AND generation = 1
                   AND cutoff = @cutoff AND purge_at = @purge_at AND claim_id IS NULL
                FROM director.archives WHERE tenant_id = @tenant_id
                """,
                command =>
                {
                    command.Parameters.AddWithValue("tenant_id", sourceTenantId);
                    command.Parameters.Add(new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = Cutoff });
                    command.Parameters.Add(new NpgsqlParameter("purge_at", NpgsqlDbType.TimestampTz)
                    {
                        Value = new DateTimeOffset(2027, 4, 1, 10, 0, 0, TimeSpan.Zero),
                    });
                }));

            // Offices: all active bindings of the source school suspended with reason
            // recorded regardless of creator, the long-revoked office preserved as
            // Revoked without resurrection, and the suspension ledger records each
            // binding's prior status; the unspent enrollment token revoked, consumed kept.
            Assert.Equal("Suspended:DirectorTransferCutoff", await ScalarTextAsync(
                db.AdminA,
                """
                SELECT (value::jsonb ->> 'status') || ':' || coalesce(value::jsonb ->> 'suspensionReason', '')
                FROM settings WHERE key = @key
                """,
                command => command.Parameters.AddWithValue("key", DeviceKey(Fixtures.DirectorBindingId))));
            Assert.Equal("Suspended:DirectorTransferCutoff", await ScalarTextAsync(
                db.AdminA,
                """
                SELECT (value::jsonb ->> 'status') || ':' || coalesce(value::jsonb ->> 'suspensionReason', '')
                FROM settings WHERE key = @key
                """,
                command => command.Parameters.AddWithValue("key", DeviceKey(Fixtures.OtherBindingId))));
            Assert.Equal("Revoked", await ScalarTextAsync(
                db.AdminA,
                "SELECT value::jsonb ->> 'status' FROM settings WHERE key = @key",
                command => command.Parameters.AddWithValue("key", DeviceKey(Fixtures.RevokedBindingId))));
            Assert.Equal("Active", await ScalarTextAsync(
                db.AdminA,
                "SELECT previous_status FROM office_binding_suspensions WHERE binding_id = @binding_id",
                command => command.Parameters.AddWithValue("binding_id", Fixtures.DirectorBindingId)));
            Assert.Equal("Active", await ScalarTextAsync(
                db.AdminA,
                "SELECT previous_status FROM office_binding_suspensions WHERE binding_id = @binding_id",
                command => command.Parameters.AddWithValue("binding_id", Fixtures.OtherBindingId)));
            Assert.Equal("Revoked", await ScalarTextAsync(
                db.AdminA,
                "SELECT previous_status FROM office_binding_suspensions WHERE binding_id = @binding_id",
                command => command.Parameters.AddWithValue("binding_id", Fixtures.RevokedBindingId)));
            Assert.Equal("Revoked", await ScalarTextAsync(
                db.AdminA,
                "SELECT value::jsonb ->> 'status' FROM settings WHERE key = @key",
                command => command.Parameters.AddWithValue("key", EnrollmentKey(Fixtures.IssuedEnrollmentId))));
            Assert.Equal("Consumed", await ScalarTextAsync(
                db.AdminA,
                "SELECT value::jsonb ->> 'status' FROM settings WHERE key = @key",
                command => command.Parameters.AddWithValue("key", EnrollmentKey(Fixtures.ConsumedEnrollmentId))));

            // Sessions and pins of the source school are gone; ALL active import
            // leases and attempt fences of the source school are fenced off.
            Assert.Equal(0L, await ScalarLongAsync(
                db.AdminA, "SELECT count(*) FROM server_sessions WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", sourceTenantId)));
            Assert.Equal(0L, await ScalarLongAsync(
                db.AdminA, "SELECT count(*) FROM settings WHERE key = @key",
                command => command.Parameters.AddWithValue(
                    "key", SessionPinKey(TokenHashHex("synthetic-director-session")))));
            Assert.Equal("Expired", await ScalarTextAsync(
                db.AdminA,
                "SELECT status FROM server_import_leases WHERE lease_id = 'synthetic-lease-director'"));
            Assert.Equal("Expired", await ScalarTextAsync(
                db.AdminA,
                "SELECT status FROM server_import_leases WHERE lease_id = 'synthetic-lease-other'"));
            Assert.Equal(1L, await ScalarLongAsync(
                db.AdminA,
                """
                SELECT count(*) FROM server_import_attempt_fences
                WHERE attempt_id = 501 AND marked_interrupted = TRUE
                """));
            Assert.Equal(1L, await ScalarLongAsync(
                db.AdminA,
                """
                SELECT count(*) FROM server_import_attempt_fences
                WHERE attempt_id = 502 AND marked_interrupted = TRUE
                """));

            // The personal licence is preserved exactly (V17).
            Assert.True(await ScalarBoolAsync(
                db.RegistryAdmin,
                """
                SELECT kind = 'Paid' AND revision = 1 AND ends_at = @ends_at
                FROM director.licenses WHERE director_id = @director_id
                """,
                command =>
                {
                    command.Parameters.AddWithValue("director_id", directorId);
                    command.Parameters.Add(new NpgsqlParameter("ends_at", NpgsqlDbType.TimestampTz)
                    {
                        Value = new DateTimeOffset(2027, 9, 1, 0, 0, 0, TimeSpan.Zero),
                    });
                }));

            // Re-running the pipeline is idempotent: one archive row, one
            // generation bump.
            await lifecycle.RunDueAsync(registrySource, resolveSchool, CancellationToken.None);
            Assert.Equal(1L, await ScalarLongAsync(
                db.RegistryAdmin,
                "SELECT count(*) FROM director.archives WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", sourceTenantId)));
            Assert.Equal("6", (await ScalarTextAsync(
                db.RegistryAdmin,
                "SELECT access_generation FROM registry.tenants WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", sourceTenantId))));

            // Destination only Verified: still awaiting. Activating it while
            // another granting assignment lives must still not complete.
            await ExecuteAsync(
                db.RegistryAdmin,
                "UPDATE director.assignments SET status = 'Active', version = version + 1 WHERE id = @id",
                command => command.Parameters.AddWithValue("id", otherAssignmentId));
            PostgresException duplicateActivation = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
                db.RegistryAdmin,
                "UPDATE director.assignments SET status = 'Active', version = version + 1 WHERE id = @id",
                command => command.Parameters.AddWithValue("id", targetAssignmentId)));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicateActivation.SqlState);
            DirectorTransferRecord? stillWaiting = await lifecycle.ResumeAsync(
                registrySource, transferId, resolveSchool, CancellationToken.None);
            Assert.Equal(DirectorTransferStatuses.AwaitingDestination, stillWaiting!.Status);

            await ExecuteAsync(
                db.RegistryAdmin,
                "UPDATE director.assignments SET status = 'Ended', version = version + 1 WHERE id = @id",
                command => command.Parameters.AddWithValue("id", otherAssignmentId));
            await ExecuteAsync(
                db.RegistryAdmin,
                "UPDATE director.assignments SET status = 'Active', version = version + 1 WHERE id = @id",
                command => command.Parameters.AddWithValue("id", targetAssignmentId));
            DirectorTransferRecord? completed = await lifecycle.ResumeAsync(
                registrySource, transferId, resolveSchool, CancellationToken.None);
            Assert.Equal(DirectorTransferStatuses.Completed, completed!.Status);
            Assert.Equal(targetAssignmentId, completed.TargetAssignmentId);

            using HttpResponseMessage ownerView = await host.Client.SendAsync(Request(
                HttpMethod.Get, $"/api/v1/director/transfers/{transferId}", directorId));
            Assert.Equal(HttpStatusCode.OK, ownerView.StatusCode);
            JsonElement ownerBody = await ReadJsonAsync(ownerView);
            Assert.Equal(DirectorTransferStatuses.Completed, ownerBody.GetProperty("status").GetString());
            Assert.Equal(DirectorTransferStatuses.Completed, ownerBody.GetProperty("effectiveStatus").GetString());
            Assert.Equal(1L, ownerBody.GetProperty("archiveGeneration").GetInt64());
        }
        finally
        {
            await registrySource.DisposeAsync();
            await schoolSource.DisposeAsync();
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResumeAfterSchoolDatabaseFailureClosesRegistryFirstThenCompletesWithoutRepeating()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        await EnsureSchoolSchemaAsync(db.AdminA);

        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Resuming Director");
        Guid sourceTenantId = await InsertTenantAsync(db.RegistryAdmin, 2);
        Guid assignmentId = await InsertAssignmentAsync(
            db.RegistryAdmin, directorId, sourceTenantId, localUserId: 21, "Active", version: 1);
        await SeedSchoolOfficesAsync(db.AdminA, sourceTenantId);

        await using TransferTestHost host = await StartDbHostAsync(db.RegistryAdmin);
        var registrySource = NpgsqlDataSource.Create(db.RegistryAdmin);
        var schoolSource = NpgsqlDataSource.Create(db.AdminA);
        try
        {
            var lifecycle = new DirectorTransferLifecycleService(host.Clock);
            Guid transferId = await CreateTransferAsync(host, directorId, targetTenantId: null);
            string payload = JsonSerializer.Serialize(
                new { cutoffUtc = Cutoff.ToString("O") }, WebJson);
            using HttpResponseMessage confirmed = await host.Client.SendAsync(Request(
                HttpMethod.Post, $"/api/v1/platform/transfers/{transferId}/confirm", Guid.NewGuid(),
                DecisionJson(1, "Confirm", payload), ownerCookie: true));
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);

            host.Clock.Now = Cutoff;
            DirectorTransferSchoolSourceResolver unavailable =
                (tenantId, ct) => Task.FromResult<NpgsqlDataSource?>(null);
            IReadOnlyList<DirectorTransferRecord> failed = await lifecycle.RunDueAsync(
                registrySource, unavailable, CancellationToken.None);
            DirectorTransferRecord record = failed.Single(candidate => candidate.Id == transferId);
            Assert.Equal(DirectorTransferStatuses.CutoffEffective, record.Status);

            // Registry closure already denied access at the instant.
            Assert.Equal("Ended", await ScalarTextAsync(
                db.RegistryAdmin,
                "SELECT status FROM director.assignments WHERE id = @id",
                command => command.Parameters.AddWithValue("id", assignmentId)));
            Assert.Equal(0L, await ScalarLongAsync(
                db.RegistryAdmin,
                "SELECT count(*) FROM director.archives WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", sourceTenantId)));
            Assert.Equal("Failed:SchoolSourceUnavailable", await ScalarTextAsync(
                db.RegistryAdmin,
                """
                SELECT status || ':' || coalesce(last_error_code, '')
                FROM director.transfer_steps
                WHERE transfer_operation_id = @id AND step = 'SuspendOffices'
                """,
                command => command.Parameters.AddWithValue("id", transferId)));

            DirectorTransferSchoolSourceResolver available =
                (tenantId, ct) => Task.FromResult<NpgsqlDataSource?>(schoolSource);
            IReadOnlyList<DirectorTransferRecord> resumed = await lifecycle.RunDueAsync(
                registrySource, available, CancellationToken.None);
            record = resumed.Single(candidate => candidate.Id == transferId);
            Assert.Equal(DirectorTransferStatuses.AwaitingDestination, record.Status);

            // The close step ran exactly once across the failure: assignment
            // version 3 (confirm 2, close 3), one archive generation.
            Assert.Equal("3", await ScalarTextAsync(
                db.RegistryAdmin,
                "SELECT version FROM director.assignments WHERE id = @id",
                command => command.Parameters.AddWithValue("id", assignmentId)));
            Assert.Equal(1L, await ScalarLongAsync(
                db.RegistryAdmin,
                "SELECT count(*) FROM director.archives WHERE tenant_id = @tenant_id AND status = 'Archiving'",
                command => command.Parameters.AddWithValue("tenant_id", sourceTenantId)));
            // CloseSourceRegistry, SuspendOffices, RevokeSessions,
            // StopBackgroundWork and InsertArchive have each succeeded once.
            Assert.Equal(5L, await ScalarLongAsync(
                db.RegistryAdmin,
                """
                SELECT count(*) FROM director.transfer_steps
                WHERE transfer_operation_id = @id AND status = 'Succeeded' AND step <> 'EvaluateDestination'
                """,
                command => command.Parameters.AddWithValue("id", transferId)));
        }
        finally
        {
            await registrySource.DisposeAsync();
            await schoolSource.DisposeAsync();
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task OwnerRejectIsTerminalAssignmentUntouchedAndSecondDecisionConflicts()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Rejected Transfer Director");
        Guid sourceTenantId = await InsertTenantAsync(db.RegistryAdmin, 1);
        Guid assignmentId = await InsertAssignmentAsync(
            db.RegistryAdmin, directorId, sourceTenantId, localUserId: 31, "Active", version: 2);

        await using TransferTestHost host = await StartDbHostAsync(db.RegistryAdmin);
        Guid transferId = await CreateTransferAsync(host, directorId, targetTenantId: null);

        string payload = JsonSerializer.Serialize(new { reason = "Départ non confirmé" }, WebJson);
        using HttpResponseMessage rejected = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/transfers/{transferId}/confirm", Guid.NewGuid(),
            DecisionJson(1, "Reject", payload), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        JsonElement rejectedBody = await ReadJsonAsync(rejected);
        Assert.Equal(DirectorTransferStatuses.Rejected, rejectedBody.GetProperty("status").GetString());
        Assert.Equal("Départ non confirmé", rejectedBody.GetProperty("reason").GetString());
        Assert.Single(host.Stub.Calls);

        using HttpResponseMessage again = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/transfers/{transferId}/confirm", Guid.NewGuid(),
            DecisionJson(2, "Confirm", "{\"cutoffUtc\":\"2027-01-01T10:00:00+00:00\"}"), ownerCookie: true));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Single(host.Stub.Calls);

        Assert.Equal("Active:2", await ScalarTextAsync(
            db.RegistryAdmin,
            "SELECT status || ':' || version FROM director.assignments WHERE id = @id",
            command => command.Parameters.AddWithValue("id", assignmentId)));
        Assert.Equal("Active", await ScalarTextAsync(
            db.RegistryAdmin,
            "SELECT status FROM registry.tenants WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", sourceTenantId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ProofFailureAndStaleRevisionLeaveRequestAndAssignmentUntouched()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await EnsureSchemaAsync(db.RegistryAdmin);
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin, "Proof Transfer Director");
        Guid sourceTenantId = await InsertTenantAsync(db.RegistryAdmin, 1);
        Guid assignmentId = await InsertAssignmentAsync(
            db.RegistryAdmin, directorId, sourceTenantId, localUserId: 41, "Active", version: 1);

        await using TransferTestHost host = await StartDbHostAsync(db.RegistryAdmin);
        Guid transferId = await CreateTransferAsync(host, directorId, targetTenantId: null);
        string payload = JsonSerializer.Serialize(new { cutoffUtc = Cutoff.ToString("O") }, WebJson);

        host.Stub.ConsumeResult = false;
        using HttpResponseMessage proofFailed = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/transfers/{transferId}/confirm", Guid.NewGuid(),
            DecisionJson(1, "Confirm", payload), ownerCookie: true));
        Assert.Equal(HttpStatusCode.Unauthorized, proofFailed.StatusCode);
        Assert.Single(host.Stub.Calls);

        host.Stub.ConsumeResult = true;
        using HttpResponseMessage stale = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/transfers/{transferId}/confirm", Guid.NewGuid(),
            DecisionJson(99, "Confirm", payload), ownerCookie: true));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Single(host.Stub.Calls);

        Assert.Equal("Requested:1", await ScalarTextAsync(
            db.RegistryAdmin,
            "SELECT status || ':' || revision FROM director.transfer_operations WHERE id = @id",
            command => command.Parameters.AddWithValue("id", transferId)));
        Assert.Equal("Active:1", await ScalarTextAsync(
            db.RegistryAdmin,
            "SELECT status || ':' || version FROM director.assignments WHERE id = @id",
            command => command.Parameters.AddWithValue("id", assignmentId)));

        using HttpResponseMessage confirmed = await host.Client.SendAsync(Request(
            HttpMethod.Post, $"/api/v1/platform/transfers/{transferId}/confirm", Guid.NewGuid(),
            DecisionJson(1, "Confirm", payload), ownerCookie: true));
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
    }

    // ---------------------------------------------------------------- helpers

    private static async Task<TransferTestHost> StartDbHostAsync(string registryAdminConnectionString)
    {
        var source = NpgsqlDataSource.Create(registryAdminConnectionString);
        var database = new DirectorDatabase(source, source, source, source);
        return await TransferTestHost.StartAsync(database, new StubOwnerSessions(), new MutableTimeProvider(Now));
    }

    private static async Task<Guid> CreateTransferAsync(
        TransferTestHost host, Guid directorId, Guid? targetTenantId)
    {
        using HttpResponseMessage response = await host.Client.SendAsync(Request(
            HttpMethod.Post, "/api/v1/director/transfers", directorId,
            CreateJson(null, targetTenantId)));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        JsonElement body = await ReadJsonAsync(response);
        Assert.Equal(DirectorTransferStatuses.Requested, body.GetProperty("status").GetString());
        return body.GetProperty("id").GetGuid();
    }

    private static string CreateJson(Guid? assignmentId, Guid? targetTenantId) =>
        JsonSerializer.Serialize(new
        {
            assignmentId,
            targetTenantId,
            reason = (string?)null,
        }, WebJson);

    private static string DecisionJson(long revision, string action, string payload) =>
        JsonSerializer.Serialize(new
        {
            revision,
            challengeId = Guid.NewGuid(),
            proof = "synthetic-proof",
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
        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static async Task EnsureSchemaAsync(string adminConnectionString)
    {
        string coreSql = ReadDirectorLicensingFile(Path.Combine("Schema", "00-core.sql"));
        string unitSql = ReadDirectorLicensingFile(Path.Combine("Transfers", "Transfers.sql"));
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = coreSql + "\n" + unitSql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task EnsureSchoolSchemaAsync(string adminConnectionString)
    {
        // The fixture's EF migrations provide settings; the operational
        // tables are the server's own (ServerOperationalDbContext), created
        // here idempotently with the columns the cutover steps use.
        const string sql = """
            CREATE TABLE IF NOT EXISTS server_sessions (
                token_hash TEXT PRIMARY KEY, user_id BIGINT NOT NULL, user_name TEXT,
                role TEXT, allowed_cycles_json TEXT, login_generation BIGINT,
                created_at_utc TEXT, absolute_expires_at_utc TEXT, sliding_expires_at_utc TEXT,
                tenant_id UUID NULL, access_generation BIGINT NULL);
            CREATE TABLE IF NOT EXISTS server_user_session_generations (
                user_id BIGINT PRIMARY KEY, latest_generation BIGINT NOT NULL,
                min_valid_generation BIGINT NOT NULL, updated_at_utc TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS server_import_leases (
                lease_id TEXT PRIMARY KEY, attempt_id BIGINT NOT NULL, fencing_token BIGINT,
                actor_user_id BIGINT NOT NULL, cycle_code TEXT, school_year TEXT,
                target_kind TEXT, status TEXT NOT NULL, acquired_at_utc TEXT,
                last_heartbeat_at_utc TEXT, expires_at_utc TEXT, released_at_utc TEXT);
            CREATE TABLE IF NOT EXISTS server_import_attempt_fences (
                attempt_id BIGINT PRIMARY KEY, highest_fencing_token BIGINT NOT NULL,
                marked_interrupted BOOLEAN NOT NULL DEFAULT FALSE, updated_at_utc TEXT NOT NULL);
            """;
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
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

    private static async Task<Guid> InsertTenantAsync(string adminConnectionString, long accessGeneration)
    {
        Guid tenantId = Guid.NewGuid();
        string suffix = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, school_code_normalized,
                 school_code_verified_at, display_name, status, cluster_id, database_name,
                 credential_ref, access_generation)
            VALUES (@tenant_id, @login_code, 'Production', @school_code, @verified_at,
                    'Synthetic School', 'Active', 'synthetic-cluster', @database_name,
                    'synthetic-credential-ref', @access_generation)
            """;
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("login_code", "SYN-" + suffix);
        command.Parameters.AddWithValue("school_code", "SCH" + suffix);
        command.Parameters.Add(new NpgsqlParameter("verified_at", NpgsqlDbType.TimestampTz) { Value = Now });
        command.Parameters.AddWithValue("database_name", "synthetic_" + suffix.ToLowerInvariant());
        command.Parameters.AddWithValue("access_generation", accessGeneration);
        await command.ExecuteNonQueryAsync();
        return tenantId;
    }

    private static async Task<Guid> InsertAssignmentAsync(
        string adminConnectionString, Guid directorId, Guid tenantId, long localUserId, string status, long version)
    {
        Guid assignmentId = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO director.assignments
                (id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at)
            VALUES (@id, @director_id, @tenant_id, @local_user_id, @status, @version, @starts_at, NULL)
            """;
        command.Parameters.AddWithValue("id", assignmentId);
        command.Parameters.AddWithValue("director_id", directorId);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("local_user_id", localUserId);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.Add(new NpgsqlParameter("starts_at", NpgsqlDbType.TimestampTz)
        {
            Value = new DateTimeOffset(2026, 9, 1, 8, 0, 0, TimeSpan.Zero),
        });
        await command.ExecuteNonQueryAsync();
        return assignmentId;
    }

    private static async Task InsertPaidLicenseAsync(string adminConnectionString, Guid directorId)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO director.licenses (director_id, kind, starts_at, ends_at, revision, operation_id)
            VALUES (@director_id, 'Paid', @starts_at, @ends_at, 1, @operation_id)
            """;
        command.Parameters.AddWithValue("director_id", directorId);
        command.Parameters.Add(new NpgsqlParameter("starts_at", NpgsqlDbType.TimestampTz)
        {
            Value = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero),
        });
        command.Parameters.Add(new NpgsqlParameter("ends_at", NpgsqlDbType.TimestampTz)
        {
            Value = new DateTimeOffset(2027, 9, 1, 0, 0, 0, TimeSpan.Zero),
        });
        command.Parameters.AddWithValue("operation_id", Guid.NewGuid());
        await command.ExecuteNonQueryAsync();
    }

    private static string DeviceKey(Guid bindingId) => "office_binding.device." + bindingId.ToString("N");

    private static string EnrollmentKey(Guid enrollmentId) => "office_binding.enrollment." + enrollmentId.ToString("N");

    private static string SessionPinKey(string tokenHashHex) =>
        "office_binding.pin." + Convert.ToBase64String(Convert.FromHexString(tokenHashHex));

    private static string TokenHashHex(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

    private static string DeviceJson(Guid bindingId, Guid tenantId, long createdByUserId, string status) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["bindingId"] = bindingId.ToString("D"),
            ["tenantId"] = tenantId.ToString("D"),
            ["officeLabel"] = "Synthetic Office",
            ["secretHash"] = new string('a', 64),
            ["status"] = status,
            ["createdAtUtc"] = "2026-09-01T08:00:00.0000000+00:00",
            ["createdByUserId"] = createdByUserId,
            ["createdByUserName"] = "synthetic-director",
            ["lastUsedAtUtc"] = null,
            ["revokedAtUtc"] = status == "Revoked" ? "2026-10-01T08:00:00.0000000+00:00" : null,
            ["revokedByUserId"] = status == "Revoked" ? 7L : null,
        }, WebJson);

    private static string EnrollmentJson(Guid enrollmentId, Guid tenantId, long createdByUserId, string status) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["enrollmentId"] = enrollmentId.ToString("D"),
            ["tenantId"] = tenantId.ToString("D"),
            ["officeLabel"] = "Synthetic Office",
            ["codeHash"] = new string('b', 64),
            ["status"] = status,
            ["createdAtUtc"] = "2026-09-01T08:00:00.0000000+00:00",
            ["expiresAtUtc"] = "2027-09-01T08:00:00.0000000+00:00",
            ["createdByUserId"] = createdByUserId,
            ["createdByUserName"] = "synthetic-director",
            ["consumedAtUtc"] = status == "Consumed" ? "2026-09-02T08:00:00.0000000+00:00" : null,
            ["consumedBindingId"] = status == "Consumed" ? Guid.NewGuid().ToString("D") : null,
        }, WebJson);

    private static async Task SeedSchoolOfficesAsync(string adminConnectionString, Guid sourceTenantId)
    {
        string directorTokenHash = TokenHashHex("synthetic-director-session");
        string otherTokenHash = TokenHashHex("synthetic-other-session");
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using NpgsqlTransaction tx = await connection.BeginTransactionAsync();

        async Task InsertSettingAsync(string key, string value)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = """
                INSERT INTO settings (key, value) VALUES (@key, @value)
                ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value
                """;
            command.Parameters.AddWithValue("key", key);
            command.Parameters.AddWithValue("value", value);
            await command.ExecuteNonQueryAsync();
        }

        await InsertSettingAsync(DeviceKey(Fixtures.DirectorBindingId),
            DeviceJson(Fixtures.DirectorBindingId, sourceTenantId, createdByUserId: 7, "Active"));
        await InsertSettingAsync(DeviceKey(Fixtures.OtherBindingId),
            DeviceJson(Fixtures.OtherBindingId, sourceTenantId, createdByUserId: 99, "Active"));
        await InsertSettingAsync(DeviceKey(Fixtures.RevokedBindingId),
            DeviceJson(Fixtures.RevokedBindingId, sourceTenantId, createdByUserId: 7, "Revoked"));
        await InsertSettingAsync(EnrollmentKey(Fixtures.IssuedEnrollmentId),
            EnrollmentJson(Fixtures.IssuedEnrollmentId, sourceTenantId, createdByUserId: 7, "Issued"));
        await InsertSettingAsync(EnrollmentKey(Fixtures.ConsumedEnrollmentId),
            EnrollmentJson(Fixtures.ConsumedEnrollmentId, sourceTenantId, createdByUserId: 7, "Consumed"));
        await InsertSettingAsync(SessionPinKey(directorTokenHash), JsonSerializer.Serialize(
            new Dictionary<string, object?>
            {
                ["bindingId"] = Fixtures.DirectorBindingId.ToString("D"),
                ["tenantId"] = sourceTenantId.ToString("D"),
                ["issuedAtUtc"] = "2026-09-01T08:00:00.0000000+00:00",
            }, WebJson));

        async Task InsertSessionAsync(string tokenHash, long userId, Guid? tenantId)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = """
                INSERT INTO server_sessions
                    (token_hash, user_id, user_name, role, allowed_cycles_json, login_generation,
                     created_at_utc, absolute_expires_at_utc, sliding_expires_at_utc, tenant_id, access_generation)
                VALUES (@token_hash, @user_id, 'synthetic', 'directeur', '[]', 1,
                        '2026-09-01T08:00:00+00:00', '2027-09-01T08:00:00+00:00',
                        '2027-09-01T08:00:00+00:00', @tenant_id, 1)
                ON CONFLICT (token_hash) DO UPDATE SET user_id = EXCLUDED.user_id, tenant_id = EXCLUDED.tenant_id
                """;
            command.Parameters.AddWithValue("token_hash", tokenHash);
            command.Parameters.AddWithValue("user_id", userId);
            command.Parameters.AddWithValue("tenant_id", (object?)tenantId ?? DBNull.Value);
            await command.ExecuteNonQueryAsync();
        }

        await InsertSessionAsync(directorTokenHash, 7, sourceTenantId);
        await InsertSessionAsync(otherTokenHash, 99, sourceTenantId);
        await InsertSessionAsync(TokenHashHex("synthetic-legacy-session"), 7, null);

        async Task ExecuteAsync(string sql, Action<NpgsqlCommand> configure)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = sql;
            configure(command);
            await command.ExecuteNonQueryAsync();
        }

        await ExecuteAsync("""
            INSERT INTO server_import_leases
                (lease_id, attempt_id, fencing_token, actor_user_id, cycle_code, school_year,
                 target_kind, status, acquired_at_utc, last_heartbeat_at_utc, expires_at_utc, released_at_utc)
            VALUES ('synthetic-lease-director', 501, 3, 7, '2A', '2026/2027', 'Students', 'Active',
                    '2026-12-15T08:00:00+00:00', '2026-12-15T08:00:00+00:00', '2027-01-15T08:00:00+00:00', NULL)
            ON CONFLICT (lease_id) DO UPDATE SET status = 'Active', attempt_id = 501
            """, _ => { });
        await ExecuteAsync("""
            INSERT INTO server_import_leases
                (lease_id, attempt_id, fencing_token, actor_user_id, cycle_code, school_year,
                 target_kind, status, acquired_at_utc, last_heartbeat_at_utc, expires_at_utc, released_at_utc)
            VALUES ('synthetic-lease-other', 502, 1, 99, '2A', '2026/2027', 'Students', 'Active',
                    '2026-12-15T08:00:00+00:00', '2026-12-15T08:00:00+00:00', '2027-01-15T08:00:00+00:00', NULL)
            ON CONFLICT (lease_id) DO UPDATE SET status = 'Active', attempt_id = 502
            """, _ => { });
        await ExecuteAsync("""
            INSERT INTO server_import_attempt_fences
                (attempt_id, highest_fencing_token, marked_interrupted, updated_at_utc)
            VALUES (501, 3, FALSE, '2026-12-15T08:00:00+00:00')
            ON CONFLICT (attempt_id) DO NOTHING
            """, _ => { });
        await ExecuteAsync("""
            INSERT INTO server_user_session_generations
                (user_id, latest_generation, min_valid_generation, updated_at_utc)
            VALUES (7, 1, 1, '2026-09-01T08:00:00+00:00')
            ON CONFLICT (user_id) DO NOTHING
            """, _ => { });

        await tx.CommitAsync();
    }

    private static async Task ExecuteAsync(
        string connectionString, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        configure?.Invoke(command);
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

    private static async Task<bool> ScalarBoolAsync(
        string connectionString, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        configure?.Invoke(command);
        object? scalar = await command.ExecuteScalarAsync();
        return scalar is true;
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
        return Convert.ToString(scalar, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    /// <summary>Stable synthetic office identities shared by seeding and assertions.</summary>
    private static class Fixtures
    {
        internal static readonly Guid DirectorBindingId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        internal static readonly Guid OtherBindingId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        internal static readonly Guid RevokedBindingId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        internal static readonly Guid IssuedEnrollmentId = Guid.Parse("44444444-4444-4444-4444-444444444444");
        internal static readonly Guid ConsumedEnrollmentId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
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

    private sealed class TransferTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly NpgsqlDataSource? _ownedSource;

        private TransferTestHost(
            WebApplication app, HttpClient client, StubOwnerSessions stub,
            MutableTimeProvider clock, NpgsqlDataSource? ownedSource)
        {
            _app = app;
            Client = client;
            Stub = stub;
            Clock = clock;
            _ownedSource = ownedSource;
        }

        internal HttpClient Client { get; }

        internal StubOwnerSessions Stub { get; }

        internal MutableTimeProvider Clock { get; }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
            if (_ownedSource is not null)
            {
                await _ownedSource.DisposeAsync();
            }
        }

        internal static async Task<TransferTestHost> StartUnusedAsync()
        {
            string connectionString = new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1",
                Port = 5432,
                Database = "unused_transfers",
                Username = "synthetic_app",
                Password = "synthetic-test-password",
            }.ConnectionString;
            var source = NpgsqlDataSource.Create(connectionString);
            var database = new DirectorDatabase(source, source, source, source);
            TransferTestHost host = await StartAsync(database, new StubOwnerSessions(), new MutableTimeProvider(Now));
            return new TransferTestHost(host._app, host.Client, host.Stub, host.Clock, source);
        }

        internal static async Task<TransferTestHost> StartAsync(
            DirectorDatabase database, StubOwnerSessions stub, MutableTimeProvider clock)
        {
            var builder = CompositionTestHost.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Environment.EnvironmentName = "Testing";
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Services.AddSingleton(database);
            builder.Services.AddSingleton<IOwnerSessions>(stub);
            var module = new DirectorTransferModule();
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
            return new TransferTestHost(app, app.GetTestClient(), stub, clock, ownedSource: null);
        }
    }
}
