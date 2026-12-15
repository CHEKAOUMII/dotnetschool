using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pencil2.Migrator.Schools.Setup;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Explicit synthetic backup-evidence fixture for the step-7 backup check
/// (review #6): writes the same on-disk contract <c>backup.sh</c> publishes
/// (archive + <c>.meta.json</c> sidecar + files manifest, or a
/// backup-targets report) with real SHA-256 digests of the fixture bytes, so
/// the verifier's integrity checks run for real in an isolated lab. Expected
/// values are parameters here; production callers always pass the planned
/// tenant/destination and the compiled schema head.
/// </summary>
internal static class SchoolBackupEvidenceFixture
{
    internal const string Head = "20261214_SyntheticHead";

    internal static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>
    /// Writes one archive/sidecar/files-manifest triple into
    /// <paramref name="directory"/> and returns the sidecar path. Tamper
    /// switches exist only to prove the verifier rejects each defect.
    /// </summary>
    internal static string WriteDirectoryEvidence(
        string directory,
        Guid tenantId,
        string databaseName,
        string schemaVersion = Head,
        string kind = "school",
        DateTimeOffset? snapshotAtUtc = null,
        bool corruptArchiveAfterMeta = false,
        bool corruptFilesManifestAfterMeta = false,
        bool omitArchive = false,
        bool omitFilesManifest = false)
    {
        Directory.CreateDirectory(directory);
        byte[] archiveBytes = Encoding.UTF8.GetBytes("synthetic-backup-archive-" + Guid.NewGuid().ToString("N"));
        byte[] filesBytes = Encoding.UTF8.GetBytes("{\"schema\":\"pencil2.files.v1\",\"tenantId\":null,\"files\":[]}\n");
        string archiveName = $"pencil2_{databaseName}_20261215T000000.000000000.dump.age";
        string filesName = archiveName + ".files.json";
        string archivePath = Path.Combine(directory, archiveName);
        string filesPath = Path.Combine(directory, filesName);
        if (!omitArchive)
        {
            File.WriteAllBytes(archivePath, archiveBytes);
        }

        if (!omitFilesManifest)
        {
            File.WriteAllBytes(filesPath, filesBytes);
        }

        var meta = new
        {
            schema = SchoolBackupEvidence.TargetSchema,
            database = databaseName,
            kind,
            tenantId,
            status = "Provisioning",
            schemaVersion,
            snapshotAtUtc = (snapshotAtUtc ?? DateTimeOffset.UtcNow).ToString("o"),
            sha256 = Sha256Hex(archiveBytes),
            sizeBytes = archiveBytes.Length,
            filesManifest = filesName,
            filesManifestSha256 = Sha256Hex(filesBytes),
        };
        string metaPath = archivePath + ".meta.json";
        File.WriteAllText(metaPath, JsonSerializer.Serialize(meta));

        if (corruptArchiveAfterMeta && File.Exists(archivePath))
        {
            File.WriteAllBytes(archivePath, Encoding.UTF8.GetBytes("tampered-archive-bytes"));
        }

        if (corruptFilesManifestAfterMeta && File.Exists(filesPath))
        {
            File.WriteAllBytes(filesPath, Encoding.UTF8.GetBytes("tampered-files-manifest"));
        }

        return metaPath;
    }

    /// <summary>Writes a backup-targets run report with one entry for the given values.</summary>
    internal static string WriteTargetsReport(
        string path,
        Guid tenantId,
        string schemaVersion = Head,
        string status = "ok",
        string? errorCode = null,
        string kind = "school",
        DateTimeOffset? snapshotAtUtc = null)
    {
        var report = new
        {
            schema = SchoolBackupEvidence.TargetsSchema,
            measuredAtUtc = (snapshotAtUtc ?? DateTimeOffset.UtcNow).ToString("o"),
            targets = new[]
            {
                new
                {
                    kind,
                    tenantId,
                    status,
                    registryStatus = "Provisioning",
                    errorCode,
                    schemaVersion,
                    snapshotAtUtc = (snapshotAtUtc ?? DateTimeOffset.UtcNow).ToString("o"),
                    sha256 = Sha256Hex(Encoding.UTF8.GetBytes("synthetic-report-archive-" + tenantId.ToString("N"))),
                    sizeBytes = 1234L,
                },
            },
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(report));
        return path;
    }
}

