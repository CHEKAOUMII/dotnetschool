using Pencil2.Application.ImportCenter;

namespace Pencil2.Server.Tenancy.Resources;

/// <summary>
/// Per-tenant resource quotas for multi-school hosting (spec 1.4). Every tenant gets
/// its own staged-upload budget, import-stage budget and file tree under
/// <see cref="StorageRoot"/>; the platform caps remain as a backstop so one tenant
/// cannot exhaust the shared host.
/// </summary>
public sealed class TenantResourceOptions
{
    /// <summary>Operator-controlled root directory. Tenant data lives in a per-tenant subdirectory below it.</summary>
    public string StorageRoot { get; set; } = string.Empty;

    /// <summary>Maximum total bytes of live staged uploads charged to one tenant.</summary>
    public long StagedUploadsPerTenantMaxTotalBytes { get; set; } = 128L * 1024L * 1024L;

    /// <summary>Maximum total staged-upload bytes across every tenant on this host.</summary>
    public long StagedUploadsPlatformMaxTotalBytes { get; set; } = 512L * 1024L * 1024L;

    /// <summary>Maximum live import preview stages held for one tenant.</summary>
    public int ImportStagesPerTenantMaxLiveStages { get; set; } = 100;

    /// <summary>Maximum live import preview rows held for one tenant.</summary>
    public int ImportStagesPerTenantMaxTotalRows { get; set; } = 50_000;

    /// <summary>Maximum estimated live import preview bytes held for one tenant.</summary>
    public long ImportStagesPerTenantMaxEstimatedBytes { get; set; } = 32L * 1024L * 1024L;

    /// <summary>Default parallelism bound for tenant background jobs.</summary>
    public int BackgroundJobMaxParallelism { get; set; } = 4;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(StorageRoot))
        {
            throw new InvalidOperationException("TenantResourceOptions.StorageRoot must be configured.");
        }

        if (StagedUploadsPerTenantMaxTotalBytes <= 0)
        {
            throw new InvalidOperationException("TenantResourceOptions.StagedUploadsPerTenantMaxTotalBytes must be positive.");
        }

        if (StagedUploadsPlatformMaxTotalBytes <= 0)
        {
            throw new InvalidOperationException("TenantResourceOptions.StagedUploadsPlatformMaxTotalBytes must be positive.");
        }

        if (ImportStagesPerTenantMaxLiveStages <= 0)
        {
            throw new InvalidOperationException("TenantResourceOptions.ImportStagesPerTenantMaxLiveStages must be positive.");
        }

        if (ImportStagesPerTenantMaxTotalRows <= 0)
        {
            throw new InvalidOperationException("TenantResourceOptions.ImportStagesPerTenantMaxTotalRows must be positive.");
        }

        if (ImportStagesPerTenantMaxEstimatedBytes <= 0)
        {
            throw new InvalidOperationException("TenantResourceOptions.ImportStagesPerTenantMaxEstimatedBytes must be positive.");
        }

        if (BackgroundJobMaxParallelism <= 0)
        {
            throw new InvalidOperationException("TenantResourceOptions.BackgroundJobMaxParallelism must be positive.");
        }
    }

    public ImportStageBudgetOptions ToTenantStageBudget() => new(
        MaxLiveStages: ImportStagesPerTenantMaxLiveStages,
        MaxTotalRows: ImportStagesPerTenantMaxTotalRows,
        MaxTotalEstimatedBytes: ImportStagesPerTenantMaxEstimatedBytes);
}
