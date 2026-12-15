using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch-11 O04 evidence for encrypted per-target backups (spec 3.5):
/// the central registry and every school database - including Suspended
/// and Maintenance tenants - are backed up independently; one failing
/// target is reported on its own, does not stop the healthy targets, and
/// never lets the run claim success. The production implementation is
/// <c>deploy/postgresql/scripts/backup.sh</c> (streamed
/// <c>pg_dump -Fc | age</c>, never a plaintext dump on disk) plus
/// <c>check-backup.sh</c>; these tests pin both scripts' contracts
/// statically and exercise the same formats against a live synthetic
/// PostgreSQL 19 environment from <see cref="MultiSchoolFixture"/>.
/// </summary>
/// <remarks>
/// Formats under test (written by backup.sh, checked by check-backup.sh):
/// <c>pencil2_&lt;db&gt;_&lt;UTC&gt;.dump.age</c> with the legacy one-line
/// <c>.sha256</c> manifest, a <c>pencil2.backup-target.v1</c> sidecar
/// (database, kind, tenantId, registry status, schemaVersion,
/// snapshotAtUtc, sha256, sizeBytes, filesManifest(+Sha256)) and a
/// <c>pencil2.files.v1</c> permanent-files manifest (id =
/// path relative to <c>&lt;storage&gt;/&lt;tenantId-N&gt;</c>, size, sha256).
/// The current server file layout
/// (<c>Pencil2.Server.Tenancy.Resources.TenantFileLayout</c>, mirrored by
/// the migrator's <c>SchoolFileLayout</c>) only creates the transient
/// directories <c>staged-uploads/</c>, <c>import-previews/</c> and
/// <c>temp-outputs/</c>; those are excluded from the manifest and are
/// invalidated on restore per spec 3.5. Any future permanent file store
/// must live outside those directories to be captured. The
/// <c>RunReferenceBackupAsync</c> helper below is the Windows-lab path:
/// native <c>pg_dump -Fc</c> (found via <c>PENCIL2_TEST_PG_BIN</c> or PATH)
/// streamed through SHA-256 and, when <c>age</c> plus
/// <c>PENCIL2_TEST_AGE_RECIPIENT</c> are configured, through <c>age</c>
/// exactly like the script; without <c>age</c> the stream is hashed and
/// discarded - plaintext is never written to disk by either path.
/// A simulation is not a real restore proof (that is O05/O10).
/// </remarks>
public sealed class Batch11O04EncryptedBackupTests
{
    private const string TargetSchema = "pencil2.backup-target.v1";
    private const string FilesSchema = "pencil2.files.v1";
    private static readonly string[] TransientSegments =
    [
        "staged-uploads", "import-previews", "temp-outputs",
    ];

    private sealed record BackupPlan(string Kind, string Database, Guid? TenantId, string? Status);

    private sealed record BackupOutcome(
        BackupPlan Plan,
        bool Success,
        string? ErrorCode,
        string? SchemaVersion,
        string? SnapshotAtUtc,
        string? Sha256,
        long SizeBytes,
        string? ArchivePath,
        string? MetaPath,
        string? FilesManifestPath,
        bool Encrypted);

    // ------------------------------------------------------------------
    // Static contract tests for the two scripts (no database required)
    // ------------------------------------------------------------------

    [Fact]
    public void BackupScriptKeepsAgeStreamingMoroccoOnlyAndRetentionPolicy()
    {
        string script = ReadDeployScript("backup.sh");

        Assert.Contains("set -euo pipefail", script);
        Assert.Contains("umask 077", script);
        Assert.Contains("mktemp", script);
        Assert.Contains("trap finish_backup EXIT", script);
        Assert.Contains("pg_dump", script);
        Assert.Contains("-Fc --no-owner --no-privileges", script);
        Assert.Contains("| age -r ", script);
        Assert.Contains("BACKUP_RETENTION_DAYS", script);
        Assert.Contains("MOROCCO_SYNC_MODE", script);
        Assert.Contains("af-casablanca-1", script);
        Assert.Contains(TargetSchema, script);
        Assert.Contains(FilesSchema, script);
        Assert.Contains("schemaVersion", script);
        Assert.Contains("snapshotAtUtc", script);
        Assert.Contains("filesManifestSha256", script);
        foreach (string segment in TransientSegments)
        {
            Assert.Contains(segment, script);
        }
    }

