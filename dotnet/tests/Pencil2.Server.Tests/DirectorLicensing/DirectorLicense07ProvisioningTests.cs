using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Server.DirectorLicensing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Unit 07 (school provisioning + personal invitation redemption), cases
/// V09/V10/V28 in part: an Approved new-school request is provisioned outside
/// HTTP by the trusted provisioner; here the seeded InvitationReady state is
/// redeemed through the personal session path. The bound verified director
/// consumes the code exactly once (assignment/request/operation/event move
/// atomically, no local password or local user is created), a lost-response
/// replay by the same director returns the same assignment, and wrong,
/// unverified, expired or not-ready presentations change nothing. Live
/// PostgreSQL tests use the disposable multi-school fixture registry and
/// apply the shipped Provisioning.sql; HTTP-only tests never open a database.
/// </summary>
public sealed class DirectorLicense07ProvisioningTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private static readonly string[] TestCycles = ["Secondary"];
    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void V10InvitationCodeRoundTripsFingerprintAndRejectsMalformedCodes()
    {
        (string code, string fingerprint) = DirectorInvitationCode.Generate();

        Assert.Equal(43, code.Length);
        Assert.True(DirectorInvitationCode.TryComputeFingerprintHex(code, out string? computed));
        Assert.Equal(fingerprint, computed);
        Assert.NotEqual(code, fingerprint);

        Assert.False(DirectorInvitationCode.TryComputeFingerprintHex(null, out _));
        Assert.False(DirectorInvitationCode.TryComputeFingerprintHex(string.Empty, out _));
        Assert.False(DirectorInvitationCode.TryComputeFingerprintHex("too-short", out _));
        Assert.False(DirectorInvitationCode.TryComputeFingerprintHex(fingerprint, out _));
        Assert.False(DirectorInvitationCode.TryComputeFingerprintHex(code + "=", out _));
        Assert.True(DirectorInvitationCode.IsExpired(T0.AddHours(1), T0.AddHours(1)));
        Assert.False(DirectorInvitationCode.IsExpired(T0.AddHours(1), T0.AddMinutes(59)));
        Assert.True(DirectorInvitationCode.IsExpired(T0.AddHours(1), T0.AddHours(2)));
    }

    [Fact]
    public void V10WebModuleContainsNoDdlAndMapsAbsoluteRedeemRoute()
    {
        string module = ReadSourceFile("DirectorProvisioningModule.cs");
        string code = ReadSourceFile("DirectorInvitationCode.cs");

        Assert.DoesNotContain("CREATE TABLE", module + code, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", module + code, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ALTER TABLE", module + code, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP TABLE", module + code, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/api/v1/director/invitations/redeem", module, StringComparison.Ordinal);
    }

    [Fact]
    public async Task V10RedeemWithoutVerifiedSessionIs401()
    {
        await using WebApplication app = await BuildHostAsync(withDatabase: false, T0);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage response = await PostRedeemAsync(client, code: "anything", directorId: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task V10RedeemWithEmptyCodeIs422BeforeAnyDatabaseAccess()
    {
        await using WebApplication app = await BuildHostAsync(withDatabase: false, T0);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage response = await PostRedeemAsync(client, code: "  ", directorId: Guid.NewGuid());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task V10RedeemWithoutRegistryIs503AndSessionFallbackResolvesActor()
    {
        // No parent Items entry: the IDirectorSessions fallback must supply
        // the actor (never the JSON body), then the missing registry is 503.
        await using WebApplication app = await BuildHostAsync(withDatabase: false, T0);
        using HttpClient client = app.GetTestServer().CreateClient();
        (string code, _) = DirectorInvitationCode.Generate();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/director/invitations/redeem")
        {
            Content = JsonContent(code),
        };
        request.Headers.Add("X-Session-Director-Id", Guid.NewGuid().ToString("D"));
        HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V10RedeemByBoundVerifiedDirectorCreatesSingleVerifiedAssignmentAndCompletesRequest()
    {
        MultiSchoolFixture fixture = await cluster.GetAsync();
        await using NpgsqlDataSource dataSource = NpgsqlDataSource.Create(fixture.RegistryAdmin);
        await using NpgsqlConnection connection = await OpenAsync(dataSource);
        Seed seed = await SeedAsync(connection, boundDirectorSelector: "A");

        var redeemer = new DirectorInvitationRedeemer(dataSource, new TestClock(T0.AddMinutes(1)));
        DirectorInvitationRedeemResult result = await redeemer.RedeemAsync(seed.DirectorA, seed.Code);

        Assert.Equal(DirectorInvitationRedeemStatus.Redeemed, result.Status);
        Assert.NotNull(result.AssignmentId);
        Assert.Equal(seed.TenantId, await ScalarGuidAsync(connection,
            "SELECT tenant_id FROM director.assignments WHERE id = @id", ("id", result.AssignmentId!.Value)));
        Assert.Equal(seed.DirectorA, await ScalarGuidAsync(connection,
            "SELECT director_id FROM director.assignments WHERE id = @id", ("id", result.AssignmentId.Value)));
        Assert.Equal("Verified", await ScalarStringAsync(connection,
            "SELECT status FROM director.assignments WHERE id = @id", ("id", result.AssignmentId.Value)));
        Assert.Equal(DBNull.Value, await ScalarAsync(connection,
            "SELECT local_user_id FROM director.assignments WHERE id = @id", ("id", result.AssignmentId.Value)));
        Assert.Equal("Completed", await ScalarStringAsync(connection,
            "SELECT status FROM director.school_requests WHERE id = @id", ("id", seed.RequestId)));
        Assert.Equal(2L, await ScalarLongAsync(connection,
            "SELECT revision FROM director.school_requests WHERE id = @id", ("id", seed.RequestId)));
        Assert.Equal("Consumed", await ScalarStringAsync(connection,
            "SELECT status FROM director.invitations WHERE id = @id", ("id", seed.InvitationId)));
        Assert.Equal(seed.DirectorA.ToString("D"), await ScalarStringAsync(connection,
            "SELECT consumed_by::text FROM director.invitations WHERE id = @id", ("id", seed.InvitationId)));
        Assert.Equal("Completed", await ScalarStringAsync(connection,
            "SELECT status FROM director.provisioning_operations WHERE id = @id", ("id", seed.OperationId)));
        Assert.Equal(1L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM director.events WHERE kind = 'director.invitation.redeemed' AND resource_id = @id",
            ("id", result.AssignmentId.Value)));
        Assert.Equal(1L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM director.assignments WHERE tenant_id = @tenant_id",
            ("tenant_id", seed.TenantId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V10LostResponseReplayBySameDirectorReturnsSameAssignmentWithoutDuplicating()
    {
        MultiSchoolFixture fixture = await cluster.GetAsync();
        await using NpgsqlDataSource dataSource = NpgsqlDataSource.Create(fixture.RegistryAdmin);
        await using NpgsqlConnection connection = await OpenAsync(dataSource);
        Seed seed = await SeedAsync(connection, boundDirectorSelector: "A");
        var redeemer = new DirectorInvitationRedeemer(dataSource, new TestClock(T0.AddMinutes(1)));

        DirectorInvitationRedeemResult first = await redeemer.RedeemAsync(seed.DirectorA, seed.Code);
        DirectorInvitationRedeemResult replay = await redeemer.RedeemAsync(seed.DirectorA, seed.Code);

        Assert.Equal(DirectorInvitationRedeemStatus.Redeemed, first.Status);
        Assert.Equal(DirectorInvitationRedeemStatus.AlreadyRedeemedBySameDirector, replay.Status);
        Assert.Equal(first.AssignmentId, replay.AssignmentId);
        Assert.Equal(1L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM director.assignments WHERE tenant_id = @tenant_id",
            ("tenant_id", seed.TenantId)));
        Assert.Equal(1L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM director.events WHERE kind = 'director.invitation.redeemed' AND resource_id = @id",
            ("id", first.AssignmentId!.Value)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V10WrongUnknownAndExpiredCodesAreRejectedUnchanged()
    {
        MultiSchoolFixture fixture = await cluster.GetAsync();
        await using NpgsqlDataSource dataSource = NpgsqlDataSource.Create(fixture.RegistryAdmin);
        await using NpgsqlConnection connection = await OpenAsync(dataSource);
        var redeemer = new DirectorInvitationRedeemer(dataSource, new TestClock(T0.AddMinutes(1)));
        Seed seed = await SeedAsync(connection, boundDirectorSelector: "A");
        Seed expired = await SeedAsync(connection, boundDirectorSelector: "A", expiresAt: T0);

        DirectorInvitationRedeemResult wrongDirector = await redeemer.RedeemAsync(seed.DirectorC, seed.Code);
        (string unknownCode, _) = DirectorInvitationCode.Generate();
        DirectorInvitationRedeemResult unknown = await redeemer.RedeemAsync(seed.DirectorA, unknownCode);
        DirectorInvitationRedeemResult expiredResult = await redeemer.RedeemAsync(expired.DirectorA, expired.Code);

        Assert.Equal(DirectorInvitationRedeemStatus.WrongDirector, wrongDirector.Status);
        Assert.Equal(DirectorInvitationRedeemStatus.InvalidCode, unknown.Status);
        Assert.Equal(DirectorInvitationRedeemStatus.InvalidCode, expiredResult.Status);
        Assert.Equal("Issued", await ScalarStringAsync(connection,
            "SELECT status FROM director.invitations WHERE id = @id", ("id", seed.InvitationId)));
        Assert.Equal(0L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM director.assignments WHERE tenant_id = @tenant_id",
            ("tenant_id", seed.TenantId)));
        Assert.Equal("InvitationReady", await ScalarStringAsync(connection,
            "SELECT status FROM director.school_requests WHERE id = @id", ("id", seed.RequestId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V10UnverifiedBoundDirectorIsRejectedAndCodeStaysIssued()
    {
        MultiSchoolFixture fixture = await cluster.GetAsync();
        await using NpgsqlDataSource dataSource = NpgsqlDataSource.Create(fixture.RegistryAdmin);
        await using NpgsqlConnection connection = await OpenAsync(dataSource);
        Seed seed = await SeedAsync(connection, boundDirectorSelector: "B");
        var redeemer = new DirectorInvitationRedeemer(dataSource, new TestClock(T0.AddMinutes(1)));

        DirectorInvitationRedeemResult result = await redeemer.RedeemAsync(seed.DirectorB, seed.Code);

        Assert.Equal(DirectorInvitationRedeemStatus.AccountNotVerified, result.Status);
        Assert.Equal("Issued", await ScalarStringAsync(connection,
            "SELECT status FROM director.invitations WHERE id = @id", ("id", seed.InvitationId)));
        Assert.Equal(0L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM director.assignments WHERE tenant_id = @tenant_id",
            ("tenant_id", seed.TenantId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V10RequestNotInvitationReadyIsNotRedeemable()
    {
        MultiSchoolFixture fixture = await cluster.GetAsync();
        await using NpgsqlDataSource dataSource = NpgsqlDataSource.Create(fixture.RegistryAdmin);
        await using NpgsqlConnection connection = await OpenAsync(dataSource);
        Seed seed = await SeedAsync(connection, boundDirectorSelector: "A",
            requestStatus: "Provisioning", operationStatus: "Provisioning");
        var redeemer = new DirectorInvitationRedeemer(dataSource, new TestClock(T0.AddMinutes(1)));

        DirectorInvitationRedeemResult result = await redeemer.RedeemAsync(seed.DirectorA, seed.Code);

        Assert.Equal(DirectorInvitationRedeemStatus.NotReady, result.Status);
        Assert.Equal("Issued", await ScalarStringAsync(connection,
            "SELECT status FROM director.invitations WHERE id = @id", ("id", seed.InvitationId)));
        Assert.Equal(0L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM director.assignments WHERE tenant_id = @tenant_id",
            ("tenant_id", seed.TenantId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V10ConcurrentRedeemSameCodeProducesExactlyOneAssignment()
    {
        MultiSchoolFixture fixture = await cluster.GetAsync();
        await using NpgsqlDataSource dataSource = NpgsqlDataSource.Create(fixture.RegistryAdmin);
        await using NpgsqlConnection connection = await OpenAsync(dataSource);
        Seed seed = await SeedAsync(connection, boundDirectorSelector: "A");
        var redeemer = new DirectorInvitationRedeemer(dataSource, new TestClock(T0.AddMinutes(1)));

        DirectorInvitationRedeemResult[] results = await Task.WhenAll(
            redeemer.RedeemAsync(seed.DirectorA, seed.Code),
            redeemer.RedeemAsync(seed.DirectorA, seed.Code));

        Assert.All(results, result => Assert.NotNull(result.AssignmentId));
        Assert.Equal(results[0].AssignmentId, results[1].AssignmentId);
        Assert.Equal(1, results.Count(result =>
            result.Status == DirectorInvitationRedeemStatus.Redeemed));
        Assert.Equal(1L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM director.assignments WHERE tenant_id = @tenant_id",
            ("tenant_id", seed.TenantId)));
        Assert.Equal(1L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM director.events WHERE kind = 'director.invitation.redeemed' AND resource_id = @id",
            ("id", results[0].AssignmentId!.Value)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V10HttpRedeemReturnsAssignmentIdOnlyForBoundDirector()
    {
        MultiSchoolFixture fixture = await cluster.GetAsync();
        await using NpgsqlDataSource dataSource = NpgsqlDataSource.Create(fixture.RegistryAdmin);
        await using NpgsqlConnection connection = await OpenAsync(dataSource);
        Seed seed = await SeedAsync(connection, boundDirectorSelector: "A");

        await using WebApplication app = await BuildHostAsync(withDatabase: true, T0.AddMinutes(1), dataSource);
        using HttpClient client = app.GetTestServer().CreateClient();

        HttpResponseMessage wrongDirector = await PostRedeemAsync(client, seed.Code, seed.DirectorC);
        Assert.Equal(HttpStatusCode.NotFound, wrongDirector.StatusCode);

        HttpResponseMessage ok = await PostRedeemAsync(client, seed.Code, seed.DirectorA);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
        Guid assignmentId = body.RootElement.GetProperty("assignmentId").GetGuid();
        Assert.Equal(seed.TenantId, await ScalarGuidAsync(connection,
            "SELECT tenant_id FROM director.assignments WHERE id = @id", ("id", assignmentId)));
    }

    private sealed record Seed(
        Guid DirectorA, Guid DirectorB, Guid DirectorC, Guid TenantId,
        Guid RequestId, Guid OperationId, Guid InvitationId, string Code);

    private static async Task<WebApplication> BuildHostAsync(
        bool withDatabase, DateTimeOffset now, NpgsqlDataSource? dataSource = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(new TestClock(now));
        builder.Services.AddSingleton<IDirectorSessions>(new StubSessions());
        if (withDatabase)
        {
            NpgsqlDataSource source = dataSource ?? throw new InvalidOperationException("A data source is required.");
            builder.Services.AddSingleton(new DirectorDatabase(source, source, source, source));
        }

        var module = new DirectorProvisioningModule();
        module.Register(builder.Services, builder.Configuration);
        WebApplication app = builder.Build();
        // Simulate the parent endpoint filter: the verified actor item is
        // populated from the session header, never from the request body.
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.TryGetValue("X-Director-Id", out var values)
                && Guid.TryParse(values[0], out Guid directorId))
            {
                context.Items[typeof(DirectorActor)] = directorId;
            }

            await next(context).ConfigureAwait(false);
        });
        module.Map(app);
        await app.StartAsync();
        return app;
    }

    private static async Task<HttpResponseMessage> PostRedeemAsync(
        HttpClient client, string code, Guid? directorId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/director/invitations/redeem")
        {
            Content = JsonContent(code),
        };
        if (directorId is Guid id)
        {
            request.Headers.Add("X-Director-Id", id.ToString("D"));
        }

        return await client.SendAsync(request);
    }

    private static StringContent JsonContent(string code) =>
        new($"{{\"code\":\"{code}\"}}", Encoding.UTF8, "application/json");

    private static async Task SeedAsyncCoreColumnsAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand(CoreDdl + ReadProvisioningSql(), connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<Seed> SeedAsync(
        NpgsqlConnection connection,
        string boundDirectorSelector,
        string requestStatus = "InvitationReady",
        string operationStatus = "InvitationReady",
        DateTimeOffset? expiresAt = null)
    {
        await SeedAsyncCoreColumnsAsync(connection);
        Guid directorA = Guid.NewGuid();
        Guid directorB = Guid.NewGuid();
        Guid directorC = Guid.NewGuid();
        Guid boundDirector = boundDirectorSelector == "B" ? directorB : directorA;
        Guid tenantId = Guid.NewGuid();
        Guid requestId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        Guid invitationId = Guid.NewGuid();
        string schoolCode = "DL07-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        (string code, string fingerprint) = DirectorInvitationCode.Generate();

        await InsertAccountAsync(connection, directorA, verified: true);
        await InsertAccountAsync(connection, directorB, verified: false);
        await InsertAccountAsync(connection, directorC, verified: true);
        await ExecuteAsync(connection, """
            INSERT INTO director.school_profiles
                (tenant_id, school_code, school_name, academy, directorate, commune, cycles)
            VALUES (@tenant_id, @school_code, 'DL07 School', 'Academy', 'Directorate', 'Commune', @cycles)
            """,
            ("tenant_id", tenantId), ("school_code", schoolCode),
            ("cycles", new NpgsqlParameter("cycles", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text)
            { Value = TestCycles })).ConfigureAwait(false);
        await ExecuteAsync(connection, """
            INSERT INTO director.school_requests
                (id, director_id, tenant_id, kind, school_code, school_name, academy,
                 directorate, commune, cycles, status, revision)
            VALUES
                (@id, @director_id, @tenant_id, 'NewSchool', @school_code, 'DL07 School', 'Academy',
                 'Directorate', 'Commune', @cycles, @status, 1)
            """,
            ("id", requestId), ("director_id", boundDirector), ("tenant_id", tenantId),
            ("school_code", schoolCode), ("status", requestStatus),
            ("cycles", new NpgsqlParameter("cycles", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text)
            { Value = TestCycles })).ConfigureAwait(false);
        await ExecuteAsync(connection, """
            INSERT INTO director.provisioning_operations
                (id, school_request_id, tenant_id, director_id, school_code,
                 cluster_id, database_name, credential_ref, status, current_step, attempt_count)
            VALUES
                (@id, @request_id, @tenant_id, @director_id, @school_code,
                 'synthetic-cluster', 'pencil2_dl07_school', 'synthetic-credential-ref',
                 @status, 'IssueInvitation', 1)
            """,
            ("id", operationId), ("request_id", requestId), ("tenant_id", tenantId),
            ("director_id", boundDirector), ("school_code", schoolCode),
            ("status", operationStatus)).ConfigureAwait(false);
        await ExecuteAsync(connection, """
            INSERT INTO director.invitations
                (id, provisioning_operation_id, school_request_id, tenant_id,
                 expected_director_id, code_fingerprint, status, issued_at, expires_at)
            VALUES
                (@id, @operation_id, @request_id, @tenant_id,
                 @director_id, @fingerprint, 'Issued', @issued_at, @expires_at)
            """,
            ("id", invitationId), ("operation_id", operationId), ("request_id", requestId),
            ("tenant_id", tenantId), ("director_id", boundDirector),
            ("fingerprint", fingerprint), ("issued_at", expiresAt?.AddDays(-3) ?? T0),
            ("expires_at", expiresAt ?? T0.AddDays(3))).ConfigureAwait(false);

        return new Seed(directorA, directorB, directorC, tenantId, requestId, operationId, invitationId, code);
    }

    private static async Task InsertAccountAsync(NpgsqlConnection connection, Guid id, bool verified)
    {
        await ExecuteAsync(connection, """
            INSERT INTO director.accounts
                (id, full_name, contact, verified_at, password_hash, status)
            VALUES
                (@id, @full_name, @contact, @verified_at, 'synthetic-hash', @status)
            """,
            ("id", id),
            ("full_name", "Synthetic Director " + id.ToString("N")[..8]),
            ("contact", "dl07-" + id.ToString("N") + "@example.invalid"),
            ("verified_at", verified ? T0.AddDays(-1) : null),
            ("status", verified ? "Active" : "Pending")).ConfigureAwait(false);
    }

    private static async Task<NpgsqlConnection> OpenAsync(NpgsqlDataSource dataSource)
    {
        NpgsqlConnection connection = await dataSource.OpenConnectionAsync();
        return connection;
    }

    private static async Task ExecuteAsync(
        NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.Add(value is NpgsqlParameter parameter
                ? parameter
                : new NpgsqlParameter(name, value ?? DBNull.Value));
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(
        NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.Add(value is NpgsqlParameter parameter
                ? parameter
                : new NpgsqlParameter(name, value ?? DBNull.Value));
        }

        return await command.ExecuteScalarAsync();
    }

    private static async Task<string?> ScalarStringAsync(
        NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters) =>
        await ScalarAsync(connection, sql, parameters) as string;

    private static async Task<Guid> ScalarGuidAsync(
        NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters) =>
        await ScalarAsync(connection, sql, parameters) is Guid guid
            ? guid
            : throw new InvalidOperationException("Expected a Guid scalar.");

    private static async Task<long> ScalarLongAsync(
        NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters) =>
        Convert.ToInt64(await ScalarAsync(connection, sql, parameters), CultureInfo.InvariantCulture);

    private static string ReadProvisioningSql()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(
                directory.FullName, "dotnet/src/Pencil2.Server/DirectorLicensing/Provisioning/Provisioning.sql");
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Provisioning.sql was not found above the test output directory.");
    }

    private static string ReadSourceFile(string fileName)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(
                directory.FullName,
                "dotnet/src/Pencil2.Server/DirectorLicensing/Provisioning/" + fileName);
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(fileName + " was not found above the test output directory.");
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StubSessions : IDirectorSessions
    {
        public Task<Guid?> AuthenticateAsync(HttpContext context, CancellationToken ct) =>
            Task.FromResult(context.Request.Headers.TryGetValue("X-Session-Director-Id", out var values)
                && Guid.TryParse(values[0], out Guid id)
                ? id
                : (Guid?)null);
    }

    // Minimal core tables used by this unit, mirroring Schema/00-core.sql
    // (parent-owned) exactly for the five tables redeem/provisioning read.
    private const string CoreDdl = """
        CREATE SCHEMA IF NOT EXISTS director;
        CREATE TABLE IF NOT EXISTS director.accounts (
            id uuid PRIMARY KEY, full_name text NOT NULL, contact text NOT NULL UNIQUE,
            verified_at timestamptz, password_hash text NOT NULL,
            security_version bigint NOT NULL DEFAULT 1,
            status text NOT NULL DEFAULT 'Pending',
            created_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS director.school_requests (
            id uuid PRIMARY KEY,
            director_id uuid NOT NULL REFERENCES director.accounts(id),
            tenant_id uuid, kind text NOT NULL, school_code text NOT NULL,
            school_name text NOT NULL, academy text NOT NULL, directorate text NOT NULL,
            commune text, cycles text[] NOT NULL, status text NOT NULL,
            revision bigint NOT NULL DEFAULT 1, message text,
            created_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS director.school_profiles (
            tenant_id uuid PRIMARY KEY, school_code text NOT NULL UNIQUE,
            school_name text NOT NULL, academy text NOT NULL, directorate text NOT NULL,
            commune text, cycles text[] NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS director.assignments (
            id uuid PRIMARY KEY,
            director_id uuid NOT NULL REFERENCES director.accounts(id),
            tenant_id uuid NOT NULL, local_user_id bigint, status text NOT NULL,
            version bigint NOT NULL DEFAULT 1, starts_at timestamptz, ends_at timestamptz,
            CHECK (ends_at IS NULL OR starts_at IS NULL OR ends_at >= starts_at));
        CREATE TABLE IF NOT EXISTS director.events (
            id uuid PRIMARY KEY, actor_id uuid NOT NULL, resource_id uuid NOT NULL,
            kind text NOT NULL, occurred_at timestamptz NOT NULL DEFAULT now());

        """;
}
