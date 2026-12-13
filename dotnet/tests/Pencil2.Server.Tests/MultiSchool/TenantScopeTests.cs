using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 04 tenant-operation guards: <see cref="TenantDestination"/> safety,
/// <see cref="TenantOperationScope"/> entry/staleness semantics, factory stamping
/// (<see cref="TenantOperationScope.Stamp"/>/<see cref="TenantOperationScope.Validate"/>),
/// and the <see cref="AmbientDbScope"/>/<see cref="EfUnitOfWork"/> refusals when an
/// operation is missing, cancelled, conflicting, or inherited after disposal.
/// School contexts here are in-memory SQLite; the stamped-operation and
/// destination checks are provider-independent, and the PostgreSQL connection
/// target check is exercised with unopened data sources only.
/// </summary>
public sealed class TenantScopeTests
{
    private static TenantDestination NewDestination(
        string databaseName = "tenant_a",
        long accessGeneration = 1,
        NpgsqlDataSource? dataSource = null)
    {
        NpgsqlDataSource source = dataSource ?? NpgsqlDataSource.Create(
            $"Host=127.0.0.1;Port=5432;Database={databaseName};Username={databaseName}_app;Password=synthetic-test-password");
        return new TenantDestination(
            Guid.NewGuid(),
            "cluster-test",
            databaseName,
            AccessGeneration: accessGeneration,
            Revision: 3,
            CredentialVersion: 2,
            DataSource: source);
    }

    private static DbContextOptions<Pencil2DbContext> SqliteOptions() =>
        new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options;

    private static Pencil2DbContext NewSqliteContext() => new(SqliteOptions());

