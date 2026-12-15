using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Pencil2.Server.Tenancy.Routing;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 11 / O06 (spec §3.4): concurrent load with backups, office watches and
/// one failing school, against the connection budgets (5, then 8 operational
/// connections per school) with independent registry/monitoring/backup/
/// maintenance reserve. All thresholds are LAB-ONLY starting values for
/// coordinator review — D03 targets are still proposed (RPO 15 min, school RTO
/// 2 h, registry RTO 30 min, planned maintenance 15 min incl. rollback,
/// live-stream stop ≤5 s on lost authorization) and contain no latency or
/// reserve numbers. A green run therefore proves only that the measured peaks
/// and latencies stayed inside these reviewable lab bounds on synthetic data;
/// it is not operational acceptance and not a real restore proof.
/// </summary>
public sealed class Batch11O06ConnectionBudgetTests(ITestOutputHelper output)
{
    private static readonly string[] SchoolLabels = ["A", "B"];

    // ---- Determinism of the measurement math (no database required) ----
    // The lab verdicts below are only comparable run-to-run if the
    // percentile/success-rate reductions are pure functions of the sample
    // multiset. These facts pin that property (nearest-rank percentile,
    // permutation invariance) without touching any threshold.

    [Fact]
    public void O06PercentileIsNearestRankAndPermutationInvariant()
    {
        double[] inOrder = [10, 20, 30, 40, 50, 60, 70, 80, 90, 100];
        double[] shuffled = [100, 10, 50, 20, 90, 30, 80, 40, 70, 60];

        Assert.Equal(50, Batch11O06Metrics.Percentile(inOrder, 0.50));
        Assert.Equal(100, Batch11O06Metrics.Percentile(inOrder, 0.95));
        Assert.Equal(
            Batch11O06Metrics.Percentile(inOrder, 0.95),
            Batch11O06Metrics.Percentile(shuffled, 0.95));
        Assert.Equal(
            Batch11O06Metrics.Percentile(inOrder, 0.50),
            Batch11O06Metrics.Percentile(shuffled, 0.50));
        Assert.Equal(42, Batch11O06Metrics.Percentile([42], 0.95));
        Assert.True(double.IsNaN(Batch11O06Metrics.Percentile([], 0.95)));
    }

    [Fact]
    public void O06SuccessRateIsExactAndSampleOrderInvariant()
    {
        static Batch11OpSample Sample(bool success) =>
            new("A", "Me", 1, success, null, DateTimeOffset.UnixEpoch);

        var samples = new List<Batch11OpSample> { Sample(true), Sample(true), Sample(true), Sample(false) };
        var reversed = samples.AsEnumerable().Reverse().ToList();

        Assert.Equal(0.75, Batch11O06Metrics.SuccessRate(samples));
        Assert.Equal(
            Batch11O06Metrics.SuccessRate(samples),
            Batch11O06Metrics.SuccessRate(reversed));
        Assert.True(double.IsNaN(Batch11O06Metrics.SuccessRate([])));
    }

    [Fact]
    public void O06LabBudgetsKeepSpecStartingValues()
    {
        // Spec §3.4 starting budgets; pinning them makes any future
        // threshold change a deliberate, reviewed edit, not a silent drift.
        Assert.Equal(5, Batch11O06Thresholds.BudgetPerSchoolStart);
        Assert.Equal(8, Batch11O06Thresholds.BudgetPerSchoolExtended);
        Assert.Equal(
            Batch11O06Thresholds.ReserveRegistry
            + Batch11O06Thresholds.ReserveMonitoring
            + Batch11O06Thresholds.ReserveBackup
            + Batch11O06Thresholds.ReserveMaintenance,
            Batch11O06Thresholds.ReserveTotal);
        Assert.True(Batch11O06Thresholds.P95Budget5Ms < Batch11O06Thresholds.P95Budget8Ms);
    }

    [PostgreSql19Fact]
    public Task O06Budget5ConcurrentLoginAndLoadRespectsLabBudget() =>
        RunBudgetPhaseAsync(Batch11O06Thresholds.BudgetPerSchoolStart, cycles: 10,
            Batch11O06Thresholds.P95Budget5Ms, "budget5");

    [PostgreSql19Fact]
    public Task O06Budget8ConcurrentLoginAndLoadRespectsLabBudget() =>
        RunBudgetPhaseAsync(Batch11O06Thresholds.BudgetPerSchoolExtended, cycles: 8,
            Batch11O06Thresholds.P95Budget8Ms, "budget8");

