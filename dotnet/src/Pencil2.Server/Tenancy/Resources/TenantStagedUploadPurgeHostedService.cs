using Microsoft.Extensions.Logging;

namespace Pencil2.Server.Tenancy.Resources;

/// <summary>
/// Periodic tenant-aware purge of expired staged uploads. Every cycle lists
/// the tenant ids live from the registry routing view, then purges each
/// tenant through <see cref="TenantStagedUploadPurger"/> /
/// <see cref="TenantBackgroundJobRunner"/>: a fresh verified destination and
/// operation scope per tenant, bounded parallelism, and a recorded outcome
/// per tenant. One tenant's failure (unknown, inactive or unverifiable)
/// never stops the others and never falls back to another school's files.
/// This is the tenant-host counterpart of the single-school purge worker;
/// the first run follows the normal fifteen-minute interval, and an
/// interrupted cycle simply resumes on the next one because purging is
/// idempotent per row. Log lines carry tenant identifiers and stable
/// outcome codes only — never exception messages or file data.
/// </summary>
public sealed partial class TenantStagedUploadPurgeHostedService : BackgroundService
{
    [LoggerMessage(1, LogLevel.Warning, "Tenant staged upload purge failed. TenantId={TenantId} Status={Status} ErrorCode={ErrorCode} ErrorType={ErrorType}")]
    private static partial void LogPurgeFailure(ILogger logger, Guid tenantId, TenantBackgroundJobStatus status, string? errorCode, string? errorType);

    [LoggerMessage(2, LogLevel.Warning, "Tenant staged upload purge cycle failed. ErrorType={ErrorType}. Retrying next cycle.")]
    private static partial void LogCycleFailure(ILogger logger, string errorType);

    private readonly TenantStagedUploadPurger _purger;
    private readonly Func<CancellationToken, Task<IReadOnlyList<Guid>>> _tenantIdsProvider;
    private readonly ILogger<TenantStagedUploadPurgeHostedService>? _logger;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _initialDelay;

    public TenantStagedUploadPurgeHostedService(
        TenantStagedUploadPurger purger,
        Func<CancellationToken, Task<IReadOnlyList<Guid>>> tenantIdsProvider,
        ILogger<TenantStagedUploadPurgeHostedService>? logger = null,
        TimeSpan? interval = null,
        TimeSpan? initialDelay = null)
    {
        _purger = purger ?? throw new ArgumentNullException(nameof(purger));
        _tenantIdsProvider = tenantIdsProvider ?? throw new ArgumentNullException(nameof(tenantIdsProvider));
        _logger = logger;
        _interval = interval ?? TimeSpan.FromMinutes(15);
        if (_interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "Purge interval must be positive.");
        }

        // Do not open a connection to every school while the host is starting.
        _initialDelay = initialDelay ?? _interval;
        if (_initialDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(initialDelay), "Initial purge delay must not be negative.");
        }
    }

    /// <summary>
    /// Runs one purge cycle now: enumerates tenant ids, purges each tenant
    /// in isolation and returns the per-tenant outcomes. Enumeration
    /// failures propagate to the caller (the hosted loop logs the exception
    /// type only and retries next cycle); per-tenant failures are outcomes,
    /// not exceptions.
    /// </summary>
    internal async Task<IReadOnlyList<TenantBackgroundJobOutcome>> RunOnceAsync(CancellationToken ct)
    {
        IReadOnlyList<Guid> tenantIds = await _tenantIdsProvider(ct).ConfigureAwait(false);
        if (tenantIds.Count == 0)
        {
            return [];
        }

        IReadOnlyList<TenantBackgroundJobOutcome> outcomes =
            await _purger.PurgeTenantsAsync(tenantIds, options: null, ct).ConfigureAwait(false);
        if (_logger is not null)
        {
            foreach (TenantBackgroundJobOutcome outcome in outcomes)
            {
                if (outcome.Status != TenantBackgroundJobStatus.Succeeded)
                {
                    LogPurgeFailure(_logger,
                        outcome.TenantId,
                        outcome.Status,
                        outcome.ErrorCode,
                        outcome.ErrorType);
                }
            }
        }

        return outcomes;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_initialDelay > TimeSpan.Zero)
        {
            try
            {
                await Task.Delay(_initialDelay, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Exception text may name hosts or databases; type only.
                if (_logger is not null)
                {
                    LogCycleFailure(_logger, ex.GetType().Name);
                }
            }

            try
            {
                await Task.Delay(_interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
