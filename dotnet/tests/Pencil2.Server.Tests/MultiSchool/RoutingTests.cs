using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Tenant routing against a live disposable PostgreSQL 19 server
/// (<c>PENCIL2_TEST_POSTGRES19_CS</c>, skipped unless required mode is on):
/// a real registry database behind <c>registry.routing</c> plus independent
/// migrated tenant databases. Offline validation tests run without a server.
/// </summary>
public sealed class RoutingTests : IClassFixture<RoutingFixture>
{
    private readonly RoutingFixture _fixture;

    public RoutingTests(RoutingFixture fixture)
    {
        _fixture = fixture;
    }

    private RoutingFixture Live =>
        _fixture.IsInitialized
            ? _fixture
            : throw new InvalidOperationException("The routing fixture did not initialize a live PostgreSQL server.");

    [Fact]
    public async Task ConstructorRejectsNullArguments()
    {
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(new Dictionary<string, string>());
        Assert.Throws<ArgumentNullException>(() => new TenantRouter(null!, resolver));

        await using NpgsqlDataSource registry = CreateOfflineRegistry();
        Assert.Throws<ArgumentNullException>(() => new TenantRouter(registry, null!));
    }

    [Fact]
    public async Task ResolveAsyncInvalidLoginCodeThrowsArgumentExceptionWithoutTouchingRegistryOrCredentials()
    {
        await using NpgsqlDataSource registry = CreateOfflineRegistry();
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(new Dictionary<string, string>());
        TenantRouter router = new TenantRouter(registry, resolver);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => router.ResolveAsync("not a valid code!"));
        Assert.Empty(resolver.Calls);
    }

    [Fact]
    public async Task ResolveAsyncEmptyTenantIdThrowsArgumentExceptionWithoutTouchingRegistryOrCredentials()
    {
        await using NpgsqlDataSource registry = CreateOfflineRegistry();
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(new Dictionary<string, string>());
        TenantRouter router = new TenantRouter(registry, resolver);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => router.ResolveAsync(Guid.Empty));
        Assert.Empty(resolver.Calls);
    }

    [Fact]
    public async Task ResolveAsyncCancelledTokenThrowsOperationCanceledWithoutResolvingCredentials()
    {
        await using NpgsqlDataSource registry = CreateOfflineRegistry();
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(new Dictionary<string, string>());
        TenantRouter router = new TenantRouter(registry, resolver);
        using CancellationTokenSource cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => router.ResolveAsync("DEMO-A", cancelled.Token));
        Assert.Empty(resolver.Calls);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task CachedSourceCanOpenAnotherPhysicalConnectionAfterFirstRequestIsCancelled()
    {
        var router = new TenantRouter(Live.RegistrySource!, new RecordingCredentialResolver(Live.CredentialConnectionStrings));
        using var firstRequest = new CancellationTokenSource();
        var first = await router.ResolveAsync("routing-a", firstRequest.Token);
        await using var source = first.DataSource;
        await using var held = await source.OpenConnectionAsync();
        await firstRequest.CancelAsync();

        var second = await router.ResolveAsync("routing-a");
        Assert.Same(source, second.DataSource);
        await using var another = await second.DataSource.OpenConnectionAsync();
        Assert.NotEqual(held.ProcessID, another.ProcessID);
        Assert.Equal(Live.TenantADatabaseName, another.Database);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ArchiveCheckViolationPreservesEarlierAndLaterTenantUpdates()
    {
        await using var registry = NpgsqlDataSource.Create(await Live.CreateDatabaseAsync());
        Guid first = Guid.NewGuid(), incompatible = Guid.NewGuid(), last = Guid.NewGuid();
        await using (var setup = registry.CreateCommand("""
            CREATE SCHEMA registry;
            CREATE TABLE registry.tenants (
                tenant_id uuid PRIMARY KEY, status text NOT NULL, updated_at_utc timestamptz,
                legacy boolean NOT NULL CHECK (NOT legacy OR status <> 'Archived'));
            INSERT INTO registry.tenants (tenant_id, status, legacy)
            VALUES (@first, 'Archiving', false), (@legacy, 'Archiving', true), (@last, 'Archiving', false);
            """))
        {
            setup.Parameters.AddWithValue("first", first);
            setup.Parameters.AddWithValue("legacy", incompatible);
            setup.Parameters.AddWithValue("last", last);
            await setup.ExecuteNonQueryAsync();
        }

        await DirectorLifecycleComposition.MarkTenantsArchivedAsync(
            registry, [first, incompatible, last, incompatible], DateTimeOffset.UtcNow, CancellationToken.None);
        await using var check = registry.CreateCommand(
            "SELECT count(*) FROM registry.tenants WHERE status = CASE WHEN legacy THEN 'Archiving' ELSE 'Archived' END");
        Assert.Equal(3L, await check.ExecuteScalarAsync());
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncKnownActiveLoginCodeReturnsVerifiedDestinationForThatTenantOnly()
    {
        RoutingFixture fixture = Live;
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings);
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);

        TenantDestination destination = await router.ResolveAsync("  routing-a  ");
        await using NpgsqlDataSource source = destination.DataSource;
        Assert.Same(source, destination.DataSource);

        Assert.Equal(fixture.TenantAId, destination.TenantId);
        Assert.Equal(RoutingFixture.ClusterId, destination.ClusterId);
        Assert.Equal(fixture.TenantADatabaseName, destination.DatabaseName);
        Assert.Equal(7L, destination.AccessGeneration);
        Assert.Equal(11L, destination.Revision);
        Assert.Equal(3L, destination.CredentialVersion);
        Assert.NotSame(fixture.RegistrySource, destination.DataSource);

        RecordingCredentialResolver.Call call = Assert.Single(resolver.Calls);
        Assert.Equal(RoutingFixture.ClusterId, call.ClusterId);
        Assert.Equal(RoutingFixture.CredentialA, call.CredentialRef);
        Assert.Equal(3L, call.CredentialVersion);

        await using NpgsqlConnection connection = destination.DataSource.CreateConnection();
        await connection.OpenAsync();
        Assert.Equal(fixture.TenantADatabaseName, connection.Database);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncKnownTenantIdReturnsVerifiedDestinationForThatTenantOnly()
    {
        RoutingFixture fixture = Live;
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings);
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);

        TenantDestination destination = await router.ResolveAsync(fixture.TenantBId);
        await using NpgsqlDataSource source = destination.DataSource;
        Assert.Same(source, destination.DataSource);

        Assert.Equal(fixture.TenantBId, destination.TenantId);
        Assert.Equal(fixture.TenantBDatabaseName, destination.DatabaseName);
        RecordingCredentialResolver.Call call = Assert.Single(resolver.Calls);
        Assert.Equal(RoutingFixture.CredentialB, call.CredentialRef);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncUnknownLoginCodeThrowsNotFoundWithoutResolvingCredentials()
    {
        RoutingFixture fixture = Live;
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings);
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);

        TenantNotFoundException exception = await Assert.ThrowsAsync<TenantNotFoundException>(
            () => router.ResolveAsync("routing-unknown"));

        Assert.Equal("ROUTING-UNKNOWN", exception.LoginCode);
        Assert.Empty(resolver.Calls);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncUnknownTenantIdThrowsNotFoundWithoutResolvingCredentials()
    {
        RoutingFixture fixture = Live;
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings);
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);
        Guid unknownTenantId = Guid.NewGuid();

        TenantNotFoundException exception = await Assert.ThrowsAsync<TenantNotFoundException>(
            () => router.ResolveAsync(unknownTenantId));

        Assert.Equal(unknownTenantId, exception.TenantId);
        Assert.Empty(resolver.Calls);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncNonActiveTenantThrowsNotActiveWithoutResolvingCredentials()
    {
        RoutingFixture fixture = Live;
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings);
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);

        (string LoginCode, string Status)[] cases =
        [
            ("ROUTING-SUSPENDED", "Suspended"),
            ("ROUTING-MAINTENANCE", "Maintenance"),
            ("ROUTING-PROVISIONING", "Provisioning"),
            ("ROUTING-AWAITINGACTIVATION", "AwaitingActivation"),
            ("ROUTING-ARCHIVED", "Archived"),
        ];
        foreach ((string loginCode, string status) in cases)
        {
            TenantNotActiveException exception = await Assert.ThrowsAsync<TenantNotActiveException>(
                () => router.ResolveAsync(loginCode));

            Assert.Equal(status, exception.Status);
            Assert.NotEqual(Guid.Empty, exception.TenantId);
        }

        Assert.Empty(resolver.Calls);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncCredentialPointingAtWrongDatabaseThrowsVerificationWithoutLeakingSecrets()
    {
        RoutingFixture fixture = Live;
        Dictionary<string, string> wrongConnections = new Dictionary<string, string>(fixture.CredentialConnectionStrings)
        {
            [RoutingFixture.CredentialA] = fixture.TenantBConnectionString,
        };
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(wrongConnections);
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);

        TenantDestinationVerificationException exception =
            await Assert.ThrowsAsync<TenantDestinationVerificationException>(
                () => router.ResolveAsync("ROUTING-A"));

        Assert.Equal(fixture.TenantAId, exception.TenantId);
        Assert.Equal(503, exception.StatusCode);
        AssertMessageDoesNotLeak(exception, fixture.TenantBConnectionString, RoutingFixture.CredentialA);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncWrongTenantIdentityInSchoolDatabaseThrowsVerification()
    {
        RoutingFixture fixture = Live;
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings);
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);

        TenantDestinationVerificationException exception =
            await Assert.ThrowsAsync<TenantDestinationVerificationException>(
                () => router.ResolveAsync("ROUTING-WRONGID"));

        Assert.Equal(fixture.WrongIdentityTenantId, exception.TenantId);
        Assert.Equal(503, exception.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncMissingTenantIdentityInSchoolDatabaseThrowsVerification()
    {
        RoutingFixture fixture = Live;
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings);
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);

        TenantDestinationVerificationException exception =
            await Assert.ThrowsAsync<TenantDestinationVerificationException>(
                () => router.ResolveAsync("ROUTING-NOID"));

        Assert.Equal(fixture.MissingIdentityTenantId, exception.TenantId);
        Assert.Equal(503, exception.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncIncompleteMigrationHistoryThrowsVerification()
    {
        RoutingFixture fixture = Live;
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings);
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);

        TenantDestinationVerificationException exception =
            await Assert.ThrowsAsync<TenantDestinationVerificationException>(
                () => router.ResolveAsync("ROUTING-BADHIST"));

        Assert.Equal(fixture.BadHistoryTenantId, exception.TenantId);
        Assert.Equal(503, exception.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncUnknownExtraMigrationInHistoryThrowsVerification()
    {
        RoutingFixture fixture = Live;
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings);
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);
        const string bogusMigrationId = "99990101000000_RoutingTestBogus";

        await using NpgsqlConnection tenantConnection = new NpgsqlConnection(fixture.TenantAConnectionString);
        await tenantConnection.OpenAsync();
        try
        {
            await using (NpgsqlCommand insert = tenantConnection.CreateCommand())
            {
                insert.CommandText =
                    "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES (@migration_id, '10.0.0');";
                insert.Parameters.Add(new NpgsqlParameter("migration_id", NpgsqlDbType.Text) { Value = bogusMigrationId });
                await insert.ExecuteNonQueryAsync();
            }

            TenantDestinationVerificationException exception =
                await Assert.ThrowsAsync<TenantDestinationVerificationException>(
                    () => router.ResolveAsync("ROUTING-A"));
            Assert.Equal(503, exception.StatusCode);
        }
        finally
        {
            await using NpgsqlCommand delete = tenantConnection.CreateCommand();
            delete.CommandText = "DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = @migration_id;";
            delete.Parameters.Add(new NpgsqlParameter("migration_id", NpgsqlDbType.Text) { Value = bogusMigrationId });
            await delete.ExecuteNonQueryAsync();
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncRegistryDatabaseUnavailableThrows503WithoutLeakingSecrets()
    {
        RoutingFixture fixture = Live;
        NpgsqlConnectionStringBuilder unavailable =
            new NpgsqlConnectionStringBuilder(fixture.RegistryConnectionString)
            {
                Database = "pencil2_phase2_" + Guid.NewGuid().ToString("N"),
                Pooling = false,
            };
        await using NpgsqlDataSource unavailableRegistry = NpgsqlDataSource.Create(unavailable.ConnectionString);
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings);
        TenantRouter router = new TenantRouter(unavailableRegistry, resolver);

        TenantRegistryUnavailableException exception =
            await Assert.ThrowsAsync<TenantRegistryUnavailableException>(
                () => router.ResolveAsync("ROUTING-A"));

        Assert.Equal(503, exception.StatusCode);
        Assert.Equal(503, TenantRegistryUnavailableException.HttpStatusCode);
        Assert.Empty(resolver.Calls);
        AssertMessageDoesNotLeak(exception, fixture.RegistryConnectionString);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncCredentialResolverFailureThrows503WithoutLeakingResolverMessage()
    {
        RoutingFixture fixture = Live;
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings)
        {
            Failure = new InvalidOperationException("sentinel-credential-secret-value"),
        };
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);

        TenantCredentialResolutionException exception =
            await Assert.ThrowsAsync<TenantCredentialResolutionException>(
                () => router.ResolveAsync("ROUTING-A"));

        Assert.Equal(503, exception.StatusCode);
        Assert.Equal(fixture.TenantAId, exception.TenantId);
        Assert.DoesNotContain("sentinel-credential-secret-value", exception.ToString(), StringComparison.Ordinal);
        Assert.Null(exception.InnerException);
        Assert.Single(resolver.Calls);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncCredentialCancellationDoesNotExposeResolverDetails()
    {
        using var cancellation = new CancellationTokenSource();
        var resolver = new CancellingResolver(cancellation);
        var router = new TenantRouter(Live.RegistrySource!, resolver);
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => router.ResolveAsync("ROUTING-A", cancellation.Token));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.DoesNotContain("synthetic-cancellation-detail", exception.ToString(), StringComparison.Ordinal);
        Assert.Null(exception.InnerException);
    }

    private sealed class CancellingResolver(CancellationTokenSource cancellation) : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            cancellation.Cancel();
            throw new OperationCanceledException("synthetic-cancellation-detail", ct);
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncLiveRegistryChangeIsObservedByNextResolve()
    {
        RoutingFixture fixture = Live;
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings);
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);

        TenantDestination first = await router.ResolveAsync("ROUTING-CACHE");
        // Wave-8: the router owns the shared source; callers must not dispose it.
        Assert.True(first.IsSharedSource);
        Assert.Equal(1L, first.AccessGeneration);
        Assert.Equal(1L, first.Revision);

        await using NpgsqlConnection registryConnection = new NpgsqlConnection(fixture.RegistryConnectionString);
        await registryConnection.OpenAsync();
        await using (NpgsqlCommand update = registryConnection.CreateCommand())
        {
            update.CommandText =
                "UPDATE registry.tenants SET access_generation = 2 WHERE login_code_normalized = 'ROUTING-CACHE';";
            Assert.Equal(1, await update.ExecuteNonQueryAsync());
        }

        TenantDestination second = await router.ResolveAsync("ROUTING-CACHE");
        Assert.True(second.IsSharedSource);
        Assert.NotSame(first.DataSource, second.DataSource);

        Assert.Equal(2L, second.AccessGeneration);
        Assert.Equal(2L, second.Revision);
        Assert.Equal(2, resolver.Calls.Length);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ResolveAsyncConcurrentResolvesShareOneVerifiedSourcePerTenant()
    {
        RoutingFixture fixture = Live;
        RecordingCredentialResolver resolver = new RecordingCredentialResolver(fixture.CredentialConnectionStrings);
        TenantRouter router = new TenantRouter(fixture.RegistrySource!, resolver);

        string[] inputs =
        [
            "ROUTING-A", "routing-a", " Routing-A ", "ROUTING-B", "routing-b", " Routing-B ",
        ];
        TenantDestination[] destinations = await Task.WhenAll(inputs.Select(input => router.ResolveAsync(input)));
        try
        {
            Assert.Equal(fixture.TenantAId, destinations[0].TenantId);
            Assert.Equal(fixture.TenantAId, destinations[1].TenantId);
            Assert.Equal(fixture.TenantAId, destinations[2].TenantId);
            Assert.Equal(fixture.TenantBId, destinations[3].TenantId);
            Assert.Equal(fixture.TenantBId, destinations[4].TenantId);
            Assert.Equal(fixture.TenantBId, destinations[5].TenantId);
            // Wave-8 O06 design: one pooled, verified source per tenant route
            // fingerprint, shared by concurrent resolves (callers never dispose
            // it); the two tenants never share a source.
            Assert.All(destinations, d => Assert.True(d.IsSharedSource));
            Assert.Same(destinations[0].DataSource, destinations[1].DataSource);
            Assert.Same(destinations[0].DataSource, destinations[2].DataSource);
            Assert.Same(destinations[3].DataSource, destinations[4].DataSource);
            Assert.Same(destinations[3].DataSource, destinations[5].DataSource);
            Assert.NotSame(destinations[0].DataSource, destinations[3].DataSource);
            Assert.Equal(
                2,
                new HashSet<NpgsqlDataSource>(destinations.Select(d => d.DataSource)).Count);
        }
        finally
        {
            // Test teardown only: release each distinct pooled source once.
            foreach (NpgsqlDataSource source in destinations.Select(d => d.DataSource).Distinct())
            {
                await source.DisposeAsync();
            }
        }
    }

    private static NpgsqlDataSource CreateOfflineRegistry() =>
        NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=1;Database=pencil2_offline_routing;Username=routing;Password=routing-offline;Timeout=1");

    private static void AssertMessageDoesNotLeak(Exception exception, params string?[] secrets)
    {
        foreach (string? secret in secrets)
        {
            if (!string.IsNullOrWhiteSpace(secret))
            {
                Assert.DoesNotContain(secret, exception.ToString(), StringComparison.Ordinal);
                string? password = secret.Contains('=') ? new NpgsqlConnectionStringBuilder(secret).Password : null;
                if (!string.IsNullOrWhiteSpace(password))
                {
                    Assert.DoesNotContain(password, exception.ToString(), StringComparison.Ordinal);
                }
            }
        }
    }

    private sealed class RecordingCredentialResolver : ITenantCredentialResolver
    {
        private readonly IReadOnlyDictionary<string, string> _connectionStrings;
        private readonly ConcurrentQueue<Call> _calls = new ConcurrentQueue<Call>();

        public RecordingCredentialResolver(IReadOnlyDictionary<string, string> connectionStrings)
        {
            _connectionStrings = connectionStrings;
        }

        public sealed record Call(string ClusterId, string CredentialRef, long CredentialVersion);

        public Exception? Failure { get; init; }

        public Call[] Calls => _calls.ToArray();

        public Task<string> ResolveAsync(
            string clusterId,
            string credentialRef,
            long credentialVersion,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            _calls.Enqueue(new Call(clusterId, credentialRef, credentialVersion));
            if (Failure is not null)
            {
                return Task.FromException<string>(Failure);
            }

            return _connectionStrings.TryGetValue(credentialRef, out string? connectionString)
                ? Task.FromResult(connectionString)
                : Task.FromException<string>(
                    new InvalidOperationException("Unknown credential reference in the test resolver."));
        }
    }
}

