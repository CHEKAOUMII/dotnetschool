using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

public sealed partial class HostTests
{
    private const string NameA = "أحمد التجريبي";
    private const string NameB = "سلمى التجريبية";
    private const string Operation = "same-operation";

    [PostgreSql19Fact]
    public async Task ConcurrentSchools()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var host = CreateHost(db.RegistryReader, credentials);
        var bothInside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int entered = 0;

        // These handlers exist only in TestServer. Both requests must hold a live transaction
        // at once, including across an await, before either can finish.
        void MapProbe(string path, string code)
        {
            host.MapGet(path, (TenantOperations operations, IServiceProvider provider, CancellationToken ct) =>
                operations.RunAsync(code, async token =>
                {
                    var unit = provider.GetRequiredService<IUnitOfWork>();
                    return await unit.ExecuteAsync(async transactionToken =>
                    {
                        var ambient = provider.GetRequiredService<AmbientDbScope>();
                        await using var lease = ambient.Lease();
                        if (Interlocked.Increment(ref entered) == 2)
                        {
                            bothInside.TrySetResult();
                        }
                        await bothInside.Task.WaitAsync(TimeSpan.FromSeconds(20), transactionToken);
                        await using var operational = await provider
                            .GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>()
                            .CreateDbContextAsync(transactionToken);
                        string school = await DestinationAsync(lease.Context, transactionToken);
                        Assert.Equal(school, await DestinationAsync(operational, transactionToken));
                        string student = await lease.Context.Students.Where(s => s.Id == 100)
                            .Select(s => s.FullName).SingleAsync(transactionToken);
                        await WriteAsync(provider, lease.Context, Operation, student, transactionToken);
                        return school + "/" + student;
                    }, token);
                }, ct));
        }

        MapProbe("/probe-a", " demo-a ");
        MapProbe("/probe-b", "DEMO-B");
        await host.StartAsync();
        using var a = host.GetTestClient();
        using var b = host.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/readyz")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync("/api/v1/auth/login")).StatusCode);
        Assert.Throws<InvalidOperationException>(() => host.Services.GetRequiredService<IConfigVersionService>().CurrentVersion);
        Assert.Equal(0, credentials.Calls);

