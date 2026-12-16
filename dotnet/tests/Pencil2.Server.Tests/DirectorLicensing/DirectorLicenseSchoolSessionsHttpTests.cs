using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tests.MultiSchool;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Stage 11 HTTP enforcement (V03/V10/V15/V25/V28): local-password sign-in
/// and password change are closed for personally managed directeurs and for
/// local directeurs of migrated tenants; ServerContextMiddleware re-checks
/// the assignment decision per request (deny = 403 + revoke, unavailable =
/// retryable 503 without revoke, expired licence = reads only); assignment
/// open issues only for the verified owning director. Hosts are synthetic
/// SQLite schools; tenant binding and the verified director actor are set
/// by test middleware exactly where the parent production wiring sets them.
/// </summary>
public sealed class DirectorLicenseSchoolSessionsHttpTests : IAsyncLifetime
{
    private const string Password = "DirectorPassword#1";
    private const string StaffPassword = "StaffPassword#1";
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid OtherTenantId = Guid.NewGuid();
    private static readonly Guid ModuleDirectorId = Guid.NewGuid();
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private SchoolHost _school = null!;
    private ModuleHost _module = null!;

    public async Task InitializeAsync()
    {
        _school = await SchoolHost.CreateAsync();
        _module = await ModuleHost.CreateAsync();
    }

    public async Task DisposeAsync()
    {
        await _school.DisposeAsync();
        await _module.DisposeAsync();
    }

    // ------------------------------------------------------------ login

    [Fact]
    public async Task LoginPersonallyManagedDirectorCorrectLocalPasswordDeniedWithoutSession()
    {
        _school.ResetFakes();

        (HttpStatusCode status, string code) = await _school.LoginAsync("personal.directeur", Password);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("DIRECTOR_PERSONAL_LOGIN_REQUIRED", code);
        Assert.Equal(0, _school.Sessions.CreateCount);
    }