    private async Task RunBudgetPhaseAsync(int workersPerSchool, int cycles, double p95BudgetMs, string phase)
    {
        await Batch11O06Harness.WithSchoolsAsync(async (db, host) =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            CancellationToken ct = timeout.Token;
            long memoryBefore = GC.GetTotalAllocatedBytes(precise: true);
            long workingSetBefore = Environment.WorkingSet;
            await using var sampler = await Batch11ConnectionSampler.StartAsync(db, ct);
            var sessions = new List<Batch11WorkerSession>();
            try
            {
                // Concurrent login burst = the load workers themselves.
                var burstA = new List<Task<(Batch11WorkerSession? Session, Batch11OpSample Sample)>>();
                var burstB = new List<Task<(Batch11WorkerSession? Session, Batch11OpSample Sample)>>();
                for (int i = 0; i < workersPerSchool; i++)
                {
                    burstA.Add(Batch11O06Harness.LoginBurstOneAsync(
                        host, "A", Batch11O06Harness.CodeA, db.IdA, Batch11O06Harness.WorkbookA, ct));
                    burstB.Add(Batch11O06Harness.LoginBurstOneAsync(
                        host, "B", Batch11O06Harness.CodeB, db.IdB, Batch11O06Harness.WorkbookB, ct));
                }

                var burst = await Task.WhenAll(burstA.Concat<Task<(Batch11WorkerSession? Session, Batch11OpSample Sample)>>(
                    burstB.Select(t => t)));
                var loginSamples = burst.Select(static x => x.Sample).ToList();
                // Wave-8 coordinator diagnostic: surface per-login failure kinds
                // in test output (previously only the aggregate count was visible).
                foreach (Batch11OpSample sample in loginSamples)
                {
                    output.WriteLine($"login sample school={sample.School} success={sample.Success} kind={sample.ErrorKind} ms={sample.DurationMs:F0}");
                }

                sessions.AddRange(burst.Select(static x => x.Session).OfType<Batch11WorkerSession>());

                Assert.Equal(workersPerSchool * 2, sessions.Count);
                Assert.All(loginSamples, static s => Assert.True(s.Success, $"Login failed for school {s.School}: {s.ErrorKind}"));
                double loginP95 = Batch11O06Metrics.Percentile(
                    loginSamples.Select(static s => s.DurationMs).ToList(), 0.95);
                Assert.True(loginP95 <= Batch11O06Thresholds.P95LoginBurstMs,
                    $"Login p95 {loginP95:F0} ms exceeds lab bound {Batch11O06Thresholds.P95LoginBurstMs:F0} ms.");

                IReadOnlyList<Batch11OpSample> samples = await Batch11O06Harness.RunLoadCyclesAsync(sessions, cycles, ct);
                await sampler.StopAsync();

                Assert.Null(sampler.ErrorKind);
                foreach (string school in SchoolLabels)
                {
                    var own = samples.Where(s => s.School == school).ToList();
                    double rate = Batch11O06Metrics.SuccessRate(own);
                    double p95 = Batch11O06Metrics.Percentile(own.Select(static s => s.DurationMs).ToList(), 0.95);
                    string failures = string.Join("; ", own.Where(static s => !s.Success)
                        .GroupBy(static s => $"{s.Operation}:{s.ErrorKind}")
                        .Select(static g => $"{g.Key} x{g.Count()}"));
                    Assert.True(rate >= Batch11O06Thresholds.MinSuccessRate,
                        $"{phase} school {school}: success rate {rate:P1} below lab bound. Failures: {failures}");
                    Assert.True(p95 <= p95BudgetMs,
                        $"{phase} school {school}: load p95 {p95:F0} ms exceeds lab bound {p95BudgetMs:F0} ms.");
                }

                int peakA = sampler.PeakA;
                int peakB = sampler.PeakB;
                Assert.True(peakA <= workersPerSchool + Batch11O06Thresholds.TransientOverlapAllowance,
                    $"{phase}: school A peak connections {peakA} exceeded budget {workersPerSchool} + transient overlap {Batch11O06Thresholds.TransientOverlapAllowance}.");
                Assert.True(peakB <= workersPerSchool + Batch11O06Thresholds.TransientOverlapAllowance,
                    $"{phase}: school B peak connections {peakB} exceeded budget {workersPerSchool} + transient overlap {Batch11O06Thresholds.TransientOverlapAllowance}.");
                int clusterCeiling = sampler.ClusterMaxConnections
                    - Batch11O06Thresholds.ReserveTotal - Batch11O06Thresholds.AdminHeadroom;
                Assert.True(sampler.PeakTotal <= clusterCeiling,
                    $"{phase}: three-database peak {sampler.PeakTotal} exceeded cluster ceiling {clusterCeiling} " +
                    $"(max_connections={sampler.ClusterMaxConnections}, reserves={Batch11O06Thresholds.ReserveTotal}).");

                object report = new
                {
                    Phase = phase,
                    LabOnly = "D03 targets are proposed, not approved; thresholds are clause-3.4 starting budgets for review.",
                    WorkersPerSchool = workersPerSchool,
                    CyclesPerWorker = cycles,
                    ClusterMaxConnections = sampler.ClusterMaxConnections,
                    RoleConnectionLimitA = sampler.RoleConnectionLimitA,
                    RoleConnectionLimitB = sampler.RoleConnectionLimitB,
                    PeakA = peakA,
                    PeakB = peakB,
                    PeakRegistry = sampler.PeakRegistry,
                    PeakTotal = sampler.PeakTotal,
                    ClusterCeiling = clusterCeiling,
                    LoginP95Ms = Math.Round(loginP95, 1),
                    Schools = SchoolLabels.Select(school => Summarize(samples.Where(s => s.School == school).ToList(), school)).ToArray(),
                    AllocatedMiB = Math.Round((GC.GetTotalAllocatedBytes(precise: true) - memoryBefore) / 1048576.0, 1),
                    WorkingSetDeltaMiB = Math.Round((Environment.WorkingSet - workingSetBefore) / 1048576.0, 1),
                };
                string written = Batch11O06Harness.WriteReport(phase, report);
                output.WriteLine(written);
            }
            finally
            {
                foreach (Batch11WorkerSession session in sessions)
                {
                    session.Http.Dispose();
                }
            }
        });
    }

    [PostgreSql19Fact]
    public Task O06PgDumpOfSchoolBWhileBothSchoolsWorkHealthySchoolUnaffected() =>
        Batch11O06Harness.WithSchoolsAsync(async (db, host) =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            CancellationToken ct = timeout.Token;
            var stray = new List<HttpClient>();
            try
            {
                var a = await LoginOrFailAsync(host, "A", Batch11O06Harness.CodeA, db.IdA, Batch11O06Harness.WorkbookA, stray, ct);
                var b = await LoginOrFailAsync(host, "B", Batch11O06Harness.CodeB, db.IdB, Batch11O06Harness.WorkbookB, stray, ct);
                var sessions = new List<Batch11WorkerSession> { a, b };
                for (int i = 0; i < 2; i++)
                {
                    sessions.Add(await LoginOrFailAsync(host, "A", Batch11O06Harness.CodeA, db.IdA, Batch11O06Harness.WorkbookA, stray, ct));
                    sessions.Add(await LoginOrFailAsync(host, "B", Batch11O06Harness.CodeB, db.IdB, Batch11O06Harness.WorkbookB, stray, ct));
                }

                await using var sampler = await Batch11ConnectionSampler.StartAsync(db, ct);

                // One live office watch per school, held open across the dumps.
                var watchA = await OpenWatchAsync(host, a, ct);
                var watchB = await OpenWatchAsync(host, b, ct);
                try
                {
                    Task<IReadOnlyList<Batch11OpSample>> workers =
                        Batch11O06Harness.RunLoadCyclesAsync(sessions, cycles: 6, ct);
                    string dumpPath = Path.Combine(Path.GetTempPath(),
                        "pencil2-o06-dump-" + Guid.NewGuid().ToString("N") + ".sql");
                    try
                    {
                        var (dumpCount, dumpDurations, dumpBytes) = await Batch11O06Harness.RunPgDumpLoopAsync(
                            db.AdminB, dumpPath, () => !workers.IsCompleted, ct);
                        IReadOnlyList<Batch11OpSample> samples = await workers;
                        await sampler.StopAsync();
                        Assert.Null(sampler.ErrorKind);
                        Assert.True(dumpCount >= 1, "No pg_dump run overlapped the load workers.");

                        var ownA = samples.Where(s => s.School == "A").ToList();
                        var ownB = samples.Where(s => s.School == "B").ToList();
                        double rateA = Batch11O06Metrics.SuccessRate(ownA);
                        double rateB = Batch11O06Metrics.SuccessRate(ownB);
                        double p95A = Batch11O06Metrics.Percentile(ownA.Select(static s => s.DurationMs).ToList(), 0.95);
                        Assert.True(rateA >= Batch11O06Thresholds.HealthySchoolSuccessRate,
                            $"School A success rate {rateA:P1} dropped below 100% during the backup of B. Failures: {FailureSummary(ownA)}");
                        Assert.True(rateB >= Batch11O06Thresholds.DegradedSchoolMinSuccessRate,
                            $"School B success rate {rateB:P1} fell below the lab degradation bound during its own dump.");
                        Assert.True(p95A <= Batch11O06Thresholds.P95DuringBackupHealthyMs,
                            $"School A p95 {p95A:F0} ms exceeded the lab bound during B's dump.");
                        int clusterCeiling = sampler.ClusterMaxConnections
                            - Batch11O06Thresholds.ReserveTotal - Batch11O06Thresholds.AdminHeadroom;
                        Assert.True(sampler.PeakTotal <= clusterCeiling,
                            $"Peak total {sampler.PeakTotal} exceeded cluster ceiling {clusterCeiling} during backup.");

                        // The watches survived the dumps: no second emission is
                        // expected without a roster change, so a pending
                        // MoveNext (not a completed/faulted one) is the signal.
                        Task<bool> pendingA = watchA.Stream.MoveNextAsync().AsTask();
                        Task<bool> pendingB = watchB.Stream.MoveNextAsync().AsTask();
                        // Negative assertion over a bounded window: race the
                        // watches against the window so a watch that ends
                        // early completes WhenAny at once instead of after a
                        // blind sleep; the window winning is the pass signal.
                        TimeSpan watchSurvivalWindow = TimeSpan.FromMilliseconds(500);
                        await Task.WhenAny(pendingA, pendingB, Task.Delay(watchSurvivalWindow, CancellationToken.None));
                        Assert.False(pendingA.IsCompleted, "Office watch A ended during the backup.");
                        Assert.False(pendingB.IsCompleted, "Office watch B ended during the backup.");

                        object report = new
                        {
                            Phase = "backup-b",
                            LabOnly = "Synthetic pg_dump overlap only; not a restore proof (O05/D03).",
                            DumpCount = dumpCount,
                            DumpDurationsMs = dumpDurations.Select(static d => Math.Round(d, 1)).ToArray(),
                            DumpBytes = dumpBytes,
                            PeakA = sampler.PeakA,
                            PeakB = sampler.PeakB,
                            PeakRegistry = sampler.PeakRegistry,
                            PeakTotal = sampler.PeakTotal,
                            ClusterMaxConnections = sampler.ClusterMaxConnections,
                            ClusterCeiling = clusterCeiling,
                            Schools = new[]
                            {
                                Summarize(ownA, "A"),
                                Summarize(ownB, "B"),
                            },
                        };
                        output.WriteLine(Batch11O06Harness.WriteReport("backup-b", report));
                    }
                    finally
                    {
                        if (File.Exists(dumpPath))
                        {
                            File.Delete(dumpPath);
                        }
                    }
                }
                finally
                {
                    await watchA.DisposeAsync();
                    await watchB.DisposeAsync();
                }
            }
            finally
            {
                foreach (HttpClient http in stray)
                {
                    http.Dispose();
                }
            }
        });

    [PostgreSql19Fact]
    public Task O06SchoolBConnectRevokedSchoolAContinuesAndBRecovers() =>
        Batch11O06Harness.WithSchoolsAsync(async (db, host) =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            CancellationToken ct = timeout.Token;
            var stray = new List<HttpClient>();
            try
            {
                var a1 = await LoginOrFailAsync(host, "A", Batch11O06Harness.CodeA, db.IdA, Batch11O06Harness.WorkbookA, stray, ct);
                var b1 = await LoginOrFailAsync(host, "B", Batch11O06Harness.CodeB, db.IdB, Batch11O06Harness.WorkbookB, stray, ct);
                var a2 = await LoginOrFailAsync(host, "A", Batch11O06Harness.CodeA, db.IdA, Batch11O06Harness.WorkbookA, stray, ct);
                var sessions = new List<Batch11WorkerSession> { a1, a2 };

                string databaseB = Batch11ConnectionSampler.DatabaseOf(db.SchoolB);
                string roleB = Batch11ConnectionSampler.RoleOf(db.SchoolB);
                Batch11O06Harness.AssertSafeIdentifier(databaseB);
                Batch11O06Harness.AssertSafeIdentifier(roleB);
                long absencesBefore = await Batch11O06Harness.CountAsync(db.AdminB, "SELECT count(*) FROM absence_days", ct);
                long gradesBefore = await Batch11O06Harness.CountAsync(db.AdminB, "SELECT count(*) FROM grades", ct);

                // School A keeps writing while B loses CONNECT entirely.
                Task<IReadOnlyList<Batch11OpSample>> aWorkers =
                    Batch11O06Harness.RunLoadCyclesAsync(sessions, cycles: 6, ct);
                DateTimeOffset revokedAt = DateTimeOffset.UtcNow;
                await Batch11O06Harness.ExecuteAdminAsync(db.AdminB,
                    $"REVOKE CONNECT ON DATABASE \"{databaseB}\" FROM \"{roleB}\"", ct);
                try
                {
                    int failures = 0;
                    int denied503 = 0;
                    for (int attempt = 0; attempt < 5; attempt++)
                    {
                        try
                        {
                            _ = await b1.Pilot.GetMeAsync(ct);
                        }
                        catch (Pencil2ApiException ex)
                        {
                            failures++;
                            if ((int)ex.StatusCode == 503)
                            {
                                denied503++;
                            }
                        }
                        catch (Exception)
                        {
                            failures++;
                        }
                    }

                    Assert.Equal(5, failures);
                    Assert.True(denied503 >= 1,
                        "School B was expected to fail closed with the destination-unverified 503 while CONNECT was revoked.");
                }
                finally
                {
                    await Batch11O06Harness.ExecuteAdminAsync(db.AdminB,
                        $"GRANT CONNECT ON DATABASE \"{databaseB}\" TO \"{roleB}\"", CancellationToken.None);
                }

                IReadOnlyList<Batch11OpSample> aSamples = await aWorkers;
                var duringWindow = aSamples.Where(s => s.StartedUtc >= revokedAt).ToList();
                Assert.NotEmpty(duringWindow);
                Assert.True(duringWindow.All(static s => s.Success),
                    $"School A recorded a failed operation while only school B was revoked. Failures: {FailureSummary(duringWindow)} Logs: {Batch11O06Harness.CapturedLogSummary(5)}");

                // B recovers with a fresh login; no B writes landed mid-revocation.
                var recovered = await LoginOrFailAsync(host, "B", Batch11O06Harness.CodeB, db.IdB, Batch11O06Harness.WorkbookB, stray, ct);
                Assert.Equal(Batch11O06Harness.NameB,
                    Assert.Single((await recovered.Pilot.ListStudentsAsync(new(Batch11O06Harness.Year), ct)).Items).FullName);
                Assert.Equal(db.IdA, (await a1.Pilot.GetMeAsync(ct)).School?.TenantId);
                Assert.Equal(absencesBefore, await Batch11O06Harness.CountAsync(db.AdminB, "SELECT count(*) FROM absence_days", ct));
                Assert.Equal(gradesBefore, await Batch11O06Harness.CountAsync(db.AdminB, "SELECT count(*) FROM grades", ct));

                object report = new
                {
                    Phase = "revoke-connect-b",
                    LabOnly = "CONNECT revocation on synthetic B only; A evidence is the during-window sample set.",
                    AttemptsAgainstRevokedB = 5,
                    FailuresAgainstRevokedB = 5,
                    AWritesDuringWindow = duringWindow.Count,
                    ASuccessRateDuringWindow = Batch11O06Metrics.SuccessRate(duringWindow),
                    Schools = new[] { Summarize(aSamples, "A") },
                };
                output.WriteLine(Batch11O06Harness.WriteReport("revoke-connect-b", report));
            }
            finally
            {
                foreach (HttpClient http in stray)
                {
                    http.Dispose();
                }
            }
        });

    /// <summary>
    /// Basis test for the shared-source design (no host): one verified
    /// <see cref="NpgsqlDataSource"/> backs BOTH the school-data and the
    /// operational EF contexts of an operation because both tenant factories
    /// resolve the same <see cref="TenantDestination"/> from
    /// <see cref="TenantOperationScope"/> and pass
    /// <c>UseNpgsql(destination.DataSource)</c>. Since the wave-8 O06 fix the
    /// router builds that source once per route fingerprint from the CURRENT
    /// credential version (pooling respected from the credential string, MaxPoolSize=clamp(1,8) when pooling), caches
    /// it router-side (<see cref="TenantDestination.IsSharedSource"/>), and
    /// callers must not dispose it; rotation is fenced and disposed by the
    /// router on the NEXT resolve whose fingerprint changed. What this test
    /// proves is: sharing within an operation, pool-wait behaviour at
    /// the budget-5 ceiling, drain to zero backends after disposal, and that a
    /// credential-version bump (new password) plus a destination change are
    /// honoured/refused by the next resolve while the old source is disposed.
    /// </summary>
    [PostgreSql19Fact]
    public async Task O06SharedSourceBetweenContextsPoolWaitReleaseAndCredentialRotation()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        CancellationToken ct = timeout.Token;
        var credentials = new Batch11MutableCredentials();
        string roleA = Batch11ConnectionSampler.RoleOf(db.SchoolA);
        Batch11O06Harness.AssertSafeIdentifier(roleA);
        string schoolAConnectionV1 = db.SchoolA;
        credentials.Set("synthetic", "ref-a", 1, schoolAConnectionV1);
        credentials.Set("synthetic", "ref-b", 1, db.SchoolB);
        await RegisterTenantAsync(db, ct);
        await using var registrySource = NpgsqlDataSource.Create(db.RegistryReader);
        var router = new TenantRouter(registrySource, credentials);

        TenantDestination first = await router.ResolveAsync(Batch11O06Harness.CodeA, ct);
        Assert.Equal(1, first.CredentialVersion);
        Assert.Equal(db.IdA, first.TenantId);
        Assert.Equal(db.SchoolADatabaseName, await CurrentDatabaseAsync(first, ct));

        // --- Rotate the runtime password and bump the credential version. ---
        string newPassword = "Synthetic-Rotated-" + Guid.NewGuid().ToString("N");
        await Batch11O06Harness.ExecuteAdminAsync(db.AdminA,
            $"ALTER ROLE \"{roleA}\" PASSWORD '{newPassword}'", ct);
        string schoolAConnectionV2 = new NpgsqlConnectionStringBuilder(schoolAConnectionV1)
        {
            Password = newPassword,
        }.ConnectionString;
        credentials.Set("synthetic", "ref-a", 2, schoolAConnectionV2);
        await Batch11O06Harness.ExecuteAdminAsync(db.RegistryAdmin,
            "UPDATE registry.tenants SET credential_version = 2 WHERE login_code_normalized = 'DEMO-A'", ct);

        TenantDestination second = await router.ResolveAsync(Batch11O06Harness.CodeA, ct);
        Assert.Equal(2, second.CredentialVersion);
        Assert.False(ReferenceEquals(first.DataSource, second.DataSource));
        Assert.Equal(db.SchoolADatabaseName, await CurrentDatabaseAsync(second, ct));

        // --- Destination change to the other school's database is refused. ---
        credentials.Set("synthetic", "ref-b", 2, db.SchoolB);
        await Batch11O06Harness.ExecuteAdminAsync(db.RegistryAdmin,
            "UPDATE registry.tenants SET credential_ref = 'ref-b', credential_version = 2 WHERE login_code_normalized = 'DEMO-A'", ct);
        try
        {
            await Assert.ThrowsAsync<TenantDestinationVerificationException>(() => router.ResolveAsync(Batch11O06Harness.CodeA, ct));
        }
        finally
        {
            await Batch11O06Harness.ExecuteAdminAsync(db.RegistryAdmin,
                "UPDATE registry.tenants SET credential_ref = 'ref-a', credential_version = 2 WHERE login_code_normalized = 'DEMO-A'", ct);
        }

        Assert.Equal(db.SchoolADatabaseName, await CurrentDatabaseAsync(second, ct));

        // --- Both EF contexts share the one verified source of this operation. ---
        var scope = new TenantOperationScope();
        using (scope.Enter(second, ct))
        {
            Assert.Same(second.DataSource, scope.RequireCurrent().DataSource);
            var schoolFactory = new TenantPencil2DbContextFactory(scope);
            var operationalFactory = new TenantServerOperationalDbContextFactory(scope);
            await using var schoolContext = await schoolFactory.CreateDbContextAsync(ct);
            await using var operationalContext = await operationalFactory.CreateDbContextAsync(ct);
            Assert.Equal(db.SchoolADatabaseName, await CurrentDatabaseAsync(schoolContext, ct));
            Assert.Equal(db.SchoolADatabaseName, await CurrentDatabaseAsync(operationalContext, ct));
            Assert.Equal(0, await schoolContext.Students.CountAsync(ct));
        }

        // --- Disposing the old source ends it; the rotated source keeps working. ---
        await first.DataSource.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
        {
            await using var connection = await first.DataSource.OpenConnectionAsync(ct);
        });
        Assert.Equal(db.SchoolADatabaseName, await CurrentDatabaseAsync(second, ct));
        Assert.True(second.IsSharedSource);
        // Test teardown only: release the router-cached pool so the drain
        // assertion below can observe zero backends. The router is not used again.
        await second.DataSource.DisposeAsync();

        // --- Pool ceiling at the budget-5 starting point: the 6th borrow waits. ---
        double poolWaitMs = await MeasurePoolWaitAtCeilingAsync(schoolAConnectionV2, ct);
        Assert.True(poolWaitMs >= 400, $"Sixth borrow should have waited for a free connection, waited {poolWaitMs:F0} ms.");

        // --- After disposal the runtime role drains to zero backends on A. ---
        await AssertDrainsToZeroAsync(db, roleA, ct);

        object report = new
        {
            Phase = "shared-source-rotation",
            LabOnly = "Synthetic role password rotation on the lab cluster only.",
            PoolWaitForSixthBorrowMs = Math.Round(poolWaitMs, 1),
            PoolCeilingTested = Batch11O06Thresholds.BudgetPerSchoolStart,
            RouterPoolCapNote = "TenantRouter caps each fingerprint-shared source at MaxPoolSize=clamp(1,8) and RESPECTS the credential string's pooling flag (wave-8 O06 fix; coordinator stopped forcing pooling after solo O06 evidence of shared-pool starvation/peak inflation, credential attempts use fresh sources); the direct-source wait above uses the spec budget of 5 to measure borrow behaviour at the ceiling.",
        };
        output.WriteLine(Batch11O06Harness.WriteReport("shared-source", report));
    }

    private static async Task<double> MeasurePoolWaitAtCeilingAsync(string connectionString, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = true,
            MaxPoolSize = Batch11O06Thresholds.BudgetPerSchoolStart,
            MinPoolSize = 0,
            Timeout = 15,
            CommandTimeout = 30,
            ApplicationName = "o06-direct-pool",
        };
        await using var source = new NpgsqlDataSourceBuilder(builder.ConnectionString).Build();
        var holders = new List<NpgsqlConnection>();
        try
        {
            for (int i = 0; i < Batch11O06Thresholds.BudgetPerSchoolStart; i++)
            {
                NpgsqlConnection holder = await source.OpenConnectionAsync(ct);
                holders.Add(holder);
                await using var ping = holder.CreateCommand();
                ping.CommandText = "SELECT 1";
                _ = await ping.ExecuteScalarAsync(ct);
            }

            var stopwatch = Stopwatch.StartNew();
            Task<NpgsqlConnection> sixth = source.OpenConnectionAsync(ct).AsTask();
            // Bounded negative wait: the borrow must still be pending when
            // the window elapses. Racing it against the window fails fast
            // (the assertions below) if the pool grants it early, instead
            // of sleeping blindly and only noticing afterwards.
            TimeSpan borrowWaitWindow = TimeSpan.FromMilliseconds(600);
            await Task.WhenAny(sixth, Task.Delay(borrowWaitWindow, CancellationToken.None));
            Assert.False(sixth.IsCompleted, "Sixth borrow completed while the pool was exhausted.");
            await holders[0].DisposeAsync();
            holders.RemoveAt(0);
            NpgsqlConnection granted = await sixth.WaitAsync(TimeSpan.FromSeconds(15), ct);
            stopwatch.Stop();
            holders.Add(granted);
            return stopwatch.Elapsed.TotalMilliseconds;
        }
        finally
        {
            foreach (NpgsqlConnection holder in holders)
            {
                await holder.DisposeAsync();
            }
        }
    }

    private static async Task AssertDrainsToZeroAsync(MultiSchoolFixture db, string roleA, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(db.AdminA)
        {
            Pooling = false,
            ApplicationName = "o06-sampler-drain",
        };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        // The drain count in pg_stat_activity has no change notification, so
        // it is sampled on a timer until it reaches zero or the deadline
        // token cancels the wait.
        TimeSpan drainPollInterval = TimeSpan.FromMilliseconds(200);
        using var drainTimer = new PeriodicTimer(drainPollInterval);
        while (true)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT count(*)::integer FROM pg_stat_activity
                WHERE datname = current_database() AND usename = @role
                """;
            command.Parameters.AddWithValue("role", roleA);
            int count = Convert.ToInt32(
                await command.ExecuteScalarAsync(deadline.Token), CultureInfo.InvariantCulture);
            if (count == 0)
            {
                return;
            }

            await drainTimer.WaitForNextTickAsync(deadline.Token);
        }
    }

    private static async Task<string> CurrentDatabaseAsync(TenantDestination destination, CancellationToken ct)
    {
        await using var connection = await destination.DataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT current_database()";
        return (string)(await command.ExecuteScalarAsync(ct))!;
    }

    private static Task<string> CurrentDatabaseAsync(Microsoft.EntityFrameworkCore.DbContext context, CancellationToken ct) =>
        context.Database.SqlQueryRaw<string>("""SELECT current_database() AS "Value" """).SingleAsync(ct);

    private static async Task RegisterTenantAsync(MultiSchoolFixture db, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,display_name,status,
                cluster_id,database_name,credential_ref,credential_version)
            VALUES (@id,@code,'Demo',@code,'Active','synthetic',@database,@reference,1)
            """, connection);
        command.Parameters.AddWithValue("id", db.IdA);
        command.Parameters.AddWithValue("code", Batch11O06Harness.CodeA);
        command.Parameters.AddWithValue("database", db.SchoolADatabaseName);
        command.Parameters.AddWithValue("reference", "ref-a");
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<Batch11WorkerSession> LoginOrFailAsync(
        Microsoft.AspNetCore.Builder.WebApplication host, string school, string code, Guid tenantId,
        byte[] workbook, List<HttpClient> stray, CancellationToken ct)
    {
        (Batch11WorkerSession? session, Batch11OpSample sample) = await Batch11O06Harness.LoginBurstOneAsync(
            host, school, code, tenantId, workbook, ct);
        if (session is null)
        {
            throw new InvalidOperationException($"Setup login failed for school {school}: {sample.ErrorKind}");
        }

        stray.Add(session.Http);
        return session;
    }

    private sealed record Batch11Watch(
        HubConnection Connection,
        IAsyncEnumerator<bool> Stream) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await Stream.DisposeAsync();
            }
            catch (NotSupportedException)
            {
                // SignalR client stream already terminated; cleanup only.
            }

            await Connection.DisposeAsync();
        }
    }

    private static async Task<Batch11Watch> OpenWatchAsync(
        Microsoft.AspNetCore.Builder.WebApplication host, Batch11WorkerSession session, CancellationToken ct)
    {
        HubConnection connection = OfficeRealtimePostgreSqlTests.Connect(
            host.GetTestServer(), session.Pilot, CycleCodes.Collegial, Batch11O06Harness.Year);
        await connection.StartAsync(ct);
        IAsyncEnumerator<bool> stream = connection
            .StreamAsync<bool>("Watch", new OfficeWatch(OfficeScreen.StudentMovements), ct)
            .GetAsyncEnumerator(ct);
        if (!await stream.MoveNextAsync())
        {
            await stream.DisposeAsync();
            await connection.DisposeAsync();
            throw new InvalidOperationException($"Office watch for school {session.School} ended immediately.");
        }

        return new Batch11Watch(connection, stream);
    }

    private static string FailureSummary(IEnumerable<Batch11OpSample> samples) =>
        string.Join("; ", samples.Where(static s => !s.Success)
            .GroupBy(static s => $"{s.Operation}:{s.ErrorKind}")
            .Select(static g => $"{g.Key} x{g.Count()}"));

    private static object Summarize(IReadOnlyList<Batch11OpSample> samples, string school)
    {
        var durations = samples.Select(static s => s.DurationMs).ToList();
        return new
        {
            School = school,
            Attempts = samples.Count,
            SuccessRate = Math.Round(Batch11O06Metrics.SuccessRate(samples), 4),
            P50Ms = Round(Batch11O06Metrics.Percentile(durations, 0.50)),
            P95Ms = Round(Batch11O06Metrics.Percentile(durations, 0.95)),
            MaxMs = Round(durations.Count == 0 ? double.NaN : durations.Max()),
            ByOperation = samples
                .GroupBy(static s => s.Operation)
                .OrderBy(static g => g.Key, StringComparer.Ordinal)
                .Select(g => new
                {
                    Operation = g.Key,
                    Attempts = g.Count(),
                    Failures = g.Count(static s => !s.Success),
                    P95Ms = Round(Batch11O06Metrics.Percentile(g.Select(static s => s.DurationMs).ToList(), 0.95)),
                    ErrorKinds = g.Where(static s => !s.Success)
                        .GroupBy(static s => s.ErrorKind)
                        .Select(e => new { Error = e.Key, Count = e.Count() })
                        .ToArray(),
                })
                .ToArray(),
        };
    }

    private static double Round(double value) => double.IsNaN(value) ? -1 : Math.Round(value, 1);

    private sealed class Batch11MutableCredentials : ITenantCredentialResolver
    {
        private readonly Dictionary<(string Cluster, string Reference, long Version), string> _map = [];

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
