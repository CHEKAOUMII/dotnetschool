using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave 9 task 7 (physical WAL recovery experiment): REAL HTTP (Kestrel on
/// 127.0.0.1, temporary port) before and after a PHYSICAL point-in-time
/// recovery (pg_basebackup + archived WAL replay to a recovery target time)
/// of a PostgreSQL 19 cluster holding a full migrated registry and two
/// synthetic school databases, using the same SyntheticSchoolHost composition
/// and MultiSchoolFixture provisioning as the wave-7/8 logical-restore HTTP
/// test (Batch11HttpAfterWalRestoreTests).
/// <para>
/// The source cluster/lab are created by
/// .scratch/multi-school/wave-9/recovery-experiment/run-wal-recovery-experiment.ps1
/// (loopback SCRAM, wal_level=replica, archive_command). This test requires
/// that lab: PENCIL2_WAVE9_WORK_DIR and PENCIL2_WAVE9_ARCHIVE_DIR must point
/// inside it (the wave-10 runbook driver sets the PENCIL2_WAVE10_* aliases,
/// which this test accepts first), and PENCIL2_TEST_PG_BIN must provide
/// pg_basebackup/pg_ctl/pg_verifybackup. Missing lab configuration fails
/// explicitly (never skips into a false pass). Nothing here is production
/// code; the restored lab cluster is stopped and the whole lab directory
/// is deleted by the driver after pg_verifybackup and WAL-segment hashing.
/// No operational acceptance is claimed and no D03 judgment is made;
/// D01-D08 stay open.
/// </para>
/// <para>
/// Wave-10 path-7 extension (runbook experiment): synthetic permanent-file
/// trees are kept per database (registry, schools A and B). A file written
/// before the recovery target must be present after restore with the exact
/// pre-target snapshot count and SHA-256 fingerprint; a file written after
/// the target must be absent from the restored trees. WAL replay cannot
/// replay filesystem files, so each restored-target tree is replaced by
/// its at-target snapshot (the documented operator contract) and then
/// proven with the manifest; the live school-A source tree is never
/// touched. Separate phase durations in milliseconds are reported:
/// backupMs (pg_basebackup), restoreStartMs (pg_ctl start only),
/// restoreUntilReadyMs (start through promotion), pgVerifyBackupMs,
/// invalidateMs (generation bump through the stale-session 401) and
/// filesVerifyMs (file-tree manifest verification).
/// </para>
/// <para>
/// Sequence: HTTP login/read/write in schools A and B on the source cluster
/// host; pg_basebackup (plain, SHA256 manifest); recovery target captured;
/// WAL switched/archived; post-target HTTP writes in B (lost in restore) and
/// A (source continuity); physical replay into a separate restored cluster
/// (restore_command + recovery_target_time + promote); operator bump of
/// school B AccessGeneration in the RESTORED registry (trigger-enforced);
/// pre-restore B session rejected 401 over HTTP on a new host bound to the
/// restored cluster; fresh B login reads pre-target data, writes and reads
/// back; school A on the source host unaffected (session, generation,
/// post-target row, new write), and the restored A snapshot is the
/// target-time snapshot (pre present, post absent).
/// </para>
/// </summary>
public sealed class Wave9WalRecoveryExperimentTests(ITestOutputHelper output)
{
    private const string Year = "2026/2027";
    private const string Password = "Synthetic-Wave9-WalRecovery-902!";
    private const string NameA = "أحمد التجريبي";
    private const string NameB = "سلمى التجريبية";
    private const string CodeA = "DEMO-A";
    private const string CodeB = "DEMO-B";

    private readonly ITestOutputHelper _output = output;

    private sealed record RoutingState(string DatabaseName, long AccessGeneration);

    private sealed record FileManifestEntry(string RelativePath, long SizeBytes, string Sha256Hex);

    [MultiSchoolPostgreSqlFact]
    public async Task HttpLoginReadWriteAfterPhysicalWalRestoreOfSchoolBWhileSchoolAUnaffected()
    {
        string workDir = RequireLabDirectory("PENCIL2_WAVE10_WORK_DIR", "PENCIL2_WAVE9_WORK_DIR");
        string archiveDir = RequireLabDirectory("PENCIL2_WAVE10_ARCHIVE_DIR", "PENCIL2_WAVE9_ARCHIVE_DIR");
        Directory.CreateDirectory(workDir);
        string baseBackupDir = Path.Combine(workDir, "base-backup");
        string restoredDataDir = Path.Combine(workDir, "restored-data");
        string helpersDir = Path.Combine(workDir, "helpers");
        Directory.CreateDirectory(helpersDir);

        string pgBasebackup = RequirePgTool("pg_basebackup");
        string pgCtl = RequirePgTool("pg_ctl");
        string pgVerifybackup = RequirePgTool("pg_verifybackup");

        // Wave-10 runbook extension: synthetic permanent-file trees, one per
        // database (registry, school B, school A). Before-target files are
        // fingerprinted now; their at-target snapshots and manifests are
        // taken below at the recovery target.
        string filesRegistryRoot = Path.Combine(workDir, "files-registry");
        string filesSchoolBRoot = Path.Combine(workDir, "files-school-b");
        string filesSchoolARoot = Path.Combine(workDir, "files-school-a");
        foreach (string treeRoot in new[] { filesRegistryRoot, filesSchoolBRoot, filesSchoolARoot })
        {
            Directory.CreateDirectory(treeRoot);
        }
        FileManifestEntry registryBeforePrint = WriteTextFile(filesRegistryRoot, "registry-before.txt",
            "synthetic registry before-target evidence (wave10 runbook)\n");
        FileManifestEntry schoolBBeforePrint = WriteBinaryFile(filesSchoolBRoot, "evidence-before.bin",
            SyntheticBytes("school-b-before"));
        FileManifestEntry schoolABeforePrint = WriteBinaryFile(filesSchoolARoot, "evidence-before.bin",
            SyntheticBytes("school-a-before"));

        MultiSchoolFixture? db = null;
        WebApplication? host1 = null;
        WebApplication? host2 = null;
        HttpClient? httpA = null;
        HttpClient? httpB = null;
        HttpClient? httpStaleB = null;
        HttpClient? httpFreshB = null;
        HttpClient? httpRestoredA = null;
        var storageRoots = new List<DirectoryInfo>();
        bool restoredStarted = false;
        bool restoredStopped = false;

        try
        {
            db = await MultiSchoolFixture.CreateAsync();
            var credentials1 = new MutableCredentials();
            credentials1.Set("synthetic", "ref-a", 1, db.SchoolA);
            credentials1.Set("synthetic", "ref-b", 1, db.SchoolB);

            int port1 = FreeLoopbackPort();
            var root1 = Directory.CreateTempSubdirectory("pencil2-w9wal-host1-");
            storageRoots.Add(root1);
            host1 = await OpenHostAsync(
                db.RegistryReader, credentials1, root1.FullName, port1,
                registerTenants: true, prepareSchools: db);
            string uri1 = $"http://127.0.0.1:{port1}/";

            httpA = NewHttpClient(uri1);
            httpB = NewHttpClient(uri1);
            var pilotA = await LoginSchoolAsync(httpA, CodeA, db.IdA);
            var pilotB = await LoginSchoolAsync(httpB, CodeB, db.IdB);
            string? preRestoreTokenB = pilotB.SessionToken;
            Assert.False(string.IsNullOrWhiteSpace(preRestoreTokenB));

            var beforeDate = new DateOnly(2026, 12, 8);
            var afterDate = new DateOnly(2026, 12, 9);
            var postRestoreDate = new DateOnly(2026, 12, 10);

            // Pre-target HTTP writes (committed before the recovery target).
            await SaveAbsenceAsync(pilotA, "w9wal-a-before", hours: 1, beforeDate);
            await SaveAbsenceAsync(pilotB, "w9wal-b-before", hours: 1, beforeDate);
            RoutingState routingA0 = await ReadRoutingAsync(db.RegistryAdmin, db.IdA);
            RoutingState routingB0 = await ReadRoutingAsync(db.RegistryAdmin, db.IdB);
            Assert.Equal(db.SchoolADatabaseName, routingA0.DatabaseName);
            Assert.Equal(db.SchoolBDatabaseName, routingB0.DatabaseName);

            // Physical base backup of the whole source cluster (all databases
            // and roles), plain format with a SHA256 manifest.
            long backupMs = await RunToolTimedAsync(
                pgBasebackup, BaseBackupArguments(db.AdminA, baseBackupDir),
                PgPassword(db.AdminA), "pg_basebackup (wave9 WAL experiment)");
            Assert.True(File.Exists(Path.Combine(baseBackupDir, "backup_label")));
            Assert.True(File.Exists(Path.Combine(baseBackupDir, "backup_manifest")));

            // At-target permanent-file snapshots + manifests (taken at the
            // same logical point as the database recovery target).
            string filesRegistrySnapshot = Path.Combine(workDir, "files-registry-at-target");
            string filesSchoolBSnapshot = Path.Combine(workDir, "files-school-b-at-target");
            string filesSchoolASnapshot = Path.Combine(workDir, "files-school-a-at-target");
            CopyDirectory(filesRegistryRoot, filesRegistrySnapshot);
            CopyDirectory(filesSchoolBRoot, filesSchoolBSnapshot);
            CopyDirectory(filesSchoolARoot, filesSchoolASnapshot);
            IReadOnlyList<FileManifestEntry> registryTargetManifest = ComputeTreeManifest(filesRegistrySnapshot);
            IReadOnlyList<FileManifestEntry> schoolBTargetManifest = ComputeTreeManifest(filesSchoolBSnapshot);
            IReadOnlyList<FileManifestEntry> schoolATargetManifest = ComputeTreeManifest(filesSchoolASnapshot);
            Assert.Equal(new[] { registryBeforePrint }, registryTargetManifest);
            Assert.Equal(new[] { schoolBBeforePrint }, schoolBTargetManifest);
            Assert.Equal(new[] { schoolABeforePrint }, schoolATargetManifest);

            // Recovery target: after the pre-target commits, before post writes.
            string targetTimeText = await ScalarStringAsync(db.AdminB,
                "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS.US') || '+00'");
            await ExecuteAsync(db.AdminA, "CHECKPOINT");
            await SwitchWalAndWaitAsync(db.AdminA, archiveDir);

            // Post-target permanent files (must be absent from restored trees).
            FileManifestEntry registryAfterPrint = WriteTextFile(filesRegistryRoot, "registry-after.txt",
                "synthetic registry after-target evidence (must be absent after restore)\n");
            FileManifestEntry schoolBAfterPrint = WriteBinaryFile(filesSchoolBRoot, "evidence-after.bin",
                SyntheticBytes("school-b-after"));
            FileManifestEntry schoolAAfterPrint = WriteBinaryFile(filesSchoolARoot, "evidence-after.bin",
                SyntheticBytes("school-a-after"));
            Assert.Contains(registryAfterPrint, ComputeTreeManifest(filesRegistryRoot));
            Assert.Contains(schoolBAfterPrint, ComputeTreeManifest(filesSchoolBRoot));

            // Post-target HTTP writes: B's must be absent after replay; A keeps going.
            await SaveAbsenceAsync(pilotB, "w9wal-b-after", hours: 2, afterDate);
            await SaveAbsenceAsync(pilotA, "w9wal-a-after", hours: 1, afterDate);
            Assert.Equal(2.0, Assert.Single(
                (await pilotB.GetDailyAbsencesScreenAsync(Year, "1APIC-1", afterDate)).AbsenceDays).Hours);
            await ExecuteAsync(db.AdminA, "CHECKPOINT");
            await SwitchWalAndWaitAsync(db.AdminA, archiveDir);

            // Physical restore: copy the base backup, replay archived WAL to
            // the target time, promote. Restored cluster on its own port.
            int restorePort = FreeLoopbackPort();
            string restoreHelper = WriteRestoreHelper(helpersDir);
            CopyDirectory(baseBackupDir, restoredDataDir);
            string pidPath = Path.Combine(restoredDataDir, "postmaster.pid");
            if (File.Exists(pidPath)) { File.Delete(pidPath); }
            File.AppendAllText(Path.Combine(restoredDataDir, "postgresql.conf"), string.Join(
                Environment.NewLine,
                "",
                "# BEGIN pencil2-wave9-wal-experiment restored cluster (synthetic lab only)",
                $"port = {restorePort.ToString(CultureInfo.InvariantCulture)}",
                "listen_addresses = '127.0.0.1'",
                "archive_mode = off",
                $"restore_command = 'call \"{Slash(restoreHelper)}\" \"%p\" \"%f\" \"{Slash(archiveDir)}\"'",
                $"recovery_target_time = '{targetTimeText}'",
                "recovery_target_action = 'promote'",
                "hot_standby = on",
                "# END pencil2-wave9-wal-experiment",
                ""));
            File.WriteAllText(Path.Combine(restoredDataDir, "recovery.signal"), string.Empty);

            var restoreWatch = Stopwatch.StartNew();
            long restoreStartMs = await RunToolTimedAsync(
                pgCtl,
                ["-D", restoredDataDir, "-l", Path.Combine(workDir, "restored-cluster.log"), "-w", "-t", "120", "start"],
                pgPassword: null, "pg_ctl start restored cluster");
            restoredStarted = true;
            await WaitPromotedAsync(ReplacePort(db.AdminA, restorePort));
            restoreWatch.Stop();
            long restoreUntilReadyMs = restoreWatch.ElapsedMilliseconds;

            // Operator contract on the RESTORED registry: raise B's access
            // generation (the registry trigger accepts an increase and
            // rejects a decrease), so pre-restore B sessions cannot revive.
            string restoredRegistryAdmin = ReplacePort(db.RegistryAdmin, restorePort);
            var invalidateWatch = Stopwatch.StartNew();
            await ExecuteAsync(restoredRegistryAdmin, """
                UPDATE registry.tenants SET access_generation = access_generation + 1
                WHERE tenant_id = @tenant_id
                """, command => command.Parameters.AddWithValue("tenant_id", db.IdB));
            RoutingState routingB1 = await ReadRoutingAsync(restoredRegistryAdmin, db.IdB);
            Assert.True(routingB1.AccessGeneration > routingB0.AccessGeneration);
            Assert.Equal(db.SchoolBDatabaseName, routingB1.DatabaseName);
            RoutingState routingA1Restored = await ReadRoutingAsync(restoredRegistryAdmin, db.IdA);
            Assert.Equal(routingA0.AccessGeneration, routingA1Restored.AccessGeneration);
            Assert.Equal(db.SchoolADatabaseName, routingA1Restored.DatabaseName);

            // New real HTTP host bound to the RESTORED cluster only.
            var credentials2 = new MutableCredentials();
            credentials2.Set("synthetic", "ref-a", 1, ReplacePort(db.SchoolA, restorePort));
            credentials2.Set("synthetic", "ref-b", 1, ReplacePort(db.SchoolB, restorePort));
            int port2 = FreeLoopbackPort();
            var root2 = Directory.CreateTempSubdirectory("pencil2-w9wal-host2-");
            storageRoots.Add(root2);
            host2 = await OpenHostAsync(
                ReplacePort(db.RegistryReader, restorePort), credentials2, root2.FullName, port2,
                registerTenants: false, prepareSchools: null);
            string uri2 = $"http://127.0.0.1:{port2}/";

            // Pre-restore B session token transplanted onto the restored host
            // is rejected (401): the bumped generation fences it.
            httpStaleB = NewHttpClient(uri2);
            var stalePilotB = new Pencil2HttpPilotClient(httpStaleB)
            {
                AppVersion = Pencil2HttpHeaders.SyntheticTenantVersion,
                SchoolCode = CodeB,
                SessionToken = preRestoreTokenB,
            };
            Pencil2ApiException rejected = await Assert.ThrowsAsync<Pencil2ApiException>(
                () => stalePilotB.GetMeAsync());
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            invalidateWatch.Stop();
            long invalidateMs = invalidateWatch.ElapsedMilliseconds;

            // Fresh B login on the restored cluster: pre-target present,
            // post-target absent, tenant identity is B, then write+read back.
            httpFreshB = NewHttpClient(uri2);
            var pilotB2 = await LoginSchoolAsync(httpFreshB, CodeB, db.IdB);
            Assert.Equal(NameB, Assert.Single(
                (await pilotB2.ListStudentsAsync(new(Year))).Items).FullName);
            Assert.Equal(1.0, Assert.Single(
                (await pilotB2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", beforeDate)).AbsenceDays).Hours);
            Assert.Empty(
                (await pilotB2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", afterDate)).AbsenceDays);
            await SaveAbsenceAsync(pilotB2, "w9wal-b-post-restore", hours: 1, postRestoreDate);
            Assert.Equal(1.0, Assert.Single(
                (await pilotB2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", postRestoreDate)).AbsenceDays).Hours);

            // Restored A snapshot (same replay point): fresh login works,
            // pre-target present, post-target absent, identity is A, and B's
            // student never appears under A (isolation).
            httpRestoredA = NewHttpClient(uri2);
            var pilotA2 = await LoginSchoolAsync(httpRestoredA, CodeA, db.IdA);
            Assert.Equal(NameA, Assert.Single(
                (await pilotA2.ListStudentsAsync(new(Year))).Items).FullName);
            Assert.Equal(1.0, Assert.Single(
                (await pilotA2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", beforeDate)).AbsenceDays).Hours);
            Assert.Empty(
                (await pilotA2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", afterDate)).AbsenceDays);

            // Wave-10 file-tree restore (operator contract): replace each
            // restored-target tree with its at-target snapshot, then prove
            // count + SHA-256 manifest equality and after-file absence.
            // School A's live tree on the source is never touched.
            var filesVerifyWatch = Stopwatch.StartNew();
            RestoreTree(filesRegistrySnapshot, filesRegistryRoot);
            RestoreTree(filesSchoolBSnapshot, filesSchoolBRoot);
            IReadOnlyList<FileManifestEntry> restoredRegistryManifest = ComputeTreeManifest(filesRegistryRoot);
            IReadOnlyList<FileManifestEntry> restoredSchoolBManifest = ComputeTreeManifest(filesSchoolBRoot);
            Assert.Equal(registryTargetManifest, restoredRegistryManifest);
            Assert.Equal(schoolBTargetManifest, restoredSchoolBManifest);
            Assert.Equal(registryBeforePrint, Assert.Single(restoredRegistryManifest));
            Assert.Equal(schoolBBeforePrint, Assert.Single(restoredSchoolBManifest));
            Assert.False(File.Exists(Path.Combine(filesRegistryRoot, "registry-after.txt")));
            Assert.False(File.Exists(Path.Combine(filesSchoolBRoot, "evidence-after.bin")));
            Assert.Equal(schoolATargetManifest, ComputeTreeManifest(filesSchoolASnapshot));
            Assert.False(File.Exists(Path.Combine(filesSchoolASnapshot, "evidence-after.bin")));
            IReadOnlyList<FileManifestEntry> liveSchoolAManifest = ComputeTreeManifest(filesSchoolARoot);
            Assert.Equal(2, liveSchoolAManifest.Count);
            Assert.Contains(schoolABeforePrint, liveSchoolAManifest);
            Assert.Contains(schoolAAfterPrint, liveSchoolAManifest);
            filesVerifyWatch.Stop();
            long filesVerifyMs = filesVerifyWatch.ElapsedMilliseconds;

            // DB-level counts on the restored cluster: B has pre + post-restore
            // rows only (2); the source B still has pre + post-target (2).
            string restoredAdminB = ReplacePort(db.AdminB, restorePort);
            Assert.Equal(db.IdB, await ScalarGuidAsync(restoredAdminB,
                "SELECT tenant_id FROM school_identity.identity"));
            Assert.Equal(2L, await ScalarLongAsync(restoredAdminB,
                "SELECT count(*) FROM absence_days WHERE student_code = '100'"));
            Assert.Equal(2L, await ScalarLongAsync(db.AdminB,
                "SELECT count(*) FROM absence_days WHERE student_code = '100'"));

            // File integrity of the base backup actually replayed.
            var pgVerifyWatch = Stopwatch.StartNew();
            int verifyExit = await RunToolAsync(pgVerifybackup, [baseBackupDir], pgPassword: null);
            pgVerifyWatch.Stop();
            long pgVerifyBackupMs = pgVerifyWatch.ElapsedMilliseconds;
            Assert.Equal(0, verifyExit);
            int archivedSegments = Directory.GetFiles(archiveDir).Length;
            Assert.True(archivedSegments >= 2, "Expected at least two archived WAL segments.");

            // School A continuity on the untouched SOURCE host/cluster:
            // session still valid, generation unchanged there, post-target
            // row present, and a new write succeeds.
            RoutingState routingASourceNow = await ReadRoutingAsync(db.RegistryAdmin, db.IdA);
            Assert.Equal(routingA0.AccessGeneration, routingASourceNow.AccessGeneration);
            Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);
            Assert.Equal(1.0, Assert.Single(
                (await pilotA.GetDailyAbsencesScreenAsync(Year, "1APIC-1", afterDate)).AbsenceDays).Hours);
            await SaveAbsenceAsync(pilotA, "w9wal-a-post-restore", hours: 1, postRestoreDate);
            Assert.Equal(1.0, Assert.Single(
                (await pilotA.GetDailyAbsencesScreenAsync(Year, "1APIC-1", postRestoreDate)).AbsenceDays).Hours);

            _output.WriteLine(
                "wave9-wal-experiment wave10-wal-runbook-experiment restoreKind=physical-pg_basebackup+WAL-replay "
                + "generationB {0}->{1} generationA-source={2} generationA-restored={3} "
                + "backupMs={4} restoreStartMs={5} restoreUntilReadyMs={6} pgVerifybackupExit={7} pgVerifyBackupMs={8} invalidateMs={9} filesVerifyMs={10} archivedSegments={11} "
                + "filesRegistryCount={12} filesRegistryBeforeSha256={13} filesSchoolBCount={14} filesSchoolBBeforeSha256={15} filesSchoolABeforeSha256={16} "
                + "preTargetPresent=true postTargetAbsentInRestored=true staleSession401=true "
                + "freshLoginReadWrite=true restoredASnapshotAtTarget=true schoolA-sourceUnaffected=true "
                + "registryRestoredAtTarget=true registryFilesRestoredAtTarget=true schoolFilesRestoredAtTarget=true sourceSchoolAFilesUnaffected=true "
                + "simulationOnly=true acceptedForOperations=false d03Judgment=none-pending",
                routingB0.AccessGeneration, routingB1.AccessGeneration,
                routingA0.AccessGeneration, routingA1Restored.AccessGeneration,
                backupMs, restoreStartMs, restoreUntilReadyMs, verifyExit, pgVerifyBackupMs,
                invalidateMs, filesVerifyMs, archivedSegments,
                restoredRegistryManifest.Count, registryBeforePrint.Sha256Hex,
                restoredSchoolBManifest.Count, schoolBBeforePrint.Sha256Hex, schoolABeforePrint.Sha256Hex);
        }
        finally
        {
            httpRestoredA?.Dispose();
            httpFreshB?.Dispose();
            httpStaleB?.Dispose();
            httpA?.Dispose();
            httpB?.Dispose();
            if (host2 is not null) { await host2.DisposeAsync(); }
            if (host1 is not null) { await host1.DisposeAsync(); }

            if (restoredStarted && !restoredStopped)
            {
                try
                {
                    restoredStopped = await RunToolAsync(
                        pgCtl, ["-D", restoredDataDir, "-m", "fast", "-w", "-t", "60", "stop"],
                        pgPassword: null) == 0;
                }
                catch (Exception)
                {
                    // Best-effort stop in finally; the driver verifies the
                    // restored cluster is stopped before deleting the lab.
                }
            }

            foreach (DirectoryInfo root in storageRoots)
            {
                try { root.Delete(recursive: true); } catch (IOException) { /* best-effort */ }
            }

            if (db is not null) { await db.DisposeAsync(); }
            // workDir (base backup, restored data, logs) is deliberately kept:
            // the driver script verifies and hashes it, then deletes the lab.
        }
    }

    // ------------------------------------------------------------------
    // Real loopback HTTP host (SyntheticSchoolHost, Kestrel not TestServer)
    // ------------------------------------------------------------------

    private static async Task<WebApplication> OpenHostAsync(
        string registryReader, MutableCredentials credentials, string storageRoot, int port,
        bool registerTenants, MultiSchoolFixture? prepareSchools)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}");
        builder.Configuration["InputProtection:DeploymentId"] = Guid.NewGuid().ToString();
        builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        builder.Configuration["InputProtection:Enabled:students-movement"] = "true";
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(new FixedClock());
        var host = SyntheticSchoolHost.Build(builder, registryReader, credentials, storageRoot);
        try
        {
            await host.StartAsync();
            if (registerTenants && prepareSchools is not null)
            {
                await RegisterAsync(prepareSchools.RegistryAdmin, prepareSchools.IdA, CodeA, prepareSchools.SchoolA, "ref-a");
                await RegisterAsync(prepareSchools.RegistryAdmin, prepareSchools.IdB, CodeB, prepareSchools.SchoolB, "ref-b");
                string hash = host.Services.GetRequiredService<IPasswordHasher>().Hash(Password);
                await PrepareSchoolAsync(prepareSchools.AdminA, NameA, "logo-a", hash);
                await PrepareSchoolAsync(prepareSchools.AdminB, NameB, "logo-b", hash);
            }
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static HttpClient NewHttpClient(string baseAddress) => new()
    {
        BaseAddress = new Uri(baseAddress, UriKind.Absolute),
    };

    private static async Task PrepareSchoolAsync(string admin, string name, string logo, string hash)
    {
        await SeedAsync(admin, name, logo);
        await using (var school = Pencil2DbContextFactory.CreatePostgreSql(admin).CreateDbContext())
        {
            school.EducationSubjects.Add(new Pencil2.Domain.Lookups.EducationSubject
                { SubjectCode = "math", LabelAr = "الرياضيات", IsActive = true });
            await school.SaveChangesAsync();
        }

        await ExecuteAsync(admin, """
            UPDATE users SET password_hash=@hash WHERE id=1;
            INSERT INTO school_identity(key,value) VALUES ('school_name',@name),('logo_base64',@logo)
            """, command =>
        {
            command.Parameters.AddWithValue("hash", hash);
            command.Parameters.AddWithValue("name", name);
            command.Parameters.AddWithValue("logo",
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(logo)));
        });
    }

    private static async Task SeedAsync(string admin, string student, string logo)
    {
        await ExecuteAsync(admin, """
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
            """, command =>
        {
            command.Parameters.AddWithValue("student", student);
            command.Parameters.AddWithValue("logo", logo);
            command.Parameters.AddWithValue("now", "2026-12-13T10:00:00.000Z");
        });
    }

    private static async Task RegisterAsync(
        string admin, Guid id, string code, string school, string reference)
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

    private static async Task<Pencil2HttpPilotClient> LoginSchoolAsync(
        HttpClient http, string code, Guid expectedTenantId)
    {
        var pilot = new Pencil2HttpPilotClient(http)
        {
            AppVersion = Pencil2HttpHeaders.SyntheticTenantVersion,
            SchoolCode = code,
        };
        var response = await pilot.LoginAsync(new("directeur", Password));
        Assert.Equal(expectedTenantId, response.Session.School?.TenantId);
        Assert.Equal(code, response.Session.School?.LoginCode);
        pilot.SetDestination(CycleCodes.Collegial, Year);
        Assert.Equal(response.Session.School, (await pilot.GetMeAsync()).School);
        return pilot;
    }

    private static async Task SaveAbsenceAsync(
        Pencil2HttpPilotClient pilot, string operation, int hours, DateOnly date)
    {
        var row = new DailyAbsenceRowDto("100", AbsenceTypeText.Unjustified,
            hours, false, SlotKey: hours == 1 ? "8-9" : "8-9,9-10");
        await pilot.SaveDailyAbsencesAsync(
            new(Year, "1APIC-1", date, [row], []) { ExpectedDayRows = [] }, operation);
    }

    // ------------------------------------------------------------------
    // Registry / database helpers (parameterised; values never logged)
    // ------------------------------------------------------------------

    private static async Task<RoutingState> ReadRoutingAsync(string registryAdminCs, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(registryAdminCs);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT database_name, access_generation FROM registry.routing WHERE tenant_id = @tenant_id",
            connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new RoutingState(reader.GetString(0), reader.GetInt64(1));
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

    private static async Task<string> ScalarStringAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Assert.IsType<string>(await command.ExecuteScalarAsync());
    }

    private static async Task<long> ScalarLongAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Assert.IsType<long>(await command.ExecuteScalarAsync());
    }

    private static async Task<Guid> ScalarGuidAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Assert.IsType<Guid>(await command.ExecuteScalarAsync());
    }

    private static string ReplacePort(string connectionString, int port)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Port = port, Pooling = false };
        return builder.ConnectionString;
    }

    // ------------------------------------------------------------------
    // WAL archive / physical restore helpers
    // ------------------------------------------------------------------

    private static async Task SwitchWalAndWaitAsync(string adminConnectionString, string archiveDir)
    {
        string segment = await ScalarStringAsync(adminConnectionString,
            "SELECT pg_walfile_name(pg_current_wal_lsn())");
        await ExecuteAsync(adminConnectionString, "SELECT pg_switch_wal()");
        string path = Path.Combine(archiveDir, segment);
        // The archive copy is performed by the server-side archive_command;
        // the archived file's appearance is the observed condition, sampled
        // on a timer (attempts stay bounded at 60 as before).
        TimeSpan archivePollInterval = TimeSpan.FromSeconds(1);
        using var archiveTimer = new PeriodicTimer(archivePollInterval);
        for (int attempt = 0; attempt < 60; attempt++)
        {
            if (File.Exists(path)) { return; }
            await archiveTimer.WaitForNextTickAsync();
        }
        throw new InvalidOperationException(
            $"WAL segment was not archived into the lab archive directory within 60 seconds (segment name withheld).");
    }

    private static async Task WaitPromotedAsync(string adminConnectionString)
    {
        // Promotion has no client-visible notification, so pg_is_in_recovery
        // is the sampled condition (attempts stay bounded at 90 as before).
        TimeSpan promotionPollInterval = TimeSpan.FromSeconds(2);
        using var promotionTimer = new PeriodicTimer(promotionPollInterval);
        for (int attempt = 0; attempt < 90; attempt++)
        {
            try
            {
                string inRecovery = await ScalarStringAsync(adminConnectionString,
                    "SELECT pg_is_in_recovery()::text");
                if (inRecovery is "f" or "false") { return; }
            }
            catch (Exception)
            {
                // Cluster still starting/replaying; keep waiting.
            }
            await promotionTimer.WaitForNextTickAsync();
        }
        throw new InvalidOperationException("Restored cluster did not promote within 180 seconds.");
    }

    private static string WriteRestoreHelper(string helpersDir)
    {
        Directory.CreateDirectory(helpersDir);
        string helper = Path.Combine(helpersDir, "wal-restore.cmd");
        File.WriteAllLines(helper,
        [
            "@echo off",
            "rem %1=%p (restore target) %2=%f (segment) %3=archive dir; missing segment = end of archive",
            "if \"%~3\"==\"\" exit /b 2",
            "if not exist \"%~3\\%~2\" exit /b 1",
            "copy /Y \"%~3\\%~2\" \"%~1\" >nul || exit /b 1",
            "exit /b 0",
        ]);
        return helper;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(directory.Replace(source, destination, StringComparison.Ordinal));
        }
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, file.Replace(source, destination, StringComparison.Ordinal), overwrite: true);
        }
    }

    private static string Slash(string path) => path.Replace('\\', '/');

    // ------------------------------------------------------------------
    // Wave-10 permanent-file trees (synthetic; SHA-256 manifest contract)
    // ------------------------------------------------------------------

    private static FileManifestEntry WriteTextFile(string root, string name, string content)
    {
        string path = Path.Combine(root, name);
        File.WriteAllText(path, content);
        return FingerprintOf(path, name);
    }

    private static FileManifestEntry WriteBinaryFile(string root, string name, byte[] bytes)
    {
        string path = Path.Combine(root, name);
        File.WriteAllBytes(path, bytes);
        return FingerprintOf(path, name);
    }

    private static byte[] SyntheticBytes(string seed)
    {
        byte[] seedBytes = Encoding.UTF8.GetBytes(seed);
        byte[] result = new byte[seedBytes.Length + 256];
        Array.Copy(seedBytes, result, seedBytes.Length);
        for (int value = 0; value < 256; value++)
        {
            result[seedBytes.Length + value] = (byte)value;
        }
        return result;
    }

    private static FileManifestEntry FingerprintOf(string path, string relativePath)
    {
        byte[] bytes = File.ReadAllBytes(path);
        string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return new FileManifestEntry(relativePath.Replace('\\', '/'), bytes.LongLength, sha256);
    }

    private static List<FileManifestEntry> ComputeTreeManifest(string root)
    {
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        var entries = new List<FileManifestEntry>(files.Length);
        foreach (string file in files)
        {
            string relative = Path.GetRelativePath(root, file);
            entries.Add(FingerprintOf(file, relative));
        }
        return entries;
    }

    private static void RestoreTree(string snapshotRoot, string liveRoot)
    {
        if (Directory.Exists(liveRoot))
        {
            Directory.Delete(liveRoot, recursive: true);
        }
        CopyDirectory(snapshotRoot, liveRoot);
    }

    private static string[] BaseBackupArguments(string adminConnectionString, string outputDir)
    {
        (string host, int port, string user) = PgTarget(adminConnectionString);
        return
        [
            "-h", host, "-p", port.ToString(CultureInfo.InvariantCulture),
            "-U", user, "-D", outputDir,
            "-F", "plain", "--manifest-checksums=SHA256", "--checkpoint=fast",
        ];
    }

    private static (string Host, int Port, string User) PgTarget(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        string host = (builder.Host ?? "localhost").Split(',')[0].Trim().Trim('[', ']');
        int port = builder.Port == 0 ? 5432 : builder.Port;
        return (host, port, builder.Username ?? string.Empty);
    }

    private static string? PgPassword(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString).Password;

    // ------------------------------------------------------------------
    // Process tools: explicit failure, passwords only via child environment
    // ------------------------------------------------------------------

    private static async Task<long> RunToolTimedAsync(
        string exe, IReadOnlyList<string> arguments, string? pgPassword, string step)
    {
        var stopwatch = Stopwatch.StartNew();
        int exit = await RunToolAsync(exe, arguments, pgPassword);
        stopwatch.Stop();
        if (exit != 0)
        {
            throw new InvalidOperationException($"{step} failed (exit {exit}).");
        }
        return stopwatch.ElapsedMilliseconds;
    }

    private static async Task<int> RunToolAsync(string exe, IReadOnlyList<string> arguments, string? pgPassword)
    {
        var info = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
        if (pgPassword is not null)
        {
            info.Environment["PGPASSWORD"] = pgPassword;
        }

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("tool did not start.");
        // Deliberately do not read the pipes: a postgres/postmaster grandchild
        // inherits them and a read-to-end would hang (see pitr-restore.ps1).
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(240));
        await process.WaitForExitAsync(timeout.Token);
        return process.ExitCode;
    }

    private static string RequirePgTool(string tool)
    {
        string? found = ResolveToolFile(tool);
        if (found is null)
        {
            Assert.Fail(
                $"PostgreSQL tool '{tool}' is required for the physical WAL experiment and was not found. "
                + "Set PENCIL2_TEST_PG_BIN to the PostgreSQL 19 bin directory, or put the tools on PATH.");
            throw new InvalidOperationException($"{tool} missing.");
        }
        return found;
    }

    private static string? ResolveToolFile(string tool)
    {
        var directories = new List<string>();
        string? configured = Environment.GetEnvironmentVariable("PENCIL2_TEST_PG_BIN");
        if (!string.IsNullOrWhiteSpace(configured)) { directories.Add(configured); }
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(path))
        {
            directories.AddRange(path.Split(Path.PathSeparator));
        }
        string[] candidates = OperatingSystem.IsWindows() ? [tool + ".exe", tool] : [tool];
        foreach (string directory in directories)
        {
            foreach (string candidate in candidates)
            {
                string full = Path.Combine(directory, candidate);
                if (File.Exists(full)) { return full; }
            }
        }
        return null;
    }

    private static string RequireLabDirectory(params string[] variables)
    {
        foreach (string variable in variables)
        {
            string? value = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(value) && Directory.Exists(value))
            {
                return value;
            }
        }
        Assert.Fail(
            "Wave-9/Wave-10 WAL recovery experiment requires the lab driver: set one of "
            + string.Join(" / ", variables)
            + " to an existing directory inside the disposable lab (run-wal-recovery-experiment.ps1 sets them).");
        throw new InvalidOperationException($"{variables[0]} missing.");
    }

    private static int FreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class MutableCredentials : ITenantCredentialResolver
    {
        private readonly Dictionary<(string Cluster, string Reference, long Version), string> _map = [];
        private readonly object _gate = new();

        internal void Set(string cluster, string reference, long version, string connectionString)
        {
            lock (_gate)
            {
                _map[(cluster, reference, version)] = connectionString;
            }
        }

        public Task<string> ResolveAsync(string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_map.TryGetValue((clusterId, credentialRef, credentialVersion), out string? value))
                {
                    return Task.FromResult(value);
                }
            }
            throw new InvalidOperationException();
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
    }
}
