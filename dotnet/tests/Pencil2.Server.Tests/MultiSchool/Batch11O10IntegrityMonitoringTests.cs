using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// O10 acceptance tests (multi-school batch 11, Spec 3.5): a periodic restore
/// verification must fail explicitly -- never declare backup success -- when a
/// permanent file from the fixed-version list is missing, a fingerprint
/// differs, the WAL chain is broken (missing segment or archive_status gap),
/// the last recoverable point lags beyond the proposed D03 RPO target, or the
/// measurement evidence is absent. Every rejection records a tenant-named
/// alarm (tenant, reason, timestamp) and removes the success stamp until a
/// clean re-check. The scenarios run the real
/// <c>deploy/postgresql/monitoring/monitor.py integrity</c> entry point
/// against synthetic bundles in a temporary directory: no cluster, network,
/// or real backup is touched, and no database is required. The PowerShell and
/// bash companions are checked for the same shared reason codes statically.
/// </summary>
public sealed class Batch11O10IntegrityMonitoringTests
{
    private const string Tenant = "synthetic-tenant-a";
    private const string Measured = "2026-12-14T03:00:00Z";
    private const string Checked = "2026-12-14T03:05:00Z";
    private const string LastRecoverable = "2026-12-14T02:55:00Z";
    private const string Secret = "synthetic-student-secret-must-not-leak";

    private static readonly string[] Segments =
    [
        "000000010000000000000001",
        "000000010000000000000002",
        "000000010000000000000003",
    ];

    private static readonly (string Name, byte[] Data)[] PermanentFiles =
    [
        ("identity.txt", Encoding.ASCII.GetBytes("synthetic-permanent-v1\n")),
        ("logo.bin", Enumerable.Range(0, 32).Select(i => (byte)i).ToArray()),
    ];

    [Fact]
    public void IntactChainSucceedsAndStampsSuccess()
    {
        using Bundle bundle = BuildBundle();
        (int exit, JsonElement report, string stderr) = RunIntegrity(bundle, Checked);
        Assert.Equal(0, exit);
        Assert.Equal("ok", report.GetProperty("status").GetString());
        Assert.Equal(Tenant, report.GetProperty("tenantId").GetString());
        Assert.True(File.Exists(SuccessStamp(bundle)));
        Assert.Equal("ok", ReadLatest(bundle).GetProperty("status").GetString());
        Assert.False(File.Exists(AlarmLog(bundle)));
        Assert.DoesNotContain(Secret, report.GetRawText() + stderr);
    }

    [Fact]
    public void MissingPermanentFileIsRejectedWithNamedAlarm()
    {
        using Bundle bundle = BuildBundle();
        File.Delete(Path.Combine(bundle.FilesDir, "identity.txt"));
        AssertRejected(bundle, "permanent-file-missing");
    }

    [Fact]
    public void OneByteChangeInPermanentFileIsRejected()
    {
        using Bundle bundle = BuildBundle();
        FlipByte(Path.Combine(bundle.FilesDir, "logo.bin"));
        AssertRejected(bundle, "permanent-file-fingerprint-mismatch");
    }

    [Fact]
    public void MissingIntermediateSegmentInManifestIsRejected()
    {
        using Bundle bundle = BuildBundle();
        EditEvidence(bundle, document =>
        {
            RemoveWalEntry(document, "segments", Segments[1]);
            RemoveWalEntry(document, "archiveStatus", Segments[1]);
        });
        JsonElement report = AssertRejected(bundle, "wal-chain-gap");
        Assert.Equal(Segments[1], report.GetProperty("detail").GetString());
    }

    [Fact]
    public void DeletedSegmentFileIsRejected()
    {
        using Bundle bundle = BuildBundle();
        File.Delete(Path.Combine(bundle.WalDir, Segments[1]));
        AssertRejected(bundle, "wal-segment-missing");
    }