    private static bool ThrowsInvalidOperation(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    [Fact]
    public void DestinationToStringDoesNotLeakConnectionMaterial()
    {
        TenantDestination destination = NewDestination();

        string text = destination.ToString();

        Assert.Contains(destination.DatabaseName, text);
        Assert.Contains(destination.TenantId.ToString(), text);
        Assert.DoesNotContain("synthetic-test-password", text);
        Assert.DoesNotContain("Host=", text);
        Assert.DoesNotContain("127.0.0.1", text);
    }

    [Fact]
    public async Task DestinationRejectsInvalidRoutingValues()
    {
        await using NpgsqlDataSource source = NewDestination().DataSource;
        Guid tenantId = Guid.NewGuid();

        Assert.Throws<ArgumentException>(() =>
            new TenantDestination(Guid.Empty, "cluster-test", "tenant_a", 0, 0, 0, source));
        Assert.Throws<ArgumentException>(() =>
            new TenantDestination(tenantId, " ", "tenant_a", 0, 0, 0, source));
        Assert.Throws<ArgumentException>(() =>
            new TenantDestination(tenantId, "cluster-test", "", 0, 0, 0, source));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TenantDestination(tenantId, "cluster-test", "tenant_a", -1, 0, 0, source));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TenantDestination(tenantId, "cluster-test", "tenant_a", 0, -1, 0, source));
        Assert.Throws<ArgumentNullException>(() =>
            new TenantDestination(tenantId, "cluster-test", "tenant_a", 0, 0, 0, null!));
    }

    [Fact]
    public async Task OperationIdAndRequireCurrentThrowWhenMissingAndAfterDisposal()
    {
        var tenantScope = new TenantOperationScope();
        TenantDestination destination = NewDestination();
        await using var source = destination.DataSource;

        Assert.Throws<InvalidOperationException>(() => _ = tenantScope.OperationId);
        Assert.Throws<InvalidOperationException>(() => tenantScope.RequireCurrent());

        Guid firstOperation;
        using (tenantScope.Enter(destination))
        {
            firstOperation = tenantScope.OperationId;
            Assert.NotEqual(Guid.Empty, firstOperation);
            Assert.Same(destination, tenantScope.RequireCurrent());
        }

        Assert.Throws<InvalidOperationException>(() => _ = tenantScope.OperationId);
        Assert.Throws<InvalidOperationException>(() => tenantScope.RequireCurrent());

        Guid secondOperation;
        using (tenantScope.Enter(destination))
        {
            secondOperation = tenantScope.OperationId;
        }

        Assert.NotEqual(firstOperation, secondOperation);
    }

    [Fact]
    public async Task EnterRefusesCancellationAndNestedOrConflictingOperations()
    {
        var tenantScope = new TenantOperationScope();
        TenantDestination destination = NewDestination();
        TenantDestination otherDestination = NewDestination("tenant_b");
        await using var source = destination.DataSource;
        await using var otherSource = otherDestination.DataSource;

        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => tenantScope.Enter(destination, cancelled.Token));
        Assert.Throws<InvalidOperationException>(() => tenantScope.RequireCurrent());

        using (tenantScope.Enter(destination))
        {
            Assert.Throws<InvalidOperationException>(() => tenantScope.Enter(destination));
            Assert.Throws<InvalidOperationException>(() => tenantScope.Enter(otherDestination));

            // The surviving operation is untouched by the refused entries.
            Assert.Same(destination, tenantScope.RequireCurrent());
        }
    }

    [Fact]
    public async Task TenantAmbientRefusesEveryAccessWithoutAnEnteredOperation()
    {
        var tenantScope = new TenantOperationScope();
        var factory = new StampingFactory(tenantScope, SqliteOptions);
        var ambient = new AmbientDbScope(factory, tenantScope);
        var unit = new EfUnitOfWork(ambient);

        Assert.Throws<InvalidOperationException>(() => ambient.Lease());
        Assert.Throws<InvalidOperationException>(() => _ = ambient.HasActiveUnit);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ambient.ReadAsync(_ => Task.FromResult(1)));

        bool workRan = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            unit.ExecuteAsync(_ =>
            {
                workRan = true;
                return Task.CompletedTask;
            }));

        Assert.False(workRan);
        Assert.Equal(0, factory.CreatedCount);
    }

    [Fact]
    public async Task TenantUnitOfWorkLeasesStampedContextAndNestedUnitJoins()
    {
        var tenantScope = new TenantOperationScope();
        TenantDestination destination = NewDestination();
        await using var source = destination.DataSource;
        var factory = new StampingFactory(tenantScope, SqliteOptions);
        var ambient = new AmbientDbScope(factory, tenantScope);
        var unit = new EfUnitOfWork(ambient);

        using (tenantScope.Enter(destination))
        {
            await unit.ExecuteAsync(async ct =>
            {
                Assert.True(ambient.HasActiveUnit);
                using DbContextLease lease = ambient.Lease();
                Pencil2DbContext unitContext = lease.Context;
                tenantScope.Validate(unitContext);

                await unit.ExecuteAsync(innerCt =>
                {
                    Assert.True(ambient.HasActiveUnit);
                    using DbContextLease nestedLease = ambient.Lease();
                    Assert.Same(unitContext, nestedLease.Context);
                    return Task.CompletedTask;
                }, ct);

                using DbContextLease secondLease = ambient.Lease();
                Assert.Same(unitContext, secondLease.Context);
            });

            Assert.False(ambient.HasActiveUnit);

            using DbContextLease standalone = ambient.Lease();
            tenantScope.Validate(standalone.Context);

            await unit.ExecuteImmediateAsync(_ =>
            {
                Assert.True(ambient.HasActiveUnit);
                return Task.FromResult(true);
            });
        }
    }

    [Fact]
    public async Task TenantUnitRecoversAfterWorkExceptionAndRefusesCancelledWork()
    {
        var tenantScope = new TenantOperationScope();
        TenantDestination destination = NewDestination();
        await using var source = destination.DataSource;
        var factory = new StampingFactory(tenantScope, SqliteOptions);
        var ambient = new AmbientDbScope(factory, tenantScope);
        var unit = new EfUnitOfWork(ambient);

        using (tenantScope.Enter(destination))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                unit.ExecuteAsync(_ => throw new InvalidOperationException("forced failure")));
            Assert.False(ambient.HasActiveUnit);

            await unit.ExecuteAsync(token =>
            {
                Assert.True(ambient.HasActiveUnit);
                return Task.CompletedTask;
            });

            bool workRan = false;
            using CancellationTokenSource cancelled = new();
            cancelled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                unit.ExecuteAsync(_ =>
                {
                    workRan = true;
                    return Task.CompletedTask;
                }, cancelled.Token));
            Assert.False(workRan);

            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                ambient.ReadAsync(_ => Task.FromResult(1), cancelled.Token));
        }
    }

    [Fact]
    public async Task TenantReadAsyncBorrowsValidatedContextAndRecoversAfterException()
    {
        var tenantScope = new TenantOperationScope();
        TenantDestination destination = NewDestination();
        await using var source = destination.DataSource;
        var factory = new StampingFactory(tenantScope, SqliteOptions);
        var ambient = new AmbientDbScope(factory, tenantScope);

        using (tenantScope.Enter(destination))
        {
            int result = await ambient.ReadAsync(_ =>
            {
                Assert.False(ambient.HasActiveUnit);
                using DbContextLease lease = ambient.Lease();
                tenantScope.Validate(lease.Context);
                return Task.FromResult(42);
            });
            Assert.Equal(42, result);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ambient.ReadAsync<int>(_ => throw new InvalidOperationException("read failure")));
            Assert.False(ambient.HasActiveUnit);
            Assert.Equal(7, await ambient.ReadAsync(_ => Task.FromResult(7)));
        }
    }

    [Fact]
    public async Task StampBindsContextToOperationAndValidateRejectsEverythingElse()
    {
        var tenantScope = new TenantOperationScope();
        TenantDestination destination = NewDestination("tenant_a");
        TenantDestination otherDestination = NewDestination("tenant_b");
        await using var source = destination.DataSource;
        await using var otherSource = otherDestination.DataSource;

        using Pencil2DbContext stampedInFirstOperation = NewSqliteContext();
        using Pencil2DbContext legacyStamped = NewSqliteContext();
        using Pencil2DbContext unstamped = NewSqliteContext();

        using (tenantScope.Enter(destination))
        {
            TenantOperationScope.Stamp(stampedInFirstOperation, tenantScope.OperationId);
            // Idempotent for the same operation.
            TenantOperationScope.Stamp(stampedInFirstOperation, tenantScope.OperationId);
            tenantScope.Validate(stampedInFirstOperation);

            TenantOperationScope.Stamp(legacyStamped, Guid.Empty);
            Assert.Throws<InvalidOperationException>(() => tenantScope.Validate(legacyStamped));

            Assert.Throws<InvalidOperationException>(() => tenantScope.Validate(unstamped));
            Assert.Throws<InvalidOperationException>(() =>
                TenantOperationScope.Stamp(unstamped, Guid.NewGuid()));
        }

        using (tenantScope.Enter(otherDestination))
        {
            Assert.Throws<InvalidOperationException>(() => tenantScope.Validate(stampedInFirstOperation));
            Assert.Throws<InvalidOperationException>(() =>
                TenantOperationScope.Stamp(stampedInFirstOperation, tenantScope.OperationId));
        }

        // Same destination, same values, but a fresh operation: still refused.
        using (tenantScope.Enter(destination))
        {
            Assert.Throws<InvalidOperationException>(() => tenantScope.Validate(stampedInFirstOperation));
        }
    }

    [Fact]
    public async Task StampRejectsPostgreSqlContextTargetingAnotherDataSource()
    {
        var tenantScope = new TenantOperationScope();
        TenantDestination destination = NewDestination("tenant_a");
        await using var source = destination.DataSource;
        await using NpgsqlDataSource otherSource = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=5432;Database=tenant_b;Username=tenant_b_app;Password=synthetic-test-password");

        using (tenantScope.Enter(destination))
        {
            var wrongContext = new Pencil2DbContext(
                new DbContextOptionsBuilder<Pencil2DbContext>().UseNpgsql(otherSource).Options);
            using (wrongContext)
            {
                Assert.Throws<InvalidOperationException>(() =>
                    TenantOperationScope.Stamp(wrongContext, tenantScope.OperationId));
            }

            var rightContext = new Pencil2DbContext(
                new DbContextOptionsBuilder<Pencil2DbContext>().UseNpgsql(destination.DataSource).Options);
            using (rightContext)
            {
                TenantOperationScope.Stamp(rightContext, tenantScope.OperationId);
                tenantScope.Validate(rightContext);
            }
        }
    }

    [Fact]
    public async Task LegacyAmbientWithoutTenantScopeKeepsPreviousBehavior()
    {
        var tenantScope = new TenantOperationScope();
        var factory = new StampingFactory(tenantScope, SqliteOptions, StampingFactory.StampMode.Empty);
        var ambient = new AmbientDbScope(factory);
        var unit = new EfUnitOfWork(ambient);

        Assert.False(ambient.HasActiveUnit);
        Assert.Throws<InvalidOperationException>(() => tenantScope.RequireCurrent());

        await unit.ExecuteAsync(async ct =>
        {
            Assert.True(ambient.HasActiveUnit);
            using DbContextLease lease = ambient.Lease();
            Pencil2DbContext unitContext = lease.Context;

            await unit.ExecuteAsync(innerCt =>
            {
                using DbContextLease nestedLease = ambient.Lease();
                Assert.Same(unitContext, nestedLease.Context);
                return Task.CompletedTask;
            }, ct);
        });

        Assert.False(ambient.HasActiveUnit);

        using DbContextLease standalone = ambient.Lease();
        Assert.NotNull(standalone.Context);

        int read = await ambient.ReadAsync(_ => Task.FromResult(3));
        Assert.Equal(3, read);
    }

    [Fact]
    public async Task CancellationRevokesFactoryAccessAndAnotherHostCannotBorrowTheOperation()
    {
        var owner = new TenantOperationScope();
        var other = new TenantOperationScope();
        using var cancellation = new CancellationTokenSource();
        TenantDestination destination = NewDestination();
        await using var source = destination.DataSource;
        var factory = new TenantPencil2DbContextFactory(owner);
        using (owner.Enter(destination, cancellation.Token))
        {
            Assert.Throws<InvalidOperationException>(() => other.RequireCurrent());
            await using var context = factory.CreateDbContext();
            await cancellation.CancelAsync();
            Assert.Throws<OperationCanceledException>(() => owner.Validate(context));
            Assert.Throws<OperationCanceledException>(() => factory.CreateDbContext());
        }
        Assert.Throws<InvalidOperationException>(() => owner.RequireCurrent());
    }

    [Fact]
    public async Task ConcurrentFlowsKeepSeparateTenantOperations()
    {
        var tenantScope = new TenantOperationScope();
        TenantDestination destinationA = NewDestination("tenant_a");
        TenantDestination destinationB = NewDestination("tenant_b");
        await using var sourceA = destinationA.DataSource;
        await using var sourceB = destinationB.DataSource;

        using var enteredA = new ManualResetEventSlim(false);
        using var enteredB = new ManualResetEventSlim(false);

        Task<(Guid OperationId, Guid TenantId)> Flow(
            TenantDestination destination, ManualResetEventSlim mine, ManualResetEventSlim other)
        {
            using var handle = tenantScope.Enter(destination);
            mine.Set();
            Assert.True(other.Wait(TimeSpan.FromSeconds(30)));
            Assert.Equal(destination.TenantId, tenantScope.RequireCurrent().TenantId);
            return Task.FromResult((tenantScope.OperationId, tenantScope.RequireCurrent().TenantId));
        }

        Task<(Guid OperationId, Guid TenantId)> flowA =
            Task.Run(() => Flow(destinationA, enteredA, enteredB));
        Task<(Guid OperationId, Guid TenantId)> flowB =
            Task.Run(() => Flow(destinationB, enteredB, enteredA));

        (Guid operationA, Guid tenantA) = await flowA;
        (Guid operationB, Guid tenantB) = await flowB;
        Assert.Equal(destinationA.TenantId, tenantA);
        Assert.Equal(destinationB.TenantId, tenantB);
        Assert.NotEqual(operationA, operationB);
    }

    [Fact]
    public async Task InheritedAsyncLocalFlowRefusesAccessAfterDisposal()
    {
        var tenantScope = new TenantOperationScope();
        TenantDestination destination = NewDestination();
        await using var source = destination.DataSource;
        var factory = new StampingFactory(tenantScope, SqliteOptions);
        var ambient = new AmbientDbScope(factory, tenantScope);
        var unit = new EfUnitOfWork(ambient);

        using var childStarted = new ManualResetEventSlim(false);
        using var releaseChild = new ManualResetEventSlim(false);
        Task<ChildProbe>? child = null;

        try
        {
            using (tenantScope.Enter(destination))
            {
                await unit.ExecuteAsync(token =>
                {
                    // Captures the live tenant entry and ambient state, then
                    // stalls until both have been disposed by the parent flow.
                    child = Task.Run(async () =>
                    {
                        childStarted.Set();
                        releaseChild.Wait(TimeSpan.FromSeconds(60), CancellationToken.None);
                        bool readRefused = false;
                        try
                        {
                            await ambient.ReadAsync(_ => Task.FromResult(1));
                        }
                        catch (InvalidOperationException)
                        {
                            readRefused = true;
                        }

                        bool unitRefused = false;
                        try
                        {
                            await unit.ExecuteAsync(token => Task.CompletedTask);
                        }
                        catch (InvalidOperationException)
                        {
                            unitRefused = true;
                        }

                        bool enterRefused = ThrowsInvalidOperation(() => _ = tenantScope.Enter(destination));

                        return new ChildProbe(
                            ThrowsInvalidOperation(() => tenantScope.RequireCurrent()),
                            ThrowsInvalidOperation(() => _ = tenantScope.OperationId),
                            ThrowsInvalidOperation(() => _ = ambient.HasActiveUnit),
                            ThrowsInvalidOperation(() => ambient.Lease()),
                            readRefused,
                            unitRefused,
                            enterRefused);
                    });
                    childStarted.Wait(TimeSpan.FromSeconds(30), token);
                    return Task.CompletedTask;
                });
            }
        }
        finally
        {
            releaseChild.Set();
        }

        ChildProbe probe = await child!;
        Assert.True(probe.RequireCurrent);
        Assert.True(probe.OperationId);
        Assert.True(probe.HasActiveUnit);
        Assert.True(probe.Lease);
        Assert.True(probe.ReadAsync);
        Assert.True(probe.UnitWork);
        Assert.True(probe.Enter);
    }

    private sealed record ChildProbe(
        bool RequireCurrent,
        bool OperationId,
        bool HasActiveUnit,
        bool Lease,
        bool ReadAsync,
        bool UnitWork,
        bool Enter);

    /// <summary>
    /// Mirrors the factory contract: stamps every created context either with the
    /// active tenant operation, as legacy (<see cref="Guid.Empty"/>), or not at all.
    /// </summary>
    private sealed class StampingFactory(
        TenantOperationScope tenantScope,
        Func<DbContextOptions<Pencil2DbContext>> optionsFactory,
        StampingFactory.StampMode mode = StampingFactory.StampMode.Operation)
        : IDbContextFactory<Pencil2DbContext>
    {
        internal enum StampMode
        {
            Operation,
            Empty,
            None,
        }

        private int _createdCount;

        internal int CreatedCount => Volatile.Read(ref _createdCount);

        public Pencil2DbContext CreateDbContext()
        {
            Interlocked.Increment(ref _createdCount);
            var context = new Pencil2DbContext(optionsFactory());
            switch (mode)
            {
                case StampMode.Operation:
                    TenantOperationScope.Stamp(context, tenantScope.OperationId);
                    break;
                case StampMode.Empty:
                    TenantOperationScope.Stamp(context, Guid.Empty);
                    break;
                case StampMode.None:
                    break;
            }

            return context;
        }

        public Task<Pencil2DbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
