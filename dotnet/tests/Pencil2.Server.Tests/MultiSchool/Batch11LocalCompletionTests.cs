using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Pencil2.Server.Security;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch-11 local completion (wave-6 follow-up): the parts of batch 11 that
/// can be measured locally on an isolated loopback PostgreSQL 19 with
/// synthetic data only. Nothing here grants D03 operational acceptance;
/// timings are recorded as numbers without a pass/fail judgment against the
/// proposed (unapproved) D03 targets.
/// Environment contract (values are never printed):
/// <c>PENCIL2_TEST_PG_BIN</c> (directory with pg_dump/pg_restore, or
/// <c>PENCIL2_TEST_PGDUMP_PATH</c>/<c>PENCIL2_TEST_PGRESTORE_PATH</c>),
/// <c>PENCIL2_TEST_AGE_BIN</c> (directory with age/age-keygen), and either
/// <c>PENCIL2_TEST_AGE_RECIPIENT</c> + <c>PENCIL2_TEST_AGE_KEY_FILE</c> or a
/// throwaway keypair generated in the test's temporary run directory.
/// When this test actually runs (PostgreSQL configured, or required mode),
/// a missing age tool, recipient/key pair, or PostgreSQL client tool fails
/// explicitly: a round-trip test must never pass without the tools.
/// </summary>
public sealed class Batch11LocalCompletionTests(ITestOutputHelper output)
{
    private const string FilesSchema = "pencil2.files.v1";
    private const string AgeRecipientVariable = "PENCIL2_TEST_AGE_RECIPIENT";
    private const string AgeKeyFileVariable = "PENCIL2_TEST_AGE_KEY_FILE";
    private const string AgeBinVariable = "PENCIL2_TEST_AGE_BIN";
    private const int MeasurementRowCount = 50000;

    private static readonly string[] TransientSegments =
    [
        "staged-uploads", "import-previews", "temp-outputs",
    ];

    private readonly ITestOutputHelper _output = output;

    private sealed record AgeEnvironment(string AgePath, string Recipient, string KeyFilePath);

    private sealed record ProbeStats(long RowCount, long SumId, long SumMarkerLength, string Md5);

    private sealed record RoutingRow(string Status, string DatabaseName, long AccessGeneration, long Revision);

    // ------------------------------------------------------------------
    // (a) Full age round-trip: non-empty school B + permanent files,
    //     restored into a separate empty database.
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task AgeRoundTripRestoresNonEmptySchoolDatabaseAndPermanentFilesIntoSeparateEmptyDatabase()
    {
        string runDir = NewTempDirectory("pencil2-b11lc-run-");
        string storageDir = NewTempDirectory("pencil2-b11lc-storage-");
        string restoredStorageDir = NewTempDirectory("pencil2-b11lc-restored-");
        string? restoredDatabase = null;
        MultiSchoolFixture? db = null;
        try
        {
            AgeEnvironment age = PrepareAgeEnvironment(runDir);
            (string pgDump, string pgRestore) = RequirePgTools();

            db = await MultiSchoolFixture.CreateAsync();
            string maintenanceCs = MaintenanceConnectionString(db);
            restoredDatabase = ScratchDatabaseName();

            await CreateProbeTableAsync(db.AdminB, "public.b11lc_probe");
            await ExecuteAsync(db.AdminB, """
                INSERT INTO public.b11lc_probe (id, marker)
                SELECT g, 'b11lc-school-b-' || g FROM generate_series(1, 2000) AS g
                """);
            ProbeStats sourceStats = await ProbeStatsAsync(db.AdminB, "public.b11lc_probe");
            Assert.Equal(2000, sourceStats.RowCount);

            WriteSyntheticFile(storageDir, db.IdB, "evidence/logo-synthetic.txt", "synthetic-logo-contents");
            WriteSyntheticFile(storageDir, db.IdB, "evidence/sub/report-synthetic.txt", "synthetic-report-contents");
            WriteSyntheticFile(storageDir, db.IdB, "staged-uploads/synthetic.tmp", "transient-must-not-be-manifested");

            string plainDump = Path.Combine(runDir, "school-b.dump");
            string archivePath = Path.Combine(runDir, "school-b.dump.age");
            string decryptedDump = Path.Combine(runDir, "school-b.decrypted.dump");
            string filesManifestPath = archivePath + ".files.json";

            BuildFilesManifest(db.IdB, storageDir, filesManifestPath);
            Assert.Empty(ValidateFilesManifest(filesManifestPath, storageDir, db.IdB));
            string filesText = await File.ReadAllTextAsync(filesManifestPath);
            Assert.Contains("evidence/logo-synthetic.txt", filesText);
            Assert.DoesNotContain("staged-uploads", filesText);
            AssertNoSecrets(filesText, db, "files manifest");

            await RunToolTimedAsync(pgDump, PgDumpArguments(db.AdminB, db.SchoolBDatabaseName, plainDump),
                PgPassword(db.AdminB), "pg_dump (school B)");
            string plaintextSha = Sha256File(plainDump);

            await RunToolTimedAsync(age.AgePath,
                ["-r", age.Recipient, "-o", archivePath, plainDump], null, "age encryption");
            Assert.True(File.Exists(archivePath) && new FileInfo(archivePath).Length > 0);
            string archiveSha = Sha256File(archivePath);
            WriteAndVerifySidecar(archivePath, archiveSha);

            // Corrupted ciphertext must be rejected by age decryption.
            string corruptArchive = Path.Combine(runDir, "corrupted.dump.age");
            string corruptOutput = Path.Combine(runDir, "corrupted.dump");
            FlipMiddleByte(archivePath, corruptArchive);
            int corruptExit = await RunToolAsync(age.AgePath,
                ["-d", "-i", age.KeyFilePath, "-o", corruptOutput, corruptArchive], null);
            Assert.NotEqual(0, corruptExit);
            if (File.Exists(corruptOutput))
            {
                File.Delete(corruptOutput);
            }

            await RunToolTimedAsync(age.AgePath,
                ["-d", "-i", age.KeyFilePath, "-o", decryptedDump, archivePath], null, "age decryption");
            Assert.Equal(plaintextSha, Sha256File(decryptedDump));

            await CreateScratchDatabaseAsync(maintenanceCs, restoredDatabase);
            string restoredAdminCs = WithDatabase(db.AdminB, restoredDatabase);
            await RunToolTimedAsync(pgRestore, PgRestoreArguments(restoredAdminCs, restoredDatabase, decryptedDump),
                PgPassword(restoredAdminCs), "pg_restore (school B)");

            ProbeStats restoredStats = await ProbeStatsAsync(restoredAdminCs, "public.b11lc_probe");
            Assert.Equal(sourceStats, restoredStats);
            Assert.Equal(db.IdB, await ScalarGuidAsync(restoredAdminCs, "SELECT tenant_id FROM school_identity.identity"));

            // Permanent files: copy only the manifested files into the
            // restored storage and verify every fingerprint there.
            CopyManifestedFiles(filesManifestPath, storageDir, restoredStorageDir, db.IdB);
            Assert.Empty(ValidateFilesManifest(filesManifestPath, restoredStorageDir, db.IdB));
            Assert.False(File.Exists(Path.Combine(
                restoredStorageDir, db.IdB.ToString("N"), "staged-uploads", "synthetic.tmp")));

            _output.WriteLine(
                "age-roundtrip rows={0} restoredRows={1} plaintextSha256={2} archiveSha256={3} archiveSizeBytes={4} "
                + "schoolIdentityMatch=true permanentFilesVerified=2 corruptionRejected=true simulationOnly=true acceptedForOperations=false",
                sourceStats.RowCount, restoredStats.RowCount, plaintextSha, archiveSha,
                new FileInfo(archivePath).Length);
        }
        finally
        {
            if (restoredDatabase is not null && db is not null)
            {
                await DropScratchDatabaseQuietAsync(MaintenanceConnectionString(db), restoredDatabase);
            }

            if (db is not null)
            {
                await db.DisposeAsync();
            }

            DeleteDirectory(runDir);
            DeleteDirectory(storageDir);
            DeleteDirectory(restoredStorageDir);
        }
    }

