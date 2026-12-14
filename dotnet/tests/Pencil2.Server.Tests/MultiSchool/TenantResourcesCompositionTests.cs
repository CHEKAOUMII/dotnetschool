using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Resources;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 07 composition root (spec DI contract): <c>AddTenantResources</c> registers
/// tenant-scoped files, quotas, jobs, import stages and token services without
/// contacting any database, and tenant file layout keeps each school under its own
/// directory. Registration here touches no PostgreSQL and opens no connections.
/// </summary>
public sealed class TenantResourcesCompositionTests : IDisposable
{
    private readonly string _storageRoot = Path.Combine(
        Path.GetTempPath(), $"pencil2-tenant-resources-{Guid.NewGuid():N}");
    private readonly Guid _tenantA = Guid.NewGuid();
    private readonly Guid _tenantB = Guid.NewGuid();

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_storageRoot))
            {
                Directory.Delete(_storageRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of the isolated temp directory.
        }
    }

    [Fact]
    public async Task AddTenantResourcesRegistersTenantScopedServicesWithoutDatabaseAccess()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ServerRequestContextAccessor>();
        services.AddSingleton<ServerActorProvider>();
        services.AddSingleton<ICorrectionSession>(sp => sp.GetRequiredService<ServerActorProvider>());
        services.AddSingleton<IActorProvider>(sp => sp.GetRequiredService<ServerActorProvider>());
        services.AddSingleton<ISchoolIdentityStore>(
            new TenantImportDestinationGuardTests.StubIdentityStore(SchoolIdentity.Defaults));
        services.AddTenantHosting(
            "Host=127.0.0.1;Port=5432;Database=registry;Username=synthetic;Password=synthetic-test-password",
            new StubCredentials());
        services.AddTenantResources(_storageRoot);

        await using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Equal(
            Path.GetFullPath(_storageRoot),
            provider.GetRequiredService<TenantResourceOptions>().StorageRoot);
        Assert.IsType<TenantFileLayout>(provider.GetRequiredService<TenantFileLayout>());
        Assert.IsType<TenantStagedUploadStore>(provider.GetRequiredService<IServerStagedUploadStore>());
        Assert.IsType<TenantBackgroundJobRunner>(provider.GetRequiredService<TenantBackgroundJobRunner>());
        Assert.IsType<TenantStagedUploadPurger>(provider.GetRequiredService<TenantStagedUploadPurger>());
        Assert.IsType<TenantImportDestinationGuard>(provider.GetRequiredService<TenantImportDestinationGuard>());
        Assert.IsType<TenantStorageQuotaGuard>(provider.GetRequiredService<TenantStorageQuotaGuard>());

        ImportStageStore stages = provider.GetRequiredService<ImportStageStore>();
        Assert.True(stages.HasTenantBinding);
        Assert.IsType<ServerCorrectionTokenService>(provider.GetRequiredService<IServerCorrectionTokenService>());
        Assert.IsType<CalculationPreviewTokenService>(provider.GetRequiredService<CalculationPreviewTokenService>());
    }

    [Fact]
    public void T13TenantFileLayoutSeparatesDirectoriesAndRejectsEmptyTenant()
    {
        var layout = new TenantFileLayout(new TenantResourceOptions { StorageRoot = _storageRoot });

        string directoryA = layout.StagedUploadsDirectory(_tenantA);
        string directoryB = layout.StagedUploadsDirectory(_tenantB);
        Assert.NotEqual(directoryA, directoryB);
        Assert.StartsWith(Path.GetFullPath(_storageRoot), directoryA, StringComparison.Ordinal);
        Assert.True(layout.IsPathUnderTenantDirectory(Path.Combine(directoryA, "file.stage"), _tenantA));
        Assert.False(layout.IsPathUnderTenantDirectory(Path.Combine(directoryA, "file.stage"), _tenantB));
        Assert.False(layout.IsPathUnderTenantDirectory(
            Path.Combine(_storageRoot, "..", "escape.stage"), _tenantA));
        Assert.Throws<ArgumentException>(() => layout.TenantDirectory(Guid.Empty));

        IReadOnlyList<string> created = layout.EnsureTenantDirectories(_tenantA);
        Assert.Equal(3, created.Count);
        Assert.All(created, directory => Assert.True(Directory.Exists(directory)));
        Assert.False(Directory.Exists(layout.TenantDirectory(_tenantB)));
    }

    [Fact]
    public void AddTenantResourcesRejectsBlankStorageRoot()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentException>(() => services.AddTenantResources(" "));
        Assert.Throws<ArgumentNullException>(() => ((IServiceCollection)null!).AddTenantResources(_storageRoot));
    }

    private sealed class StubCredentials : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct) =>
            Task.FromResult("Host=127.0.0.1;Port=5432;Database=unused;Username=synthetic;Password=synthetic-test-password");
    }
}
