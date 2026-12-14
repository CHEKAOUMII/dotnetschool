using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Monitoring;
using Pencil2.Server.Persistence;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Resources;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Composition root for tenant-scoped server resources (imports, staged files,
/// quotas, background jobs and correction/preview tokens). Call this only from the
/// multi-school host, alongside tenant hosting and tenant persistence; the
/// single-school host never calls it and keeps its original registrations.
/// Registrations that replace single-mode services (<see cref="ImportStageStore"/>,
/// <see cref="IServerStagedUploadStore"/> and the two token services) use
/// <see cref="Replace"/> semantics, so this method wins whether it runs before or
/// after the single-mode registrations. No database or file is touched during
/// registration. Required host services are documented on
/// <see cref="AddTenantResources"/>.
/// </summary>
public static class TenantResourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers tenant-scoped import stages, staged uploads, storage quotas,
    /// background jobs and tenant-bound correction/preview tokens under
    /// <paramref name="storageRoot"/>.
    /// </summary>
    /// <remarks>
    /// Host prerequisites (registered by the tenant host, not by this method):
    /// tenant hosting (<c>AddTenantHosting</c>: registry reader + credential resolver
    /// + <c>TenantRouter</c>), tenant persistence (<c>AddTenantSchoolPersistence</c>:
    /// tenant context factories and operational stores), request identity
    /// (<c>ServerRequestContextAccessor</c>, <c>ICorrectionSession</c>),
    /// <see cref="ISchoolIdentityStore"/> for the destination guard, and options for
    /// <see cref="ServerOptions"/> / <see cref="StagedUploadOptions"/> (defaults are
    /// supplied for the latter when the host configured none).
    /// </remarks>
    public static IServiceCollection AddTenantResources(this IServiceCollection services, string storageRoot)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(storageRoot);
        string root = Path.GetFullPath(storageRoot.Trim());

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<TenantOperationScope>();

        // Default staged-upload options when the tenant host configured none; a host
        // Configure<StagedUploadOptions> registration (before or after this call)
        // supplies the effective IOptions<StagedUploadOptions> instead.
        services.TryAddSingleton<IOptions<StagedUploadOptions>>(
            Options.Create(new StagedUploadOptions()));

        services.AddSingleton(sp =>
        {
            var options = new TenantResourceOptions { StorageRoot = root };
            StagedUploadOptions? staged = sp.GetService<IOptions<StagedUploadOptions>>()?.Value;
            if (staged is not null && staged.MaxTotalBytes > 0)
            {
                options.StagedUploadsPlatformMaxTotalBytes = staged.MaxTotalBytes;
            }

            options.Validate();
            return options;
        });
        services.AddSingleton<TenantFileLayout>();
        services.AddSingleton<TenantStorageQuotaGuard>();
        services.AddSingleton<TenantImportDestinationGuard>();
        services.AddSingleton<TenantBackgroundJobRunner>();
        services.AddSingleton<TenantStagedUploadPurger>();

        services.Replace(ServiceDescriptor.Singleton<ImportStageStore>(sp =>
            new ImportStageStore(
                sp.GetService<TimeProvider>(),
                tenantAccessor: () => sp.GetRequiredService<TenantOperationScope>().RequireCurrent().TenantId,
                tenantBudget: sp.GetRequiredService<TenantResourceOptions>().ToTenantStageBudget())));

        services.Replace(ServiceDescriptor.Singleton<IServerStagedUploadStore>(sp =>
            new TenantStagedUploadStore(
                sp.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetRequiredService<IOptions<StagedUploadOptions>>(),
                sp.GetRequiredService<TenantFileLayout>(),
                sp.GetRequiredService<TenantResourceOptions>(),
                sp.GetRequiredService<TenantOperationScope>(),
                sp.GetRequiredService<TenantStorageQuotaGuard>(),
                sp.GetService<BackgroundJobMetrics>())));

        services.Replace(ServiceDescriptor.Singleton<IServerCorrectionTokenService>(sp =>
            new ServerCorrectionTokenService(
                sp.GetRequiredService<ICorrectionSession>(),
                sp.GetRequiredService<ServerRequestContextAccessor>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetRequiredService<IOptions<ServerOptions>>(),
                sp.GetRequiredService<TenantOperationScope>())));

        services.Replace(ServiceDescriptor.Singleton<CalculationPreviewTokenService>(sp =>
            new CalculationPreviewTokenService(
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetRequiredService<IOptions<ServerOptions>>(),
                sp.GetRequiredService<TenantOperationScope>())));

        return services;
    }
}