    // ------------------------------------------------------------------
    // (b) After a point-in-time (logical snapshot) restore of school B:
    //     the pre-restore session is rejected by the real session store
    //     once the live registry generation has moved, the restored row
    //     itself survives the restore, and healthy school A keeps working.
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task PointInTimeRestoreInvalidatesPreRestoreSessionByAccessGenerationWhileHealthySchoolKeepsWorking()
    {
        string runDir = NewTempDirectory("pencil2-b11lc-pitr-");
        string? restoredDatabase = null;
        MultiSchoolFixture? db = null;
        try
        {
            (string pgDump, string pgRestore) = RequirePgTools();
            db = await MultiSchoolFixture.CreateAsync();
            string maintenanceCs = MaintenanceConnectionString(db);
            string suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            string codeA = "B11LC-A-" + suffix;
            string codeB = "B11LC-B-" + suffix;
            restoredDatabase = ScratchDatabaseName();

            await InsertRegistryTenantAsync(db, db.IdA, codeA, db.SchoolADatabaseName);
            await InsertRegistryTenantAsync(db, db.IdB, codeB, db.SchoolBDatabaseName);
            RoutingRow routingA = await ReadRoutingAsync(db.RegistryAdmin, db.IdA);
            RoutingRow routingB = await ReadRoutingAsync(db.RegistryAdmin, db.IdB);
            Assert.Equal("Active", routingA.Status);
            Assert.Equal("Active", routingB.Status);

            await CreateProbeTableAsync(db.AdminA, "public.b11lc_probe");
            await CreateProbeTableAsync(db.AdminB, "public.b11lc_probe");
            await ExecuteAsync(db.AdminB,
                "INSERT INTO public.b11lc_probe (id, marker) VALUES (1, 'b-before-target')");
            await ExecuteAsync(db.AdminA,
                "INSERT INTO public.b11lc_probe (id, marker) VALUES (1, 'a-before-target')");

            string rawTokenB = "b11lc-synthetic-session-b-" + Guid.NewGuid().ToString("N");
            string rawTokenA = "b11lc-synthetic-session-a-" + Guid.NewGuid().ToString("N");
            string hashB = TokenHash(rawTokenB);
            string hashA = TokenHash(rawTokenA);
            await InsertSessionRowAsync(db.AdminB, hashB, db.IdB, routingB.AccessGeneration);
            await InsertSessionRowAsync(db.AdminA, hashA, db.IdA, routingA.AccessGeneration);

            // Both sessions are genuinely valid at the recovery target,
            // proven by the production session store (not a test copy).
            Assert.NotNull(await ValidateSessionAsync(
                db.AdminB, db.SchoolBDatabaseName, db.IdB, routingB.AccessGeneration, routingB.Revision, rawTokenB));
            Assert.NotNull(await ValidateSessionAsync(
                db.AdminA, db.SchoolADatabaseName, db.IdA, routingA.AccessGeneration, routingA.Revision, rawTokenA));

            // Recovery target: logical snapshot of school B taken here.
            string snapshotDump = Path.Combine(runDir, "school-b-target.dump");
            await RunToolTimedAsync(pgDump, PgDumpArguments(db.AdminB, db.SchoolBDatabaseName, snapshotDump),
                PgPassword(db.AdminB), "pg_dump (point-in-time target)");

            // Post-target writes: B must lose them in the restore, A keeps its own.
            await ExecuteAsync(db.AdminB,
                "INSERT INTO public.b11lc_probe (id, marker) VALUES (2, 'b-after-target')");
            await ExecuteAsync(db.AdminA,
                "INSERT INTO public.b11lc_probe (id, marker) VALUES (2, 'a-after-target')");

            await CreateScratchDatabaseAsync(maintenanceCs, restoredDatabase);
            string restoredAdminCs = WithDatabase(db.AdminB, restoredDatabase);
            await RunToolTimedAsync(pgRestore, PgRestoreArguments(restoredAdminCs, restoredDatabase, snapshotDump),
                PgPassword(restoredAdminCs), "pg_restore (point-in-time)");

            // The restored database is exactly the target state.
            Assert.Equal(1, await ProbeIdCountAsync(restoredAdminCs, 1));
            Assert.Equal(0, await ProbeIdCountAsync(restoredAdminCs, 2));
            Assert.Equal(2, await ProbeRowCountAsync(db.AdminB));
            Assert.Equal(db.IdB, await ScalarGuidAsync(restoredAdminCs, "SELECT tenant_id FROM school_identity.identity"));
            Assert.Equal(1, await SessionCountByHashAsync(restoredAdminCs, hashB));

            // The pre-restore session row survived the restore and is still
            // valid under its original generation...
            Assert.NotNull(await ValidateSessionAsync(
                restoredAdminCs, restoredDatabase, db.IdB, routingB.AccessGeneration, routingB.Revision, rawTokenB));

            // ...but the operator contract after a restore raises the live
            // registry generation, and then the real session store rejects it.
            int bumped = await ExecuteWithCountAsync(db.RegistryAdmin, """
                UPDATE registry.tenants SET access_generation = @generation
                WHERE tenant_id = @tenant_id AND access_generation = @expected
                """, command =>
            {
                command.Parameters.AddWithValue("generation", routingB.AccessGeneration + 1);
                command.Parameters.AddWithValue("tenant_id", db.IdB);
                command.Parameters.AddWithValue("expected", routingB.AccessGeneration);
            });
            Assert.Equal(1, bumped);
            RoutingRow liveB = await ReadRoutingAsync(db.RegistryAdmin, db.IdB);
            Assert.Equal(routingB.AccessGeneration + 1, liveB.AccessGeneration);
            Assert.Null(await ValidateSessionAsync(
                restoredAdminCs, restoredDatabase, db.IdB, liveB.AccessGeneration, liveB.Revision, rawTokenB));

            // Operator invalidation deletes the pre-restore session row in
            // the restored database; school A is untouched and still works.
            await ExecuteAsync(restoredAdminCs,
                "DELETE FROM server_sessions WHERE token_hash = @token_hash",
                command => command.Parameters.AddWithValue("token_hash", hashB));
            Assert.Equal(0, await SessionCountByHashAsync(restoredAdminCs, hashB));

            RoutingRow liveA = await ReadRoutingAsync(db.RegistryAdmin, db.IdA);
            Assert.Equal(routingA.AccessGeneration, liveA.AccessGeneration);
            Assert.NotNull(await ValidateSessionAsync(
                db.AdminA, db.SchoolADatabaseName, db.IdA, liveA.AccessGeneration, liveA.Revision, rawTokenA));
            await ExecuteAsync(db.AdminA,
                "INSERT INTO public.b11lc_probe (id, marker) VALUES (3, 'a-after-restore')");
            Assert.Equal(3, await ProbeRowCountAsync(db.AdminA));
            Assert.Equal(db.IdA, await ScalarGuidAsync(db.AdminA, "SELECT tenant_id FROM school_identity.identity"));

            _output.WriteLine(
                "pitr-session-invalidation generationB {0}->{1} generationA {2}->{3} "
                + "sessionValidAtTarget=true sessionRowSurvivedRestore=true sessionValidAfterGenerationBump=false "
                + "healthySchoolAValid=true healthySchoolARows=3 simulationOnly=true acceptedForOperations=false",
                routingB.AccessGeneration, liveB.AccessGeneration, routingA.AccessGeneration, liveA.AccessGeneration);
        }
        finally
        {
            if (restoredDatabase is not null && db is not null)
            {
                await DropScratchDatabaseQuietAsync(MaintenanceConnectionString(db), restoredDatabase);
            }

            if (db is not null)
            {
                await db.DisposeAsync();
            }

            DeleteDirectory(runDir);
        }
    }

