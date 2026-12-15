using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Server acceptance tests for per-office device binding, directeur-only enrollment
/// and revocation, one-time atomic redemption, anti-oracle parity across unknown/inactive
/// school codes, and session pinning across HTTP + <see cref="IOpaqueSessionStore"/>.
/// </summary>
public sealed class OfficeBindingAuthTests
{
    private const string CodeA = "DEMO-A";
    private const string CodeB = "DEMO-B";
    private const string Version = Pencil2HttpHeaders.SyntheticTenantVersion;
    private const string DirectorPassword = "Director#2026";
    private const string StaffPassword = "Staff#2026";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly PasswordHasher SharedHasher = new();

    [Fact]
    public void OfficeBindingTokenFormatAndParseRejectMalformedValues()
    {
        Guid id = Guid.NewGuid();
        string secret = new('a', OfficeBindingToken.SecretLength);
        string formatted = OfficeBindingToken.Format(id, secret);

        Assert.True(OfficeBindingToken.TryParse(formatted, out Guid parsedId, out string parsedSecret));
        Assert.Equal(id, parsedId);
        Assert.Equal(secret, parsedSecret);

        Assert.False(OfficeBindingToken.TryParse(null, out _, out _));
        Assert.False(OfficeBindingToken.TryParse("not-a-guid." + secret, out _, out _));
        Assert.False(OfficeBindingToken.TryParse(Guid.Empty.ToString("N") + "." + secret, out _, out _));
        Assert.False(OfficeBindingToken.TryParse(id.ToString("N") + ".too-short", out _, out _));
        Assert.False(OfficeBindingToken.TryParse(id.ToString("N") + "." + new string('+', OfficeBindingToken.SecretLength), out _, out _));
    }

