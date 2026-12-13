using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave 2 batch 04 factory contracts: both tenant factories must fail closed
/// without an active tenant operation, must use the same verified data source
/// within one operation (sync and async), and must reject contexts that escape
/// their operation. Uses synthetic unreachable destinations only; no database
/// connection is ever opened on the success paths.
/// </summary>
public sealed class TenantFactoryTests
{
    private const string SecretA = "synthetic-tenant-secret-a";
    private const string SecretB = "synthetic-tenant-secret-b";
    private const string DatabaseA = "pencil2_tenant_a";
    private const string DatabaseB = "pencil2_tenant_b";

    [Fact]
    public void CreateDbContextWithoutTenantScopeFailsClosedForBothFactories()
    {
        var scope = new TenantOperationScope();
        var schoolFactory = new TenantPencil2DbContextFactory(scope);
        var operationalFactory = new TenantServerOperationalDbContextFactory(scope);

        Exception schoolFailure = Capture(() => schoolFactory.CreateDbContext());
        AssertScopeFailure(schoolFailure, SecretA);

        Exception operationalFailure = Capture(() => operationalFactory.CreateDbContext());
        AssertScopeFailure(operationalFailure, SecretA);
    }

    [Fact]
    public async Task CreateDbContextAsyncWithoutTenantScopeFailsClosedForBothFactories()
    {
        var scope = new TenantOperationScope();
        var schoolFactory = new TenantPencil2DbContextFactory(scope);
        var operationalFactory = new TenantServerOperationalDbContextFactory(scope);

        Exception schoolFailure = await CaptureAsync(() => schoolFactory.CreateDbContextAsync());
        AssertScopeFailure(schoolFailure, SecretA);

        Exception operationalFailure = await CaptureAsync(() => operationalFactory.CreateDbContextAsync());
        AssertScopeFailure(operationalFailure, SecretA);
    }