/// <summary>
/// Disposable live fixture: one registry database (real
/// <see cref="RegistrySchema"/>) and six migrated tenant databases, each
/// registered under a <c>pencil2_phase2_</c> name so the shared test admin
/// helpers own creation, collation checks and forced cleanup. All rows are
/// synthetic.
/// </summary>
public sealed class RoutingFixture : IAsyncLifetime, IDisposable
{
    public const string ConnectionStringVariable = Phase2PostgreSqlAcceptanceFixture.ConnectionStringVariable;
    public const string ClusterId = "routing-test-cluster";
    public const string CredentialA = "routing-cred-a";
    public const string CredentialB = "routing-cred-b";

    private const string CredentialWrongIdentity = "routing-cred-wrong";
    private const string CredentialMissingIdentity = "routing-cred-missing";
    private const string CredentialBadHistory = "routing-cred-badhist";
    private const string CredentialCache = "routing-cred-cache";

    private readonly List<string> _databaseNames = new List<string>();
    private string? _adminConnectionString;
    private int _disposed;

    public bool IsInitialized => RegistrySource is not null;

    public string? RegistryConnectionString { get; private set; }

    public NpgsqlDataSource? RegistrySource { get; private set; }

    public IReadOnlyDictionary<string, string> CredentialConnectionStrings { get; private set; } =
        new Dictionary<string, string>();

