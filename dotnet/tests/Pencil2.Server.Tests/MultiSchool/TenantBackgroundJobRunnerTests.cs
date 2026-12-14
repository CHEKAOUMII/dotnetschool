using System.Collections.Concurrent;
using Npgsql;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy.Resources;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 07 background-job isolation (spec T21): overlapping tenant jobs never
/// inherit a previous job's operation scope or cancellation, failures and routing
/// refusals are recorded per tenant, and bounded parallelism/timeouts hold.
/// Destinations are synthetic and never connected.
/// </summary>
public sealed class TenantBackgroundJobRunnerTests : IAsyncDisposable
{
    private readonly TenantOperationScope _scope = new();
    private readonly Guid _tenantA = Guid.NewGuid();
    private readonly Guid _tenantB = Guid.NewGuid();
    private readonly Guid _tenantC = Guid.NewGuid();
    private readonly ConcurrentBag<NpgsqlDataSource> _dataSources = new();

    public async ValueTask DisposeAsync()
    {
        foreach (NpgsqlDataSource source in _dataSources)
        {
            await source.DisposeAsync();
        }
    }

    [Fact]
    public async Task T21CancelledJobDoesNotLeakContextIntoNextTenantWork()
    {
        TenantBackgroundJobRunner runner = CreateRunner();
        var jobStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Guid cancelledOperation = Guid.Empty;
        using var cancellation = new CancellationTokenSource();

        Task<TenantBackgroundJobOutcome> running = runner.RunForTenantAsync(
            _tenantA,
            async (destination, token) =>
            {
                cancelledOperation = _scope.OperationId;
                jobStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            },
            ct: cancellation.Token);

        await jobStarted.Task;
        cancellation.Cancel();
        TenantBackgroundJobOutcome cancelled = await running;
        Assert.Equal(TenantBackgroundJobStatus.Cancelled, cancelled.Status);
        Assert.Equal(_tenantA, cancelled.TenantId);
        Assert.NotEqual(Guid.Empty, cancelledOperation);

        // The next tenant's work enters its own fresh operation; nothing of the
        // cancelled job's scope (tenant, operation id, cancellation) carries over.
        TenantBackgroundJobOutcome next = await runner.RunForTenantAsync(
            _tenantB,
            (destination, token) =>
            {
                Assert.Equal(_tenantB, destination.TenantId);
                Assert.Equal(_tenantB, _scope.RequireCurrent().TenantId);
                Assert.NotEqual(cancelledOperation, _scope.OperationId);
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            });
        Assert.Equal(TenantBackgroundJobStatus.Succeeded, next.Status);

        // Even the cancelled tenant itself starts clean on its next run.
        TenantBackgroundJobOutcome retried = await runner.RunForTenantAsync(
            _tenantA,
            (destination, token) =>
            {
                Assert.Equal(_tenantA, _scope.RequireCurrent().TenantId);
                Assert.NotEqual(cancelledOperation, _scope.OperationId);
                return Task.CompletedTask;
            });
        Assert.Equal(TenantBackgroundJobStatus.Succeeded, retried.Status);
    }

    [Fact]
    public async Task T21JobEnteredFromAnotherTenantsFlowRunsInItsOwnScope()
    {
        TenantBackgroundJobRunner runner = CreateRunner();
        Guid outerOperation;
        TenantBackgroundJobOutcome outcome;
        using (EnterTenant(_tenantB, out outerOperation))
        {
            outcome = await runner.RunForTenantAsync(
                _tenantA,
                (destination, token) =>
                {
                    Assert.Equal(_tenantA, _scope.RequireCurrent().TenantId);
                    Assert.NotEqual(outerOperation, _scope.OperationId);
                    return Task.CompletedTask;
                });
            // The outer operation survives the inner job untouched.
            Assert.Equal(_tenantB, _scope.RequireCurrent().TenantId);
            Assert.Equal(outerOperation, _scope.OperationId);
        }

        Assert.Equal(TenantBackgroundJobStatus.Succeeded, outcome.Status);
    }