    // ------------------------------------------------------------------
    // (c) Larger representative measurement: age round-trip timing and
    //     row/fingerprint equality at 50,000 rows. Numbers only; no
    //     acceptance judgment (D03 remains pending).
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task RestoreMeasurementLargerSyntheticDatasetAgeRoundTripTimingRecordedWithoutAcceptance()
    {
        string runDir = NewTempDirectory("pencil2-b11lc-measure-");
        string? sourceDatabase = null;
        string? restoredDatabase = null;
        MultiSchoolFixture? db = null;
        try
        {
            AgeEnvironment age = PrepareAgeEnvironment(runDir);
            (string pgDump, string pgRestore) = RequirePgTools();
            db = await MultiSchoolFixture.CreateAsync();
            string maintenanceCs = MaintenanceConnectionString(db);
            sourceDatabase = ScratchDatabaseName();
            restoredDatabase = ScratchDatabaseName();

            await CreateScratchDatabaseAsync(maintenanceCs, sourceDatabase);
            string sourceAdminCs = WithDatabase(db.AdminA, sourceDatabase);
            await CreateProbeTableAsync(sourceAdminCs, "public.probe");
            await ExecuteAsync(sourceAdminCs, """
                INSERT INTO public.probe (id, marker)
                SELECT g, 'b11lc-measure-row-' || g FROM generate_series(1, @rows) AS g
                """, command => command.Parameters.AddWithValue("rows", MeasurementRowCount));
            ProbeStats sourceStats = await ProbeStatsAsync(sourceAdminCs, "public.probe");
            Assert.Equal(MeasurementRowCount, sourceStats.RowCount);

            string plainDump = Path.Combine(runDir, "measure.dump");
            string archivePath = Path.Combine(runDir, "measure.dump.age");
            string decryptedDump = Path.Combine(runDir, "measure.decrypted.dump");

            long dumpMs = await RunToolTimedAsync(pgDump,
                PgDumpArguments(sourceAdminCs, sourceDatabase, plainDump), PgPassword(sourceAdminCs), "pg_dump (measurement)");
            string plaintextSha = Sha256File(plainDump);

            long encryptMs = await RunToolTimedAsync(age.AgePath,
                ["-r", age.Recipient, "-o", archivePath, plainDump], null, "age encryption (measurement)");
            string archiveSha = Sha256File(archivePath);
            long archiveSize = new FileInfo(archivePath).Length;
            WriteAndVerifySidecar(archivePath, archiveSha);

            long decryptMs = await RunToolTimedAsync(age.AgePath,
                ["-d", "-i", age.KeyFilePath, "-o", decryptedDump, archivePath], null, "age decryption (measurement)");
            Assert.Equal(plaintextSha, Sha256File(decryptedDump));

            await CreateScratchDatabaseAsync(maintenanceCs, restoredDatabase);
            string restoredAdminCs = WithDatabase(sourceAdminCs, restoredDatabase);
            long restoreMs = await RunToolTimedAsync(pgRestore,
                PgRestoreArguments(restoredAdminCs, restoredDatabase, decryptedDump),
                PgPassword(restoredAdminCs), "pg_restore (measurement)");

            ProbeStats restoredStats = await ProbeStatsAsync(restoredAdminCs, "public.probe");
            Assert.Equal(sourceStats, restoredStats);
            long totalMs = dumpMs + encryptMs + decryptMs + restoreMs;

            // Recorded numbers only: equality above is the assertion; the
            // durations are compared against nothing (D03 is pending).
            _output.WriteLine(
                "restore-measurement rows={0} restoredRows={1} rowsMatch=true checksumMatch=true "
                + "dumpMs={2} encryptMs={3} decryptMs={4} restoreMs={5} totalRoundTripMs={6} "
                + "plaintextSha256={7} decryptedSha256={8} archiveSha256={9} archiveSizeBytes={10} "
                + "simulationOnly=true acceptedForOperations=false d03Judgment=none-pending",
                sourceStats.RowCount, restoredStats.RowCount, dumpMs, encryptMs, decryptMs, restoreMs,
                totalMs, plaintextSha, plaintextSha, archiveSha, archiveSize);
        }
        finally
        {
            if (db is not null)
            {
                string maintenanceCs = MaintenanceConnectionString(db);
                if (sourceDatabase is not null)
                {
                    await DropScratchDatabaseQuietAsync(maintenanceCs, sourceDatabase);
                }

                if (restoredDatabase is not null)
                {
                    await DropScratchDatabaseQuietAsync(maintenanceCs, restoredDatabase);
                }

                await db.DisposeAsync();
            }

            DeleteDirectory(runDir);
        }
    }

