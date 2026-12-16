using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Common;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Persistence;
using Pencil2.Server.Realtime;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Invitations;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tests.MultiSchool;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

public sealed class DirectorLicenseRemediationB1ToB4Tests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan TestWaitTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task B4SyntheticDeliveryIsForbiddenInProductionEvenWhenConfigOverridesEnvironment()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DirectorLicensing:Identity:Delivery"] = "Synthetic",
                ["DirectorLicensing:Identity:Environment"] = "Testing",
            })
            .Build();

        await using NpgsqlDataSource unusedDs = NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(Environments.Production));
        services.AddSingleton(new DirectorDatabase(unusedDs, unusedDs, unusedDs, unusedDs));

        var module = new DirectorIdentityModule();
        Assert.Throws<InvalidOperationException>(() => module.Register(services, config));

        // Even if host environment is registered after Module.Register, resolving delivery fails closed.
        var lateServices = new ServiceCollection();
        lateServices.AddSingleton(new DirectorDatabase(unusedDs, unusedDs, unusedDs, unusedDs));
        module.Register(lateServices, config);
        lateServices.AddSingleton<IHostEnvironment>(new TestHostEnvironment(Environments.Production));
        using ServiceProvider lateProvider = lateServices.BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() =>
            lateProvider.GetRequiredService<IDirectorContactDelivery>());

        // Allowed in Testing and Development host environments.
        foreach (string allowedEnv in new[] { "Testing", Environments.Development })
        {
            var okServices = new ServiceCollection();
            okServices.AddSingleton<IHostEnvironment>(new TestHostEnvironment(allowedEnv));
            okServices.AddSingleton(new DirectorDatabase(unusedDs, unusedDs, unusedDs, unusedDs));
            module.Register(okServices, config);
            using ServiceProvider okProvider = okServices.BuildServiceProvider();
            Assert.IsType<DirectorIdentitySyntheticDelivery>(
                okProvider.GetRequiredService<IDirectorContactDelivery>());
        }
    }

    [Fact]
    public async Task B3FirstSetupProgressClosesAfterCompletionAndCutover()
    {
        string dbPath = NewTempSqlitePath("first-setup-progress");
        string opPath = NewTempSqlitePath("first-setup-progress-op");
        try
        {
            Pencil2DbContextFactory factory = new(
                dbPath, () => null, encryptionEnabled: false, TimeProvider.System, new FixedCurrentUser(1));
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.Users.Add(new UserAccount
                {
                    Name = "dir1",
                    FullName = "Director One",
                    Role = Roles.Directeur,
                    PasswordHash = "hash",
                    Disabled = false,
                });
                await db.SaveChangesAsync();

                long userId = await db.Users.Select(u => u.Id).FirstAsync();
                db.Settings.Add(new SettingRow
                {
                    Key = $"first_directeur.operation_id:{userId}",
                    Value = "activation-op-1",
                });
                await db.SaveChangesAsync();
            }

            Guid tenantId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
            var resolver = new StubInvitationResolver(
                new InvitationTenantDestination(tenantId, "DEMO-A", factory, SchoolDatabaseVerifiedEmpty: false));
            var cutoverGuard = new ToggleCutoverGuard();
            var store = new DbFirstSetupProgressStore(
                resolver, TimeProvider.System, authorizer: null, options: null, cutoverGuard: cutoverGuard);

            FirstSetupProgressWire teamWire = BuildProgressWire(tenantId, "DEMO-A", "Team", ["VerifyAndActivate"]);
            FirstSetupProgressResult initialSave = await store.SaveAsync(
                "DEMO-A", teamWire, FirstSetupProgressExpectedRevision.None, sessionToken: null, CancellationToken.None);
            Assert.Equal(FirstSetupProgressOutcome.Saved, initialSave.Outcome);
            Assert.Equal(1, initialSave.Revision);

            FirstSetupProgressResult beforeCutoverLoad = await store.LoadAsync(
                "DEMO-A", tenantId, sessionToken: null, CancellationToken.None);
            Assert.Equal(FirstSetupProgressOutcome.Found, beforeCutoverLoad.Outcome);

            // Cutover/archive closes both load and save immediately.
            cutoverGuard.IsClosed = true;
            Assert.Equal(
                FirstSetupProgressOutcome.Forbidden,
                (await store.LoadAsync("DEMO-A", tenantId, sessionToken: null, CancellationToken.None)).Outcome);
            Assert.Equal(
                FirstSetupProgressOutcome.Forbidden,
                (await store.SaveAsync(
                    "DEMO-A", teamWire, FirstSetupProgressExpectedRevision.Exact(1), sessionToken: null, CancellationToken.None)).Outcome);

            // Re-open guard to exercise completion closure.
            cutoverGuard.IsClosed = false;
            FirstSetupProgressWire completedWire = BuildProgressWire(
                tenantId, "DEMO-A", "Completed", ["VerifyAndActivate", "DocumentIdentity", "CalendarAndCycles", "Team", "Import", "FinalVerification"]);
            FirstSetupProgressResult completeSave = await store.SaveAsync(
                "DEMO-A", completedWire, FirstSetupProgressExpectedRevision.Exact(1), sessionToken: null, CancellationToken.None);
            Assert.Equal(FirstSetupProgressOutcome.Saved, completeSave.Outcome);
            Assert.Equal(2, completeSave.Revision);

            // Once Completed, both GET and further PUT fail with Forbidden.
            Assert.Equal(
                FirstSetupProgressOutcome.Forbidden,
                (await store.LoadAsync("DEMO-A", tenantId, sessionToken: null, CancellationToken.None)).Outcome);
            Assert.Equal(
                FirstSetupProgressOutcome.Forbidden,
                (await store.SaveAsync(
                    "DEMO-A", completedWire, FirstSetupProgressExpectedRevision.Exact(2), sessionToken: null, CancellationToken.None)).Outcome);
        }
        finally
        {
            DeleteSqliteFiles(dbPath, opPath);
        }
    }

    [Fact]
    public async Task B2SuspendedOfficesListAndReapprovalEnforceSuccessorAndOneOfficeSecretRotation()
    {
        string dbPath = NewTempSqlitePath("b2-office-school");
        string opPath = NewTempSqlitePath("b2-office-op");
        try
        {
            var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
            Pencil2DbContextFactory schoolFactory = new(
                dbPath, () => null, encryptionEnabled: false, clock, new FixedCurrentUser(10));
            await using (Pencil2DbContext db = schoolFactory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.SchoolIdentity.Add(new SchoolIdentityRow
                {
                    Key = SchoolIdentityKeys.SchoolName,
                    Value = "Lycée B2 Test",
                });
                db.Users.AddRange(
                    new UserAccount { Id = 10, Name = "succ-dir", FullName = "Successor Dir", Role = Roles.Directeur, PasswordHash = "h", Disabled = false },
                    new UserAccount { Id = 11, Name = "censeur1", FullName = "Censeur One", Role = Roles.Censeur, PasswordHash = "h", Disabled = false },
                    new UserAccount { Id = 12, Name = "disabled-staff", FullName = "Old Disabled", Role = Roles.Surveillant, PasswordHash = "h", Disabled = true });
                await db.SaveChangesAsync();
            }

            DbContextOptions<ServerOperationalDbContext> opOptions = new DbContextOptionsBuilder<ServerOperationalDbContext>()
                .UseSqlite($"Data Source={opPath}")
                .AddInterceptors(new SqlitePragmaInterceptor(static () => null, encryptionEnabled: false))
                .Options;
            var opFactory = new TestOperationalFactory(opOptions);
            await using (ServerOperationalDbContext opDb = await opFactory.CreateDbContextAsync())
            {
                await opDb.EnsureOperationalSchemaAsync();
            }

            Guid tenantId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
            Guid oldAssignmentId = Guid.Parse("11111111-1111-1111-1111-111111111111");
            Guid successorAssignmentId = Guid.Parse("22222222-2222-2222-2222-222222222222");

            var ambientDb = new AmbientDbScope(schoolFactory);
            var assignmentValidator = new ConfigurableAssignmentValidator(tenantId, successorAssignmentId);
            var approvalGuard = new ConfigurableApprovalGuard(tenantId, successorAssignmentId);
            var store = new OfficeBindingStore(
                ambientDb,
                schoolFactory,
                opFactory,
                new PasswordHasher(),
                new EfUserCredentialStore(schoolFactory, clock, ambientDb),
                clock,
                Options.Create(new OfficeBindingOptions()),
                configVersion: null,
                tenantScope: null,
                assignmentValidator: assignmentValidator);

            // Seed 2 active office bindings and 1 manually revoked binding via real store flows.
            CreateOfficeEnrollmentResponse e1 = await store.CreateEnrollmentAsync(
                tenantId, "DEMO-B2", 10, "pred-dir", "Front Desk", null, CancellationToken.None);
            RedeemEnrollmentOutcome r1 = await store.RedeemEnrollmentAsync(
                tenantId, "DEMO-B2", e1.EnrollmentToken, "Front Desk", CancellationToken.None);
            Assert.Equal(RedeemEnrollmentOutcomeKind.Succeeded, r1.Kind);
            OfficeBindingCredentialsResponse cred1 = r1.Credentials!;

            CreateOfficeEnrollmentResponse e2 = await store.CreateEnrollmentAsync(
                tenantId, "DEMO-B2", 10, "pred-dir", "Archive PC", null, CancellationToken.None);
            RedeemEnrollmentOutcome r2 = await store.RedeemEnrollmentAsync(
                tenantId, "DEMO-B2", e2.EnrollmentToken, "Archive PC", CancellationToken.None);
            Assert.Equal(RedeemEnrollmentOutcomeKind.Succeeded, r2.Kind);
            OfficeBindingCredentialsResponse cred2 = r2.Credentials!;

            CreateOfficeEnrollmentResponse e3 = await store.CreateEnrollmentAsync(
                tenantId, "DEMO-B2", 10, "pred-dir", "Revoked PC", null, CancellationToken.None);
            RedeemEnrollmentOutcome r3 = await store.RedeemEnrollmentAsync(
                tenantId, "DEMO-B2", e3.EnrollmentToken, "Revoked PC", CancellationToken.None);
            Assert.Equal(RedeemEnrollmentOutcomeKind.Succeeded, r3.Kind);
            OfficeBindingCredentialsResponse revokedCred = r3.Credentials!;
            await store.RevokeBindingAsync(tenantId, revokedCred.BindingId, 10, CancellationToken.None);

            // Suspend all 3 under oldAssignmentId.
            Assert.True(await store.SuspendBindingForAssignmentAsync(tenantId, cred1.BindingId, oldAssignmentId, 10, CancellationToken.None));
            Assert.True(await store.SuspendBindingForAssignmentAsync(tenantId, cred2.BindingId, oldAssignmentId, 10, CancellationToken.None));
            Assert.True(await store.SuspendBindingForAssignmentAsync(tenantId, revokedCred.BindingId, oldAssignmentId, 10, CancellationToken.None));

            // Old secrets must fail binding validation while suspended.
            Assert.NotEqual(
                OfficeBindingValidationStatus.Active,
                (await store.ValidateBindingAsync(tenantId, cred1.BindingId, cred1.BindingSecret, false, CancellationToken.None)).Status);

            var currentActor = new SwitchableActor(10, Roles.Directeur, "succ-dir");
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton(ambientDb);
            builder.Services.AddSingleton<IUnitOfWork>(new EfUnitOfWork(ambientDb));
            builder.Services.AddSingleton(store);
            builder.Services.AddSingleton<ServerRequestContextAccessor>();
            builder.Services.AddSingleton<IActorProvider>(currentActor);
            builder.Services.AddSingleton<ISuccessorOfficeApprovalGuard>(approvalGuard);
            builder.Services.AddSingleton<ISchoolSessionAssignmentValidator>(assignmentValidator);
            await using WebApplication app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.SetTenantBinding(new TenantRequestBinding(tenantId, "DEMO-B2", 1, "Personal"));
                var accessor = context.RequestServices.GetRequiredService<ServerRequestContextAccessor>();
                var actor = context.RequestServices.GetRequiredService<IActorProvider>().Current;
                var session = new OpaqueSessionRecord(
                    "token-hash", actor.UserId, actor.Username, null,
                    actor.Roles.First(), ["secondary_collegial"], 1,
                    clock.GetUtcNow(), clock.GetUtcNow().AddHours(8), clock.GetUtcNow().AddHours(2));
                using IDisposable scope = accessor.BeginScope(new ServerRequestContext(session, "secondary_collegial", null, null));
                await next();
            });
            app.MapOfficeSuspensionEndpoints();
            await app.StartAsync();
            using HttpClient client = app.GetTestClient();

            // Non-directeur is forbidden.
            currentActor.Set(11, Roles.Censeur, "censeur1");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/admin/offices/suspended")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/admin/offices/{cred1.BindingId:D}/reapprove", null)).StatusCode);

            // Departing / ineligible / expired director rejected by ISuccessorOfficeApprovalGuard.
            currentActor.Set(10, Roles.Directeur, "succ-dir");
            approvalGuard.DenyNext(403, SchoolSessionReasonCodes.AssignmentEnded, "Only active successor allowed.");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/admin/offices/suspended")).StatusCode);
            approvalGuard.DenyNext(403, SchoolSessionReasonCodes.LicenseExpired, "Paid/Grant license required.");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/admin/offices/{cred1.BindingId:D}/reapprove", null)).StatusCode);

            // Eligible successor lists suspended bindings without leaking any secret fields.
            using HttpResponseMessage listResp = await client.GetAsync("/api/v1/admin/offices/suspended");
            Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
            string rawListJson = await listResp.Content.ReadAsStringAsync();
            Assert.DoesNotContain("Secret", rawListJson, StringComparison.OrdinalIgnoreCase);
            SuspendedOfficesResponse? listed = await JsonSerializer.DeserializeAsync<SuspendedOfficesResponse>(
                new MemoryStream(System.Text.Encoding.UTF8.GetBytes(rawListJson)), WebJson);
            Assert.NotNull(listed);
            Assert.Equal(3, listed!.Offices.Count);
            SuspendedOfficeBindingDto listedRevoked = Assert.Single(listed.Offices, b => b.BindingId == revokedCred.BindingId);
            Assert.False(listedRevoked.CanReapprove);
            Assert.Equal(OfficeBindingStatuses.Revoked, listedRevoked.PreviousStatus);

            // Previously revoked binding cannot be resurrected.
            using HttpResponseMessage revokedResp = await client.PostAsync($"/api/v1/admin/offices/{revokedCred.BindingId:D}/reapprove", null);
            Assert.Equal(HttpStatusCode.Conflict, revokedResp.StatusCode);
            ApiErrorResponse? revokedErr = await revokedResp.Content.ReadFromJsonAsync<ApiErrorResponse>(WebJson);
            Assert.Equal(OfficeBindingErrorCodes.PreviouslyRevoked, revokedErr?.Code);

            // Reapproving office 1 rotates credentials via a one-time enrollment while leaving office 2 suspended.
            using HttpResponseMessage reapprove1 = await client.PostAsJsonAsync(
                $"/api/v1/admin/offices/{cred1.BindingId:D}/reapprove",
                new ReapproveOfficeRequest("Front Desk Approved"));
            Assert.Equal(HttpStatusCode.OK, reapprove1.StatusCode);
            CreateOfficeEnrollmentResponse? inv1 = await reapprove1.Content.ReadFromJsonAsync<CreateOfficeEnrollmentResponse>(WebJson);
            Assert.NotNull(inv1);
            Assert.False(string.IsNullOrWhiteSpace(inv1!.EnrollmentToken));

            // Old binding secret 1 remains rejected forever; redeeming enrollment mints brand-new secret & binding.
            Assert.NotEqual(
                OfficeBindingValidationStatus.Active,
                (await store.ValidateBindingAsync(tenantId, cred1.BindingId, cred1.BindingSecret, false, CancellationToken.None)).Status);
            RedeemEnrollmentOutcome redeemed1 = await store.RedeemEnrollmentAsync(
                tenantId, "DEMO-B2", inv1.EnrollmentToken, inv1.OfficeLabel, CancellationToken.None);
            Assert.Equal(RedeemEnrollmentOutcomeKind.Succeeded, redeemed1.Kind);
            Assert.NotEqual(cred1.BindingId, redeemed1.Credentials!.BindingId);
            Assert.NotEqual(cred1.BindingSecret, redeemed1.Credentials.BindingSecret);
            Assert.Equal(
                OfficeBindingValidationStatus.Active,
                (await store.ValidateBindingAsync(
                    tenantId, redeemed1.Credentials.BindingId, redeemed1.Credentials.BindingSecret, false, CancellationToken.None)).Status);

            // Office 2 is still suspended and fails validation until individually reapproved.
            Assert.NotEqual(
                OfficeBindingValidationStatus.Active,
                (await store.ValidateBindingAsync(tenantId, cred2.BindingId, cred2.BindingSecret, false, CancellationToken.None)).Status);
            OfficeBindingDirectoryResponse dirAfterOne = await store.ListDirectoryAsync(tenantId, CancellationToken.None);
            Assert.Equal(1, dirAfterOne.Bindings.Count(b => b.Status == OfficeBindingStatuses.Active));

            // Reapproving office 1 again is rejected cleanly (already retired).
            using HttpResponseMessage reapprove1Again = await client.PostAsync(
                $"/api/v1/admin/offices/{cred1.BindingId:D}/reapprove", null);
            Assert.Equal(HttpStatusCode.Conflict, reapprove1Again.StatusCode);

            // Reapproving office 2 individually works without affecting office 1 or re-enabling previously disabled staff.
            using HttpResponseMessage reapprove2 = await client.PostAsync(
                $"/api/v1/admin/offices/{cred2.BindingId:D}/reapprove", null);
            Assert.Equal(HttpStatusCode.OK, reapprove2.StatusCode);

            await using (Pencil2DbContext verifyDb = schoolFactory.CreateDbContext())
            {
                UserAccount previouslyDisabled = await verifyDb.Users.FirstAsync(u => u.Id == 12);
                Assert.True(previouslyDisabled.Disabled);
            }
        }
        finally
        {
            DeleteSqliteFiles(dbPath, opPath);
        }
    }

    [Fact]
    public async Task B1OfficeWatchGateStopsBroadcastImmediatelyWhenValidatorDeniesRevokedDeviceSession()
    {
        string schoolPath = NewTempSqlitePath("b1-watch-school");
        string opPath = NewTempSqlitePath("b1-watch-op");
        try
        {
            var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
            Pencil2DbContextFactory schoolFactory = new(
                schoolPath, () => null, encryptionEnabled: false, clock, new FixedCurrentUser(1));
            await using (Pencil2DbContext db = schoolFactory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
            }

            DbContextOptions<ServerOperationalDbContext> opOptions = new DbContextOptionsBuilder<ServerOperationalDbContext>()
                .UseSqlite($"Data Source={opPath}")
                .AddInterceptors(new SqlitePragmaInterceptor(static () => null, encryptionEnabled: false))
                .Options;
            var opFactory = new TestOperationalFactory(opOptions);
            await using (ServerOperationalDbContext opDb = await opFactory.CreateDbContextAsync())
            {
                await opDb.EnsureOperationalSchemaAsync();
            }

            Guid tenantId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
            var bindingStore = new InMemoryBindingStore();
            var sessionStore = new DbOpaqueSessionStore(
                opFactory, clock, Options.Create(new ServerOptions()), assignmentBindings: bindingStore);

            Guid assignmentId = Guid.Parse("33333333-3333-3333-3333-333333333333");
            Guid directorId = Guid.Parse("44444444-4444-4444-4444-444444444444");
            Guid deviceId = Guid.Parse("55555555-5555-5555-5555-555555555555");

            (string rawToken, _) = await sessionStore.CreateForAssignmentAsync(
                userId: 1,
                userName: "dir",
                email: null,
                role: Roles.Directeur,
                allowedCycles: ["secondary_collegial"],
                assignmentId: assignmentId,
                assignmentVersion: 1,
                directorId: directorId,
                deviceId: deviceId);

            // Both the session binding record and validator see the bound deviceId.
            Assert.Equal(deviceId, bindingStore.LastRecorded?.DeviceId);

            await using NpgsqlDataSource dummySource = NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused");
            var validator = new ToggleDeviceSessionValidator();
            var gate = new OfficeWatchGate(
                sessionStore,
                schoolFactory,
                new OfficeRevisionReader(schoolFactory),
                tenantRouter: new SingleTenantWatchRouter(tenantId, "DEMO-W", dummySource),
                tenantScope: new TenantOperationScope(),
                liveAuthorization: new AllowLiveAuth(),
                revisionReader: (_, _, _, _) => Task.FromResult("rev-1"),
                assignmentValidator: validator);

            var target = new OfficeWatch(OfficeScreen.DailyAbsences);
            (string rev, TenantOfficeWatchPin? pin) = await gate.TickAsync(
                target, rawToken, "secondary_collegial", "daily-absences", "2026/2027",
                "DEMO-W", pinned: null, CancellationToken.None);
            Assert.Equal("rev-1", rev);

            // Simulate personal device revocation severing the school session binding.
            validator.Revoked = true;
            await Assert.ThrowsAsync<HubException>(() => gate.TickAsync(
                target, rawToken, "secondary_collegial", "daily-absences", "2026/2027",
                "DEMO-W", pin, CancellationToken.None));
        }
        finally
        {
            DeleteSqliteFiles(schoolPath, opPath);
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V04LoginAutoEnrolsMaxTwoDevicesAndRevokingDeviceSeversOnlyThatDeviceSchoolAndPersonalSessions()
    {
        await using var pg = await B1B4PgHarness.CreateAsync();
        await pg.SeedActiveDirectorWithPaidAssignmentAsync("b1.director@example.com", "StrongPass!123");

        await using WebApplication app = await pg.BuildHostAsync();
        using HttpClient anon = app.GetTestClient();

        // Login #1 without deviceKey auto-enrolls device 1 and returns single-issue deviceKey.
        using HttpResponseMessage l1Resp = await anon.PostAsJsonAsync("/api/v1/director/login", new
        {
            contact = "b1.director@example.com",
            password = "StrongPass!123",
            displayName = "Office PC",
        });
        Assert.Equal(HttpStatusCode.OK, l1Resp.StatusCode);
        JsonElement l1 = await l1Resp.Content.ReadFromJsonAsync<JsonElement>();
        string token1 = l1.GetProperty("token").GetString()!;
        Guid device1 = l1.GetProperty("deviceId").GetGuid();
        string device1Key = l1.GetProperty("deviceKey").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(device1Key));

        // Login #2 without deviceKey (even with identical displayName!) auto-enrolls distinct device 2.
        using HttpResponseMessage l2Resp = await anon.PostAsJsonAsync("/api/v1/director/login", new
        {
            contact = "b1.director@example.com",
            password = "StrongPass!123",
            displayName = "Office PC",
        });
        Assert.Equal(HttpStatusCode.OK, l2Resp.StatusCode);
        JsonElement l2 = await l2Resp.Content.ReadFromJsonAsync<JsonElement>();
        string token2 = l2.GetProperty("token").GetString()!;
        Guid device2 = l2.GetProperty("deviceId").GetGuid();
        string device2Key = l2.GetProperty("deviceKey").GetString()!;
        Assert.NotEqual(device1, device2);
        Assert.NotEqual(device1Key, device2Key);

        // Login #3 without deviceKey is rejected (max 2 devices enforced even absent proof).
        using HttpResponseMessage l3Resp = await anon.PostAsJsonAsync("/api/v1/director/login", new
        {
            contact = "b1.director@example.com",
            password = "StrongPass!123",
            displayName = "Office PC",
        });
        Assert.Equal(HttpStatusCode.Conflict, l3Resp.StatusCode);
        JsonElement l3 = await l3Resp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("DEVICE_LIMIT_REACHED", l3.GetProperty("code").GetString());

        // Re-login with device1Key succeeds without deviceKey re-issue.
        using HttpResponseMessage l1ReuseResp = await anon.PostAsJsonAsync("/api/v1/director/login", new
        {
            contact = "b1.director@example.com",
            password = "StrongPass!123",
            deviceKey = device1Key,
        });
        Assert.Equal(HttpStatusCode.OK, l1ReuseResp.StatusCode);
        JsonElement l1Reuse = await l1ReuseResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(device1, l1Reuse.GetProperty("deviceId").GetGuid());
        Assert.False(l1Reuse.TryGetProperty("deviceKey", out _));
        token1 = l1Reuse.GetProperty("token").GetString()!;

        // Open school sessions via real /api/v1/director/assignments/{id}/open endpoint on both device1 and device2.
        string schoolToken1 = await OpenSchoolSessionAsync(anon, token1, pg.AssignmentId);
        string schoolToken2 = await OpenSchoolSessionAsync(anon, token2, pg.AssignmentId);

        Assert.Equal(device1, await pg.ScalarNullableGuidAsync(
            "SELECT device_id FROM director.school_session_bindings WHERE token_hash = @h", SchoolSessionHash(schoolToken1)));
        Assert.Equal(device2, await pg.ScalarNullableGuidAsync(
            "SELECT device_id FROM director.school_session_bindings WHERE token_hash = @h", SchoolSessionHash(schoolToken2)));

        // Revoking device1 kills device1's personal + school sessions without touching device2 or license.
        using (var revokeReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/director/devices/{device1:D}/revoke"))
        {
            revokeReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token2);
            using HttpResponseMessage revokeResp = await anon.SendAsync(revokeReq);
            Assert.Equal(HttpStatusCode.OK, revokeResp.StatusCode);
        }

        // Device 1 personal session is dead.
        using (var me1Req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/director/me"))
        {
            me1Req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token1);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anon.SendAsync(me1Req)).StatusCode);
        }

        // Device 1 school session binding is gone and validator denies it immediately.
        Assert.Equal(0L, await pg.ScalarLongAsync(
            "SELECT count(*) FROM director.school_session_bindings WHERE token_hash = @h", SchoolSessionHash(schoolToken1)));

        ISchoolSessionAssignmentValidator validator = app.Services.GetRequiredService<ISchoolSessionAssignmentValidator>();
        SchoolSessionDecision d1Decision = await validator.ValidateAsync(
            SyntheticSchoolOpaqueRecord(pg.SchoolUserId, schoolToken1), pg.TenantId, 1, CancellationToken.None);
        Assert.Equal(SchoolSessionDecisionKind.Denied, d1Decision.Kind);

        // Device 2 personal session, school session, and personal Paid license remain fully intact.
        using (var me2Req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/director/me"))
        {
            me2Req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token2);
            Assert.Equal(HttpStatusCode.OK, (await anon.SendAsync(me2Req)).StatusCode);
        }

        SchoolSessionDecision d2Decision = await validator.ValidateAsync(
            SyntheticSchoolOpaqueRecord(pg.SchoolUserId, schoolToken2), pg.TenantId, 1, CancellationToken.None);
        Assert.Equal(SchoolSessionDecisionKind.Allowed, d2Decision.Kind);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V26DuplicateRegisterReturnsUniformAcceptedAndPreservesPendingSecret()
    {
        await using var pg = await B1B4PgHarness.CreateAsync();
        await using WebApplication app = await pg.BuildHostAsync();
        using HttpClient client = app.GetTestClient();

        // 1. Fresh Pending registration -> 202 Accepted without directorId.
        using HttpResponseMessage r1 = await client.PostAsJsonAsync("/api/v1/director/accounts", new
        {
            fullName = "Real Director",
            contact = "dup.test@example.com",
            password = "RealPassword!123",
        });
        Assert.Equal(HttpStatusCode.Accepted, r1.StatusCode);
        JsonElement b1 = await r1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(b1.GetProperty("accepted").GetBoolean());
        Assert.Equal("Pending", b1.GetProperty("status").GetString());
        Assert.False(b1.GetProperty("verified").GetBoolean());
        Assert.False(b1.TryGetProperty("directorId", out _));

        // 2. Duplicate registration with WRONG password -> uniform 202, original full_name and password preserved.
        using HttpResponseMessage rWrong = await client.PostAsJsonAsync("/api/v1/director/accounts", new
        {
            fullName = "Attacker Overwrite",
            contact = "dup.test@example.com",
            password = "AttackerPassword!999",
        });
        Assert.Equal(HttpStatusCode.Accepted, rWrong.StatusCode);
        JsonElement bWrong = await rWrong.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(b1.GetRawText(), bWrong.GetRawText());
        Assert.Equal("Real Director", await pg.ScalarTextAsync(
            "SELECT full_name FROM director.accounts WHERE contact = @c", "dup.test@example.com"));

        // 3. Real owner verifies using original code & can log in with RealPassword!123 (AttackerPassword fails).
        DirectorIdentitySyntheticDelivery synthetic = app.Services.GetRequiredService<DirectorIdentitySyntheticDelivery>();
        Assert.True(synthetic.TryGetCode("dup.test@example.com", "Verify", out string? code));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/director/verify", new
        {
            contact = "dup.test@example.com",
            code,
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/director/login", new
        {
            contact = "dup.test@example.com",
            password = "AttackerPassword!999",
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/director/login", new
        {
            contact = "dup.test@example.com",
            password = "RealPassword!123",
        })).StatusCode);

        // 4. Duplicate registration on an ALREADY Active contact also returns identical 202 Accepted (no 409 oracle).
        using HttpResponseMessage rActive = await client.PostAsJsonAsync("/api/v1/director/accounts", new
        {
            fullName = "Duplicate Probe",
            contact = "dup.test@example.com",
            password = "RealPassword!123",
        });
        Assert.Equal(HttpStatusCode.Accepted, rActive.StatusCode);
        JsonElement bActive = await rActive.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(b1.GetRawText(), bActive.GetRawText());
    }

    private static string NewTempSqlitePath(string prefix) =>
        Path.Combine(Path.GetTempPath(), $"pencil2-{prefix}-{Guid.NewGuid():N}.db");

    private static void DeleteSqliteFiles(params string[] paths)
    {
        foreach (string path in paths)
        {
            foreach (string candidate in new[] { path, path + "-wal", path + "-shm" })
            {
                try
                {
                    if (File.Exists(candidate))
                    {
                        File.Delete(candidate);
                    }
                }
                catch
                {
                    // Best-effort cleanup of temp test files.
                }
            }
        }
    }

    private static FirstSetupProgressWire BuildProgressWire(
        Guid tenantId, string loginCode, string currentStep, IReadOnlyList<string> completedSteps) =>
        new(
            tenantId, loginCode, currentStep,
            completedSteps, ["activation-op-1"], ImportDeferred: false,
            TeamMembers: [new FirstSetupProgressWireTeamMember("Censeur One", "censeur1", Roles.Censeur, "team-op-1")],
            DocumentAcademy: "Academy", DocumentDirectorate: "Directorate",
            DocumentSchoolName: "Demo School", DocumentCommune: "Commune",
            DocumentDirectorName: "Demo Director", CurrentSchoolYear: "2026/2027",
            SelectedCycleCodes: ["secondary_collegial"],
            UpdatedAtUtc: new DateTimeOffset(2026, 12, 15, 8, 0, 0, TimeSpan.Zero));

    private static async Task<string> OpenSchoolSessionAsync(HttpClient client, string directorToken, Guid assignmentId)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/director/assignments/{assignmentId:D}/open");
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", directorToken);
        using HttpResponseMessage resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        JsonElement body = await resp.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("token").GetString()!;
    }

    private static string SchoolSessionHash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static OpaqueSessionRecord SyntheticSchoolOpaqueRecord(long userId, string token) =>
        new(
            SchoolSessionHash(token),
            userId,
            "dir",
            null,
            Roles.Directeur,
            ["secondary_collegial"],
            1,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddHours(8),
            DateTimeOffset.UtcNow.AddHours(2));

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Pencil2.Server.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class FixedCurrentUser(long userId) : ICurrentUser
    {
        public long? UserId => userId;
        public string? UserName => "tester";
    }

    private sealed class ToggleCutoverGuard : IFirstSetupProgressCutoverGuard
    {
        public bool IsClosed { get; set; }

        public Task<bool> IsClosedByCutoverAsync(
            string normalizedLoginCode, Guid? tenantId, long? ownerUserId, CancellationToken ct) =>
            Task.FromResult(IsClosed);
    }

    private sealed class StubInvitationResolver(InvitationTenantDestination destination)
        : IInvitationTenantDestinationResolver
    {
        public Task<InvitationTenantDestination?> ResolveAsync(string normalizedLoginCode, CancellationToken ct) =>
            Task.FromResult<InvitationTenantDestination?>(destination);
    }

    private sealed class TestOperationalFactory(DbContextOptions<ServerOperationalDbContext> options)
        : IDbContextFactory<ServerOperationalDbContext>
    {
        public ServerOperationalDbContext CreateDbContext() => new(options);

        public Task<ServerOperationalDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class TestTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class SwitchableActor(long userId, string role, string userName) : IActorProvider
    {
        private long _userId = userId;
        private string _role = role;
        private string _userName = userName;

        public void Set(long userId, string role, string userName)
        {
            _userId = userId;
            _role = role;
            _userName = userName;
        }

        public ActorContext Current => new(_userId, "secondary_collegial", new HashSet<string> { _role }, _userName);
    }

    private sealed class ConfigurableAssignmentValidator(Guid tenantId, Guid currentAssignmentId)
        : ISchoolSessionAssignmentValidator
    {
        public Task<SchoolSessionDecision> ValidateAsync(
            OpaqueSessionRecord session, Guid reqTenantId, long accessGeneration, CancellationToken ct) =>
            Task.FromResult(SchoolSessionDecision.Allow());

        public Task<string?> GetModeAsync(Guid reqTenantId, CancellationToken ct) =>
            Task.FromResult<string?>(SchoolSessionEntitlementModes.Personal);

        public Task<Guid?> CurrentOfficeSponsorAsync(Guid reqTenantId, long userId, CancellationToken ct) =>
            Task.FromResult<Guid?>(reqTenantId == tenantId && userId == 10 ? currentAssignmentId : null);
    }

    private sealed class ConfigurableApprovalGuard(Guid tenantId, Guid currentAssignmentId)
        : ISuccessorOfficeApprovalGuard
    {
        private SuccessorOfficeApprovalDecision? _oneShotDenial;

        public void DenyNext(int statusCode, string reasonCode, string message) =>
            _oneShotDenial = new SuccessorOfficeApprovalDecision(false, statusCode, reasonCode, message, null);

        public Task<SuccessorOfficeApprovalDecision> CheckAsync(
            OpaqueSessionRecord session, Guid reqTenantId, long accessGeneration, bool isWrite, CancellationToken ct)
        {
            if (_oneShotDenial is { } denied)
            {
                _oneShotDenial = null;
                return Task.FromResult(denied);
            }

            if (reqTenantId == tenantId && session.UserId == 10)
            {
                return Task.FromResult(new SuccessorOfficeApprovalDecision(true, 200, null, null, currentAssignmentId));
            }

            return Task.FromResult(new SuccessorOfficeApprovalDecision(
                false, 403, SchoolSessionReasonCodes.AssignmentSessionRequired, "Forbidden", null));
        }
    }

    private sealed class InMemoryBindingStore : ISchoolSessionBindingStore
    {
        public SchoolSessionBindingRecord? LastRecorded { get; private set; }

        public Task RecordAsync(SchoolSessionBindingRecord binding, CancellationToken ct = default)
        {
            LastRecorded = binding;
            return Task.CompletedTask;
        }

        public Task<SchoolSessionBindingRecord?> FindByTokenHashAsync(string tokenHash, CancellationToken ct = default) =>
            Task.FromResult<SchoolSessionBindingRecord?>(
                LastRecorded is not null && string.Equals(LastRecorded.TokenHash, tokenHash, StringComparison.Ordinal)
                    ? LastRecorded
                    : null);

        public Task DeleteByTokenHashAsync(string tokenHash, CancellationToken ct = default)
        {
            if (LastRecorded is not null && string.Equals(LastRecorded.TokenHash, tokenHash, StringComparison.Ordinal))
            {
                LastRecorded = null;
            }

            return Task.CompletedTask;
        }

        public Task<int> RevokeForAssignmentAsync(Guid assignmentId, CancellationToken ct = default)
        {
            if (LastRecorded is not null && LastRecorded.AssignmentId == assignmentId)
            {
                LastRecorded = null;
                return Task.FromResult(1);
            }

            return Task.FromResult(0);
        }
    }

    private sealed class ToggleDeviceSessionValidator : ISchoolSessionAssignmentValidator
    {
        public bool Revoked { get; set; }

        public Task<SchoolSessionDecision> ValidateAsync(
            OpaqueSessionRecord session, Guid tenantId, long accessGeneration, CancellationToken ct) =>
            Task.FromResult(Revoked
                ? SchoolSessionDecision.Deny(SchoolSessionReasonCodes.AssignmentSessionRequired)
                : SchoolSessionDecision.Allow());

        public Task<string?> GetModeAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult<string?>(SchoolSessionEntitlementModes.Personal);
    }

    private sealed class SingleTenantWatchRouter(Guid tenantId, string loginCode, NpgsqlDataSource dataSource) : ITenantOfficeWatchRouter
    {
        public Task<TenantDestination> ResolveAsync(string code, CancellationToken ct = default) =>
            Task.FromResult(new TenantDestination(tenantId, "cluster-1", "db-1", 1, 1, 1, dataSource)
            {
                IsSharedSource = true,
                RoutingLoginCode = loginCode,
                RegisteredSchoolCode = loginCode,
            });

        public Task<TenantDestination> ResolveAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(new TenantDestination(id, "cluster-1", "db-1", 1, 1, 1, dataSource)
            {
                IsSharedSource = true,
                RoutingLoginCode = loginCode,
                RegisteredSchoolCode = loginCode,
            });
    }

    private sealed class AllowLiveAuth : IOfficeWatchLiveAuthorization
    {
        public Task<bool> IsLiveAsync(OpaqueSessionRecord session, string cycle, string page, CancellationToken ct) =>
            Task.FromResult(true);
    }

    private sealed class B1B4PgHarness : IAsyncDisposable
    {
        private readonly string _databaseName;
        private readonly string _adminConnectionString;
        private readonly NpgsqlDataSource _dataSource;
        private readonly string _schoolSqlitePath = NewTempSqlitePath("b1b4-pg-school");

        public Guid TenantId { get; } = Guid.NewGuid();
        public Guid DirectorId { get; } = Guid.NewGuid();
        public Guid AssignmentId { get; } = Guid.NewGuid();
        public long SchoolUserId { get; } = 77;

        private B1B4PgHarness(string databaseName, string adminConnectionString, NpgsqlDataSource dataSource)
        {
            _databaseName = databaseName;
            _adminConnectionString = adminConnectionString;
            _dataSource = dataSource;
        }

        public static async Task<B1B4PgHarness> CreateAsync()
        {
            string baseCs = Environment.GetEnvironmentVariable("PENCIL2_TEST_POSTGRES19_CS")
                ?? throw new InvalidOperationException("PENCIL2_TEST_POSTGRES19_CS is required.");
            string dbName = "pencil2_b1b4_" + Guid.NewGuid().ToString("N")[..12];
            var csb = new NpgsqlConnectionStringBuilder(baseCs);
            string adminCs = csb.ToString();
            await using (var admin = new NpgsqlConnection(adminCs))
            {
                await admin.OpenAsync();
                await using NpgsqlCommand createCmd = admin.CreateCommand();
                createCmd.CommandText = $"CREATE DATABASE \"{dbName}\"";
                await createCmd.ExecuteNonQueryAsync();
            }

            csb.Database = dbName;
            NpgsqlDataSource ds = NpgsqlDataSource.Create(csb.ToString());
            var harness = new B1B4PgHarness(dbName, adminCs, ds);
            await harness.ApplySchemaAsync();
            return harness;
        }

        private async Task ApplySchemaAsync()
        {
            Pencil2DbContextFactory schoolFactory = new(
                _schoolSqlitePath, () => null, encryptionEnabled: false, TimeProvider.System, new FixedCurrentUser(SchoolUserId));
            await using (Pencil2DbContext schoolDb = schoolFactory.CreateDbContext())
            {
                await schoolDb.Database.EnsureCreatedAsync();
                schoolDb.Users.Add(new UserAccount
                {
                    Id = SchoolUserId,
                    Name = "dir-pg",
                    FullName = "Director PG",
                    Role = Roles.Directeur,
                    PasswordHash = null,
                    DirectorAccountId = DirectorId,
                    IsPersonallyManagedDirector = true,
                    Disabled = false,
                });
                await schoolDb.SaveChangesAsync();
            }

            string coreSql = await File.ReadAllTextAsync(FindRepoFile("DirectorLicensing", "Schema", "00-core.sql"));
            string identitySql = await File.ReadAllTextAsync(FindRepoFile("DirectorLicensing", "Identity", "Identity.sql"));
            string schoolSql = await File.ReadAllTextAsync(FindRepoFile("DirectorLicensing", "SchoolSessions", "SchoolSessions.sql"));
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync();
            foreach (string sql in new[] { coreSql, identitySql, schoolSql })
            {
                await using NpgsqlCommand cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                await cmd.ExecuteNonQueryAsync();
            }

        }

        public async Task SeedActiveDirectorWithPaidAssignmentAsync(string contact, string password)
        {
            string hash = new PasswordHasher().Hash(password);
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync();
            await using NpgsqlCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO director.accounts (id, full_name, contact, verified_at, password_hash, status)
                VALUES (@dir_id, 'Director PG', @contact, now(), @hash, 'Active');

                INSERT INTO director.licenses (director_id, kind, revision, starts_at, ends_at, operation_id)
                VALUES (@dir_id, 'Paid', 1, now() - interval '1 day', now() + interval '30 days', gen_random_uuid());

                INSERT INTO director.entitlement_sources (tenant_id, mode, migration_operation_id)
                VALUES (@tenant_id, 'Shadow', gen_random_uuid());
                UPDATE director.entitlement_sources SET mode='Personal' WHERE tenant_id=@tenant_id;

                INSERT INTO director.assignments (id, director_id, tenant_id, local_user_id, status, version, starts_at)
                VALUES (@assign_id, @dir_id, @tenant_id, @user_id, 'Active', 1, now() - interval '1 day');

                INSERT INTO director.school_profiles (tenant_id, school_code, school_name, academy, directorate, cycles)
                VALUES (@tenant_id, 'DEMO-PG', 'Demo PG School', 'Academy', 'Directorate', ARRAY['secondary_collegial']);
                """;
            cmd.Parameters.AddWithValue("dir_id", DirectorId);
            cmd.Parameters.AddWithValue("contact", contact);
            cmd.Parameters.AddWithValue("hash", hash);
            cmd.Parameters.AddWithValue("assign_id", AssignmentId);
            cmd.Parameters.AddWithValue("tenant_id", TenantId);
            cmd.Parameters.AddWithValue("user_id", SchoolUserId);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<WebApplication> BuildHostAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DirectorLicensing:Identity:Delivery"] = "Synthetic",
                })
                .Build();
            builder.Services.AddSingleton<IConfiguration>(config);
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton(new DirectorDatabase(_dataSource, _dataSource, _dataSource, _dataSource));
            Pencil2DbContextFactory schoolFactory = new(
                _schoolSqlitePath, () => null, encryptionEnabled: false, TimeProvider.System, new FixedCurrentUser(SchoolUserId));
            builder.Services.AddSingleton<IDbContextFactory<Pencil2DbContext>>(schoolFactory);
            builder.Services.AddSingleton<TenantOperationScope>();
            builder.Services.AddSingleton<ISchoolSessionDestinationResolver>(
                new FixedSchoolSessionDestinationResolver(TenantId, _dataSource));

            var synthetic = new DirectorIdentitySyntheticDelivery();
            builder.Services.AddSingleton(synthetic);
            builder.Services.AddSingleton<IDirectorContactDelivery>(synthetic);

            new DirectorIdentityModule().Register(builder.Services, config);
            new SchoolSessionsModule().Register(builder.Services, config);

            builder.Services.AddSingleton<ISchoolSessionIssuer>(
                new PgDirectBindingIssuer(_dataSource));

            WebApplication app = builder.Build();
            IDirectorSessions sessions = app.Services.GetRequiredService<IDirectorSessions>();
            app.Use(async (context, next) =>
            {
                if (context.Request.Path.StartsWithSegments("/api/v1/director/me")
                    || context.Request.Path.StartsWithSegments("/api/v1/director/devices")
                    || context.Request.Path.StartsWithSegments("/api/v1/director/assignments"))
                {
                    Guid? actor = await sessions.AuthenticateAsync(context, context.RequestAborted);
                    if (actor is null)
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return;
                    }
                    context.Items[typeof(DirectorActor)] = actor.Value;
                }
                await next();
            });
            new DirectorIdentityModule().Map(app);
            new SchoolSessionsModule().Map(app);
            await app.StartAsync();
            return app;
        }

        public async Task<Guid?> ScalarNullableGuidAsync(string sql, string paramValue)
        {
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync();
            await using NpgsqlCommand cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("h", paramValue);
            object? value = await cmd.ExecuteScalarAsync();
            return value is DBNull or null ? null : (Guid)value;
        }

        public async Task<long> ScalarLongAsync(string sql, string paramValue)
        {
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync();
            await using NpgsqlCommand cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("h", paramValue);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
        }

        public async Task<string?> ScalarTextAsync(string sql, string contactValue)
        {
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync();
            await using NpgsqlCommand cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("c", contactValue);
            return await cmd.ExecuteScalarAsync() as string;
        }

        public async ValueTask DisposeAsync()
        {
            DeleteSqliteFiles(_schoolSqlitePath);
            await _dataSource.DisposeAsync();
            await using var admin = new NpgsqlConnection(_adminConnectionString);
            await admin.OpenAsync();
            await using NpgsqlCommand cmd = admin.CreateCommand();
            cmd.CommandText = $"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE);";
            await cmd.ExecuteNonQueryAsync();
        }

        private static string FindRepoFile(params string[] segments)
        {
            string? dir = AppContext.BaseDirectory;
            while (dir is not null)
            {
                string candidate = Path.Combine(new[] { dir, "dotnet", "src", "Pencil2.Server" }.Concat(segments).ToArray());
                if (File.Exists(candidate))
                {
                    return candidate;
                }
                dir = Directory.GetParent(dir)?.FullName;
            }
            throw new FileNotFoundException("Could not find repo file: " + string.Join('/', segments));
        }
    }

    private sealed class FixedSchoolSessionDestinationResolver(Guid tenantId, NpgsqlDataSource sharedSource)
        : ISchoolSessionDestinationResolver
    {
        public Task<TenantDestination> ResolveAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(new TenantDestination(tenantId == id ? id : tenantId, "cluster-1", "db-1", 1, 1, 1, sharedSource)
            {
                IsSharedSource = true,
                RoutingLoginCode = "DEMO-PG",
                RegisteredSchoolCode = "DEMO-PG",
            });
    }

    private sealed class PgDirectBindingIssuer(NpgsqlDataSource dataSource) : ISchoolSessionIssuer
    {
        public async Task<(string RawToken, OpaqueSessionRecord Session)> IssueAsync(
            SchoolSessionIssueRequest request, CancellationToken ct)
        {
            string raw = "school-" + Guid.NewGuid().ToString("N");
            string hash = SchoolSessionHash(raw);
            await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(ct);
            await using NpgsqlCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO director.school_session_bindings
                    (token_hash, tenant_id, assignment_id, assignment_version, director_id, local_user_id, access_generation, device_id)
                VALUES (@h, @t, @a, @v, @d, @u, @g, @dev);
                """;
            cmd.Parameters.AddWithValue("h", hash);
            cmd.Parameters.AddWithValue("t", request.TenantId);
            cmd.Parameters.AddWithValue("a", request.AssignmentId);
            cmd.Parameters.AddWithValue("v", request.AssignmentVersion);
            cmd.Parameters.AddWithValue("d", request.DirectorId);
            cmd.Parameters.AddWithValue("u", request.LocalUserId);
            cmd.Parameters.AddWithValue("g", 1L);
            cmd.Parameters.AddWithValue("dev", (object?)request.DeviceId ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var record = new OpaqueSessionRecord(
                hash, request.LocalUserId, request.UserName, request.Email, request.Role,
                ["secondary_collegial"], 1, now, now.AddHours(8), now.AddHours(2));
            return (raw, record);
        }
    }
}
