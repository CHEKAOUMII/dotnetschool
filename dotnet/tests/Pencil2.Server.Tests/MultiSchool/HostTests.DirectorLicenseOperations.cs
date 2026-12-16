// Director-license operations journey on the full synthetic host:
// two distinct director identities open office sessions in two tenants,
// a failed registry fails the school plane closed while the director
// plane stays up, and a cutoff for tenant A ends only A's existing
// session and office watch while neighbour B stays functional.
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tenancy;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

public sealed partial class HostTests
{
    [MultiSchoolPostgreSqlFact]
    public async Task DirectorLicenseOperationsTwoDirectorsWatchCutoffNeighbourAndRegistryOutage()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        var assembly = typeof(DirectorLicenseHost).Assembly;
        const string prefix = "Pencil2.Server.DirectorLicensing.";
        var steps = new List<DirectorLicenseFeatureMigration>();
        foreach (string name in assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
                     .OrderBy(n => n.EndsWith("00-core.sql", StringComparison.Ordinal) ? 0 :
                         n.EndsWith("17-guards.sql", StringComparison.Ordinal) ? 2 : 1)
                     .ThenBy(n => n, StringComparer.Ordinal))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            steps.Add(new(name[prefix.Length..], (await reader.ReadToEndAsync()).ReplaceLineEndings("\n")));
        }

        Assert.NotEmpty(steps);
        await using (var connection = new NpgsqlConnection(db.RegistryAdmin))
        {
            await connection.OpenAsync();
            await DirectorLicenseRegistrySchema.MigrateAsync(connection, steps);
            await DirectorLicenseRegistrySchema.MigrateAsync(connection, steps);
        }

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["InputProtection:DeploymentId"] = Guid.NewGuid().ToString();
        builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Tenancy:SubscriptionEnforcementEnabled"] = "true";
        builder.Configuration["DirectorLicensing:Enabled"] = "true";
        builder.Configuration["DirectorLicensing:TrialSchoolSessionsEnabled"] = "true";
        builder.Configuration["DirectorLicensing:Identity:Delivery"] = "Synthetic";
        builder.Configuration["DirectorLicensing:Identity:Environment"] = "Testing";
        static string Pooled(string connection) => new NpgsqlConnectionStringBuilder(connection) { Pooling = true, MaxPoolSize = 12 }.ConnectionString;
        foreach (string setting in new[] { "PENCIL2_IDENTITY_CS", "PENCIL2_OWNER_CS", "PENCIL2_ENTITLEMENT_READER_CS", "PENCIL2_REPORTS_CS" })
        {
            builder.Configuration[setting] = Pooled(db.RegistryAdmin);
        }

        string root = Wave11NewStorageRoot();
        try
        {
            await using WebApplication host = SyntheticSchoolHost.Build(builder, Pooled(db.RegistryReader),
                new TestCredentials(Pooled(db.SchoolA), Pooled(db.SchoolB)), root);
            await host.StartAsync();
            await using NpgsqlDataSource registry = NpgsqlDataSource.Create(db.RegistryAdmin);
            await using NpgsqlDataSource schoolA = NpgsqlDataSource.Create(db.AdminA);
            await using NpgsqlDataSource schoolB = NpgsqlDataSource.Create(db.AdminB);

            using HttpClient clientA = host.GetTestClient();
            using HttpClient clientB = host.GetTestClient();
            clientA.DefaultRequestHeaders.Add(Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
            clientB.DefaultRequestHeaders.Add(Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);

            Guid directorA = await OpsRegisterDirectorAsync(host, clientA, "Ops Director A", "ops-director-a@example.test");
            Guid directorB = await OpsRegisterDirectorAsync(host, clientB, "Ops Director B", "ops-director-b@example.test");
            Assert.NotEqual(directorA, directorB);

            Guid assignmentA = await OpsSeedAssignmentAsync(clientA, registry, directorA, db.IdA,
                "LOGIN-A", "0001E", db.SchoolADatabaseName, "ref-a");
            Assert.Equal(0, await OpsActivateTickAsync(registry, db, schoolA, schoolB));
            Assert.Equal(HttpStatusCode.Forbidden,
                (await clientA.PostAsync(OpsAssignmentOpenPath(assignmentA), null)).StatusCode);
            await OpsInsertPaidLicenseAsync(registry, directorA);
            Assert.Equal(1, await OpsActivateTickAsync(registry, db, schoolA, schoolB));
            Assert.Equal(0, await OpsActivateTickAsync(registry, db, schoolA, schoolB));

            Guid assignmentB = await OpsSeedAssignmentAsync(clientB, registry, directorB, db.IdB,
                "LOGIN-B", "0002E", db.SchoolBDatabaseName, "ref-b");
            Assert.Equal(HttpStatusCode.Forbidden,
                (await clientB.PostAsync(OpsAssignmentOpenPath(assignmentB), null)).StatusCode);
            await OpsInsertPaidLicenseAsync(registry, directorB);
            Assert.Equal(1, await OpsActivateTickAsync(registry, db, schoolA, schoolB));
            Assert.Equal(0, await OpsActivateTickAsync(registry, db, schoolA, schoolB));

            Assert.Equal(HttpStatusCode.NotFound,
                (await clientA.PostAsync(OpsAssignmentOpenPath(assignmentB), null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await clientB.PostAsync(OpsAssignmentOpenPath(assignmentA), null)).StatusCode);

            (string tokenA, long userA) = await OpsOpenAssignmentAsync(clientA, assignmentA, "LOGIN-A");
            (string tokenB, long userB) = await OpsOpenAssignmentAsync(clientB, assignmentB, "LOGIN-B");
            Assert.NotEqual(tokenA, tokenB);

            Assert.Equal(HttpStatusCode.OK, await OpsMeStatusAsync(clientA, "LOGIN-A", tokenA));
            Assert.Equal(HttpStatusCode.OK, await OpsMeStatusAsync(clientB, "LOGIN-B", tokenB));
            Assert.Equal(HttpStatusCode.Unauthorized, await OpsMeStatusAsync(clientA, "LOGIN-B", tokenA));
            Assert.Equal(HttpStatusCode.Unauthorized, await OpsMeStatusAsync(clientB, "LOGIN-A", tokenB));

            Assert.Equal(assignmentA, Assert.Single(await OpsAssignmentIdsAsync(clientA)));
            Assert.Equal(assignmentB, Assert.Single(await OpsAssignmentIdsAsync(clientB)));

            var validator = new DirectorSchoolSessionAssignmentValidator(registry, TimeProvider.System);
            Assert.Equal(assignmentA, await validator.CurrentOfficeSponsorAsync(db.IdA, userA, CancellationToken.None));
            Assert.Equal(assignmentB, await validator.CurrentOfficeSponsorAsync(db.IdB, userB, CancellationToken.None));

            await OpsWatchFirstTickAsync(host, "LOGIN-A", tokenA);
            await OpsWatchFirstTickAsync(host, "LOGIN-B", tokenB);

            using HttpClient probe = host.GetTestClient();
            await OpsAssertWatchDiesAfterAsync(host, "LOGIN-A", tokenA, async () =>
            {
                await OpsRenameRoutingViewAsync(db.RegistryAdmin, broken: true);
                Assert.Equal(HttpStatusCode.OK, (await probe.GetAsync("/healthz")).StatusCode);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, (await probe.GetAsync("/readyz")).StatusCode);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, await OpsMeStatusAsync(clientA, "LOGIN-A", tokenA));
                Assert.Equal(HttpStatusCode.ServiceUnavailable, await OpsMeStatusAsync(clientB, "LOGIN-B", tokenB));
                Assert.Equal(assignmentA, Assert.Single(await OpsAssignmentIdsAsync(clientA)));
            }, () => OpsRenameRoutingViewAsync(db.RegistryAdmin, broken: false));

            Assert.Equal(HttpStatusCode.OK, (await probe.GetAsync("/readyz")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, await OpsMeStatusAsync(clientA, "LOGIN-A", tokenA));
            Assert.Equal(HttpStatusCode.OK, await OpsMeStatusAsync(clientB, "LOGIN-B", tokenB));
            await OpsWatchFirstTickAsync(host, "LOGIN-A", tokenA);

            await OpsAssertWatchDiesAfterAsync(host, "LOGIN-A", tokenA, async () =>
            {
                await using var cutoff = registry.CreateCommand("""
                    UPDATE director.assignments SET ends_at=now(),status='Ending',version=version+1 WHERE id=@id
                    """);
                cutoff.Parameters.AddWithValue("id", assignmentA);
                await cutoff.ExecuteNonQueryAsync();
            });

            Assert.Equal(HttpStatusCode.Forbidden, await OpsMeStatusAsync(clientA, "LOGIN-A", tokenA));
            Assert.Empty(await OpsAssignmentIdsAsync(clientA));
            Assert.Equal(HttpStatusCode.Forbidden,
                (await clientA.PostAsync(OpsAssignmentOpenPath(assignmentA), null)).StatusCode);
            Assert.Null(await validator.CurrentOfficeSponsorAsync(db.IdA, userA, CancellationToken.None));

            Assert.Equal(HttpStatusCode.OK, await OpsMeStatusAsync(clientB, "LOGIN-B", tokenB));
            Assert.Equal(assignmentB, Assert.Single(await OpsAssignmentIdsAsync(clientB)));
            Assert.Equal(assignmentB, await validator.CurrentOfficeSponsorAsync(db.IdB, userB, CancellationToken.None));
            (string tokenB2, _) = await OpsOpenAssignmentAsync(clientB, assignmentB, "LOGIN-B");
            Assert.Equal(HttpStatusCode.OK, await OpsMeStatusAsync(clientB, "LOGIN-B", tokenB2));
            await OpsWatchFirstTickAsync(host, "LOGIN-B", tokenB);
            Assert.Equal(HttpStatusCode.Unauthorized, await OpsMeStatusAsync(clientA, "LOGIN-B", tokenA));
        }
        finally
        {
            Wave11DeleteStorageRoot(root);
        }
    }

    private static async Task<Guid> OpsRegisterDirectorAsync(WebApplication host, HttpClient client,
        string fullName, string contact)
    {
        const string password = "Synthetic-Director-2026!";
        using HttpResponseMessage register = await client.PostAsJsonAsync("/api/v1/director/accounts",
            new { fullName, contact, password });
        register.EnsureSuccessStatusCode();
        var delivery = Assert.IsType<DirectorIdentitySyntheticDelivery>(
            host.Services.GetRequiredService<IDirectorContactDelivery>());
        Assert.True(delivery.TryGetCode(contact, "Verify", out string? code));
        using HttpResponseMessage verify = await client.PostAsJsonAsync("/api/v1/director/verify", new { contact, code });
        verify.EnsureSuccessStatusCode();
        using HttpResponseMessage login = await client.PostAsJsonAsync("/api/v1/director/login", new { contact, password });
        login.EnsureSuccessStatusCode();
        JsonElement loginResult = await login.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", loginResult.GetProperty("token").GetString());
        return loginResult.GetProperty("directorId").GetGuid();
    }

    private static async Task<Guid> OpsSeedAssignmentAsync(HttpClient client, NpgsqlDataSource registry,
        Guid directorId, Guid tenantId, string loginCode, string schoolCode, string databaseName, string credentialRef)
    {
        var invitation = DirectorInvitationCode.Generate();
        await using (var seed = registry.CreateCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,school_code_normalized,
                school_code_verified_at,display_name,status,cluster_id,database_name,credential_ref)
              VALUES (@tenant,@login,'Production',@schoolCode,now(),'Ops School','AwaitingActivation','synthetic',@database,@reference);
            INSERT INTO director.school_profiles(tenant_id,school_code,school_name,academy,directorate,cycles)
              VALUES (@tenant,@schoolCode,'Ops School','Academy','District','{primary}');
            INSERT INTO director.school_requests(id,director_id,tenant_id,kind,school_code,school_name,academy,directorate,cycles,status)
              VALUES (@request,@director,@tenant,'NewSchool',@schoolCode,'Ops School','Academy','District','{primary}','InvitationReady');
            INSERT INTO director.provisioning_operations(id,school_request_id,tenant_id,director_id,school_code,status,current_step)
              VALUES (@operation,@request,@tenant,@director,@schoolCode,'InvitationReady','IssueInvitation');
            INSERT INTO director.invitations(id,provisioning_operation_id,school_request_id,tenant_id,expected_director_id,
                code_fingerprint,status,issued_at,expires_at)
              VALUES (gen_random_uuid(),@operation,@request,@tenant,@director,@hash,'Issued',now(),now()+interval '1 day');
            """))
        {
            seed.Parameters.AddWithValue("tenant", tenantId);
            seed.Parameters.AddWithValue("login", loginCode);
            seed.Parameters.AddWithValue("schoolCode", schoolCode);
            seed.Parameters.AddWithValue("database", databaseName);
            seed.Parameters.AddWithValue("reference", credentialRef);
            seed.Parameters.AddWithValue("director", directorId);
            seed.Parameters.AddWithValue("request", Guid.NewGuid());
            seed.Parameters.AddWithValue("operation", Guid.NewGuid());
            seed.Parameters.AddWithValue("hash", invitation.FingerprintHex);
            await seed.ExecuteNonQueryAsync();
        }

        using var redeem = await client.PostAsJsonAsync("/api/v1/director/invitations/redeem", new { code = invitation.Code });
        redeem.EnsureSuccessStatusCode();
        return (await redeem.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("assignmentId").GetGuid();
    }

    private static async Task OpsInsertPaidLicenseAsync(NpgsqlDataSource registry, Guid directorId)
    {
        await using var license = registry.CreateCommand("""
            INSERT INTO director.licenses(director_id,kind,starts_at,ends_at,operation_id)
            VALUES (@director,'Paid',now(),now()+interval '1 year',gen_random_uuid())
            """);
        license.Parameters.AddWithValue("director", directorId);
        await license.ExecuteNonQueryAsync();
    }

    private static Task<int> OpsActivateTickAsync(NpgsqlDataSource registry, MultiSchoolFixture db,
        NpgsqlDataSource schoolA, NpgsqlDataSource schoolB) =>
        DirectorFirstActivation.RunAsync(registry,
            (key, _) => Task.FromResult<NpgsqlDataSource?>(key == db.IdA ? schoolA : key == db.IdB ? schoolB : null),
            TimeProvider.System, CancellationToken.None);

    private static string OpsAssignmentOpenPath(Guid assignmentId) =>
        $"/api/v1/director/assignments/{assignmentId}/open";

    private static async Task<(string Token, long LocalUserId)> OpsOpenAssignmentAsync(HttpClient client,
        Guid assignmentId, string expectedLoginCode)
    {
        using var open = await client.PostAsync(OpsAssignmentOpenPath(assignmentId), null);
        open.EnsureSuccessStatusCode();
        var session = await open.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expectedLoginCode, session.GetProperty("schoolCode").GetString());
        return (session.GetProperty("sessionToken").GetString()!, session.GetProperty("localUserId").GetInt64());
    }

    private static async Task<IReadOnlyList<Guid>> OpsAssignmentIdsAsync(HttpClient client)
    {
        var assignments = await client.GetFromJsonAsync<JsonElement>("/api/v1/director/assignments");
        return assignments.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid()).ToList();
    }

    private static async Task<HttpStatusCode> OpsMeStatusAsync(HttpClient client, string schoolCode, string token)
    {
        using var me = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        me.Headers.Add(Pencil2HttpHeaders.SchoolCode, schoolCode);
        me.Headers.Add(Pencil2HttpHeaders.SessionToken, token);
        using var response = await client.SendAsync(me);
        return response.StatusCode;
    }

    private static async Task OpsRenameRoutingViewAsync(string registryAdmin, bool broken)
    {
        await using var connection = new NpgsqlConnection(registryAdmin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(broken
            ? "ALTER VIEW registry.routing RENAME TO offline"
            : "ALTER VIEW registry.offline RENAME TO routing", connection);
        await command.ExecuteNonQueryAsync();
    }

    private static Pencil2HttpPilotClient OpsWatchPilot(HttpClient http, string loginCode, string token)
    {
        var pilot = new Pencil2HttpPilotClient(http)
        {
            AppVersion = Pencil2HttpHeaders.SyntheticTenantVersion,
            SchoolCode = loginCode,
            SessionToken = token,
        };
        pilot.SetDestination(CycleCodes.Collegial, Year);
        return pilot;
    }

    private static async Task OpsWatchFirstTickAsync(WebApplication host, string loginCode, string token)
    {
        using var http = host.GetTestClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        CancellationToken ct = timeout.Token;
        await using var connection = OfficeRealtimePostgreSqlTests.Connect(
            host.GetTestServer(), OpsWatchPilot(http, loginCode, token), CycleCodes.Collegial, Year);
        await connection.StartAsync(ct);
        await using var stream = connection
            .StreamAsync<bool>("Watch", new OfficeWatch(OfficeScreen.StudentMovements), ct)
            .GetAsyncEnumerator(ct);
        Assert.True(await stream.MoveNextAsync());
        Assert.False(stream.Current);
    }

    private static async Task OpsAssertWatchDiesAfterAsync(WebApplication host, string loginCode, string token,
        Func<Task> breakage, Func<Task>? recovery = null)
    {
        using var http = host.GetTestClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        CancellationToken ct = timeout.Token;
        await using var connection = OfficeRealtimePostgreSqlTests.Connect(
            host.GetTestServer(), OpsWatchPilot(http, loginCode, token), CycleCodes.Collegial, Year);
        await connection.StartAsync(ct);
        await using var stream = connection
            .StreamAsync<bool>("Watch", new OfficeWatch(OfficeScreen.StudentMovements), ct)
            .GetAsyncEnumerator(ct);
        Assert.True(await stream.MoveNextAsync());
        Assert.False(stream.Current);
        Task<bool> next = stream.MoveNextAsync().AsTask();
        try
        {
            await breakage();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await Assert.ThrowsAsync<HubException>(() => next.WaitAsync(deadline.Token));
        }
        finally
        {
            if (recovery is not null)
            {
                await recovery();
            }
        }
    }
}