    public Guid TenantAId { get; } = Guid.NewGuid();

    public Guid TenantBId { get; } = Guid.NewGuid();

    public Guid WrongIdentityTenantId { get; } = Guid.NewGuid();

    public Guid MissingIdentityTenantId { get; } = Guid.NewGuid();

    public Guid BadHistoryTenantId { get; } = Guid.NewGuid();

    public string TenantAConnectionString { get; private set; } = string.Empty;

    public string TenantADatabaseName { get; private set; } = string.Empty;

    public string TenantBConnectionString { get; private set; } = string.Empty;

    public string TenantBDatabaseName { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        string? selected = MultiSchoolFixture.ResolveBaseConnectionString(
            Environment.GetEnvironmentVariable(ConnectionStringVariable),
            Environment.GetEnvironmentVariable(MultiSchoolFixture.PostgresConnectionStringVariable),
            MultiSchoolFixture.IsRequiredMode);
        if (selected is null)
        {
            return;
        }

        if (!MultiSchoolFixture.IsLoopbackConnectionString(selected))
        {
            throw new InvalidOperationException(
                "Routing tests refuse non-loopback PostgreSQL hosts: point the test connection " +
                "string at a disposable synthetic PostgreSQL 19 server reachable only via a loopback host.");
        }

        _adminConnectionString = selected;
        try
        {
            RegistryConnectionString = await CreateDatabaseAsync().ConfigureAwait(false);
            await using (NpgsqlConnection registryConnection = new NpgsqlConnection(RegistryConnectionString))
            {
                await registryConnection.OpenAsync().ConfigureAwait(false);
                await RegistrySchema.MigrateAsync(registryConnection).ConfigureAwait(false);
            }

            RegistrySource = NpgsqlDataSource.Create(RegistryConnectionString);

            (TenantAConnectionString, TenantADatabaseName) =
                await ProvisionTenantDatabaseAsync(TenantAId).ConfigureAwait(false);
            (TenantBConnectionString, TenantBDatabaseName) =
                await ProvisionTenantDatabaseAsync(TenantBId).ConfigureAwait(false);
            (string wrongConnectionString, string wrongDatabaseName) =
                await ProvisionTenantDatabaseAsync(Guid.NewGuid()).ConfigureAwait(false);
            (string missingConnectionString, string missingDatabaseName) =
                await ProvisionTenantDatabaseAsync(identityTenantId: null).ConfigureAwait(false);
            (string badHistoryConnectionString, string badHistoryDatabaseName) =
                await ProvisionTenantDatabaseAsync(BadHistoryTenantId).ConfigureAwait(false);
            await RemoveLatestMigrationAsync(badHistoryConnectionString).ConfigureAwait(false);
            Guid cacheId = Guid.NewGuid();
            var (cacheConnectionString, cacheDatabaseName) = await ProvisionTenantDatabaseAsync(cacheId).ConfigureAwait(false);

            await SeedTenantRowAsync(
                TenantAId, "ROUTING-A", ClusterId, TenantADatabaseName, CredentialA,
                credentialVersion: 3, revision: 11, accessGeneration: 7, status: "Active").ConfigureAwait(false);
            await SeedTenantRowAsync(
                TenantBId, "ROUTING-B", ClusterId, TenantBDatabaseName, CredentialB,
                credentialVersion: 5, revision: 13, accessGeneration: 9, status: "Active").ConfigureAwait(false);
            await SeedTenantRowAsync(
                WrongIdentityTenantId, "ROUTING-WRONGID", ClusterId, wrongDatabaseName, CredentialWrongIdentity,
                credentialVersion: 1, revision: 1, accessGeneration: 1, status: "Active").ConfigureAwait(false);
            await SeedTenantRowAsync(
                MissingIdentityTenantId, "ROUTING-NOID", ClusterId, missingDatabaseName, CredentialMissingIdentity,
                credentialVersion: 1, revision: 1, accessGeneration: 1, status: "Active").ConfigureAwait(false);
            await SeedTenantRowAsync(
                BadHistoryTenantId, "ROUTING-BADHIST", ClusterId, badHistoryDatabaseName, CredentialBadHistory,
                credentialVersion: 1, revision: 1, accessGeneration: 1, status: "Active").ConfigureAwait(false);
            await SeedTenantRowAsync(
                cacheId, "ROUTING-CACHE", "routing-test-cluster-cache", cacheDatabaseName, CredentialCache,
                credentialVersion: 2, revision: 1, accessGeneration: 1, status: "Active").ConfigureAwait(false);

            (string LoginCode, string Status)[] inactiveRows =
            [
                ("ROUTING-SUSPENDED", "Suspended"),
                ("ROUTING-MAINTENANCE", "Maintenance"),
                ("ROUTING-PROVISIONING", "Provisioning"),
                ("ROUTING-AWAITINGACTIVATION", "AwaitingActivation"),
                ("ROUTING-ARCHIVED", "Archived"),
            ];
            foreach ((string loginCode, string status) in inactiveRows)
            {
                await SeedTenantRowAsync(
                    Guid.NewGuid(),
                    loginCode,
                    ClusterId + "-" + loginCode,
                    "pencil2_phase2_unused_" + loginCode.ToLowerInvariant(),
                    CredentialA,
                    credentialVersion: 1,
                    revision: 1,
                    accessGeneration: 1,
                    status: status).ConfigureAwait(false);
            }

            CredentialConnectionStrings = new Dictionary<string, string>
            {
                [CredentialA] = TenantAConnectionString,
                [CredentialB] = TenantBConnectionString,
                [CredentialWrongIdentity] = wrongConnectionString,
                [CredentialMissingIdentity] = missingConnectionString,
                [CredentialBadHistory] = badHistoryConnectionString,
                [CredentialCache] = cacheConnectionString,
            };
        }
        catch (Exception)
        {
            try
            {
                await DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Keep the original provisioning failure when cleanup also fails.
            }

            throw;
        }
    }

