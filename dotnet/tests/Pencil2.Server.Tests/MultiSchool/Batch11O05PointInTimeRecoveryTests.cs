using System.Security.Cryptography;
using Npgsql;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 11 / O05 — independent point-in-time recovery of school B and of
/// the central registry (spec sections 3.5 and O05), against the PROPOSED
/// D03 targets only: maximum data loss 15 minutes for each target, school
/// recovery 2 hours, registry recovery 30 minutes. Nothing here is an
/// operational acceptance or a D03 sign-off: every measurement evaluation
/// leaves <c>AcceptedForOperations</c> false by construction.
///
/// Physical cluster PITR (pg_basebackup + WAL archive +
/// recovery_target_time on a second loopback PostgreSQL 19 cluster) is
/// exercised by <c>deploy/postgresql/scripts/pitr-restore.ps1</c> and
/// <c>wal-archive-check.ps1</c> on the coordinator lab. This file proves
/// the Pencil2-level invariants the drill must preserve on the restored
/// state: school B returns to the known point while school A keeps its
/// post-target writes; the registry restored alone reproduces TenantId,
/// destination, suspension status and AccessGeneration; missing or
/// fingerprint-mismatched permanent files are rejected; pre-restore
/// sessions are invalid after the post-restore generation bump (the
/// operator contract also documented in the script report); and a
/// missing or over-target RPO/RTO measurement is rejected. The "restore"
/// steps below model, at row level on the fixture databases, exactly the
/// committed-after-target rows a physical PITR discards — they do not
/// replace the script drill.
/// </summary>
public sealed class Batch11O05PointInTimeRecoveryTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private const int ProposedRpoMinutes = 15;
    private const int ProposedSchoolRtoMinutes = 120;
    private const int ProposedRegistryRtoMinutes = 30;

    private sealed record ManifestEntry(string RelativePath, long SizeBytes, string Sha256Hex);

    private sealed record RoutingSnapshot(
        Guid TenantId,
        string LoginCodeNormalized,
        string Status,
        string ClusterId,
        string DatabaseName,
        long AccessGeneration,
        long Revision,
        string DisplayName);

    private sealed record O05MeasurementEvaluation(
        bool WithinProposedTargets,
        bool AcceptedForOperations,
        TimeSpan? Rpo,
        TimeSpan? Rto,
        IReadOnlyList<string> RejectionReasons);

    // ---- Measurement contract (mirrors EvaluateReport in pitr-restore.ps1) ----

    private static O05MeasurementEvaluation EvaluateMeasurement(
        string targetKind,
        DateTimeOffset? faultAtUtc,
        DateTimeOffset? lastRecoverableAtUtc,
        DateTimeOffset? detectedAtUtc,
        DateTimeOffset? verifiedAtUtc)
    {
        var reasons = new List<string>();
        int? rtoLimitMinutes = targetKind switch
        {
            "SchoolB" or "School" => ProposedSchoolRtoMinutes,
            "Registry" => ProposedRegistryRtoMinutes,
            _ => null,
        };
        if (rtoLimitMinutes is null)
        {
            reasons.Add("unknown-target-kind");
        }

        if (faultAtUtc is null) { reasons.Add("measurement-missing:faultAtUtc"); }
        if (lastRecoverableAtUtc is null) { reasons.Add("measurement-missing:lastRecoverableAtUtc"); }
        if (detectedAtUtc is null) { reasons.Add("measurement-missing:detectedAtUtc"); }
        if (verifiedAtUtc is null) { reasons.Add("measurement-missing:verifiedAtUtc"); }

        TimeSpan? rpo = null;
        if (faultAtUtc is not null && lastRecoverableAtUtc is not null)
        {
            rpo = faultAtUtc.Value - lastRecoverableAtUtc.Value;
            if (rpo.Value < TimeSpan.Zero) { reasons.Add("measurement-negative-rpo"); }
            if (rpo.Value > TimeSpan.FromMinutes(ProposedRpoMinutes)) { reasons.Add("rpo-exceeds-proposed-target"); }
        }

        TimeSpan? rto = null;
        if (detectedAtUtc is not null && verifiedAtUtc is not null)
        {
            rto = verifiedAtUtc.Value - detectedAtUtc.Value;
            if (rto.Value < TimeSpan.Zero) { reasons.Add("measurement-negative-rto"); }
            if (rtoLimitMinutes is not null && rto.Value > TimeSpan.FromMinutes(rtoLimitMinutes.Value))
            {
                reasons.Add("rto-exceeds-proposed-target");
            }
        }

        return new O05MeasurementEvaluation(
            WithinProposedTargets: reasons.Count == 0,
            // Simulation only: a measurement inside the proposed targets is
            // still never an operational acceptance (D03 sign-off pending).
            AcceptedForOperations: false,
            Rpo: rpo,
            Rto: rto,
            RejectionReasons: reasons);
    }

    [Theory]
    [InlineData("SchoolB", 119)]
    [InlineData("Registry", 29)]
    public void MeasurementWithinProposedTargetsIsSimulationOnlyNotOperationalAcceptance(string targetKind, int rtoMinutes)
    {
        var faultAt = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        O05MeasurementEvaluation result = EvaluateMeasurement(
            targetKind,
            faultAtUtc: faultAt,
            lastRecoverableAtUtc: faultAt.AddMinutes(-5),
            detectedAtUtc: faultAt,
            verifiedAtUtc: faultAt.AddMinutes(rtoMinutes));

        Assert.True(result.WithinProposedTargets);
        Assert.False(result.AcceptedForOperations);
        Assert.Equal(TimeSpan.FromMinutes(5), result.Rpo);
        Assert.Equal(TimeSpan.FromMinutes(rtoMinutes), result.Rto);
        Assert.Empty(result.RejectionReasons);
    }

    [Fact]
    public void MeasurementMissingOrExceedingProposedTargetIsRejected()
    {
        var faultAt = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

        O05MeasurementEvaluation missingLast = EvaluateMeasurement(
            "SchoolB", faultAt, null, faultAt, faultAt.AddMinutes(10));
        Assert.False(missingLast.WithinProposedTargets);
        Assert.Contains("measurement-missing:lastRecoverableAtUtc", missingLast.RejectionReasons);

        O05MeasurementEvaluation missingVerified = EvaluateMeasurement(
            "Registry", faultAt, faultAt.AddMinutes(-1), faultAt, null);
        Assert.False(missingVerified.WithinProposedTargets);
        Assert.Contains("measurement-missing:verifiedAtUtc", missingVerified.RejectionReasons);

        O05MeasurementEvaluation rpoOverrun = EvaluateMeasurement(
            "SchoolB", faultAt, faultAt.AddMinutes(-16), faultAt, faultAt.AddMinutes(10));
        Assert.False(rpoOverrun.WithinProposedTargets);
        Assert.Contains("rpo-exceeds-proposed-target", rpoOverrun.RejectionReasons);

        O05MeasurementEvaluation registryRtoOverrun = EvaluateMeasurement(
            "Registry", faultAt, faultAt.AddMinutes(-1), faultAt, faultAt.AddMinutes(31));
        Assert.False(registryRtoOverrun.WithinProposedTargets);
        Assert.Contains("rto-exceeds-proposed-target", registryRtoOverrun.RejectionReasons);

        O05MeasurementEvaluation schoolRtoOverrun = EvaluateMeasurement(
            "SchoolB", faultAt, faultAt.AddMinutes(-1), faultAt, faultAt.AddHours(2).AddMinutes(1));
        Assert.False(schoolRtoOverrun.WithinProposedTargets);
        Assert.Contains("rto-exceeds-proposed-target", schoolRtoOverrun.RejectionReasons);

        O05MeasurementEvaluation unknownKind = EvaluateMeasurement(
            "Unknown", faultAt, faultAt.AddMinutes(-1), faultAt, faultAt.AddMinutes(1));
        Assert.False(unknownKind.WithinProposedTargets);
        Assert.Contains("unknown-target-kind", unknownKind.RejectionReasons);
    }

    // ---- Session-generation contract after a restore (documented contract) ----
    // Mirrors ServerContextMiddleware: a session row lives in the school
    // database, but is only valid while its tenant and AccessGeneration
    // still match the live registry decision. A restore must therefore
    // bump the registry generation (and delete pre-restore sessions), so
    // a session issued before the restore can never become valid again.

    [Theory]
    [InlineData(2L, 2L, true)]
    [InlineData(1L, 2L, false)]
    [InlineData(3L, 2L, false)]
    public void SessionAccessGenerationMustMatchLiveRegistryGeneration(long sessionGeneration, long registryGeneration, bool expectedValid)
    {
        Assert.Equal(expectedValid, IsSessionValidForGeneration(sessionGeneration, registryGeneration));
    }

    [Fact]
    public void SessionWithoutAccessGenerationIsNeverValidAfterRestore()
    {
        Assert.False(IsSessionValidForGeneration(null, 1L));
    }

    private static bool IsSessionValidForGeneration(long? sessionAccessGeneration, long liveRegistryAccessGeneration) =>
        sessionAccessGeneration is not null && sessionAccessGeneration.Value == liveRegistryAccessGeneration;

    // ---- Permanent-files manifest contract (mirrors wal-archive-check.ps1) ----

    private static string[] VerifyManifest(string baseDirectory, IReadOnlyList<ManifestEntry> entries)
    {
        var problems = new List<string>();
        foreach (ManifestEntry entry in entries)
        {
            string relative = entry.RelativePath.Replace('/', Path.DirectorySeparatorChar);
            string fullPath = Path.Combine(baseDirectory, relative);
            if (!File.Exists(fullPath))
            {
                problems.Add($"missing:{entry.RelativePath}");
                continue;
            }

            var info = new FileInfo(fullPath);
            if (info.Length != entry.SizeBytes)
            {
                problems.Add($"size-mismatch:{entry.RelativePath}");
                continue;
            }

            string actualHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fullPath))).ToLowerInvariant();
            if (!string.Equals(actualHash, entry.Sha256Hex, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"fingerprint-mismatch:{entry.RelativePath}");
            }
        }

        return [.. problems];
    }

    [Fact]
    public void PermanentFileManifestMissingFileAndFingerprintMismatchAreRejectedIntactPasses()
    {
        string root = Path.Combine(Path.GetTempPath(), "pencil2-b11-o05-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "school-b"));
        try
        {
            string fileA = Path.Combine(root, "school-b", "identity.txt");
            string fileB = Path.Combine(root, "school-b", "evidence.bin");
            File.WriteAllText(fileA, "synthetic-a");
            File.WriteAllBytes(fileB, [1, 2, 3]);

            ManifestEntry EntryFor(string relative, string fullPath)
            {
                byte[] bytes = File.ReadAllBytes(fullPath);
                return new ManifestEntry(
                    relative,
                    bytes.LongLength,
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            }

            var manifest = new List<ManifestEntry>
            {
                EntryFor("school-b/identity.txt", fileA),
                EntryFor("school-b/evidence.bin", fileB),
            };

            Assert.Empty(VerifyManifest(root, manifest));

            // Same-size tampering must be caught by the fingerprint alone.
            File.WriteAllText(fileA, "synthetic-b");
            Assert.Contains(
                "fingerprint-mismatch:school-b/identity.txt",
                VerifyManifest(root, manifest));
            File.WriteAllText(fileA, "synthetic-a");
            Assert.Empty(VerifyManifest(root, manifest));

            File.Delete(fileB);
            Assert.Contains("missing:school-b/evidence.bin", VerifyManifest(root, manifest));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // ---- Script contract: the lab drill declares WAL, base backup, PITR ----

    [Fact]
    public void PitrScriptsDeclareWalArchiveBaseBackupPointInTimeRecoveryAndProposedTargets()
    {
        string pitrPath = FindRepositoryScript("pitr-restore.ps1");
        string walCheckPath = FindRepositoryScript("wal-archive-check.ps1");
        string pitr = File.ReadAllText(pitrPath);
        string walCheck = File.ReadAllText(walCheckPath);

        foreach (string token in new[]
        {
            "wal_level", "archive_command", "pg_basebackup", "recovery_target_time",
            "restore_command", "recovery_target_action", "pg_switch_wal",
            "EvaluateReport", "ProposedRpoMinutes", "simulationOnly", "acceptedForOperations",
        })
        {
            Assert.Contains(token, pitr, StringComparison.OrdinalIgnoreCase);
        }

        foreach (string token in new[]
        {
            "Get-FileHash", "SHA256", "wal-archive-gap-detected",
            "manifest-fingerprint-mismatch", "simulationOnly", "acceptedForOperations",
        })
        {
            Assert.Contains(token, walCheck, StringComparison.OrdinalIgnoreCase);
        }

        // The drill must never point at daily production configuration.
        foreach (string forbidden in new[] { "appsettings", "ServerPilot.Enabled", "nibras.flashhub.net" })
        {
            Assert.DoesNotContain(forbidden, pitr, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(forbidden, walCheck, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string FindRepositoryScript(string fileName)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        for (int depth = 0; depth < 12 && directory is not null; depth++)
        {
            string candidate = Path.Combine(directory.FullName, "deploy", "postgresql", "scripts", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate deploy/postgresql/scripts/{fileName} above {AppContext.BaseDirectory}.");
    }

    // ---- Live PostgreSQL 19: school B point-in-time restore, A unaffected ----

    [PostgreSql19Fact]
    public async Task SchoolBPointInTimeMarkersAfterTargetAreDiscardedWhileSchoolAContinuesUnaffected()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        string suffix = Guid.NewGuid().ToString("N")[..12];
        string bBefore = $"b11-b-before-{suffix}";
        string bAfter = $"b11-b-after-{suffix}";
        string bPostRestore = $"b11-b-post-{suffix}";
        string aBefore = $"b11-a-before-{suffix}";
        string aAfter = $"b11-a-after-{suffix}";

        try
        {
            await InsertSessionAsync(db.AdminB, bBefore, db.IdB, accessGeneration: 1);
            await InsertSessionAsync(db.AdminA, aBefore, db.IdA, accessGeneration: 1);

            // Known recovery target: everything committed in B after this
            // point (including A continuing to write) is outside the target.
            await InsertSessionAsync(db.AdminB, bAfter, db.IdB, accessGeneration: 1);
            await InsertSessionAsync(db.AdminA, aAfter, db.IdA, accessGeneration: 1);

            // Row-level model of the physical PITR step: the restored B
            // cluster contains exactly the commits up to the target time.
            await DeleteSessionsAsync(db.AdminB, [bAfter]);

            Assert.Equal(1L, await SessionCountAsync(db.AdminB, bBefore));
            Assert.Equal(0L, await SessionCountAsync(db.AdminB, bAfter));
            Assert.Equal(1L, await SessionCountAsync(db.AdminA, aBefore));
            Assert.Equal(1L, await SessionCountAsync(db.AdminA, aAfter));

            // Login/read/write/match on the restored-to-target school B:
            // identity still matches the registry tenant, and a new
            // controlled write succeeds while A stays untouched.
            Assert.Equal(db.IdB, await SchoolIdentityAsync(db.AdminB));
            Assert.Equal(db.IdA, await SchoolIdentityAsync(db.AdminA));
            await InsertSessionAsync(db.AdminB, bPostRestore, db.IdB, accessGeneration: 2);
            Assert.Equal(1L, await SessionCountAsync(db.AdminB, bPostRestore));
            Assert.Equal(1L, await SessionCountAsync(db.AdminA, aBefore));
            Assert.Equal(1L, await SessionCountAsync(db.AdminA, aAfter));
        }
        finally
        {
            await DeleteSessionsAsync(db.AdminB, [bBefore, bAfter, bPostRestore]);
            await DeleteSessionsAsync(db.AdminA, [aBefore, aAfter]);
        }
    }

    // ---- Live PostgreSQL 19: registry restored separately from school B ----

    [PostgreSql19Fact]
    public async Task RegistryPointInTimeRestoreReproducesTenantDestinationSuspensionAndGenerationSeparatelyFromSchoolB()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        string codeSuffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        string loginB = "B11R-" + codeSuffix;
        string loginA = "B11A-" + codeSuffix;
        Guid tenantB = Guid.NewGuid();
        Guid tenantA = Guid.NewGuid();
        string bSession = $"b11-reg-b-{codeSuffix.ToLowerInvariant()}";
        string aSession = $"b11-reg-a-{codeSuffix.ToLowerInvariant()}";

        await using NpgsqlConnection registry = await OpenConnectionAsync(db.RegistryAdmin);
        try
        {
            await InsertTenantAsync(registry, tenantB, loginB, db.SchoolBDatabaseName);
            await InsertTenantAsync(registry, tenantA, loginA, db.SchoolADatabaseName);
            await ExecuteAsync(
                registry,
                "UPDATE registry.tenants SET status = 'Active' WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", tenantA));
            await ExecuteAsync(
                registry,
                "UPDATE registry.tenants SET status = 'Active' WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", tenantB));

            // Snapshot at the known point: B suspended (the update guard
            // bumps AccessGeneration on suspension), A active.
            await ExecuteAsync(
                registry,
                "UPDATE registry.tenants SET status = 'Suspended' WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", tenantB));
            RoutingSnapshot snapshotB = await ReadRoutingAsync(registry, tenantB);
            RoutingSnapshot snapshotA = await ReadRoutingAsync(registry, tenantA);
            Assert.Equal("Suspended", snapshotB.Status);
            Assert.Equal(db.SchoolBDatabaseName, snapshotB.DatabaseName);
            Assert.Equal(MultiSchoolFixture.SyntheticClusterId, snapshotB.ClusterId);

            await InsertSessionAsync(db.AdminB, bSession, db.IdB, snapshotB.AccessGeneration);
            await InsertSessionAsync(db.AdminA, aSession, db.IdA, snapshotA.AccessGeneration);

            // Post-target registry mutations that the restore must discard.
            await ExecuteAsync(
                registry,
                "UPDATE registry.tenants SET status = 'Active', display_name = 'mutated-after-target' WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", tenantB));

            // Row-level model of the physical PITR rewind of the registry
            // database alone (school databases are not part of this step):
            // delete + reinsert reproduces the exact pre-target row,
            // including generation and revision, which an UPDATE cannot do.
            await ExecuteAsync(
                registry,
                "DELETE FROM registry.tenants WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", tenantB));
            await ExecuteAsync(
                registry,
                """
                INSERT INTO registry.tenants
                    (tenant_id, login_code_normalized, tenant_kind, display_name, status, cluster_id,
                     database_name, credential_ref, access_generation, revision)
                VALUES
                    (@tenant_id, @login_code, 'Trial', @display_name, @status, @cluster_id,
                     @database_name, 'vault://synthetic-b11-restore', @access_generation, @revision)
                """,
                command =>
                {
                    command.Parameters.AddWithValue("tenant_id", snapshotB.TenantId);
                    command.Parameters.AddWithValue("login_code", snapshotB.LoginCodeNormalized);
                    command.Parameters.AddWithValue("display_name", snapshotB.DisplayName);
                    command.Parameters.AddWithValue("status", snapshotB.Status);
                    command.Parameters.AddWithValue("cluster_id", snapshotB.ClusterId);
                    command.Parameters.AddWithValue("database_name", snapshotB.DatabaseName);
                    command.Parameters.AddWithValue("access_generation", snapshotB.AccessGeneration);
                    command.Parameters.AddWithValue("revision", snapshotB.Revision);
                });

            RoutingSnapshot restoredB = await ReadRoutingAsync(registry, tenantB);
            Assert.Equal(snapshotB.TenantId, restoredB.TenantId);
            Assert.Equal(snapshotB.LoginCodeNormalized, restoredB.LoginCodeNormalized);
            Assert.Equal(snapshotB.Status, restoredB.Status);
            Assert.Equal("Suspended", restoredB.Status);
            Assert.Equal(snapshotB.ClusterId, restoredB.ClusterId);
            Assert.Equal(snapshotB.DatabaseName, restoredB.DatabaseName);
            Assert.Equal(snapshotB.AccessGeneration, restoredB.AccessGeneration);
            Assert.Equal(snapshotB.Revision, restoredB.Revision);
            Assert.Equal(snapshotB.DisplayName, restoredB.DisplayName);

            // Post-restore operator contract: bump the generation and
            // invalidate pre-restore sessions before any routing reopens.
            long bumpedGeneration = snapshotB.AccessGeneration + 1;
            await ExecuteAsync(
                registry,
                "UPDATE registry.tenants SET access_generation = @generation WHERE tenant_id = @tenant_id",
                command =>
                {
                    command.Parameters.AddWithValue("generation", bumpedGeneration);
                    command.Parameters.AddWithValue("tenant_id", tenantB);
                });
            Assert.False(IsSessionValidForGeneration(snapshotB.AccessGeneration, bumpedGeneration));
            Assert.Equal(1L, await SessionCountAsync(db.AdminB, bSession));
            await using (NpgsqlConnection schoolB = await OpenConnectionAsync(db.AdminB))
            {
                await ExecuteAsync(
                    schoolB,
                    "DELETE FROM server_sessions WHERE tenant_id = @tenant_id AND access_generation <= @generation",
                    command =>
                    {
                        command.Parameters.AddWithValue("tenant_id", db.IdB);
                        command.Parameters.AddWithValue("generation", snapshotB.AccessGeneration);
                    });
            }
            Assert.Equal(0L, await SessionCountAsync(db.AdminB, bSession));

            // School A registry row, session and school identity unaffected.
            RoutingSnapshot afterA = await ReadRoutingAsync(registry, tenantA);
            Assert.Equal(snapshotA.Status, afterA.Status);
            Assert.Equal(snapshotA.AccessGeneration, afterA.AccessGeneration);
            Assert.Equal(snapshotA.Revision, afterA.Revision);
            Assert.Equal(snapshotA.DatabaseName, afterA.DatabaseName);
            Assert.Equal(1L, await SessionCountAsync(db.AdminA, aSession));
            Assert.True(IsSessionValidForGeneration(snapshotA.AccessGeneration, afterA.AccessGeneration));
            Assert.Equal(db.IdA, await SchoolIdentityAsync(db.AdminA));
            Assert.Equal(db.IdB, await SchoolIdentityAsync(db.AdminB));
        }
        finally
        {
            await DeleteSessionsAsync(db.AdminB, [bSession]);
            await DeleteSessionsAsync(db.AdminA, [aSession]);
            await ExecuteAsync(
                registry,
                "DELETE FROM registry.tenants WHERE tenant_id IN (@tenant_a, @tenant_b)",
                command =>
                {
                    command.Parameters.AddWithValue("tenant_a", tenantA);
                    command.Parameters.AddWithValue("tenant_b", tenantB);
                });
        }
    }

    // ---- PostgreSQL helpers ----

    private static async Task<NpgsqlConnection> OpenConnectionAsync(string connectionString)
    {
        NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection,
        string sql,
        Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlCommand command = new(sql, connection);
        configure?.Invoke(command);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarLongAsync(
        NpgsqlConnection connection,
        string sql,
        Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlCommand command = new(sql, connection);
        configure?.Invoke(command);
        object? scalar = await command.ExecuteScalarAsync();
        return Assert.IsType<long>(scalar);
    }

    private static async Task<Guid> ScalarGuidAsync(
        NpgsqlConnection connection,
        string sql,
        Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlCommand command = new(sql, connection);
        configure?.Invoke(command);
        object? scalar = await command.ExecuteScalarAsync();
        return Assert.IsType<Guid>(scalar);
    }

    private static async Task InsertTenantAsync(
        NpgsqlConnection registry,
        Guid tenantId,
        string loginCode,
        string databaseName)
    {
        await ExecuteAsync(
            registry,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, school_code_normalized, display_name, cluster_id,
                 database_name, credential_ref, school_code_verified_at)
            VALUES
                (@tenant_id, @login_code, 'Trial', NULL, @display_name, @cluster_id,
                 @database_name, @credential_ref, NULL)
            """,
            command =>
            {
                command.Parameters.AddWithValue("tenant_id", tenantId);
                command.Parameters.AddWithValue("login_code", loginCode);
                command.Parameters.AddWithValue("display_name", "Synthetic " + loginCode);
                command.Parameters.AddWithValue("cluster_id", MultiSchoolFixture.SyntheticClusterId);
                command.Parameters.AddWithValue("database_name", databaseName);
                command.Parameters.AddWithValue("credential_ref", "vault://synthetic-b11-" + loginCode.ToLowerInvariant());
            });
    }

    private static async Task<RoutingSnapshot> ReadRoutingAsync(NpgsqlConnection registry, Guid tenantId)
    {
        await using NpgsqlCommand command = new("""
            SELECT tenant_id, login_code_normalized, status, cluster_id, database_name,
                   access_generation, revision
            FROM registry.routing
            WHERE tenant_id = @tenant_id
            """, registry);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        var snapshot = new RoutingSnapshot(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetInt64(5),
            reader.GetInt64(6),
            DisplayName: "");
        await reader.CloseAsync();

        string displayName = await ScalarStringViaNewCommandAsync(registry, tenantId);
        return snapshot with { DisplayName = displayName };
    }

    private static async Task<string> ScalarStringViaNewCommandAsync(NpgsqlConnection registry, Guid tenantId)
    {
        await using NpgsqlCommand command = new(
            "SELECT display_name FROM registry.tenants WHERE tenant_id = @tenant_id", registry);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        object? scalar = await command.ExecuteScalarAsync();
        return Assert.IsType<string>(scalar);
    }

    private static async Task InsertSessionAsync(
        string adminConnectionString,
        string tokenHash,
        Guid tenantId,
        long accessGeneration)
    {
        await using NpgsqlConnection connection = await OpenConnectionAsync(adminConnectionString);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO server_sessions
                (token_hash, user_id, user_name, role, allowed_cycles_json, login_generation,
                 created_at_utc, absolute_expires_at_utc, sliding_expires_at_utc, tenant_id, access_generation)
            VALUES
                (@token_hash, 1, 'directeur', 'directeur', '[]', 1,
                 '2026-12-14T00:00:00.000Z', '2026-12-15T00:00:00.000Z', '2026-12-14T01:00:00.000Z',
                 @tenant_id, @access_generation)
            """,
            command =>
            {
                command.Parameters.AddWithValue("token_hash", tokenHash);
                command.Parameters.AddWithValue("tenant_id", tenantId);
                command.Parameters.AddWithValue("access_generation", accessGeneration);
            });
    }

    private static async Task<long> SessionCountAsync(string adminConnectionString, string tokenHash)
    {
        await using NpgsqlConnection connection = await OpenConnectionAsync(adminConnectionString);
        return await ScalarLongAsync(
            connection,
            "SELECT count(*) FROM server_sessions WHERE token_hash = @token_hash",
            command => command.Parameters.AddWithValue("token_hash", tokenHash));
    }

    private static async Task DeleteSessionsAsync(string adminConnectionString, IReadOnlyList<string> tokenHashes)
    {
        await using NpgsqlConnection connection = await OpenConnectionAsync(adminConnectionString);
        foreach (string tokenHash in tokenHashes)
        {
            await ExecuteAsync(
                connection,
                "DELETE FROM server_sessions WHERE token_hash = @token_hash",
                command => command.Parameters.AddWithValue("token_hash", tokenHash));
        }
    }

    private static async Task<Guid> SchoolIdentityAsync(string adminConnectionString)
    {
        await using NpgsqlConnection connection = await OpenConnectionAsync(adminConnectionString);
        return await ScalarGuidAsync(connection, "SELECT tenant_id FROM school_identity.identity");
    }
}
