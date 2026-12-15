using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy.Resources;

/// <summary>Terminal status of one tenant's background work.</summary>
public enum TenantBackgroundJobStatus
{
    Succeeded,
    Failed,
    Cancelled,
    TimedOut,
}

/// <summary>Recorded outcome for one tenant. Carries identifiers and counts only, never exception messages or tenant data.</summary>
public sealed record TenantBackgroundJobOutcome(
    Guid TenantId,
    TenantBackgroundJobStatus Status,
    string? ErrorCode,
    string? ErrorType,
    TimeSpan Duration);

/// <summary>Bounds for one multi-tenant background run.</summary>
public sealed record TenantBackgroundJobOptions(
    int MaxParallelism = 4,
    TimeSpan? PerTenantTimeout = null,
    int MaxAttempts = 1);

/// <summary>
/// Runs background work once per tenant with explicit tenant identity. Every attempt
/// resolves a fresh verified destination and enters a fresh operation scope in a
/// flow that suppresses the caller's execution context, so work never inherits a
/// previous (possibly cancelled) job's scope, session or cancellation. Tenants run
/// with bounded parallelism, per-tenant timeout and bounded retries; every tenant
/// ends with a recorded outcome, and one tenant's failure never stops the others
/// (spec 1.4, T21). Routing fails closed: an unknown, inactive or unverifiable
/// tenant is recorded as failed with the routing error code and no fallback is tried.
/// </summary>
public sealed class TenantBackgroundJobRunner
{
    private readonly Func<Guid, CancellationToken, Task<TenantDestination>> _resolveDestination;
    private readonly TenantOperationScope _tenantScope;
    private readonly TimeProvider _clock;

    public TenantBackgroundJobRunner(
        TenantRouter router,
        TenantOperationScope tenantScope,
        TimeProvider? clock = null)
        : this(
            (tenantId, ct) => (router ?? throw new ArgumentNullException(nameof(router))).ResolveAsync(tenantId, ct),
            tenantScope,
            clock)
    {
    }

