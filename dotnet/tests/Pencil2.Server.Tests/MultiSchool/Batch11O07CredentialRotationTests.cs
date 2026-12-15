using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 11 / O07 (spec §3.5 steps 3-5, §3.6 O07): rotating school B's
/// credential or moving its destination must fence every previously issued
/// route, physically revoke B's stored sessions inside B's own database,
/// serve B only from the newly verified destination, and leave school A
/// untouched. Rotation is modelled the way the operator tool performs it:
/// the secret of B's dedicated runtime role is replaced, the credential
/// resolver is repointed at the new secret version, and
/// <c>registry.tenants.credential_version</c> is raised — the registry
/// trigger then raises the access generation. All data is synthetic.
/// </summary>
public sealed class Batch11O07CredentialRotationTests
{
    private const string ClusterId = "synthetic-o07";
    private const string MovedClusterId = "synthetic-o07-moved";
    private const string CodeA = "DEMO-A";
    private const string CodeB = "DEMO-B";
    private const string RefA = "ref-a";
    private const string RefB = "ref-b";

    [PostgreSql19Fact]
    public async Task O07CredentialRotationRejectsOldPasswordAndSession()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        var credentials = new O07Credentials();
        credentials.Set(ClusterId, RefA, 1, db.SchoolA);
        credentials.Set(ClusterId, RefB, 1, db.SchoolB);
        await using WebApplication host = CreateHost(db.RegistryReader, credentials);
        await host.StartAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, RefA, ClusterId);
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, RefB, ClusterId);

        TenantOperations operations = host.Services.GetRequiredService<TenantOperations>();
        IOpaqueSessionStore sessions = host.Services.GetRequiredService<IOpaqueSessionStore>();
        TenantRouter router = host.Services.GetRequiredService<TenantRouter>();

        string sessionA = await IssueSessionAsync(operations, sessions, CodeA);
        string sessionB = await IssueSessionAsync(operations, sessions, CodeB);
        Assert.True(await SessionValidAsync(operations, sessions, CodeA, sessionA));
        Assert.True(await SessionValidAsync(operations, sessions, CodeB, sessionB));

        TenantDestination? oldRoute = null;
        TenantDestination? newRoute = null;
        try
        {
            oldRoute = await router.ResolveAsync(CodeB);
            Assert.Equal(1L, oldRoute.CredentialVersion);
            Assert.Equal(1L, oldRoute.AccessGeneration);

            // Rotate B's secret: replace the runtime role password, repoint
            // the resolver at version 2, then raise the registry version.
            // The registry trigger raises the access generation with it.
            var schoolBBuilder = new NpgsqlConnectionStringBuilder(db.SchoolB);
            string roleB = schoolBBuilder.Username!;
            const string newPassword = "O07RotatedBeta!9271";
            await ExecuteAsync(db.RegistryAdmin,
                $"ALTER ROLE {QuoteIdentifier(roleB)} PASSWORD '{newPassword}';");
            string rotatedConnectionString =
                new NpgsqlConnectionStringBuilder(db.SchoolB) { Password = newPassword }.ConnectionString;
            credentials.Set(ClusterId, RefB, 2, rotatedConnectionString);
            await ExecuteAsync(db.RegistryAdmin,
                "UPDATE registry.tenants SET credential_version = 2 WHERE tenant_id = @tenant_id;",
                command => command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid)
                {
                    Value = db.IdB,
                }));

            // The old secret no longer authenticates against PostgreSQL.
            PostgresException rejected = await Assert.ThrowsAsync<PostgresException>(async () =>
            {
                await using var oldConnection = new NpgsqlConnection(db.SchoolB);
                await oldConnection.OpenAsync();
            });
            Assert.Equal("28P01", rejected.SqlState);

            newRoute = await router.ResolveAsync(CodeB);
            Assert.Equal(2L, newRoute.CredentialVersion);
            Assert.Equal(2L, newRoute.AccessGeneration);
            Assert.Equal(oldRoute.DatabaseName, newRoute.DatabaseName);
            Assert.NotSame(oldRoute.DataSource, newRoute.DataSource);

            // The pre-rotation session is rejected and its stored row was
            // physically revoked from B's database by the rotation fence.
            Assert.False(await SessionValidAsync(operations, sessions, CodeB, sessionB));
            Assert.Equal(0L, await ScalarAsync(db.AdminB, "SELECT count(*) FROM server_sessions;"));

            // A fresh login under the new secret works and is stored.
            string freshSessionB = await IssueSessionAsync(operations, sessions, CodeB);
            Assert.True(await SessionValidAsync(operations, sessions, CodeB, freshSessionB));
            Assert.Equal(1L, await ScalarAsync(db.AdminB, "SELECT count(*) FROM server_sessions;"));

            // The source issued before rotation is fenced/disposed.
            await AssertSourceFencedAsync(oldRoute.DataSource);

            // School A is completely unaffected.
            TenantDestination routeA = await router.ResolveAsync(CodeA);
            try
            {
                Assert.Equal(1L, routeA.CredentialVersion);
                Assert.Equal(1L, routeA.AccessGeneration);
            }
            finally
            {
                await DisposeRouteQuietlyAsync(routeA);
            }

            Assert.True(await SessionValidAsync(operations, sessions, CodeA, sessionA));
            Assert.Equal(1L, await ScalarAsync(db.AdminA, "SELECT count(*) FROM server_sessions;"));
        }
        finally
        {
            if (oldRoute is not null)
            {
                await DisposeRouteQuietlyAsync(oldRoute);
            }

            if (newRoute is not null)
            {
                await DisposeRouteQuietlyAsync(newRoute);
            }
        }
    }

    [PostgreSql19Fact]
    public async Task O07AccessGenerationRaiseRevokesOnlyThatSchoolsSessions()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        var credentials = new O07Credentials();
        credentials.Set(ClusterId, RefA, 1, db.SchoolA);
        credentials.Set(ClusterId, RefB, 1, db.SchoolB);
        await using WebApplication host = CreateHost(db.RegistryReader, credentials);
        await host.StartAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, RefA, ClusterId);
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, RefB, ClusterId);

        TenantOperations operations = host.Services.GetRequiredService<TenantOperations>();
        IOpaqueSessionStore sessions = host.Services.GetRequiredService<IOpaqueSessionStore>();
        TenantRouter router = host.Services.GetRequiredService<TenantRouter>();

        string sessionA = await IssueSessionAsync(operations, sessions, CodeA);
        string sessionB = await IssueSessionAsync(operations, sessions, CodeB);
        Assert.True(await SessionValidAsync(operations, sessions, CodeA, sessionA));
        Assert.True(await SessionValidAsync(operations, sessions, CodeB, sessionB));

        // Raise only B's access generation (suspension/restore style bump);
        // the credential itself is unchanged.
        await ExecuteAsync(db.RegistryAdmin,
            "UPDATE registry.tenants SET access_generation = access_generation + 1 WHERE tenant_id = @tenant_id;",
            command => command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid)
            {
                Value = db.IdB,
            }));

        TenantDestination? routeB = null;
        try
        {
            routeB = await router.ResolveAsync(CodeB);
            Assert.Equal(1L, routeB.CredentialVersion);
            Assert.Equal(2L, routeB.AccessGeneration);

            Assert.False(await SessionValidAsync(operations, sessions, CodeB, sessionB));
            Assert.Equal(0L, await ScalarAsync(db.AdminB, "SELECT count(*) FROM server_sessions;"));

            string freshSessionB = await IssueSessionAsync(operations, sessions, CodeB);
            Assert.True(await SessionValidAsync(operations, sessions, CodeB, freshSessionB));
        }
        finally
        {
            if (routeB is not null)
            {
                await DisposeRouteQuietlyAsync(routeB);
            }
        }

        Assert.True(await SessionValidAsync(operations, sessions, CodeA, sessionA));
        Assert.Equal(1L, await ScalarAsync(db.AdminA, "SELECT count(*) FROM server_sessions;"));
    }

    [PostgreSql19Fact]
    public async Task O07DestinationMoveServesOnlyNewDatabase()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        var credentials = new O07Credentials();
        credentials.Set(ClusterId, RefA, 1, db.SchoolA);
        credentials.Set(ClusterId, RefB, 1, db.SchoolB);
        await using WebApplication host = CreateHost(db.RegistryReader, credentials);
        await host.StartAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, RefA, ClusterId);
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, RefB, ClusterId);

        TenantOperations operations = host.Services.GetRequiredService<TenantOperations>();
        IOpaqueSessionStore sessions = host.Services.GetRequiredService<IOpaqueSessionStore>();
        TenantRouter router = host.Services.GetRequiredService<TenantRouter>();

        string sessionA = await IssueSessionAsync(operations, sessions, CodeA);
        string sessionB = await IssueSessionAsync(operations, sessions, CodeB);
        Assert.True(await SessionValidAsync(operations, sessions, CodeB, sessionB));

        string movedDatabaseName = "pencil2_o07b_" + Guid.NewGuid().ToString("N");
        string maintenanceConnectionString =
            new NpgsqlConnectionStringBuilder(db.RegistryAdmin) { Database = "postgres" }.ConnectionString;
        string movedAdminConnectionString =
            new NpgsqlConnectionStringBuilder(db.RegistryAdmin) { Database = movedDatabaseName }.ConnectionString;
        bool movedCreated = false;
        TenantDestination? oldRoute = null;
        TenantDestination? newRoute = null;
        try
        {
            oldRoute = await router.ResolveAsync(CodeB);

            // Provision the move target: a migrated database carrying B's
            // school identity (a restored/migrated copy), reachable only by
            // B's runtime role, plus a stale pre-move session row.
            await ExecuteAsync(maintenanceConnectionString,
                $"CREATE DATABASE {QuoteIdentifier(movedDatabaseName)} WITH ENCODING = 'UTF8' LC_COLLATE = 'C' LC_CTYPE = 'C' TEMPLATE = template0;");
            movedCreated = true;

            Pencil2DbContextFactory factory = Pencil2DbContextFactory.CreatePostgreSql(movedAdminConnectionString);
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
            }

            await ExecuteAsync(movedAdminConnectionString,
                "INSERT INTO school_identity.identity (tenant_id) VALUES (@tenant_id);",
                command => command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid)
                {
                    Value = db.IdB,
                }));

            string roleB = new NpgsqlConnectionStringBuilder(db.SchoolB).Username!;
            string quotedRole = QuoteIdentifier(roleB);
            await ExecuteAsync(maintenanceConnectionString,
                $"GRANT CONNECT ON DATABASE {QuoteIdentifier(movedDatabaseName)} TO {quotedRole};");
            await ExecuteAsync(movedAdminConnectionString, $"""
                REVOKE ALL ON SCHEMA public FROM PUBLIC;
                GRANT USAGE ON SCHEMA public TO {quotedRole};
                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {quotedRole};
                GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {quotedRole};
                REVOKE INSERT, UPDATE, DELETE ON public."__EFMigrationsHistory" FROM {quotedRole};
                GRANT SELECT ON public."__EFMigrationsHistory" TO {quotedRole};
                REVOKE ALL ON SCHEMA school_identity FROM PUBLIC;
                GRANT USAGE ON SCHEMA school_identity TO {quotedRole};
                REVOKE ALL ON school_identity.identity FROM PUBLIC;
                GRANT SELECT ON school_identity.identity TO {quotedRole};
                """);
            await ExecuteAsync(movedAdminConnectionString, """
                INSERT INTO server_sessions(token_hash, user_id, user_name, role, allowed_cycles_json,
                    login_generation, created_at_utc, absolute_expires_at_utc, sliding_expires_at_utc)
                VALUES ('o07-moved-stale-session', 1, 'directeur', 'directeur', '[]', 1,
                    '2026-12-13T10:00:00.000Z', '2026-12-14T10:00:00.000Z', '2026-12-13T11:00:00.000Z');
                """);

            string movedRuntimeConnectionString =
                new NpgsqlConnectionStringBuilder(db.SchoolB) { Database = movedDatabaseName }.ConnectionString;
            credentials.Set(MovedClusterId, RefB, 1, movedRuntimeConnectionString);

            // Operator move: new cluster/database; the registry trigger
            // raises the access generation with the switch.
            await ExecuteAsync(db.RegistryAdmin,
                "UPDATE registry.tenants SET cluster_id = @cluster_id, database_name = @database_name WHERE tenant_id = @tenant_id;",
                command =>
                {
                    command.Parameters.Add(new NpgsqlParameter("cluster_id", NpgsqlDbType.Text)
                    {
                        Value = MovedClusterId,
                    });
                    command.Parameters.Add(new NpgsqlParameter("database_name", NpgsqlDbType.Text)
                    {
                        Value = movedDatabaseName,
                    });
                    command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid)
                    {
                        Value = db.IdB,
                    });
                });

            newRoute = await router.ResolveAsync(CodeB);
            Assert.Equal(MovedClusterId, newRoute.ClusterId);
            Assert.Equal(movedDatabaseName, newRoute.DatabaseName);
            Assert.Equal(2L, newRoute.AccessGeneration);
            Assert.NotEqual(oldRoute.DatabaseName, newRoute.DatabaseName);

            // Every resolve after the move serves only the new database, and
            // the stale session restored into it was physically revoked.
            Assert.Equal(0L, await ScalarAsync(movedAdminConnectionString,
                "SELECT count(*) FROM server_sessions;"));
            Assert.False(await SessionValidAsync(operations, sessions, CodeB, sessionB));

            string freshSessionB = await IssueSessionAsync(operations, sessions, CodeB);
            Assert.True(await SessionValidAsync(operations, sessions, CodeB, freshSessionB));
            Assert.Equal(1L, await ScalarAsync(movedAdminConnectionString,
                "SELECT count(*) FROM server_sessions;"));

            // The pre-move source is fenced; the router never serves it again.
            await AssertSourceFencedAsync(oldRoute.DataSource);
            TenantDestination again = await router.ResolveAsync(CodeB);
            try
            {
                Assert.Equal(movedDatabaseName, again.DatabaseName);
            }
            finally
            {
                await DisposeRouteQuietlyAsync(again);
            }

            Assert.True(await SessionValidAsync(operations, sessions, CodeA, sessionA));
        }
        finally
        {
            if (oldRoute is not null)
            {
                await DisposeRouteQuietlyAsync(oldRoute);
            }

            if (newRoute is not null)
            {
                await DisposeRouteQuietlyAsync(newRoute);
            }

            if (movedCreated)
            {
                await ExecuteAsync(maintenanceConnectionString,
                    $"DROP DATABASE IF EXISTS {QuoteIdentifier(movedDatabaseName)} WITH (FORCE);");
            }
        }
    }

    [PostgreSql19Fact]
    public async Task O07ConcurrentRotationRaceHasSingleWinner()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        var credentials = new O07Credentials();
        credentials.Set(ClusterId, RefA, 1, db.SchoolA);
        credentials.Set(ClusterId, RefB, 1, db.SchoolB);
        credentials.Set(ClusterId, RefB, 2, db.SchoolB);
        credentials.Set(ClusterId, RefB, 3, db.SchoolB);
        await using WebApplication host = CreateHost(db.RegistryReader, credentials);
        await host.StartAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, RefA, ClusterId);
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, RefB, ClusterId);

        TenantOperations operations = host.Services.GetRequiredService<TenantOperations>();
        IOpaqueSessionStore sessions = host.Services.GetRequiredService<IOpaqueSessionStore>();
        TenantRouter router = host.Services.GetRequiredService<TenantRouter>();

        string sessionB = await IssueSessionAsync(operations, sessions, CodeB);
        Assert.True(await SessionValidAsync(operations, sessions, CodeB, sessionB));

        // Two operators race the same conditional rotation (expected version
        // and revision): PostgreSQL serializes the row updates, so exactly
        // one CAS succeeds and the access generation rises exactly once.
        async Task<int> RotateAsync(long newVersion)
        {
            await using var connection = new NpgsqlConnection(db.RegistryAdmin);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("""
                UPDATE registry.tenants
                SET credential_version = @new_version
                WHERE tenant_id = @tenant_id AND credential_version = 1 AND revision = 1;
                """, connection);
            command.Parameters.Add(new NpgsqlParameter("new_version", NpgsqlDbType.Bigint)
            {
                Value = newVersion,
            });
            command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid)
            {
                Value = db.IdB,
            });
            return await command.ExecuteNonQueryAsync();
        }

        int[] results = await Task.WhenAll(RotateAsync(2), RotateAsync(3));
        Assert.Equal(1, results.Sum());
        long winnerVersion = results[0] == 1 ? 2L : 3L;

        await using var registryConnection = new NpgsqlConnection(db.RegistryAdmin);
        await registryConnection.OpenAsync();
        await using (var read = new NpgsqlCommand(
            "SELECT credential_version, access_generation, revision FROM registry.tenants WHERE tenant_id = @tenant_id;",
            registryConnection))
        {
            read.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = db.IdB });
            await using NpgsqlDataReader reader = await read.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(winnerVersion, reader.GetInt64(0));
            Assert.Equal(2L, reader.GetInt64(1));
            Assert.Equal(2L, reader.GetInt64(2));
        }

        // Parallel resolves after the race all observe the single winner.
        TenantDestination[] routes = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => router.ResolveAsync(CodeB)));
        try
        {
            foreach (TenantDestination route in routes)
            {
                Assert.Equal(winnerVersion, route.CredentialVersion);
                Assert.Equal(2L, route.AccessGeneration);
            }

            // Wave-8: parallel resolves share the single winner's pooled source.
            Assert.All(routes, route => Assert.True(route.IsSharedSource));
            Assert.Single(routes.Select(route => route.DataSource).Distinct());
        }
        finally
        {
            foreach (TenantDestination route in routes)
            {
                await DisposeRouteQuietlyAsync(route);
            }
        }

        Assert.False(await SessionValidAsync(operations, sessions, CodeB, sessionB));
        Assert.Equal(0L, await ScalarAsync(db.AdminB, "SELECT count(*) FROM server_sessions;"));
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static WebApplication CreateHost(string registryReader, O07Credentials credentials)
    {
        var builder = WebApplication.CreateSlimBuilder(
            new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddTenantHosting(registryReader, credentials);
        WebApplication host = builder.Build();
        host.MapTenantHealth();
        return host;
    }

    private static Task<string> IssueSessionAsync(
        TenantOperations operations, IOpaqueSessionStore sessions, string code) =>
        operations.RunAsync(code, async ct =>
            (await sessions.CreateAsync(1, "directeur", null, "directeur", ["secondary_collegial"], ct)).RawToken,
            CancellationToken.None);

    private static Task<bool> SessionValidAsync(
        TenantOperations operations, IOpaqueSessionStore sessions, string code, string token) =>
        operations.RunAsync(code,
            async ct => await sessions.ValidateWithoutTouchAsync(token, ct) is not null,
            CancellationToken.None);

    private static async Task RegisterTenantAsync(
        string admin, Guid id, string code, string schoolConnectionString, string reference, string clusterId)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,display_name,status,
                cluster_id,database_name,credential_ref,credential_version)
            VALUES (@id,@code,'Demo',@code,'Active',@cluster_id,@database,@reference,1)
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", LoginCode.Normalize(code));
        command.Parameters.AddWithValue("cluster_id", clusterId);
        command.Parameters.AddWithValue("database", new NpgsqlConnectionStringBuilder(schoolConnectionString).Database!);
        command.Parameters.AddWithValue("reference", reference);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteAsync(
        string connectionString, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        configure?.Invoke(command);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        object? value = await command.ExecuteScalarAsync();
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A superseded source may still return pooled connections until its
    /// initiated disposal completes; poll until opening one is refused
    /// (disposed source or fenced physical-connection initializer).
    /// </summary>
    private static async Task AssertSourceFencedAsync(NpgsqlDataSource source)
    {
        // Fencing completes asynchronously inside the superseded source with
        // no observable signal, so the refused open below is the sampled
        // condition; attempts stay bounded at 100 as before.
        TimeSpan fencePollInterval = TimeSpan.FromMilliseconds(100);
        using var fenceTimer = new PeriodicTimer(fencePollInterval);
        for (int attempt = 0; attempt < 100; attempt++)
        {
            try
            {
                await using var connection = await source.OpenConnectionAsync();
                await using var command = new NpgsqlCommand("SELECT 1;", connection);
                _ = await command.ExecuteScalarAsync();
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (TenantDestinationVerificationException)
            {
                // The fenced physical-connection initializer refused the open.
                return;
            }
            catch (NpgsqlException)
            {
                return;
            }

            await fenceTimer.WaitForNextTickAsync();
        }

        Assert.Fail("The superseded data source was not fenced within the polling window.");
    }

    // Wave-8 coordinator adaptation: router-shared sources are owned by the
    // router; disposing one in a test finally would poison its cache for later
    // resolves in the same test (ObjectDisposedException on the next resolve).
    private static async Task DisposeRouteQuietlyAsync(TenantDestination route)
    {
        if (!route.IsSharedSource)
        {
            await DisposeQuietlyAsync(route.DataSource);
        }
    }

    private static async Task DisposeQuietlyAsync(NpgsqlDataSource source)
    {
        try
        {
            await source.DisposeAsync();
        }
        catch (Exception)
        {
            // Already fenced/disposed by the router; cleanup must not mask the test outcome.
        }
    }

    private static string QuoteIdentifier(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private sealed class O07Credentials : ITenantCredentialResolver
    {
        private readonly ConcurrentDictionary<(string ClusterId, string CredentialRef, long Version), string> _map = new();

        public void Set(string clusterId, string credentialRef, long version, string connectionString) =>
            _map[(clusterId, credentialRef, version)] = connectionString;

        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return _map.TryGetValue((clusterId, credentialRef, credentialVersion), out string? connectionString)
                ? Task.FromResult(connectionString)
                : Task.FromException<string>(new InvalidOperationException("Unknown synthetic credential."));
        }
    }
}