        await RegisterAsync(db.RegistryAdmin, db.IdA, "DEMO-A", db.SchoolA, "ref-a");
        await RegisterAsync(db.RegistryAdmin, db.IdB, "DEMO-B", db.SchoolB, "ref-b");
        await SeedAsync(db.AdminA, NameA, "logo-a");
        await SeedAsync(db.AdminB, NameB, "logo-b");
        await AssertStateAsync(db.AdminA, null);
        await AssertStateAsync(db.AdminB, null);
        string[] replies = await Task.WhenAll(a.GetStringAsync("/probe-a"), b.GetStringAsync("/probe-b"));
        Assert.Equal(Destination(db.SchoolA) + "/" + NameA, replies[0]);
        Assert.Equal(Destination(db.SchoolB) + "/" + NameB, replies[1]);
        Assert.Equal(2, credentials.Calls);
        await AssertStateAsync(db.AdminA, NameA);
        await AssertStateAsync(db.AdminB, NameB);
    }

    [PostgreSql19Fact]
    public async Task RegistryFailureStopsNewWorkWithoutAffectingLiveness()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var host = CreateHost(db.RegistryReader, credentials);
        await host.StartAsync();
        using var client = host.GetTestClient();
        await RegisterAsync(db.RegistryAdmin, db.IdA, "DEMO-A", db.SchoolA, "ref-a");
        var operations = host.Services.GetRequiredService<TenantOperations>();
        Assert.True(await operations.RunAsync("DEMO-A", async ct =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                operations.RunAsync("DEMO-B", _ => Task.FromResult(true), ct));
            return true;
        }, CancellationToken.None));
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("ALTER VIEW registry.routing RENAME TO offline", connection);
        await command.ExecuteNonQueryAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/readyz")).StatusCode);
        await Assert.ThrowsAsync<TenantRegistryUnavailableException>(() =>
            operations.RunAsync("DEMO-A", _ => Task.FromResult(true), CancellationToken.None));
        Assert.Equal(1, credentials.Calls);
        await AssertStateAsync(db.AdminA, null);
        await AssertStateAsync(db.AdminB, null);
    }

    [PostgreSql19Fact]
    public async Task NestedOperationIsRejectedBeforeResolvingAnotherSchool()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, "DEMO-A", db.SchoolA, "ref-a");
        await RegisterAsync(db.RegistryAdmin, db.IdB, "DEMO-B", db.SchoolB, "ref-b");
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var host = CreateHost(db.RegistryReader, credentials);
        await host.StartAsync();
        var operations = host.Services.GetRequiredService<TenantOperations>();
        await operations.RunAsync("DEMO-A", async ct =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                operations.RunAsync("DEMO-B", _ => Task.FromResult(true), ct));
            var router = host.Services.GetRequiredService<TenantRouter>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => router.ResolveAsync(db.IdB, ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => router.ResolveAsync("DEMO-B", ct));
            Assert.Equal(1, credentials.Calls);
            Assert.Equal(db.IdA, host.Services.GetRequiredService<TenantOperationScope>().RequireCurrent().TenantId);
            return true;
        }, CancellationToken.None);
    }

    [PostgreSql19Fact]
    public async Task SessionRevocationCommitsOnlyInItsOwnSchoolAndRollsBackWithTheUnit()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, "DEMO-A", db.SchoolA, "ref-a");
        await RegisterAsync(db.RegistryAdmin, db.IdB, "DEMO-B", db.SchoolB, "ref-b");
        await using var host = CreateHost(db.RegistryReader, new TestCredentials(db.SchoolA, db.SchoolB));
        await host.StartAsync();
        var operations = host.Services.GetRequiredService<TenantOperations>();
        var sessions = host.Services.GetRequiredService<IOpaqueSessionStore>();
        var revoke = host.Services.GetRequiredService<IUserSessionRevocation>();
        Task<string> IssueAsync(string code) => operations.RunAsync(code, async ct =>
            (await sessions.CreateAsync(1, "directeur", null, "directeur", ["secondary_collegial"], ct)).RawToken,
            CancellationToken.None);
        Task<bool> ValidAsync(string code, string token) => operations.RunAsync(code,
            async ct => await sessions.ValidateWithoutTouchAsync(token, ct) is not null, CancellationToken.None);

        string a = await IssueAsync("DEMO-A");
        string b = await IssueAsync("DEMO-B");
        Assert.False(await ValidAsync("DEMO-B", a));
        Assert.False(await ValidAsync("DEMO-A", b));
        foreach (bool rollback in (bool[])[true, false])
        {
            await operations.RunAsync("DEMO-A", async ct =>
            {
                Task ChangeAsync() => host.Services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async token =>
                {
                    await revoke.RevokeAllForUserAsync(1, token);
                    if (rollback)
                    {
                        throw new InjectedFailure();
                    }
                }, ct);
                if (rollback)
                {
                    await Assert.ThrowsAsync<InjectedFailure>(ChangeAsync);
                }
                else
                {
                    await ChangeAsync();
                }
                return true;
            }, CancellationToken.None);
            Assert.Equal(rollback, await ValidAsync("DEMO-A", a));
            Assert.True(await ValidAsync("DEMO-B", b));
        }
    }

    [PostgreSql19Fact]
    public async Task FailedWorkRollsBackBothStores()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, "DEMO-A", db.SchoolA, "ref-a");
        await using var host = CreateHost(db.RegistryReader, new TestCredentials(db.SchoolA, db.SchoolB));
        await host.StartAsync();
        var services = host.Services;
        await services.GetRequiredService<TenantOperations>().RunAsync("DEMO-A", async ct =>
        {
            foreach (bool reserveFirst in (bool[])[false, true])
            {
                var store = services.GetRequiredService<IOperationIdempotencyStore>();
                if (reserveFirst)
                {
                    await ReserveAsync(store, Operation, ct);
                }

                await Assert.ThrowsAsync<InjectedFailure>(() =>
                    services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async token =>
                    {
                        await using var lease = services.GetRequiredService<AmbientDbScope>().Lease();
                        await WriteAsync(services, lease.Context, Operation, "rolled back", token, reserveFirst);
                        throw new InjectedFailure();
                    }, ct));
                if (reserveFirst)
                {
                    var retry = await store.TryBeginAsync(Operation, 1, "probe", "hash", ct);
                    Assert.Equal(IdempotencyLookupStatus.InFlight, retry.Status);
                    await store.AbandonAsync(Operation, 1, "probe", ct);
                }
                await AssertStateAsync(db.AdminA, null);
            }
            return true;
        }, CancellationToken.None);
        await AssertStateAsync(db.AdminB, null);
    }

    [PostgreSql19Fact]
    public async Task T23ConcurrentRegistration()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        async Task<bool> InsertAsync(Guid id, string input, string school, string reference)
        {
            try
            {
                await RegisterAsync(db.RegistryAdmin, id, input, school, reference);
                return true;
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return false;
            }
        }

        bool[] results = await Task.WhenAll(
            InsertAsync(db.IdA, " demo-١۲ ", db.SchoolA, "ref-a"),
            InsertAsync(db.IdB, "DEMO-12", db.SchoolB, "ref-b"));
        Assert.Single(results, success => success);
        await using var connection = new NpgsqlConnection(db.RegistryReader);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT login_code_normalized FROM registry.routing", connection);
        Assert.Equal("DEMO-12", await command.ExecuteScalarAsync());
    }

    private static WebApplication CreateHost(string reader, TestCredentials credentials)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(new FixedClock());
        builder.Services.AddTenantHosting(reader, credentials);
        var host = builder.Build();
        host.MapTenantHealth();
        return host;
    }

    private static Task<string> DestinationAsync(DbContext context, CancellationToken ct) =>
        context.Database.SqlQueryRaw<string>("""SELECT current_database() || '/' || current_user AS "Value" """)
            .SingleAsync(ct);

    private static string Destination(string school)
    {
        var target = new NpgsqlConnectionStringBuilder(school);
        return target.Database + "/" + target.Username;
    }

    private static async Task WriteAsync(IServiceProvider services, Pencil2DbContext data, string operation,
        string value, CancellationToken ct, bool reserved = false)
    {
        var store = services.GetRequiredService<IOperationIdempotencyStore>();
        if (!reserved)
        {
            await ReserveAsync(store, operation, ct);
        }
        await data.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO settings(key,value) VALUES ('probe',{value})", ct);
        await services.GetRequiredService<IUserSessionRevocation>().RevokeAllForUserAsync(1, ct);
        Assert.Equal(2, services.GetRequiredService<IConfigVersionService>().Bump());
        await store.CompleteAsync(operation, 1, "probe",
            new StoredIdempotentOutcome(operation, 1, "probe", "hash", 200, "text/plain", value, default), ct);
    }

    private static async Task ReserveAsync(IOperationIdempotencyStore store, string operation, CancellationToken ct)
    {
        var result = await store.TryBeginAsync(operation, 1, "probe", "hash", ct);
        Assert.Equal(IdempotencyLookupStatus.NotFound, result.Status);
    }

    private static async Task AssertStateAsync(string admin, string? expected)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT (SELECT value FROM settings WHERE key = 'probe'),
                   (SELECT response_body_json FROM server_idempotency_outcomes WHERE NOT is_in_flight),
                   (SELECT count(*) FROM server_idempotency_outcomes),
                   (SELECT count(*) FROM server_user_session_generations WHERE user_id = 1 AND min_valid_generation = 2),
                   (SELECT count(*) FROM server_config_state WHERE id = 1 AND version = 2)
            """, connection);
        await using var rows = await command.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());
        Assert.Equal(expected, rows[0] as string);
        Assert.Equal(expected, rows[1] as string);
        for (int i = 2; i <= 4; i++)
        {
            Assert.Equal(expected is null ? 0L : 1L, rows.GetInt64(i));
        }
    }

    private static async Task RegisterAsync(string admin, Guid id, string code, string school, string reference)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,display_name,status,
                cluster_id,database_name,credential_ref,credential_version)
            VALUES (@id,@code,'Demo',@code,'Active','synthetic',@database,@reference,1)
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", LoginCode.Normalize(code));
        command.Parameters.AddWithValue("database", new NpgsqlConnectionStringBuilder(school).Database!);
        command.Parameters.AddWithValue("reference", reference);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SeedAsync(string admin, string student, string logo)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO users(id,name,role,disabled,must_change_password,created_at)
                VALUES (1,'directeur','directeur',false,false,@now);
            INSERT INTO school_identity(key,value) VALUES ('logo',@logo);
            INSERT INTO school_years(school_year,state,start_date,end_date,created_at,updated_at)
                VALUES ('2026/2027','active','2026-08-01','2027-07-31',@now,@now);
            INSERT INTO cycles(code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('secondary_collegial','إعدادي',2,true,@now,@now);
            INSERT INTO education_levels(level_code,cycle_code,label_ar,sort_order,is_active,is_wildcard,created_at,updated_at)
                VALUES ('1AC','secondary_collegial','الأولى',1,true,false,@now,@now);
            INSERT INTO sections(section_code,raw_name,normalized_name,cycle_code,level_code,school_year,is_active,
                                 normalizer_version,created_at,updated_at)
                VALUES ('1APIC-1','1APIC-1','1apic-1','secondary_collegial','1AC','2026/2027',true,1,@now,@now);
            INSERT INTO students(id,code,full_name,birth_place,section,level,school_name,school_year,status,
                                 registration_type,cycle_code,created_at,updated_at)
                VALUES (100,'100',@student,'','1APIC-1','1AC',@logo,'2026/2027','active','new','secondary_collegial',@now,@now)
            """, connection);
        command.Parameters.AddWithValue("student", student);
        command.Parameters.AddWithValue("logo", logo);
        command.Parameters.AddWithValue("now", "2026-12-13T10:00:00.000Z");
        await command.ExecuteNonQueryAsync();
    }

    private sealed class TestCredentials(string a, string b) : ITenantCredentialResolver
    {
        private int _calls;
        internal int Calls => Volatile.Read(ref _calls);

        public Task<string> ResolveAsync(string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _calls);
            return Task.FromResult((clusterId, credentialRef, credentialVersion) switch
            {
                ("synthetic", "ref-a", 1) => a,
                ("synthetic", "ref-b", 1) => b,
                _ => throw new InvalidOperationException()
            });
        }
    }

    private sealed class InjectedFailure : Exception;

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
    }
}