    // ------------------------------------------------------------------
    // (d) Representative synthetic volume on the REAL school tables
    //     (sections, students, teachers, grades, absence_days) of school
    //     B: 60 + 2,000 + 200 + 10,000 + 8,000 = 20,260 rows. The whole
    //     school database is dumped, age-encrypted, decrypted and
    //     restored into a separate empty database; per-table counts must
    //     match exactly. Durations are recorded numbers only — no D03
    //     judgment (D03 targets are still unapproved). Like (a)/(c), this
    //     test fails explicitly when it runs without the age tool, a
    //     recipient/key pair, or the PostgreSQL client tools.
    // ------------------------------------------------------------------

    private sealed record VolumeCounts(
        long Sections, long Students, long Teachers, long Grades, long AbsenceDays)
    {
        public long Total => Sections + Students + Teachers + Grades + AbsenceDays;
    }

    [MultiSchoolPostgreSqlFact]
    public async Task RepresentativeSchoolVolumeAgeRoundTripTimingRecordedWithoutAcceptance()
    {
        string runDir = NewTempDirectory("pencil2-b11lc-volume-");
        string? restoredDatabase = null;
        MultiSchoolFixture? db = null;
        try
        {
            AgeEnvironment age = PrepareAgeEnvironment(runDir);
            (string pgDump, string pgRestore) = RequirePgTools();

            db = await MultiSchoolFixture.CreateAsync();
            string maintenanceCs = MaintenanceConnectionString(db);
            restoredDatabase = ScratchDatabaseName();

            var volumeStopwatch = Stopwatch.StartNew();
            await InsertRepresentativeVolumePrerequisitesAsync(db.AdminB);
            await InsertRepresentativeVolumeAsync(db.AdminB);
            volumeStopwatch.Stop();
            long volumeInsertMs = volumeStopwatch.ElapsedMilliseconds;

            VolumeCounts sourceCounts = await VolumeCountsAsync(db.AdminB);
            Assert.Equal(new VolumeCounts(60, 2000, 200, 10000, 8000), sourceCounts);
            Assert.Equal(20260, sourceCounts.Total);

            string plainDump = Path.Combine(runDir, "school-b-volume.dump");
            string archivePath = Path.Combine(runDir, "school-b-volume.dump.age");
            string decryptedDump = Path.Combine(runDir, "school-b-volume.decrypted.dump");

            long dumpMs = await RunToolTimedAsync(pgDump,
                PgDumpArguments(db.AdminB, db.SchoolBDatabaseName, plainDump),
                PgPassword(db.AdminB), "pg_dump (representative volume)");
            string plaintextSha = Sha256File(plainDump);

            long encryptMs = await RunToolTimedAsync(age.AgePath,
                ["-r", age.Recipient, "-o", archivePath, plainDump], null,
                "age encryption (representative volume)");
            string archiveSha = Sha256File(archivePath);
            long archiveSize = new FileInfo(archivePath).Length;
            WriteAndVerifySidecar(archivePath, archiveSha);

            long decryptMs = await RunToolTimedAsync(age.AgePath,
                ["-d", "-i", age.KeyFilePath, "-o", decryptedDump, archivePath], null,
                "age decryption (representative volume)");
            Assert.Equal(plaintextSha, Sha256File(decryptedDump));

            await CreateScratchDatabaseAsync(maintenanceCs, restoredDatabase);
            string restoredAdminCs = WithDatabase(db.AdminB, restoredDatabase);
            long restoreMs = await RunToolTimedAsync(pgRestore,
                PgRestoreArguments(restoredAdminCs, restoredDatabase, decryptedDump),
                PgPassword(restoredAdminCs), "pg_restore (representative volume)");

            VolumeCounts restoredCounts = await VolumeCountsAsync(restoredAdminCs);
            Assert.Equal(sourceCounts, restoredCounts);
            Assert.Equal(db.IdB, await ScalarGuidAsync(restoredAdminCs,
                "SELECT tenant_id FROM school_identity.identity"));
            long totalMs = dumpMs + encryptMs + decryptMs + restoreMs;

            // Recorded numbers only: equality above is the assertion; the
            // durations are compared against nothing (D03 is pending).
            _output.WriteLine(
                "representative-volume sections={0} students={1} teachers={2} grades={3} absenceDays={4} "
                + "totalRows={5} restoredTotalRows={6} countsMatch=true checksumMatch=true volumeInsertMs={7} "
                + "dumpMs={8} encryptMs={9} decryptMs={10} restoreMs={11} totalRoundTripMs={12} "
                + "plaintextSha256={13} archiveSha256={14} archiveSizeBytes={15} "
                + "simulationOnly=true acceptedForOperations=false d03Judgment=none-pending",
                sourceCounts.Sections, sourceCounts.Students, sourceCounts.Teachers,
                sourceCounts.Grades, sourceCounts.AbsenceDays, sourceCounts.Total,
                restoredCounts.Total, volumeInsertMs, dumpMs, encryptMs, decryptMs, restoreMs,
                totalMs, plaintextSha, archiveSha, archiveSize);
        }
        finally
        {
            if (restoredDatabase is not null && db is not null)
            {
                await DropScratchDatabaseQuietAsync(MaintenanceConnectionString(db), restoredDatabase);
            }

            if (db is not null)
            {
                await db.DisposeAsync();
            }

            DeleteDirectory(runDir);
        }
    }

    private static Task InsertRepresentativeVolumePrerequisitesAsync(string adminConnectionString)
    {
        // Minimal catalog rows the real school tables reference, mirroring
        // the HostTests seed: one session school year, the collegial
        // education cycle, its 1AC education level, and the five education
        // subjects the grade records' subject foreign key points at.
        return ExecuteAsync(adminConnectionString, """
            INSERT INTO school_years(school_year,state,start_date,end_date,created_at,updated_at)
                VALUES ('2026/2027','active','2026-08-01','2027-07-31',@now,@now);
            INSERT INTO cycles(code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('secondary_collegial','إعدادي',2,true,@now,@now);
            INSERT INTO education_levels(level_code,cycle_code,label_ar,sort_order,is_active,is_wildcard,created_at,updated_at)
                VALUES ('1AC','secondary_collegial','الأولى',1,true,false,@now,@now);
            INSERT INTO education_subjects(subject_code,label_ar,is_active,sort_order,created_at,updated_at)
                VALUES ('math','رياضيات synthetic',true,1,@now,@now),
                       ('physics','فيزياء synthetic',true,2,@now,@now),
                       ('arabic','عربية synthetic',true,3,@now,@now),
                       ('french','فرنسية synthetic',true,4,@now,@now),
                       ('science','علوم synthetic',true,5,@now,@now)
            """, command => command.Parameters.AddWithValue("now", "2026-12-13T10:00:00.000Z"));
    }

