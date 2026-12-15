using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Persistence;
using Pencil2.Server.Security;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 07 server draft-key isolation (spec T14, server half; the desktop draft
/// file itself is owned by the WPF batch): the draft access key and its receipt
/// outcome are bound to the verified tenant of the current operation. School A's
/// key and applied receipt resolve only inside A; the same receipt is unknown in B.
/// Single-school hosting (no tenant scope registered) keeps the configured
/// institution id exactly as before. Operational stores are synthetic SQLite.
/// </summary>
public sealed class TenantDraftAccessTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid LegacyInstitutionId = Guid.NewGuid();
    private static readonly Guid DeploymentId = Guid.NewGuid();

    private readonly string _testDir = Path.Combine(Path.GetTempPath(), $"pencil2-tenant-drafts-{Guid.NewGuid():N}");
    private readonly Guid _tenantA = Guid.NewGuid();
    private readonly Guid _tenantB = Guid.NewGuid();
    private readonly TenantOperationScope _scope = new();
    private readonly List<NpgsqlDataSource> _dataSources = [];
    private IDbContextFactory<ServerOperationalDbContext>? _factoryA;

    public async ValueTask DisposeAsync()
    {
        foreach (NpgsqlDataSource source in _dataSources)
        {
            await source.DisposeAsync();
        }

        if (Directory.Exists(_testDir))
        {
            Directory.Delete(_testDir, recursive: true);
        }
    }

    [Fact]
    public async Task T14DraftKeyAndReceiptAreBoundToMintingTenant()
    {
        _factoryA = await CreateFactoryAsync("a");
        var accessor = new ServerRequestContextAccessor();
        var guard = new AllowAllGuard();
        IConfiguration configuration = CreateConfiguration();

        using var requestScope = accessor.BeginScope(CreateRequestContext());
        string operationId;
        string requestHash = new string('a', 64);

        // Mint school A's key (no receipt yet), then register its receipt outcome.
        (string institutionA, byte[] keyA, string outcomeA) = await OpenDraftAsync(
            accessor, guard, configuration, _factoryA, tenant: _tenantA, receipt: null);
        Assert.Equal(_tenantA.ToString("N"), institutionA);
        Assert.Equal(nameof(DraftOutcome.Unknown), outcomeA);

        operationId = DraftOperationIds.Create(DraftOperationIds.DeriveKey(keyA));
        await SeedAppliedOutcomeAsync(operationId, requestHash);

        // School A resolves its own receipt as applied.
        (string institutionA2, byte[] keyA2, string outcomeA2) = await OpenDraftAsync(
            accessor, guard, configuration, _factoryA, tenant: _tenantA,
            receipt: new DraftReceipt(operationId, requestHash));
        Assert.Equal(_tenantA.ToString("N"), institutionA2);
        Assert.Equal(keyA, keyA2);
        Assert.Equal(nameof(DraftOutcome.Applied), outcomeA2);

        // The same receipt presented inside school B matches neither key nor outcome.
        (string institutionB, byte[] keyB, string outcomeB) = await OpenDraftAsync(
            accessor, guard, configuration, _factoryA, tenant: _tenantB,
            receipt: new DraftReceipt(operationId, requestHash));
        Assert.Equal(_tenantB.ToString("N"), institutionB);
        Assert.NotEqual(keyA, keyB);
        Assert.Equal(nameof(DraftOutcome.Unknown), outcomeB);
    }

    [Fact]
    public async Task DraftAccessWithoutTenantScopeKeepsLegacyConfiguredInstitution()
    {
        _factoryA = await CreateFactoryAsync("legacy");
        var accessor = new ServerRequestContextAccessor();
        var guard = new AllowAllGuard();
        IConfiguration configuration = CreateConfiguration();

        using var requestScope = accessor.BeginScope(CreateRequestContext());
        (string institution, _, string outcome) = await OpenDraftAsync(
            accessor, guard, configuration, _factoryA, tenant: null, receipt: null);

        Assert.Equal(LegacyInstitutionId.ToString("N"), institution);
        Assert.Equal(nameof(DraftOutcome.Unknown), outcome);
    }

    private async Task<(string Institution, byte[] Key, string Outcome)> OpenDraftAsync(
        ServerRequestContextAccessor accessor,
        IAcademicWriteGuard guard,
        IConfiguration configuration,
        IDbContextFactory<ServerOperationalDbContext> factory,
        Guid? tenant,
        DraftReceipt? receipt)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        if (tenant is not null)
        {
            services.AddSingleton<TenantOperationScope>(_scope);
        }

        await using ServiceProvider provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        var target = new DraftTarget(
            "grades-sheets", "collegial", "2026/2027", "1APIC-1",
            Date: null, Subject: "MATH", Semester: "1", PageNumber: 1);
        var request = new DraftAccessRequest(target, receipt);

        IResult result;
        if (tenant is { } tenantId)
        {
            using (_scope.Enter(NewDestination(tenantId)))
            {
                result = await DraftAccessEndpoint.OpenAsync(
                    http, request, accessor, guard, configuration, factory, CancellationToken.None);
            }
        }
        else
        {
            result = await DraftAccessEndpoint.OpenAsync(
                http, request, accessor, guard, configuration, factory, CancellationToken.None);
        }

        // Execute the result into the response body and parse the JSON envelope.
        var responseHttp = new DefaultHttpContext { RequestServices = provider };
        await using var responseBody = new MemoryStream();
        responseHttp.Response.Body = responseBody;
        await result.ExecuteAsync(responseHttp);
        Assert.Equal(StatusCodes.Status200OK, responseHttp.Response.StatusCode);
        if (responseHttp.Response.Body.CanSeek)
        {
            responseHttp.Response.Body.Position = 0;
        }

        await using MemoryStream body = new();
        await responseHttp.Response.Body.CopyToAsync(body);
        using JsonDocument document = JsonDocument.Parse(body.ToArray());
        JsonElement root = document.RootElement;
        string institution = root.GetProperty("institution").GetString()!;
        byte[] key = root.GetProperty("key").GetBytesFromBase64();
        JsonElement outcomeElement = root.GetProperty("outcome");
        string outcome = outcomeElement.ValueKind == JsonValueKind.Number
            ? ((DraftOutcome)outcomeElement.GetInt32()).ToString()
            : outcomeElement.GetString()!;
        return (institution, key, outcome);
    }

    private async Task SeedAppliedOutcomeAsync(string operationId, string requestHash)
    {
        await using ServerOperationalDbContext db = await _factoryA!.CreateDbContextAsync();
        db.IdempotencyOutcomes.Add(new ServerIdempotencyRow
        {
            UserId = 7,
            RouteKey = "grades.store.save-many",
            OperationId = operationId,
            RequestHash = requestHash,
            IsInFlight = false,
            StatusCode = 200,
            ContentType = "application/json",
            ResponseBodyJson = "{}",
            RecordedAtUtc = Now.ToString("O"),
        });
        await db.SaveChangesAsync();
    }

    private async Task<IDbContextFactory<ServerOperationalDbContext>> CreateFactoryAsync(string suffix)
    {
        Pencil2.Infrastructure.Encryption.SqliteConnectionFactory.EnsureInitialized();
        Directory.CreateDirectory(_testDir);
        string dbPath = Path.Combine(_testDir, $"operational-{suffix}.db");
        var options = new DbContextOptionsBuilder<ServerOperationalDbContext>()
                .UseSqlite($"Data Source={dbPath};Default Timeout=30;Pooling=False")
            .Options;
        var factory = new TestDbContextFactory(options);
        await using ServerOperationalDbContext db = await factory.CreateDbContextAsync();
        await db.EnsureOperationalSchemaAsync();
        return factory;
    }

    private static IConfiguration CreateConfiguration()
    {
        var values = new Dictionary<string, string?>
        {
            ["InputProtection:Enabled:grades-sheets"] = "true",
            ["InputProtection:DeploymentId"] = DeploymentId.ToString("N"),
            ["InputProtection:InstitutionId"] = LegacyInstitutionId.ToString("N"),
            ["InputProtection:MasterKey"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(new string('k', 32))),
        };
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static ServerRequestContext CreateRequestContext() =>
        new(
            new OpaqueSessionRecord(
                TokenHash: "SESSION-HASH",
                UserId: 7,
                UserName: "directeur",
                Email: null,
                Role: "directeur",
                AllowedCycles: ["collegial"],
                LoginGeneration: 1,
                CreatedAtUtc: Now.AddHours(-1),
                AbsoluteExpiresAtUtc: Now.AddHours(12),
                SlidingExpiresAtUtc: Now.AddMinutes(30)),
            ActiveCycleCode: "collegial",
            SelectedSchoolYear: "2026/2027",
            OperationId: null);

    private TenantDestination NewDestination(Guid tenantId)
    {
        NpgsqlDataSource source = NpgsqlDataSource.Create(
            $"Host=127.0.0.1;Port=5432;Database=tenant_{tenantId:N};Username=synthetic_app;Password=synthetic-test-password");
        _dataSources.Add(source);
        return new TenantDestination(
            tenantId,
            "cluster-test",
            $"tenant_{tenantId:N}",
            AccessGeneration: 1,
            Revision: 1,
            CredentialVersion: 1,
            DataSource: source);
    }

    private sealed class AllowAllGuard : IAcademicWriteGuard
    {
        public AcademicWriteDecision Evaluate(AcademicWriteIntent intent) => AcademicWriteDecision.Allowed;

        public string Require(AcademicWriteIntent intent) => "collegial";

        public Task EnsureWritableAsync(string schoolYear, Capability? capability = null, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class TestDbContextFactory(DbContextOptions<ServerOperationalDbContext> options)
        : IDbContextFactory<ServerOperationalDbContext>
    {
        public ServerOperationalDbContext CreateDbContext() => new(options);

        public Task<ServerOperationalDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ServerOperationalDbContext(options));
        }
    }
}