    [Fact]
    public async Task SingleSchoolModeLoginStillWorksWithOfficeBindingServicesRegistered()
    {
        await using var factory = new Pencil2ServerTestFactory();
        await factory.InitializeAsync();
        using HttpClient http = factory.CreateClient();

        using HttpResponseMessage login = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword),
            JsonOptions);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        LoginResponse? body = await login.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
        Assert.NotNull(body);
        Assert.False(string.IsNullOrWhiteSpace(body!.SessionToken));
        Assert.Null(body.Session.School);
    }

    [PostgreSql19Fact]
    public async Task DirecteurOnlyEnrollmentAndBindDirecteurAntiOracleParityHold()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await SeedSchoolAsync(
            db.AdminA,
            "أحمد التجريبي",
            [
                new SeedUser(1, "directeur", Roles.Directeur, DirectorPassword),
                new SeedUser(2, "censeur1", Roles.Censeur, StaffPassword),
                new SeedUser(3, "surv1", Roles.Surveillant, StaffPassword),
            ]);

        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var app = await CreateHostAsync(db, credentials, requireOfficeBinding: false);
        using HttpClient http = app.GetTestClient();

        // Non-directeur and unknown school code both fail uniformly on bind-directeur
        // (no school directory oracle).
        using (HttpResponseMessage censeurBind = await SendBindDirecteurAsync(
            http, CodeA, "مكتب الناظر", "censeur1", StaffPassword))
        using (HttpResponseMessage unknownBind = await SendBindDirecteurAsync(
            http, "UNKNOWN-999", "مكتب", "directeur", DirectorPassword))
        using (HttpResponseMessage wrongPwdBind = await SendBindDirecteurAsync(
            http, CodeA, "مكتب المدير", "directeur", "Wrong#2026"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, censeurBind.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, unknownBind.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, wrongPwdBind.StatusCode);

            ApiErrorResponse errCenseur = await ReadErrorAsync(censeurBind);
            ApiErrorResponse errUnknown = await ReadErrorAsync(unknownBind);
            ApiErrorResponse errWrong = await ReadErrorAsync(wrongPwdBind);
            Assert.Equal(errCenseur.Code, errUnknown.Code);
            Assert.Equal(errWrong.Code, errUnknown.Code);
            Assert.Equal(errCenseur.Message, errUnknown.Message);
        }

        // Directeur successfully binds first workstation.
        using HttpResponseMessage okBind = await SendBindDirecteurAsync(
            http, CodeA, "مكتب المدير", "directeur", DirectorPassword);
        Assert.Equal(HttpStatusCode.OK, okBind.StatusCode);
        OfficeBindingCredentialsResponse? boundCreds =
            await okBind.Content.ReadFromJsonAsync<OfficeBindingCredentialsResponse>(JsonOptions);
        Assert.NotNull(boundCreds);
        Assert.Equal(db.IdA, boundCreds!.TenantId);
        Assert.Equal(CodeA, boundCreds.SchoolCode);
        Assert.Equal("مكتب المدير", boundCreds.OfficeLabel);
        Assert.True(OfficeBindingToken.IsValidSecretShape(boundCreds.BindingSecret));

        string directeurHeader = OfficeBindingToken.Format(boundCreds.BindingId, boundCreds.BindingSecret);

        // Verify /current returns metadata with binding header, and fails without it.
        using (HttpResponseMessage currentMissing = await SendAsync(http, HttpMethod.Get, "/api/v1/auth/office-bindings/current", CodeA, token: null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, currentMissing.StatusCode);
            Assert.Equal(OfficeBindingErrorCodes.OfficeBindingRequired, (await ReadErrorAsync(currentMissing)).Code);
        }

        using (HttpResponseMessage currentValid = await SendAsync(http, HttpMethod.Get, "/api/v1/auth/office-bindings/current", CodeA, token: null, officeBinding: directeurHeader))
        {
            Assert.Equal(HttpStatusCode.OK, currentValid.StatusCode);
            OfficeBindingCurrentResponse? current = await currentValid.Content.ReadFromJsonAsync<OfficeBindingCurrentResponse>(JsonOptions);
            Assert.NotNull(current);
            Assert.Equal(boundCreds.BindingId, current!.BindingId);
            Assert.Equal(OfficeBindingStatuses.Active, current.Status);
        }

        // Cross-school anti-oracle: presenting School A binding to School B or unknown school returns OFFICE_BINDING_INVALID.
        await RegisterAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b");
        await SeedSchoolAsync(db.AdminB, "سلمى التجريبية", [new SeedUser(1, "directeur", Roles.Directeur, DirectorPassword)]);
        using (HttpResponseMessage crossSchool = await SendLoginRawAsync(http, CodeB, "directeur", DirectorPassword, officeBinding: directeurHeader))
        using (HttpResponseMessage unknownWithBinding = await SendLoginRawAsync(http, "UNKNOWN-999", "directeur", DirectorPassword, officeBinding: directeurHeader))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, crossSchool.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, unknownWithBinding.StatusCode);
            Assert.Equal(OfficeBindingErrorCodes.OfficeBindingInvalid, (await ReadErrorAsync(crossSchool)).Code);
            Assert.Equal(OfficeBindingErrorCodes.OfficeBindingInvalid, (await ReadErrorAsync(unknownWithBinding)).Code);
        }

        // Verify plaintext secrets are never persisted in school settings or audit logs.
        await using (var conn = new NpgsqlConnection(db.AdminA))
        {
            await conn.OpenAsync();
            await using var cmdSettings = new NpgsqlCommand("SELECT count(*) FROM settings WHERE value LIKE @secret", conn);
            cmdSettings.Parameters.AddWithValue("secret", "%" + boundCreds.BindingSecret + "%");
            Assert.Equal(0L, (long)(await cmdSettings.ExecuteScalarAsync() ?? 0L));

            await using var cmdAudit = new NpgsqlCommand("SELECT count(*) FROM audit_log AS entry WHERE row_to_json(entry)::text LIKE @secret", conn);
            cmdAudit.Parameters.AddWithValue("secret", "%" + boundCreds.BindingSecret + "%");
            Assert.Equal(0L, (long)(await cmdAudit.ExecuteScalarAsync() ?? 0L));
        }

        // Non-directeur staff cannot issue enrollments, list bindings, or revoke bindings.
        LoginResponse censeurLogin = await LoginOkAsync(http, CodeA, "censeur1", StaffPassword, directeurHeader);
        using (HttpResponseMessage deniedList = await SendAsync(http, HttpMethod.Get, "/api/v1/admin/office-bindings", CodeA, censeurLogin.SessionToken, officeBinding: directeurHeader))
        using (HttpResponseMessage deniedEnroll = await SendAdminAsync(http, HttpMethod.Post, "/api/v1/admin/office-bindings/enrollments", CodeA, censeurLogin.SessionToken, new CreateOfficeEnrollmentRequest("شباك 2"), directeurHeader))
        using (HttpResponseMessage deniedRevoke = await SendAdminAsync(http, HttpMethod.Post, $"/api/v1/admin/office-bindings/{boundCreds.BindingId}/revoke", CodeA, censeurLogin.SessionToken, null, directeurHeader))
        {
            Assert.Equal(HttpStatusCode.Forbidden, deniedList.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, deniedEnroll.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, deniedRevoke.StatusCode);
            Assert.Equal(OfficeBindingErrorCodes.DirecteurOnly, (await ReadErrorAsync(deniedEnroll)).Code);
        }
    }

    [PostgreSql19Fact]
    public async Task EnrollmentRedemptionIsAtomicAndRevocationKillsOnlyTargetOfficeSessions()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await SeedSchoolAsync(
            db.AdminA,
            "أحمد التجريبي",
            [
                new SeedUser(1, "directeur", Roles.Directeur, DirectorPassword),
                new SeedUser(2, "surv1", Roles.Surveillant, StaffPassword),
            ]);

        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var app = await CreateHostAsync(db, credentials, requireOfficeBinding: true);
        using HttpClient http = app.GetTestClient();

        // With RequireOfficeBinding = true, bare login without X-Office-Binding is rejected before session issuance.
        using (HttpResponseMessage bareLogin = await SendLoginRawAsync(http, CodeA, "directeur", DirectorPassword, officeBinding: null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, bareLogin.StatusCode);
            Assert.Equal(OfficeBindingErrorCodes.OfficeBindingRequired, (await ReadErrorAsync(bareLogin)).Code);
        }

        // Bind Office 2 via directeur credentials.
        using HttpResponseMessage bindOffice2Resp = await SendBindDirecteurAsync(
            http, CodeA, "مكتب المدير", "directeur", DirectorPassword);
        Assert.Equal(HttpStatusCode.OK, bindOffice2Resp.StatusCode);
        OfficeBindingCredentialsResponse office2 =
            (await bindOffice2Resp.Content.ReadFromJsonAsync<OfficeBindingCredentialsResponse>(JsonOptions))!;
        string office2Header = OfficeBindingToken.Format(office2.BindingId, office2.BindingSecret);

        // Directeur signs in on Office 2 and creates a one-time enrollment token for Office 1.
        LoginResponse dirSession = await LoginOkAsync(http, CodeA, "directeur", DirectorPassword, office2Header);
        using HttpResponseMessage createEnrollResp = await SendAdminAsync(
            http,
            HttpMethod.Post,
            "/api/v1/admin/office-bindings/enrollments",
            CodeA,
            dirSession.SessionToken,
            new CreateOfficeEnrollmentRequest("الحراسة العامة - الشباك 1"),
            office2Header);
        Assert.Equal(HttpStatusCode.OK, createEnrollResp.StatusCode);
        CreateOfficeEnrollmentResponse enrollment =
            (await createEnrollResp.Content.ReadFromJsonAsync<CreateOfficeEnrollmentResponse>(JsonOptions))!;
        Assert.False(string.IsNullOrWhiteSpace(enrollment.EnrollmentToken));

        // Concurrent redemption race: exactly one workstation can redeem the one-time token.
        Task<HttpResponseMessage> redeemTask1 = SendRedeemAsync(http, CodeA, "الحراسة العامة - الشباك 1", enrollment.EnrollmentToken);
        Task<HttpResponseMessage> redeemTask2 = SendRedeemAsync(http, CodeA, "شباك منتحل", enrollment.EnrollmentToken);
        HttpResponseMessage[] raceResults = await Task.WhenAll(redeemTask1, redeemTask2);
        using HttpResponseMessage winnerResp = raceResults.Single(r => r.StatusCode == HttpStatusCode.OK);
        using HttpResponseMessage loserResp = raceResults.Single(r => r.StatusCode == HttpStatusCode.Unauthorized);
        Assert.Equal(OfficeBindingErrorCodes.EnrollmentInvalid, (await ReadErrorAsync(loserResp)).Code);

        OfficeBindingCredentialsResponse office1 =
            (await winnerResp.Content.ReadFromJsonAsync<OfficeBindingCredentialsResponse>(JsonOptions))!;
        string office1Header = OfficeBindingToken.Format(office1.BindingId, office1.BindingSecret);

        // Sequential replay also fails uniformly.
        using (HttpResponseMessage replayResp = await SendRedeemAsync(http, CodeA, "شباك 3", enrollment.EnrollmentToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, replayResp.StatusCode);
            Assert.Equal(OfficeBindingErrorCodes.EnrollmentInvalid, (await ReadErrorAsync(replayResp)).Code);
        }

        // Surveillant signs in on Office 1.
        LoginResponse office1Session = await LoginOkAsync(http, CodeA, "surv1", StaffPassword, office1Header);

        // Replaying Office 1's session token under Office 2's header (cross-office theft) must fail!
        using (HttpResponseMessage crossOfficeReplay = await SendAsync(
            http, HttpMethod.Get, "/api/v1/probe/whoami", CodeA, office1Session.SessionToken, officeBinding: office2Header))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, crossOfficeReplay.StatusCode);
        }

        // Baseline: both Office 1 and Office 2 work before revocation.
        using (HttpResponseMessage o1Ok = await SendAsync(http, HttpMethod.Get, "/api/v1/probe/whoami", CodeA, office1Session.SessionToken, officeBinding: office1Header))
        using (HttpResponseMessage o2Ok = await SendAsync(http, HttpMethod.Get, "/api/v1/probe/whoami", CodeA, dirSession.SessionToken, officeBinding: office2Header))
        {
            Assert.Equal(HttpStatusCode.OK, o1Ok.StatusCode);
            Assert.Equal(HttpStatusCode.OK, o2Ok.StatusCode);
        }

        // Directeur revokes Office 1.
        using HttpResponseMessage revokeResp = await SendAdminAsync(
            http,
            HttpMethod.Post,
            $"/api/v1/admin/office-bindings/{office1.BindingId}/revoke",
            CodeA,
            dirSession.SessionToken,
            body: null,
            officeBinding: office2Header);
        Assert.Equal(HttpStatusCode.OK, revokeResp.StatusCode);
        RevokeOfficeBindingResponse revokeBody =
            (await revokeResp.Content.ReadFromJsonAsync<RevokeOfficeBindingResponse>(JsonOptions))!;
        Assert.Equal(office1.BindingId, revokeBody.BindingId);
        Assert.Equal(OfficeBindingStatuses.Revoked, revokeBody.Status);
        Assert.True(revokeBody.RevokedSessionCount >= 1);

        // Office 1 existing session and new login fail immediately with OFFICE_BINDING_REVOKED.
        using (HttpResponseMessage o1AfterRevoke = await SendAsync(
            http, HttpMethod.Get, "/api/v1/probe/whoami", CodeA, office1Session.SessionToken, officeBinding: office1Header))
        using (HttpResponseMessage o1Relogin = await SendLoginRawAsync(
            http, CodeA, "surv1", StaffPassword, officeBinding: office1Header))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, o1AfterRevoke.StatusCode);
            Assert.Equal(OfficeBindingErrorCodes.OfficeBindingRevoked, (await ReadErrorAsync(o1AfterRevoke)).Code);
            Assert.Equal(HttpStatusCode.Unauthorized, o1Relogin.StatusCode);
            Assert.Equal(OfficeBindingErrorCodes.OfficeBindingRevoked, (await ReadErrorAsync(o1Relogin)).Code);
        }

        // Verify Office 1's session token is invalid even via direct IOpaqueSessionStore lookup (OfficeWatch parity).
        TenantOperations tenantOps = app.Services.GetRequiredService<TenantOperations>();
        IOpaqueSessionStore sessionStore = app.Services.GetRequiredService<IOpaqueSessionStore>();
        OpaqueSessionRecord? validatedOffice1 = await tenantOps.RunAsync(
            CodeA,
            ct => sessionStore.ValidateWithoutTouchAsync(office1Session.SessionToken, ct),
            CancellationToken.None);
        Assert.Null(validatedOffice1);

        // Office 2 remains completely active after Office 1's revocation.
        using (HttpResponseMessage o2AfterRevoke = await SendAsync(
            http, HttpMethod.Get, "/api/v1/probe/whoami", CodeA, dirSession.SessionToken, officeBinding: office2Header))
        {
            Assert.Equal(HttpStatusCode.OK, o2AfterRevoke.StatusCode);
        }

        // Directory shows Office 1 Revoked, Office 2 Active, Enrollment Consumed, and zero secrets.
        using HttpResponseMessage dirListResp = await SendAsync(
            http, HttpMethod.Get, "/api/v1/admin/office-bindings", CodeA, dirSession.SessionToken, officeBinding: office2Header);
        Assert.Equal(HttpStatusCode.OK, dirListResp.StatusCode);
        string dirRaw = await dirListResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(office1.BindingSecret, dirRaw, StringComparison.Ordinal);
        Assert.DoesNotContain(office2.BindingSecret, dirRaw, StringComparison.Ordinal);
        Assert.DoesNotContain(enrollment.EnrollmentToken, dirRaw, StringComparison.Ordinal);
        OfficeBindingDirectoryResponse directory = JsonSerializer.Deserialize<OfficeBindingDirectoryResponse>(dirRaw, JsonOptions)!;
        Assert.Equal(OfficeBindingStatuses.Revoked, directory.Bindings.Single(b => b.BindingId == office1.BindingId).Status);
        Assert.Equal(OfficeBindingStatuses.Active, directory.Bindings.Single(b => b.BindingId == office2.BindingId).Status);
        Assert.Equal(OfficeEnrollmentStatuses.Consumed, directory.Enrollments.Single(e => e.EnrollmentId == enrollment.EnrollmentId).Status);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task DesktopClientManagesOfficesWithItsOwnAssemblyVersion()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await SeedSchoolAsync(db.AdminA, "طالب تجريبي",
            [new SeedUser(1, "directeur", Roles.Directeur, DirectorPassword)]);
        await using var app = await CreateHostAsync(db, new TestCredentials(db.SchoolA, db.SchoolB), requireOfficeBinding: true);
        using HttpClient http = app.GetTestClient();
        using var bound = await SendBindDirecteurAsync(http, CodeA, "الإدارة", "directeur", DirectorPassword);
        bound.EnsureSuccessStatusCode();
        var office = await bound.Content.ReadFromJsonAsync<OfficeBindingCredentialsResponse>(JsonOptions);
        Assert.NotNull(office);
        var client = new Pencil2HttpPilotClient(http)
        {
            SchoolCode = CodeA,
            OfficeBinding = OfficeBindingToken.Format(office.BindingId, office.BindingSecret),
        };
        await client.LoginAsync(new LoginRequest("directeur", DirectorPassword));
        client.SetDestination("secondary_collegial", "2026/2027");
        var issued = await client.CreateOfficeEnrollmentAsync(new CreateOfficeEnrollmentRequest("الكتابة"));
        using var redeemed = await SendRedeemAsync(http, CodeA, "الكتابة", issued.EnrollmentToken);
        redeemed.EnsureSuccessStatusCode();
        var other = await redeemed.Content.ReadFromJsonAsync<OfficeBindingCredentialsResponse>(JsonOptions);
        Assert.NotNull(other);
        var directory = await client.GetOfficeBindingsAsync();
        Assert.Equal(2, directory.Bindings.Count);
        var result = await client.RevokeOfficeBindingAsync(other.BindingId, Guid.NewGuid().ToString("N"));
        Assert.Equal(OfficeBindingStatuses.Revoked, result.Status);
        var refreshed = await client.GetOfficeBindingsAsync();
        Assert.Equal(OfficeBindingStatuses.Active, refreshed.Bindings.Single(b => b.BindingId == office.BindingId).Status);
        Assert.Equal(OfficeBindingStatuses.Revoked, refreshed.Bindings.Single(b => b.BindingId == other.BindingId).Status);
    }

    private static async Task<WebApplication> CreateHostAsync(
        MultiSchoolFixture db,
        TestCredentials credentials,
        bool requireOfficeBinding)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["Server:MinClientVersion"] = Version;
        builder.Configuration["Server:AuthRateLimitPermitLimit"] = "10000";
        builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";
        builder.Configuration["OfficeBindings:RequireOfficeBinding"] = requireOfficeBinding ? "true" : "false";
        AuthEndpointProtection.Add(builder);
        builder.Services.AddTenantHosting(db.RegistryReader, credentials);
        builder.Services.Configure<ServerOptions>(options =>
        {
            options.TenantLoginLimit = 10_000;
            options.TenantAccountLoginLimit = 10_000;
        });
        builder.Services.AddTenantAcademics();
        builder.Services.AddTenantSync();
        builder.Services.AddTenantAuthentication();
        builder.Services.AddTenantResources(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        builder.Services.AddSingleton<IServerCorrectionTokenService, ServerCorrectionTokenService>();
        builder.Services.AddSingleton<CalculationPreviewTokenService>();
        builder.Services.AddProblemDetails();

        WebApplication app = builder.Build();
        app.UseExceptionHandler();
        app.UseTenantAuthentication();
        app.MapTenantHealth();
        app.UseTenantAcademics();
        app.MapGet("/api/v1/probe/whoami", (ServerRequestContextAccessor accessor) =>
        {
            ServerRequestContext? ctx = accessor.Current;
            return ctx is null
                ? Results.Unauthorized()
                : Results.Ok(new { ctx.Session.UserId, ctx.Session.Role, ctx.Session.TenantId });
        });

        await app.StartAsync();
        return app;
    }

    private static HttpRequestMessage CredentialRequest(
        HttpMethod method,
        string path,
        string? code = CodeA,
        string? token = null,
        string? officeBinding = null,
        string? operationId = null,
        object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, Version);
        if (code is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, code);
        }

        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
        }

        if (officeBinding is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.OfficeBinding, officeBinding);
        }

        if (operationId is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.OperationId, operationId);
        }

        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, "secondary_collegial");
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return request;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient http, HttpMethod method, string path, string? code, string? token, string? officeBinding = null)
    {
        using HttpRequestMessage request = CredentialRequest(method, path, code, token, officeBinding);
        return await http.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAdminAsync(
        HttpClient http, HttpMethod method, string path, string code, string token, object? body, string? officeBinding = null)
    {
        using HttpRequestMessage request = CredentialRequest(
            method, path, code, token, officeBinding, operationId: "op-" + Guid.NewGuid().ToString("N"), body: body);
        return await http.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendBindDirecteurAsync(
        HttpClient http, string code, string officeLabel, string userName, string password)
    {
        using HttpRequestMessage request = CredentialRequest(
            HttpMethod.Post,
            "/api/v1/auth/office-bindings/bind-directeur",
            code,
            body: new BindDirecteurOfficeRequest(officeLabel, userName, password));
        return await http.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendRedeemAsync(
        HttpClient http, string code, string officeLabel, string token)
    {
        using HttpRequestMessage request = CredentialRequest(
            HttpMethod.Post,
            "/api/v1/auth/office-bindings/redeem",
            code,
            body: new RedeemOfficeBindingRequest(token, officeLabel));
        return await http.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendLoginRawAsync(
        HttpClient http, string code, string userName, string password, string? officeBinding = null)
    {
        using HttpRequestMessage request = CredentialRequest(
            HttpMethod.Post,
            "/api/v1/auth/login",
            code,
            officeBinding: officeBinding,
            body: new LoginRequest(userName, password));
        return await http.SendAsync(request);
    }

    private static async Task<LoginResponse> LoginOkAsync(
        HttpClient http, string code, string userName, string password, string? officeBinding = null)
    {
        using HttpResponseMessage response = await SendLoginRawAsync(http, code, userName, password, officeBinding);
        string raw = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        LoginResponse? body = JsonSerializer.Deserialize<LoginResponse>(raw, JsonOptions);
        Assert.NotNull(body);
        return body!;
    }

    private static async Task<ApiErrorResponse> ReadErrorAsync(HttpResponseMessage response)
    {
        ApiErrorResponse? error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
        Assert.NotNull(error);
        return error!;
    }

    private sealed record SeedUser(long Id, string Name, string Role, string Password);

    private static async Task SeedSchoolAsync(string adminConnection, string studentName, IReadOnlyList<SeedUser> users)
    {
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync();

        foreach (SeedUser user in users)
        {
            await using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO users(id,name,full_name,email,role,password_hash,disabled,must_change_password,revision,created_at)
                VALUES (@id,@name,@full_name,@email,@role,@hash,false,false,0,'2026-12-13T10:00:00.000Z')
                """;
            insert.Parameters.AddWithValue("id", user.Id);
            insert.Parameters.AddWithValue("name", user.Name);
            insert.Parameters.AddWithValue("full_name", user.Name);
            insert.Parameters.AddWithValue("email", user.Name + "@school.local");
            insert.Parameters.AddWithValue("role", user.Role);
            insert.Parameters.AddWithValue("hash", SharedHasher.Hash(user.Password));
            await insert.ExecuteNonQueryAsync();
        }

        await using var seed = new NpgsqlCommand("""
            INSERT INTO school_identity(key,value) VALUES ('school_name','مؤسسة التجربة'),('logo','bG9nby1zZWVk');
            INSERT INTO school_years(school_year,state,start_date,end_date,created_at,updated_at)
                VALUES ('2026/2027','active','2026-08-01','2027-07-31','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO cycles(code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('secondary_collegial','إعدادي',2,true,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO education_levels(level_code,cycle_code,label_ar,sort_order,is_active,is_wildcard,created_at,updated_at)
                VALUES ('1AC','secondary_collegial','الأولى',1,true,false,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO sections(section_code,raw_name,normalized_name,cycle_code,level_code,school_year,is_active,
                                 normalizer_version,created_at,updated_at)
                VALUES ('1APIC-1','1APIC-1','1apic-1','secondary_collegial','1AC','2026/2027',true,1,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO students(id,code,full_name,birth_place,section,level,school_name,school_year,status,
                                 registration_type,cycle_code,created_at,updated_at)
                VALUES (100,'100',@student,'','1APIC-1','1AC','seed','2026/2027','active','new','secondary_collegial','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z')
            """, connection);
        seed.Parameters.AddWithValue("student", studentName);
        await seed.ExecuteNonQueryAsync();
    }

    private static async Task RegisterAsync(string admin, Guid id, string code, string school, string reference)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,display_name,status,
                cluster_id,database_name,credential_ref,credential_version)
            VALUES (@id,@code,'Demo',@code,'Active','synthetic',@database,@reference,1)
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", LoginCode.Normalize(code));
        command.Parameters.AddWithValue("database", new NpgsqlConnectionStringBuilder(school).Database!);
        command.Parameters.AddWithValue("reference", reference);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class TestCredentials(string a, string b) : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult((clusterId, credentialRef, credentialVersion) switch
            {
                ("synthetic", "ref-a", 1) => a,
                ("synthetic", "ref-b", 1) => b,
                _ => throw new InvalidOperationException(),
            });
        }
    }
}
