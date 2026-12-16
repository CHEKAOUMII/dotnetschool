using Npgsql;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Xunit;

namespace Pencil2.Migrator.Tests;

public sealed class DirectorLicenseRuntimePrivilegesTests
{
    private sealed class RegistryFactAttribute : FactAttribute
    {
        public RegistryFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MigratorPostgresDatabase.ConnectionStringEnv))
                && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MigratorPostgresDatabase.RequireEnv)))
            {
                Skip = "Requires a disposable PostgreSQL 19 cluster.";
            }
        }
    }

    [RegistryFact]
    public async Task V02RuntimeRolesAppendButCannotRewriteHistoryAfterRepeatedMigration()
    {
        await using var database = await MigratorPostgresDatabase.TryCreateAsync()
            ?? throw new InvalidOperationException("Missing PostgreSQL lab.");
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        var steps = DirectorRegistryCommand.LoadSteps();
        for (int pass = 0; pass < 2; pass++)
        {
            await RegistrySchema.MigrateAsync(connection);
            await DirectorLicenseRegistrySchema.MigrateAsync(connection, steps);
        }

        // Roles, grants, fake events and even the deliberately failed writes live only in this transaction.
        await using var tx = await connection.BeginTransactionAsync();
        string prefix = $"dl_{Guid.NewGuid():N}_";
        var roles = new DirectorFeatureRoleNames(prefix + "identity", prefix + "owner", prefix + "entitlements", prefix + "reports");
        async Task RunAsync(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, connection, tx);
            await cmd.ExecuteNonQueryAsync();
        }
        async Task DeniedAsync(string sql)
        {
            await tx.SaveAsync("attempt");
            PostgresException failure = await Assert.ThrowsAsync<PostgresException>(() => RunAsync(sql));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, failure.SqlState);
            await tx.RollbackAsync("attempt");
        }

        foreach (string role in roles.All)
        {
            await RunAsync($"CREATE ROLE {role} NOLOGIN");
        }
        string grants = string.Join(";\n", DirectorFeatureGrantsCommand.BuildStatements(roles));
        await RunAsync(grants);
        await RunAsync(grants);
        foreach (string role in roles.All)
        {
            await RunAsync($"SET LOCAL ROLE {role}");
            const string append = "INSERT INTO director.events(id, actor_id, resource_id, kind) VALUES(gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),'V02')";
            if (role == roles.Owner || role == roles.Identity)
            {
                await RunAsync(append);
            }
            else
            {
                await DeniedAsync(append);
            }
            await DeniedAsync("UPDATE director.events SET kind = 'changed'");
            await DeniedAsync("DELETE FROM director.events");
            await DeniedAsync("TRUNCATE director.events");
            await DeniedAsync("UPDATE director.license_ledger SET kind = 'changed'");
            if (role == roles.Reports)
            {
                await DeniedAsync("SELECT contact FROM director.accounts");
            }
            await RunAsync("RESET ROLE");
        }
        await using var count = new NpgsqlCommand("SELECT count(*) FROM director.events WHERE kind='V02'", connection, tx);
        Assert.Equal(2L, await count.ExecuteScalarAsync());
        await tx.RollbackAsync();
    }
}