    [Fact]
    public void BackupScriptDiscoversRegistryAndEveryTenantStatusPerTarget()
    {
        string script = ReadDeployScript("backup.sh");

        // Registry discovery reads every tenant row; no status filter may
        // quietly drop Suspended/Maintenance (or any other) school.
        Assert.Contains("FROM registry.tenants", script);
        Assert.Contains("ORDER BY t.tenant_id", script);
        Assert.DoesNotContain("status IN ('Active'", script);
        Assert.DoesNotContain("WHERE t.status", script);
        Assert.Contains("PENCIL2_REGISTRY_DATABASE", script);
        Assert.Contains("PENCIL2_BACKUP_DATABASES", script);
        Assert.Contains("PENCIL2_SCHOOL_STORAGE_ROOT", script);

        // schemaVersion: newest EF migration for schools, a stable token
        // derived from registry table names for the registry.
        Assert.Contains("__EFMigrationsHistory", script);
        Assert.Contains("registry-tables-md5:", script);

        // Per-target isolation: the local backup of one target returns a
        // status instead of aborting the job, failures are counted per
        // stage, and the success line is only reachable when every
        // counter is zero.
        Assert.Contains("backup_one_local", script);
        Assert.Contains("local_failures", script);
        Assert.Contains("external_failures", script);
        Assert.DoesNotContain("set +e", script);
        int failureGate = script.IndexOf("local_failures > 0", StringComparison.Ordinal);
        int successLine = script.IndexOf("Backup completed successfully for", StringComparison.Ordinal);
        Assert.True(failureGate >= 0 && successLine > failureGate,
            "The overall success message must come after the all-targets-succeeded gate.");

        // Secret hygiene in the script itself: no output line may print
        // the database password or the age recipient.
        string[] lines = script.Split('\n');
        Assert.DoesNotContain(lines, line =>
            (line.Contains("echo", StringComparison.Ordinal)
                || line.Contains("printf", StringComparison.Ordinal))
            && (line.Contains("POSTGRES_PASSWORD", StringComparison.Ordinal)
                || line.Contains("AGE_RECIPIENT", StringComparison.Ordinal)));
    }

    [Fact]
    public void CheckBackupScriptValidatesSidecarAndChecksEachDatabaseIndependently()
    {
        string script = ReadDeployScript("check-backup.sh");

        Assert.Contains("--storage-root", script);
        Assert.Contains(TargetSchema, script);
        Assert.Contains(FilesSchema, script);
        Assert.Contains("filesManifestSha256", script);
        Assert.Contains("databases+=(", script);
        Assert.Contains("Database %s: %s", script);
        Assert.Contains("sidecar", script, StringComparison.OrdinalIgnoreCase);
        // A missing or fingerprint-mismatched permanent file must reject.
        Assert.Contains("missing from storage", script);
        Assert.Contains("differs from the manifest", script);
    }

    // ------------------------------------------------------------------
    // Live synthetic PostgreSQL 19: inclusion of registry + suspended
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task O04DiscoveryIncludesRegistryActiveSuspendedAndMaintenanceSchools()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        string missingDatabase = "pencil2_msx_" + Guid.NewGuid().ToString("N");
        await InsertTenantAsync(db, db.IdA, "B11ACT1VE", db.SchoolADatabaseName, "Active",
            await SchoolSchemaVersionAsync(db.AdminA));
        await InsertTenantAsync(db, db.IdB, "B11SUSP1", db.SchoolBDatabaseName, "Suspended",
            await SchoolSchemaVersionAsync(db.AdminB));
        await InsertTenantAsync(db, Guid.NewGuid(), "B11MA1NT1", missingDatabase, "Maintenance",
            "synthetic-schema-v1");

        IReadOnlyList<BackupPlan> plans = await DiscoverPlansAsync(db);

        Assert.Equal(4, plans.Count);
        Assert.Equal(new BackupPlan("registry", db.RegistryDatabaseName, null, null), plans[0]);
        Assert.Contains(plans, plan => plan.Database == db.SchoolADatabaseName
            && plan.TenantId == db.IdA && plan.Status == "Active");
        Assert.Contains(plans, plan => plan.Database == db.SchoolBDatabaseName
            && plan.TenantId == db.IdB && plan.Status == "Suspended");
        Assert.Contains(plans, plan => plan.Database == missingDatabase
            && plan.Status == "Maintenance");