    private static async Task InsertRepresentativeVolumeAsync(string adminConnectionString)
    {
        // Sections (القسم) first: student records and grade records
        // reference these section codes within cycle and session school year.
        await ExecuteAsync(adminConnectionString, """
            INSERT INTO sections(section_code,raw_name,normalized_name,cycle_code,level_code,school_year,is_active,normalizer_version,created_at,updated_at)
            SELECT 'B11VOL-' || lpad(g::text, 3, '0'),
                   'B11VOL-' || lpad(g::text, 3, '0'),
                   'b11vol-' || lpad(g::text, 3, '0'),
                   'secondary_collegial', '1AC', '2026/2027', true, 1, @now, @now
            FROM generate_series(1, 60) AS g
            """, command => command.Parameters.AddWithValue("now", "2026-12-13T10:00:00.000Z"));

        // Student records: school-scoped codes B11V00001..B11V02000.
        await ExecuteAsync(adminConnectionString, """
            INSERT INTO students(code,full_name,birth_place,section,level,school_name,school_year,status,registration_type,cycle_code,created_at,updated_at)
            SELECT 'B11V' || lpad(g::text, 5, '0'),
                   'Synthetic Student ' || g,
                   '',
                   'B11VOL-' || lpad((1 + ((g - 1) % 60))::text, 3, '0'),
                   '1AC', 'synthetic', '2026/2027', 'active', 'new',
                   'secondary_collegial', @now, @now
            FROM generate_series(1, 2000) AS g
            """, command => command.Parameters.AddWithValue("now", "2026-12-13T10:00:00.000Z"));

        // Teachers (synthetic PPR values satisfy the filtered unique index).
        await ExecuteAsync(adminConnectionString, """
            INSERT INTO teachers(full_name,ppr,subject,school_year,active,is_assigned,is_surplus,created_at,updated_at)
            SELECT 'Synthetic Teacher ' || g,
                   'B11T-' || lpad(g::text, 4, '0'),
                   'math', '2026/2027', true, false, false, @now, @now
            FROM generate_series(1, 200) AS g
            """, command => command.Parameters.AddWithValue("now", "2026-12-13T10:00:00.000Z"));

        // Grade records: 2,000 students x 5 subjects, one assessment each,
        // so every filtered unique identity index stays collision-free.
        await ExecuteAsync(adminConnectionString, """
            INSERT INTO grades(school_year,cycle_code,student_code,section,subject,subject_code,semester,assessment,grade,created_at,updated_at)
            SELECT '2026/2027', 'secondary_collegial',
                   'B11V' || lpad(s::text, 5, '0'),
                   'B11VOL-' || lpad((1 + ((s - 1) % 60))::text, 3, '0'),
                   v.subject_name, v.subject_name, '1', 'EXAM_1',
                   5 + ((s + v.subject_idx) % 16), @now, @now
            FROM generate_series(1, 2000) AS s
            CROSS JOIN (VALUES (1, 'math'), (2, 'physics'), (3, 'arabic'), (4, 'french'), (5, 'science')) AS v(subject_idx, subject_name)
            """, command => command.Parameters.AddWithValue("now", "2026-12-13T10:00:00.000Z"));

        // Absence days: 2,000 students x 4 distinct dates per student.
        await ExecuteAsync(adminConnectionString, """
            INSERT INTO absence_days(student_code,absence_date,is_full_day,slots,hours,absence_type,source,school_year,cycle_code,created_at)
            SELECT 'B11V' || lpad(s::text, 5, '0'),
                   DATE '2026-09-01' + ((s % 60) + d * 7),
                   false, '8-9', 1, 'unjustified', 'manual',
                   '2026/2027', 'secondary_collegial', @now
            FROM generate_series(1, 2000) AS s
            CROSS JOIN generate_series(0, 3) AS d
            """, command => command.Parameters.AddWithValue("now", "2026-12-13T10:00:00.000Z"));
    }