    [Fact]
    public void CorruptSegmentIsRejected()
    {
        using Bundle bundle = BuildBundle();
        FlipByte(Path.Combine(bundle.WalDir, Segments[2]));
        AssertRejected(bundle, "wal-segment-corrupt");
    }

    [Fact]
    public void ArchiveStatusGapIsRejected()
    {
        using Bundle bundle = BuildBundle();
        EditEvidence(bundle, document =>
        {
            foreach (JsonNode? entry in document["wal"]!["archiveStatus"]!.AsArray())
            {
                if (entry!["name"]!.GetValue<string>() == Segments[1])
                {
                    entry["status"] = "ready";
                }
            }
        });
        File.Delete(Path.Combine(bundle.WalDir, "archive_status", Segments[1] + ".done"));
        AssertRejected(bundle, "wal-archive-gap");
    }

    [Fact]
    public void StaleRecoverablePointBeyondProposedRpoIsRejected()
    {
        using Bundle bundle = BuildBundle();
        // 16 minutes after the last recoverable point exceeds the proposed 15-minute D03 target.
        AssertRejected(bundle, "wal-recoverable-stale", now: "2026-12-14T03:11:00Z");
    }

    [Fact]
    public void MissingMeasurementEvidenceIsRejected()
    {
        using Bundle bundle = BuildBundle();
        File.Delete(Path.Combine(bundle.Dir, "integrity.json"));
        SeedSuccessStamp(bundle);
        (int exit, JsonElement report, _) = RunIntegrity(bundle, Checked);
        Assert.Equal(1, exit);
        Assert.Equal("evidence-missing", report.GetProperty("reason").GetString());
        Assert.Equal(Tenant, report.GetProperty("tenantId").GetString());
        Assert.False(File.Exists(SuccessStamp(bundle)));
    }

    [Fact]
    public void CleanRecheckAfterRepairClearsTheBlock()
    {
        using Bundle bundle = BuildBundle();
        File.Delete(Path.Combine(bundle.FilesDir, "identity.txt"));
        AssertRejected(bundle, "permanent-file-missing");
        File.WriteAllBytes(Path.Combine(bundle.FilesDir, "identity.txt"), PermanentFiles[0].Data);
        (int exit, JsonElement report, _) = RunIntegrity(bundle, Checked);
        Assert.Equal(0, exit);
        Assert.Equal("ok", report.GetProperty("status").GetString());
        Assert.True(File.Exists(SuccessStamp(bundle)));
    }