        // Schema version is recorded per target from the live databases.
        string registryVersion = await SchemaVersionForPlanAsync(db, plans[0]);
        Assert.StartsWith("registry-tables-md5:", registryVersion);
        Assert.Equal("registry-tables-md5:".Length + 32, registryVersion.Length);
        foreach (BackupPlan plan in plans)
        {
            if (plan.Database == missingDatabase)
            {
                continue;
            }

            string version = await SchemaVersionForPlanAsync(db, plan);
            Assert.Matches("^[A-Za-z0-9:._-]+$", version);
        }

        AssertNoSecrets(JsonSerializer.Serialize(plans), db, "discovery plan");
    }

    // ------------------------------------------------------------------
    // Live synthetic PostgreSQL 19: one failure isolated, healthy copies
    // remain published and verifiable (native pg_dump lab path)
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task O04OneFailingTargetIsIsolatedAndHealthyTargetsStayRecoverable()
    {
        string? pgDump = ResolvePgDumpPath();
        if (pgDump is null)
        {
            if (MultiSchoolFixture.IsRequiredMode)
            {
                Assert.Fail("pg_dump was not found. Set PENCIL2_TEST_PG_BIN to the PostgreSQL 19 bin directory (or PENCIL2_TEST_PGDUMP_PATH to the pg_dump executable, or put pg_dump on PATH) for the batch-11 lab run.");
            }

            return;
        }

        string? age = FindTool("age", "PENCIL2_TEST_AGE_BIN");
        string? ageRecipient = Environment.GetEnvironmentVariable("PENCIL2_TEST_AGE_RECIPIENT");
        bool useAge = age is not null && !string.IsNullOrWhiteSpace(ageRecipient);

        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        string missingDatabase = "pencil2_msx_" + Guid.NewGuid().ToString("N");
        await InsertTenantAsync(db, db.IdA, "B11ACT1VE", db.SchoolADatabaseName, "Active",
            await SchoolSchemaVersionAsync(db.AdminA));
        await InsertTenantAsync(db, db.IdB, "B11SUSP1", db.SchoolBDatabaseName, "Suspended",
            await SchoolSchemaVersionAsync(db.AdminB));
        await InsertTenantAsync(db, Guid.NewGuid(), "B11MA1NT1", missingDatabase, "Maintenance",
            "synthetic-schema-v1");

        IReadOnlyList<BackupPlan> plans = await DiscoverPlansAsync(db);
        string outputDir = NewTempDirectory();
        string storageDir = NewTempDirectory();
        try
        {
            WriteSyntheticFile(storageDir, db.IdA, "evidence/logo-synthetic.txt", "synthetic-logo-contents");
            WriteSyntheticFile(storageDir, db.IdB, "evidence/report-synthetic.txt", "synthetic-report-contents");
            WriteSyntheticFile(storageDir, db.IdB, "staged-uploads/synthetic.tmp", "transient-must-not-be-manifested");

            IReadOnlyList<BackupOutcome> outcomes = await RunReferenceBackupAsync(
                plans, db, outputDir, storageDir, pgDump,
                useAge ? age : null, useAge ? ageRecipient : null);

            Assert.Equal(4, outcomes.Count);
            BackupOutcome failure = Assert.Single(outcomes, outcome => !outcome.Success);
            Assert.Equal(missingDatabase, failure.Plan.Database);
            Assert.Equal("schema-version-unavailable", failure.ErrorCode);
            Assert.Null(failure.ArchivePath);

            List<BackupOutcome> healthy = outcomes.Where(outcome => outcome.Success).ToList();
            Assert.Equal(3, healthy.Count);
            Assert.Contains(healthy, outcome => outcome.Plan.Kind == "registry");
            Assert.Contains(healthy, outcome => outcome.Plan.Database == db.SchoolADatabaseName);
            Assert.Contains(healthy, outcome => outcome.Plan.Database == db.SchoolBDatabaseName
                && outcome.Plan.Status == "Suspended");

            foreach (BackupOutcome outcome in healthy)
            {
                Assert.Matches("^[0-9a-f]{64}$", outcome.Sha256 ?? string.Empty);
                Assert.False(string.IsNullOrEmpty(outcome.SchemaVersion));
                Assert.False(string.IsNullOrEmpty(outcome.SnapshotAtUtc));

                string metaText = await File.ReadAllTextAsync(outcome.MetaPath!);
                string filesText = await File.ReadAllTextAsync(outcome.FilesManifestPath!);
                AssertNoSecrets(metaText, db, "backup sidecar");
                AssertNoSecrets(filesText, db, "files manifest");

                List<string> metaErrors = ValidateMeta(
                    outcome.MetaPath!, outcome.Plan,
                    outcome.Encrypted ? outcome.ArchivePath : null);
                Assert.Empty(metaErrors);

                List<string> fileErrors = ValidateFilesManifest(
                    outcome.FilesManifestPath!, storageDir, outcome.Plan.TenantId);
                Assert.Empty(fileErrors);

                if (outcome.Encrypted)
                {
                    Assert.True(File.Exists(outcome.ArchivePath));
                }
                else
                {
                    // Lab path without age: the dump stream was hashed and
                    // discarded; no plaintext archive may be left behind.
                    Assert.Null(outcome.ArchivePath);
                }
            }

            BackupOutcome suspended = healthy.Single(outcome => outcome.Plan.Database == db.SchoolBDatabaseName);
            string suspendedFiles = await File.ReadAllTextAsync(suspended.FilesManifestPath!);
            Assert.Contains("evidence/report-synthetic.txt", suspendedFiles);
            Assert.DoesNotContain("staged-uploads", suspendedFiles);
            Assert.DoesNotContain("transient-must-not-be-manifested", suspendedFiles);

            Assert.Empty(Directory.EnumerateFiles(outputDir, "*.dump", SearchOption.AllDirectories));
            AssertNoSecrets(JsonSerializer.Serialize(outcomes), db, "backup outcomes");
        }
        finally
        {
            DeleteDirectory(outputDir);
            DeleteDirectory(storageDir);
        }
    }

    // ------------------------------------------------------------------
    // Permanent-files manifest: missing / changed / meta mismatch reject
    // (pure file logic; also runs without a database)
    // ------------------------------------------------------------------

    [Fact]
    public void O04FilesManifestRejectsMissingChangedAndSidecarMismatchFiles()
    {
        string root = NewTempDirectory();
        try
        {
            Guid tenantId = Guid.NewGuid();
            string secretMarker = "synthetic-content-that-must-not-appear-in-manifests";
            WriteSyntheticFile(root, tenantId, "evidence/a.txt", secretMarker);
            WriteSyntheticFile(root, tenantId, "evidence/sub/b.txt", "synthetic-b");
            WriteSyntheticFile(root, tenantId, "import-previews/preview.tmp", "transient");

            var plan = new BackupPlan("school", "pencil2_msa_synthetic", tenantId, "Suspended");
            string archiveName = "pencil2_pencil2_msa_synthetic_20261214T010203.000000000Z.dump.age";
            string filesPath = Path.Combine(root, archiveName + ".files.json");
            BuildFilesManifest(plan, root, filesPath);

            string filesText = File.ReadAllText(filesPath);
            Assert.Contains(FilesSchema, filesText);
            Assert.Contains("evidence/a.txt", filesText);
            Assert.Contains("evidence/sub/b.txt", filesText);
            Assert.DoesNotContain("import-previews", filesText);
            Assert.DoesNotContain(secretMarker, filesText);
            Assert.Empty(ValidateFilesManifest(filesPath, root, tenantId));

            string metaPath = Path.Combine(root, archiveName + ".meta.json");
            WriteMetaJson(plan, archiveName, "test-schema-v1", new DateTimeOffset(2026, 12, 14, 1, 2, 3, TimeSpan.Zero),
                new string('0', 64), 3, Sha256File(filesPath), metaPath);
            Assert.Empty(ValidateMeta(metaPath, plan, archivePath: null));

            // Changed permanent file (same path, different bytes) rejects.
            string aPath = TenantFilePath(root, tenantId, "evidence/a.txt");
            File.AppendAllText(aPath, "-tampered");
            List<string> changedErrors = ValidateFilesManifest(filesPath, root, tenantId);
            Assert.NotEmpty(changedErrors);
            Assert.Contains(changedErrors, error => error.Contains("fingerprint", StringComparison.Ordinal));

            // Restored content validates again; a missing file rejects.
            WriteSyntheticFile(root, tenantId, "evidence/a.txt", secretMarker);
            Assert.Empty(ValidateFilesManifest(filesPath, root, tenantId));
            File.Delete(TenantFilePath(root, tenantId, "evidence/sub/b.txt"));
            List<string> missingErrors = ValidateFilesManifest(filesPath, root, tenantId);
            Assert.Contains(missingErrors, error => error.Contains("missing", StringComparison.Ordinal));

            // A sidecar whose files-manifest fingerprint disagrees rejects.
            WriteMetaJson(plan, archiveName, "test-schema-v1", new DateTimeOffset(2026, 12, 14, 1, 2, 3, TimeSpan.Zero),
                new string('0', 64), 3, new string('f', 64), metaPath);
            List<string> metaErrors = ValidateMeta(metaPath, plan, archivePath: null);
            Assert.NotEmpty(metaErrors);
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    // ------------------------------------------------------------------
    // Reference executor (Windows lab): mirrors backup.sh formats
    // ------------------------------------------------------------------

    private static async Task<IReadOnlyList<BackupOutcome>> RunReferenceBackupAsync(
        IReadOnlyList<BackupPlan> plans,
        MultiSchoolFixture db,
        string outputDir,
        string storageDir,
        string pgDumpPath,
        string? agePath,
        string? ageRecipient)
    {
        var outcomes = new List<BackupOutcome>();
        foreach (BackupPlan plan in plans)
        {
            string schemaVersion;
            try
            {
                schemaVersion = await SchemaVersionForPlanAsync(db, plan);
            }
            catch (Exception)
            {
                // Exception messages are deliberately dropped: they must
                // never reach the recorded outcome or any output file.
                outcomes.Add(new BackupOutcome(plan, false, "schema-version-unavailable",
                    null, null, null, 0, null, null, null, false));
                continue;
            }

            DateTimeOffset snapshot = DateTimeOffset.UtcNow;
            string archiveName = $"pencil2_{plan.Database}_{FormatBackupTimestamp(snapshot)}.dump.age";
            string snapshotText = FormatSnapshot(snapshot);
            string archivePath = Path.Combine(outputDir, archiveName);
            string filesPath = archivePath + ".files.json";
            string metaPath = archivePath + ".meta.json";

            try
            {
                (string sha256, long sizeBytes, bool encrypted) = await DumpOneAsync(
                    db, plan, pgDumpPath, agePath, ageRecipient, archivePath);
                BuildFilesManifest(plan, storageDir, filesPath);
                WriteMetaJson(plan, archiveName, schemaVersion, snapshot,
                    sha256, sizeBytes, Sha256File(filesPath), metaPath);
                outcomes.Add(new BackupOutcome(plan, true, null, schemaVersion, snapshotText,
                    sha256, sizeBytes, encrypted ? archivePath : null, metaPath, filesPath, encrypted));
            }
            catch (Exception)
            {
                outcomes.Add(new BackupOutcome(plan, false, "dump-failed", schemaVersion, snapshotText,
                    null, 0, null, null, null, false));
            }
        }

        return outcomes;
    }

    private static async Task<(string Sha256, long SizeBytes, bool Encrypted)> DumpOneAsync(
        MultiSchoolFixture db,
        BackupPlan plan,
        string pgDumpPath,
        string? agePath,
        string? ageRecipient,
        string archivePath)
    {
        string connectionString = AdminConnectionStringFor(db, plan.Database);
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        string host = (builder.Host ?? "localhost").Split(',')[0].Trim().Trim('[', ']');

        var dumpInfo = new ProcessStartInfo(pgDumpPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        dumpInfo.ArgumentList.Add("--format=custom");
        dumpInfo.ArgumentList.Add("--no-owner");
        dumpInfo.ArgumentList.Add("--no-privileges");
        dumpInfo.ArgumentList.Add("--host");
        dumpInfo.ArgumentList.Add(host);
        dumpInfo.ArgumentList.Add("--port");
        int port = builder.Port == 0 ? 5432 : builder.Port;
        dumpInfo.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        dumpInfo.ArgumentList.Add("--username");
        dumpInfo.ArgumentList.Add(builder.Username ?? string.Empty);
        dumpInfo.ArgumentList.Add("--dbname");
        dumpInfo.ArgumentList.Add(plan.Database);
        // The password travels only in the child environment, never argv.
        dumpInfo.Environment["PGPASSWORD"] = builder.Password ?? string.Empty;

        bool encrypted = agePath is not null && !string.IsNullOrWhiteSpace(ageRecipient);
        Process? ageProcess = null;
        if (encrypted)
        {
            var ageInfo = new ProcessStartInfo(agePath!)
            {
                RedirectStandardInput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            ageInfo.ArgumentList.Add("-r");
            ageInfo.ArgumentList.Add(ageRecipient!);
            ageInfo.ArgumentList.Add("-o");
            ageInfo.ArgumentList.Add(archivePath);
            ageProcess = Process.Start(ageInfo) ?? throw new InvalidOperationException("age did not start.");
            _ = ageProcess.StandardError.ReadToEndAsync();
        }

        using var dumpProcess = Process.Start(dumpInfo) ?? throw new InvalidOperationException("pg_dump did not start.");
        Task<string> dumpStderr = dumpProcess.StandardError.ReadToEndAsync();
        using var incremental = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long sizeBytes = 0;
        byte[] buffer = new byte[81920];
        int read;
        while ((read = await dumpProcess.StandardOutput.BaseStream.ReadAsync(
            buffer.AsMemory(0, buffer.Length))) > 0)
        {
            incremental.AppendData(buffer.AsSpan(0, read));
            sizeBytes += read;
            if (ageProcess is not null)
            {
                await ageProcess.StandardInput.BaseStream.WriteAsync(buffer.AsMemory(0, read));
            }
        }

        if (ageProcess is not null)
        {
            ageProcess.StandardInput.Close();
            await ageProcess.WaitForExitAsync();
        }

        await dumpProcess.WaitForExitAsync();
        _ = await dumpStderr;
        string sha256 = Convert.ToHexString(incremental.GetCurrentHash()).ToLowerInvariant();

        bool failed = dumpProcess.ExitCode != 0
            || (ageProcess is not null && ageProcess.ExitCode != 0);
        ageProcess?.Dispose();
        if (failed)
        {
            if (File.Exists(archivePath))
            {
                File.Delete(archivePath);
            }

            throw new InvalidOperationException("Encrypted dump failed.");
        }

        if (encrypted)
        {
            // The sidecar fingerprint is of the encrypted archive file,
            // exactly as backup.sh records it; the stream hash above is
            // only the lab fingerprint when no age run happened.
            sha256 = Sha256File(archivePath);
            sizeBytes = new FileInfo(archivePath).Length;
        }

        return (sha256, sizeBytes, encrypted);
    }

    private static void BuildFilesManifest(BackupPlan plan, string storageRoot, string manifestPath)
    {
        var collected = new List<(string Id, long Size, string Sha256)>();
        if (plan.TenantId is Guid tenantId)
        {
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
        }

        collected.Sort((left, right) => string.Compare(left.Id, right.Id, StringComparison.Ordinal));
        var manifest = new
        {
            schema = FilesSchema,
            tenantId = plan.TenantId?.ToString(),
            files = collected.Select(entry => new
            {
                id = entry.Id,
                size = entry.Size,
                sha256 = entry.Sha256,
            }).ToArray(),
        };
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest) + "\n", Encoding.UTF8);
    }

    private static void WriteMetaJson(
        BackupPlan plan,
        string archiveName,
        string schemaVersion,
        DateTimeOffset snapshot,
        string sha256,
        long sizeBytes,
        string filesManifestSha256,
        string metaPath)
    {
        var meta = new
        {
            schema = TargetSchema,
            database = plan.Database,
            kind = plan.Kind,
            tenantId = plan.TenantId?.ToString(),
            status = plan.Status,
            schemaVersion,
            snapshotAtUtc = FormatSnapshot(snapshot),
            sha256,
            sizeBytes,
            filesManifest = archiveName + ".files.json",
            filesManifestSha256,
        };
        File.WriteAllText(metaPath, JsonSerializer.Serialize(meta) + "\n", Encoding.UTF8);
    }

    private static List<string> ValidateMeta(string metaPath, BackupPlan plan, string? archivePath)
    {
        var errors = new List<string>();
        if (!File.Exists(metaPath))
        {
            errors.Add("sidecar is missing");
            return errors;
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(metaPath));
        JsonElement root = document.RootElement;
        if (GetString(root, "schema") != TargetSchema)
        {
            errors.Add("sidecar schema mismatch");
        }

        if (GetString(root, "database") != plan.Database)
        {
            errors.Add("sidecar database mismatch");
        }

        if (GetString(root, "kind") != plan.Kind)
        {
            errors.Add("sidecar kind mismatch");
        }

        if (GetString(root, "tenantId") != plan.TenantId?.ToString())
        {
            errors.Add("sidecar tenantId mismatch");
        }

        string? snapshot = GetString(root, "snapshotAtUtc");
        if (snapshot is null || !System.Text.RegularExpressions.Regex.IsMatch(
                snapshot, "^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$"))
        {
            errors.Add("sidecar snapshotAtUtc has the wrong shape");
        }

        if (archivePath is not null)
        {
            string archiveName = Path.GetFileName(archivePath);
            string prefix = $"pencil2_{plan.Database}_";
            if (archiveName.StartsWith(prefix, StringComparison.Ordinal)
                && archiveName.EndsWith(".dump.age", StringComparison.Ordinal))
            {
                int suffixLength = ".dump.age".Length;
                string stamp = archiveName[prefix.Length..^suffixLength];
                string expected = $"{stamp[0..4]}-{stamp[4..6]}-{stamp[6..8]}T{stamp[9..11]}:{stamp[11..13]}:{stamp[13..15]}Z";
                if (snapshot != expected)
                {
                    errors.Add("sidecar snapshotAtUtc differs from the archive filename timestamp");
                }
            }
            else
            {
                errors.Add("archive filename does not match the plan database");
            }

            if (File.Exists(archivePath) && GetString(root, "sha256") != Sha256File(archivePath))
            {
                errors.Add("sidecar sha256 differs from the archive");
            }
        }

        string? filesName = GetString(root, "filesManifest");
        string filesPath = filesName is null
            ? string.Empty
            : Path.Combine(Path.GetDirectoryName(metaPath) ?? string.Empty, filesName);
        if (string.IsNullOrEmpty(filesName) || !File.Exists(filesPath))
        {
            errors.Add("files manifest referenced by the sidecar is missing");
        }
        else if (GetString(root, "filesManifestSha256") != Sha256File(filesPath))
        {
            errors.Add("files manifest sha256 differs from the sidecar");
        }

        return errors;
    }

    private static List<string> ValidateFilesManifest(
        string manifestPath, string storageRoot, Guid? expectedTenantId)
    {
        var errors = new List<string>();
        if (!File.Exists(manifestPath))
        {
            errors.Add("files manifest is missing");
            return errors;
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        JsonElement root = document.RootElement;
        if (GetString(root, "schema") != FilesSchema)
        {
            errors.Add("files manifest schema mismatch");
        }

        if (GetString(root, "tenantId") != expectedTenantId?.ToString())
        {
            errors.Add("files manifest tenantId mismatch");
        }

        if (!root.TryGetProperty("files", out JsonElement files) || files.ValueKind != JsonValueKind.Array)
        {
            errors.Add("files manifest has no files array");
            return errors;
        }

        if (expectedTenantId is null)
        {
            if (files.GetArrayLength() != 0)
            {
                errors.Add("registry files manifest must be empty");
            }

            return errors;
        }

        string tenantDir = Path.GetFullPath(Path.Combine(
            storageRoot, expectedTenantId.Value.ToString("N")));
        foreach (JsonElement entry in files.EnumerateArray())
        {
            string? id = GetString(entry, "id");
            long size = entry.TryGetProperty("size", out JsonElement sizeElement)
                && sizeElement.TryGetInt64(out long parsedSize) ? parsedSize : -1;
            string? expectedSha = GetString(entry, "sha256");
            if (string.IsNullOrEmpty(id)
                || id.StartsWith('/') || id.Contains("..", StringComparison.Ordinal))
            {
                errors.Add($"unsafe permanent file id '{id}'");
                continue;
            }

            string path = Path.GetFullPath(Path.Combine(
                tenantDir, id.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(tenantDir + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !string.Equals(path, tenantDir, StringComparison.Ordinal))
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

    // ------------------------------------------------------------------
    // Live database helpers (all values parameterised; never logged)
    // ------------------------------------------------------------------

    private static async Task InsertTenantAsync(
        MultiSchoolFixture db,
        Guid tenantId,
        string loginCode,
        string databaseName,
        string status,
        string schemaVersion)
    {
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status,
                 cluster_id, database_name, credential_ref, schema_version)
            VALUES (@tenant_id, @login, 'Training', 'synthetic school', @status,
                    @cluster, @database, @credential_ref, @schema_version)
            """;
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        command.Parameters.Add(new NpgsqlParameter("login", NpgsqlDbType.Text) { Value = loginCode });
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = status });
        command.Parameters.Add(new NpgsqlParameter("cluster", NpgsqlDbType.Text) { Value = MultiSchoolFixture.SyntheticClusterId });
        command.Parameters.Add(new NpgsqlParameter("database", NpgsqlDbType.Text) { Value = databaseName });
        command.Parameters.Add(new NpgsqlParameter("credential_ref", NpgsqlDbType.Text) { Value = "synthetic-ref-" + Guid.NewGuid().ToString("N") });
        command.Parameters.Add(new NpgsqlParameter("schema_version", NpgsqlDbType.Text) { Value = schemaVersion });
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<IReadOnlyList<BackupPlan>> DiscoverPlansAsync(MultiSchoolFixture db)
    {
        var plans = new List<BackupPlan>
        {
            new("registry", db.RegistryDatabaseName, null, null),
        };
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT tenant_id, database_name, status FROM registry.tenants ORDER BY tenant_id";
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            plans.Add(new BackupPlan("school", reader.GetString(1), reader.GetGuid(0), reader.GetString(2)));
        }

        return plans;
    }

    private static string AdminConnectionStringFor(MultiSchoolFixture db, string databaseName)
    {
        if (databaseName == db.RegistryDatabaseName)
        {
            return db.RegistryAdmin;
        }

        if (databaseName == db.SchoolADatabaseName)
        {
            return db.AdminA;
        }

        if (databaseName == db.SchoolBDatabaseName)
        {
            return db.AdminB;
        }

        return WithDatabase(db.AdminA, databaseName);
    }

    private static async Task<string> SchemaVersionForPlanAsync(MultiSchoolFixture db, BackupPlan plan)
    {
        if (plan.Kind == "registry")
        {
            string tablesMd5 = await ScalarStringAsync(
                db.RegistryAdmin,
                "SELECT md5(string_agg(table_name, ',' ORDER BY table_name)) FROM information_schema.tables WHERE table_schema = 'registry'");
            return "registry-tables-md5:" + tablesMd5;
        }

        return await SchoolSchemaVersionAsync(AdminConnectionStringFor(db, plan.Database));
    }

    private static Task<string> SchoolSchemaVersionAsync(string adminConnectionString) =>
        ScalarStringAsync(
            adminConnectionString,
            "SELECT \"MigrationId\" FROM public.\"__EFMigrationsHistory\" ORDER BY \"MigrationId\" DESC LIMIT 1");

    private static async Task<string> ScalarStringAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        object? scalar = await command.ExecuteScalarAsync();
        return Assert.IsType<string>(scalar);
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

    private static string FormatBackupTimestamp(DateTimeOffset snapshot)
    {
        DateTime utc = snapshot.UtcDateTime;
        string seconds = utc.ToString("yyyyMMddTHHmmss", CultureInfo.InvariantCulture);
        long fraction9 = utc.Ticks % 10_000_000L * 100L;
        return $"{seconds}.{fraction9:000000000}Z";
    }

    private static string FormatSnapshot(DateTimeOffset snapshot) =>
        snapshot.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static string TenantFilePath(string storageRoot, Guid tenantId, string id) =>
        Path.Combine(storageRoot, tenantId.ToString("N"), id.Replace('/', Path.DirectorySeparatorChar));

    private static void WriteSyntheticFile(string root, Guid tenantId, string id, string contents)
    {
        string path = TenantFilePath(root, tenantId, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents, Encoding.UTF8);
    }

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-b11-o04-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static string? ResolvePgDumpPath()
    {
        string? direct = Environment.GetEnvironmentVariable("PENCIL2_TEST_PGDUMP_PATH");
        if (!string.IsNullOrWhiteSpace(direct) && File.Exists(direct))
        {
            return direct;
        }

        return FindTool("pg_dump", "PENCIL2_TEST_PG_BIN");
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

    private static string WithDatabase(string connectionString, string databaseName)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Database = databaseName };
        return builder.ConnectionString;
    }

    private static void AssertNoSecrets(string text, MultiSchoolFixture db, string label)
    {
        string[] secrets =
        [
            db.RegistryAdmin, db.RegistryReader, db.SchoolA, db.SchoolB,
            db.AdminA, db.AdminB, db.RegistryAppender, db.RegistrySupport,
        ];
        foreach (string connectionString in secrets.Distinct(StringComparer.Ordinal))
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

    private static string ReadDeployScript(string name)
    {
        string root = FindRepoRoot();
        string path = Path.Combine(root, "deploy", "postgresql", "scripts", name);
        Assert.True(File.Exists(path), $"Expected deploy script at {path}.");
        return File.ReadAllText(path);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "deploy", "postgresql", "scripts", "backup.sh"))
                && File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the repository root containing deploy/postgresql/scripts/backup.sh.");
    }
}
