using System.IO;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Grading;
using Pencil2.Server.Tenancy;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-4 batch 09 (owner 4) live-host halves of spec T15, T17-T19, T22, T24
/// and T28, on <see cref="SyntheticSchoolHost"/> with the synthetic registry
/// and two school databases. Desktop discard/mark evidence already exists in
/// Pencil2.App.Tests (MultiSchoolSessionTests, TenantDocumentIsolationTests)
/// and server unit evidence in TenantOfficeWatchTests/RoutingTests; these
/// tests close the live HTTP/SignalR gaps those seams cannot prove.
/// </summary>
public sealed partial class HostTests
{
    private const string W4RecoveryTrainingPassword = "Synthetic-W4-Training-7!";
    private const string W4RecoveryProductionPassword = "Synthetic-W4-Production-7!";

    private static async Task<int> W4RecoveryExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync();
    }

    private static void W4RecoveryAssertIdentifier(string identifier)
    {
        Assert.False(string.IsNullOrWhiteSpace(identifier));
        char first = identifier[0];
        Assert.True((first >= 'a' && first <= 'z') || first == '_');
        Assert.All(identifier, c => Assert.True(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_'));
    }

    private static Pencil2HttpPilotClient W4RecoveryPilot(HttpClient http, string schoolCode, string? sessionToken = null) =>
        new(http)
        {
            AppVersion = Pencil2HttpHeaders.SyntheticTenantVersion,
            SchoolCode = schoolCode,
            SessionToken = sessionToken
        };

    private static async Task W4RecoverySaveAbsenceAsync(Pencil2HttpPilotClient pilot, string operation, int hours, DateOnly date)
    {
        var row = new DailyAbsenceRowDto("100", Pencil2.Domain.Absences.AbsenceTypeText.Unjustified,
            hours, false, SlotKey: hours == 1 ? "8-9" : "8-9,9-10");
        await pilot.SaveDailyAbsencesAsync(
            new(Year, "1APIC-1", date, [row], []) { ExpectedDayRows = [] }, operation);
    }

    private static async Task W4RecoveryAssertStreamEndsAsync(Task<bool> next, CancellationToken ct)
    {
        try
        {
            Assert.False(await next.WaitAsync(TimeSpan.FromSeconds(5), ct));
        }
        catch (HubException)
        {
        }
        catch (IOException)
        {
        }
    }

    private static async Task<WebApplication> W4RecoveryStartHostAsync(MultiSchoolFixture db,
        TestCredentials credentials, string storageRoot)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration["InputProtection:DeploymentId"] = Guid.NewGuid().ToString();
        builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        builder.Configuration["InputProtection:Enabled:students-movement"] = "true";
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(new FixedClock());
        var host = SyntheticSchoolHost.Build(builder, db.RegistryReader, credentials, storageRoot);
        try
        {
            await host.StartAsync();
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task W4RecoveryRegisterKindAsync(string admin, Guid id, string code, string tenantKind,
        string school, string reference, string? schoolCodeNormalized)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,school_code_normalized,
                school_code_verified_at,display_name,status,cluster_id,database_name,credential_ref,credential_version)
            VALUES (@id,@code,@kind,@school_code,@verified_at,@display,'Active','synthetic',@database,@reference,1)
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", LoginCode.Normalize(code));
        command.Parameters.AddWithValue("kind", tenantKind);
        command.Parameters.AddWithValue("school_code", (object?)schoolCodeNormalized ?? DBNull.Value);
        command.Parameters.AddWithValue("verified_at",
            schoolCodeNormalized is null ? (object)DBNull.Value : DateTimeOffset.UtcNow);
        command.Parameters.AddWithValue("display", code);
        command.Parameters.AddWithValue("database", new NpgsqlConnectionStringBuilder(school).Database!);
        command.Parameters.AddWithValue("reference", reference);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<Pencil2HttpPilotClient> W4RecoveryLoginKindAsync(HttpClient http, string code,
        Guid expectedTenantId, string expectedKind, string password)
    {
        var pilot = W4RecoveryPilot(http, code);
        var response = await pilot.LoginAsync(new("directeur", password));
        Assert.Equal(expectedTenantId, response.Session.School?.TenantId);
        Assert.Equal(code, response.Session.School?.LoginCode);
        Assert.Equal(expectedKind, response.Session.School?.TenantKind);
        pilot.SetDestination(CycleCodes.Collegial, Year);
        Assert.Equal(response.Session.School, (await pilot.GetMeAsync()).School);
        return pilot;
    }

    private static async Task W4RecoveryStageAsync(HttpClient http, Pencil2HttpPilotClient pilot, string value)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "/api/v1/imports/stage?schoolYear=2026%2F2027&targetKind=students&fileName=sample.csv")
        { Content = new StringContent(value) };
        request.Headers.Add(Pencil2HttpHeaders.SchoolCode, pilot.SchoolCode);
        request.Headers.Add(Pencil2HttpHeaders.SessionToken, pilot.SessionToken);
        request.Headers.Add(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
        request.Headers.Add(Pencil2HttpHeaders.AppVersion, pilot.AppVersion);
        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var upload = await response.Content.ReadFromJsonAsync<ImportStagedUploadResponse>();
        Assert.Equal(Year, upload!.SchoolYear);
    }

    // T15 (live host half): after the workstation switches school, a flipped
    // header on the old pilot and a crossed SignalR subscription (new school
    // code + old token) are refused by the server, a change written in the
    // new school never signals the old watcher, and the old school's own
    // watcher still fires for its own write. Desktop-side discard of late
    // results is proven in MultiSchoolSessionTests/TenantDocumentIsolationTests.
    [PostgreSql19Fact]
    public Task W4RecoveryT15CrossedLateSignalAndFlippedHeaderNeverReturnOtherSchool() =>
        WithSchoolsAsync(async (db, host, _, _) =>
        {
            using var httpA = host.GetTestClient();
            using var httpB = host.GetTestClient();
            var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
            var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);
            string tokenA = pilotA.SessionToken!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var ct = timeout.Token;
            var date = new DateOnly(2026, 12, 10);
            var target = new OfficeWatch(OfficeScreen.DailyAbsences, "1APIC-1", date);

            await using var connectionA = OfficeRealtimePostgreSqlTests.Connect(
                host.GetTestServer(), pilotA, CycleCodes.Collegial, Year);
            await connectionA.StartAsync(ct);
            await using var streamA = connectionA.StreamAsync<bool>("Watch", target, ct).GetAsyncEnumerator(ct);
            Assert.True(await streamA.MoveNextAsync());
            Assert.False(streamA.Current);

            // Late response for the previous school: the same pilot presenting
            // the new school's code is refused inside that school and leaves
            // its own session untouched.
            pilotA.SchoolCode = "DEMO-B";
            Pencil2ApiException flipped = await Assert.ThrowsAsync<Pencil2ApiException>(
                () => pilotA.ListStudentsAsync(new(Year)));
            Assert.Equal(HttpStatusCode.Unauthorized, flipped.StatusCode);
            pilotA.SchoolCode = "DEMO-A";
            Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);

            // Crossed sync signal: B's code with A's token never subscribes.
            using var httpCross = host.GetTestClient();
            var crossed = W4RecoveryPilot(httpCross, "DEMO-B", tokenA);
            await using (var crossedConnection = OfficeRealtimePostgreSqlTests.Connect(
                             host.GetTestServer(), crossed, CycleCodes.Collegial, Year))
            {
                await crossedConnection.StartAsync(ct);
                await using var crossedStream = crossedConnection
                    .StreamAsync<bool>("Watch", target, ct).GetAsyncEnumerator(ct);
                await Assert.ThrowsAsync<HubException>(async () =>
                    await crossedStream.MoveNextAsync().AsTask()
                        .WaitAsync(TimeSpan.FromSeconds(20), ct));
            }

            // A change in B must not signal A's watcher; A's own change must.
            Task<bool> nextA = streamA.MoveNextAsync().AsTask();
            await W4RecoverySaveAbsenceAsync(pilotB, "w4-t15-b", 2, date);
            await Assert.ThrowsAsync<TimeoutException>(() =>
                nextA.WaitAsync(TimeSpan.FromMilliseconds(1500), ct));
            Assert.False(nextA.IsCompleted);
            await W4RecoverySaveAbsenceAsync(pilotA, "w4-t15-a", 1, date);
            Assert.True(await nextA.WaitAsync(TimeSpan.FromSeconds(15), ct));
        });

    // T17: suspending B through the registry ends its live session and office
    // stream, login stays generically refused while suspended, A continues,
    // and after reactivation only a fresh login in the new access generation
    // works (the pre-suspension token does not revive).
    [PostgreSql19Fact]
    public Task W4RecoveryT17SuspendedSchoolEndsSessionAndStreamFreshLoginAfterReactivation() =>
        WithSchoolsAsync(async (db, host, _, _) =>
        {
            using var httpA = host.GetTestClient();
            using var httpB = host.GetTestClient();
            var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
            var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var ct = timeout.Token;

            await using var connectionB = OfficeRealtimePostgreSqlTests.Connect(
                host.GetTestServer(), pilotB, CycleCodes.Collegial, Year);
            await connectionB.StartAsync(ct);
            await using var streamB = connectionB
                .StreamAsync<bool>("Watch", new OfficeWatch(OfficeScreen.StudentMovements), ct)
                .GetAsyncEnumerator(ct);
            Assert.True(await streamB.MoveNextAsync());
            Assert.False(streamB.Current);
            Task<bool> nextB = streamB.MoveNextAsync().AsTask();

            await W4RecoveryExecuteAsync(db.RegistryAdmin,
                "UPDATE registry.tenants SET status='Suspended' WHERE login_code_normalized='DEMO-B'");

            Pencil2ApiException suspended = await Assert.ThrowsAsync<Pencil2ApiException>(() => pilotB.GetMeAsync());
            Assert.Equal(HttpStatusCode.ServiceUnavailable, suspended.StatusCode);
            Assert.Equal("TENANT_NOT_ACTIVE", suspended.ErrorCode);
            await W4RecoveryAssertStreamEndsAsync(nextB, ct);

            using var httpDenied = host.GetTestClient();
            var deniedLogin = W4RecoveryPilot(httpDenied, "DEMO-B");
            Pencil2ApiException denied = await Assert.ThrowsAsync<Pencil2ApiException>(
                () => deniedLogin.LoginAsync(new("directeur", Password)));
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            Assert.Equal("INVALID_CREDENTIALS", denied.ErrorCode);

            Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);
            Assert.Equal(NameA, Assert.Single((await pilotA.ListStudentsAsync(new(Year))).Items).FullName);

            await W4RecoveryExecuteAsync(db.RegistryAdmin,
                "UPDATE registry.tenants SET status='Active' WHERE login_code_normalized='DEMO-B'");

            Pencil2ApiException stale = await Assert.ThrowsAsync<Pencil2ApiException>(() => pilotB.GetMeAsync());
            Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);

            using var httpFresh = host.GetTestClient();
            var freshB = await LoginSchoolAsync(httpFresh, "DEMO-B", db.IdB);
            var freshSchool = Assert.IsType<SchoolSessionIdentity>((await freshB.GetMeAsync()).School);
            long generationB = Assert.IsType<long>(await SchoolSqlAsync(db.RegistryAdmin,
                "SELECT access_generation FROM registry.tenants WHERE login_code_normalized='DEMO-B'"));
            Assert.Equal(generationB, freshSchool.AccessGeneration);
            Assert.True(freshSchool.AccessGeneration >= 2);
            Assert.Equal(NameB, Assert.Single((await freshB.ListStudentsAsync(new(Year))).Items).FullName);
            Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);
        });

    // T18: each broken-destination cause for B (incompatible migration
    // history, registry credential resolving to the wrong physical database,
    // runtime role losing CONNECT) is quarantined with the operator-visible
    // TENANT_DESTINATION_UNVERIFIED code, serves no other school's data,
    // leaves A fully working, and recovers live once repaired.
    [PostgreSql19Fact]
    public Task W4RecoveryT18BrokenDestinationQuarantinedPerCauseWhileOtherSchoolContinues() =>
        WithSchoolsAsync(async (db, host, _, _) =>
        {
            var logs = new W4AuditLogSink();
            host.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
            using var httpA = host.GetTestClient();
            using var httpB = host.GetTestClient();
            var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
            var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);
            var builderB = new NpgsqlConnectionStringBuilder(db.SchoolB);
            string databaseB = builderB.Database!;
            string roleB = builderB.Username!;
            W4RecoveryAssertIdentifier(databaseB);
            W4RecoveryAssertIdentifier(roleB);

            const string bogusMigration = "99990101000000_W4RecoveryBogus";
            await W4RecoveryExecuteAsync(db.AdminB,
                $"INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('{bogusMigration}', '10.0.0')");
            try
            {
                Pencil2ApiException broken = await Assert.ThrowsAsync<Pencil2ApiException>(() => pilotB.GetMeAsync());
                Assert.Equal(HttpStatusCode.ServiceUnavailable, broken.StatusCode);
                Assert.Equal("TENANT_DESTINATION_UNVERIFIED", broken.ErrorCode);
                Assert.Contains($"{db.IdB} (schema)", logs.Text, StringComparison.Ordinal);

                using var httpBroken = host.GetTestClient();
                var brokenLogin = W4RecoveryPilot(httpBroken, "DEMO-B");
                Pencil2ApiException brokenSession = await Assert.ThrowsAsync<Pencil2ApiException>(
                    () => brokenLogin.LoginAsync(new("directeur", Password)));
                Assert.Equal(HttpStatusCode.ServiceUnavailable, brokenSession.StatusCode);
                Assert.Equal("TENANT_DESTINATION_UNVERIFIED", brokenSession.ErrorCode);

                Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);
            }
            finally
            {
                await W4RecoveryExecuteAsync(db.AdminB,
                    $"DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '{bogusMigration}'");
            }
            Assert.Equal(db.IdB, (await pilotB.GetMeAsync()).School?.TenantId);

            await W4RecoveryExecuteAsync(db.RegistryAdmin,
                "UPDATE registry.tenants SET credential_ref='ref-a' WHERE login_code_normalized='DEMO-B'");
            try
            {
                using var httpWrong = host.GetTestClient();
                var wrongLogin = W4RecoveryPilot(httpWrong, "DEMO-B");
                Pencil2ApiException wrong = await Assert.ThrowsAsync<Pencil2ApiException>(
                    () => wrongLogin.LoginAsync(new("directeur", Password)));
                Assert.Equal(HttpStatusCode.ServiceUnavailable, wrong.StatusCode);
                Assert.Equal("TENANT_DESTINATION_UNVERIFIED", wrong.ErrorCode);
                Assert.Contains($"{db.IdB} (identity)", logs.Text, StringComparison.Ordinal);
                Assert.Equal(NameA, Assert.Single((await pilotA.ListStudentsAsync(new(Year))).Items).FullName);
            }
            finally
            {
                await W4RecoveryExecuteAsync(db.RegistryAdmin,
                    "UPDATE registry.tenants SET credential_ref='ref-b' WHERE login_code_normalized='DEMO-B'");
            }
            using var httpRecovered = host.GetTestClient();
            var recoveredB = await LoginSchoolAsync(httpRecovered, "DEMO-B", db.IdB);
            var recoveredSchool = Assert.IsType<SchoolSessionIdentity>((await recoveredB.GetMeAsync()).School);
            long generationB = Assert.IsType<long>(await SchoolSqlAsync(db.RegistryAdmin,
                "SELECT access_generation FROM registry.tenants WHERE login_code_normalized='DEMO-B'"));
            Assert.Equal(generationB, recoveredSchool.AccessGeneration);

            await W4RecoveryExecuteAsync(db.AdminB,
                $"REVOKE CONNECT ON DATABASE \"{databaseB}\" FROM \"{roleB}\"");
            try
            {
                using var httpDown = host.GetTestClient();
                var downLogin = W4RecoveryPilot(httpDown, "DEMO-B");
                Pencil2ApiException down = await Assert.ThrowsAsync<Pencil2ApiException>(
                    () => downLogin.LoginAsync(new("directeur", Password)));
                Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
                Assert.Equal("TENANT_DESTINATION_UNVERIFIED", down.ErrorCode);
                Assert.Contains($"{db.IdB} (connection)", logs.Text, StringComparison.Ordinal);
                Assert.DoesNotContain(databaseB, logs.Text, StringComparison.Ordinal);
                Assert.DoesNotContain(roleB, logs.Text, StringComparison.Ordinal);
                Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);
            }
            finally
            {
                await W4RecoveryExecuteAsync(db.AdminB,
                    $"GRANT CONNECT ON DATABASE \"{databaseB}\" TO \"{roleB}\"");
            }
            using var httpBack = host.GetTestClient();
            var backB = await LoginSchoolAsync(httpBack, "DEMO-B", db.IdB);
            Assert.Equal(NameB, Assert.Single((await backB.ListStudentsAsync(new(Year))).Items).FullName);
        });

    // T19: with the routing view unavailable there is no grace period: new
    // school work is refused 503 without resolving any school credential,
    // the live office stream ends, liveness stays green while readiness is
    // red, and work resumes only after the registry is restored and the
    // session revalidates live.
    [PostgreSql19Fact]
    public Task W4RecoveryT19RegistryOutageStopsNewWorkAndStreamsUntilLiveRestore() =>
        WithSchoolsAsync(async (db, host, credentials, _) =>
        {
            using var httpA = host.GetTestClient();
            using var httpB = host.GetTestClient();
            var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
            var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var ct = timeout.Token;

            await using var connectionA = OfficeRealtimePostgreSqlTests.Connect(
                host.GetTestServer(), pilotA, CycleCodes.Collegial, Year);
            await connectionA.StartAsync(ct);
            await using var streamA = connectionA
                .StreamAsync<bool>("Watch", new OfficeWatch(OfficeScreen.StudentMovements), ct)
                .GetAsyncEnumerator(ct);
            Assert.True(await streamA.MoveNextAsync());
            Assert.False(streamA.Current);
            Task<bool> nextA = streamA.MoveNextAsync().AsTask();

            await W4RecoveryExecuteAsync(db.RegistryAdmin,
                "ALTER VIEW registry.routing RENAME TO routing_w4_offline");
            try
            {
                Assert.Equal(HttpStatusCode.OK, (await httpA.GetAsync("/healthz")).StatusCode);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, (await httpA.GetAsync("/readyz")).StatusCode);

                await W4RecoveryAssertStreamEndsAsync(nextA, ct);

                // The stream is dead, so no tick can resolve credentials now:
                // the outage attempts below must not touch any school database.
                int callsBeforeAttempts = credentials.Calls;
                Pencil2ApiException outage = await Assert.ThrowsAsync<Pencil2ApiException>(() => pilotA.GetMeAsync());
                Assert.Equal(HttpStatusCode.ServiceUnavailable, outage.StatusCode);
                Assert.Equal("TENANT_REGISTRY_UNAVAILABLE", outage.ErrorCode);

                using var httpOutage = host.GetTestClient();
                var outageLogin = W4RecoveryPilot(httpOutage, "DEMO-B");
                Pencil2ApiException outageSession = await Assert.ThrowsAsync<Pencil2ApiException>(
                    () => outageLogin.LoginAsync(new("directeur", Password)));
                Assert.Equal(HttpStatusCode.ServiceUnavailable, outageSession.StatusCode);
                Assert.Equal("TENANT_REGISTRY_UNAVAILABLE", outageSession.ErrorCode);
                Assert.Equal(callsBeforeAttempts, credentials.Calls);
            }
            finally
            {
                await W4RecoveryExecuteAsync(db.RegistryAdmin,
                    "ALTER VIEW registry.routing_w4_offline RENAME TO routing");
            }

            Assert.Equal(HttpStatusCode.OK, (await httpA.GetAsync("/readyz")).StatusCode);
            Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);
            using var httpFresh = host.GetTestClient();
            var freshB = await LoginSchoolAsync(httpFresh, "DEMO-B", db.IdB);
            Assert.Equal(NameB, Assert.Single((await freshB.ListStudentsAsync(new(Year))).Items).FullName);
            Assert.NotNull(pilotB.SessionToken);
        });

    // T22: the same own-school results hold with reversed login order and
    // after a full host restart over the persisted registry/databases;
    // sessions issued before the restart still validate, and rows written
    // before it read back only in their own school.
    [PostgreSql19Fact]
    public async Task W4RecoveryT22ReversedOrderAndHostRestartPreserveOwnSchoolResults()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        var root = Directory.CreateTempSubdirectory("pencil2-synthetic-w4-t22-");
        try
        {
            var date = new DateOnly(2026, 12, 10);
            string tokenA = string.Empty;
            string tokenB = string.Empty;
            await using (var host1 = await OpenSchoolHostAsync(db, credentials, root.FullName))
            {
                using var httpB = host1.GetTestClient();
                using var httpA = host1.GetTestClient();
                var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);
                var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
                tokenB = pilotB.SessionToken!;
                tokenA = pilotA.SessionToken!;
                Assert.Equal(NameB, Assert.Single((await pilotB.ListStudentsAsync(new(Year))).Items).FullName);
                Assert.Equal(NameA, Assert.Single((await pilotA.ListStudentsAsync(new(Year))).Items).FullName);
                await W4RecoverySaveAbsenceAsync(pilotB, "w4-t22-b", 2, date);
                await W4RecoverySaveAbsenceAsync(pilotA, "w4-t22-a", 1, date);
            }

            await using (var host2 = await W4RecoveryStartHostAsync(db, credentials, root.FullName))
            {
                using var httpResumed = host2.GetTestClient();
                var resumedA = W4RecoveryPilot(httpResumed, "DEMO-A", tokenA);
                resumedA.SetDestination(CycleCodes.Collegial, Year);
                Assert.Equal(db.IdA, (await resumedA.GetMeAsync()).School?.TenantId);
                Assert.Equal(1, Assert.Single(
                    (await resumedA.GetDailyAbsencesScreenAsync(Year, "1APIC-1", date)).AbsenceDays).Hours);

                using var httpB2 = host2.GetTestClient();
                using var httpA2 = host2.GetTestClient();
                var pilotA2 = await LoginSchoolAsync(httpA2, "DEMO-A", db.IdA);
                var pilotB2 = await LoginSchoolAsync(httpB2, "DEMO-B", db.IdB);
                Assert.NotEqual(tokenB, pilotB2.SessionToken);
                Assert.Equal(2, Assert.Single(
                    (await pilotB2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", date)).AbsenceDays).Hours);
                Assert.Equal(1, Assert.Single(
                    (await pilotA2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", date)).AbsenceDays).Hours);
                Assert.Equal(NameA, Assert.Single((await pilotA2.ListStudentsAsync(new(Year))).Items).FullName);
                Assert.Equal(NameB, Assert.Single((await pilotB2.ListStudentsAsync(new(Year))).Items).FullName);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    // T24: switching school during the live subscription (old session signed
    // out) ends the pinned stream; a reconnect pairing the new school's code
    // with the revoked token is denied on its first tick; the new school's
    // own subscription then receives its own change.
    [PostgreSql19Fact]
    public Task W4RecoveryT24ReconnectAfterSwitchCannotBorrowOtherSchoolStream() =>
        WithSchoolsAsync(async (db, host, _, _) =>
        {
            using var httpA = host.GetTestClient();
            using var httpB = host.GetTestClient();
            var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
            var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);
            string tokenA = pilotA.SessionToken!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var ct = timeout.Token;
            var date = new DateOnly(2026, 12, 10);
            var target = new OfficeWatch(OfficeScreen.DailyAbsences, "1APIC-1", date);

            await using var connectionA = OfficeRealtimePostgreSqlTests.Connect(
                host.GetTestServer(), pilotA, CycleCodes.Collegial, Year);
            await connectionA.StartAsync(ct);
            await using var streamA = connectionA.StreamAsync<bool>("Watch", target, ct).GetAsyncEnumerator(ct);
            Assert.True(await streamA.MoveNextAsync());
            Assert.False(streamA.Current);
            Task<bool> pendingA = streamA.MoveNextAsync().AsTask();

            await pilotA.LogoutAsync();
            Assert.Null(pilotA.SessionToken);
            await W4RecoveryAssertStreamEndsAsync(pendingA, ct);

            using var httpCross = host.GetTestClient();
            var crossed = W4RecoveryPilot(httpCross, "DEMO-B", tokenA);
            await using (var crossedConnection = OfficeRealtimePostgreSqlTests.Connect(
                             host.GetTestServer(), crossed, CycleCodes.Collegial, Year))
            {
                await crossedConnection.StartAsync(ct);
                await using var crossedStream = crossedConnection
                    .StreamAsync<bool>("Watch", target, ct).GetAsyncEnumerator(ct);
                await Assert.ThrowsAsync<HubException>(async () =>
                    await crossedStream.MoveNextAsync().AsTask()
                        .WaitAsync(TimeSpan.FromSeconds(20), ct));
            }

            await using var connectionB = OfficeRealtimePostgreSqlTests.Connect(
                host.GetTestServer(), pilotB, CycleCodes.Collegial, Year);
            await connectionB.StartAsync(ct);
            await using var streamB = connectionB.StreamAsync<bool>("Watch", target, ct).GetAsyncEnumerator(ct);
            Assert.True(await streamB.MoveNextAsync());
            Assert.False(streamB.Current);
            Task<bool> nextB = streamB.MoveNextAsync().AsTask();
            await W4RecoverySaveAbsenceAsync(pilotB, "w4-t24-b", 2, date);
            Assert.True(await nextB.WaitAsync(TimeSpan.FromSeconds(15), ct));
        });

    // T28: a Training space and a Production tenant served by the same host
    // and workstation keep separate accounts (same user id/name, different
    // passwords), staged files and databases; each session carries its own
    // TenantKind into the document pin, and a tenant kind cannot be converted
    // in place. Arabic mark rendering itself is desktop-proven
    // (TenantDocumentIsolationTests, MultiSchoolSessionTests).
    [PostgreSql19Fact]
    public async Task W4RecoveryT28TrainingAndProductionOnSameHostStayIndependent()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        var root = Directory.CreateTempSubdirectory("pencil2-synthetic-w4-t28-");
        try
        {
            await using var host = await W4RecoveryStartHostAsync(db, credentials, root.FullName);
            await W4RecoveryRegisterKindAsync(db.RegistryAdmin, db.IdA, "DEMO-A", "Training",
                db.SchoolA, "ref-a", schoolCodeNormalized: null);
            await W4RecoveryRegisterKindAsync(db.RegistryAdmin, db.IdB, "DEMO-B", "Production",
                db.SchoolB, "ref-b", schoolCodeNormalized: "SCH-B-PROD");
            var hasher = host.Services.GetRequiredService<IPasswordHasher>();
            await PrepareSchoolAsync(db.AdminA, NameA, "logo-a", hasher.Hash(W4RecoveryTrainingPassword));
            await PrepareSchoolAsync(db.AdminB, NameB, "logo-b", hasher.Hash(W4RecoveryProductionPassword));

            using var httpTraining = host.GetTestClient();
            using var httpProduction = host.GetTestClient();
            var training = await W4RecoveryLoginKindAsync(httpTraining, "DEMO-A", db.IdA,
                "Training", W4RecoveryTrainingPassword);
            var production = await W4RecoveryLoginKindAsync(httpProduction, "DEMO-B", db.IdB,
                "Production", W4RecoveryProductionPassword);
            Assert.NotEqual(training.SessionToken, production.SessionToken);

            using var httpCross = host.GetTestClient();
            var cross = W4RecoveryPilot(httpCross, "DEMO-B");
            Pencil2ApiException crossDenied = await Assert.ThrowsAsync<Pencil2ApiException>(
                () => cross.LoginAsync(new("directeur", W4RecoveryTrainingPassword)));
            Assert.Equal(HttpStatusCode.Unauthorized, crossDenied.StatusCode);

            var trainingSchool = Assert.IsType<SchoolSessionIdentity>((await training.GetMeAsync()).School);
            var productionSchool = Assert.IsType<SchoolSessionIdentity>((await production.GetMeAsync()).School);
            var trainingIdentity = (await training.GetSchoolIdentityAsync()).Identity;
            var productionIdentity = (await production.GetSchoolIdentityAsync()).Identity;
            Assert.Equal(NameA, trainingIdentity.SchoolName);
            Assert.Equal(NameB, productionIdentity.SchoolName);
            var trainingPin = DocumentBrandingSnapshot.FromIdentity(trainingIdentity)
                .WithTenantPin(db.IdA, "DEMO-A", trainingSchool.AccessGeneration);
            Assert.True(trainingPin.MatchesTenantPin(db.IdA, "DEMO-A", trainingSchool.AccessGeneration));
            Assert.False(trainingPin.MatchesTenantPin(db.IdB, "DEMO-B", productionSchool.AccessGeneration));

            var date = new DateOnly(2026, 12, 10);
            await W4RecoverySaveAbsenceAsync(training, "w4-t28-training", 2, date);
            Assert.Equal(1L, await SchoolSqlAsync(db.AdminA, "SELECT count(*) FROM absence_days"));
            Assert.Equal(0L, await SchoolSqlAsync(db.AdminB, "SELECT count(*) FROM absence_days"));
            Assert.Equal(NameB, Assert.Single((await production.ListStudentsAsync(new(Year))).Items).FullName);

            await W4RecoveryStageAsync(httpTraining, training, NameA);
            await W4RecoveryStageAsync(httpProduction, production, NameB);
            string[] files = Directory.GetFiles(root.FullName, "*", SearchOption.AllDirectories);
            string trainingPath = Assert.Single(files, path => File.ReadAllText(path) == NameA);
            string productionPath = Assert.Single(files, path => File.ReadAllText(path) == NameB);
            Assert.NotEqual(Path.GetDirectoryName(trainingPath), Path.GetDirectoryName(productionPath));

            PostgresException conversion = await Assert.ThrowsAsync<PostgresException>(() =>
                W4RecoveryExecuteAsync(db.RegistryAdmin,
                    "UPDATE registry.tenants SET tenant_kind='Production' WHERE login_code_normalized='DEMO-A'"));
            Assert.Equal("42501", conversion.SqlState);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