    public TenantBackgroundJobRunner(
        TenantResourceOptions options,
        TenantRouter router,
        TenantOperationScope tenantScope,
        TimeProvider? clock = null)
        : this(router, tenantScope, clock)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        DefaultOptions = new TenantBackgroundJobOptions(MaxParallelism: options.BackgroundJobMaxParallelism);
    }

    internal TenantBackgroundJobRunner(
        Func<Guid, CancellationToken, Task<TenantDestination>> resolveDestination,
        TenantOperationScope tenantScope,
        TimeProvider? clock = null)
    {
        _resolveDestination = resolveDestination ?? throw new ArgumentNullException(nameof(resolveDestination));
        _tenantScope = tenantScope ?? throw new ArgumentNullException(nameof(tenantScope));
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Options derived from <see cref="TenantResourceOptions"/> when the options constructor is used.</summary>
    public TenantBackgroundJobOptions DefaultOptions { get; internal set; } = new();

    public async Task<IReadOnlyList<TenantBackgroundJobOutcome>> RunForTenantsAsync(
        IReadOnlyList<Guid> tenantIds,
        Func<TenantDestination, CancellationToken, Task> work,
        TenantBackgroundJobOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tenantIds);
        ArgumentNullException.ThrowIfNull(work);
        TenantBackgroundJobOptions effective = options ?? DefaultOptions;
        ValidateOptions(effective);

        var distinctIds = new List<Guid>();
        var seen = new HashSet<Guid>();
        foreach (Guid tenantId in tenantIds)
        {
            if (seen.Add(tenantId))
            {
                distinctIds.Add(tenantId);
            }
        }

        var outcomes = new TenantBackgroundJobOutcome[distinctIds.Count];
        using var slots = new SemaphoreSlim(effective.MaxParallelism, effective.MaxParallelism);
        var tasks = new Task[distinctIds.Count];
        for (int index = 0; index < distinctIds.Count; index++)
        {
            int capturedIndex = index;
            Guid tenantId = distinctIds[index];
            tasks[index] = RunTenantSlotAsync(tenantId, capturedIndex);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return outcomes;

        async Task RunTenantSlotAsync(Guid tenantId, int outcomeIndex)
        {
            if (tenantId == Guid.Empty)
            {
                outcomes[outcomeIndex] = new TenantBackgroundJobOutcome(
                    tenantId, TenantBackgroundJobStatus.Failed, "TENANT_ID_REQUIRED", nameof(ArgumentException), TimeSpan.Zero);
                return;
            }

            try
            {
                await slots.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                outcomes[outcomeIndex] = new TenantBackgroundJobOutcome(
                    tenantId, TenantBackgroundJobStatus.Cancelled, null, nameof(OperationCanceledException), TimeSpan.Zero);
                return;
            }

            try
            {
                outcomes[outcomeIndex] = await RunTenantWithRetriesAsync(tenantId, work, effective, ct).ConfigureAwait(false);
            }
            finally
            {
                slots.Release();
            }
        }
    }

    public async Task<TenantBackgroundJobOutcome> RunForTenantAsync(
        Guid tenantId,
        Func<TenantDestination, CancellationToken, Task> work,
        TenantBackgroundJobOptions? options = null,
        CancellationToken ct = default)
    {
        IReadOnlyList<TenantBackgroundJobOutcome> outcomes =
            await RunForTenantsAsync([tenantId], work, options, ct).ConfigureAwait(false);
        return outcomes[0];
    }

    private async Task<TenantBackgroundJobOutcome> RunTenantWithRetriesAsync(
        Guid tenantId,
        Func<TenantDestination, CancellationToken, Task> work,
        TenantBackgroundJobOptions options,
        CancellationToken ct)
    {
        TenantBackgroundJobOutcome? last = null;
        for (int attempt = 1; attempt <= options.MaxAttempts; attempt++)
        {
            last = await RunTenantAttemptAsync(tenantId, work, options, ct).ConfigureAwait(false);
            if (last.Status is TenantBackgroundJobStatus.Succeeded or TenantBackgroundJobStatus.Cancelled)
            {
                return last;
            }

            if (IsNonRetryable(last))
            {
                return last;
            }
        }

        return last!;
    }

    private static bool IsNonRetryable(TenantBackgroundJobOutcome outcome) =>
        outcome.ErrorCode is TenantNotFoundException.DefaultErrorCode or TenantNotActiveException.DefaultErrorCode
            or "TENANT_ID_REQUIRED";

    private async Task<TenantBackgroundJobOutcome> RunTenantAttemptAsync(
        Guid tenantId,
        Func<TenantDestination, CancellationToken, Task> work,
        TenantBackgroundJobOptions options,
        CancellationToken ct)
    {
        DateTimeOffset started = _clock.GetUtcNow();
        using var timeoutSource = options.PerTenantTimeout is { } timeout
            ? new CancellationTokenSource(timeout)
            : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutSource.Token);
        try
        {
            await RunWithoutInheritedContextAsync(async token =>
            {
                TenantDestination destination = await _resolveDestination(tenantId, token).ConfigureAwait(false);
                try
                {
                    using var entry = _tenantScope.Enter(destination, token);
                    await work(destination, token).ConfigureAwait(false);
                }
                finally
                {
                    if (!destination.IsSharedSource)
                    {
                        await destination.DataSource.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }, linked.Token).ConfigureAwait(false);
            return new TenantBackgroundJobOutcome(
                tenantId, TenantBackgroundJobStatus.Succeeded, null, null, ElapsedSince(started));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Failure(tenantId, TenantBackgroundJobStatus.Cancelled, null, nameof(OperationCanceledException), started);
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
        {
            return Failure(tenantId, TenantBackgroundJobStatus.TimedOut, null, nameof(OperationCanceledException), started);
        }
        catch (Exception ex)
        {
            string? errorCode = ex switch
            {
                TenantNotFoundException notFound => notFound.ErrorCode,
                TenantNotActiveException notActive => notActive.ErrorCode,
                TenantRegistryUnavailableException registry => registry.ErrorCode,
                TenantCredentialResolutionException credential => credential.ErrorCode,
                TenantDestinationVerificationException unverified => unverified.ErrorCode,
                _ => null,
            };
            string errorType = ex.GetType().Name;
            Serilog.Log.Warning(
                "Tenant background job failed. TenantId={TenantId} ErrorCode={ErrorCode} ErrorType={ErrorType}",
                tenantId,
                errorCode,
                errorType);
            return Failure(tenantId, TenantBackgroundJobStatus.Failed, errorCode, errorType, started);
        }
    }

    private TenantBackgroundJobOutcome Failure(
        Guid tenantId,
        TenantBackgroundJobStatus status,
        string? errorCode,
        string? errorType,
        DateTimeOffset started) =>
        new(tenantId, status, errorCode, errorType, ElapsedSince(started));

    private TimeSpan ElapsedSince(DateTimeOffset started)
    {
        TimeSpan elapsed = _clock.GetUtcNow() - started;
        return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
    }

    private static async Task RunWithoutInheritedContextAsync(
        Func<CancellationToken, Task> action,
        CancellationToken ct)
    {
        Task task;
        using (ExecutionContext.SuppressFlow())
        {
            task = Task.Run(() => action(ct), CancellationToken.None);
        }

        await task.ConfigureAwait(false);
    }

    private static void ValidateOptions(TenantBackgroundJobOptions options)
    {
        if (options.MaxParallelism <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxParallelism must be positive.");
        }

        if (options.MaxAttempts <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxAttempts must be positive.");
        }

        if (options.PerTenantTimeout is { } timeout && timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "PerTenantTimeout must be positive when set.");
        }
    }
}
