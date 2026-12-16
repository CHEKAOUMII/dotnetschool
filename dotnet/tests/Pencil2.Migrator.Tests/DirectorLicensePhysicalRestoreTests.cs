using System.Security.Cryptography;
using Npgsql;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Migrator.Schools.DirectorLicenses.Recovery;
using Xunit;

namespace Pencil2.Migrator.Tests;

[Collection("Pencil2MigratorPostgres")]
public sealed class DirectorLicensePhysicalRestoreTests
{
    [Fact]
    public async Task OldRegistryDumpWithLiveSessionCannotUndoLaterCutoff()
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
        Guid tenant = Guid.NewGuid();
        byte[] key = RandomNumberGenerator.GetBytes(32);
        var ledger = new DirectorLicenseExternalLedger(key);
        await using var source = new NpgsqlConnection(original.ConnectionString);
        await source.OpenAsync();
        await RegistrySchema.MigrateAsync(source);
        await DirectorLicenseRegistrySchema.MigrateAsync(source, DirectorRegistryCommand.LoadSteps());
        await using var prepare = new NpgsqlCommand("""
            INSERT INTO director.accounts(id,full_name,contact,verified_at,password_hash,status)
            VALUES (@actor,'Synthetic','restore@example.test',now(),'synthetic','Active');
            INSERT INTO director.assignments(id,director_id,tenant_id,status,version,starts_at)
            VALUES (gen_random_uuid(),@actor,@tenant,'Active',1,now());
            INSERT INTO director.director_sessions(id,director_id,token_hash,security_version,expires_at)
            VALUES(gen_random_uuid(),@actor,'synthetic',1,now()+interval '1 day')
            """, source);
        prepare.Parameters.AddWithValue("actor", Guid.NewGuid());
        prepare.Parameters.AddWithValue("tenant", tenant);
        await prepare.ExecuteNonQueryAsync();
        string archive = Path.Combine(Path.GetTempPath(), $"pencil2-restore-{Guid.NewGuid():N}.dump");
        try
        {
            await SchoolAdoptionRehearsalTests.RunArchiveToolAsync(bin, original, archive, restore: false);
            ledger.Append(new(Guid.NewGuid(), DirectorLicenseExternalEventKind.Revocation,
                tenant, 1, null, DateTimeOffset.UtcNow));
            await using var revoke = new NpgsqlCommand("""
                UPDATE director.assignments SET status='Ended',version=version+1,ends_at=now();
                UPDATE director.director_sessions SET revoked_at=now()
                """, source);
            await revoke.ExecuteNonQueryAsync();

            await SchoolAdoptionRehearsalTests.RunArchiveToolAsync(bin, isolated, archive, restore: true);
            await using var restored = new NpgsqlConnection(isolated.ConnectionString);
            await restored.OpenAsync();
            await using var probe = new NpgsqlCommand("""
                SELECT EXISTS (SELECT 1 FROM director.assignments a JOIN director.director_sessions s
                    ON s.director_id=a.director_id WHERE tenant_id=@tenant AND a.status='Active' AND s.revoked_at IS NULL)
                """, restored);
            probe.Parameters.AddWithValue("tenant", tenant);
            Assert.Equal(true, await probe.ExecuteScalarAsync());
            var snapshot = new DirectorLicenseRestoreCandidate(tenant, 1, 1, 1, 0,
                RevocationsApplied: false, PurgeDecisionsApplied: true, SessionsInvalidated: false);
            Assert.False(DirectorLicenseRestoreGate.Evaluate(snapshot, null, key).IsUserAccessAllowed);
            Assert.Equal(DirectorLicenseRestoreDecision.IsolatedOnly,
                DirectorLicenseRestoreGate.Evaluate(snapshot, ledger.Entries, key).Decision);
            await using var settle = new NpgsqlCommand(revoke.CommandText, restored);
            await settle.ExecuteNonQueryAsync();
            Assert.Equal(false, await probe.ExecuteScalarAsync());
            Assert.True(DirectorLicenseRestoreGate.Evaluate(snapshot with
            {
                EffectiveAccessGeneration = 2, RevocationsApplied = true, SessionsInvalidated = true,
            }, ledger.Entries, key).IsUserAccessAllowed);
        }
        finally
        {
            File.Delete(archive);
        }
    }
}