    [Fact]
    public async Task T21OneTenantFailureIsRecordedAndDoesNotStopOtherTenants()
    {
        TenantBackgroundJobRunner runner = CreateRunner();
        IReadOnlyList<TenantBackgroundJobOutcome> outcomes = await runner.RunForTenantsAsync(
            [_tenantA, _tenantB, _tenantC],
            (destination, token) =>
            {
                if (destination.TenantId == _tenantB)
                {
                    throw new InvalidOperationException("Synthetic tenant failure.");
                }

                return Task.CompletedTask;
            },
            new TenantBackgroundJobOptions(MaxParallelism: 2));

        Assert.Equal(3, outcomes.Count);
        Assert.Equal(TenantBackgroundJobStatus.Succeeded, outcomes[0].Status);
        Assert.Equal(TenantBackgroundJobStatus.Failed, outcomes[1].Status);
        Assert.Equal(nameof(InvalidOperationException), outcomes[1].ErrorType);
        Assert.Null(outcomes[1].ErrorCode);
        Assert.Equal(TenantBackgroundJobStatus.Succeeded, outcomes[2].Status);
    }

    [Fact]
    public async Task T21RetryUsesAFreshScopePerAttempt()
    {
        TenantBackgroundJobRunner runner = CreateRunner();
        var operationIds = new List<Guid>();
        int attempts = 0;

        TenantBackgroundJobOutcome outcome = await runner.RunForTenantAsync(
            _tenantA,
            (destination, token) =>
            {
                operationIds.Add(_scope.OperationId);
                if (Interlocked.Increment(ref attempts) == 1)
                {
                    throw new InvalidOperationException("First attempt fails.");
                }

                return Task.CompletedTask;
            },
            new TenantBackgroundJobOptions(MaxAttempts: 2));

        Assert.Equal(TenantBackgroundJobStatus.Succeeded, outcome.Status);
        Assert.Equal(2, attempts);
        Assert.Equal(2, operationIds.Distinct().Count());
    }

    [Fact]
    public async Task T21PerTenantTimeoutIsRecorded()
    {
        TenantBackgroundJobRunner runner = CreateRunner();
        TenantBackgroundJobOutcome outcome = await runner.RunForTenantAsync(
            _tenantA,
            (_, token) => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
                .Task.WaitAsync(TimeSpan.FromSeconds(5), token),
            new TenantBackgroundJobOptions(PerTenantTimeout: TimeSpan.FromMilliseconds(100)));

        Assert.Equal(TenantBackgroundJobStatus.TimedOut, outcome.Status);
        Assert.Equal(_tenantA, outcome.TenantId);
    }

    [Fact]
    public async Task T21RoutingRefusalIsRecordedWithErrorCodeAndNotRetried()
    {
        int resolveCalls = 0;
        var runner = new TenantBackgroundJobRunner(
            (tenantId, ct) =>
            {
                Interlocked.Increment(ref resolveCalls);
                return Task.FromException<TenantDestination>(new TenantNotActiveException(
                    "Tenant is not active.", tenantId, "Suspended"));
            },
            _scope);
        bool workRan = false;

        TenantBackgroundJobOutcome outcome = await runner.RunForTenantAsync(
            _tenantA,
            (destination, token) =>
            {
                workRan = true;
                return Task.CompletedTask;
            },
            new TenantBackgroundJobOptions(MaxAttempts: 3));

        Assert.Equal(TenantBackgroundJobStatus.Failed, outcome.Status);
        Assert.Equal(TenantNotActiveException.DefaultErrorCode, outcome.ErrorCode);
        Assert.False(workRan);
        Assert.Equal(1, resolveCalls);
    }

    [Fact]
    public async Task T21DuplicateTenantIdsRunOncePerRun()
    {
        TenantBackgroundJobRunner runner = CreateRunner();
        int runs = 0;
        IReadOnlyList<TenantBackgroundJobOutcome> outcomes = await runner.RunForTenantsAsync(
            [_tenantA, _tenantA, _tenantB],
            (destination, token) =>
            {
                Interlocked.Increment(ref runs);
                return Task.CompletedTask;
            });

        Assert.Equal(2, outcomes.Count);
        Assert.Equal(2, runs);
    }

    private TenantBackgroundJobRunner CreateRunner() =>
        new(
            (tenantId, ct) => Task.FromResult(NewDestination(tenantId)),
            _scope);

    private IDisposable EnterTenant(Guid tenantId, out Guid operationId)
    {
        IDisposable entry = _scope.Enter(NewDestination(tenantId));
        operationId = _scope.OperationId;
        return entry;
    }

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
}
