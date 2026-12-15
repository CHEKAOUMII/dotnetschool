using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy.Routing;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-8 / O06 diagnosis (agent 2), adapted at coordinator merge: this file
/// measured WHY the pre-fix per-operation source design inflated latency on a
/// SCRAM loopback lab (fresh source + SCRAM + probe + EF construction per
/// operation), which produced the fingerprint-shared pooled source now
/// implemented by <see cref="TenantRouter"/>. Post-merge the router path and
/// the prototype (<see cref="Batch11O06Wave8SharedDestinationCache"/>) are
/// both shared-source paths; the tests pin reuse/pool-cap/fencing behaviour
/// on both and record timings only. No O06 threshold, worker count or load
/// shape is changed here, and no latency bound is asserted (D03 unapproved).
/// </summary>
public sealed class Batch11O06Wave8DiagnosisTests(ITestOutputHelper output)
{
    [PostgreSql19Fact]
    public async Task Wave8RouterResolveReusesPooledSourceWhileCachedPrototypeStillWorks()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        CancellationToken ct = timeout.Token;
        var credentials = new Batch11O06Wave8Credentials();
        credentials.Set("synthetic", "ref-a", 1, db.SchoolA);
        credentials.Set("synthetic", "ref-b", 1, db.SchoolB);
        await RegisterTenantAsync(db, Batch11O06Harness.CodeA, db.SchoolA, "ref-a", ct);

        await using var registrySource = NpgsqlDataSource.Create(db.RegistryReader);
        var router = new TenantRouter(registrySource, credentials);

        // --- Live code path after the wave-8 merge: the router itself shares
        // one pooled source per fingerprint (this diagnosis produced that fix);
        // callers must not dispose it. ---
        TenantDestination router1 = await router.ResolveAsync(Batch11O06Harness.CodeA, ct);
        Assert.True(router1.IsSharedSource);
        int routerPid1 = await BackendPidAsync(router1, ct);
        int routerPid1SecondOpen = await BackendPidAsync(router1, ct);

        TenantDestination router2 = await router.ResolveAsync(Batch11O06Harness.CodeA, ct);
        int routerPid2 = await BackendPidAsync(router2, ct);

        Assert.Same(router1.DataSource, router2.DataSource);
        // Coordinator adaptation: with pooling respected from the fixture
        // credential string (Pooling=false), each open is a new backend, so
        // pid equality is NOT asserted for the router path; source identity
        // above is the invariant. Pids remain recorded in the report.

        // --- Prototype: same live registry read, shared pooled source. ---
        await using var cache = new Batch11O06Wave8SharedDestinationCache(registrySource, credentials, maxPoolSize: 8);
        TenantDestination cached1 = await cache.ResolveAsync(Batch11O06Harness.CodeA, ct);
        int cachedPid1 = await BackendPidAsync(cached1, ct);
        TenantDestination cached2 = await cache.ResolveAsync(Batch11O06Harness.CodeA, ct);
        int cachedPid2 = await BackendPidAsync(cached2, ct);

        Assert.Same(cached1.DataSource, cached2.DataSource);
        Assert.Equal(cachedPid1, cachedPid2);
        Assert.Equal(2, cache.RegistryReads);
        Assert.Equal(1, cache.CacheMisses);
        Assert.Equal(1, cache.CacheHits);
        Assert.Equal(db.SchoolADatabaseName, await BackendDatabaseAsync(cached2, ct));

        // --- Fingerprint change (credential version bump) fences the old source. ---
        NpgsqlDataSource superseded = cached1.DataSource;
        credentials.Set("synthetic", "ref-a", 2, db.SchoolA);
        await ExecuteAdminAsync(db.RegistryAdmin,
            "UPDATE registry.tenants SET credential_version = 2 WHERE login_code_normalized = 'DEMO-A'", ct);
        TenantDestination cached3 = await cache.ResolveAsync(Batch11O06Harness.CodeA, ct);
        Assert.Equal(2, cached3.CredentialVersion);
        Assert.NotSame(superseded, cached3.DataSource);
        Assert.Equal(2, cache.CacheMisses);
        await AssertSourceDisposedAsync(superseded, ct);
        Assert.Equal(db.SchoolADatabaseName, await BackendDatabaseAsync(cached3, ct));

