using System.Security.Cryptography;
using Npgsql;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Migrator.Schools.DirectorLicenses.Recovery;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// A2 remediation tests: OpenSSL-compatible detached signatures (RSA/ECDSA)
/// via <see cref="DirectorLicenseExternalLedgerFileStore"/>, separated
/// <c>ArchiveGeneration</c> / <c>AccessGeneration</c> enforcement, CLI
/// <see cref="DirectorLicenseRecoveryCommand"/> refusal gates, and live
/// PostgreSQL restore verification &amp; settlement via
/// <see cref="DirectorLicensePostgresRestoreVerifier"/>.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class DirectorLicenseRecoverySignedLedgerTests : IDisposable
{
    private static readonly DateTimeOffset Cutoff = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly string[] VerifyArgs = ["--ledger", "x.jsonl", "--public-key", "k.pem"];
    private readonly string _tempDir;

    public DirectorLicenseRecoverySignedLedgerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "nibras-rec-rem-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("RSA")]
    [InlineData("ECDSA")]
    public void FileStoreDetachedSignatureSupportsRsaAndEcdsaAndBlocksTamperingOrMissingSignature(string keyType)
    {
        string ledgerPath = Path.Combine(_tempDir, $"ledger-{keyType}.jsonl");
        string privPath = Path.Combine(_tempDir, $"priv-{keyType}.pem");
        string pubPath = Path.Combine(_tempDir, $"pub-{keyType}.pem");
        string wrongPubPath = Path.Combine(_tempDir, $"wrong-{keyType}.pem");
        CreateKeyPair(keyType, privPath, pubPath);
        CreateKeyPair(keyType, Path.Combine(_tempDir, $"unused-{keyType}.pem"), wrongPubPath);

        Guid tenant = Guid.NewGuid();
        Guid archive = Guid.NewGuid();
        DirectorLicenseExternalLedger written = DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(
            ledgerPath,
            privPath,
            pubPath,
            [
                new DirectorLicenseExternalLedgerAppendRequest(
                    Guid.NewGuid(),
                    DirectorLicenseExternalEventKind.Revocation,
                    tenant,
                    Generation: 2,
                    ArchiveId: null,
                    OccurredAtUtc: Cutoff,
                    CutoffAtUtc: Cutoff,
                    PurgeAtUtc: Cutoff.AddDays(90),
                    ArchiveGeneration: 1,
                    AccessGeneration: 2),
                new DirectorLicenseExternalLedgerAppendRequest(
                    Guid.NewGuid(),
                    DirectorLicenseExternalEventKind.OperationallyDeleted,
                    tenant,
                    Generation: 1,
                    ArchiveId: archive,
                    OccurredAtUtc: Cutoff.AddDays(91),
                    CutoffAtUtc: Cutoff,
                    PurgeAtUtc: Cutoff.AddDays(90),
                    ArchiveGeneration: 1,
                    AccessGeneration: 3),
            ]);

        Assert.Equal(2, written.LastSequence);
        Assert.True(File.Exists(DirectorLicenseExternalLedgerFileStore.SignaturePathFor(ledgerPath)));

        DirectorLicenseExternalLedgerLoadResult verified =
            DirectorLicenseExternalLedgerFileStore.LoadAndVerify(ledgerPath, pubPath);
        Assert.True(verified.IsValid, string.Join(",", verified.Verification.Blockers));
        Assert.Equal(2, verified.Entries!.Count);
        Assert.Equal(1, verified.Entries[1].ArchiveGeneration);
        Assert.Equal(3, verified.Entries[1].AccessGeneration);

        // Wrong key fails closed.
        DirectorLicenseExternalLedgerLoadResult wrongKey =
            DirectorLicenseExternalLedgerFileStore.LoadAndVerify(ledgerPath, wrongPubPath);
        Assert.False(wrongKey.IsValid);
        Assert.Contains(DirectorLicenseRecoveryBlockers.ExternalLedgerSignatureInvalid, wrongKey.Verification.Blockers);

        // Tampered JSONL file fails closed AND refuses subsequent append.
        string original = File.ReadAllText(ledgerPath);
        File.WriteAllText(ledgerPath, original.Replace("\"seq\":2", "\"seq\":3", StringComparison.Ordinal));
        DirectorLicenseExternalLedgerLoadResult tampered =
            DirectorLicenseExternalLedgerFileStore.LoadAndVerify(ledgerPath, pubPath);
        Assert.False(tampered.IsValid);
        Assert.Contains(DirectorLicenseRecoveryBlockers.ExternalLedgerSignatureInvalid, tampered.Verification.Blockers);
        Assert.Throws<InvalidDataException>(() => DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(
            ledgerPath, privPath, pubPath, []));

        // Missing detached signature fails closed.
        File.WriteAllText(ledgerPath, original);
        File.Delete(DirectorLicenseExternalLedgerFileStore.SignaturePathFor(ledgerPath));
        DirectorLicenseExternalLedgerLoadResult missingSig =
            DirectorLicenseExternalLedgerFileStore.LoadAndVerify(ledgerPath, pubPath);
        Assert.False(missingSig.IsValid);
        Assert.Contains(DirectorLicenseRecoveryBlockers.ExternalLedgerSignatureMissing, missingSig.Verification.Blockers);
    }

    [Fact]
    public async Task RecoveryCommandRefusesMissingConnectionOrArgumentsWithoutTouchingDatabase()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int missingEnv = await DirectorLicenseRecoveryCommand.RunAsync(
            DirectorLicenseRecoveryCommand.CommandVerifyRestore,
            VerifyArgs,
            _ => null,
            stdout,
            stderr);
        Assert.Equal(2, missingEnv);

        int missingSigning = await DirectorLicenseRecoveryCommand.RunAsync(
            DirectorLicenseRecoveryCommand.CommandExportLedger,
            VerifyArgs,
            _ => "Host=127.0.0.1;Port=1;Database=unused",
            stdout,
            stderr);
        Assert.Equal(2, missingSigning);
    }

    [Fact]
    public async Task PostgresRestoreVerifierBlocksUnsettledRestoreAllowsSettledAndNeverReopensPurgedGeneration()
    {
        string? bin = Environment.GetEnvironmentVariable("PENCIL2_TEST_PG_BIN");
        if (string.IsNullOrWhiteSpace(bin))
        {
            Assert.NotEqual("1", Environment.GetEnvironmentVariable("PENCIL2_REQUIRE_POSTGRES_TESTS"));
            return;
        }

        await using var original = await MigratorPostgresDatabase.TryCreateAsync();
        if (original is null)
        {
            return;
        }

        await using var isolated = await MigratorPostgresDatabase.TryCreateAsync();
        Assert.NotNull(isolated);
        await using var schoolCutoff = await MigratorPostgresDatabase.TryCreateAsync();
        Assert.NotNull(schoolCutoff);

        string ledgerPath = Path.Combine(_tempDir, "pg-ledger.jsonl");
        string privPath = Path.Combine(_tempDir, "pg-priv.pem");
        string pubPath = Path.Combine(_tempDir, "pg-pub.pem");
        CreateKeyPair("RSA", privPath, pubPath);

        Guid tenantCutoff = Guid.NewGuid();
        Guid tenantPurged = Guid.NewGuid();
        Guid actor1 = Guid.NewGuid();
        Guid actor2 = Guid.NewGuid();

        await using (var src = new NpgsqlConnection(original.ConnectionString))
        {
            await src.OpenAsync();
            await RegistrySchema.MigrateAsync(src);
            await DirectorLicenseRegistrySchema.MigrateAsync(src, DirectorRegistryCommand.LoadSteps());

            await using var seed = new NpgsqlCommand(
                """
                INSERT INTO registry.tenants (tenant_id, login_code_normalized, display_name, status, cluster_id, database_name, credential_ref, credential_version, school_code_normalized, tenant_kind, school_code_verified_at)
                VALUES (@t1, 'T1', 'Tenant 1', 'Active', 'c1', 'db1', 'r1', 1, 'T1', 'Production', now()),
                       (@t2, 'T2', 'Tenant 2', 'Active', 'c1', 'db2', 'r2', 1, 'T2', 'Production', now());
                INSERT INTO director.accounts (id, full_name, contact, verified_at, password_hash, status)
                VALUES (@a1, 'Dir 1', 'd1@synthetic.test', now(), 'h', 'Active'),
                       (@a2, 'Dir 2', 'd2@synthetic.test', now(), 'h', 'Active');
                INSERT INTO director.assignments (id, director_id, tenant_id, status, version, starts_at)
                VALUES (gen_random_uuid(), @a1, @t1, 'Active', 1, now()),
                       (gen_random_uuid(), @a2, @t2, 'Active', 1, now());
                INSERT INTO director.director_sessions (id, director_id, token_hash, security_version, expires_at)
                VALUES (gen_random_uuid(), @a1, 'tok1', 1, now() + interval '1 day'),
                       (gen_random_uuid(), @a2, 'tok2', 1, now() + interval '1 day');
                INSERT INTO director.archives (id, tenant_id, generation, cutoff, purge_at, status, revision, manifest_ref)
                VALUES (gen_random_uuid(), @t2, 1, @cutoff, @purge_at, 'Sealed', 1, 'm-t2');
                """, src);
            seed.Parameters.AddWithValue("t1", tenantCutoff);
            seed.Parameters.AddWithValue("t2", tenantPurged);
            seed.Parameters.AddWithValue("a1", actor1);
            seed.Parameters.AddWithValue("a2", actor2);
            seed.Parameters.AddWithValue("cutoff", Cutoff);
            seed.Parameters.AddWithValue("purge_at", Cutoff.AddDays(90));
            await seed.ExecuteNonQueryAsync();
        }

        string dumpPath = Path.Combine(_tempDir, "snapshot.dump");
        await SchoolAdoptionRehearsalTests.RunArchiveToolAsync(bin, original, dumpPath, restore: false);

        // After snapshot: tenant1 undergoes cutoff, tenant2 archive is operationally deleted.
        await using (var src = new NpgsqlConnection(original.ConnectionString))
        {
            await src.OpenAsync();
            await using var post = new NpgsqlCommand(
                """
                UPDATE registry.tenants SET status = 'Archiving', access_generation = access_generation + 1 WHERE tenant_id = @t1;
                UPDATE registry.tenants SET status = 'Archived', access_generation = access_generation + 1 WHERE tenant_id = @t2;
                INSERT INTO director.transfer_operations (id, director_id, source_assignment_id, source_tenant_id, status, cutoff, purge_at, archive_id, archive_generation, source_assignment_version, revoked_access_generation)
                SELECT gen_random_uuid(), @a1, id, @t1, 'SourceClosed', @cutoff, @purge_at, gen_random_uuid(), 1, 1, 1
                FROM director.assignments WHERE tenant_id = @t1;
                UPDATE director.archives SET status = 'OperationallyDeleted', closed_access_generation = 2 WHERE tenant_id = @t2;
                """, src);
            post.Parameters.AddWithValue("t1", tenantCutoff);
            post.Parameters.AddWithValue("t2", tenantPurged);
            post.Parameters.AddWithValue("a1", actor1);
            post.Parameters.AddWithValue("cutoff", Cutoff);
            post.Parameters.AddWithValue("purge_at", Cutoff.AddDays(90));
            await post.ExecuteNonQueryAsync();
        }

        await using var srcDs = NpgsqlDataSource.Create(original.ConnectionString);
        await DirectorLicensePostgresRestoreVerifier.SyncFromRegistryAsync(srcDs, ledgerPath, privPath, pubPath);
        string firstExport = await File.ReadAllTextAsync(ledgerPath);
        await using (var later = srcDs.CreateCommand("""
            UPDATE director.transfer_operations SET updated_at = updated_at + interval '1 day';
            UPDATE registry.tenants SET access_generation = access_generation + 1;
            """))
        {
            await later.ExecuteNonQueryAsync();
        }

        await DirectorLicensePostgresRestoreVerifier.SyncFromRegistryAsync(srcDs, ledgerPath, privPath, pubPath);
        Assert.Equal(firstExport, await File.ReadAllTextAsync(ledgerPath));

        // Restore the OLDER dump into isolated database.
        await SchoolAdoptionRehearsalTests.RunArchiveToolAsync(bin, isolated, dumpPath, restore: true);

        await using var restoredDs = NpgsqlDataSource.Create(isolated.ConnectionString);
        await using (var sConn = new NpgsqlConnection(schoolCutoff.ConnectionString))
        {
            await sConn.OpenAsync();
            await using var sSeed = new NpgsqlCommand(
                """
                CREATE SCHEMA IF NOT EXISTS school_identity;
                CREATE TABLE IF NOT EXISTS school_identity.identity (tenant_id uuid PRIMARY KEY);
                INSERT INTO school_identity.identity (tenant_id) VALUES (@t1) ON CONFLICT DO NOTHING;
                CREATE TABLE IF NOT EXISTS public.users (id bigserial PRIMARY KEY, name text NOT NULL);
                INSERT INTO public.users (name) VALUES ('old-dir');
                CREATE TABLE IF NOT EXISTS public.server_sessions (
                    token_hash text PRIMARY KEY,
                    user_id bigint NOT NULL,
                    tenant_id uuid NULL,
                    access_generation bigint NULL,
                    created_at_utc text NOT NULL,
                    sliding_expires_at_utc text NOT NULL,
                    absolute_expires_at_utc text NOT NULL
                );
                INSERT INTO public.server_sessions (token_hash, user_id, tenant_id, access_generation, created_at_utc, sliding_expires_at_utc, absolute_expires_at_utc)
                VALUES ('old-school-session', 1, @t1, 1, '2027-01-01T00:00:00Z', '2027-01-02T00:00:00Z', '2027-01-08T00:00:00Z');
                CREATE TABLE IF NOT EXISTS public.server_user_session_generations (
                    user_id bigint PRIMARY KEY,
                    latest_generation bigint NOT NULL,
                    min_valid_generation bigint NOT NULL,
                    updated_at_utc text NOT NULL
                );
                """, sConn);
            sSeed.Parameters.AddWithValue("t1", tenantCutoff);
            await sSeed.ExecuteNonQueryAsync();
        }
        await using var schoolCutoffDs = NpgsqlDataSource.Create(schoolCutoff.ConnectionString);
        var schoolDatabases = new Dictionary<Guid, NpgsqlDataSource> { [tenantCutoff] = schoolCutoffDs };

        // 1. Before settlement: tenantCutoff is IsolatedOnly (revocation/sessions not applied), tenantPurged is Blocked.
        DirectorLicensePostgresRestoreReport before = await DirectorLicensePostgresRestoreVerifier.VerifyAsync(
            restoredDs, ledgerPath, pubPath, schoolDatabases: schoolDatabases);
        Assert.True(before.LedgerValid);
        Assert.False(before.AllTenantsAllowed);
        DirectorLicenseTenantRestoreReport t1Before = Assert.Single(before.Tenants, t => t.TenantId == tenantCutoff);
        Assert.Equal(DirectorLicenseRestoreDecision.IsolatedOnly, t1Before.Verdict.Decision);
        DirectorLicenseTenantRestoreReport t2Before = Assert.Single(before.Tenants, t => t.TenantId == tenantPurged);
        Assert.Equal(DirectorLicenseRestoreDecision.Blocked, t2Before.Verdict.Decision);
        Assert.Contains(DirectorLicenseRecoveryBlockers.RestoreGenerationPurged, t2Before.Verdict.Blockers);

        // 2. Unverified school database (no schoolDatabases passed) must refuse AllowActivation even after registry settlement.
        DirectorLicensePostgresRestoreReport settledWithoutSchool = await DirectorLicensePostgresRestoreVerifier.SettleRevocationsAndVerifyAsync(
            restoredDs, ledgerPath, pubPath);
        DirectorLicenseTenantRestoreReport t1Unverified = Assert.Single(settledWithoutSchool.Tenants, t => t.TenantId == tenantCutoff);
        Assert.Equal(DirectorLicenseRestoreDecision.IsolatedOnly, t1Unverified.Verdict.Decision);
        Assert.Contains(DirectorLicenseRecoveryBlockers.RestoreSchoolDatabaseUnverified, t1Unverified.Verdict.Blockers);

        // 3. Settle revocations with verified school database: tenantCutoff becomes AllowActivation, tenantPurged stays Blocked!
        DirectorLicensePostgresRestoreReport after = await DirectorLicensePostgresRestoreVerifier.SettleRevocationsAndVerifyAsync(
            restoredDs, ledgerPath, pubPath, schoolDatabases: schoolDatabases);
        DirectorLicenseTenantRestoreReport t1After = Assert.Single(after.Tenants, t => t.TenantId == tenantCutoff);
        Assert.Equal(DirectorLicenseRestoreDecision.AllowActivation, t1After.Verdict.Decision);
        DirectorLicenseTenantRestoreReport t2After = Assert.Single(after.Tenants, t => t.TenantId == tenantPurged);
        Assert.Equal(DirectorLicenseRestoreDecision.Blocked, t2After.Verdict.Decision);

        // 3. Tampering the signed ledger blocks everything.
        File.WriteAllText(ledgerPath, File.ReadAllText(ledgerPath) + "{\"tamper\":true}\n");
        DirectorLicensePostgresRestoreReport tampered = await DirectorLicensePostgresRestoreVerifier.VerifyAsync(
            restoredDs, ledgerPath, pubPath);
        Assert.False(tampered.LedgerValid);
        Assert.False(tampered.AllTenantsAllowed);
    }

    private static void CreateKeyPair(string keyType, string privPath, string pubPath)
    {
        if (keyType == "RSA")
        {
            using var rsa = RSA.Create(2048);
            File.WriteAllText(privPath, rsa.ExportPkcs8PrivateKeyPem());
            File.WriteAllText(pubPath, rsa.ExportSubjectPublicKeyInfoPem());
        }
        else
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(privPath, ecdsa.ExportPkcs8PrivateKeyPem());
            File.WriteAllText(pubPath, ecdsa.ExportSubjectPublicKeyInfoPem());
        }
    }
}