    [Fact]
    public async Task CreateDbContextAsyncWithCancelledTokenFailsBeforeCreatingContext()
    {
        var scope = new TenantOperationScope();
        var schoolFactory = new TenantPencil2DbContextFactory(scope);
        var operationalFactory = new TenantServerOperationalDbContextFactory(scope);

        using var dataSource = CreateDataSource(DatabaseA, SecretA);
        using (scope.Enter(CreateDestination(dataSource, DatabaseA)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                async () => await schoolFactory.CreateDbContextAsync(new CancellationToken(true)));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                async () => await operationalFactory.CreateDbContextAsync(new CancellationToken(true)));
        }
    }

    [Fact]
    public async Task BothFactoriesUseSameVerifiedSourceWithinOneOperationSyncAndAsync()
    {
        var scope = new TenantOperationScope();
        var schoolFactory = new TenantPencil2DbContextFactory(scope);
        var operationalFactory = new TenantServerOperationalDbContextFactory(scope);

        using var dataSource = CreateDataSource(DatabaseA, SecretA);
        TenantDestination destination = CreateDestination(dataSource, DatabaseA);
        using (scope.Enter(destination))
        {
            Assert.Equal(destination, scope.RequireCurrent());
            Assert.NotEqual(Guid.Empty, scope.OperationId);

            await using Pencil2DbContext schoolSync = schoolFactory.CreateDbContext();
            await using Pencil2DbContext schoolAsync = await schoolFactory.CreateDbContextAsync();
            await using ServerOperationalDbContext operationalSync = operationalFactory.CreateDbContext();
            await using ServerOperationalDbContext operationalAsync =
                await operationalFactory.CreateDbContextAsync();

            Assert.Contains($"Database={DatabaseA}", schoolSync.Database.GetConnectionString(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains($"Database={DatabaseA}", schoolAsync.Database.GetConnectionString(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains($"Database={DatabaseA}", operationalSync.Database.GetConnectionString(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains($"Database={DatabaseA}", operationalAsync.Database.GetConnectionString(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Npgsql", schoolSync.Database.ProviderName, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Npgsql", operationalSync.Database.ProviderName, StringComparison.OrdinalIgnoreCase);

            Assert.Null(Record.Exception(() => scope.Validate(schoolSync)));
            Assert.Null(Record.Exception(() => scope.Validate(operationalSync)));
        }
    }

    [Fact]
    public void EscapedContextFromPreviousOperationFailsInNextOperation()
    {
        var scope = new TenantOperationScope();
        var schoolFactory = new TenantPencil2DbContextFactory(scope);
        var operationalFactory = new TenantServerOperationalDbContextFactory(scope);

        using var dataSourceA = CreateDataSource(DatabaseA, SecretA);
        using var dataSourceB = CreateDataSource(DatabaseB, SecretB);

        Pencil2DbContext? schoolA = null;
        ServerOperationalDbContext? operationalA = null;
        try
        {
            using (scope.Enter(CreateDestination(dataSourceA, DatabaseA)))
            {
                schoolA = schoolFactory.CreateDbContext();
                operationalA = operationalFactory.CreateDbContext();
            }

            using (scope.Enter(CreateDestination(dataSourceB, DatabaseB)))
            {
                AssertScopeFailure(Capture(() => scope.Validate(schoolA!)), SecretA, SecretB);
                AssertScopeFailure(Capture(() => scope.Validate(operationalA!)), SecretA, SecretB);
                AssertScopeFailure(Capture(() => schoolA!.Database.OpenConnection()), SecretA, SecretB);
                AssertScopeFailure(Capture(() => operationalA!.Database.OpenConnection()), SecretA, SecretB);
            }
        }
        finally
        {
            schoolA?.Dispose();
            operationalA?.Dispose();
        }
    }

    [Fact]
    public async Task EscapedContextAfterScopeDisposedFailsOpeningAsync()
    {
        var scope = new TenantOperationScope();
        var schoolFactory = new TenantPencil2DbContextFactory(scope);
        var operationalFactory = new TenantServerOperationalDbContextFactory(scope);

        using var dataSource = CreateDataSource(DatabaseA, SecretA);
        Pencil2DbContext? school = null;
        ServerOperationalDbContext? operational = null;
        try
        {
            using (scope.Enter(CreateDestination(dataSource, DatabaseA)))
            {
                school = await schoolFactory.CreateDbContextAsync();
                operational = await operationalFactory.CreateDbContextAsync();
            }

            AssertScopeFailure(
                await CaptureAsync(() => school!.Database.OpenConnectionAsync()), SecretA);
            AssertScopeFailure(
                await CaptureAsync(() => operational!.Database.OpenConnectionAsync()), SecretA);
        }
        finally
        {
            school?.Dispose();
            operational?.Dispose();
        }
    }

    [Fact]
    public void InvalidDestinationFailsClosedWithoutLeakingSecret()
    {
        using var dataSource = CreateDataSource(DatabaseA, SecretA);
        TenantDestination valid = CreateDestination(dataSource, DatabaseA);
        // TenantDestination's constructor rejects these values, so use
        // init-only `with` copies to prove the factories fail closed as well.
        TenantDestination[] invalidDestinations =
        [
            valid with { TenantId = Guid.Empty },
            valid with { ClusterId = "" },
            valid with { DatabaseName = " " },
            valid with { DataSource = null! },
        ];

        foreach (TenantDestination invalid in invalidDestinations)
        {
            var scope = new TenantOperationScope();
            var schoolFactory = new TenantPencil2DbContextFactory(scope);
            var operationalFactory = new TenantServerOperationalDbContextFactory(scope);

            Exception schoolFailure = Capture(() =>
            {
                using var _ = scope.Enter(invalid);
                schoolFactory.CreateDbContext();
            });
            AssertScopeFailure(schoolFailure, SecretA);

            Exception operationalFailure = Capture(() =>
            {
                using var _ = scope.Enter(invalid);
                operationalFactory.CreateDbContext();
            });
            AssertScopeFailure(operationalFailure, SecretA);
        }
    }

    [Fact]
    public void AddTenantSchoolPersistenceRegistersTenantFactoriesAndStoresWithoutStartupDatabase()
    {
        var services = new ServiceCollection();
        services.AddTenantSchoolPersistence();

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<TenantPencil2DbContextFactory>(
            provider.GetRequiredService<IDbContextFactory<Pencil2DbContext>>());
        Assert.IsType<TenantServerOperationalDbContextFactory>(
            provider.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>());
        Assert.NotNull(provider.GetRequiredService<AmbientDbScope>());
        Assert.NotNull(provider.GetRequiredService<IUnitOfWork>());
        Assert.NotNull(provider.GetRequiredService<ICurrentUser>());
        Assert.NotNull(provider.GetRequiredService<IOpaqueSessionStore>());
        Assert.NotNull(provider.GetRequiredService<IUserSessionRevocation>());
        Assert.NotNull(provider.GetRequiredService<IOperationIdempotencyStore>());
        Assert.NotNull(provider.GetRequiredService<IConfigVersionService>());

        TenantOperationScope scope = provider.GetRequiredService<TenantOperationScope>();
        Assert.Same(scope, provider.GetRequiredService<TenantOperationScope>());

        using var dataSource = CreateDataSource(DatabaseA, SecretA);
        using (scope.Enter(CreateDestination(dataSource, DatabaseA)))
        {
            using Pencil2DbContext school =
                provider.GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContext();
            using ServerOperationalDbContext operational =
                provider.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>().CreateDbContext();
            Assert.Contains(
                $"Database={DatabaseA}", school.Database.GetConnectionString(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains(
                $"Database={DatabaseA}", operational.Database.GetConnectionString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void AddTenantSchoolPersistenceKeepsPreRegisteredTenantOperationScope()
    {
        var preRegisteredScope = new TenantOperationScope();
        var services = new ServiceCollection();
        services.AddSingleton(preRegisteredScope);
        services.AddTenantSchoolPersistence();

        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Same(preRegisteredScope, provider.GetRequiredService<TenantOperationScope>());

        using var dataSource = CreateDataSource(DatabaseA, SecretA);
        using (preRegisteredScope.Enter(CreateDestination(dataSource, DatabaseA)))
        {
            using Pencil2DbContext school =
                provider.GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContext();
            Assert.Contains(
                $"Database={DatabaseA}", school.Database.GetConnectionString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void SingleSchoolRegistrationsRemainUnchanged()
    {
        var services = new ServiceCollection();
        services.AddPencil2PostgreSqlData(
            $"Host=127.0.0.1;Port=1;Database=pencil2_single;Username=single_app;Password={SecretA};Maximum Pool Size=1");
        services.AddPencil2ServerOperationalPersistence(new StructuredDatabaseOptions
        {
            Provider = DatabaseProvider.PostgreSql,
            Host = "127.0.0.1",
            Port = 1,
            Database = "pencil2_single",
            Username = "single_app",
            Password = SecretA,
        });

        using ServiceProvider provider = services.BuildServiceProvider();

        Pencil2DbContextFactory schoolFactory = Assert.IsType<Pencil2DbContextFactory>(
            provider.GetRequiredService<IDbContextFactory<Pencil2DbContext>>());
        Assert.Equal(DatabaseProvider.PostgreSql, schoolFactory.Provider);
        Assert.IsNotType<TenantServerOperationalDbContextFactory>(
            provider.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>());
        Assert.Null(provider.GetService<TenantOperationScope>());

        using Pencil2DbContext context = schoolFactory.CreateDbContext();
        Assert.Contains(
            "Database=pencil2_single", context.Database.GetConnectionString(), StringComparison.OrdinalIgnoreCase);
    }

    private static NpgsqlDataSource CreateDataSource(string databaseName, string secret) =>
        new NpgsqlDataSourceBuilder(
            $"Host=127.0.0.1;Port=1;Database={databaseName};Username=tenant_app;Password={secret};" +
            "Maximum Pool Size=1;Timeout=1;Command Timeout=1").Build();

    private static TenantDestination CreateDestination(NpgsqlDataSource dataSource, string databaseName) =>
        new(Guid.NewGuid(), "cluster-test", databaseName, 1, 1, 1, dataSource);

    private static Exception Capture(Action action)
    {
        Exception? exception = Record.Exception(action);
        Assert.NotNull(exception);
        return exception!;
    }

    private static async Task<Exception> CaptureAsync(Func<Task> action)
    {
        Exception? exception = await Record.ExceptionAsync(action);
        Assert.NotNull(exception);
        return exception!;
    }

    private static void AssertScopeFailure(Exception exception, params string[] secrets)
    {
        string chain = FlattenMessages(exception);
        foreach (string secret in secrets)
        {
            Assert.DoesNotContain(secret, chain, StringComparison.Ordinal);
        }

        bool isScopeFailure = exception is InvalidOperationException
            || exception.GetType().Name.Contains("Tenant", StringComparison.OrdinalIgnoreCase)
            || chain.Contains("tenant", StringComparison.OrdinalIgnoreCase)
            || chain.Contains("scope", StringComparison.OrdinalIgnoreCase)
            || chain.Contains("stale", StringComparison.OrdinalIgnoreCase);
        Assert.True(
            isScopeFailure,
            $"Expected a missing/stale tenant scope failure, got {exception.GetType().FullName}: {chain}");
    }

    private static string FlattenMessages(Exception exception)
    {
        var builder = new StringBuilder();
        Append(exception);
        return builder.ToString();

        void Append(Exception current)
        {
            builder.Append(current.GetType().FullName).Append(": ").Append(current.Message).Append('\n');
            if (current is AggregateException aggregate)
            {
                foreach (Exception inner in aggregate.InnerExceptions)
                {
                    Append(inner);
                }
            }
            else if (current.InnerException is not null)
            {
                Append(current.InnerException);
            }
        }
    }
}