    private static async Task<VolumeCounts> VolumeCountsAsync(string adminConnectionString)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT
                (SELECT count(*) FROM sections WHERE section_code LIKE 'B11VOL-%'),
                (SELECT count(*) FROM students WHERE code LIKE 'B11V%'),
                (SELECT count(*) FROM teachers WHERE ppr LIKE 'B11T-%'),
                (SELECT count(*) FROM grades WHERE student_code LIKE 'B11V%'),
                (SELECT count(*) FROM absence_days WHERE student_code LIKE 'B11V%')
            """, connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new VolumeCounts(
            reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2),
            reader.GetInt64(3), reader.GetInt64(4));
    }

    // ------------------------------------------------------------------
    // Environment resolution: fail explicitly, never print secret values.
    // ------------------------------------------------------------------

    private static AgeEnvironment PrepareAgeEnvironment(string runDir)
    {
        string? agePath = FindTool("age", AgeBinVariable);
        if (agePath is null)
        {
            Assert.Fail(
                "age round-trip environment is required for this test: age was not found. "
                + $"Set {AgeBinVariable} to the directory containing age.exe (or put age on PATH).");
            throw new InvalidOperationException("age tool missing.");
        }

        string? recipient = Environment.GetEnvironmentVariable(AgeRecipientVariable);
        string? keyFile = Environment.GetEnvironmentVariable(AgeKeyFileVariable);
        bool hasRecipient = !string.IsNullOrWhiteSpace(recipient);
        bool hasKeyFile = !string.IsNullOrWhiteSpace(keyFile);
        if (hasRecipient != hasKeyFile)
        {
            Assert.Fail(
                $"Age environment is incomplete: set both {AgeRecipientVariable} and {AgeKeyFileVariable}, "
                + "or neither (a throwaway keypair is then generated with age-keygen).");
            throw new InvalidOperationException("age recipient/key environment incomplete.");
        }

        if (hasRecipient && hasKeyFile)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(recipient!, "^age1[0-9a-z]+$"))
            {
                Assert.Fail($"The value of {AgeRecipientVariable} is not a well-formed age recipient.");
                throw new InvalidOperationException("malformed age recipient.");
            }

            if (!File.Exists(keyFile))
            {
                Assert.Fail($"The file named by {AgeKeyFileVariable} does not exist.");
                throw new InvalidOperationException("age key file missing.");
            }

            return new AgeEnvironment(agePath, recipient!, keyFile!);
        }

        string? keygen = FindTool("age-keygen", AgeBinVariable);
        if (keygen is null)
        {
            Assert.Fail(
                "age round-trip environment is required for this test: no recipient/key pair is configured "
                + $"and age-keygen was not found. Set {AgeRecipientVariable} and {AgeKeyFileVariable}, "
                + $"or put age-keygen next to age in {AgeBinVariable}.");
            throw new InvalidOperationException("age-keygen missing.");
        }

        string generatedKeyFile = Path.Combine(runDir, "age-key.txt");
        int keygenExit = RunToolCaptured(keygen, ["-o", generatedKeyFile], out _);
        if (keygenExit != 0 || !File.Exists(generatedKeyFile))
        {
            Assert.Fail("age-keygen failed to create the throwaway test keypair.");
            throw new InvalidOperationException("age-keygen failed.");
        }

        int deriveExit = RunToolCaptured(keygen, ["-y", generatedKeyFile], out string derivedRecipient);
        string recipientValue = derivedRecipient.Trim();
        if (deriveExit != 0 || !System.Text.RegularExpressions.Regex.IsMatch(recipientValue, "^age1[0-9a-z]+$"))
        {
            Assert.Fail("age-keygen did not yield a usable throwaway recipient.");
            throw new InvalidOperationException("age recipient derivation failed.");
        }

        // The recipient and key stay in memory/on disk in the run directory
        // only; neither is ever written to test output or reports.
        return new AgeEnvironment(agePath, recipientValue, generatedKeyFile);
    }

    private static (string PgDump, string PgRestore) RequirePgTools()
    {
        string? pgDump = ResolveToolFile("pg_dump", "PENCIL2_TEST_PGDUMP_PATH", "PENCIL2_TEST_PG_BIN");
        string? pgRestore = ResolveToolFile("pg_restore", "PENCIL2_TEST_PGRESTORE_PATH", "PENCIL2_TEST_PG_BIN");
        if (pgDump is null || pgRestore is null)
        {
            Assert.Fail(
                "PostgreSQL client tools are required for this restore test: pg_dump/pg_restore were not found. "
                + "Set PENCIL2_TEST_PG_BIN to the PostgreSQL 19 bin directory (or PENCIL2_TEST_PGDUMP_PATH / "
                + "PENCIL2_TEST_PGRESTORE_PATH, or put the tools on PATH).");
            throw new InvalidOperationException("pg_dump/pg_restore missing.");
        }

        return (pgDump, pgRestore);
    }

    private static string? ResolveToolFile(string tool, string directVariable, string binDirectoryVariable)
    {
        string? direct = Environment.GetEnvironmentVariable(directVariable);
        if (!string.IsNullOrWhiteSpace(direct) && File.Exists(direct))
        {
            return direct;
        }

        return FindTool(tool, binDirectoryVariable);
    }

    private static string? FindTool(string tool, string binDirectoryVariable)
    {
        var directories = new List<string>();
        string? configured = Environment.GetEnvironmentVariable(binDirectoryVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            directories.Add(configured);
        }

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
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }

        return null;
    }

    // ------------------------------------------------------------------
    // Tool execution: stderr/stdout contents discarded (tool output is
    // never logged); only exit codes and durations leave this helper.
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
            // Password travels only in the child environment, never argv/log.
            info.Environment["PGPASSWORD"] = pgPassword;
        }

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("tool did not start.");
        _ = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    private static int RunToolCaptured(string exe, IReadOnlyList<string> arguments, out string stdout)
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

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("tool did not start.");
        string captured = process.StandardOutput.ReadToEnd();
        _ = process.StandardError.ReadToEnd();
        process.WaitForExit();
        stdout = captured;
        return process.ExitCode;
    }

    private static string[] PgDumpArguments(string adminConnectionString, string database, string outputFile)
    {
        (string host, int port, string user) = PgTarget(adminConnectionString);
        return
        [
            "--format=custom", "--no-owner", "--no-privileges",
            "--host", host, "--port", port.ToString(CultureInfo.InvariantCulture),
            "--username", user, "--dbname", database, "--file", outputFile,
        ];
    }

    private static string[] PgRestoreArguments(string adminConnectionString, string database, string inputFile)
    {
        (string host, int port, string user) = PgTarget(adminConnectionString);
        return
        [
            "--format=custom", "--no-owner", "--no-privileges",
            "--single-transaction", "--exit-on-error",
            "--host", host, "--port", port.ToString(CultureInfo.InvariantCulture),
            "--username", user, "--dbname", database, inputFile,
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
    // Scratch databases: owned-name pattern only, C collation, loopback.
    // ------------------------------------------------------------------

    private static string ScratchDatabaseName() => "pencil2_b11lc_" + Guid.NewGuid().ToString("N");

    private static bool IsScratchDatabaseName(string? name) =>
        name is not null
        && name.StartsWith("pencil2_b11lc_", StringComparison.Ordinal)
        && Guid.TryParseExact(name.AsSpan("pencil2_b11lc_".Length), "N", out _);

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Database name is fixture-generated and validated by IsScratchDatabaseName/QuoteIdentifier; no external input reaches the SQL.")]
    private static async Task CreateScratchDatabaseAsync(string maintenanceConnectionString, string databaseName)
    {
        if (!IsScratchDatabaseName(databaseName))
        {
            throw new InvalidOperationException("Refusing to create a non-owned scratch database name.");
        }

        await using var connection = new NpgsqlConnection(maintenanceConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"CREATE DATABASE {QuoteIdentifier(databaseName)} WITH ENCODING = 'UTF8' LC_COLLATE = 'C' LC_CTYPE = 'C' TEMPLATE = template0";
        await command.ExecuteNonQueryAsync();
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Database name is validated by IsScratchDatabaseName before interpolation; only owned scratch databases are dropped.")]
    private static async Task DropScratchDatabaseQuietAsync(string maintenanceConnectionString, string databaseName)
    {
        if (!IsScratchDatabaseName(databaseName))
        {
            return;
        }

        try
        {
            await using var connection = new NpgsqlConnection(maintenanceConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"DROP DATABASE IF EXISTS {QuoteIdentifier(databaseName)} WITH (FORCE)";
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception)
        {
            // Best-effort cleanup in a finally block must not mask the test outcome.
        }
    }

    private static string MaintenanceConnectionString(MultiSchoolFixture db)
    {
        string maintenanceCs = WithDatabase(db.AdminA, "postgres");
        if (!MultiSchoolFixture.IsLoopbackConnectionString(maintenanceCs))
        {
            throw new InvalidOperationException("Refusing non-loopback maintenance connection for scratch databases.");
        }

        return maintenanceCs;
    }

    private static string WithDatabase(string connectionString, string databaseName) =>
        new NpgsqlConnectionStringBuilder(connectionString)
        {
            Database = databaseName,
            Pooling = false,
        }.ConnectionString;

    private static string QuoteIdentifier(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    // ------------------------------------------------------------------
    // Permanent-files manifest (pencil2.files.v1, mirrors backup.sh/O04)
    // ------------------------------------------------------------------

    private static void BuildFilesManifest(Guid tenantId, string storageRoot, string manifestPath)
    {
        var collected = new List<(string Id, long Size, string Sha256)>();
        string tenantDir = Path.Combine(storageRoot, tenantId.ToString("N"));
        if (Directory.Exists(tenantDir))
        {
            foreach (string file in Directory.EnumerateFiles(tenantDir, "*", SearchOption.AllDirectories))
            {
                var info = new FileInfo(file);
                if (info.LinkTarget is not null)
                {
                    throw new InvalidOperationException("Symlink in permanent tenant files.");
                }

                string relative = Path.GetRelativePath(tenantDir, file);
                string[] segments = relative.Split(
                    [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                    StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length > 0 && TransientSegments.Contains(segments[0]))
                {
                    continue;
                }

                string id = relative.Replace('\\', '/');
                collected.Add((id, info.Length, Sha256File(file)));
            }
        }

        collected.Sort((left, right) => string.Compare(left.Id, right.Id, StringComparison.Ordinal));
        var manifest = new
        {
            schema = FilesSchema,
            tenantId = tenantId.ToString(),
            files = collected.Select(entry => new
            {
                id = entry.Id,
                size = entry.Size,
                sha256 = entry.Sha256,
            }).ToArray(),
        };
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest) + "\n", Encoding.UTF8);
    }

    private static List<string> ValidateFilesManifest(string manifestPath, string storageRoot, Guid expectedTenantId)
    {
        var errors = new List<string>();
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        JsonElement root = document.RootElement;
        if (GetString(root, "schema") != FilesSchema)
        {
            errors.Add("files manifest schema mismatch");
        }

        if (GetString(root, "tenantId") != expectedTenantId.ToString())
        {
            errors.Add("files manifest tenantId mismatch");
        }

        if (!root.TryGetProperty("files", out JsonElement files) || files.ValueKind != JsonValueKind.Array)
        {
            errors.Add("files manifest has no files array");
            return errors;
        }

        string tenantDir = Path.GetFullPath(Path.Combine(storageRoot, expectedTenantId.ToString("N")));
        foreach (JsonElement entry in files.EnumerateArray())
        {
            string? id = GetString(entry, "id");
            long size = entry.TryGetProperty("size", out JsonElement sizeElement)
                && sizeElement.TryGetInt64(out long parsedSize) ? parsedSize : -1;
            string? expectedSha = GetString(entry, "sha256");
            if (string.IsNullOrEmpty(id) || id.StartsWith('/') || id.Contains("..", StringComparison.Ordinal))
            {
                errors.Add($"unsafe permanent file id '{id}'");
                continue;
            }

            string path = Path.GetFullPath(Path.Combine(
                tenantDir, id.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(tenantDir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                errors.Add($"permanent file id '{id}' escapes the tenant directory");
                continue;
            }

            if (!File.Exists(path) || new FileInfo(path).LinkTarget is not null)
            {
                errors.Add($"missing permanent file {id}");
                continue;
            }

            if (new FileInfo(path).Length != size)
            {
                errors.Add($"permanent file {id} size fingerprint mismatch");
                continue;
            }

            if (!string.Equals(Sha256File(path), expectedSha, StringComparison.Ordinal))
            {
                errors.Add($"permanent file {id} sha256 fingerprint mismatch");
            }
        }

        return errors;
    }

    private static void CopyManifestedFiles(string manifestPath, string sourceRoot, string destinationRoot, Guid tenantId)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        string sourceTenantDir = Path.Combine(sourceRoot, tenantId.ToString("N"));
        string destinationTenantDir = Path.Combine(destinationRoot, tenantId.ToString("N"));
        foreach (JsonElement entry in document.RootElement.GetProperty("files").EnumerateArray())
        {
            string id = GetString(entry, "id")!;
            string source = Path.Combine(sourceTenantDir, id.Replace('/', Path.DirectorySeparatorChar));
            string destination = Path.Combine(destinationTenantDir, id.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, overwrite: true);
        }
    }

    // ------------------------------------------------------------------
    // Registry / session / probe helpers (parameterised; never logged)
    // ------------------------------------------------------------------

    private static async Task InsertRegistryTenantAsync(
        MultiSchoolFixture db, Guid tenantId, string loginCode, string databaseName)
    {
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status,
                 cluster_id, database_name, credential_ref, credential_version)
            VALUES (@tenant_id, @login, 'Training', @display_name, 'Active',
                    @cluster, @database, @credential_ref, 1)
            """;
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        command.Parameters.Add(new NpgsqlParameter("login", NpgsqlDbType.Text) { Value = loginCode });
        command.Parameters.Add(new NpgsqlParameter("display_name", NpgsqlDbType.Text) { Value = "Synthetic " + loginCode });
        command.Parameters.Add(new NpgsqlParameter("cluster", NpgsqlDbType.Text) { Value = MultiSchoolFixture.SyntheticClusterId });
        command.Parameters.Add(new NpgsqlParameter("database", NpgsqlDbType.Text) { Value = databaseName });
        command.Parameters.Add(new NpgsqlParameter("credential_ref", NpgsqlDbType.Text)
        { Value = "vault://synthetic-b11lc-" + Guid.NewGuid().ToString("N") });
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<RoutingRow> ReadRoutingAsync(string registryAdminCs, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(registryAdminCs);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT status, database_name, access_generation, revision FROM registry.routing WHERE tenant_id = @tenant_id",
            connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new RoutingRow(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3));
    }

    private static string TokenHash(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

    private static async Task InsertSessionRowAsync(
        string adminConnectionString, string tokenHash, Guid tenantId, long accessGeneration)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string Format(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
        await ExecuteAsync(adminConnectionString, """
            INSERT INTO server_sessions
                (token_hash, user_id, user_name, email, role, allowed_cycles_json, login_generation,
                 created_at_utc, absolute_expires_at_utc, sliding_expires_at_utc, tenant_id, access_generation)
            VALUES (@token_hash, 1, 'directeur', NULL, 'directeur', '[]', 1,
                    @created, @absolute, @sliding, @tenant_id, @access_generation)
            """, command =>
        {
            command.Parameters.AddWithValue("token_hash", tokenHash);
            command.Parameters.AddWithValue("created", Format(now.AddMinutes(-1)));
            command.Parameters.AddWithValue("absolute", Format(now.AddDays(7)));
            command.Parameters.AddWithValue("sliding", Format(now.AddDays(1)));
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("access_generation", accessGeneration);
        });
    }

    /// <summary>
    /// Validates a raw token through the production
    /// <see cref="DbOpaqueSessionStore"/> inside a real tenant operation
    /// scope for the supplied destination generation (the same check
    /// <c>ServerContextMiddleware</c> relies on).
    /// </summary>
    private static async Task<OpaqueSessionRecord?> ValidateSessionAsync(
        string adminConnectionString,
        string databaseName,
        Guid tenantId,
        long accessGeneration,
        long revision,
        string rawToken)
    {
        var scope = new TenantOperationScope();
        await using NpgsqlDataSource dataSource = NpgsqlDataSource.Create(adminConnectionString);
        var destination = new TenantDestination(
            TenantId: tenantId,
            ClusterId: MultiSchoolFixture.SyntheticClusterId,
            DatabaseName: databaseName,
            AccessGeneration: accessGeneration,
            Revision: revision,
            CredentialVersion: 1,
            DataSource: dataSource);
        using (scope.Enter(destination))
        {
            var factory = new TenantServerOperationalDbContextFactory(scope);
            var store = new DbOpaqueSessionStore(
                factory, TimeProvider.System, Options.Create(new ServerOptions()),
                ambient: null, tenant: scope);
            return await store.ValidateWithoutTouchAsync(rawToken);
        }
    }

    private static async Task CreateProbeTableAsync(string adminConnectionString, string qualifiedTable)
    {
        if (qualifiedTable is not ("public.probe" or "public.b11lc_probe"))
        {
            throw new InvalidOperationException("Unexpected probe table name.");
        }

        await ExecuteAsync(adminConnectionString, "DROP TABLE IF EXISTS " + qualifiedTable);
        await ExecuteAsync(adminConnectionString,
            $"CREATE TABLE {qualifiedTable} (id integer PRIMARY KEY, marker text NOT NULL)");
    }

    private static async Task<ProbeStats> ProbeStatsAsync(string adminConnectionString, string qualifiedTable)
    {
        if (qualifiedTable is not ("public.probe" or "public.b11lc_probe"))
        {
            throw new InvalidOperationException("Unexpected probe table name.");
        }

        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"""
            SELECT count(*),
                   coalesce(sum(id), 0),
                   coalesce(sum(length(marker)), 0),
                   md5(coalesce(string_agg(id::text || ':' || marker, ',' ORDER BY id), ''))
            FROM {qualifiedTable}
            """, connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new ProbeStats(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3));
    }

    private static async Task<int> ProbeIdCountAsync(string adminConnectionString, int id)
    {
        object? scalar = await ScalarAsync(adminConnectionString,
            "SELECT count(*) FROM public.b11lc_probe WHERE id = @id",
            command => command.Parameters.AddWithValue("id", id));
        return Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
    }

    private static async Task<int> ProbeRowCountAsync(string adminConnectionString)
    {
        object? scalar = await ScalarAsync(adminConnectionString, "SELECT count(*) FROM public.b11lc_probe");
        return Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
    }

    private static async Task<int> SessionCountByHashAsync(string adminConnectionString, string tokenHash)
    {
        object? scalar = await ScalarAsync(adminConnectionString,
            "SELECT count(*) FROM server_sessions WHERE token_hash = @token_hash",
            command => command.Parameters.AddWithValue("token_hash", tokenHash));
        return Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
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

    private static async Task<int> ExecuteWithCountAsync(
        string connectionString, string sql, Action<NpgsqlCommand>? configure)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        configure?.Invoke(command);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(
        string connectionString, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        configure?.Invoke(command);
        return await command.ExecuteScalarAsync();
    }

    private static async Task<Guid> ScalarGuidAsync(string connectionString, string sql)
    {
        object? scalar = await ScalarAsync(connectionString, sql);
        return Assert.IsType<Guid>(scalar);
    }

    // ------------------------------------------------------------------
    // Small utilities
    // ------------------------------------------------------------------

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string Sha256File(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static void WriteAndVerifySidecar(string archivePath, string expectedSha256)
    {
        string sidecarPath = archivePath + ".sha256";
        string archiveName = Path.GetFileName(archivePath);
        File.WriteAllText(sidecarPath, $"{expectedSha256}  {archiveName}\n", Encoding.ASCII);
        string[] tokens = File.ReadAllText(sidecarPath).Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, tokens.Length);
        Assert.Equal(expectedSha256, tokens[0]);
        Assert.Equal(archiveName, tokens[1]);
        Assert.Equal(expectedSha256, Sha256File(archivePath));
    }

    private static void FlipMiddleByte(string sourcePath, string destinationPath)
    {
        File.Copy(sourcePath, destinationPath, overwrite: true);
        using var stream = new FileStream(destinationPath, FileMode.Open, FileAccess.ReadWrite);
        Assert.True(stream.Length >= 2);
        stream.Seek(stream.Length / 2, SeekOrigin.Begin);
        int original = stream.ReadByte();
        stream.Seek(-1, SeekOrigin.Current);
        stream.WriteByte((byte)(original ^ 0xFF));
    }

    private static string TenantFilePath(string storageRoot, Guid tenantId, string id) =>
        Path.Combine(storageRoot, tenantId.ToString("N"), id.Replace('/', Path.DirectorySeparatorChar));

    private static void WriteSyntheticFile(string root, Guid tenantId, string id, string contents)
    {
        string path = TenantFilePath(root, tenantId, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents, Encoding.UTF8);
    }

    private static string NewTempDirectory(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception)
        {
            // Temporary synthetic-data cleanup is best-effort in finally blocks.
        }
    }

    private static void AssertNoSecrets(string text, MultiSchoolFixture db, string label)
    {
        string[] connectionStrings =
        [
            db.RegistryAdmin, db.RegistryReader, db.SchoolA, db.SchoolB,
            db.AdminA, db.AdminB, db.RegistryAppender, db.RegistrySupport,
        ];
        foreach (string connectionString in connectionStrings.Distinct(StringComparer.Ordinal))
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            if (!string.IsNullOrEmpty(builder.Password)
                && text.Contains(builder.Password, StringComparison.Ordinal))
            {
                Assert.Fail($"The {label} contains a fixture database password.");
            }

            if (text.Contains(connectionString, StringComparison.Ordinal))
            {
                Assert.Fail($"The {label} contains a fixture connection string.");
            }
        }
    }
}
