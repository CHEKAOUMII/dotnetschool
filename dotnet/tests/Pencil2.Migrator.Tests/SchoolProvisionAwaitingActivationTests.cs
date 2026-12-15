using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Migrator.Schools;
using Pencil2.Migrator.Schools.Invitations;
using Pencil2.Migrator.Schools.Registry;
using Pencil2.Migrator.Schools.Setup;
using Xunit;

namespace Pencil2.Migrator.Tests;

[Collection("Pencil2MigratorPostgres")]
public sealed class SchoolProvisionAwaitingActivationTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OneTimeDeliveryHandoffSeparatesLinkFromSecretAndRedactsToString()
    {
        var tenantId = Guid.NewGuid();
        byte[] tokenBytes = IsolatedInvitationTokenFingerprint.GenerateTokenBytes();
        string tokenText = IsolatedInvitationTokenFingerprint.EncodeTokenText(tokenBytes);
        string fingerprint = IsolatedInvitationTokenFingerprint.ComputeFingerprintHex(tokenBytes);
        var record = new RegistryInvitationRecord(
            Guid.NewGuid(), tenantId, "DEMO-B", "Demo B School", "operator-ref",
            "first-director-invitation", fingerprint, RegistryInvitationStatus.Issued,
            T0, T0.AddHours(24), null, null, null, null, null, false);
        var issuance = new RegistryInvitationIssuance(record, tokenText);

        OneTimeInvitationDeliveryHandoff handoff = issuance.ToOneTimeDeliveryHandoff();

        Assert.Equal(tenantId, handoff.TenantId);
        Assert.Equal(record.InvitationId, handoff.InvitationId);
        Assert.Equal("DEMO-B", handoff.LoginCodeNormalized);
        Assert.Equal(tokenText, handoff.PlaintextToken);
        Assert.DoesNotContain(tokenText, handoff.ActivationLink, StringComparison.Ordinal);
        Assert.DoesNotContain(tokenText, handoff.ToString(), StringComparison.Ordinal);
        Assert.True(InvitationActivationLink.TryParse(handoff.ActivationLink, out ParsedInvitationActivationLink? parsed, out _));
        Assert.Equal("DEMO-B", parsed!.LoginCode);
        Assert.Equal(record.InvitationId, parsed.InvitationId);
    }

    [Fact]
    public async Task MissingForeignForgedOrNonEmptyEmptinessProofIsRejectedInTransaction()
    {
        await using var registry = await MigratorPostgresDatabase.TryCreateAsync();
        await using var schoolA = await MigratorPostgresDatabase.TryCreateAsync();
        await using var schoolB = await MigratorPostgresDatabase.TryCreateAsync();
        if (registry is null || schoolA is null || schoolB is null)
        {
            return;
        }

        await using (var conn = new NpgsqlConnection(registry.ConnectionString))
        {
            await conn.OpenAsync();
            await RegistrySchema.MigrateAsync(conn);
        }

        var store = new RegistryInvitationStore(registry.ConnectionString);
        await store.MigrateAsync();

        Guid tenantA = Guid.NewGuid();
        Guid tenantB = Guid.NewGuid();
        await SeedAwaitingTenantAsync(registry.ConnectionString, tenantA, "DEMO-A", schoolA.DatabaseName);
        await SeedAwaitingTenantAsync(registry.ConnectionString, tenantB, "DEMO-B", schoolB.DatabaseName);

        Pencil2DbContextFactory factoryA = await MigrateAndStampSchoolAsync(schoolA.ConnectionString, tenantA);
        Pencil2DbContextFactory factoryB = await MigrateAndStampSchoolAsync(schoolB.ConnectionString, tenantB);

        RegistryInvitationIssuance issuanceA = await store.IssueAsync(
            tenantA, "Demo A", "delegator", "first-director-activation",
            TimeSpan.FromHours(24), T0, "issue-a", "operator");

        var authority = new SchoolDatabaseEmptinessProofAuthority();
        var clock = new FixedClock(T0);
        var hasher = new PasswordHasher();
        var serviceA = new FirstDirectorActivationService(store, factoryA, hasher, clock, proofAuthority: authority);

        // 1. Missing proof (even with bool true) -> rejected, 0 users.
        FirstDirectorActivationResult missingProof = await serviceA.ActivateAsync(new FirstDirectorActivationRequest(
            tenantA, issuanceA.PlaintextToken, "op-missing-proof", "directeur_a",
            null, null, "ChosenPass#123", "actor", "reason",
            SchoolDatabaseVerifiedEmpty: true,
            EmptinessProof: null));
        Assert.Equal(FirstDirectorActivationOutcome.Rejected, missingProof.Outcome);
        await using (var db = factoryA.CreateDbContext())
        {
            Assert.Empty(db.Users.ToList());
        }

        // 2. Proof bound to Tenant B passed to Tenant A -> rejected in transaction.
        SchoolDatabaseEmptinessProof? proofB = await SchoolDatabaseEmptinessVerifier.VerifyAndIssueProofAsync(
            factoryB, tenantB, "DEMO-B", authority);
        Assert.NotNull(proofB);
        FirstDirectorActivationResult foreignProof = await serviceA.ActivateAsync(new FirstDirectorActivationRequest(
            tenantA, issuanceA.PlaintextToken, "op-foreign-proof", "directeur_a",
            null, null, "ChosenPass#123", "actor", "reason",
            SchoolDatabaseVerifiedEmpty: true,
            EmptinessProof: proofB));
        Assert.Equal(FirstDirectorActivationOutcome.Rejected, foreignProof.Outcome);

        // 3. Tampered MAC -> rejected in transaction.
        SchoolDatabaseEmptinessProof validProofA = (await SchoolDatabaseEmptinessVerifier.VerifyAndIssueProofAsync(
            factoryA, tenantA, "DEMO-A", authority))!;
        FirstDirectorActivationResult forgedProof = await serviceA.ActivateAsync(new FirstDirectorActivationRequest(
            tenantA, issuanceA.PlaintextToken, "op-forged-proof", "directeur_a",
            null, null, "ChosenPass#123", "actor", "reason",
            SchoolDatabaseVerifiedEmpty: true,
            EmptinessProof: validProofA with { ProofMacHex = new string('0', 64) }));
        Assert.Equal(FirstDirectorActivationOutcome.Rejected, forgedProof.Outcome);

        // 4. Non-empty academic table (0 users, 1 student) -> rejected inside Serializable tx even with earlier proof.
        await using (var db = factoryA.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO school_years(school_year,state,start_date,end_date,created_at,updated_at)
                VALUES ('2026/2027','active','2026-08-01','2027-07-31','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
                INSERT INTO cycles(code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('secondary_collegial','إعدادي',2,true,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
                INSERT INTO education_levels(level_code,cycle_code,label_ar,sort_order,is_active,is_wildcard,created_at,updated_at)
                VALUES ('1AC','secondary_collegial','الأولى',1,true,false,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
                INSERT INTO sections(section_code,raw_name,normalized_name,cycle_code,level_code,school_year,is_active,
                                 normalizer_version,created_at,updated_at)
                VALUES ('1APIC-1','1APIC-1','1apic-1','secondary_collegial','1AC','2026/2027',true,1,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
                """);
            db.Students.Add(new Student
            {
                Code = "S100",
                FullName = "تلميذ تجريبي",
                FamilyName = "تجريبي",
                NormalizedFullName = "تلميذ تجريبي",
                Section = "1APIC-1",
                Level = "1AC",
                SchoolName = "Demo A",
                SchoolYear = "2026/2027",
                Status = StudentStatus.Active,
                RegistrationType = "new",
                CycleCode = "secondary_collegial",
            });
            await db.SaveChangesAsync();
        }

        FirstDirectorActivationResult nonEmpty = await serviceA.ActivateAsync(new FirstDirectorActivationRequest(
            tenantA, issuanceA.PlaintextToken, "op-non-empty", "directeur_a",
            null, null, "ChosenPass#123", "actor", "reason",
            SchoolDatabaseVerifiedEmpty: true,
            EmptinessProof: validProofA));
        Assert.Equal(FirstDirectorActivationOutcome.Rejected, nonEmpty.Outcome);
        await using (var db = factoryA.CreateDbContext())
        {
            Assert.Empty(db.Users.ToList());
        }
    }

    [Fact]
    public async Task ProvisionAwaitingActivationLeavesSchoolWithoutUsersThenInvitationActivatesDirector()
    {
        await using var registry = await MigratorPostgresDatabase.TryCreateAsync();
        if (registry is null)
        {
            return;
        }

        var manifest = SchoolCommandTests.Example() with { Code = "DEMO-B", SchoolCode = "CODE-B" };
        var root = Directory.CreateTempSubdirectory("p2-awaiting-test-");
        var settings = new SchoolEnvironment
        {
            Registry = registry.ConnectionString,
            Maintenance = new NpgsqlConnectionStringBuilder(registry.ConnectionString) { Database = "postgres" }.ConnectionString,
            RuntimePassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
            Storage = root.FullName,
            BackupEvidencePath = Path.Combine(root.FullName, "backup-evidence"),
        };
        string head = SchoolReadinessVerifier.CompiledMigrationIds.Order(StringComparer.Ordinal).Last();
        SchoolBackupEvidenceFixture.WriteDirectoryEvidence(
            settings.BackupEvidencePath!, manifest.TenantId, manifest.DatabaseName, head);

        try
        {
            // Simulate interruption after SeedReferenceData, then resume into AwaitingActivation.
            await Assert.ThrowsAsync<InterruptedException>(() =>
                SchoolOperator.ExecuteProvisionAwaitingActivationAsync(
                    manifest, settings, CancellationToken.None,
                    step => { if (step == SchoolProvisioningStep.SeedReferenceData) { throw new InterruptedException(); } }));

            string status = await SchoolOperator.ExecuteResumeAwaitingActivationAsync(
                manifest, settings, CancellationToken.None);
            Assert.Equal("AwaitingActivation", status);

            string runtimeCs = new NpgsqlConnectionStringBuilder(settings.Maintenance)
            {
                Database = manifest.DatabaseName,
                Username = manifest.RuntimeRole,
                Password = settings.RuntimePassword,
            }.ConnectionString;
            Pencil2DbContextFactory runtimeFactory = Pencil2DbContextFactory.CreatePostgreSql(runtimeCs);
            await using (var db = runtimeFactory.CreateDbContext())
            {
                Assert.Empty(db.Users.ToList());
            }

            // Issue one-time invitation and activate with director-chosen credentials & optional doc name.
            var store = new RegistryInvitationStore(registry.ConnectionString);
            await store.MigrateAsync();
            RegistryInvitationIssuance issuance = await store.IssueAsync(
                manifest.TenantId, manifest.Name, manifest.Actor, "first-director-invitation",
                TimeSpan.FromHours(24), DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N"), manifest.Actor);
            OneTimeInvitationDeliveryHandoff handoff = issuance.ToOneTimeDeliveryHandoff();
            Assert.DoesNotContain(handoff.PlaintextToken, handoff.ActivationLink, StringComparison.Ordinal);

            var authority = new SchoolDatabaseEmptinessProofAuthority();
            SchoolDatabaseEmptinessProof? proof = await SchoolDatabaseEmptinessVerifier.VerifyAndIssueProofAsync(
                runtimeFactory, manifest.TenantId, manifest.Code, authority);
            Assert.NotNull(proof);

            var hasher = new PasswordHasher();
            var activationService = new FirstDirectorActivationService(
                store, runtimeFactory, hasher, TimeProvider.System, proofAuthority: authority);
            FirstDirectorActivationResult activated = await activationService.ActivateAsync(
                new FirstDirectorActivationRequest(
                    manifest.TenantId,
                    handoff.PlaintextToken,
                    "activate-b-from-awaiting",
                    "directeur_b",
                    FullName: null,
                    Email: null,
                    NewPassword: "DirectorChosenB#2026",
                    Actor: "invitation-activation",
                    Reason: "first-directeur-invitation-activated",
                    SchoolDatabaseVerifiedEmpty: true,
                    EmptinessProof: proof,
                    DocumentSchoolName: "مؤسسة ب المختارة"));

            Assert.Equal(FirstDirectorActivationOutcome.Activated, activated.Outcome);
            await using (var db = runtimeFactory.CreateDbContext())
            {
                var user = Assert.Single(db.Users.ToList());
                Assert.Equal("directeur_b", user.Name);
                Assert.Equal(Roles.Directeur, user.Role);
                Assert.False(user.MustChangePassword);
                Assert.Null(user.TemporaryPasswordExpiresAtUtc);
                Assert.True(hasher.Verify("DirectorChosenB#2026", user.PasswordHash));
                Assert.Equal("مؤسسة ب المختارة", db.SchoolIdentity.Single(s => s.Key == SchoolIdentityKeys.SchoolName).Value);
            }

            var registryClient = new SchoolRegistry(registry.ConnectionString);
            var tenantSnapshot = await registryClient.GetTenantAsync(manifest.TenantId);
            Assert.Equal("Active", tenantSnapshot!.Status);
        }
        finally
        {
            await MigratorPostgresSql.ExecuteAsync(settings.Maintenance, $"DROP DATABASE IF EXISTS {manifest.DatabaseName}");
            await MigratorPostgresSql.ExecuteAsync(settings.Maintenance, $"DROP ROLE IF EXISTS {manifest.RuntimeRole}");
            await MigratorPostgresSql.ExecuteAsync(settings.Maintenance, $"DROP ROLE IF EXISTS {manifest.OwnerRole}");
            root.Delete(true);
        }
    }

    private static async Task SeedAwaitingTenantAsync(
        string registryCs, Guid tenantId, string loginCode, string dbName)
    {
        await using var conn = new NpgsqlConnection(registryCs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO registry.tenants (
                tenant_id, login_code_normalized, tenant_kind, display_name,
                status, cluster_id, database_name, credential_ref)
            VALUES (@id, @code, 'Demo', @code, 'AwaitingActivation', 'synthetic', @db, 'ref')
            """;
        cmd.Parameters.AddWithValue("id", tenantId);
        cmd.Parameters.AddWithValue("code", loginCode);
        cmd.Parameters.AddWithValue("db", dbName);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<Pencil2DbContextFactory> MigrateAndStampSchoolAsync(string cs, Guid tenantId)
    {
        Pencil2DbContextFactory factory = Pencil2DbContextFactory.CreatePostgreSql(cs);
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
        }

        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO school_identity.identity (tenant_id) VALUES (@id)";
        cmd.Parameters.AddWithValue("id", tenantId);
        await cmd.ExecuteNonQueryAsync();
        return factory;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class InterruptedException : Exception;
}