    [Fact]
    public void CompanionScriptsShareTheReasonCodesAndSuccessBlock()
    {
        string root = RepoRoot();
        string ps1 = File.ReadAllText(Path.Combine(root, "deploy", "postgresql", "scripts", "check-wal-chain.ps1"));
        string bash = File.ReadAllText(Path.Combine(root, "deploy", "postgresql", "scripts", "verify-restore.sh"));
        string monitor = File.ReadAllText(Path.Combine(root, "deploy", "postgresql", "monitoring", "monitor.py"));
        string[] reasons =
        [
            "evidence-missing", "evidence-invalid", "permanent-file-missing",
            "permanent-file-fingerprint-mismatch", "wal-chain-gap", "wal-archive-gap",
            "wal-segment-missing", "wal-segment-corrupt", "wal-recoverable-stale",
        ];
        foreach (string reason in reasons)
        {
            Assert.Contains(reason, ps1, StringComparison.Ordinal);
            Assert.Contains(reason, monitor, StringComparison.Ordinal);
        }
        foreach (string reason in reasons.Where(r => r is "evidence-missing" or "evidence-invalid"
            or "permanent-file-fingerprint-mismatch" or "restore-failed" or "restore-verification-failed"))
        {
            Assert.Contains(reason, bash, StringComparison.Ordinal);
        }
        Assert.Contains("monitor.py integrity", bash, StringComparison.Ordinal);
        Assert.Contains("integrity-success", ps1, StringComparison.Ordinal);
        Assert.Contains("integrity-success", bash, StringComparison.Ordinal);
        Assert.Contains("backup-integrity-", monitor, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // Bundle construction (synthetic files only)
    // ------------------------------------------------------------------

    private sealed class Bundle : IDisposable
    {
        internal required string Dir { get; init; }
        internal required string StateDir { get; init; }
        internal string FilesDir => Path.Combine(Dir, "files");
        internal string WalDir => Path.Combine(Dir, "wal");
        public void Dispose()
        {
            try { Directory.Delete(Dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            try { Directory.Delete(StateDir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static Bundle BuildBundle()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pencil2-o10-" + Guid.NewGuid().ToString("N"));
        string stateDir = dir + "-state";
        Directory.CreateDirectory(Path.Combine(dir, "files"));
        Directory.CreateDirectory(Path.Combine(dir, "wal", "archive_status"));
        Directory.CreateDirectory(stateDir);
        var bundle = new Bundle { Dir = dir, StateDir = stateDir };
        foreach ((string name, byte[] data) in PermanentFiles)
        {
            File.WriteAllBytes(Path.Combine(bundle.FilesDir, name), data);
        }
        foreach (string segment in Segments)
        {
            File.WriteAllBytes(Path.Combine(bundle.WalDir, segment), WalPayload(segment));
            File.WriteAllText(Path.Combine(bundle.WalDir, "archive_status", segment + ".done"), string.Empty);
        }
        var document = new Dictionary<string, object>
        {
            ["schema"] = 1,
            ["tenantId"] = Tenant,
            ["measuredAtUtc"] = Measured,
            ["note"] = Secret,
            ["files"] = PermanentFiles.Select(f => Entry(f.Name, f.Data)).ToArray(),
            ["wal"] = new Dictionary<string, object>
            {
                ["firstSegment"] = Segments[0],
                ["lastSegment"] = Segments[^1],
                ["segments"] = Segments.Select(s => Entry(s, WalPayload(s))).ToArray(),
                ["archiveStatus"] = Segments.Select(s => new Dictionary<string, object>
                {
                    ["name"] = s,
                    ["status"] = "done",
                }).ToArray(),
                ["lastRecoverableAtUtc"] = LastRecoverable,
            },
        };
        File.WriteAllText(Path.Combine(dir, "integrity.json"), JsonSerializer.Serialize(document));
        return bundle;
    }

    private static byte[] WalPayload(string segment) =>
        Encoding.ASCII.GetBytes($"synthetic-wal-{segment[^1]}\nsynthetic-wal-{segment[^1]}\n");

    private static Dictionary<string, object> Entry(string name, byte[] data) =>
        new()
        {
            ["name"] = name,
            ["size"] = data.Length,
            ["sha256"] = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(),
        };

    private static void EditEvidence(Bundle bundle, Action<JsonObject> mutate)
    {
        string path = Path.Combine(bundle.Dir, "integrity.json");
        JsonObject document = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        mutate(document);
        File.WriteAllText(path, document.ToJsonString());
    }

    private static void RemoveWalEntry(JsonObject document, string field, string segment)
    {
        JsonArray entries = document["wal"]![field]!.AsArray();
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (entries[i]!["name"]!.GetValue<string>() == segment)
            {
                entries.RemoveAt(i);
            }
        }
    }

    private static void FlipByte(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        data[0] ^= 0x01;
        File.WriteAllBytes(path, data);
    }

    // ------------------------------------------------------------------
    // Runner and assertions
    // ------------------------------------------------------------------

    private static string SuccessStamp(Bundle bundle) =>
        Path.Combine(bundle.StateDir, Tenant + ".integrity-success.json");

    private static string AlarmLog(Bundle bundle) =>
        Path.Combine(bundle.StateDir, "integrity-alarms.jsonl");

    private static void SeedSuccessStamp(Bundle bundle)
    {
        Directory.CreateDirectory(bundle.StateDir);
        File.WriteAllText(SuccessStamp(bundle), "prior");
    }

    private static JsonElement ReadLatest(Bundle bundle)
    {
        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(bundle.StateDir, Tenant + ".integrity.json")));
        return document.RootElement.Clone();
    }

    private static JsonElement AssertRejected(Bundle bundle, string reason, string now = Checked)
    {
        SeedSuccessStamp(bundle);
        (int exit, JsonElement report, string stderr) = RunIntegrity(bundle, now);
        Assert.Equal(1, exit);
        Assert.Equal("failed", report.GetProperty("status").GetString());
        Assert.Equal(reason, report.GetProperty("reason").GetString());
        Assert.Equal(Tenant, report.GetProperty("tenantId").GetString());
        Assert.Equal("backup-integrity-" + Tenant, report.GetProperty("incident").GetString());
        JsonElement latest = ReadLatest(bundle);
        Assert.Equal(reason, latest.GetProperty("reason").GetString());
        Assert.Equal(now, latest.GetProperty("checkedAtUtc").GetString());
        string alarms = File.ReadAllText(AlarmLog(bundle));
        Assert.Contains(reason, alarms, StringComparison.Ordinal);
        Assert.Contains(Tenant, alarms, StringComparison.Ordinal);
        Assert.False(File.Exists(SuccessStamp(bundle)), "A rejection must block any prior success stamp.");
        Assert.DoesNotContain(Secret, report.GetRawText() + stderr + alarms);
        return report;
    }

    private static (int Exit, JsonElement Report, string Stderr) RunIntegrity(Bundle bundle, string now)
    {
        string monitor = Path.Combine(RepoRoot(), "deploy", "postgresql", "monitoring", "monitor.py");
        Assert.True(File.Exists(monitor), $"monitor.py not found at {monitor}");
        string[] common =
        [
            "integrity",
            "--bundle", bundle.Dir,
            "--state-dir", bundle.StateDir,
            "--tenant-id", Tenant,
            "--now", now,
        ];
        var candidates = new List<(string FileName, string[] Prefix)>
        {
            ("python", []),
            ("python3", []),
            ("py", ["-3"]),
        };
        string? configured = Environment.GetEnvironmentVariable("PENCIL2_PYTHON");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            candidates.Insert(0, (configured, []));
        }
        foreach ((string fileName, string[] prefix) in candidates)
        {
            try
            {
                using var process = new Process();
                process.StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                foreach (string arg in prefix) { process.StartInfo.ArgumentList.Add(arg); }
                process.StartInfo.ArgumentList.Add(monitor);
                foreach (string arg in common) { process.StartInfo.ArgumentList.Add(arg); }
                process.Start();
                string stdout = process.StandardOutput.ReadToEnd();
                string stderr = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(120_000))
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                    Assert.Fail("The integrity checker did not finish within 120 seconds.");
                }
                JsonElement report;
                try
                {
                    using JsonDocument parsed = JsonDocument.Parse(stdout);
                    report = parsed.RootElement.Clone();
                }
                catch (JsonException)
                {
                    // A stub launcher (for example the Microsoft Store python stub)
                    // produces no report; try the next candidate shape.
                    continue;
                }
                return (process.ExitCode, report, stderr);
            }
            catch (Win32Exception)
            {
                // Candidate executable is unavailable; try the next shape.
            }
            catch (IOException)
            {
                // Candidate executable is unavailable; try the next shape.
            }
        }
        Assert.Fail("Python 3 is required to run deploy/postgresql/monitoring/monitor.py (set PENCIL2_PYTHON).");
        throw new InvalidOperationException("unreachable");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 12 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "deploy", "postgresql", "monitoring", "monitor.py")))
            {
                return dir.FullName;
            }
        }
        Assert.Fail("Repository root containing deploy/postgresql/monitoring/monitor.py was not found.");
        throw new InvalidOperationException("unreachable");
    }
}