    [Fact]
    public async Task LoginLegacyDirecteurKeepsTodaysLocalSignIn()
    {
        _school.ResetFakes();

        (HttpStatusCode status, string _) = await _school.LoginAsync("legacy.directeur", Password);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, _school.Sessions.CreateCount);
    }

    [Fact]
    public async Task LoginWrongPasswordPersonallyManagedIndistinguishableFromLegacyFailure()
    {
        _school.ResetFakes();

        (HttpStatusCode personalStatus, string personalCode) =
            await _school.LoginAsync("personal.directeur", "WrongPassword#9");
        (HttpStatusCode legacyStatus, string legacyCode) =
            await _school.LoginAsync("legacy.directeur", "WrongPassword#9");

        Assert.Equal(HttpStatusCode.Unauthorized, personalStatus);
        Assert.Equal(legacyStatus, personalStatus);
        Assert.Equal(legacyCode, personalCode);
        Assert.Equal(0, _school.Sessions.CreateCount);
    }

    [Fact]
    public async Task LoginPersonalModeTenantLocalDirecteurDeniedStaffStillAllowed()
    {
        _school.ResetFakes();
        _school.Validator.Mode = "Personal";

        (HttpStatusCode directeurStatus, string directeurCode) =
            await _school.LoginAsync("legacy.directeur", Password, tenantBound: true);
        (HttpStatusCode staffStatus, string _) =
            await _school.LoginAsync("staff", StaffPassword, tenantBound: true);

        Assert.Equal(HttpStatusCode.Forbidden, directeurStatus);
        Assert.Equal("DIRECTOR_PERSONAL_LOGIN_REQUIRED", directeurCode);
        Assert.Equal(HttpStatusCode.OK, staffStatus);
        Assert.Equal(1, _school.Sessions.CreateCount);
    }

    [Fact]
    public async Task LoginLegacyModeTenantLocalDirecteurAllowed()
    {
        _school.ResetFakes();
        _school.Validator.Mode = "Legacy";

        (HttpStatusCode status, string _) =
            await _school.LoginAsync("legacy.directeur", Password, tenantBound: true);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, _school.Sessions.CreateCount);
    }

    [Fact]
    public async Task LoginPersonallyManagedMustChangeNeverIssuesLocalPasswordChangeReference()
    {
        _school.ResetFakes();

        (HttpStatusCode status, JsonElement body) =
            await _school.LoginRawAsync("personal.reset", Password);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("DIRECTOR_PERSONAL_LOGIN_REQUIRED", body.GetProperty("code").GetString());
        Assert.False(body.TryGetProperty("passwordChangeReference", out _));
        Assert.Equal(0, _school.Sessions.CreateCount);
    }

    [Fact]
    public async Task LoginLegacyMustChangeStillReturnsPasswordChangeRequired()
    {
        _school.ResetFakes();

        (HttpStatusCode status, JsonElement body) =
            await _school.LoginRawAsync("legacy.reset", Password);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("PASSWORD_CHANGE_REQUIRED", body.GetProperty("code").GetString());
    }

    // ------------------------------------------------------- middleware

    [Fact]
    public async Task MiddlewareAllowedDecisionLetsBoundSessionThrough()
    {
        _school.ResetFakes();
        _school.Validator.Decision = SchoolSessionDecision.Allow();
        string token = _school.AddSession(_school.LegacyDirecteurId, Roles.Directeur, TenantId, accessGeneration: 5);

        using HttpResponseMessage response = await _school.SendAsync(HttpMethod.Get, "/api/v1/probe", token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([( _school.LegacyDirecteurId, TenantId)], _school.Validator.Validations);
    }

    [Fact]
    public async Task MiddlewareDeniedDecision403WithReasonAndSessionRevoked()
    {
        _school.ResetFakes();
        _school.Validator.Decision = SchoolSessionDecision.Deny("ASSIGNMENT_CUTOFF_PASSED");
        string token = _school.AddSession(_school.LegacyDirecteurId, Roles.Directeur, TenantId, accessGeneration: 5);

        using HttpResponseMessage response = await _school.SendAsync(HttpMethod.Get, "/api/v1/probe", token);
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("ASSIGNMENT_CUTOFF_PASSED", body, StringComparison.Ordinal);
        Assert.Contains(token, _school.Sessions.Revoked);
    }

    [Fact]
    public async Task MiddlewareUnavailableDecision503RetryableWithoutRevoking()
    {
        _school.ResetFakes();
        _school.Validator.Decision = SchoolSessionDecision.Unavailable();
        string token = _school.AddSession(_school.LegacyDirecteurId, Roles.Directeur, TenantId, accessGeneration: 5);

        using HttpResponseMessage response = await _school.SendAsync(HttpMethod.Get, "/api/v1/probe", token);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain(token, _school.Sessions.Revoked);
    }

    [Fact]
    public async Task MiddlewareLicenseExpiredReadsPassGatedWritesDenied()
    {
        _school.ResetFakes();
        _school.Validator.Decision = SchoolSessionDecision.ReadOnlyExpired();
        string token = _school.AddSession(_school.LegacyDirecteurId, Roles.Directeur, TenantId, accessGeneration: 5);

        using HttpResponseMessage read = await _school.SendAsync(HttpMethod.Get, "/api/v1/probe", token);
        using HttpResponseMessage compGet = await _school.SendAsync(HttpMethod.Get, "/api/v1/staff/compensation?seed=true", token);
        using HttpResponseMessage readQuery = await _school.SendAsync(HttpMethod.Post, "/api/v1/roster/students/list", token);
        using HttpResponseMessage write = await _school.SendAsync(HttpMethod.Post, "/api/v1/students/register/save", token);
        using HttpResponseMessage compSeed = await _school.SendAsync(HttpMethod.Post, "/api/v1/staff/compensation/seed", token);
        string writeBody = await write.Content.ReadAsStringAsync();
        string compSeedBody = await compSeed.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.OK, compGet.StatusCode);
        Assert.Equal(HttpStatusCode.OK, readQuery.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, compSeed.StatusCode);
        Assert.Contains("LICENSE_EXPIRED", writeBody, StringComparison.Ordinal);
        Assert.Contains("LICENSE_EXPIRED", compSeedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MiddlewareLegacyPassThroughDecisionPreservesTodaysBehaviour()
    {
        _school.ResetFakes();
        _school.Validator.Decision = SchoolSessionDecision.Legacy();
        string token = _school.AddSession(_school.LegacyDirecteurId, Roles.Directeur, TenantId, accessGeneration: 5);

        using HttpResponseMessage response = await _school.SendAsync(HttpMethod.Get, "/api/v1/probe", token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(_school.Sessions.Revoked);
    }

    [Fact]
    public async Task MiddlewareSessionFromAnotherSchoolRejectedEvenWhenValidatorAllows()
    {
        _school.ResetFakes();
        _school.Validator.Decision = SchoolSessionDecision.Allow();
        string token = _school.AddSession(_school.LegacyDirecteurId, Roles.Directeur, OtherTenantId, accessGeneration: 5);

        using HttpResponseMessage response = await _school.SendAsync(HttpMethod.Get, "/api/v1/probe", token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // -------------------------------------------------------- open API

    [Fact]
    public async Task OpenOwnAssignmentIssuesBoundSessionForLinkedLocalDirecteur()
    {
        _module.ResetFakes();
        _module.Loader.Result = ModuleHost.AllowSnapshot(_module.LinkedLocalUserId);
        _module.Resolver.Handler = _ => ModuleHost.Destination(TenantId);

        using HttpResponseMessage response = await _module.OpenAsync(actor: ModuleDirectorId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        Assert.Equal("raw-open-token", root.GetProperty("token").GetString());
        Assert.Equal(TenantId.ToString(), root.GetProperty("tenantId").GetGuid().ToString());
        Assert.Equal(ModuleHost.AssignmentVersion, root.GetProperty("assignmentVersion").GetInt64());
        Assert.Equal(_module.LinkedLocalUserId, root.GetProperty("localUserId").GetInt64());
        Assert.NotNull(_module.Issuer.LastRequest);
        Assert.Equal(ModuleDirectorId, _module.Issuer.LastRequest!.DirectorId);
        Assert.Equal(ModuleHost.AssignmentVersion, _module.Issuer.LastRequest.AssignmentVersion);
        Assert.Equal((ModuleDirectorId, ModuleHost.AssignmentId), _module.Loader.LastLoad);
    }

    [Fact]
    public async Task OpenOtherDirectorsAssignment404WithoutIssuing()
    {
        _module.ResetFakes();
        _module.Loader.Result = null;

        using HttpResponseMessage response = await _module.OpenAsync(actor: ModuleDirectorId);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(_module.Issuer.LastRequest);
    }

    [Fact]
    public async Task OpenWithoutVerifiedDirectorActor401()
    {
        _module.ResetFakes();
        _module.Loader.Result = ModuleHost.AllowSnapshot(_module.LinkedLocalUserId);

        using HttpResponseMessage response = await _module.OpenAsync(actor: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(_module.Issuer.LastRequest);
    }

    [Fact]
    public async Task OpenExpiredLicense403WithoutIssuing()
    {
        _module.ResetFakes();
        _module.Loader.Result = ModuleHost.AllowSnapshot(
            _module.LinkedLocalUserId,
            license: new SchoolSessionLicenseSnapshot(
                "Paid",
                DateTimeOffset.UtcNow.AddDays(-400),
                DateTimeOffset.UtcNow.AddDays(-1)));

        using HttpResponseMessage response = await _module.OpenAsync(actor: ModuleDirectorId);
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("LICENSE_EXPIRED", body, StringComparison.Ordinal);
        Assert.Null(_module.Issuer.LastRequest);
    }

    [Fact]
    public async Task OpenLocalUserLinkedToAnotherDirector403()
    {
        _module.ResetFakes();
        _module.Loader.Result = ModuleHost.AllowSnapshot(_module.LinkedLocalUserId);
        _module.Resolver.Handler = _ => ModuleHost.Destination(TenantId);

        // The seeded local account is linked to ModuleDirectorId; opening as
        // a different verified director must not attach to it. The loader is
        // scoped by director in production, so simulate its scoped result
        // through the handler path by pointing the assignment at the account
        // while acting as someone else: loader returns the snapshot, the
        // in-school link check then refuses.
        using HttpResponseMessage response = await _module.OpenAsync(actor: Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(_module.Issuer.LastRequest);
    }

    [Fact]
    public async Task OpenTenantNotActive403RegistryUnavailable503()
    {
        _module.ResetFakes();
        _module.Loader.Result = ModuleHost.AllowSnapshot(_module.LinkedLocalUserId);
        _module.Resolver.Handler = _ => throw new TenantNotActiveException();

        using HttpResponseMessage notActive = await _module.OpenAsync(actor: ModuleDirectorId);
        Assert.Equal(HttpStatusCode.Forbidden, notActive.StatusCode);

        _module.Resolver.Handler = _ => throw new TenantRegistryUnavailableException();
        using HttpResponseMessage unavailable = await _module.OpenAsync(actor: ModuleDirectorId);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Null(_module.Issuer.LastRequest);
    }

    // ------------------------------------------------------------ hosts

    private sealed record ProbeBody(bool Ok);

    private sealed class FixedUser(long id) : ICurrentUser
    {
        public long? UserId => id;

        public string? UserName => "tester";
    }

    private sealed class StubConfigVersion : IConfigVersionService
    {
        public long CurrentVersion => 1;

        public long Bump() => 1;
    }

    private sealed class FakeValidator : ISchoolSessionAssignmentValidator
    {
        internal SchoolSessionDecision Decision { get; set; } = SchoolSessionDecision.Allow();

        internal string? Mode { get; set; }

        internal Exception? ModeException { get; set; }

        internal List<(long UserId, Guid TenantId)> Validations { get; } = [];

        public Task<SchoolSessionDecision> ValidateAsync(
            OpaqueSessionRecord session, Guid tenantId, long accessGeneration, CancellationToken ct)
        {
            Validations.Add((session.UserId, tenantId));
            return Task.FromResult(Decision);
        }

        public Task<string?> GetModeAsync(Guid tenantId, CancellationToken ct) =>
            ModeException is not null
                ? Task.FromException<string?>(ModeException)
                : Task.FromResult(Mode);
    }

    private sealed class FakeSessionStore : IOpaqueSessionStore
    {
        private readonly Dictionary<string, OpaqueSessionRecord> _byRawToken = new(StringComparer.Ordinal);

        internal int CreateCount { get; private set; }

        internal List<string> Revoked { get; } = [];

        internal void Add(string rawToken, OpaqueSessionRecord session) => _byRawToken[rawToken] = session;

        public Task<(string RawToken, OpaqueSessionRecord Session)> CreateAsync(
            long userId, string userName, string? email, string role, IReadOnlyList<string> allowedCycles,
            CancellationToken ct = default)
        {
            CreateCount++;
            string rawToken = "fake-session-token-" + Guid.NewGuid().ToString("N");
            var session = new OpaqueSessionRecord(
                "HASH" + CreateCount, userId, userName, email, role, allowedCycles, 1,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(12), DateTimeOffset.UtcNow.AddHours(12));
            _byRawToken[rawToken] = session;
            return Task.FromResult((rawToken, session));
        }

        public Task<(string RawToken, OpaqueSessionRecord Session)> ReplaceAllAsync(
            long userId, string userName, string? email, string role, IReadOnlyList<string> allowedCycles,
            CancellationToken ct = default) =>
            CreateAsync(userId, userName, email, role, allowedCycles, ct);

        public Task<OpaqueSessionRecord?> ValidateAndTouchAsync(string rawToken, CancellationToken ct = default) =>
            Task.FromResult(_byRawToken.TryGetValue(rawToken, out OpaqueSessionRecord? session) ? session : null);

        public Task<OpaqueSessionRecord?> ValidateWithoutTouchAsync(string rawToken, CancellationToken ct = default) =>
            ValidateAndTouchAsync(rawToken, ct);

        public Task RevokeAsync(string rawToken, CancellationToken ct = default)
        {
            Revoked.Add(rawToken);
            _byRawToken.Remove(rawToken);
            return Task.CompletedTask;
        }

        public Task RevokeAllForUserAsync(long userId, CancellationToken ct = default) => Task.CompletedTask;

        internal void Reset()
        {
            _byRawToken.Clear();
            Revoked.Clear();
            CreateCount = 0;
        }
    }

    private sealed class SchoolHost : IAsyncDisposable
    {
        private WebApplication _app = null!;
        private string _dbPath = string.Empty;

        private SchoolHost()
        {
            Sessions = new FakeSessionStore();
            Validator = new FakeValidator();
        }

        internal FakeSessionStore Sessions { get; }

        internal FakeValidator Validator { get; }

        internal long LegacyDirecteurId { get; private set; }

        internal static async Task<SchoolHost> CreateAsync()
        {
            var host = new SchoolHost();
            host._dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-school-sessions-{Guid.NewGuid():N}.db");
            var schoolFactory = new Pencil2DbContextFactory(
                host._dbPath, () => null, encryptionEnabled: false, TimeProvider.System, new FixedUser(1));
            var hasher = new PasswordHasher();

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Server:MinClientVersion"] = "0.1.0",
            });
            builder.Services.Configure<ServerOptions>(builder.Configuration.GetSection(ServerOptions.SectionName));
            builder.Services.AddSingleton<AmbientCurrentUser>();
            builder.Services.AddSingleton<ICurrentUser>(sp => sp.GetRequiredService<AmbientCurrentUser>());
            builder.Services.AddSingleton<ServerRequestContextAccessor>();
            builder.Services.AddSingleton<IConfigVersionService, StubConfigVersion>();
            builder.Services.AddSingleton<IPasswordHasher, PasswordHasher>();
            builder.Services.AddSingleton<IDbContextFactory<Pencil2DbContext>>(schoolFactory);
            var ambient = new AmbientDbScope(schoolFactory);
            builder.Services.AddSingleton(ambient);
            builder.Services.AddTransient<IUnitOfWork, EfUnitOfWork>();
            builder.Services.AddTransient<IUserCredentialStore>(
                _ => new EfUserCredentialStore(schoolFactory, TimeProvider.System, ambient));
            builder.Services.AddSingleton<IOpaqueSessionStore>(host.Sessions);
            builder.Services.AddSingleton<ISchoolSessionAssignmentValidator>(host.Validator);
            builder.Services.AddSingleton<TenantLoginLimits>();

            host._app = builder.Build();
            host._app.Use(async (context, next) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Tenant", out Microsoft.Extensions.Primitives.StringValues tenantValues)
                    && Guid.TryParse(tenantValues.FirstOrDefault(), out Guid tenantId))
                {
                    long generation = context.Request.Headers.TryGetValue("X-Test-Generation", out var genValues)
                        && long.TryParse(genValues.FirstOrDefault(), out long parsed)
                        ? parsed
                        : 5;
                    context.SetTenantBinding(new TenantRequestBinding(tenantId, "DEMO-A", generation, "Production"));
                }

                await next(context);
            });
            host._app.UseMiddleware<ServerContextMiddleware>();
            host._app.MapAuthEndpoints();
            host._app.MapGet("/api/v1/probe", static () => Results.Ok(new ProbeBody(true)));
            host._app.MapGet("/api/v1/staff/compensation", static () => Results.Ok(new ProbeBody(true)));
            host._app.MapPost("/api/v1/staff/compensation/seed", static () => Results.Ok(new ProbeBody(true)));
            host._app.MapPost("/api/v1/students/register/save", static () => Results.Ok(new ProbeBody(true)));
            host._app.MapPost("/api/v1/roster/students/list", static () => Results.Ok(new ProbeBody(true)));

            await using (Pencil2DbContext db = schoolFactory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                await SeedUserAsync(db, hasher, "legacy.directeur", Roles.Directeur, Password,
                    personallyManaged: false, directorId: null, mustChange: false);
                await SeedUserAsync(db, hasher, "personal.directeur", Roles.Directeur, Password,
                    personallyManaged: true, directorId: Guid.NewGuid(), mustChange: false);
                await SeedUserAsync(db, hasher, "personal.reset", Roles.Directeur, Password,
                    personallyManaged: true, directorId: Guid.NewGuid(), mustChange: true);
                await SeedUserAsync(db, hasher, "legacy.reset", Roles.Directeur, Password,
                    personallyManaged: false, directorId: null, mustChange: true);
                await SeedUserAsync(db, hasher, "staff", Roles.Specialiste, StaffPassword,
                    personallyManaged: false, directorId: null, mustChange: false);
                await db.SaveChangesAsync();
                host.LegacyDirecteurId = await db.Users
                    .Where(user => user.Name == "legacy.directeur")
                    .Select(user => user.Id)
                    .SingleAsync();
            }

            await host._app.StartAsync();
            return host;
        }

        private static async Task SeedUserAsync(
            Pencil2DbContext db, PasswordHasher hasher, string name, string role, string password,
            bool personallyManaged, Guid? directorId, bool mustChange)
        {
            db.Users.Add(new UserAccount
            {
                Name = name,
                FullName = name,
                Email = name + "@synthetic.local",
                Role = role,
                PasswordHash = hasher.Hash(password),
                Disabled = false,
                MustChangePassword = mustChange,
                DirectorAccountId = directorId,
                IsPersonallyManagedDirector = personallyManaged,
                Revision = 0,
            });
            await Task.CompletedTask;
        }

        internal void ResetFakes()
        {
            Sessions.Reset();
            Validator.Mode = null;
            Validator.ModeException = null;
            Validator.Decision = SchoolSessionDecision.Allow();
            Validator.Validations.Clear();
        }

        internal string AddSession(long userId, string role, Guid tenantId, long accessGeneration)
        {
            string rawToken = "bound-" + Guid.NewGuid().ToString("N");
            var session = new OpaqueSessionRecord(
                "HASH-" + rawToken, userId, "legacy.directeur", null, role,
                [CycleCodes.Collegial, CycleCodes.Qualifiant, CycleCodes.Primary], 1,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(12), DateTimeOffset.UtcNow.AddHours(12))
            {
                TenantId = tenantId,
                AccessGeneration = accessGeneration,
            };
            Sessions.Add(rawToken, session);
            return rawToken;
        }

        internal async Task<(HttpStatusCode Status, string Code)> LoginAsync(
            string userName, string password, bool tenantBound = false)
        {
            (HttpStatusCode status, JsonElement body) = await LoginRawAsync(userName, password, tenantBound);
            return (status, body.TryGetProperty("code", out JsonElement code) ? code.GetString() ?? string.Empty : string.Empty);
        }

        internal async Task<(HttpStatusCode Status, JsonElement Body)> LoginRawAsync(
            string userName, string password, bool tenantBound = false)
        {
            using HttpClient client = _app.GetTestClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
            {
                Content = JsonContent(userName, password),
            };
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, "0.1.0");
            if (tenantBound)
            {
                request.Headers.TryAddWithoutValidation("X-Test-Tenant", TenantId.ToString());
                request.Headers.TryAddWithoutValidation("X-Test-Generation", "5");
            }

            using HttpResponseMessage response = await client.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            using JsonDocument document = JsonDocument.Parse(text);
            return (response.StatusCode, document.RootElement.Clone());
        }

        internal async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token)
        {
            using HttpClient client = _app.GetTestClient();
            var request = new HttpRequestMessage(method, path);
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, "0.1.0");
            request.Headers.TryAddWithoutValidation("X-Test-Tenant", TenantId.ToString());
            request.Headers.TryAddWithoutValidation("X-Test-Generation", "5");
            return await client.SendAsync(request);
        }

        private static StringContent JsonContent(string userName, string password)
        {
            string json = JsonSerializer.Serialize(
                new Dictionary<string, string> { ["userName"] = userName, ["password"] = password }, WebJson);
            return new StringContent(json, Encoding.UTF8, "application/json");
        }

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            SqliteConnection.ClearAllPools();
            foreach (string candidate in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
            {
                try
                {
                    if (File.Exists(candidate))
                    {
                        File.Delete(candidate);
                    }
                }
                catch (IOException)
                {
                    // Best-effort temp cleanup.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private sealed class ModuleHost : IAsyncDisposable
    {
        internal static readonly Guid AssignmentId = Guid.NewGuid();
        internal const long AssignmentVersion = 4;

        private WebApplication _app = null!;
        private string _dbPath = string.Empty;

        private ModuleHost()
        {
            Loader = new FakeLoader();
            Resolver = new FakeResolver();
            Issuer = new FakeIssuer();
        }

        internal FakeLoader Loader { get; }

        internal FakeResolver Resolver { get; }

        internal FakeIssuer Issuer { get; }

        internal long LinkedLocalUserId { get; private set; }

        internal static TenantDestination Destination(Guid tenantId) =>
            new(tenantId, "synthetic", "school_db", AccessGeneration: 7, Revision: 1, CredentialVersion: 1,
                NpgsqlDataSource.Create("Host=localhost;Database=school_db;Username=synthetic"))
            { IsSharedSource = true };

        internal static SchoolSessionOpenSnapshot AllowSnapshot(
            long localUserId, SchoolSessionLicenseSnapshot? license = null) =>
            new(
                new SchoolSessionAccountSnapshot(Verified: true, Status: "Active"),
                new SchoolSessionAssignmentSnapshot(
                    AssignmentId, ModuleDirectorId, TenantId, localUserId, "Active", AssignmentVersion,
                    DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1)),
                ProfileExists: true,
                EntitlementMode: "Personal",
                license ?? new SchoolSessionLicenseSnapshot(
                    "Paid", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1)),
                Archive: null);

        internal static async Task<ModuleHost> CreateAsync()
        {
            var host = new ModuleHost();
            host._dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-school-open-{Guid.NewGuid():N}.db");
            var schoolFactory = new Pencil2DbContextFactory(
                host._dbPath, () => null, encryptionEnabled: false, TimeProvider.System, new FixedUser(1));
            var hasher = new PasswordHasher();

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Server:MinClientVersion"] = "0.1.0",
            });
            builder.Services.Configure<ServerOptions>(builder.Configuration.GetSection(ServerOptions.SectionName));
            builder.Services.AddSingleton<IConfigVersionService, StubConfigVersion>();
            builder.Services.AddSingleton<IDbContextFactory<Pencil2DbContext>>(schoolFactory);
            builder.Services.AddSingleton<TenantOperationScope>();
            builder.Services.AddSingleton<ISchoolSessionSnapshotLoader>(host.Loader);
            builder.Services.AddSingleton<ISchoolSessionDestinationResolver>(host.Resolver);
            builder.Services.AddSingleton<ISchoolSessionIssuer>(host.Issuer);
            new SchoolSessionsModule().Register(builder.Services, builder.Configuration);

            host._app = builder.Build();
            host._app.Use(async (context, next) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Director", out Microsoft.Extensions.Primitives.StringValues values)
                    && Guid.TryParse(values.FirstOrDefault(), out Guid directorId))
                {
                    context.Items[typeof(DirectorActor)] = directorId;
                }

                await next(context);
            });
            new SchoolSessionsModule().Map(host._app);

            await using (Pencil2DbContext db = schoolFactory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.Users.Add(new UserAccount
                {
                    Name = "linked.directeur",
                    FullName = "linked.directeur",
                    Email = "linked@synthetic.local",
                    Role = Roles.Directeur,
                    PasswordHash = hasher.Hash(Password),
                    DirectorAccountId = ModuleDirectorId,
                    IsPersonallyManagedDirector = true,
                    Revision = 0,
                });
                await db.SaveChangesAsync();
                host.LinkedLocalUserId = await db.Users
                    .Where(user => user.Name == "linked.directeur")
                    .Select(user => user.Id)
                    .SingleAsync();
            }

            await host._app.StartAsync();
            return host;
        }

        internal void ResetFakes()
        {
            Loader.Result = null;
            Loader.LastLoad = default;
            Resolver.Handler = _ => throw new InvalidOperationException("No destination configured.");
            Issuer.LastRequest = null;
        }

        internal async Task<HttpResponseMessage> OpenAsync(Guid? actor)
        {
            using HttpClient client = _app.GetTestClient();
            using var request = new HttpRequestMessage(
                HttpMethod.Post, $"/api/v1/director/assignments/{AssignmentId}/open");
            if (actor is { } directorId)
            {
                request.Headers.TryAddWithoutValidation("X-Test-Director", directorId.ToString());
            }

            return await client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            SqliteConnection.ClearAllPools();
            foreach (string candidate in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
            {
                try
                {
                    if (File.Exists(candidate))
                    {
                        File.Delete(candidate);
                    }
                }
                catch (IOException)
                {
                    // Best-effort temp cleanup.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private sealed class FakeLoader : ISchoolSessionSnapshotLoader
    {
        internal SchoolSessionOpenSnapshot? Result { get; set; }

        internal (Guid DirectorId, Guid AssignmentId) LastLoad { get; set; }

        public Task<SchoolSessionOpenSnapshot?> LoadForOpenAsync(Guid directorId, Guid assignmentId, CancellationToken ct)
        {
            LastLoad = (directorId, assignmentId);
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeResolver : ISchoolSessionDestinationResolver
    {
        internal Func<Guid, TenantDestination> Handler { get; set; } =
            _ => throw new InvalidOperationException("No destination configured.");

        public Task<TenantDestination> ResolveAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult(Handler(tenantId));
    }

    private sealed class FakeIssuer : ISchoolSessionIssuer
    {
        internal SchoolSessionIssueRequest? LastRequest { get; set; }

        public Task<(string RawToken, OpaqueSessionRecord Session)> IssueAsync(
            SchoolSessionIssueRequest request, CancellationToken ct)
        {
            LastRequest = request;
            var session = new OpaqueSessionRecord(
                "HASHOPEN", request.LocalUserId, request.UserName, request.Email, request.Role,
                [CycleCodes.Collegial], 1,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(12), DateTimeOffset.UtcNow.AddHours(12))
            {
                TenantId = request.TenantId,
                AccessGeneration = 7,
            };
            return Task.FromResult(("raw-open-token", session));
        }
    }
}

/// <summary>
/// PostgreSQL 19 registry proof (skips without the disposable fixture):
/// binding store + validator + snapshot loader against the real director
/// schema. Disposable loopback cluster only, synthetic rows only.
/// </summary>
public sealed class DirectorLicenseSchoolSessionsPostgresTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    [MultiSchoolPostgreSqlFact]
    public async Task ValidatorBoundSessionHonorsVersionCutoffAndBindingRevocation()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection registry = new(db.RegistryAdmin);
        await registry.OpenAsync();
        await ExecuteAsync(registry, CoreDirectorDdl);
        await ExecuteAsync(registry, SchoolSessionsSql());

        Guid directorId = Guid.NewGuid();
        Guid assignmentId = Guid.NewGuid();
        Guid tenantId = db.IdA;
        string tokenHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("synthetic-open-token")));

        await ExecuteAsync(registry, """
            INSERT INTO director.accounts (id, full_name, contact, verified_at, password_hash, security_version, status)
            VALUES (@director, 'Synthetic Director', 'director@synthetic.local', @now, 'hash', 1, 'Active');
            INSERT INTO director.school_profiles (tenant_id, school_code, school_name, academy, directorate, commune, cycles)
            VALUES (@tenant, 'SCH-A', 'Synthetic A', 'Academy', 'Directorate', 'Commune', ARRAY['collegial']);
            INSERT INTO director.entitlement_sources (tenant_id, mode, revision)
            VALUES (@tenant, 'Personal', 1);
            INSERT INTO director.licenses (director_id, kind, starts_at, ends_at, revision, operation_id)
            VALUES (@director, 'Paid', '2026-01-01T00:00:00Z', '2027-06-01T00:00:00Z', 1, @op);
            INSERT INTO director.assignments (id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at)
            VALUES (@assignment, @director, @tenant, 7, 'Active', 3, '2026-01-01T00:00:00Z', '2027-01-01T10:00:00Z');
            """, command =>
        {
            command.Parameters.AddWithValue("director", directorId);
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("assignment", assignmentId);
            command.Parameters.AddWithValue("op", Guid.NewGuid());
            command.Parameters.AddWithValue("now", Now);
        });

        await using NpgsqlDataSource entitlements = NpgsqlDataSource.Create(db.RegistryAdmin);
        var bindings = new DirectorSchoolSessionBindingStore(entitlements);
        await bindings.RecordAsync(new SchoolSessionBindingRecord(
            tokenHash, assignmentId, 3, directorId, tenantId, 7, 5, Now), CancellationToken.None);
        SchoolSessionBindingRecord? found = await bindings.FindByTokenHashAsync(tokenHash, CancellationToken.None);
        Assert.NotNull(found);
        Assert.Equal(assignmentId, found.AssignmentId);

        var clock = new StubClock(Now);
        var validator = new DirectorSchoolSessionAssignmentValidator(entitlements, clock);
        var session = new OpaqueSessionRecord(
            tokenHash, 7, "director", null, Roles.Directeur, ["collegial"], 1,
            Now, Now.AddHours(1), Now.AddHours(1))
        {
            TenantId = tenantId,
            AccessGeneration = 5,
        };

        SchoolSessionDecision allowed = await validator.ValidateAsync(session, tenantId, 5, CancellationToken.None);
        Assert.Equal(SchoolSessionDecisionKind.Allowed, allowed.Kind);

        await ExecuteAsync(registry, "UPDATE director.assignments SET version = 4 WHERE id = @assignment;",
            command => command.Parameters.AddWithValue("assignment", assignmentId));
        SchoolSessionDecision stale = await validator.ValidateAsync(session, tenantId, 5, CancellationToken.None);
        Assert.Equal("ASSIGNMENT_VERSION_STALE", stale.ReasonCode);

        await ExecuteAsync(registry,
            "UPDATE director.assignments SET version = 3, ends_at = '2026-12-15T09:00:00Z' WHERE id = @assignment;",
            command => command.Parameters.AddWithValue("assignment", assignmentId));
        SchoolSessionDecision cutoff = await validator.ValidateAsync(session, tenantId, 5, CancellationToken.None);
        Assert.Equal("ASSIGNMENT_CUTOFF_PASSED", cutoff.ReasonCode);

        var loader = new DirectorSchoolSessionSnapshotLoader(entitlements);
        Assert.Null(await loader.LoadForOpenAsync(Guid.NewGuid(), assignmentId, CancellationToken.None));
        SchoolSessionOpenSnapshot? snapshot =
            await loader.LoadForOpenAsync(directorId, assignmentId, CancellationToken.None);
        Assert.NotNull(snapshot);
        Assert.Equal("Personal", snapshot.EntitlementMode);

        Assert.Equal(1, await bindings.RevokeForAssignmentAsync(assignmentId, CancellationToken.None));
        await ExecuteAsync(registry,
            "UPDATE director.assignments SET ends_at = '2027-01-01T10:00:00Z' WHERE id = @assignment;",
            command => command.Parameters.AddWithValue("assignment", assignmentId));
        SchoolSessionDecision unbound = await validator.ValidateAsync(session, tenantId, 5, CancellationToken.None);
        Assert.Equal("ASSIGNMENT_SESSION_REQUIRED", unbound.ReasonCode);
    }

    private static string SchoolSessionsSql()
    {
        using Stream? stream = typeof(SchoolSessionsModule).Assembly.GetManifestResourceStream(
            typeof(SchoolSessionsModule).Assembly.GetManifestResourceNames()
                .Single(name => name.EndsWith("SchoolSessions.sql", StringComparison.Ordinal)));
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!);
        return reader.ReadToEnd();
    }

    private const string CoreDirectorDdl = """
        CREATE SCHEMA IF NOT EXISTS director;
        CREATE TABLE IF NOT EXISTS director.accounts (
            id uuid PRIMARY KEY, full_name text NOT NULL, contact text UNIQUE NOT NULL,
            verified_at timestamptz NULL, password_hash text NOT NULL,
            security_version bigint NOT NULL DEFAULT 1, status text NOT NULL DEFAULT 'Pending',
            created_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS director.school_profiles (
            tenant_id uuid PRIMARY KEY, school_code text UNIQUE NOT NULL, school_name text NOT NULL,
            academy text NOT NULL DEFAULT '', directorate text NOT NULL DEFAULT '', commune text NOT NULL DEFAULT '',
            cycles text[] NOT NULL DEFAULT '{}', created_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS director.assignments (
            id uuid PRIMARY KEY, director_id uuid NOT NULL, tenant_id uuid NOT NULL,
            local_user_id bigint NULL, status text NOT NULL, version bigint NOT NULL DEFAULT 1,
            starts_at timestamptz NULL, ends_at timestamptz NULL);
        CREATE TABLE IF NOT EXISTS director.licenses (
            director_id uuid PRIMARY KEY, kind text NOT NULL, starts_at timestamptz NOT NULL,
            ends_at timestamptz NOT NULL, revision bigint NOT NULL DEFAULT 1, operation_id uuid UNIQUE NOT NULL);
        CREATE TABLE IF NOT EXISTS director.entitlement_sources (
            tenant_id uuid PRIMARY KEY, mode text NOT NULL, revision bigint NOT NULL DEFAULT 1,
            migration_operation_id uuid UNIQUE NULL, switched_at timestamptz NULL);
        CREATE TABLE IF NOT EXISTS director.archives (
            id uuid PRIMARY KEY, tenant_id uuid NOT NULL, generation bigint NOT NULL,
            cutoff timestamptz NOT NULL, purge_at timestamptz NOT NULL, status text NOT NULL,
            revision bigint NOT NULL DEFAULT 1, claim_id uuid NULL, manifest_ref text NULL,
            UNIQUE (tenant_id, generation));
        """;

    private static async Task ExecuteAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlCommand command = new(sql, connection);
        configure?.Invoke(command);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class StubClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