    public async Task SeedTenantRowAsync(
        Guid tenantId,
        string loginCodeNormalized,
        string clusterId,
        string databaseName,
        string credentialRef,
        long credentialVersion,
        long revision,
        long accessGeneration,
        string status)
    {
        await using NpgsqlConnection connection = new NpgsqlConnection(
            RegistryConnectionString ?? throw new InvalidOperationException("The routing fixture did not initialize."));
        await connection.OpenAsync().ConfigureAwait(false);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO registry.tenants (
                tenant_id, login_code_normalized, tenant_kind, display_name, status,
                cluster_id, database_name, credential_ref, credential_version,
                revision, access_generation)
            VALUES (
                @tenant_id, @login_code_normalized, 'Demo', @display_name, @status,
                @cluster_id, @database_name, @credential_ref, @credential_version,
                @revision, @access_generation);
            """;
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        command.Parameters.Add(new NpgsqlParameter("login_code_normalized", NpgsqlDbType.Text) { Value = loginCodeNormalized });
        command.Parameters.Add(new NpgsqlParameter("display_name", NpgsqlDbType.Text) { Value = loginCodeNormalized });
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = status });
        command.Parameters.Add(new NpgsqlParameter("cluster_id", NpgsqlDbType.Text) { Value = clusterId });
        command.Parameters.Add(new NpgsqlParameter("database_name", NpgsqlDbType.Text) { Value = databaseName });
        command.Parameters.Add(new NpgsqlParameter("credential_ref", NpgsqlDbType.Text) { Value = credentialRef });
        command.Parameters.Add(new NpgsqlParameter("credential_version", NpgsqlDbType.Bigint) { Value = credentialVersion });
        command.Parameters.Add(new NpgsqlParameter("revision", NpgsqlDbType.Bigint) { Value = revision });
        command.Parameters.Add(new NpgsqlParameter("access_generation", NpgsqlDbType.Bigint) { Value = accessGeneration });
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        DisposeAsync().GetAwaiter().GetResult();
    }

    public async Task DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        if (RegistrySource is not null)
        {
            await RegistrySource.DisposeAsync().ConfigureAwait(false);
            RegistrySource = null;
        }

        if (_adminConnectionString is not null)
        {
            List<Exception> failures = [];
            foreach (string databaseName in _databaseNames)
            {
                try
                {
                    await Phase2NpgsqlAdmin.DropDisposableDatabaseAsync(_adminConnectionString, databaseName)
                        .ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    failures.Add(error);
                }
            }
            if (failures.Count > 0)
            {
                throw new AggregateException("Routing fixture cleanup failed.", failures);
            }
        }
    }

    internal async Task<string> CreateDatabaseAsync()
    {
        string databaseName = "pencil2_phase2_" + Guid.NewGuid().ToString("N");
        string connectionString = await Phase2NpgsqlAdmin.CreateDisposableDatabaseAsync(
            _adminConnectionString!, databaseName).ConfigureAwait(false);
        _databaseNames.Add(databaseName);
        await Phase2NpgsqlAdmin.RequireDeterministicCollationAsync(connectionString).ConfigureAwait(false);
        return connectionString;
    }

    private async Task<(string ConnectionString, string DatabaseName)> ProvisionTenantDatabaseAsync(Guid? identityTenantId)
    {
        string databaseName = "pencil2_phase2_" + Guid.NewGuid().ToString("N");
        string connectionString = await Phase2NpgsqlAdmin.CreateDisposableDatabaseAsync(
            _adminConnectionString!, databaseName).ConfigureAwait(false);
        _databaseNames.Add(databaseName);
        await Phase2NpgsqlAdmin.RequireDeterministicCollationAsync(connectionString).ConfigureAwait(false);

        Pencil2DbContextFactory factory = Pencil2DbContextFactory.CreatePostgreSql(connectionString);
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.MigrateAsync().ConfigureAwait(false);

        if (identityTenantId.HasValue)
        {
            await using NpgsqlConnection connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync().ConfigureAwait(false);
            await using NpgsqlCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO school_identity.identity (tenant_id) VALUES (@tenant_id);";
            command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid)
            {
                Value = identityTenantId.Value,
            });
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        return (connectionString, databaseName);
    }

    private static async Task RemoveLatestMigrationAsync(string connectionString)
    {
        await using NpgsqlConnection connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using NpgsqlCommand latestCommand = connection.CreateCommand();
        latestCommand.CommandText =
            "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\" DESC LIMIT 1;";
        string latestMigrationId = (string)(await latestCommand.ExecuteScalarAsync().ConfigureAwait(false))!;
        await using NpgsqlCommand deleteCommand = connection.CreateCommand();
        deleteCommand.CommandText = "DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = @migration_id;";
        deleteCommand.Parameters.Add(new NpgsqlParameter("migration_id", NpgsqlDbType.Text)
        {
            Value = latestMigrationId,
        });
        await deleteCommand.ExecuteNonQueryAsync().ConfigureAwait(false);
    }
}
