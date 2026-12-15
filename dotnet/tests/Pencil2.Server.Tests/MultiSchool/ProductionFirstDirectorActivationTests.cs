using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Invitations;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

public sealed class ProductionFirstDirectorActivationTests : IDisposable
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private readonly List<string> _tempRoots = [];

    public void Dispose()
    {
        foreach (string root in _tempRoots)
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void InvitationsAndFirstSetupRemainDisabledByDefault()
    {
        Assert.False(new ProductionMultiSchoolOptions().Enabled);
        Assert.False(new InvitationActivationOptions().Enabled);
        Assert.False(new FirstSetupProgressOptions().Enabled);
        Assert.False(new FirstSetupProgressOptions().SessionBindingEnabled);
    }

    [Fact]
    public void AddLiveInvitationActivationPortWithoutProofProviderResolvesFailingProofByDefault()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITenantCredentialResolver>(new StubCredentialResolver());
        services.AddLiveInvitationActivationPort(
            "Host=127.0.0.1;Port=1;Database=unused_registry;Username=u;Password=p");
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Null(provider.GetService<ISchoolDatabaseEmptinessProofProvider>());
        Assert.IsType<InvitationActivationPortAdapter>(provider.GetRequiredService<IInvitationActivationPort>());
    }

    [Fact]
    public async Task EmptinessProofAuthorityAndInTxVerifierEnforceTenantBindingAndRejectNonEmptyOrMissingProof()
    {
        Pencil2.Infrastructure.Encryption.SqliteConnectionFactory.EnsureInitialized();
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        DbContextOptions<Pencil2DbContext> dbOptions = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(conn)
            .Options;
        await using (var initDb = new Pencil2DbContext(dbOptions))
        {
            await initDb.Database.EnsureCreatedAsync();
        }

        IDbContextFactory<Pencil2DbContext> factory = new SingleConnectionFactory(dbOptions);
        var authority = new InvitationEmptinessProofAuthority();
        var provider = new LiveSchoolDatabaseEmptinessProofProvider(authority);
        Guid tenantA = Guid.NewGuid();
        Guid tenantB = Guid.NewGuid();

        // Active tenant never receives an emptiness proof.
        Assert.Null(await provider.VerifyEmptyAsync(
            new InvitationEmptinessVerificationContext(tenantA, "DEMO-A", "Active", "sqlite_db", factory),
            CancellationToken.None));

        // AwaitingActivation on empty DB receives a tenant-bound proof.
        InvitationEmptinessProof? proofA = await provider.VerifyEmptyAsync(
            new InvitationEmptinessVerificationContext(tenantA, "DEMO-A", "AwaitingActivation", "sqlite_db", factory),
            CancellationToken.None);
        Assert.NotNull(proofA);
        Assert.Equal(tenantA, proofA!.TenantId);
        Assert.Equal("DEMO-A", proofA.LoginCodeNormalized);

        await using (var txDb = await factory.CreateDbContextAsync())
        await using (var tx = await txDb.Database.BeginTransactionAsync())
        {
            // Missing proof -> refused inside transaction.
            Assert.False(await SchoolDatabaseEmptinessInTxVerifier.VerifyProofAndEmptinessInTransactionAsync(
                txDb, tenantA, "DEMO-A", proof: null, authority, CancellationToken.None));

            // Proof bound to Tenant A refused when verifying Tenant B or wrong login code.
            Assert.False(await SchoolDatabaseEmptinessInTxVerifier.VerifyProofAndEmptinessInTransactionAsync(
                txDb, tenantB, "DEMO-A", proofA, authority, CancellationToken.None));
            Assert.False(await SchoolDatabaseEmptinessInTxVerifier.VerifyProofAndEmptinessInTransactionAsync(
                txDb, tenantA, "DEMO-B", proofA, authority, CancellationToken.None));

            // Forged MAC -> refused.
            Assert.False(await SchoolDatabaseEmptinessInTxVerifier.VerifyProofAndEmptinessInTransactionAsync(
                txDb, tenantA, "DEMO-A", proofA with { ProofMacHex = new string('a', 64) }, authority, CancellationToken.None));

            // Valid tenant-bound proof -> accepted inside transaction.
            Assert.True(await SchoolDatabaseEmptinessInTxVerifier.VerifyProofAndEmptinessInTransactionAsync(
                txDb, tenantA, "DEMO-A", proofA, authority, CancellationToken.None));

            await tx.RollbackAsync();
        }

        // Non-empty student table -> refused inside transaction even with valid earlier proof!
        await using (var seedDb = await factory.CreateDbContextAsync())
        {
            await seedDb.Database.ExecuteSqlRawAsync("""
                INSERT INTO school_years(school_year,state,start_date,end_date,created_at,updated_at)
                VALUES ('2026/2027','active','2026-08-01','2027-07-31','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
                INSERT INTO cycles(code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('secondary_collegial','إعدادي',2,true,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
                INSERT INTO education_levels(level_code,cycle_code,label_ar,sort_order,is_active,is_wildcard,created_at,updated_at)
                VALUES ('1AC','secondary_collegial','الأولى',1,true,false,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
                INSERT INTO sections(section_code,raw_name,normalized_name,cycle_code,level_code,school_year,is_active,
                                 normalizer_version,created_at,updated_at)
                VALUES ('1APIC-1','1APIC-1','1apic-1','secondary_collegial','1AC','2026/2027',true,1,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
                """);
            seedDb.Students.Add(new Student
            {
                Code = "S1",
                FullName = "تلميذ",
                FamilyName = "تلميذ",
                NormalizedFullName = "تلميذ",
                Section = "1APIC-1",
                Level = "1AC",
                SchoolName = "Seed",
                SchoolYear = "2026/2027",
                Status = StudentStatus.Active,
                RegistrationType = "new",
                CycleCode = "secondary_collegial",
            });
            await seedDb.SaveChangesAsync();
        }

        await using (var txDb = await factory.CreateDbContextAsync())
        await using (var tx = await txDb.Database.BeginTransactionAsync())
        {
            Assert.False(await SchoolDatabaseEmptinessInTxVerifier.VerifyProofAndEmptinessInTransactionAsync(
                txDb, tenantA, "DEMO-A", proofA, authority, CancellationToken.None));
            await tx.RollbackAsync();
        }
    }

    [Fact]
    public void FirstSetupProgressWireValidatorRejectsUnspecifiedPlaceholderAsDocumentSchoolName()
    {
        var wire = new FirstSetupProgressWire(
            Guid.NewGuid(),
            "DEMO-B",
            FirstSetupProgressSteps.DocumentIdentity,
            [FirstSetupProgressSteps.VerifyAndActivate],
            ["op-1"],
            false,
            [],
            "Academy",
            "Directorate",
            InvitationConstants.UnspecifiedDocumentSchoolName,
            "",
            "",
            "",
            [],
            DateTimeOffset.UtcNow);

        Assert.False(FirstSetupProgressWireValidator.TryCanonicalize(
            wire, "DEMO-B", TimeProvider.System, out _));

        // Blank DocumentSchoolName is valid (optional).
        Assert.True(FirstSetupProgressWireValidator.TryCanonicalize(
            wire with { DocumentSchoolName = string.Empty },
            "DEMO-B",
            TimeProvider.System,
            out FirstSetupProgressWire canonical));
        Assert.Equal(string.Empty, canonical.DocumentSchoolName);
    }

    [Fact]
    public void AddLiveInvitationActivationPortWithVerifiedEmptinessWiresProofProviderAndAuthority()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITenantCredentialResolver>(new StubCredentialResolver());
        services.AddLiveInvitationActivationPortWithVerifiedEmptiness(
            "Host=127.0.0.1;Port=1;Database=unused_registry;Username=u;Password=p");
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<LiveSchoolDatabaseEmptinessProofProvider>(
            provider.GetRequiredService<ISchoolDatabaseEmptinessProofProvider>());
        Assert.NotNull(provider.GetRequiredService<InvitationEmptinessProofAuthority>());
        Assert.IsType<InvitationActivationPortAdapter>(provider.GetRequiredService<IInvitationActivationPort>());
    }

    [MultiSchoolPostgreSqlFact]
    public Task ProductionHostWithInvitationsEnabledRequiresActivationConnectionAndRejectsNonEmptyOrUnproven() =>
        VerifyProductionActivationAsync(null);

    [MultiSchoolPostgreSqlFact]
    public Task FirstDirectorEnteredNameRemainsProvisionalUntilConfirmed() =>
        VerifyProductionActivationAsync("ثانوية أولية");

    private async Task VerifyProductionActivationAsync(string? initialName)
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await ApplyInvitationsMigrationAsync(db.RegistryAdmin);
        await SeedAwaitingTenantAsync(db.RegistryAdmin, db.IdA, "DEMO-A", db.SchoolA, "ref-a");
        await SeedAwaitingTenantAsync(db.RegistryAdmin, db.IdB, "DEMO-B", db.SchoolB, "ref-b");

        // Make School B non-empty (0 users, 1 student row) before host activation!
        await using (var conn = new NpgsqlConnection(db.AdminB))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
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
                VALUES (100,'100','سلمى التجريبية','','1APIC-1','1AC','seed','2026/2027','active','new','secondary_collegial','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z')
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        string tokenA = await InsertInvitationAsync(db.RegistryAdmin, db.IdA, "DEMO-A", "Demo A School");
        string tokenB = await InsertInvitationAsync(db.RegistryAdmin, db.IdB, "DEMO-B", "Demo B School");

        string storageRoot = NewStorageRoot();
        var credentials = new MapCredentials(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ref-a"] = db.AdminA,
            ["ref-b"] = db.AdminB,
        });
        var runtime = new ProductionMultiSchoolRuntime(db.RegistryReader, credentials, storageRoot);

        // Missing activation connection env var -> refuses cleanly before registering anything.
        string? priorActivationEnv = Environment.GetEnvironmentVariable(
            ProductionMultiSchoolComposition.InvitationActivationEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(
                ProductionMultiSchoolComposition.InvitationActivationEnvironmentVariable, null);
            var missingBuilder = CompositionTestHost.CreateBuilder();
            missingBuilder.Logging.ClearProviders();
            missingBuilder.Environment.EnvironmentName = "Production";
            missingBuilder.Configuration["MultiSchool:Enabled"] = "true";
            missingBuilder.Configuration["MultiSchool:MinClientVersion"] = Pencil2HttpHeaders.SyntheticTenantVersion;
            missingBuilder.Configuration["Invitations:Enabled"] = "true";
            int before = missingBuilder.Services.Count;

            InvalidOperationException missingEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ProductionMultiSchoolComposition.BuildProductionHostAsync(missingBuilder, runtime));
            Assert.Contains("MULTISCHOOL_INVITATION_ACTIVATION_CONNECTION_MISSING", missingEx.Message, StringComparison.Ordinal);
            Assert.Equal(before, missingBuilder.Services.Count);

            // Now set activation connection and start real ProductionMultiSchoolComposition host.
            Environment.SetEnvironmentVariable(
                ProductionMultiSchoolComposition.InvitationActivationEnvironmentVariable, db.RegistryAdmin);
            var builder = CompositionTestHost.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Environment.EnvironmentName = "Production";
            builder.Configuration["MultiSchool:Enabled"] = "true";
            builder.Configuration["MultiSchool:MinClientVersion"] = Pencil2HttpHeaders.SyntheticTenantVersion;
            builder.Configuration["Invitations:Enabled"] = "true";
            builder.Configuration["FirstSetupProgress:Enabled"] = "true";
            builder.Configuration["Server:AuthRateLimitPermitLimit"] = "100000";
            builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";

            WebApplication? app = await ProductionMultiSchoolComposition.BuildProductionHostAsync(builder, runtime);
            Assert.NotNull(app);
            await using WebApplication host = app!;
            await host.StartAsync();
            using HttpClient http = host.GetTestClient();

            // 1. Placeholder document school name is rejected as 400.
            using (HttpResponseMessage badDocName = await PostActivateAsync(
                http, "DEMO-A", tokenA, "op-bad-doc", "dir_a", "ChosenPassA#2026",
                InvitationConstants.UnspecifiedDocumentSchoolName))
            {
                Assert.Equal(HttpStatusCode.BadRequest, badDocName.StatusCode);
            }

            // 2. School B has 0 users but 1 student row -> emptiness proof rejects activation!
            using (HttpResponseMessage nonEmptyB = await PostActivateAsync(
                http, "DEMO-B", tokenB, "op-nonempty-b", "dir_b", "ChosenPassB#2026", null))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, nonEmptyB.StatusCode);
            }
            Assert.Empty(await UsersAsync(db.AdminB));
            Assert.Equal("AwaitingActivation", await TenantStatusAsync(db.RegistryAdmin, db.IdB));

            // 3. School A (genuinely empty) succeeds with optional DocumentSchoolName and chosen credentials!
            using (HttpResponseMessage okA = await PostActivateAsync(
                http, "DEMO-A", tokenA, "op-happy-a", "dir_a", "ChosenPassA#2026", initialName))
            {
                Assert.Equal(HttpStatusCode.OK, okA.StatusCode);
                InvitationActivationResponse receipt = JsonSerializer.Deserialize<InvitationActivationResponse>(
                    await okA.Content.ReadAsStringAsync(), WebJson)!;
                Assert.Equal(InvitationTenantStatuses.Active, receipt.Status);
                Assert.Equal("dir_a", receipt.UserName);
            }

            List<UserAccount> usersA = await UsersAsync(db.AdminA);
            UserAccount dirA = Assert.Single(usersA);
            Assert.Equal("dir_a", dirA.Name);
            Assert.False(dirA.MustChangePassword);
            Assert.Equal("Active", await TenantStatusAsync(db.RegistryAdmin, db.IdA));

            // 4. Same-operation resume returns identical 200 Active without creating a second director.
            using (HttpResponseMessage resumeA = await PostActivateAsync(
                http, "DEMO-A", tokenA, "op-happy-a", "dir_a", "ChosenPassA#2026", initialName))
            {
                Assert.Equal(HttpStatusCode.OK, resumeA.StatusCode);
            }
            Assert.Single(await UsersAsync(db.AdminA));
            await using (var school = Pencil2DbContextFactory.CreatePostgreSql(db.AdminA).CreateDbContext())
            {
                var identity = await school.SchoolIdentity.AsNoTracking().ToDictionaryAsync(row => row.Key, row => row.Value);
                Assert.Equal(initialName, identity.GetValueOrDefault(SchoolIdentityKeys.SchoolName));
                Assert.Equal(initialName is null ? null : "true", identity.GetValueOrDefault(SchoolIdentityKeys.SchoolNameProvisional));
            }

            // 5. Normal login succeeds with director-chosen credentials (no temp-password prompt).
            using var loginReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
            {
                Content = JsonContent.Create(new LoginRequest("dir_a", "ChosenPassA#2026"), options: WebJson),
            };
            loginReq.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, "DEMO-A");
            loginReq.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
            using HttpResponseMessage loginResp = await http.SendAsync(loginReq);
            Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                ProductionMultiSchoolComposition.InvitationActivationEnvironmentVariable, priorActivationEnv);
        }
    }

    private string NewStorageRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "p2-prod-act-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _tempRoots.Add(root);
        return root;
    }

    private static Task<HttpResponseMessage> PostActivateAsync(
        HttpClient http, string code, string token, string operationId,
        string userName, string password, string? docSchoolName)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/invitations/activate")
        {
            Content = JsonContent.Create(
                new InvitationActivationRequest(token, operationId, userName, null, null, password, docSchoolName),
                options: WebJson),
        };
        req.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, code);
        req.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
        return http.SendAsync(req);
    }

    private static async Task SeedAwaitingTenantAsync(
        string admin, Guid id, string code, string schoolConnection, string reference)
    {
        await using var conn = new NpgsqlConnection(admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,display_name,status,
                cluster_id,database_name,credential_ref,credential_version)
            VALUES (@id,@code,'Demo',@code,'AwaitingActivation','synthetic',@database,@reference,1)
            """, conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("code", LoginCode.Normalize(code));
        cmd.Parameters.AddWithValue("database", new NpgsqlConnectionStringBuilder(schoolConnection).Database!);
        cmd.Parameters.AddWithValue("reference", reference);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<string> InsertInvitationAsync(
        string registryAdmin, Guid tenantId, string code, string displayName)
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        string token = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string fp = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await using var conn = new NpgsqlConnection(registryAdmin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO registry.invitations(
                invitation_id, tenant_id, login_code_normalized, school_display_name,
                delegator_reference, purpose, token_fingerprint_hex, status, issued_at_utc, expires_at_utc)
            VALUES (@id, @tenant, @code, @name, 'delegator', 'first-director-activation',
                @fp, 'Issued', @issued, @expires)
            """, conn);
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("tenant", tenantId);
        cmd.Parameters.AddWithValue("code", code);
        cmd.Parameters.AddWithValue("name", displayName);
        cmd.Parameters.AddWithValue("fp", fp);
        cmd.Parameters.AddWithValue("issued", now);
        cmd.Parameters.AddWithValue("expires", now.AddHours(24));
        await cmd.ExecuteNonQueryAsync();
        return token;
    }

    private static async Task ApplyInvitationsMigrationAsync(string registryAdmin)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        string? path = null;
        while (dir is not null)
        {
            string c1 = Path.Combine(dir.FullName, "src", "Pencil2.Migrator", "Schools", "Invitations", "registry-invitations-migration.sql.txt");
            string c2 = Path.Combine(dir.FullName, "dotnet", "src", "Pencil2.Migrator", "Schools", "Invitations", "registry-invitations-migration.sql.txt");
            if (File.Exists(c1)) { path = c1; break; }
            if (File.Exists(c2)) { path = c2; break; }
            dir = dir.Parent;
        }

        string sql = File.ReadAllText(path ?? throw new FileNotFoundException("registry-invitations-migration.sql.txt"));
        await using var conn = new NpgsqlConnection(registryAdmin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<UserAccount>> UsersAsync(string schoolAdmin)
    {
        await using var db = Pencil2DbContextFactory.CreatePostgreSql(schoolAdmin).CreateDbContext();
        return await db.Users.AsNoTracking().ToListAsync();
    }

    private static async Task<string> TenantStatusAsync(string registryAdmin, Guid tenantId)
    {
        await using var conn = new NpgsqlConnection(registryAdmin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT status FROM registry.tenants WHERE tenant_id = @id", conn);
        cmd.Parameters.AddWithValue("id", tenantId);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    private sealed class SingleConnectionFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }

    private sealed class StubCredentialResolver : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(string clusterId, string credentialRef, long credentialVersion, CancellationToken ct) =>
            Task.FromResult("Host=127.0.0.1;Database=unused");
    }

    private sealed class MapCredentials(Dictionary<string, string> map) : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(string clusterId, string credentialRef, long credentialVersion, CancellationToken ct) =>
            map.TryGetValue(credentialRef, out string? cs)
                ? Task.FromResult(cs)
                : throw new InvalidOperationException("Unknown credential ref.");
    }
}
