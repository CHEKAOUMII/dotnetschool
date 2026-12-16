using System.Globalization;
using System.Security.Cryptography;
using Npgsql;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Migrator.Schools.DirectorLicenses.Recovery;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Regression tests for director recovery hardening:
/// - preventing misleading success on empty reports, missing requested tenants,
///   and unverified school databases while preserving verified scopes;
/// - CLI explicit school source mapping via environment variable references;
/// - protecting legitimate later generations from recovery settlement/verification;
/// - durable signed external ledger publication with failure recovery and concurrency safety.
/// Synthetic data only.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class DirectorLicenseRecoveryRegressionTests : IDisposable
{
    private static readonly DateTimeOffset Cutoff = new(2027, 2, 1, 10, 0, 0, TimeSpan.Zero);
    private readonly string _tempDir;

    public DirectorLicenseRecoveryRegressionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "nibras-rec-reg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void ReportAllTenantsAllowedIsFalseWhenTenantsListIsEmpty()
    {
        var report = new DirectorLicensePostgresRestoreReport(
            LedgerValid: true,
            LedgerBlockers: [],
            LedgerLastSequence: 0,
            Tenants: []);

        Assert.False(report.AllTenantsAllowed);
    }

    [Fact]
    public void PureVerifierEvaluationEnforcesSchoolVerificationAndProtectsLegitimateLaterGenerations()
    {
        Guid tenantA = Guid.NewGuid();
        Guid archiveId = Guid.NewGuid();

        var ledger = new DirectorLicenseExternalLedger();
        ledger.Append(new DirectorLicenseExternalLedgerAppendRequest(
            Guid.NewGuid(),
            DirectorLicenseExternalEventKind.Revocation,
            tenantA,
            Generation: 1,
            ArchiveId: null,
            OccurredAtUtc: Cutoff,
            CutoffAtUtc: Cutoff,
            PurgeAtUtc: Cutoff.AddDays(90),
            ArchiveGeneration: 1,
            AccessGeneration: 1));

        // 1. Unverified school database refuses activation even when registry looks settled.
        var unverifiedSchoolState = new DirectorLicensePostgresRestoreVerifier.RestoredTenantState(
            TenantId: tenantA,
            Status: "Suspended",
            AccessGeneration: 2,
            LatestArchiveGeneration: 1,
            LatestArchiveStatus: "Sealed",
            ArchiveId: archiveId,
            ReplacementAccessGeneration: null,
            ActiveOrEndingAssignments: 0,
            ActiveDirectorSessions: 0,
            ActiveSessionBindings: 0,
            SchoolActiveSessions: 0,
            SchoolVerified: false,
            SchoolIdentityMismatch: false);
        DirectorLicenseTenantRestoreReport unverifiedReport =
            DirectorLicensePostgresRestoreVerifier.EvaluateRestoredTenant(unverifiedSchoolState, ledger.Entries);
        Assert.False(unverifiedReport.Verdict.IsUserAccessAllowed);
        Assert.Equal(DirectorLicenseRestoreDecision.IsolatedOnly, unverifiedReport.Verdict.Decision);
        Assert.Contains(DirectorLicenseRecoveryBlockers.RestoreSchoolDatabaseUnverified, unverifiedReport.Verdict.Blockers);

        // 2. Wrong school database identity is hard-blocked.
        var mismatchSchoolState = unverifiedSchoolState with { SchoolIdentityMismatch = true };
        DirectorLicenseTenantRestoreReport mismatchReport =
            DirectorLicensePostgresRestoreVerifier.EvaluateRestoredTenant(mismatchSchoolState, ledger.Entries);
        Assert.Equal(DirectorLicenseRestoreDecision.Blocked, mismatchReport.Verdict.Decision);
        Assert.Contains(DirectorLicenseRecoveryBlockers.RestoreSchoolIdentityMismatch, mismatchReport.Verdict.Blockers);

        // 3. Legitimate later generation (Active at gen 2 with successor assignment & sessions, Restored archive, 0 stale items) is allowed!
        var legitimateLaterState = new DirectorLicensePostgresRestoreVerifier.RestoredTenantState(
            TenantId: tenantA,
            Status: "Active",
            AccessGeneration: 2,
            LatestArchiveGeneration: 1,
            LatestArchiveStatus: "Restored",
            ArchiveId: archiveId,
            ReplacementAccessGeneration: null,
            ActiveOrEndingAssignments: 1,
            ActiveDirectorSessions: 2,
            ActiveSessionBindings: 1,
            SchoolActiveSessions: 3,
            SchoolVerified: true,
            SchoolIdentityMismatch: false,
            StaleActiveAssignments: 0,
            StaleDirectorSessions: 0,
            StaleSessionBindings: 0,
            StaleSchoolSessions: 0);
        DirectorLicenseTenantRestoreReport laterGenReport =
            DirectorLicensePostgresRestoreVerifier.EvaluateRestoredTenant(legitimateLaterState, ledger.Entries);
        Assert.True(laterGenReport.Verdict.IsUserAccessAllowed, string.Join(",", laterGenReport.Verdict.Blockers));
        Assert.Equal(DirectorLicenseRestoreDecision.AllowActivation, laterGenReport.Verdict.Decision);

        // Settlement plan for legitimate later generation must make zero mutations.
        var target = new DirectorLicensePostgresRestoreVerifier.RevocationTarget(tenantA, 1, Cutoff);
        DirectorLicensePostgresRestoreVerifier.TenantSettlementAction noOpPlan =
            DirectorLicensePostgresRestoreVerifier.PlanRevocationSettlement(legitimateLaterState, target);
        Assert.False(noOpPlan.RequiresAnyMutation);

        // 4. Legitimate later generation with 1 leftover stale school session flags isolation and plans targeted cleanup ONLY.
        var mixedLaterState = legitimateLaterState with { StaleSchoolSessions = 1 };
        DirectorLicenseTenantRestoreReport mixedReport =
            DirectorLicensePostgresRestoreVerifier.EvaluateRestoredTenant(mixedLaterState, ledger.Entries);
        Assert.Equal(DirectorLicenseRestoreDecision.IsolatedOnly, mixedReport.Verdict.Decision);
        DirectorLicensePostgresRestoreVerifier.TenantSettlementAction targetedPlan =
            DirectorLicensePostgresRestoreVerifier.PlanRevocationSettlement(mixedLaterState, target);
        Assert.False(targetedPlan.RequiresRegistryMutation);
        Assert.False(targetedPlan.DeleteAllSchoolSessions);
        Assert.True(targetedPlan.DeleteStaleSchoolSessionsOnly);

        // 5. Clean new generation after purged archive (replacement_access_generation = 3) is allowed!
        ledger.Append(new DirectorLicenseExternalLedgerAppendRequest(
            Guid.NewGuid(),
            DirectorLicenseExternalEventKind.OperationallyDeleted,
            tenantA,
            Generation: 1,
            ArchiveId: archiveId,
            OccurredAtUtc: Cutoff.AddDays(91),
            CutoffAtUtc: Cutoff,
            PurgeAtUtc: Cutoff.AddDays(90),
            ArchiveGeneration: 1,
            AccessGeneration: 2));
        var replacementState = new DirectorLicensePostgresRestoreVerifier.RestoredTenantState(
            TenantId: tenantA,
            Status: "Active",
            AccessGeneration: 3,
            LatestArchiveGeneration: 1,
            LatestArchiveStatus: "OperationallyDeleted",
            ArchiveId: archiveId,
            ReplacementAccessGeneration: 3,
            ActiveOrEndingAssignments: 1,
            ActiveDirectorSessions: 1,
            ActiveSessionBindings: 1,
            SchoolActiveSessions: 2,
            SchoolVerified: true);
        DirectorLicenseTenantRestoreReport replacementReport =
            DirectorLicensePostgresRestoreVerifier.EvaluateRestoredTenant(replacementState, ledger.Entries);
        Assert.True(replacementReport.Verdict.IsUserAccessAllowed, string.Join(",", replacementReport.Verdict.Blockers));

        // 6. Purged archive without replacement stays Blocked even without school DB.
        var purgedState = replacementState with
        {
            Status = "Archived",
            AccessGeneration = 2,
            ReplacementAccessGeneration = null,
            ActiveOrEndingAssignments = 0,
            ActiveDirectorSessions = 0,
            ActiveSessionBindings = 0,
            SchoolActiveSessions = 0,
            SchoolVerified = false,
        };
        DirectorLicenseTenantRestoreReport purgedReport =
            DirectorLicensePostgresRestoreVerifier.EvaluateRestoredTenant(purgedState, ledger.Entries);
        Assert.Equal(DirectorLicenseRestoreDecision.Blocked, purgedReport.Verdict.Decision);
        Assert.Contains(DirectorLicenseRecoveryBlockers.RestoreGenerationPurged, purgedReport.Verdict.Blockers);
    }

    [Fact]
    public async Task FileStoreConcurrentReaderRemainsConsistentDuringActiveWriterPublications()
    {
        string ledgerPath = Path.Combine(_tempDir, "rw-ledger.jsonl");
        string privPath = Path.Combine(_tempDir, "rw-priv.pem");
        string pubPath = Path.Combine(_tempDir, "rw-pub.pem");
        CreateRsaKeyPair(privPath, pubPath);

        DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(
            ledgerPath, privPath, pubPath,
            [
                new DirectorLicenseExternalLedgerAppendRequest(
                    Guid.NewGuid(), DirectorLicenseExternalEventKind.Revocation, Guid.NewGuid(), 1, null, Cutoff, Cutoff, Cutoff.AddDays(90), 1, 1),
            ]);

        Task writer = Task.Run(() =>
        {
            for (int i = 0; i < 15; i++)
            {
                DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(
                    ledgerPath, privPath, pubPath,
                    [
                        new DirectorLicenseExternalLedgerAppendRequest(
                            Guid.NewGuid(), DirectorLicenseExternalEventKind.Revocation, Guid.NewGuid(), i + 2, null, Cutoff.AddMinutes(i + 1), Cutoff.AddMinutes(i + 1), Cutoff.AddMinutes(i + 1).AddDays(90), i + 2, i + 2),
                    ]);
            }
        });

        Task reader = Task.Run(() =>
        {
            while (!writer.IsCompleted)
            {
                DirectorLicenseExternalLedgerLoadResult res =
                    DirectorLicenseExternalLedgerFileStore.LoadAndVerify(ledgerPath, pubPath);
                Assert.True(res.IsValid, string.Join(",", res.Verification.Blockers));
                Assert.True(res.Entries!.Count >= 1);
            }
        });

        await Task.WhenAll(writer, reader);
    }

    [Fact]
    public async Task RecoveryCommandRejectsMalformedOrRawConnectionStringSchoolMappingsBeforeDatabaseAccess()
    {
        string ledgerPath = Path.Combine(_tempDir, "ledger.jsonl");
        string privPath = Path.Combine(_tempDir, "priv.pem");
        string pubPath = Path.Combine(_tempDir, "pub.pem");
        CreateRsaKeyPair(privPath, pubPath);
        DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(ledgerPath, privPath, pubPath, []);

        Guid tenantA = Guid.NewGuid();
        const string sentinelSecret = "SENTINEL-SCHOOL-SECRET-DO-NOT-PRINT";
        int schoolEnvReads = 0;

        string[][] invalidCases =
        [
            // Raw connection string instead of env ref.
            ["--ledger", ledgerPath, "--public-key", pubPath, "--school-postgres-env", "Host=127.0.0.1;Database=school1"],
            // Non-GUID tenant key.
            ["--ledger", ledgerPath, "--public-key", pubPath, "--school-postgres-env", "not-a-guid=SCHOOL_A_CS"],
            // Empty tenant GUID.
            ["--ledger", ledgerPath, "--public-key", pubPath, "--school-postgres-env", $"{Guid.Empty:D}=SCHOOL_A_CS"],
            // Missing env name after '='.
            ["--ledger", ledgerPath, "--public-key", pubPath, "--school-postgres-env", $"{tenantA:D}="],
            // Env name containing '=' or ';'.
            ["--ledger", ledgerPath, "--public-key", pubPath, "--school-postgres-env", $"{tenantA:D}=BAD=ENV"],
            ["--ledger", ledgerPath, "--public-key", pubPath, "--school-postgres-env", $"{tenantA:D}=BAD;ENV"],
            // Duplicate mapping for same tenant.
            ["--ledger", ledgerPath, "--public-key", pubPath, "--school-postgres-env", $"{tenantA:D}=SCHOOL_A1_CS", "--school-postgres-env", $"{tenantA:D}=SCHOOL_A2_CS"],
            // Bare env ref without --tenant-id.
            ["--ledger", ledgerPath, "--public-key", pubPath, "--school-postgres-env", "SCHOOL_A_CS"],
        ];

        foreach (string[] args in invalidCases)
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            int exit = await DirectorLicenseRecoveryCommand.RunAsync(
                DirectorLicenseRecoveryCommand.CommandVerifyRestore,
                args,
                name =>
                {
                    if (name == "PENCIL2_TARGET_POSTGRES_CS")
                    {
                        return "Host=127.0.0.1;Port=1;Database=unused_registry";
                    }

                    schoolEnvReads++;
                    return sentinelSecret;
                },
                stdout,
                stderr);

            Assert.Equal(2, exit);
            Assert.Equal(0, schoolEnvReads);
            Assert.DoesNotContain(sentinelSecret, stdout.ToString() + stderr.ToString(), StringComparison.Ordinal);
        }

        // Missing env var value for a well-formed mapping also fails with exit 2 and prints no secret.
        var missingStdout = new StringWriter();
        var missingStderr = new StringWriter();
        int missingExit = await DirectorLicenseRecoveryCommand.RunAsync(
            DirectorLicenseRecoveryCommand.CommandVerifyRestore,
            ["--ledger", ledgerPath, "--public-key", pubPath, "--school-postgres-env", $"{tenantA:D}=MISSING_SCHOOL_CS"],
            name => name == "PENCIL2_TARGET_POSTGRES_CS" ? "Host=127.0.0.1;Port=1;Database=unused_registry" : null,
            missingStdout,
            missingStderr);
        Assert.Equal(2, missingExit);
        Assert.Contains("MISSING_SCHOOL_CS", missingStderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FileStoreConcurrentAppendsPreserveAllEventsAndValidDetachedSignature()
    {
        string ledgerPath = Path.Combine(_tempDir, "concurrent-ledger.jsonl");
        string privPath = Path.Combine(_tempDir, "conc-priv.pem");
        string pubPath = Path.Combine(_tempDir, "conc-pub.pem");
        CreateRsaKeyPair(privPath, pubPath);

        const int workerCount = 8;
        var expectedEvents = Enumerable.Range(0, workerCount)
            .Select(i => new DirectorLicenseExternalLedgerAppendRequest(
                EventId: Guid.NewGuid(),
                Kind: DirectorLicenseExternalEventKind.Revocation,
                TenantId: Guid.NewGuid(),
                Generation: i + 1,
                ArchiveId: null,
                OccurredAtUtc: Cutoff.AddMinutes(i),
                CutoffAtUtc: Cutoff.AddMinutes(i),
                PurgeAtUtc: Cutoff.AddMinutes(i).AddDays(90),
                ArchiveGeneration: i + 1,
                AccessGeneration: i + 1))
            .ToArray();

        using var barrier = new Barrier(workerCount);
        Task[] tasks = expectedEvents.Select(req => Task.Run(() =>
        {
            barrier.SignalAndWait();
            DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(
                ledgerPath, privPath, pubPath, [req]);
        })).ToArray();

        await Task.WhenAll(tasks);

        DirectorLicenseExternalLedgerLoadResult verified =
            DirectorLicenseExternalLedgerFileStore.LoadAndVerify(ledgerPath, pubPath);
        Assert.True(verified.IsValid, string.Join(",", verified.Verification.Blockers));
        Assert.Equal(workerCount, verified.Entries!.Count);
        Assert.Equal(Enumerable.Range(1, workerCount).Select(i => (long)i), verified.Entries.Select(e => e.Seq));
        foreach (DirectorLicenseExternalLedgerAppendRequest req in expectedEvents)
        {
            Assert.Contains(verified.Entries, e => e.EventId == req.EventId);
        }
    }

    [Fact]
    public async Task FileStoreRecoversFromInterruptedPublicationAndStillRefusesRealTampering()
    {
        string ledgerPath = Path.Combine(_tempDir, "crash-ledger.jsonl");
        string sigPath = DirectorLicenseExternalLedgerFileStore.SignaturePathFor(ledgerPath);
        string privPath = Path.Combine(_tempDir, "crash-priv.pem");
        string pubPath = Path.Combine(_tempDir, "crash-pub.pem");
        CreateRsaKeyPair(privPath, pubPath);

        Guid tenant = Guid.NewGuid();
        var ev1 = new DirectorLicenseExternalLedgerAppendRequest(
            Guid.NewGuid(), DirectorLicenseExternalEventKind.Revocation, tenant, 1, null, Cutoff, Cutoff, Cutoff.AddDays(90), 1, 1);
        var ev2 = new DirectorLicenseExternalLedgerAppendRequest(
            Guid.NewGuid(), DirectorLicenseExternalEventKind.PurgeDecision, tenant, 1, Guid.NewGuid(), Cutoff.AddDays(90), Cutoff, Cutoff.AddDays(90), 1, 2);
        var ev3 = new DirectorLicenseExternalLedgerAppendRequest(
            Guid.NewGuid(), DirectorLicenseExternalEventKind.OperationallyDeleted, tenant, 1, ev2.ArchiveId, Cutoff.AddDays(91), Cutoff, Cutoff.AddDays(90), 1, 2);

        // Publish ev1 cleanly.
        DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(ledgerPath, privPath, pubPath, [ev1]);
        byte[] ev1Ledger = File.ReadAllBytes(ledgerPath);
        byte[] ev1Sig = File.ReadAllBytes(sigPath);

        // Publish ev2 cleanly in a staging copy so we get exact valid ev2 bytes + sig.
        string stageLedger = Path.Combine(_tempDir, "stage.jsonl");
        File.Copy(ledgerPath, stageLedger);
        File.Copy(sigPath, stageLedger + ".sig");
        DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(stageLedger, privPath, pubPath, [ev2]);
        byte[] ev2Ledger = File.ReadAllBytes(stageLedger);
        byte[] ev2Sig = File.ReadAllBytes(stageLedger + ".sig");

        // 1. Simulate crash mid-publication: ledgerPath updated to ev2, sigPath still at ev1,
        //    with pending/backup durability files present.
        File.WriteAllBytes(ledgerPath, ev2Ledger);
        File.WriteAllBytes(sigPath, ev1Sig);
        File.WriteAllBytes(ledgerPath + ".pending", ev2Ledger);
        File.WriteAllBytes(sigPath + ".pending", ev2Sig);
        File.WriteAllBytes(ledgerPath + ".bak", ev1Ledger);
        File.WriteAllBytes(sigPath + ".bak", ev1Sig);

        // Direct read must still fail closed on the torn pair.
        DirectorLicenseExternalLedgerLoadResult torn =
            DirectorLicenseExternalLedgerFileStore.LoadAndVerify(ledgerPath, pubPath);
        Assert.False(torn.IsValid);

        // Writer recovers (rolls forward to ev2) and appends ev3 cleanly.
        DirectorLicenseExternalLedger recovered = DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(
            ledgerPath, privPath, pubPath, [ev3]);
        Assert.Equal(3, recovered.LastSequence);

        DirectorLicenseExternalLedgerLoadResult afterForward =
            DirectorLicenseExternalLedgerFileStore.LoadAndVerify(ledgerPath, pubPath);
        Assert.True(afterForward.IsValid, string.Join(",", afterForward.Verification.Blockers));
        Assert.Equal([ev1.EventId, ev2.EventId, ev3.EventId], afterForward.Entries!.Select(e => e.EventId));

        // 2. Simulate crash where ledgerPath was truncated and pending is incomplete, while .bak is intact.
        byte[] ev3Ledger = File.ReadAllBytes(ledgerPath);
        byte[] ev3Sig = File.ReadAllBytes(sigPath);
        File.WriteAllBytes(ledgerPath + ".bak", ev3Ledger);
        File.WriteAllBytes(sigPath + ".bak", ev3Sig);
        File.WriteAllBytes(ledgerPath + ".pending", ev3Ledger[..10]);
        File.WriteAllBytes(ledgerPath, ev3Ledger[..5]);

        var ev4 = new DirectorLicenseExternalLedgerAppendRequest(
            Guid.NewGuid(), DirectorLicenseExternalEventKind.Revocation, Guid.NewGuid(), 1, null, Cutoff, Cutoff, Cutoff.AddDays(90), 1, 1);
        DirectorLicenseExternalLedger rolledBack = DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(
            ledgerPath, privPath, pubPath, [ev4]);
        Assert.Equal(4, rolledBack.LastSequence);
        Assert.True(DirectorLicenseExternalLedgerFileStore.LoadAndVerify(ledgerPath, pubPath).IsValid);

        // 3. No recovery sidecars remain after clean publish, so tampering still fails closed!
        Assert.False(File.Exists(ledgerPath + ".bak"));
        Assert.False(File.Exists(sigPath + ".bak"));
        Assert.False(File.Exists(ledgerPath + ".pending"));
        Assert.False(File.Exists(sigPath + ".pending"));

        File.AppendAllText(ledgerPath, "{\"tamper\":true}\n");
        Assert.Throws<InvalidDataException>(() =>
            DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(ledgerPath, privPath, pubPath, []));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task PostgresVerifierPreventsMisleadingSuccessOnMissingTenantEmptyReportAndUnverifiedSchool()
    {
        await using var registry = await MigratorPostgresDatabase.TryCreateAsync();
        if (registry is null)
        {
            return;
        }

        string ledgerPath = Path.Combine(_tempDir, "pg-scope-ledger.jsonl");
        string privPath = Path.Combine(_tempDir, "pg-scope-priv.pem");
        string pubPath = Path.Combine(_tempDir, "pg-scope-pub.pem");
        CreateRsaKeyPair(privPath, pubPath);
        DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(ledgerPath, privPath, pubPath, []);

        await using (var conn = new NpgsqlConnection(registry.ConnectionString))
        {
            await conn.OpenAsync();
            await RegistrySchema.MigrateAsync(conn);
            await DirectorLicenseRegistrySchema.MigrateAsync(conn, DirectorRegistryCommand.LoadSteps());
        }

        await using var regDs = NpgsqlDataSource.Create(registry.ConnectionString);

        // 1. Empty registry must NOT report AllTenantsAllowed = true.
        DirectorLicensePostgresRestoreReport emptyReport = await DirectorLicensePostgresRestoreVerifier.VerifyAsync(
            regDs, ledgerPath, pubPath);
        Assert.True(emptyReport.LedgerValid);
        Assert.False(emptyReport.AllTenantsAllowed);

        // 2. Missing requested tenant must NOT report AllTenantsAllowed = true.
        Guid tenantA = Guid.NewGuid();
        Guid missingTenant = Guid.NewGuid();
        await using (var conn = new NpgsqlConnection(registry.ConnectionString))
        {
            await conn.OpenAsync();
            await using var seed = new NpgsqlCommand(
                """
                INSERT INTO registry.tenants (tenant_id, login_code_normalized, display_name, status, cluster_id, database_name, credential_ref, credential_version, school_code_normalized, tenant_kind, school_code_verified_at)
                VALUES (@tA, 'TA', 'Tenant A', 'Active', 'c1', 'dbA', 'rA', 1, 'TA', 'Production', now());
                """, conn);
            seed.Parameters.AddWithValue("tA", tenantA);
            await seed.ExecuteNonQueryAsync();
        }

        DirectorLicensePostgresRestoreReport missingReport = await DirectorLicensePostgresRestoreVerifier.VerifyAsync(
            regDs, ledgerPath, pubPath, tenantFilter: missingTenant);
        Assert.False(missingReport.AllTenantsAllowed);
        DirectorLicenseTenantRestoreReport missingEntry = Assert.Single(missingReport.Tenants);
        Assert.Equal(missingTenant, missingEntry.TenantId);
        Assert.Equal(DirectorLicenseRestoreDecision.Blocked, missingEntry.Verdict.Decision);

        // 3. Unverified school database for tenantA must NOT report AllowActivation / AllTenantsAllowed = true.
        DirectorLicensePostgresRestoreReport unverifiedSchool = await DirectorLicensePostgresRestoreVerifier.VerifyAsync(
            regDs, ledgerPath, pubPath, tenantFilter: tenantA, schoolDatabases: null);
        Assert.False(unverifiedSchool.AllTenantsAllowed);
        Assert.False(Assert.Single(unverifiedSchool.Tenants).Verdict.IsUserAccessAllowed);

        // 4. Verified school database for tenantA succeeds for scoped tenantA, while full unverified scope fails.
        await using var schoolA = await MigratorPostgresDatabase.TryCreateAsync();
        Assert.NotNull(schoolA);
        await SeedMinimalSchoolDatabaseAsync(schoolA.ConnectionString, tenantA);
        await using var schoolADs = NpgsqlDataSource.Create(schoolA.ConnectionString);

        Guid tenantB = Guid.NewGuid();
        await using (var conn = new NpgsqlConnection(registry.ConnectionString))
        {
            await conn.OpenAsync();
            await using var seedB = new NpgsqlCommand(
                """
                INSERT INTO registry.tenants (tenant_id, login_code_normalized, display_name, status, cluster_id, database_name, credential_ref, credential_version, school_code_normalized, tenant_kind, school_code_verified_at)
                VALUES (@tB, 'TB', 'Tenant B', 'Active', 'c1', 'dbB', 'rB', 1, 'TB', 'Production', now());
                """, conn);
            seedB.Parameters.AddWithValue("tB", tenantB);
            await seedB.ExecuteNonQueryAsync();
        }

        var partialSchools = new Dictionary<Guid, NpgsqlDataSource> { [tenantA] = schoolADs };
        DirectorLicensePostgresRestoreReport partialReport = await DirectorLicensePostgresRestoreVerifier.VerifyAsync(
            regDs, ledgerPath, pubPath, tenantFilter: null, schoolDatabases: partialSchools);
        Assert.False(partialReport.AllTenantsAllowed);
        Assert.True(Assert.Single(partialReport.Tenants, t => t.TenantId == tenantA).Verdict.IsUserAccessAllowed);
        Assert.False(Assert.Single(partialReport.Tenants, t => t.TenantId == tenantB).Verdict.IsUserAccessAllowed);

        // Scoped to verified tenantA via CLI with explicit --school-postgres-env mapping -> exit 0!
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int scopedCliExit = await DirectorLicenseRecoveryCommand.RunAsync(
            DirectorLicenseRecoveryCommand.CommandVerifyRestore,
            [
                "--ledger", ledgerPath,
                "--public-key", pubPath,
                "--tenant-id", tenantA.ToString("D"),
                "--school-postgres-env", $"{tenantA:D}=SCHOOL_A_CS",
            ],
            name => name switch
            {
                "PENCIL2_TARGET_POSTGRES_CS" => registry.ConnectionString,
                "SCHOOL_A_CS" => schoolA.ConnectionString,
                _ => null,
            },
            stdout,
            stderr);
        Assert.Equal(0, scopedCliExit);

        await using var removeIdentity = schoolADs.CreateCommand("DROP TABLE school_identity.identity");
        await removeIdentity.ExecuteNonQueryAsync();
        var unidentified = await DirectorLicensePostgresRestoreVerifier.VerifyAsync(
            regDs, ledgerPath, pubPath, tenantFilter: tenantA, schoolDatabases: partialSchools);
        Assert.False(unidentified.AllTenantsAllowed);
        Assert.Contains(DirectorLicenseRecoveryBlockers.RestoreSchoolDatabaseUnverified,
            Assert.Single(unidentified.Tenants).Verdict.Blockers);
    }

    [Fact]
    public async Task PostgresVerifierAndSettleProtectLegitimateLaterGenerations()
    {
        await using var registry = await MigratorPostgresDatabase.TryCreateAsync();
        if (registry is null)
        {
            return;
        }

        await using var schoolA = await MigratorPostgresDatabase.TryCreateAsync();
        Assert.NotNull(schoolA);

        string ledgerPath = Path.Combine(_tempDir, "pg-later-gen-ledger.jsonl");
        string privPath = Path.Combine(_tempDir, "pg-later-gen-priv.pem");
        string pubPath = Path.Combine(_tempDir, "pg-later-gen-pub.pem");
        CreateRsaKeyPair(privPath, pubPath);

        Guid tenantA = Guid.NewGuid();
        Guid tenantB = Guid.NewGuid();
        Guid oldDirector = Guid.NewGuid();
        Guid newDirector = Guid.NewGuid();
        Guid oldAssignment = Guid.NewGuid();
        Guid newAssignment = Guid.NewGuid();
        Guid transferId = Guid.NewGuid();
        Guid archiveId = Guid.NewGuid();

        await using (var conn = new NpgsqlConnection(registry.ConnectionString))
        {
            await conn.OpenAsync();
            await RegistrySchema.MigrateAsync(conn);
            await DirectorLicenseRegistrySchema.MigrateAsync(conn, DirectorRegistryCommand.LoadSteps());

            await using var seed = new NpgsqlCommand(
                """
                INSERT INTO registry.tenants (tenant_id, login_code_normalized, display_name, status, cluster_id, database_name, credential_ref, credential_version, school_code_normalized, tenant_kind, school_code_verified_at, access_generation)
                VALUES (@tA, 'LGA', 'Later Gen A', 'Active', 'c1', 'dbA', 'rA', 1, 'LGA', 'Production', now(), 2),
                       (@tB, 'LGB', 'Later Gen B', 'Active', 'c1', 'dbB', 'rB', 1, 'LGB', 'Production', now(), 1);
                INSERT INTO director.accounts (id, full_name, contact, verified_at, password_hash, status)
                VALUES (@oldDir, 'Old Dir', 'old@synthetic.test', now(), 'h', 'Active'),
                       (@newDir, 'New Dir', 'new@synthetic.test', now(), 'h', 'Active');
                INSERT INTO director.assignments (id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at)
                VALUES (@oldAsg, @oldDir, @tA, 1, 'Ended', 2, @beforeCutoff, @cutoff),
                       (@newAsg, @newDir, @tA, 2, 'Active', 1, @afterCutoff, NULL),
                       (gen_random_uuid(), @oldDir, @tB, 1, 'Active', 1, @afterCutoff, NULL);
                INSERT INTO director.director_sessions (id, director_id, token_hash, security_version, created_at, expires_at, revoked_at)
                VALUES (gen_random_uuid(), @oldDir, 'old-tok-revoked', 1, @beforeCutoff, now() + interval '1 day', @cutoff),
                       (gen_random_uuid(), @oldDir, 'old-dir-new-tenant-tok', 1, @afterCutoff, now() + interval '1 day', NULL),
                       (gen_random_uuid(), @newDir, 'new-dir-tok', 1, @afterCutoff, now() + interval '1 day', NULL);
                INSERT INTO director.school_session_bindings (token_hash, assignment_id, assignment_version, director_id, tenant_id, local_user_id, access_generation, created_at)
                VALUES ('new-binding-tok', @newAsg, 1, @newDir, @tA, 2, 2, @afterCutoff);
                INSERT INTO director.archives (id, tenant_id, generation, cutoff, purge_at, status, revision, manifest_ref)
                VALUES (@archId, @tA, 1, @cutoff, @purgeAt, 'Restored', 2, 'm-restored');
                INSERT INTO director.transfer_operations (id, director_id, source_assignment_id, source_tenant_id, status, cutoff, purge_at, archive_id, archive_generation, source_assignment_version, revoked_access_generation)
                VALUES (@trId, @oldDir, @oldAsg, @tA, 'Completed', @cutoff, @purgeAt, @archId, 1, 1, 1);
                """, conn);
            seed.Parameters.AddWithValue("tA", tenantA);
            seed.Parameters.AddWithValue("tB", tenantB);
            seed.Parameters.AddWithValue("oldDir", oldDirector);
            seed.Parameters.AddWithValue("newDir", newDirector);
            seed.Parameters.AddWithValue("oldAsg", oldAssignment);
            seed.Parameters.AddWithValue("newAsg", newAssignment);
            seed.Parameters.AddWithValue("archId", archiveId);
            seed.Parameters.AddWithValue("trId", transferId);
            seed.Parameters.AddWithValue("beforeCutoff", Cutoff.AddDays(-2));
            seed.Parameters.AddWithValue("cutoff", Cutoff);
            seed.Parameters.AddWithValue("afterCutoff", Cutoff.AddHours(2));
            seed.Parameters.AddWithValue("purgeAt", Cutoff.AddDays(90));
            await seed.ExecuteNonQueryAsync();
        }

        await SeedMinimalSchoolDatabaseAsync(schoolA.ConnectionString, tenantA);
        await using (var sConn = new NpgsqlConnection(schoolA.ConnectionString))
        {
            await sConn.OpenAsync();
            await using var addSession = new NpgsqlCommand(
                """
                INSERT INTO public.server_sessions (token_hash, user_id, tenant_id, access_generation, assignment_id, assignment_version, created_at_utc, sliding_expires_at_utc, absolute_expires_at_utc)
                VALUES ('later-gen-session', 2, @tA, 2, @newAsg, 1, '2027-02-01T12:00:00Z', '2027-02-02T12:00:00Z', '2027-02-08T12:00:00Z');
                """, sConn);
            addSession.Parameters.AddWithValue("tA", tenantA);
            addSession.Parameters.AddWithValue("newAsg", newAssignment);
            await addSession.ExecuteNonQueryAsync();
        }

        await using var regDs = NpgsqlDataSource.Create(registry.ConnectionString);
        await using var schoolADs = NpgsqlDataSource.Create(schoolA.ConnectionString);
        await DirectorLicensePostgresRestoreVerifier.SyncFromRegistryAsync(regDs, ledgerPath, privPath, pubPath);

        var schools = new Dictionary<Guid, NpgsqlDataSource> { [tenantA] = schoolADs };

        // VerifyAsync must allow the legitimate later generation without flagging old sessions.
        DirectorLicensePostgresRestoreReport verified = await DirectorLicensePostgresRestoreVerifier.VerifyAsync(
            regDs, ledgerPath, pubPath, tenantFilter: tenantA, schoolDatabases: schools);
        Assert.True(verified.AllTenantsAllowed);

        // SettleRevocationsAndVerifyAsync must NOT suspend tenantA, end newAssignment,
        // revoke newDir's or oldDir's post-cutoff sessions, or delete later-gen school sessions!
        DirectorLicensePostgresRestoreReport settled = await DirectorLicensePostgresRestoreVerifier.SettleRevocationsAndVerifyAsync(
            regDs, ledgerPath, pubPath, tenantFilter: tenantA, schoolDatabases: schools);
        Assert.True(settled.AllTenantsAllowed);

        await using (var conn = new NpgsqlConnection(registry.ConnectionString))
        {
            await conn.OpenAsync();
            await using var checkTenant = new NpgsqlCommand(
                "SELECT status, access_generation FROM registry.tenants WHERE tenant_id = @tA", conn);
            checkTenant.Parameters.AddWithValue("tA", tenantA);
            await using var r = await checkTenant.ExecuteReaderAsync();
            Assert.True(await r.ReadAsync());
            Assert.Equal("Active", r.GetString(0));
            Assert.Equal(2, r.GetInt64(1));
        }

        await using (var conn = new NpgsqlConnection(registry.ConnectionString))
        {
            await conn.OpenAsync();
            await using var checkAsg = new NpgsqlCommand(
                "SELECT status FROM director.assignments WHERE id = @id", conn);
            checkAsg.Parameters.AddWithValue("id", newAssignment);
            Assert.Equal("Active", await checkAsg.ExecuteScalarAsync());

            await using var checkDirSess = new NpgsqlCommand(
                "SELECT count(*) FROM director.director_sessions WHERE revoked_at IS NULL", conn);
            Assert.Equal(2L, Convert.ToInt64(await checkDirSess.ExecuteScalarAsync(), CultureInfo.InvariantCulture));

            await using var checkBinding = new NpgsqlCommand(
                "SELECT count(*) FROM director.school_session_bindings WHERE tenant_id = @tA", conn);
            checkBinding.Parameters.AddWithValue("tA", tenantA);
            Assert.Equal(1L, Convert.ToInt64(await checkBinding.ExecuteScalarAsync(), CultureInfo.InvariantCulture));
        }

        await using (var sConn = new NpgsqlConnection(schoolA.ConnectionString))
        {
            await sConn.OpenAsync();
            await using var checkSchoolSess = new NpgsqlCommand(
                "SELECT count(*) FROM public.server_sessions WHERE token_hash = 'later-gen-session'", sConn);
            Assert.Equal(1L, Convert.ToInt64(await checkSchoolSess.ExecuteScalarAsync(), CultureInfo.InvariantCulture));
        }
    }

    private static async Task SeedMinimalSchoolDatabaseAsync(string connectionString, Guid tenantId)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            """
            CREATE SCHEMA IF NOT EXISTS school_identity;
            CREATE TABLE IF NOT EXISTS school_identity.identity (
                tenant_id uuid PRIMARY KEY
            );
            INSERT INTO school_identity.identity (tenant_id) VALUES (@tenant_id) ON CONFLICT DO NOTHING;

            CREATE TABLE IF NOT EXISTS public.users (
                id bigserial PRIMARY KEY,
                name text NOT NULL
            );

            CREATE TABLE IF NOT EXISTS public.server_sessions (
                token_hash text PRIMARY KEY,
                user_id bigint NOT NULL,
                tenant_id uuid NULL,
                access_generation bigint NULL,
                assignment_id uuid NULL,
                assignment_version bigint NULL,
                created_at_utc text NOT NULL,
                sliding_expires_at_utc text NOT NULL,
                absolute_expires_at_utc text NOT NULL
            );

            CREATE TABLE IF NOT EXISTS public.server_user_session_generations (
                user_id bigint PRIMARY KEY,
                latest_generation bigint NOT NULL,
                min_valid_generation bigint NOT NULL,
                updated_at_utc text NOT NULL
            );
            """, conn);
        cmd.Parameters.AddWithValue("tenant_id", tenantId);
        await cmd.ExecuteNonQueryAsync();
    }

    private static void CreateRsaKeyPair(string privPath, string pubPath)
    {
        using var rsa = RSA.Create(2048);
        File.WriteAllText(privPath, rsa.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(pubPath, rsa.ExportSubjectPublicKeyInfoPem());
    }
}