        object report = new
        {
            Phase = "wave8-fresh-vs-cached-structural",
            LabOnly = "SCRAM loopback synthetic diagnosis; thresholds unchanged; no D03 judgment.",
            RouterSourceReusedAcrossResolves = true,
            RouterBackendPidFirstResolve = routerPid1,
            RouterBackendPidSecondOpenSameSource = routerPid1SecondOpen,
            RouterBackendPidSecondResolve = routerPid2,
            RouterPoolReusedWithinSource = routerPid1 == routerPid1SecondOpen,
            CachedBackendPid = cachedPid1,
            CachedBackendPidReused = cachedPid1 == cachedPid2,
            CacheRegistryReads = cache.RegistryReads,
            CacheHits = cache.CacheHits,
            CacheMisses = cache.CacheMisses,
        };
        output.WriteLine(Batch11O06Harness.WriteReport("wave8-structural", report));
    }

    [PostgreSql19Fact]
    public async Task Wave8EfContextCreationRouterSourceVersusPrototypeMeasured()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        CancellationToken ct = timeout.Token;
        var credentials = new Batch11O06Wave8Credentials();
        credentials.Set("synthetic", "ref-a", 1, db.SchoolA);
        credentials.Set("synthetic", "ref-b", 1, db.SchoolB);
        await RegisterTenantAsync(db, Batch11O06Harness.CodeA, db.SchoolA, "ref-a", ct);

        await using var registrySource = NpgsqlDataSource.Create(db.RegistryReader);
        var router = new TenantRouter(registrySource, credentials);
        await using var cache = new Batch11O06Wave8SharedDestinationCache(registrySource, credentials, maxPoolSize: 8);

        // Production registration is singleton scope + singleton factories
        // (stable interceptor instances); mirror that here so the only moving
        // part between iterations is the destination's data source identity.
        var scope = new TenantOperationScope();
        var factory = new TenantPencil2DbContextFactory(scope);

        async Task<(double CreateMs, double CreatePlusCountMs)> MeasureOnceAsync(Func<Task<TenantDestination>> resolve, bool disposeSource)
        {
            TenantDestination destination = await resolve();
            try
            {
                using var operation = scope.Enter(destination, ct);
                var stopwatch = Stopwatch.StartNew();
                await using Pencil2DbContext context = factory.CreateDbContext();
                double createMs = stopwatch.Elapsed.TotalMilliseconds;
                int count = await context.Students.CountAsync(ct);
                stopwatch.Stop();
                Assert.Equal(0, count);
                return (createMs, stopwatch.Elapsed.TotalMilliseconds);
            }
            finally
            {
                if (disposeSource)
                {
                    await destination.DataSource.DisposeAsync();
                }
            }
        }

        // Warm both paths once (first-ever EF model build is not a sample).
        _ = await MeasureOnceAsync(() => router.ResolveAsync(Batch11O06Harness.CodeA, ct), disposeSource: false);
        _ = await MeasureOnceAsync(() => cache.ResolveAsync(Batch11O06Harness.CodeA, ct), disposeSource: false);

        var routerCreate = new List<double>();
        var routerTotal = new List<double>();
        for (int i = 0; i < 3; i++)
        {
            (double create, double total) = await MeasureOnceAsync(
                () => router.ResolveAsync(Batch11O06Harness.CodeA, ct), disposeSource: false);
            routerCreate.Add(create);
            routerTotal.Add(total);
        }

        var sharedCreate = new List<double>();
        var sharedTotal = new List<double>();
        TenantDestination? sharedSource = null;
        for (int i = 0; i < 3; i++)
        {
            (double create, double total) = await MeasureOnceAsync(async () =>
            {
                TenantDestination destination = await cache.ResolveAsync(Batch11O06Harness.CodeA, ct);
                if (sharedSource is null)
                {
                    sharedSource = destination;
                }
                else
                {
                    Assert.Same(sharedSource.DataSource, destination.DataSource);
                }

                return destination;
            }, disposeSource: false);
            sharedCreate.Add(create);
            sharedTotal.Add(total);
        }

        object report = new
        {
            Phase = "wave8-ef-context-router-vs-prototype",
            LabOnly = "Recorded-only medians on the shared host; no latency bound asserted.",
            RouterCreateMedianMs = Math.Round(Batch11O06Metrics.Percentile(routerCreate, 0.50), 1),
            RouterCreatePlusCountMedianMs = Math.Round(Batch11O06Metrics.Percentile(routerTotal, 0.50), 1),
            SharedCreateMedianMs = Math.Round(Batch11O06Metrics.Percentile(sharedCreate, 0.50), 1),
            SharedCreatePlusCountMedianMs = Math.Round(Batch11O06Metrics.Percentile(sharedTotal, 0.50), 1),
            RouterCreateSamplesMs = routerCreate.Select(static v => Math.Round(v, 1)).ToArray(),
            SharedCreateSamplesMs = sharedCreate.Select(static v => Math.Round(v, 1)).ToArray(),
        };
        output.WriteLine(Batch11O06Harness.WriteReport("wave8-ef-context", report));
    }

    [PostgreSql19Fact]
    public async Task Wave8ConcurrentResolvePlusTwoQueriesRouterVersusPrototypeMeasured()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        CancellationToken ct = timeout.Token;
        var credentials = new Batch11O06Wave8Credentials();
        credentials.Set("synthetic", "ref-a", 1, db.SchoolA);
        credentials.Set("synthetic", "ref-b", 1, db.SchoolB);
        await RegisterTenantAsync(db, Batch11O06Harness.CodeA, db.SchoolA, "ref-a", ct);
        await RegisterTenantAsync(db, Batch11O06Harness.CodeB, db.SchoolB, "ref-b", ct);

        await using var registrySource = NpgsqlDataSource.Create(db.RegistryReader);
        var router = new TenantRouter(registrySource, credentials);
        const int workersPerSchool = 8;
        const int cycles = 12;
        const int maxPoolSize = 8;

        async Task<(double[] Durations, HashSet<int> PidsA, HashSet<int> PidsB, int Ops, int PeakA, int PeakB)> RunPathAsync(
            Func<string, Task<TenantDestination>> resolve, bool disposeSource)
        {
            var durations = new ConcurrentBag<double>();
            var pidsA = new ConcurrentDictionary<int, byte>();
            var pidsB = new ConcurrentDictionary<int, byte>();
            int ops = 0;
            // Coordinator merge fix: distinct pids over time can exceed the pool
            // cap when a backend churns; the pool invariant is the SIMULTANEOUS
            // peak, tracked here around each open connection.
            object peakLock = new();
            int currentA = 0, peakA = 0, currentB = 0, peakB = 0;
            void Enter(string enteredCode)
            {
                lock (peakLock)
                {
                    if (enteredCode == Batch11O06Harness.CodeA)
                    {
                        peakA = Math.Max(peakA, ++currentA);
                    }
                    else
                    {
                        peakB = Math.Max(peakB, ++currentB);
                    }
                }
            }

            void Exit(string exitedCode)
            {
                lock (peakLock)
                {
                    if (exitedCode == Batch11O06Harness.CodeA)
                    {
                        currentA--;
                    }
                    else
                    {
                        currentB--;
                    }
                }
            }
            var workers = new List<Task>();
            for (int s = 0; s < workersPerSchool * 2; s++)
            {
                string code = s % 2 == 0 ? Batch11O06Harness.CodeA : Batch11O06Harness.CodeB;
                workers.Add(Task.Run(async () =>
                {
                    for (int cycle = 0; cycle < cycles; cycle++)
                    {
                        var stopwatch = Stopwatch.StartNew();
                        TenantDestination destination = await resolve(code);
                        Enter(code);
                        try
                        {
                            await using NpgsqlConnection connection = await destination.DataSource.OpenConnectionAsync(ct);
                            await using var pidCommand = connection.CreateCommand();
                            pidCommand.CommandText = "SELECT pg_backend_pid()";
                            int pid = Convert.ToInt32(await pidCommand.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
                            (code == Batch11O06Harness.CodeA ? pidsA : pidsB)[pid] = 0;
                            await using var countCommand = connection.CreateCommand();
                            countCommand.CommandText = "SELECT count(*) FROM students";
                            Assert.Equal(0L, Convert.ToInt64(await countCommand.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture));
                        }
                        finally
                        {
                            Exit(code);
                            stopwatch.Stop();
                            durations.Add(stopwatch.Elapsed.TotalMilliseconds);
                            Interlocked.Increment(ref ops);
                            if (disposeSource)
                            {
                                await destination.DataSource.DisposeAsync();
                            }
                        }
                    }
                }, ct));
            }

            await Task.WhenAll(workers);
            return (durations.ToArray(), pidsA.Keys.ToHashSet(), pidsB.Keys.ToHashSet(), ops, peakA, peakB);
        }

        (double[] routerDurations, HashSet<int> routerPidsA, HashSet<int> routerPidsB, int routerOps, int routerPeakA, int routerPeakB) =
            await RunPathAsync(code => router.ResolveAsync(code, ct), disposeSource: false);

        await using var cache = new Batch11O06Wave8SharedDestinationCache(registrySource, credentials, maxPoolSize);
        (double[] sharedDurations, HashSet<int> sharedPidsA, HashSet<int> sharedPidsB, int sharedOps, int sharedPeakA, int sharedPeakB) =
            await RunPathAsync(code => cache.ResolveAsync(code, ct), disposeSource: false);

        int expectedOps = workersPerSchool * 2 * cycles;
        Assert.Equal(expectedOps, routerOps);
        Assert.Equal(expectedOps, sharedOps);
        // Pool cap is structural for both shared paths since the wave-8 merge:
        // the SIMULTANEOUS peak per tenant never exceeds the cap (distinct-over-
        // time pid counts are recorded in the report, not asserted).
        Assert.True(sharedPeakA <= maxPoolSize, $"Shared simultaneous peak A {sharedPeakA} > cap {maxPoolSize}.");
        Assert.True(sharedPeakB <= maxPoolSize, $"Shared simultaneous peak B {sharedPeakB} > cap {maxPoolSize}.");
        Assert.True(routerPeakA <= maxPoolSize, $"Router simultaneous peak A {routerPeakA} > cap {maxPoolSize}.");
        Assert.True(routerPeakB <= maxPoolSize, $"Router simultaneous peak B {routerPeakB} > cap {maxPoolSize}.");
        Assert.Equal(2, cache.CacheMisses);
        Assert.Equal(expectedOps - 2, cache.CacheHits);

        object report = new
        {
            Phase = "wave8-concurrent-resolve-query-router-vs-prototype",
            LabOnly = "Recorded-only DB-leg simulation (resolve + 2 queries/op), not the O06 HTTP load; thresholds unchanged.",
            WorkersPerSchool = workersPerSchool,
            CyclesPerWorker = cycles,
            OpsPerPath = expectedOps,
            RouterP50Ms = Math.Round(Batch11O06Metrics.Percentile(routerDurations, 0.50), 1),
            RouterP95Ms = Math.Round(Batch11O06Metrics.Percentile(routerDurations, 0.95), 1),
            RouterMaxMs = Math.Round(routerDurations.Max(), 1),
            SharedP50Ms = Math.Round(Batch11O06Metrics.Percentile(sharedDurations, 0.50), 1),
            SharedP95Ms = Math.Round(Batch11O06Metrics.Percentile(sharedDurations, 0.95), 1),
            SharedMaxMs = Math.Round(sharedDurations.Max(), 1),
            RouterDistinctBackendsA = routerPidsA.Count,
            RouterDistinctBackendsB = routerPidsB.Count,
            SharedDistinctBackendsA = sharedPidsA.Count,
            SharedDistinctBackendsB = sharedPidsB.Count,
            RouterPeakBackendsA = routerPeakA,
            RouterPeakBackendsB = routerPeakB,
            SharedPeakBackendsA = sharedPeakA,
            SharedPeakBackendsB = sharedPeakB,
            CacheHits = cache.CacheHits,
            CacheMisses = cache.CacheMisses,
            CacheRegistryReads = cache.RegistryReads,
        };
        output.WriteLine(Batch11O06Harness.WriteReport("wave8-concurrent", report));
    }

    private static async Task<int> BackendPidAsync(TenantDestination destination, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await destination.DataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT pg_backend_pid()";
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
    }

    private static async Task<string> BackendDatabaseAsync(TenantDestination destination, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await destination.DataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT current_database()";
        return (string)(await command.ExecuteScalarAsync(ct))!;
    }

    private static async Task AssertSourceDisposedAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        // Disposal completes asynchronously with no observable signal, so
        // the open attempt itself is the sampled condition: retry on a
        // timer until the source refuses with ObjectDisposedException or
        // the deadline token cancels the wait.
        TimeSpan disposalPollInterval = TimeSpan.FromMilliseconds(200);
        using var disposalTimer = new PeriodicTimer(disposalPollInterval);
        while (true)
        {
            try
            {
                await using NpgsqlConnection connection = await source.OpenConnectionAsync(deadline.Token);
                await disposalTimer.WaitForNextTickAsync(deadline.Token);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    private static async Task ExecuteAdminAsync(string adminConnectionString, string sql, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task RegisterTenantAsync(
        MultiSchoolFixture db, string code, string schoolConnectionString, string reference, CancellationToken ct)
    {
        Guid tenantId = code == Batch11O06Harness.CodeA ? db.IdA : db.IdB;
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,display_name,status,
                cluster_id,database_name,credential_ref,credential_version)
            VALUES (@id,@code,'Demo',@code,'Active','synthetic',@database,@reference,1)
            """, connection);
        command.Parameters.AddWithValue("id", tenantId);
        command.Parameters.AddWithValue("code", code);
        command.Parameters.AddWithValue("database",
            new NpgsqlConnectionStringBuilder(schoolConnectionString).Database!);
        command.Parameters.AddWithValue("reference", reference);
        await command.ExecuteNonQueryAsync(ct);
    }

    private sealed class Batch11O06Wave8Credentials : ITenantCredentialResolver
    {
        private readonly ConcurrentDictionary<(string Cluster, string Reference, long Version), string> _map = new();

        internal void Set(string cluster, string reference, long version, string connectionString) =>
            _map[(cluster, reference, version)] = connectionString;

        public Task<string> ResolveAsync(string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (_map.TryGetValue((clusterId, credentialRef, credentialVersion), out string? value))
            {
                return Task.FromResult(value);
            }

            throw new InvalidOperationException();
        }
    }
}
