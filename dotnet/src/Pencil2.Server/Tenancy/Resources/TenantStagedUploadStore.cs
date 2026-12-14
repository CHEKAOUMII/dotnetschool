using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Monitoring;
using Pencil2.Server.Persistence;

namespace Pencil2.Server.Tenancy.Resources;

/// <summary>
/// Tenant-scoped <see cref="IServerStagedUploadStore"/>. The current tenant is taken
/// from the verified <see cref="TenantOperationScope"/> operation on every call:
/// without an entered operation every method fails closed before touching storage.
/// Rows live in the tenant's own operational database (through the tenant context
/// factory) and payload files live under that tenant's directory, so a claim,
/// consume or purge issued for school B can never read, delete or count school A's
/// files (spec T12/T13).
/// </summary>
public sealed partial class TenantStagedUploadStore : IServerStagedUploadStore
{
    private readonly IDbContextFactory<ServerOperationalDbContext> _dbFactory;
    private readonly TimeProvider _clock;
    private readonly IOptions<StagedUploadOptions> _baseOptions;
    private readonly TenantFileLayout _layout;
    private readonly TenantResourceOptions _resourceOptions;
    private readonly TenantOperationScope _tenantScope;
    private readonly TenantStorageQuotaGuard _quotaGuard;
    private readonly BackgroundJobMetrics? _jobMetrics;
    private readonly ILogger<TenantStagedUploadStore>? _logger;
    [LoggerMessage(27, LogLevel.Warning, "Tenant staged upload failed due to storage. TenantId={TenantId} ErrorType={ErrorType}")]
    private static partial void StorageFailure(ILogger logger, Guid tenantId, string errorType);
    private readonly ConcurrentDictionary<Guid, FileSystemStagedUploadStore> _innerStores = new();

    public TenantStagedUploadStore(
        IDbContextFactory<ServerOperationalDbContext> dbFactory,
        TimeProvider clock,
        IOptions<StagedUploadOptions> baseOptions,
        TenantFileLayout layout,
        TenantResourceOptions resourceOptions,
        TenantOperationScope tenantScope,
        TenantStorageQuotaGuard quotaGuard,
        BackgroundJobMetrics? jobMetrics = null,
        ILogger<TenantStagedUploadStore>? logger = null)
    {
        _dbFactory = dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _baseOptions = baseOptions ?? throw new ArgumentNullException(nameof(baseOptions));
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _resourceOptions = resourceOptions ?? throw new ArgumentNullException(nameof(resourceOptions));
        _resourceOptions.Validate();
        _tenantScope = tenantScope ?? throw new ArgumentNullException(nameof(tenantScope));
        _quotaGuard = quotaGuard ?? throw new ArgumentNullException(nameof(quotaGuard));
        _jobMetrics = jobMetrics;
        _logger = logger;
    }

    public async Task<ImportStagedUploadResponse> StageAsync(
        Stream content,
        string originalFileName,
        long actorUserId,
        string sessionTokenHash,
        string cycleCode,
        string schoolYear,
        string targetKind,
        CancellationToken ct = default)
    {
        TenantDestination destination = _tenantScope.RequireCurrent();
        try
        {
            return await GetInnerStore(destination.TenantId)
                .StageAsync(content, originalFileName, actorUserId, sessionTokenHash, cycleCode, schoolYear, targetKind, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The inner store has already removed any partial payload; no row was
            // recorded, so this tenant sees a controlled failure, never a fake success.
            if (_logger is not null)
            {
                StorageFailure(_logger, destination.TenantId, ex.GetType().Name);
            }
            else
            {
                Serilog.Log.Warning(
                    "Tenant staged upload failed due to storage. TenantId={TenantId} ErrorType={ErrorType}",
                    destination.TenantId, ex.GetType().Name);
            }
            throw new TenantStorageUnavailableException("Staged upload storage is unavailable for this tenant.", ex);
        }
    }

    public async Task<StagedUploadClaim> OpenVerifiedClaimAsync(
        string uploadId,
        long actorUserId,
        string sessionTokenHash,
        string cycleCode,
        string schoolYear,
        string targetKind,
        CancellationToken ct = default)
    {
        TenantDestination destination = _tenantScope.RequireCurrent();
        return await GetInnerStore(destination.TenantId)
            .OpenVerifiedClaimAsync(uploadId, actorUserId, sessionTokenHash, cycleCode, schoolYear, targetKind, ct)
            .ConfigureAwait(false);
    }

    public async Task ConsumeAndDeleteAsync(
        string uploadId,
        long actorUserId,
        string sessionTokenHash,
        CancellationToken ct = default)
    {
        TenantDestination destination = _tenantScope.RequireCurrent();
        await GetInnerStore(destination.TenantId)
            .ConsumeAndDeleteAsync(uploadId, actorUserId, sessionTokenHash, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Purges only the current tenant's expired rows and files.</summary>
    public async Task<int> PurgeExpiredAsync(CancellationToken ct = default)
    {
        TenantDestination destination = _tenantScope.RequireCurrent();
        return await GetInnerStore(destination.TenantId).PurgeExpiredAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Observable purge summary for the current tenant only.</summary>
    public async Task<StagedUploadPurgeResult> PurgeWithSummaryAsync(CancellationToken ct = default)
    {
        TenantDestination destination = _tenantScope.RequireCurrent();
        return await GetInnerStore(destination.TenantId).PurgeWithSummaryAsync(ct).ConfigureAwait(false);
    }

    private FileSystemStagedUploadStore GetInnerStore(Guid tenantId) =>
        _innerStores.GetOrAdd(tenantId, id => new FileSystemStagedUploadStore(
            _dbFactory,
            _clock,
            Options.Create(CloneOptions(id)),
            _jobMetrics,
            _quotaGuard));

    private StagedUploadOptions CloneOptions(Guid tenantId)
    {
        StagedUploadOptions current = _baseOptions.Value;
        return new StagedUploadOptions
        {
            RootDirectory = _layout.StagedUploadsDirectory(tenantId),
            MaxFileSizeBytes = current.MaxFileSizeBytes,
            // The per-tenant budget is the durable quota for this tenant's rows; the
            // platform guard above remains the shared-host backstop.
            MaxTotalBytes = _resourceOptions.StagedUploadsPerTenantMaxTotalBytes,
            DefaultTtlMinutes = current.DefaultTtlMinutes,
            PurgeBatchSize = current.PurgeBatchSize,
        };
    }
}

/// <summary>
/// Purges expired staged uploads tenant by tenant through the background job runner.
/// Each tenant runs in its own fresh operation scope, so a purge can only ever touch
/// the tenant it was resolved for (spec 1.4).
/// </summary>
public sealed class TenantStagedUploadPurger
{
    private readonly TenantBackgroundJobRunner _runner;
    private readonly IServerStagedUploadStore _uploadStore;

    public TenantStagedUploadPurger(TenantBackgroundJobRunner runner, IServerStagedUploadStore uploadStore)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _uploadStore = uploadStore ?? throw new ArgumentNullException(nameof(uploadStore));
    }

    public Task<IReadOnlyList<TenantBackgroundJobOutcome>> PurgeTenantsAsync(
        IReadOnlyList<Guid> tenantIds,
        TenantBackgroundJobOptions? options = null,
        CancellationToken ct = default) =>
        _runner.RunForTenantsAsync(
            tenantIds,
            async (_, token) => await _uploadStore.PurgeExpiredAsync(token).ConfigureAwait(false),
            options,
            ct);
}