public sealed class SchoolBackupEvidenceTests
{
    private static readonly Guid TenantId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private const string Database = "p2_school_demo";

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pencil2-backup-evidence-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static Task<SchoolBackupEvidence.Result> VerifyAsync(string? path) =>
        SchoolBackupEvidence.VerifyAsync(path, TenantId, Database, SchoolBackupEvidenceFixture.Head, Now);

    [Fact]
    public async Task MissingOrUnconfiguredEvidenceFailsClosed()
    {
        Assert.False((await VerifyAsync(null)).Passed);
        Assert.False((await VerifyAsync("   ")).Passed);
        Assert.False((await VerifyAsync("relative/backup-evidence")).Passed);
        string missing = Path.Combine(Path.GetTempPath(), "pencil2-backup-missing-" + Guid.NewGuid().ToString("N"));
        Assert.False((await VerifyAsync(missing)).Passed);
    }

    [Fact]
    public async Task DirectoryEvidenceWithMatchingArchivePasses()
    {
        string dir = NewTempDir();
        try
        {
            SchoolBackupEvidenceFixture.WriteDirectoryEvidence(dir, TenantId, Database, snapshotAtUtc: Now.AddMinutes(-5));
            SchoolBackupEvidence.Result result = await VerifyAsync(dir);
            Assert.True(result.Passed, result.Detail);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task SidecarFileEvidencePasses()
    {
        string dir = NewTempDir();
        try
        {
            string meta = SchoolBackupEvidenceFixture.WriteDirectoryEvidence(dir, TenantId, Database, snapshotAtUtc: Now.AddMinutes(-5));
            SchoolBackupEvidence.Result result = await VerifyAsync(meta);
            Assert.True(result.Passed, result.Detail);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("other-tenant")]
    [InlineData("other-database")]
    [InlineData("other-schema")]
    [InlineData("registry-kind")]
    public async Task EvidenceForAnotherTargetFails(string defect)
    {
        string dir = NewTempDir();
        try
        {
            Guid tenant = defect == "other-tenant" ? Guid.NewGuid() : TenantId;
            string database = defect == "other-database" ? "p2_school_other" : Database;
            string schema = defect == "other-schema" ? "20200101_OldHead" : SchoolBackupEvidenceFixture.Head;
            string kind = defect == "registry-kind" ? "registry" : "school";
            SchoolBackupEvidenceFixture.WriteDirectoryEvidence(
                dir, tenant, database, schema, kind, snapshotAtUtc: Now.AddMinutes(-5));
            Assert.False((await VerifyAsync(dir)).Passed);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("corrupt-archive")]
    [InlineData("corrupt-files")]
    [InlineData("missing-archive")]
    [InlineData("missing-files")]
    [InlineData("future-snapshot")]
    public async Task TamperedOrIncompleteEvidenceFails(string defect)
    {
        string dir = NewTempDir();
        try
        {
            SchoolBackupEvidenceFixture.WriteDirectoryEvidence(
                dir, TenantId, Database,
                snapshotAtUtc: defect == "future-snapshot" ? Now.AddHours(1) : Now.AddMinutes(-5),
                corruptArchiveAfterMeta: defect == "corrupt-archive",
                corruptFilesManifestAfterMeta: defect == "corrupt-files",
                omitArchive: defect == "missing-archive",
                omitFilesManifest: defect == "missing-files");
            Assert.False((await VerifyAsync(dir)).Passed);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task MonitoringSummaryAloneCannotProveBackupOfThisDatabase()
    {
        string dir = NewTempDir();
        try
        {
            string report = Path.Combine(dir, "backup-targets.json");
            SchoolBackupEvidenceFixture.WriteTargetsReport(report, TenantId, snapshotAtUtc: Now.AddMinutes(-5));
            Assert.False((await VerifyAsync(report)).Passed);

            SchoolBackupEvidenceFixture.WriteTargetsReport(
                report, TenantId, status: "failed", errorCode: "dump-failed", snapshotAtUtc: Now.AddMinutes(-5));
            Assert.False((await VerifyAsync(report)).Passed);

            SchoolBackupEvidenceFixture.WriteTargetsReport(report, Guid.NewGuid(), snapshotAtUtc: Now.AddMinutes(-5));
            Assert.False((await VerifyAsync(report)).Passed);

            SchoolBackupEvidenceFixture.WriteTargetsReport(
                report, TenantId, schemaVersion: "20200101_OldHead", snapshotAtUtc: Now.AddMinutes(-5));
            Assert.False((await VerifyAsync(report)).Passed);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
